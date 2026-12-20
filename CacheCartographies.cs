using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Collections.Generic;

// Derived channel data only. DAT acquisitions and calibrations are never modified.
sealed class QuickDiskCache
{
    const long Magic = 0x3145484341434D4C;
    const int Version = 1;
    const long Limit = 4L * 1024 * 1024 * 1024;
    readonly string folder;
    public long BytesRead, BytesWritten;
    public string Message;
    public static string DefaultDirectory {
        get { return Path.Combine(Path.GetDirectoryName(typeof(QuickDiskCache).Assembly.Location), "Cache-Cartographies"); }
    }
    public QuickDiskCache(string directory) { folder = directory; }
    internal static string Digest(byte[] bytes) {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }
    static string Name(string key) { return Digest(Encoding.UTF8.GetBytes(key)) + ".lsc"; }
    static bool Owned(string path) {
        string name = Path.GetFileName(path);
        return name.Length == 68 && name.EndsWith(".lsc", StringComparison.Ordinal) &&
            name.Take(64).All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
    }
    static bool CacheError(Exception ex) {
        return ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException ||
            ex is ArgumentException || ex is NotSupportedException;
    }
    public bool TryLoad(string key, int count, CancellationToken token, out ushort[] center, out float[] net)
    {
        center = null; net = null;
        try {
            string path = Path.Combine(folder, Name(key));
            if (!File.Exists(path)) return false;
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1048576)) {
                try {
                    using (var reader = new BinaryReader(file, Encoding.UTF8, true)) {
                        if (reader.ReadInt64() != Magic || reader.ReadInt32() != Version) throw new InvalidDataException("Version de cache invalide.");
                        // Bound the stored key before decoding anything from a cache file.
                        int keyLength = reader.ReadInt32();
                        byte[] expected = Encoding.UTF8.GetBytes(key);
                        if (keyLength != expected.Length || keyLength > 65536) throw new InvalidDataException("Identité de cache invalide.");
                        byte[] identity = reader.ReadBytes(keyLength);
                        if (!identity.SequenceEqual(expected) || reader.ReadInt32() != count || reader.ReadInt64() != count * 6L ||
                            file.Length != file.Position + count * 6L + 32) throw new InvalidDataException("Cache incomplet ou incompatible.");
                        var c = new ushort[count]; var n = new float[count];
                        using (var sha = SHA256.Create()) {
                            ReadArray(file, c, count * 2L, sha, token);
                            ReadArray(file, n, count * 4L, sha, token);
                            sha.TransformFinalBlock(new byte[0], 0, 0);
                            byte[] expectedHash = reader.ReadBytes(32);
                            if (!sha.Hash.SequenceEqual(expectedHash)) throw new InvalidDataException("Empreinte de cache invalide.");
                        }
                        token.ThrowIfCancellationRequested();
                        center = c; net = n;
                    }
                } finally { BytesRead += file.Position; }
            }
            // Timestamp of the cache entry is only used for eviction; it is not the DAT identity.
            try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception ex) { if (!CacheError(ex)) throw; }
            return true;
        } catch (Exception ex) {
            if (!CacheError(ex)) throw;
            Message = "Cache disque ignoré, recalcul des canaux : " + ex.Message;
            return false;
        }
    }
    static void ReadArray(Stream file, Array array, long length, HashAlgorithm sha, CancellationToken token)
    {
        byte[] buffer = new byte[(int)Math.Min(1048576, length)];
        for (long offset = 0; offset < length;) {
            token.ThrowIfCancellationRequested();
            int take = (int)Math.Min(buffer.Length, length-offset), at = 0;
            while (at < take) { int got = file.Read(buffer, at, take-at); if (got == 0) throw new EndOfStreamException(); at += got; }
            sha.TransformBlock(buffer, 0, take, buffer, 0);
            Buffer.BlockCopy(buffer, 0, array, checked((int)offset), take);
            offset += take;
        }
    }
    static void WriteArray(Stream file, Array array, long length, HashAlgorithm sha, CancellationToken token)
    {
        byte[] buffer = new byte[(int)Math.Min(1048576, length)];
        for (long offset = 0; offset < length;) {
            token.ThrowIfCancellationRequested();
            int take = (int)Math.Min(buffer.Length, length-offset);
            Buffer.BlockCopy(array, checked((int)offset), buffer, 0, take);
            sha.TransformBlock(buffer, 0, take, buffer, 0);
            file.Write(buffer, 0, take); offset += take;
        }
    }
    public void Save(string key, ushort[] center, float[] net, CancellationToken token)
    {
        string temporary = null;
        try {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, Name(key));
            temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            long length;
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1048576))
            using (var writer = new BinaryWriter(file, Encoding.UTF8, true)) {
                byte[] identity = Encoding.UTF8.GetBytes(key);
                writer.Write(Magic); writer.Write(Version); writer.Write(identity.Length); writer.Write(identity);
                writer.Write(center.Length); writer.Write(center.Length * 6L); writer.Flush();
                using (var sha = SHA256.Create()) {
                    WriteArray(file, center, center.Length * 2L, sha, token);
                    WriteArray(file, net, net.Length * 4L, sha, token);
                    sha.TransformFinalBlock(new byte[0], 0, 0); writer.Write(sha.Hash); writer.Flush();
                }
                token.ThrowIfCancellationRequested();
                file.Flush(true); length = file.Length;
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
            temporary = null; BytesWritten += length;
        } catch (Exception ex) {
            if (!CacheError(ex)) throw;
            Message = "Cache disque non enregistré : " + ex.Message;
        } finally {
            if (temporary != null) try { File.Delete(temporary); } catch (Exception ex) { if (!CacheError(ex)) throw; }
        }
    }
    public void Trim(IEnumerable<string> activeKeys)
    {
        try {
            if (!Directory.Exists(folder)) return;
            var active = new HashSet<string>(activeKeys.Select(Name), StringComparer.Ordinal);
            var files = new DirectoryInfo(folder).GetFiles("*.lsc").Where(f => Owned(f.Name)).OrderBy(f => f.LastWriteTimeUtc).ToArray();
            long size = files.Sum(f => f.Length);
            foreach (var file in files) {
                if (size <= Limit) break;
                if (active.Contains(file.Name)) continue;
                long length = file.Length; file.Delete(); size -= length;
            }
        } catch (Exception ex) { if (!CacheError(ex)) throw; Message = "Nettoyage du cache incomplet : " + ex.Message; }
    }
    public long Clear()
    {
        long removed = 0;
        if (!Directory.Exists(folder)) return removed;
        foreach (var file in new DirectoryInfo(folder).GetFiles("*.lsc").Where(f => Owned(f.Name))) {
            long length = file.Length; file.Delete(); removed += length;
        }
        return removed;
    }
}
