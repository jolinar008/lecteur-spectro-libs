using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

enum SpectrumFormat { U16, Sylvain, Sif }

sealed class WavelengthCalibration
{
    public string unite { get; set; }
    public double[] longueurs_onde { get; set; }
    public int nx { get; set; }
    public int ny { get; set; }
    public bool miroir_x { get; set; }
    public static bool ReverseColumns(string path)
    {
        var calibration = Load(path);
        return calibration != null && calibration.miroir_x;
    }
    public int spectres_manquants { get; set; }

    public static WavelengthCalibration Load(string dataFile)
    {
        string path = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dataFile)), "longueurs-onde-nm.json");
        if (!File.Exists(path)) return null;
        WavelengthCalibration calibration;
        try { calibration = new JavaScriptSerializer().Deserialize<WavelengthCalibration>(File.ReadAllText(path)); }
        catch (ArgumentException error) { throw new InvalidDataException("JSON de calibration invalide.", error); }
        catch (InvalidOperationException error) { throw new InvalidDataException("JSON de calibration invalide.", error); }
        if (calibration == null || calibration.unite != "nm" || calibration.longueurs_onde == null ||
            calibration.longueurs_onde.Length != Spectrum.Pixels)
            throw new InvalidDataException("La calibration doit contenir 2 048 longueurs d’onde en nm.");

        var wavelengths = calibration.longueurs_onde;
        for (int i = 0; i < wavelengths.Length; i++)
        {
            double wavelength = wavelengths[i];
            if (wavelength <= 0 || double.IsNaN(wavelength) || double.IsInfinity(wavelength) ||
                (i > 0 && wavelength <= wavelengths[i - 1]))
                throw new InvalidDataException("Les longueurs d’onde doivent être positives et strictement croissantes.");
        }
        return calibration;
    }

}

// Caches bornes, indexes par le contenu de la grille et la version des fichiers.
sealed class SearchCache<T>
{
    readonly int capacity;
    readonly object sync = new object();
    readonly LinkedList<KeyValuePair<string, T>> entries = new LinkedList<KeyValuePair<string, T>>();
    public SearchCache(int capacity) { this.capacity = capacity; }
    public T Get(string key, Func<T> create)
    {
        lock (sync)
        {
            for (var node = entries.First; node != null; node = node.Next)
                if (node.Value.Key == key)
                {
                    T value = node.Value.Value;
                    entries.Remove(node); entries.AddFirst(node);
                    return value;
                }
            T loaded = create();
            entries.AddFirst(new KeyValuePair<string, T>(key, loaded));
            if (entries.Count > capacity) entries.RemoveLast();
            return loaded;
        }
    }
}

static class SearchVersion
{
    public static string File(string path)
    {
        var file = new FileInfo(path);
        return file.FullName + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks;
    }
    public static string Grid(double[] axis, int[] segments = null)
    {
        var bytes = new byte[axis.Length * sizeof(double)];
        Buffer.BlockCopy(axis, 0, bytes, 0, bytes.Length);
        string key = Convert.ToBase64String(bytes);
        if (segments == null) return key + "|none";
        bytes = new byte[segments.Length * sizeof(int)];
        Buffer.BlockCopy(segments, 0, bytes, 0, bytes.Length);
        return key + "|" + Convert.ToBase64String(bytes);
    }
}

sealed class NistCatalog
{
    public sealed class Entry
    {
        public readonly string Element;
        public readonly double Nm, Intensity, ReferenceIntensity;
        public readonly int Ion;
        public Entry(string element, double nm, double intensity, double referenceIntensity, int ion)
        {
            Element = element; Nm = nm; Intensity = intensity;
            ReferenceIntensity = referenceIntensity; Ion = ion;
        }
    }
    static readonly SearchCache<NistCatalog> cache = new SearchCache<NistCatalog>(2);
    public readonly string Header;
    public readonly Entry[] Entries;
    public static NistCatalog Get(string file, bool air)
    {
        return cache.Get(SearchVersion.File(file) + "|" + air, () => new NistCatalog(file, air));
    }
    static readonly char[] AsdIntensityFlags = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ*?:".ToCharArray();

    NistCatalog(string file, bool air)
    {
        var entries = new List<Entry>();
        using (var reader = System.IO.File.OpenText(file))
        {
            Header = reader.ReadLine();
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                string[] fields = line.Split('\t');
                if (fields.Length < 5 || (fields[1] != "1" && fields[1] != "2" && fields[1] != "3")) continue;
                double nm, intensity;
                if (!Parse(fields[2], out nm) && !Parse(fields[4], out nm)) continue;
                nm = NistWavelength.ForComparison(fields, nm, air);
                if (fields.Length <= 6 || !Parse(fields[6], out intensity)) intensity = double.NaN;
                // Les suffixes ASD (par exemple r pour une raie renversée) sont conservés dans le fichier.
                // Leur partie numérique sert uniquement au classement ajusté.
                double referenceIntensity;
                if (fields.Length <= 6 || !Parse(fields[6].Trim('"').TrimEnd(AsdIntensityFlags), out referenceIntensity))
                    referenceIntensity = double.NaN;
                entries.Add(new Entry(fields[0], nm, intensity, referenceIntensity, int.Parse(fields[1])));
            }
        }
        Entries = entries.ToArray();
    }
    static bool Parse(string value, out double result)
    {
        return double.TryParse(value.Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out result)
            && result > 0 && !double.IsInfinity(result);
    }
}

sealed class NistSignatures
{
    public sealed class Candidate
    {
        public string Element;
        public int Peaks;
        public double Score;
    }

    const int PeakLimit = 12;
    const double Tolerance = 0.06;
    readonly double[] wavelengths;
    readonly string[] symbols;
    readonly Match[][] byPixel;
    readonly double[] density;
    readonly int[] segments;
    readonly int peakLimit;
    static readonly SearchCache<NistSignatures> cache = new SearchCache<NistSignatures>(8);

    public static NistSignatures Get(double[] wavelengths, string database, bool air, int[] segments = null)
    {
        if (wavelengths == null) throw new InvalidDataException("La recherche NIST nécessite le JSON de calibration.");
        string key = SearchVersion.File(database) + "|" + air + "|" + SearchVersion.Grid(wavelengths, segments);
        return cache.Get(key, () => new NistSignatures((double[])wavelengths.Clone(), database, air,
            segments == null ? null : (int[])segments.Clone()));
    }

    struct Match
    {
        public int Element;
        public double Reference, Weight;
    }

    public NistSignatures(double[] wavelengths, string database, bool air, int[] segments = null)
    {
        if (wavelengths == null)
            throw new InvalidDataException("La recherche NIST nécessite le JSON de calibration.");
        this.wavelengths = wavelengths;
        this.segments = segments;
        byPixel = new Match[wavelengths.Length][];
        peakLimit = segments == null ? PeakLimit : PeakLimit * (segments[segments.Length - 1] + 1);
        var elements = new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal);
        var names = new System.Collections.Generic.List<string>();
        var indexed = new System.Collections.Generic.Dictionary<int, Match>[wavelengths.Length];
        var counts = new System.Collections.Generic.List<int>();
        var catalog = NistCatalog.Get(database, air);
        if (catalog.Header == null || !catalog.Header.StartsWith("element\tsp_num\tobs_wl_vac(nm)\t", StringComparison.Ordinal))
            throw new InvalidDataException("Format des raies NIST inattendu.");
        foreach (var line in catalog.Entries)
        {
                if (line.Element.Length == 0) continue;
                double nm = line.Nm;
                if (nm < wavelengths[0] || nm > wavelengths[wavelengths.Length - 1]) continue;
                int element;
                if (!elements.TryGetValue(line.Element, out element))
                {
                    element = names.Count;
                    elements.Add(line.Element, element);
                    names.Add(line.Element);
                    counts.Add(0);
                }
                int first = Array.BinarySearch(wavelengths, nm - Tolerance);
                if (first < 0) first = ~first;
                if (first < wavelengths.Length && wavelengths[first] <= nm + Tolerance) counts[element]++;
                for (int p = first; p < wavelengths.Length && wavelengths[p] <= nm + Tolerance; p++)
                {
                    if (indexed[p] == null) indexed[p] = new System.Collections.Generic.Dictionary<int, Match>();
                    double error = Math.Abs(nm - wavelengths[p]);
                    Match old;
                    if (!indexed[p].TryGetValue(element, out old) || error < Math.Abs(old.Reference - wavelengths[p]))
                        indexed[p][element] = new Match { Element = element, Reference = nm, Weight = 1 - error / (2 * Tolerance) };
                }
        }
        symbols = names.ToArray();
        if (symbols.Length == 0) throw new InvalidDataException("Aucune raie NIST dans la gamme spectrale.");
        density = new double[symbols.Length];
        double span = 0;
        for (int p = 1; p < wavelengths.Length; p++)
            if (segments == null || segments[p] == segments[p - 1]) span += wavelengths[p] - wavelengths[p - 1];
        for (int i = 0; i < density.Length; i++)
            density[i] = Math.Sqrt(1 + counts[i] * 2 * Tolerance / Math.Max(Tolerance, span));
        for (int p = 0; p < indexed.Length; p++)
        {
            if (indexed[p] == null) continue;
            byPixel[p] = new Match[indexed[p].Count];
            indexed[p].Values.CopyTo(byPixel[p], 0);
        }
    }

    static bool TryWavelength(string value, out double nm)
    {
        return double.TryParse(value.Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out nm)
            && nm > 0 && !double.IsInfinity(nm);
    }

    public string Describe(double[] values, int minimumPeakPercent = 0)
    {
        Candidate[] candidates;
        return Describe(values, out candidates, null, minimumPeakPercent);
    }

    public string Describe(double[] values, out Candidate[] candidates, PeakAnalysis analysis = null, int minimumPeakPercent = 0)
    {
        var peaks = new int[peakLimit];
        var contrasts = new double[peakLimit];
        var pixelContrasts = new double[wavelengths.Length];
        var segmentMax = new double[segments == null ? 1 : segments[segments.Length - 1] + 1];
        int peakCount = 0;
        for (int p = 7; p < wavelengths.Length - 7; p++)
        {
            if (segments != null && segments[p - 7] != segments[p + 7]) continue;
            if (analysis != null)
            {
                int band = segments == null ? 0 : segments[p];
                pixelContrasts[p] = analysis.Peaks[p];
                segmentMax[band] = Math.Max(segmentMax[band], pixelContrasts[p]);
                continue;
            }
            double peak = values[p];
            if (!(peak > values[p - 1] && peak >= values[p + 1])) continue;
            double background = (values[p - 7] + values[p + 7]) / 2;
            double contrast = peak - background;
            if (!(contrast >= Math.Max(100, 0.12 * background))) continue;
            int segment = segments == null ? 0 : segments[p];
            pixelContrasts[p] = contrast;
            segmentMax[segment] = Math.Max(segmentMax[segment], contrast);
        }
        for (int p = 7; p < wavelengths.Length - 7; p++)
        {
            if (pixelContrasts[p] <= 0) continue;
            int segment = segments == null ? 0 : segments[p];
            double contrast = pixelContrasts[p] / segmentMax[segment];
            int place = Math.Min(peakCount, peakLimit - 1);
            if (peakCount == peakLimit && contrast <= contrasts[place]) continue;
            while (place > 0 && contrast > contrasts[place - 1])
            {
                contrasts[place] = contrasts[place - 1];
                peaks[place] = peaks[place - 1];
                place--;
            }
            peaks[place] = p;
            contrasts[place] = contrast;
            if (peakCount < peakLimit) peakCount++;
        }
        double[] thresholds = new double[symbols.Length];
        if (minimumPeakPercent > 0)
            for (int p = 7; p < wavelengths.Length - 7; p++)
            {
                if (pixelContrasts[p] <= 0 || byPixel[p] == null) continue;
                foreach (Match match in byPixel[p])
                    thresholds[match.Element] = Math.Max(thresholds[match.Element], pixelContrasts[p] * minimumPeakPercent / 100);
            }
        var scores = new double[symbols.Length];
        var hits = new int[symbols.Length];
        for (int rank = 0; rank < peakCount; rank++)
        {
            Match[] matches = byPixel[peaks[rank]];
            if (matches == null) continue;
            double strength = Math.Sqrt(contrasts[rank] / contrasts[0]) / Math.Sqrt(matches.Length);
            foreach (Match match in matches)
            {
                if (pixelContrasts[peaks[rank]] < thresholds[match.Element]) continue;
                hits[match.Element]++;
                scores[match.Element] += strength * match.Weight / density[match.Element];
            }
        }
        int best = Best(scores, hits, -1, -1);
        int next = Best(scores, hits, best, -1);
        bool clear = best >= 0 && (next < 0 || scores[best] > scores[next] * 1.25);
        var text = new System.Text.StringBuilder(clear ? "Piste principale : " + symbols[best] : "Indéterminé ou ambigu");
        int third = Best(scores, hits, best, next);
        var ranked = new[] { best, next, third }.Where(candidate => candidate >= 0).ToArray();
        candidates = ranked.Select(candidate => new Candidate
            { Element = symbols[candidate], Peaks = hits[candidate], Score = scores[candidate] }).ToArray();
        foreach (int candidate in ranked)
        {
            text.AppendFormat("\r\n{0} ({1} pics, score {2:F2}) : ", symbols[candidate], hits[candidate], scores[candidate]);
            var found = new System.Collections.Generic.List<string>();
            for (int rank = 0; rank < peakCount; rank++)
            {
                int p = peaks[rank];
                if (byPixel[p] == null) continue;
                foreach (Match match in byPixel[p])
                {
                    if (match.Element == candidate && pixelContrasts[p] >= thresholds[candidate])
                        found.Add(string.Format("{0:F3}/{1:F3} nm", wavelengths[p], match.Reference));
                }
            }
            text.Append(string.Join(", ", found));
        }
        if (best < 0) text.Append("\r\nAucun élément candidat avec au moins trois pics concordants.");
        return text.ToString();
    }

    static int Best(double[] scores, int[] hits, int skip1, int skip2)
    {
        int best = -1;
        for (int i = 0; i < scores.Length; i++)
            if (i != skip1 && i != skip2 && hits[i] >= 3 && (best < 0 || scores[i] > scores[best])) best = i;
        return best;
    }

}

sealed class JointSpectrum
{
    public double[] Axis, Values;
    public int[] Segments;
}

static class ReferenceSpectra
{
    sealed class PreparedReference
    {
        public string Name, Source;
        public double[] Values;
    }
    static readonly SearchCache<PreparedReference[]> prepared = new SearchCache<PreparedReference[]>(4);
    public sealed class Hit
    {
        public string Name, Source;
        public double[] Axis, Values;
        public string[] Elements;
        public double Score;
        public int Points, Available;
    }

    public static string[] Search(string root, bool chemicam, double[] wavelengths, SpectralZones zones)
    {
        var spectra = new JointSpectrum[zones.Means.Length];
        for (int i = 0; i < spectra.Length; i++)
            if (zones.Counts[i] > 0) spectra[i] = new JointSpectrum { Axis = wavelengths, Values = zones.Means[i].Intensity };
        return Search(root, chemicam, spectra);
    }

    public static string[] Search(string root, bool chemicam, JointSpectrum[] spectra, MaterialZone[] details = null, bool standards = false)
    {
        var target = new double[1024];
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var spectrum in spectra)
        {
            if (spectrum == null) continue;
            low = Math.Min(low, spectrum.Axis[0]);
            high = Math.Max(high, spectrum.Axis[spectrum.Axis.Length - 1]);
        }
        if (chemicam)
        {
            double[][] grids = ChemiCamGrids(root);
            foreach (double[] grid in grids)
            {
                low = Math.Max(low, grid[0]);
                high = Math.Min(high, grid[grid.Length - 1]);
            }
        }
        if (low >= high) throw new InvalidDataException("Aucune plage commune entre les voies cochées et la base.");
        for (int i = 0; i < target.Length; i++)
            target[i] = low + i * (high - low) / (target.Length - 1);
        var samples = new double[spectra.Length][];
        var hits = new System.Collections.Generic.List<Hit>[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            if (spectra[i] != null)
                samples[i] = Interpolate(spectra[i].Axis, spectra[i].Values, target, spectra[i].Segments);
            hits[i] = new System.Collections.Generic.List<Hit>();
        }
        int compared = 0;
        Action<string, string, double[]> compare = (name, source, values) => {
            bool usable = false;
            for (int i = 0; i < samples.Length; i++)
            {
                if (samples[i] == null) continue;
                int points, available;
                double score = Similarity(samples[i], values, out points, out available);
                if (double.IsNaN(score)) continue;
                usable = true;
                var list = hits[i];
                int previous = list.FindIndex(hit => hit.Name == name);
                if (previous >= 0)
                {
                    if (list[previous].Score >= score) continue;
                    list.RemoveAt(previous);
                }
                list.Add(new Hit { Name = name, Source = source, Axis = target, Values = values, Score = score, Points = points, Available = available });
                list.Sort((left, right) => right.Score.CompareTo(left.Score));
                if (list.Count > 3) list.RemoveAt(3);
            }
            if (usable) compared++;
        };
        foreach (var reference in Prepare(root, chemicam, standards, target))
            compare(reference.Name, reference.Source, reference.Values);
        var result = new string[samples.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var text = new System.Text.StringBuilder(standards ? "Mes étalons · classification par plus proche voisin" : chemicam ? "ChemiCam Tokyo · jusqu’à 32 tirs moyennés par acquisition" : "Aalto LASOLIBS · spectres expérimentaux");
            text.AppendFormat("\r\nRéférences comparées : {0:N0} · Score commun · limites {1:F2}–{2:F2} nm", compared, low, high);
            if (details != null && details[i] != null) details[i].Hits = hits[i].ToArray();
            foreach (Hit hit in hits[i])
            {
                // Les profils publics d'un resultat ne partagent pas les tableaux du cache.
                hit.Values = (double[])hit.Values.Clone();
                text.AppendFormat("\r\n{0} · {1:F3} · couverture {2:P0} · {3}", hit.Name, hit.Score,
                    (double)hit.Points / hit.Available, hit.Source);
                hit.Elements = MaterialZone.Elements(root, hit.Name, hit.Source, chemicam, standards);
                if (chemicam)
                    text.Append("\r\n" + DescribeChemiCamSample(root, hit.Name));
            }
            if (hits[i].Count == 0) text.Append("\r\nAucun profil exploitable sur toute cette gamme.");
            else text.Append("\r\nMatériau de la zone : indéterminé. Correspondances à vérifier sur des étalons.");
            result[i] = text.ToString();
        }
        return result;
    }

    static PreparedReference[] Prepare(string root, bool chemicam, bool standards, double[] target)
    {
        var files = new List<string>();
        var sources = new List<string>();
        if (standards)
        {
            if (Directory.Exists(root)) files.AddRange(Directory.GetFiles(root, "*.std"));
        }
        else if (chemicam)
            files.AddRange(Directory.EnumerateFiles(Path.Combine(root, "spectraDB"), "*.csv", SearchOption.AllDirectories));
        else
            foreach (string collection in new[] { "elements", "mineraux" })
            {
                string folder = Path.Combine(root, collection);
                if (!Directory.Exists(folder)) continue;
                foreach (string file in Directory.GetFiles(folder, "*_spectrum.csv"))
                { files.Add(file); sources.Add(collection); }
            }
        var key = new StringBuilder(Path.GetFullPath(root)).Append('|').Append(chemicam).Append('|').Append(standards)
            .Append('|').Append(SearchVersion.Grid(target));
        foreach (string file in files) key.Append('|').Append(SearchVersion.File(file));
        if (chemicam && !standards)
        {
            key.Append('|').Append(SearchVersion.File(Path.Combine(root, "calibrationDB", "ChemiCamF_wavelength_new.txt")));
            key.Append('|').Append(SearchVersion.File(Path.Combine(root, "calibrationDB", "ChemiCamF_wavelength_20151212.txt")));
        }
        return prepared.Get(key.ToString(), () => {
            if (standards)
                return LocalStandards.Read(root).Select(sample => new PreparedReference { Name = sample.Material, Source = sample.Specimen,
                    Values = Interpolate(sample.Axis, sample.Values, target, sample.Segments) }).ToArray();
            if (chemicam)
            {
                var result = new List<PreparedReference>();
                SearchChemiCam(root, target, (name, source, values) => result.Add(new PreparedReference { Name = name, Source = source, Values = values }));
                return result.ToArray();
            }
            return LoadInOrder(files.Count, i => ReadAalto(files[i], sources[i], target)).Where(item => item != null).ToArray();
        });
    }

    static T[] LoadInOrder<T>(int count, Func<int, T> read)
    {
        var values = new T[count];
        var errors = new Exception[count];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Math.Max(1, Environment.ProcessorCount)) }, i => {
            try { values[i] = read(i); } catch (Exception error) { errors[i] = error; }
        });
        // Conserver l'ordre des references, des egalites et des erreurs du parcours initial.
        for (int i = 0; i < errors.Length; i++) if (errors[i] != null) throw errors[i];
        return values;
    }

    static PreparedReference ReadAalto(string file, string collection, double[] target)
    {
        var x = new List<double>(); var y = new List<double>();
        using (var reader = File.OpenText(file))
        {
            if (reader.ReadLine() != "wavelength,spectrum") return null;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                int comma = line.IndexOf(',');
                double nm, intensity;
                if (comma < 0 || !Number(line.Substring(0, comma), out nm) ||
                    !Number(line.Substring(comma + 1), out intensity)) continue;
                if (x.Count > 0 && nm <= x[x.Count - 1]) continue;
                x.Add(nm); y.Add(intensity);
            }
        }
        if (x.Count < 2 || x[0] >= target[target.Length - 1] || x[x.Count - 1] <= target[0]) return null;
        return new PreparedReference { Name = Path.GetFileNameWithoutExtension(file).Replace("_spectrum", ""), Source = collection,
            Values = Interpolate(x.ToArray(), y.ToArray(), target) };
    }

    static string DescribeChemiCamSample(string root, string sample)
    {
        string path = Path.Combine(root, "sampleDB", sample + ".txt");
        if (!File.Exists(path)) return "Référence sans fiche de composition.";
        var composition = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, double>>();
        foreach (string entry in File.ReadAllText(path).Split(';'))
        {
            string[] fields = entry.Trim().Split(',');
            double fraction;
            if (fields.Length != 2 || !System.Text.RegularExpressions.Regex.IsMatch(fields[0], "^[A-Z][a-z]?$") ||
                !Number(fields[1], out fraction) || fraction <= 0) continue;
            composition.Add(new System.Collections.Generic.KeyValuePair<string, double>(fields[0], fraction));
        }
        if (composition.Count == 0) return "Référence sans composition chiffrée exploitable.";
        composition.Sort((left, right) => right.Value.CompareTo(left.Value));
        var parts = new string[Math.Min(composition.Count, 4)];
        for (int i = 0; i < parts.Length; i++)
            parts[i] = string.Format("{0} {1:G4} %", composition[i].Key, composition[i].Value);
        return "Composition publiée de la référence : " + string.Join(" · ", parts);
    }

    static void SearchChemiCam(string root, double[] target, Action<string, string, double[]> compare)
    {
        const int channels = 1024, numberOfShots = 32;
        var grids = ChemiCamGrids(root);
        string spectra = Path.Combine(root, "spectraDB");
        var files = Directory.EnumerateFiles(spectra, "*.csv", SearchOption.AllDirectories).ToArray();
        var batches = LoadInOrder(files.Length, index => {
            string file = files[index];
            var result = new List<PreparedReference>();
            var sums = new[] { new double[channels], new double[channels] };
            var counts = new int[2];
            var parsed = new double[channels];
            using (var stream = File.OpenRead(file))
            using (var reader = new StreamReader(stream))
            {
                long length = stream.Length;
                long lastPosition = -1;
                for (int shot = 0; shot < numberOfShots; shot++)
                {
                    long position = shot * length / numberOfShots;
                    if (position <= lastPosition) continue;
                    stream.Position = position;
                    reader.DiscardBufferedData();
                    if (position != 0) reader.ReadLine();
                    string line = reader.ReadLine();
                    if (line == null) break;
                    lastPosition = position + line.Length;
                    string[] fields = line.Split(',');
                    int offset = fields.Length - channels;
                    int date;
                    if ((offset != 9 && offset != 10) ||
                        !int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out date)) continue;
                    bool valid = true;
                    for (int i = 0; i < channels; i++)
                    {
                        if (!Number(fields[offset + i], out parsed[i])) { valid = false; break; }
                    }
                    if (!valid) continue;
                    int grid = date < 20151212 ? 0 : 1;
                    counts[grid]++;
                    for (int i = 0; i < channels; i++) sums[grid][i] += parsed[i];
                }
            }
            string folder = Path.GetDirectoryName(file);
            string sample = Path.GetFileName(folder);
            string source = folder.Substring(spectra.Length).TrimStart(Path.DirectorySeparatorChar)
                + " / " + Path.GetFileNameWithoutExtension(file);
            for (int grid = 0; grid < grids.Length; grid++)
            {
                double[] wavelengths = grids[grid];
                if (counts[grid] == 0 || wavelengths[0] > target[0] || wavelengths[channels - 1] < target[target.Length - 1]) continue;
                for (int i = 0; i < channels; i++) sums[grid][i] /= counts[grid];
                result.Add(new PreparedReference { Name = sample, Source = source, Values = Interpolate(wavelengths, sums[grid], target) });
            }
            return result;
        });
        foreach (var batch in batches)
            foreach (var reference in batch) compare(reference.Name, reference.Source, reference.Values);
    }

    static double[][] ChemiCamGrids(string root)
    {
        string calibration = Path.Combine(root, "calibrationDB");
        return new[] {
            ReadCalibration(Path.Combine(calibration, "ChemiCamF_wavelength_new.txt"), Spectrum.Pixels / 2),
            ReadCalibration(Path.Combine(calibration, "ChemiCamF_wavelength_20151212.txt"), Spectrum.Pixels / 2)
        };
    }

    static double[] ReadCalibration(string path, int channels)
    {
        string[] lines = File.ReadAllLines(path);
        if (lines.Length != channels) throw new InvalidDataException("Calibration ChemiCam incomplète : " + Path.GetFileName(path));
        var grid = new double[channels];
        for (int i = 0; i < channels; i++)
        {
            if (!Number(lines[i], out grid[i]) || (i > 0 && grid[i] <= grid[i - 1]))
                throw new InvalidDataException("Calibration ChemiCam non monotone : " + Path.GetFileName(path));
        }
        return grid;
    }

    public static double[] Interpolate(double[] x, double[] y, double[] target, int[] segments = null)
    {
        var values = new double[target.Length];
        for (int i = 0, right = 1; i < target.Length; i++)
        {
            while (right < x.Length - 1 && x[right] < target[i]) right++;
            if (target[i] < x[0] || target[i] > x[x.Length - 1])
            {
                values[i] = double.NaN;
                continue;
            }
            if (target[i] == x[right] || target[i] == x[right - 1])
            {
                values[i] = target[i] == x[right] ? y[right] : y[right - 1];
                continue;
            }
            if (segments != null && segments[right] != segments[right - 1])
            {
                values[i] = double.NaN;
                continue;
            }
            double part = (target[i] - x[right - 1]) / (x[right] - x[right - 1]);
            values[i] = y[right - 1] + part * (y[right] - y[right - 1]);
        }
        return values;
    }

    public static double Similarity(double[] measured, double[] reference, out int matched, out int available)
    {
        matched = available = 0;
        double meanX = 0, meanY = 0, varianceX = 0, varianceY = 0, covariance = 0;
        for (int i = 0; i < measured.Length; i++)
        {
            double x = measured[i], y = reference[i];
            if (double.IsNaN(x) || double.IsInfinity(x)) continue;
            available++;
            if (double.IsNaN(y) || double.IsInfinity(y)) continue;
            matched++;
            double dx = x - meanX, dy = y - meanY;
            meanX += dx / matched;
            meanY += dy / matched;
            varianceX += dx * (x - meanX);
            varianceY += dy * (y - meanY);
            covariance += dx * (y - meanY);
        }
        if (matched < 16 || varianceX <= 0 || varianceY <= 0) return double.NaN;
        return covariance / Math.Sqrt(varianceX * varianceY) - 0.25 * (1 - (double)matched / available);
    }

    static bool Number(string raw, out double value)
    {
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && !double.IsNaN(value) && !double.IsInfinity(value);
    }
}

sealed class SpectralZones
{
    const int Features = 128, Components = 6;
    const int ToneBins = 256;
    public readonly Bitmap Image;
    public readonly byte[] Labels;
    public readonly Spectrum[] Means;
    public readonly int[] Counts;
    public MaterialStyle[] Materials { get; private set; }
    byte[] toneValues;
    int[,] toneHistogram;
    bool drawContours;
    readonly SearchCache<SpectralZones> measuredInputs = new SearchCache<SpectralZones>(8);

    SpectralZones(Bitmap image, byte[] labels, Spectrum[] means, int[] counts)
    {
        Image = image;
        Labels = labels;
        Means = means;
        Counts = counts;
        Materials = Enumerable.Repeat(MaterialPalette.Unknown, means.Length).ToArray();
    }

    public SpectralZones Measure(string path, int width, bool zigzag, SpectrumFormat format, bool mirrorX = false)
    {
        string key = SearchVersion.File(path) + "|" + width + "|" + zigzag + "|" + format + "|" + mirrorX;
        return measuredInputs.Get(key, () => MeasureCore(path, width, zigzag, format, mirrorX));
    }

    SpectralZones MeasureCore(string path, int width, bool zigzag, SpectrumFormat format, bool mirrorX)
    {
        int size = Spectrum.RecordSize(format);
        var means = new Spectrum[Means.Length];
        var counts = new int[Means.Length];
        for (int i = 0; i < means.Length; i++) means[i] = new Spectrum();
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
        {
            long total = stream.Length / size;
            if (stream.Length % size != 0) throw new InvalidDataException("Dernier spectre incomplet.");
            var row = new byte[width * size];
            for (int y = 0; y < Image.Height && (long)y * width < total; y++)
            {
                int count = (int)Math.Min(width, total - (long)y * width);
                Read(stream, row, count * size);
                for (int column = 0; column < count; column++)
                {
                    int x = Spectrum.Column(column, y, width, zigzag, mirrorX);
                    int zone = Labels[y * width + x] - 1;
                    if (zone < 0) continue;
                    counts[zone]++;
                    double[] sum = means[zone].Intensity;
                    int start = column * size;
                    if (format == SpectrumFormat.U16 && means[zone].Saturated == null)
                        means[zone].Saturated = new bool[sum.Length];
                    for (int p = 0; p < sum.Length; p++)
                    {
                        double value = Intensity(row, start, format, p);
                        sum[p] += value;
                        if (format == SpectrumFormat.U16 && value == ushort.MaxValue) means[zone].Saturated[p] = true;
                    }
                }
            }
        }
        for (int z = 0; z < means.Length; z++)
        {
            if (counts[z] == 0) continue;
            for (int p = 0; p < Spectrum.Pixels; p++) means[z].Intensity[p] /= counts[z];
            if (format == SpectrumFormat.Sylvain) means[z].Intensity[0] = double.NaN;
        }
        return new SpectralZones(null, null, means, counts);
    }

    public static SpectralZones Build(string path, int width, bool zigzag, SpectrumFormat format, int requestedZones,
        Action<int> progress, bool contours, SifSpectra sif = null, int rowsRequested = 0)
    {
        bool mirrorX = sif == null && WavelengthCalibration.ReverseColumns(path);
        int pixels = sif == null ? Spectrum.Pixels : sif.Axis.Length;
        int size = sif == null ? Spectrum.RecordSize(format) : checked(pixels * sizeof(float));
        long offset = sif == null ? 0 : sif.DataOffset;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536))
        {
            long total = sif == null ? stream.Length / size : sif.Count;
            if (total == 0 || (sif == null && stream.Length % size != 0))
                throw new InvalidDataException("Le fichier ne contient pas un nombre entier de spectres.");
            long rows = Spectrum.MapHeight(total, width, rowsRequested);
            if (width * rows > 64000000 || (long)width * size > 128 * 1024 * 1024)
                throw new InvalidDataException("Les dimensions dépassent la capacité de cette carte.");
            int height = (int)rows;
            int trainingCount = (int)Math.Min(4096, total);
            var sample = new double[trainingCount][];
            var bins = new double[Features];
            var raw = new byte[size];
            for (int i = 0; i < trainingCount; i++)
            {
                stream.Position = offset + (i * total / trainingCount) * size;
                Read(stream, raw, size);
                sample[i] = new double[Features];
                Extract(raw, 0, format, pixels, bins, sample[i]);
            }

            var mean = new double[Features];
            foreach (double[] vector in sample)
                for (int j = 0; j < Features; j++) mean[j] += vector[j] / trainingCount;
            var axes = FitPca(sample, mean);
            var training = new double[trainingCount][];
            for (int i = 0; i < trainingCount; i++)
            {
                training[i] = new double[Components];
                Project(sample[i], mean, axes, training[i]);
            }
            var centers = FitClusters(training, Math.Min(requestedZones, trainingCount));
            progress(15);

            stream.Position = offset;
            var row = format == SpectrumFormat.U16 && sif == null ? null : new byte[width * size];
            var labels = new byte[width * height];
            var tones = new byte[labels.Length];
            var colors = new int[width];
            var means = new Spectrum[centers.Length];
            var counts = new int[centers.Length];
            var histogram = new int[centers.Length, ToneBins];
            for (int i = 0; i < means.Length; i++) means[i] = new Spectrum(pixels);
            var features = new double[Features];
            var projected = new double[Components];
            var image = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            try
            {
                var bits = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, image.PixelFormat);
                try
                {
                    if (format == SpectrumFormat.U16 && sif == null)
                        ClassifyU16(path, total, width, zigzag, mirrorX, mean, axes, centers, labels, tones,
                            means, counts, histogram, progress);
                    else for (int y = 0; y < height; y++)
                    {
                        int spectra = (int)Math.Max(0, Math.Min(width, total - (long)y * width));
                        Read(stream, row, spectra * size);
                        for (int column = 0; column < spectra; column++)
                        {
                            int start = column * size;
                            Extract(row, start, format, pixels, bins, features);
                            Project(features, mean, axes, projected);
                            int zone = Nearest(projected, centers);
                            counts[zone]++;
                            double signal = 0;
                            for (int p = 0; p < pixels; p++)
                            {
                                double intensity = Intensity(row, start, format, p);
                                means[zone].Intensity[p] += intensity;
                                signal += Math.Max(0, intensity);
                            }
                            int x = Spectrum.Column(column, y, width, zigzag, mirrorX);
                            int pixel = y * width + x;
                            int tone = (int)Math.Min(ToneBins - 1, 24 * Math.Log(1 + signal / pixels));
                            labels[pixel] = (byte)(zone + 1);
                            tones[pixel] = (byte)tone;
                            histogram[zone, tone]++;
                        }
                        if ((y + 1) % 16 == 0 || y + 1 == height) progress(15 + (y + 1) * 80 / height);
                    }
                    var shade = new int[centers.Length, ToneBins];
                    for (int zone = 0; zone < centers.Length; zone++)
                    {
                        int low = Percentile(histogram, zone, counts[zone], 0.05);
                        int high = Percentile(histogram, zone, counts[zone], 0.95);
                        for (int tone = 0; tone < ToneBins; tone++)
                        {
                            double level = high <= low ? 0.5 : Math.Max(0, Math.Min(1, (double)(tone - low) / (high - low)));
                            shade[zone, tone] = Shade(MaterialPalette.Unknown.Color, 0.78 + 0.44 * level);
                        }
                    }
                    for (int y = 0; y < height; y++)
                    {
                        for (int x = 0; x < width; x++)
                        {
                            int pixel = y * width + x;
                            int zone = labels[pixel] - 1;
                            colors[x] = zone < 0 ? 0 : shade[zone, tones[pixel]];
                            if (contours && zone >= 0 &&
                                ((x + 1 < width && DifferentZone(labels, pixel, pixel + 1)) ||
                                 (y + 1 < height && DifferentZone(labels, pixel, pixel + width))))
                                colors[x] = 0x24292E;
                        }
                        Marshal.Copy(colors, 0, IntPtr.Add(bits.Scan0, y * bits.Stride), width);
                    }
                    progress(100);
                }
                finally { image.UnlockBits(bits); }
                for (int i = 0; i < means.Length; i++)
                {
                    if (counts[i] == 0) continue;
                    for (int p = 0; p < pixels; p++) means[i].Intensity[p] /= counts[i];
                    if (format == SpectrumFormat.Sylvain) means[i].Intensity[0] = double.NaN;
                }
                return new SpectralZones(image, labels, means, counts) {
                    toneValues = tones, toneHistogram = histogram, drawContours = contours };
            }
            catch { image.Dispose(); throw; }
        }
    }

    public void ApplyMaterials(MaterialStyle[] materials)
    {
        if (materials != null && materials.Length != Means.Length) throw new ArgumentException("Nombre de couleurs incompatible.");
        Materials = materials == null ? Enumerable.Repeat(MaterialPalette.Unknown, Means.Length).ToArray() : (MaterialStyle[])materials.Clone();
        if (Image == null || toneValues == null) return;
        var shade = new int[Means.Length, ToneBins];
        for (int zone = 0; zone < Means.Length; zone++)
        {
            int low = Percentile(toneHistogram, zone, Counts[zone], .05);
            int high = Percentile(toneHistogram, zone, Counts[zone], .95);
            for (int tone = 0; tone < ToneBins; tone++)
            {
                double level = high <= low ? .5 : Math.Max(0, Math.Min(1, (double)(tone-low)/(high-low)));
                shade[zone,tone] = Shade(Materials[zone].Color, .78 + .44*level);
            }
        }
        var bits = Image.LockBits(new Rectangle(0,0,Image.Width,Image.Height), ImageLockMode.WriteOnly, Image.PixelFormat);
        try
        {
            var colors = new int[Image.Width];
            for (int y = 0; y < Image.Height; y++)
            {
                for (int x = 0; x < Image.Width; x++)
                {
                    int pixel = y*Image.Width+x, zone = Labels[pixel]-1;
                    colors[x] = zone < 0 ? 0 : shade[zone,toneValues[pixel]];
                    if (drawContours && zone >= 0 && ((x+1<Image.Width && DifferentZone(Labels,pixel,pixel+1)) ||
                        (y+1<Image.Height && DifferentZone(Labels,pixel,pixel+Image.Width)))) colors[x] = 0x24292E;
                }
                Marshal.Copy(colors,0,IntPtr.Add(bits.Scan0,y*bits.Stride),colors.Length);
            }
        }
        finally { Image.UnlockBits(bits); }
    }

    // Un lecteur sequentiel et deux tampons bornes : le disque prepare le bloc suivant
    // pendant que les coeurs CPU classent le bloc courant.
    static void ClassifyU16(string path, long total, int width, bool zigzag, bool mirrorX, double[] mean,
        double[][] axes, double[][] centers, byte[] labels, byte[] tones, Spectrum[] means,
        int[] counts, int[,] histogram, Action<int> progress)
    {
        int size = Spectrum.RecordSize(SpectrumFormat.U16);
        int recordsPerBlock = Math.Min(4096, Math.Max(1, (16 * 1024 * 1024) / size));
        var current = new byte[recordsPerBlock * size];
        var next = new byte[current.Length];
        int workerCount = Math.Min(8, Math.Max(1, Environment.ProcessorCount));
        var workers = new U16Classifier[workerCount];
        for (int i = 0; i < workers.Length; i++) workers[i] = new U16Classifier(centers.Length);
        var options = new ParallelOptions { MaxDegreeOfParallelism = workerCount };
        int lastProgress = 15;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            1024 * 1024, FileOptions.SequentialScan))
        {
            int records = (int)Math.Min(recordsPerBlock, total);
            Read(stream, current, records * size);
            for (long first = 0; first < total;)
            {
                long following = first + records;
                int nextRecords = (int)Math.Min(recordsPerBlock, total - following);
                byte[] pendingBuffer = next;
                Task pendingRead = nextRecords == 0 ? null : Task.Run(() => Read(stream, pendingBuffer, nextRecords * size));
                try
                {
                    byte[] block = current;
                    int blockFirst = checked((int)first), blockRecords = records;
                    Parallel.For(0, workerCount, options, worker => {
                        int begin = blockRecords * worker / workerCount;
                        int end = blockRecords * (worker + 1) / workerCount;
                        workers[worker].Process(block, begin, end, size, blockFirst, width, zigzag, mirrorX,
                            mean, axes, centers, labels, tones);
                    });
                }
                finally
                {
                    // Aucun acces au flux apres sa fermeture, meme si un calcul echoue.
                    if (pendingRead != null) pendingRead.GetAwaiter().GetResult();
                }
                first = following;
                records = nextRecords;
                byte[] spare = current; current = next; next = spare;
                int value = 15 + (int)(first * 80 / total);
                if (value != lastProgress) { progress(value); lastProgress = value; }
            }
        }
        // Les sommes U16 restent des entiers exacts en double (meme a 64 M de points).
        // Leur reduction parallele conserve donc exactement les moyennes precedentes.
        foreach (var worker in workers)
            for (int zone = 0; zone < means.Length; zone++)
            {
                counts[zone] += worker.Counts[zone];
                if (means[zone].Saturated == null) means[zone].Saturated = new bool[Spectrum.Pixels];
                for (int p = 0; p < Spectrum.Pixels; p++)
                {
                    means[zone].Intensity[p] += worker.Sums[zone][p];
                    means[zone].Saturated[p] |= worker.Saturated[zone][p];
                }
                for (int tone = 0; tone < ToneBins; tone++) histogram[zone, tone] += worker.Histogram[zone, tone];
            }
    }

    sealed class U16Classifier
    {
        public readonly double[][] Sums;
        public readonly bool[][] Saturated;
        public readonly int[] Counts;
        public readonly int[,] Histogram;
        readonly double[] bins = new double[Features], features = new double[Features], projected = new double[Components];
        readonly ushort[] decoded = new ushort[Spectrum.Pixels];

        public U16Classifier(int zones)
        {
            Saturated = Enumerable.Range(0, zones).Select(i => new bool[Spectrum.Pixels]).ToArray();
            Sums = new double[zones][];
            for (int i = 0; i < zones; i++) Sums[i] = new double[Spectrum.Pixels];
            Counts = new int[zones]; Histogram = new int[zones, ToneBins];
        }

        public void Process(byte[] raw, int begin, int end, int size, int first, int width, bool zigzag, bool mirrorX,
            double[] mean, double[][] axes, double[][] centers, byte[] labels, byte[] tones)
        {
            double[] a0 = axes[0], a1 = axes[1], a2 = axes[2], a3 = axes[3], a4 = axes[4], a5 = axes[5];
            for (int record = begin; record < end; record++)
            {
                int cursor = record * size;
                double signal = 0;
                // 2048 canaux / 128 bandes = 16 canaux par bande. Decoder une seule fois.
                for (int band = 0; band < Features; band++)
                {
                    double sum = 0;
                    int limit = (band + 1) * (Spectrum.Pixels / Features);
                    for (int p = band * (Spectrum.Pixels / Features); p < limit; p++)
                    {
                        int value = raw[cursor] | (raw[cursor + 1] << 8);
                        cursor += 2;
                        decoded[p] = (ushort)value;
                        sum += value;
                    }
                    bins[band] = sum / (Spectrum.Pixels / Features);
                    signal += sum;
                }
                NormalizeFeatures(bins, features);
                double d0 = 0, d1 = 0, d2 = 0, d3 = 0, d4 = 0, d5 = 0;
                for (int i = 0; i < Features; i++)
                {
                    double value = features[i] - mean[i];
                    d0 += value * a0[i]; d1 += value * a1[i]; d2 += value * a2[i];
                    d3 += value * a3[i]; d4 += value * a4[i]; d5 += value * a5[i];
                }
                projected[0] = d0; projected[1] = d1; projected[2] = d2;
                projected[3] = d3; projected[4] = d4; projected[5] = d5;
                int zone = Nearest(projected, centers);
                Counts[zone]++;
                double[] sumSpectrum = Sums[zone];
                var saturation = Saturated[zone];
                for (int p = 0; p < decoded.Length; p++)
                {
                    sumSpectrum[p] += decoded[p];
                    if (decoded[p] == ushort.MaxValue) saturation[p] = true;
                }
                int n = first + record, y = n / width, column = n % width;
                int x = Spectrum.Column(column, y, width, zigzag, mirrorX);
                int pixel = y * width + x;
                int tone = (int)Math.Min(ToneBins - 1, 24 * Math.Log(1 + signal / Spectrum.Pixels));
                labels[pixel] = (byte)(zone + 1);
                tones[pixel] = (byte)tone;
                Histogram[zone, tone]++;
            }
        }
    }

    static bool DifferentZone(byte[] labels, int pixel, int neighbor)
    {
        return labels[neighbor] != 0 && labels[neighbor] != labels[pixel];
    }

    static int Percentile(int[,] histogram, int zone, int count, double fraction)
    {
        int target = Math.Max(1, (int)Math.Ceiling(count * fraction));
        for (int tone = 0; tone < ToneBins; tone++)
        {
            target -= histogram[zone, tone];
            if (target <= 0) return tone;
        }
        return 0;
    }

    static int Shade(int color, double brightness)
    {
        int red = Math.Min(255, (int)Math.Round(((color >> 16) & 255) * brightness));
        int green = Math.Min(255, (int)Math.Round(((color >> 8) & 255) * brightness));
        int blue = Math.Min(255, (int)Math.Round((color & 255) * brightness));
        return (red << 16) | (green << 8) | blue;
    }

    static void Extract(byte[] raw, int start, SpectrumFormat format, int pixels, double[] bins, double[] output)
    {
        for (int i = 0; i < Features; i++)
        {
            int first = (int)((long)i * pixels / Features);
            int end = Math.Max(first + 1, (int)((long)(i + 1) * pixels / Features));
            double sum = 0;
            for (int p = first; p < end; p++) sum += Intensity(raw, start, format, p);
            bins[i] = sum / (end - first);
        }
        NormalizeFeatures(bins, output);
    }

    static void NormalizeFeatures(double[] bins, double[] output)
    {
        double energy = 0;
        for (int i = 0; i < Features; i++)
        {
            double background = Math.Min(bins[Math.Max(0, i - 2)], bins[Math.Min(Features - 1, i + 2)]);
            double value = Math.Sqrt(Math.Max(0, bins[i] - background));
            output[i] = value;
            energy += value * value;
        }
        if (energy > 0)
        {
            double scale = 1 / Math.Sqrt(energy);
            for (int i = 0; i < Features; i++) output[i] *= scale;
        }
    }

    static double[][] FitPca(double[][] sample, double[] mean)
    {
        var covariance = new double[Features, Features];
        foreach (double[] vector in sample)
            for (int i = 0; i < Features; i++)
                for (int j = 0; j <= i; j++) covariance[i, j] += (vector[i] - mean[i]) * (vector[j] - mean[j]);
        for (int i = 0; i < Features; i++)
            for (int j = 0; j < i; j++) covariance[j, i] = covariance[i, j];
        var axes = new double[Components][];
        var random = new Random(41);
        for (int c = 0; c < Components; c++)
        {
            var axis = new double[Features];
            var next = new double[Features];
            for (int i = 0; i < Features; i++) axis[i] = random.NextDouble() - 0.5;
            for (int step = 0; step < 32; step++)
            {
                Array.Clear(next, 0, Features);
                for (int i = 0; i < Features; i++)
                    for (int j = 0; j < Features; j++) next[i] += covariance[i, j] * axis[j];
                for (int k = 0; k < c; k++)
                {
                    double dot = 0;
                    for (int i = 0; i < Features; i++) dot += next[i] * axes[k][i];
                    for (int i = 0; i < Features; i++) next[i] -= dot * axes[k][i];
                }
                double norm = 0;
                for (int i = 0; i < Features; i++) norm += next[i] * next[i];
                norm = Math.Sqrt(norm);
                if (norm < 1e-10) { Array.Clear(axis, 0, Features); break; }
                for (int i = 0; i < Features; i++) axis[i] = next[i] / norm;
            }
            axes[c] = axis;
        }
        return axes;
    }

    static double[][] FitClusters(double[][] sample, int k)
    {
        var centers = new double[k][];
        var random = new Random(42);
        centers[0] = (double[])sample[random.Next(sample.Length)].Clone();
        var weights = new double[sample.Length];
        for (int c = 1; c < k; c++)
        {
            double total = 0;
            for (int i = 0; i < sample.Length; i++)
            {
                double weight = Distance(sample[i], centers[c - 1]);
                weights[i] = c == 1 ? weight : Math.Min(weights[i], weight);
                total += weights[i];
            }
            double draw = random.NextDouble() * total;
            int index = 0;
            while (index < sample.Length - 1 && (draw -= weights[index]) > 0) index++;
            centers[c] = (double[])sample[index].Clone();
        }
        for (int step = 0; step < 35; step++)
        {
            var sums = new double[k, Components];
            var counts = new int[k];
            foreach (double[] vector in sample)
            {
                int c = Nearest(vector, centers);
                counts[c]++;
                for (int i = 0; i < Components; i++) sums[c, i] += vector[i];
            }
            for (int c = 0; c < k; c++)
                if (counts[c] > 0)
                    for (int i = 0; i < Components; i++) centers[c][i] = sums[c, i] / counts[c];
        }
        return centers;
    }

    static void Project(double[] features, double[] mean, double[][] axes, double[] result)
    {
        for (int c = 0; c < Components; c++)
        {
            double dot = 0;
            for (int i = 0; i < Features; i++) dot += (features[i] - mean[i]) * axes[c][i];
            result[c] = dot;
        }
    }

    static int Nearest(double[] vector, double[][] centers)
    {
        int nearest = 0;
        double best = Distance(vector, centers[0]);
        for (int i = 1; i < centers.Length; i++)
        {
            double distance = Distance(vector, centers[i]);
            if (distance < best) { nearest = i; best = distance; }
        }
        return nearest;
    }

    static double Distance(double[] left, double[] right)
    {
        double distance = 0;
        for (int i = 0; i < left.Length; i++) { double d = left[i] - right[i]; distance += d * d; }
        return distance;
    }

    static double Intensity(byte[] raw, int start, SpectrumFormat format, int p)
    {
        if (format == SpectrumFormat.U16) return BitConverter.ToUInt16(raw, start + p * 2);
        if (format == SpectrumFormat.Sylvain && p == 0) return 0;
        double value = format == SpectrumFormat.Sif ? BitConverter.ToSingle(raw, start + p * 4)
            : BitConverter.ToDouble(raw, start + p * 8);
        return double.IsNaN(value) || double.IsInfinity(value) ? 0 : value;
    }

    static void Read(Stream stream, byte[] bytes, int length)
    {
        for (int offset = 0; offset < length;)
        {
            int read = stream.Read(bytes, offset, length - offset);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }
}

sealed class CalibratedInput
{
    public string Path, Name;
    public double[] Wavelengths;
    public int[] PixelOrder;
}

static class RgbSurfaceMap
{
    static double[] CombinedEdges(CalibratedInput[] inputs)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var input in inputs)
        {
            low = Math.Min(low, input.Wavelengths[0]);
            high = Math.Max(high, input.Wavelengths[Spectrum.Pixels - 1]);
        }
        return new[] { low, low + (high - low) / 3, low + 2 * (high - low) / 3, high };
    }

    public static string Describe(CalibratedInput[] inputs)
    {
        if (inputs.Length == 0) return "Cochez au moins une voie.";
        double[] edges = CombinedEdges(inputs);
        return string.Format("Bleu : {0:F2}–{1:F2} · Vert : {1:F2}–{2:F2} · Rouge : {2:F2}–{3:F2} nm\r\n" +
            "Calcul sur les points mesurés des voies cochées", edges[0], edges[1], edges[2], edges[3]);
    }

    public static Bitmap BuildCombined(string geometryPath, CalibratedInput[] inputs, int width, bool zigzag,
        SpectrumFormat format, Action<int> progress)
    {
        if (inputs.Length == 0) throw new InvalidDataException("Cochez au moins une voie pour afficher la carte RGB.");
        int size = Spectrum.RecordSize(format);
        long length = new FileInfo(geometryPath).Length;
        long total = length / size;
        if (total == 0 || length % size != 0) throw new InvalidDataException("Taille du fichier de cartographie invalide.");
        long height = (total - 1) / width + 1;
        if (width * height > 64000000 || (long)width * size > 128 * 1024 * 1024)
            throw new InvalidDataException("Les dimensions dépassent la capacité de cette carte.");
        double[] edges = CombinedEdges(inputs);
        var limits = new int[inputs.Length, 4];
        var streams = new FileStream[inputs.Length];
        var counts = new long[inputs.Length];
        var mirrors = inputs.Select(item => WavelengthCalibration.ReverseColumns(item.Path)).ToArray();
        var sample = new byte[size];
        var sums = new double[3];
        var samples = new int[3];
        try
        {
            for (int c = 0; c < inputs.Length; c++)
            {
                var axis = inputs[c].Wavelengths;
                limits[c, 0] = format == SpectrumFormat.Sylvain ? 1 : 0;
                limits[c, 3] = Spectrum.Pixels;
                for (int b = 1; b < 3; b++)
                {
                    int index = Array.BinarySearch(axis, edges[b]);
                    limits[c, b] = Math.Max(limits[c, 0], index < 0 ? ~index : index);
                }
                streams[c] = new FileStream(inputs[c].Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
                if (streams[c].Length % size != 0) throw new InvalidDataException("Dernier spectre incomplet : " + inputs[c].Name);
                counts[c] = streams[c].Length / size;
            }
            var levels = new[] { new System.Collections.Generic.List<double>(), new System.Collections.Generic.List<double>(),
                new System.Collections.Generic.List<double>() };
            int sampleCount = (int)Math.Min(total, 1024);
            for (int i = 0; i < sampleCount; i++)
            {
                long index = i * total / sampleCount;
                Array.Clear(sums, 0, 3);
                Array.Clear(samples, 0, 3);
                for (int c = 0; c < inputs.Length; c++)
                {
                    long channelIndex = Spectrum.Index((int)(index % width), (int)(index / width), width, false, mirrors[c]);
                    if (channelIndex >= counts[c]) continue;
                    streams[c].Position = channelIndex * size;
                    Read(streams[c], sample, size);
                    Accumulate(sample, 0, format, limits, c, sums, samples, 0);
                }
                for (int b = 0; b < 3; b++)
                    if (samples[b] > 0) levels[b].Add(sums[b] / samples[b]);
            }
            var low = new double[3];
            var high = new double[3];
            for (int b = 0; b < 3; b++)
            {
                if (levels[b].Count == 0) continue;
                levels[b].Sort();
                int last = levels[b].Count - 1;
                low[b] = levels[b][last * 2 / 100];
                high[b] = levels[b][(last * 98 + 99) / 100];
            }
            foreach (var stream in streams) stream.Position = 0;
            progress(10);
            var row = new byte[width * size];
            var colors = new int[width];
            var rowSums = new double[width * 3];
            var rowSamples = new int[width * 3];
            var bitmap = new Bitmap(width, (int)height, PixelFormat.Format32bppRgb);
            try
            {
                var bits = bitmap.LockBits(new Rectangle(0, 0, width, (int)height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
                try
                {
                    for (int y = 0; y < height; y++)
                    {
                        Array.Clear(rowSums, 0, rowSums.Length);
                        Array.Clear(rowSamples, 0, rowSamples.Length);
                        for (int c = 0; c < inputs.Length; c++)
                        {
                            int n = (int)Math.Max(0, Math.Min(width, Math.Min(total, counts[c]) - (long)y * width));
                            Read(streams[c], row, n * size);
                            for (int column = 0; column < n; column++)
                            {
                                int aligned = Spectrum.Column(column, y, width, false, mirrors[c]);
                                Accumulate(row, column * size, format, limits, c, rowSums, rowSamples, aligned * 3);
                            }
                        }
                        for (int column = 0; column < width; column++)
                        {
                            int color = 0;
                            for (int b = 0; b < 3; b++)
                            {
                                int k = column * 3 + b;
                                if (rowSamples[k] == 0) continue;
                                double v = rowSums[k] / rowSamples[k];
                                double ratio = high[b] > low[b] ? (v - low[b]) / (high[b] - low[b]) : (v > 0 ? 0.5 : 0);
                                color |= (int)Math.Round(255 * Math.Max(0, Math.Min(1, ratio))) << (8 * b);
                            }
                            colors[zigzag && y % 2 != 0 ? width - 1 - column : column] = color;
                        }
                        Marshal.Copy(colors, 0, IntPtr.Add(bits.Scan0, y * bits.Stride), width);
                        if ((y + 1) % 16 == 0 || y + 1 == height) progress(10 + (y + 1) * 90 / (int)height);
                    }
                }
                finally { bitmap.UnlockBits(bits); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
        finally
        {
            foreach (var stream in streams) if (stream != null) stream.Dispose();
        }
    }

    static void Accumulate(byte[] raw, int start, SpectrumFormat format, int[,] limits, int channel,
        double[] sums, int[] samples, int offset)
    {
        for (int b = 0; b < 3; b++)
        {
            int first = limits[channel, b], last = limits[channel, b + 1];
            if (first == last) continue;
            sums[offset + b] += Mean(raw, start, format, first, last) * (last - first);
            samples[offset + b] += last - first;
        }
    }
    public static string Describe(double[] wavelengths)
    {
        int[] limits = Bands(wavelengths);
        if (wavelengths == null)
            return string.Format("Bleu : pixels 0–{0} · Vert : {1}–{2} · Rouge : {3}–2047",
                limits[1] - 1, limits[1], limits[2] - 1, limits[2]);
        return string.Format("Bleu : {0:F2}–{1:F2} nm · Vert : {2:F2}–{3:F2} nm\r\nRouge : {4:F2}–{5:F2} nm",
            wavelengths[0], wavelengths[limits[1] - 1], wavelengths[limits[1]], wavelengths[limits[2] - 1],
            wavelengths[limits[2]], wavelengths[Spectrum.Pixels - 1]);
    }

    static int[] Bands(double[] wavelengths, int pixels = Spectrum.Pixels)
    {
        int[] limits = { 0, (pixels + 1) / 3, (2 * pixels + 1) / 3, pixels };
        if (wavelengths == null || wavelengths[pixels - 1] <= wavelengths[0]) return limits;
        double span = wavelengths[pixels - 1] - wavelengths[0];
        for (int band = 1; band < 3; band++)
        {
            double edge = wavelengths[0] + band * span / 3;
            int index = Array.BinarySearch(wavelengths, edge);
            if (index < 0) index = ~index;
            limits[band] = Math.Max(limits[band - 1] + 1, Math.Min(pixels - (3 - band), index));
        }
        return limits;
    }

    public static void Save(string input, string output, int width, bool zigzag, SpectrumFormat format, double[] wavelengths, Action<int> progress)
    {
        using (var bitmap = Build(input, width, zigzag, format, wavelengths, progress))
            bitmap.Save(output, ImageFormat.Png);
    }

    public static Bitmap Build(string input, int width, bool zigzag, SpectrumFormat format, double[] wavelengths,
        Action<int> progress, SifSpectra sif = null, int rowsRequested = 0)
    {
        int pixels = sif == null ? Spectrum.Pixels : sif.Axis.Length;
        if (pixels < 3) throw new InvalidDataException("La carte RGB nécessite au moins trois points par spectre.");
        bool mirrorX = sif == null && WavelengthCalibration.ReverseColumns(input);
        int recordSize = sif == null ? Spectrum.RecordSize(format) : checked(pixels * sizeof(float));
        long offset = sif == null ? 0 : sif.DataOffset;
        using (var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.SequentialScan))
        {
            long count = sif == null ? stream.Length / recordSize : sif.Count;
            if (count == 0 || (sif == null && stream.Length % recordSize != 0))
                throw new InvalidDataException("Le fichier ne contient pas un nombre entier de spectres.");
            long rows = Spectrum.MapHeight(count, width, rowsRequested);
            if ((long)width * rows > 64000000 || (long)width * recordSize > 128 * 1024 * 1024)
                throw new InvalidDataException("Les dimensions dépassent la capacité de cette carte.");

            int[] limits = Bands(wavelengths, pixels);
            int sampleCount = (int)Math.Min(count, 2048);
            var sample = new byte[recordSize];
            var levels = new[] { new double[sampleCount], new double[sampleCount], new double[sampleCount] };
            for (int i = 0; i < sampleCount; i++)
            {
                stream.Position = offset + (i * count / sampleCount) * recordSize;
                Read(stream, sample, recordSize);
                for (int band = 0; band < 3; band++)
                    levels[band][i] = Mean(sample, 0, format, limits[band], limits[band + 1]);
            }
            var low = new double[3];
            var high = new double[3];
            for (int band = 0; band < 3; band++)
            {
                Array.Sort(levels[band]);
                low[band] = levels[band][(sampleCount - 1) * 2 / 100];
                high[band] = levels[band][((sampleCount - 1) * 98 + 99) / 100];
            }
            stream.Position = offset;
            if (progress != null) progress(10);

            int height = (int)rows;
            var raw = new byte[width * recordSize];
            var colors = new int[width];
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
            try
            {
                var bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
                try
                {
                    for (int y = 0; y < height; y++)
                    {
                        int spectra = (int)Math.Max(0, Math.Min(width, count - (long)y * width));
                        int length = spectra * recordSize;
                        Read(stream, raw, length);
                        Array.Clear(colors, 0, width);
                        for (int column = 0; column < spectra; column++)
                        {
                            int start = column * recordSize;
                            int x = Spectrum.Column(column, y, width, zigzag, mirrorX);
                            int color = 0;
                            for (int band = 0; band < 3; band++)
                            {
                                double intensity = Mean(raw, start, format, limits[band], limits[band + 1]);
                                double scaled = high[band] > low[band]
                                    ? (intensity - low[band]) / (high[band] - low[band])
                                    : (intensity > 0 ? 0.5 : 0);
                                int channel = (int)Math.Round(255 * Math.Max(0, Math.Min(1, scaled)));
                                color |= channel << (8 * band);
                            }
                            colors[x] = color;
                        }
                        Marshal.Copy(colors, 0, IntPtr.Add(bits.Scan0, y * bits.Stride), width);
                        if (progress != null && ((y + 1) % 64 == 0 || y + 1 == height))
                            progress(10 + (y + 1) * 90 / height);
                    }
                }
                finally { bitmap.UnlockBits(bits); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }
    }

    static double Mean(byte[] data, int start, SpectrumFormat format, int first, int end)
    {
        if (format == SpectrumFormat.Sylvain) first = Math.Max(first, 1);
        double mean = 0;
        for (int p = first; p < end; p++)
        {
            double value = format == SpectrumFormat.U16 ? BitConverter.ToUInt16(data, start + p * 2)
                : format == SpectrumFormat.Sif ? BitConverter.ToSingle(data, start + p * 4)
                : BitConverter.ToDouble(data, start + p * 8);
            if (!double.IsNaN(value) && !double.IsInfinity(value)) mean += value / (end - first);
        }
        return mean;
    }

    static void Read(Stream stream, byte[] raw, int length)
    {
        for (int received = 0; received < length;)
        {
            int read = stream.Read(raw, received, length - received);
            if (read == 0) throw new EndOfStreamException();
            received += read;
        }
    }
}

sealed class Spectrum
{
    public const int Pixels = 2048;
    public readonly double[] Intensity;
    public bool[] Saturated;
    public uint Timestamp;

    public Spectrum(int pixels = Pixels) { Intensity = new double[pixels]; }

    public static int RecordSize(SpectrumFormat format)
    {
        return format == SpectrumFormat.U16 ? Pixels * 2 + 4 : Pixels * 8;
    }

    public static int Column(int x, int y, int width, bool zigzag, bool mirrorX = false)
    {
        bool reverseRow = zigzag && y % 2 != 0;
        return reverseRow ^ mirrorX ? width - 1 - x : x;
    }

    public static long Index(int x, int y, int width, bool zigzag, bool mirrorX = false)
    {
        return (long)y * width + Column(x, y, width, zigzag, mirrorX);
    }

    public static long MapHeight(long count, int width, int rowsRequested)
    {
        long needed = (count - 1) / width + 1;
        if (rowsRequested == 0) return needed;
        if (rowsRequested < needed)
            throw new InvalidDataException(string.Format(
                "Avec X = {0:N0}, il faut au moins {1:N0} lignes pour placer les {2:N0} spectres.", width, needed, count));
        return rowsRequested;
    }

    public static Spectrum Read(BinaryReader reader, long index, SpectrumFormat format)
    {
        int size = RecordSize(format);
        if (index < 0 || index >= reader.BaseStream.Length / size)
            throw new EndOfStreamException("Ce point ne contient pas de spectre complet.");

        reader.BaseStream.Position = index * size;
        var spectrum = new Spectrum();
        if (format == SpectrumFormat.U16)
        {
            for (int i = 0; i < Pixels; i++)
                spectrum.Intensity[i] = reader.ReadUInt16();
            spectrum.Timestamp = reader.ReadUInt32();
        }
        else
        {
            spectrum.Timestamp = reader.ReadUInt32();
            reader.ReadUInt32();
            spectrum.Intensity[0] = double.NaN;
            for (int i = 1; i < Pixels; i++)
                spectrum.Intensity[i] = reader.ReadDouble();
        }
        return spectrum;
    }
}

sealed class SpectrumTrace
{
    public Spectrum Data;
    public double[] Wavelengths;
    public Color Color;
}

sealed class SpectrumPlot : Control
{
    public Spectrum Data;
    public Spectrum ZoneMean;
    public double[] Wavelengths;
    public SpectrumTrace[] Combined;
    public string HorizontalAxisLabel;

    public SpectrumPlot()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.White;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var plot = new Rectangle(78, 20, ClientSize.Width - 108, ClientSize.Height - 75);
        if (plot.Width <= 0 || plot.Height <= 0) return;

        double maximum = 1;
        double minimum = 0;
        var traces = new System.Collections.Generic.List<SpectrumTrace>();
        if (Combined != null) traces.AddRange(Combined);
        else if (Data != null) traces.Add(new SpectrumTrace { Data = Data, Wavelengths = Wavelengths, Color = Color.RoyalBlue });
        if (ZoneMean != null && (Combined == null || Combined.Length > 0) &&
            (Combined == null || Array.Exists(Combined, trace => trace.Wavelengths == Wavelengths)))
            traces.Add(new SpectrumTrace { Data = ZoneMean, Wavelengths = Wavelengths, Color = Color.DarkOrange });
        if (traces.Count == 0)
        {
            TextRenderer.DrawText(e.Graphics, "Le spectre du point sélectionné apparaîtra ici.",
                Font, Rectangle.Inflate(ClientRectangle, -12, -12), ReaderTheme.Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        foreach (SpectrumTrace trace in traces)
        {
            foreach (double value in trace.Data.Intensity)
            {
                if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                maximum = Math.Max(maximum, value);
                minimum = Math.Min(minimum, value);
            }
        }

        Graphics g = e.Graphics;
        int yTicks = Math.Max(1, Math.Min(5, plot.Height / (Font.Height + 4)));
        for (int tick = 0; tick <= yTicks; tick++)
        {
            double fraction = tick / (double)yTicks;
            float y = plot.Bottom - (float)(fraction * plot.Height);
            string label = (minimum * (1 - fraction) + maximum * fraction).ToString("G5");
            g.DrawLine(Pens.Gainsboro, plot.Left, y, plot.Right, y);
            g.DrawString(label, Font, Brushes.Black, plot.Left - 8 - g.MeasureString(label, Font).Width, y - Font.Height / 2f);
        }
        double xMin = Wavelengths == null ? 0 : Wavelengths[0];
        double xMax = Wavelengths == null ? Math.Max(1, (Data == null ? Spectrum.Pixels : Data.Intensity.Length) - 1)
            : Wavelengths[Wavelengths.Length - 1];
        if (Wavelengths != null && xMin > xMax)
        {
            double first = xMin;
            xMin = xMax;
            xMax = first;
        }
        if (Combined != null && Combined.Length > 0)
        {
            xMin = double.PositiveInfinity;
            xMax = double.NegativeInfinity;
            foreach (SpectrumTrace trace in Combined)
            {
                xMin = Math.Min(xMin, trace.Wavelengths[0]);
                xMax = Math.Max(xMax, trace.Wavelengths[Spectrum.Pixels - 1]);
            }
        }
        if (xMax == xMin) xMax = xMin + 1;
        int xTicks = Math.Max(1, Math.Min(4, plot.Width / 70));
        for (int tick = 0; tick <= xTicks; tick++)
        {
            float x = plot.Left + tick * plot.Width / (float)xTicks;
            double value = xMin + tick * (xMax - xMin) / xTicks;
            string label = value.ToString(Wavelengths == null ? "0" : "0.00");
            g.DrawLine(Pens.Gainsboro, x, plot.Top, x, plot.Bottom);
            g.DrawString(label, Font, Brushes.Black, x - g.MeasureString(label, Font).Width / 2, plot.Bottom + 4);
        }
        g.DrawRectangle(Pens.DimGray, plot);
        string xLabel = HorizontalAxisLabel ?? (Wavelengths == null ? "Indice de pixel" : "Longueur d’onde (nm)");
        g.DrawString(xLabel, Font, Brushes.Black, plot.Left + (plot.Width - g.MeasureString(xLabel, Font).Width) / 2, plot.Bottom + 28);
        g.TranslateTransform(3, plot.Top + (plot.Height + g.MeasureString("Intensité", Font).Width) / 2);
        g.RotateTransform(-90);
        g.DrawString("Intensité", Font, Brushes.Black, 0, 0);
        g.ResetTransform();

        var state = g.Save();
        g.SetClip(plot);
        foreach (SpectrumTrace trace in traces)
        {
            PointF? previous = null;
            using (var pen = new Pen(trace.Color, 1.4f))
            for (int pixel = 0; pixel < trace.Data.Intensity.Length; pixel++)
            {
                double intensity = trace.Data.Intensity[pixel];
                if (double.IsNaN(intensity) || double.IsInfinity(intensity))
                {
                    previous = null;
                    continue;
                }
                double fraction = (intensity / 2 - minimum / 2) / (maximum / 2 - minimum / 2);
                double wavelength = trace.Wavelengths == null ? pixel : trace.Wavelengths[pixel];
                var point = new PointF(plot.Left + (float)((wavelength - xMin) / (xMax - xMin)) * plot.Width,
                    plot.Bottom - (float)fraction * plot.Height);
                if (previous.HasValue) g.DrawLine(pen, previous.Value, point);
                previous = point;
            }
        }
        g.Restore(state);
    }
}

sealed class SurfaceView : Control
{
    Bitmap bitmap;
    float zoom = 1;
    PointF origin;
    public event Action<int, int> PixelSelected;
    public Point SelectedPoint = new Point(-1, -1);

    public SurfaceView()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.White;
        TabStop = true;
    }

    public Bitmap Image
    {
        get { return bitmap; }
        set
        {
            bitmap = value;
            zoom = 1;
            ResetOrigin();
            Invalidate();
        }
    }

    float ImageScale
    {
        get
        {
            if (bitmap == null) return 0;
            return zoom * Math.Min((float)ClientSize.Width / bitmap.Width, (float)ClientSize.Height / bitmap.Height);
        }
    }

    void ResetOrigin()
    {
        if (bitmap == null) return;
        origin = new PointF((ClientSize.Width - bitmap.Width * ImageScale) / 2,
            (ClientSize.Height - bitmap.Height * ImageScale) / 2);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        ResetOrigin();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float scale = ImageScale;
        if (scale <= 0)
        {
            TextRenderer.DrawText(e.Graphics, "La carte apparaîtra ici après le calcul.",
                Font, Rectangle.Inflate(ClientRectangle, -12, -12), ReaderTheme.Ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
        e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        e.Graphics.DrawImage(bitmap, new RectangleF(origin.X, origin.Y, bitmap.Width * scale, bitmap.Height * scale),
            new RectangleF(0, 0, bitmap.Width, bitmap.Height), GraphicsUnit.Pixel);
        if (SelectedPoint.X >= 0 && SelectedPoint.X < bitmap.Width &&
            SelectedPoint.Y >= 0 && SelectedPoint.Y < bitmap.Height)
        {
            float px = origin.X + (SelectedPoint.X + .5f) * scale;
            float py = origin.Y + (SelectedPoint.Y + .5f) * scale;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var outline = new Pen(Color.Black, 4))
            using (var marker = new Pen(Color.White, 2))
            foreach (var pen in new[] { outline, marker })
            {
                e.Graphics.DrawEllipse(pen, px - 7, py - 7, 14, 14);
                e.Graphics.DrawLine(pen, px - 12, py, px - 5, py);
                e.Graphics.DrawLine(pen, px + 5, py, px + 12, py);
                e.Graphics.DrawLine(pen, px, py - 12, px, py - 5);
                e.Graphics.DrawLine(pen, px, py + 5, px, py + 12);
            }
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (bitmap != null) Focus();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        float previousScale = ImageScale;
        if (previousScale <= 0) return;
        zoom = (float)Math.Max(1, Math.Min(64, zoom * Math.Pow(1.25, e.Delta / 120.0)));
        float scale = ImageScale;
        float width = bitmap.Width * scale, height = bitmap.Height * scale;
        float left = e.X - (e.X - origin.X) * scale / previousScale;
        float top = e.Y - (e.Y - origin.Y) * scale / previousScale;
        origin = new PointF(
            width <= ClientSize.Width ? (ClientSize.Width - width) / 2 : Math.Max(ClientSize.Width - width, Math.Min(0, left)),
            height <= ClientSize.Height ? (ClientSize.Height - height) / 2 : Math.Max(ClientSize.Height - height, Math.Min(0, top)));
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left) return;
        zoom = 1;
        ResetOrigin();
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        float scale = ImageScale;
        if (e.Button != MouseButtons.Left || scale <= 0 || PixelSelected == null) return;
        int x = (int)Math.Floor((e.X - origin.X) / scale);
        int y = (int)Math.Floor((e.Y - origin.Y) / scale);
        if (x >= 0 && x < bitmap.Width && y >= 0 && y < bitmap.Height)
            PixelSelected(x, y);
    }
}

static class ReaderTheme
{
    public static readonly Color Muted = Color.FromArgb(69, 92, 113);
    public static readonly Color Ink = Color.FromArgb(29, 42, 59);
    public static readonly Color Canvas = Color.FromArgb(237, 242, 248);
    public static readonly Color Accent = Color.FromArgb(0, 100, 110);
    public static readonly Color Border = Color.FromArgb(205, 217, 231);

    public static void Style(Button button, bool primary = false)
    {
        button.Cursor = Cursors.Hand;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(0, 74, 82) : Canvas;
        button.BackColor = primary ? Accent : Color.White;
        button.ForeColor = primary ? Color.White : Ink;
        button.Padding = new Padding(8, 3, 8, 3);
        button.MinimumSize = new Size(0, 34);
    }
}

sealed class ReadableTabs : TabControl
{
    public ReadableTabs()
    {
        DrawMode = TabDrawMode.OwnerDrawFixed;
        SizeMode = TabSizeMode.Fixed;
        ItemSize = new Size(140, 32);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool active = e.Index == SelectedIndex;
        Rectangle bounds = GetTabRect(e.Index);
        using (var background = new SolidBrush(active ? ReaderTheme.Accent : ReaderTheme.Canvas))
            e.Graphics.FillRectangle(background, bounds);
        TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text, Font, bounds,
            active ? Color.White : Color.FromArgb(20, 38, 57),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        if (active && Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -4, -4),
            Color.White, Color.FromArgb(26, 58, 87));
    }
}

sealed class MapProgress : Panel
{
    readonly Label caption = new Label { Dock = DockStyle.Top, Height = 31, TextAlign = ContentAlignment.MiddleLeft };
    readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Fill };
    readonly Timer timer = new Timer { Interval = 200 };
    readonly System.Diagnostics.Stopwatch watch = new System.Diagnostics.Stopwatch();
    readonly Font heading = new Font("Segoe UI", 10, FontStyle.Bold);

    public MapProgress()
    {
        Dock = DockStyle.Top;
        Height = 34;
        Padding = new Padding(8, 6, 8, 7);
        Visible = false;
        caption.Font = heading;
        caption.ForeColor = ReaderTheme.Ink;
        caption.Dock = DockStyle.Left;
        caption.Width = 275;
        Controls.Add(bar);
        Controls.Add(caption);
        timer.Tick += delegate { UpdateCaption("Calcul de la carte"); };
    }

    public IProgress<int> Start()
    {
        bar.Value = 0;
        Visible = true;
        watch.Restart();
        UpdateCaption("Calcul de la carte");
        timer.Start();
        return new Progress<int>(value => {
            if (!watch.IsRunning || IsDisposed) return;
            bar.Value = Math.Max(0, Math.Min(100, value));
            UpdateCaption("Calcul de la carte");
        });
    }

    public void Finish(bool completed)
    {
        if (IsDisposed) return;
        watch.Stop();
        timer.Stop();
        if (completed) bar.Value = 100;
        UpdateCaption(completed ? "Carte calculée" : "Calcul interrompu");
    }

    void UpdateCaption(string state)
    {
        caption.Text = string.Format("{0}  ·  {1} %  ·  {2:F1} s", state, bar.Value, watch.Elapsed.TotalSeconds);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            heading.Dispose();
        }
        base.Dispose(disposing);
    }
}

static class AcquisitionCheck
{
    public static string Run(string path, SpectrumFormat format, Action<int> progress)
    {
        int size = Spectrum.RecordSize(format);
        int stampOffset = format == SpectrumFormat.U16 ? size - 4 : 0;
        var buffer = new byte[size * 1024];
        long count, seen = 0, missing = 0, intervals = 0, repeated = 0, backwards = 0;
        long min = long.MaxValue, max = long.MinValue, intervalSum = 0;
        uint first = 0, last = 0;
        bool previousAvailable = false;
        int sampled = 0, flat = 0, maximumCode = 0;
        double sampleMin = double.PositiveInfinity, sampleMax = double.NegativeInfinity;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, FileOptions.SequentialScan))
        {
            long length = stream.Length;
            count = length / size;
            int sampleLimit = (int)Math.Min(count, 128);
            while (seen < count)
            {
                int records = (int)Math.Min(1024, count - seen);
                for (int received = 0; received < records * size;)
                {
                    int read = stream.Read(buffer, received, records * size - received);
                    if (read == 0) throw new EndOfStreamException("Le fichier a changé pendant le contrôle.");
                    received += read;
                }
                for (int i = 0; i < records; i++, seen++)
                {
                    uint stamp = BitConverter.ToUInt32(buffer, i * size + stampOffset);
                    if (format == SpectrumFormat.U16 && stamp == uint.MaxValue)
                    {
                        missing++;
                        previousAvailable = false;
                    }
                    else
                    {
                        if (seen == missing) first = stamp;
                        if (previousAvailable)
                        {
                            long delta = (long)stamp - last;
                            repeated += delta == 0 ? 1 : 0;
                            backwards += delta < 0 ? 1 : 0;
                            min = Math.Min(min, delta);
                            max = Math.Max(max, delta);
                            intervalSum += delta;
                            intervals++;
                        }
                        last = stamp;
                        previousAvailable = true;
                    }
                    if (sampled < sampleLimit && seen == sampled * count / sampleLimit)
                    {
                        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                        for (int p = format == SpectrumFormat.U16 ? 0 : 1; p < Spectrum.Pixels; p++)
                        {
                            double value = format == SpectrumFormat.U16
                                ? BitConverter.ToUInt16(buffer, i * size + 2 * p)
                                : BitConverter.ToDouble(buffer, i * size + 8 * p);
                            if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                            lo = Math.Min(lo, value);
                            hi = Math.Max(hi, value);
                        }
                        sampleMin = Math.Min(sampleMin, lo);
                        sampleMax = Math.Max(sampleMax, hi);
                        if (lo == hi) flat++;
                        if (format == SpectrumFormat.U16 && hi == ushort.MaxValue) maximumCode++;
                        sampled++;
                    }
                }
                if (seen % 32768 == 0 || seen == count) progress((int)(seen * 100 / count));
            }
            if (stream.Length != length) throw new IOException("Le fichier a changé pendant le contrôle. Relancez la vérification.");
        }

        string unit = format == SpectrumFormat.U16 ? "ms" : "unités brutes";
        long available = count - missing;
        string regularity = intervals == 0 ? "Non vérifiable" : backwards != 0 ? "Retours en arrière détectés"
            : repeated != 0 ? "Horodatages répétés" : min != max ? "Intervalles variables"
            : missing != 0 ? "Intervalles observés constants, série incomplète" : "Régulier";
        string duration = "Indisponible";
        if (available >= 2 && missing == 0 && backwards == 0)
        {
            long span = (long)last - first;
            duration = format == SpectrumFormat.U16
                ? string.Format("{0} ({1:N0} ms)", TimeSpan.FromMilliseconds(span), span)
                : string.Format("{0:N0} unités brutes (unité temporelle à confirmer)", span);
        }
        var result = new System.Text.StringBuilder();
        result.AppendFormat("CONTRÔLE DES HORODATAGES\r\n\r\nPrésents : {0:N0} / {1:N0}\r\nRégularité : {2}\r\nDurée entre le premier et le dernier spectre : {3}\r\n",
            available, count, regularity, duration);
        if (available > 0) result.AppendFormat("Premier / dernier horodatage présent : {0:N0} / {1:N0} {2}\r\n", first, last, unit);
        if (intervals > 0) result.AppendFormat("Pas min. / moyen / max. : {0:N0} / {1:N3} / {2:N0} {3}\r\nRépétitions : {4:N0} · Retours en arrière : {5:N0}\r\n",
            min, (double)intervalSum / intervals, max, unit, repeated, backwards);
        result.AppendFormat("\r\nINTENSITÉS (ÉCHANTILLON)\r\n\r\nSpectres examinés : {0:N0}\r\nSpectres plats : {1:N0}\r\n", sampled, flat);
        if (!double.IsInfinity(sampleMin)) result.AppendFormat("Intensité min. / max. observée : {0:G8} / {1:G8}\r\n", sampleMin, sampleMax);
        if (format == SpectrumFormat.U16) result.AppendFormat("Spectres atteignant le maximum du format U16 (65 535) : {0:N0}\r\n", maximumCode);
        return result.ToString();
    }
}

sealed partial class SpectroForm : Form
{
    const int NoReferenceDatabase = 4;
    static readonly string[] DatabaseNames = { "NIST ASD", "ChemiCam · Tokyo", "Aalto LASOLIBS", "Mes étalons", "Aucune" };
    sealed class Channel
    {
        public string Path, Name;
        public WavelengthCalibration Calibration;
        public CheckBox Check;
        public Color Color;
    }

    static readonly Color[] ChannelColors = { Color.RoyalBlue, Color.SeaGreen, Color.Firebrick, Color.DarkViolet };
    readonly FlowLayoutPanel channelBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true,
        Padding = new Padding(6, 0, 6, 0), Visible = false };
    Channel[] channels = new Channel[0];
    string channelNotes;
    readonly NumericUpDown width = Number(1, int.MaxValue, 4000);
    readonly NumericUpDown mapHeight = Number(0, 64000000, 0);
    readonly Label mapHeightLabel = new Label { Text = "Nombre de lignes (0 = auto)", AutoSize = true, Margin = new Padding(6, 7, 0, 0) };
    readonly NumericUpDown x = Number(0, 3999, 0);
    readonly NumericUpDown y = Number(0, 3999, 0);
    readonly CheckBox zigzag = new CheckBox { Text = "Balayage en zigzag", AutoSize = true };
    readonly ComboBox format = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
    readonly ComboBox mapMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 165 };
    readonly ComboBox referenceDatabase = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    readonly Label referenceLabel = new Label { Text = "Bibliothèque de référence", AutoSize = true, Margin = new Padding(6, 7, 0, 0) };
    readonly NumericUpDown zoneCount = Number(2, 8, 3);
    readonly CheckBox contours = new CheckBox { Text = "Contours", Checked = true, AutoSize = true };
    readonly Label zoneCountLabel = new Label { Text = "Zones", AutoSize = true, Margin = new Padding(6, 7, 0, 0) };
    readonly CheckBox airWavelengths = new CheckBox { Text = "λ dans l’air", Checked = true, AutoSize = true };
    readonly SpectrumPlot plot = new SpectrumPlot { Dock = DockStyle.Fill };
    readonly SpectrumPlot surfacePlot = new SpectrumPlot { Dock = DockStyle.Fill };
    readonly SurfaceView map = new SurfaceView { Dock = DockStyle.Fill };
    readonly TabControl views = new ReadableTabs { Dock = DockStyle.Fill };
    readonly TabPage surface = new TabPage("Cartographie");
    readonly MapProgress mapProgress = new MapProgress();
    readonly TabPage information = new TabPage("Informations");
    readonly TextBox infoText = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, BackColor = Color.White, ForeColor = Color.FromArgb(20, 38, 57) };
    readonly Button checkInfo = new Button { Dock = DockStyle.Top, Height = 36, Text = "Vérifier les horodatages et les intensités" };
    string infoResult;
    int infoVersion;
    readonly MaterialLegend mapLegend = new MaterialLegend();
    readonly Font detailsFont = new Font("Segoe UI", 11);
    readonly Font detailsHeading = new Font("Segoe UI", 13, FontStyle.Bold);
    readonly RichTextBox signatureDetails = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true,
        ScrollBars = RichTextBoxScrollBars.Vertical, BackColor = Color.White, ForeColor = Color.FromArgb(20, 38, 57),
        DetectUrls = false };
    readonly Label status = new Label { Dock = DockStyle.Bottom, Height = 30, TextAlign = ContentAlignment.MiddleLeft };
    string path;
    double[] wavelengths;
    SifSpectra sif;
    decimal datWidth = 4000;
    SpectralZones displayedZones;
    string displayedZonesVersion;
    string[] zoneMatches;
    MaterialZone[] materialZones;
    int detectionMode;
    int peakPercent = Evidence.DefaultMinimumPeakPercent;
    readonly NumericUpDown minimumPeakPercent = Number(0, 100, Evidence.DefaultMinimumPeakPercent);
    Button identifyMaterials;
    readonly FlowLayoutPanel materialBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
    bool updating;

    public SpectroForm(string initialFile)
    {
        Text = "Lecteur de spectres v1.10.0";
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        BackColor = ReaderTheme.Canvas;
        ForeColor = ReaderTheme.Ink;
        ClientSize = new Size(1300, 820);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(820, 540);
        var branding = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Color.White,
            Padding = new Padding(12, 4, 12, 4) };
        var brandFont = new Font("Segoe UI", 17, FontStyle.Bold);
        var brandTitle = new Label { Dock = DockStyle.Fill, Text = "Lecteur Spectro LIBS    ·    iLM",
            TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = brandFont,
            ForeColor = ReaderTheme.Ink };
        var logo = new PictureBox { Dock = DockStyle.Right, Width = 112,
            SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Institut Lumière Matière" };
        using (var stream = typeof(SpectroForm).Assembly.GetManifestResourceStream("LecteurSpectro.LogoILM.png"))
        {
            if (stream != null)
                using (var original = Image.FromStream(stream)) logo.Image = new Bitmap(original);
        }
        branding.Controls.Add(brandTitle);
        branding.Controls.Add(logo);
        branding.Disposed += delegate {
            if (logo.Image != null) logo.Image.Dispose();
            brandFont.Dispose();
        };
        toolbar = new FlowLayoutPanel {
            Dock = DockStyle.Left, Width = 260, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            AutoScroll = true, BackColor = Color.White, Padding = new Padding(13, 9, 10, 12)
        };
        var sectionFont = new Font(Font, FontStyle.Bold);
        toolbar.Disposed += delegate { sectionFont.Dispose(); };
        Action<string> section = title => toolbar.Controls.Add(new Label {
            Text = title, Font = sectionFont, ForeColor = ReaderTheme.Accent, AutoSize = true,
            Margin = new Padding(3, 11, 0, 4)
        });
        section("1   Acquisition");
        toolbar.Controls.Add(sourceName);
        var open = new Button { Text = "Ouvrir des fichiers…", Width = 212 };
        EventHandler chooseFiles = delegate {
            using (var dialog = new OpenFileDialog { Multiselect = true,
                Filter = "Spectres DAT et SIF (*.dat;*.sif)|*.dat;*.sif|Avantes DAT (*.dat)|*.dat|Andor SIF (*.sif)|*.sif|Tous les fichiers (*.*)|*.*" })
            {
                if (dialog.ShowDialog(this) == DialogResult.OK) OpenFiles(dialog.FileNames);
            }
        };
        format.Items.AddRange(new[] { "U16 + horodatage", "Double (code Sylvain)" });
        format.SelectedIndex = 0;
        toolbar.Controls.Add(open);
        var openFolder = new Button { Text = "Ouvrir un dossier de voies…", Width = 212 };
        EventHandler chooseFolder = delegate {
            using (var dialog = new FolderBrowserDialog { Description = "Choisissez le dossier parent des voies Avantes.",
                ShowNewFolderButton = false })
            {
                string exports = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Exports-Avantes");
                if (Directory.Exists(exports)) dialog.SelectedPath = exports;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                OpenFolder(dialog.SelectedPath);
            }
        };
        open.Click += chooseFiles;
        openFolder.Click += chooseFolder;
        BuildWelcome(chooseFiles, chooseFolder);
        toolbar.Controls.Add(openFolder);
        format.Width = 212;
        format.AccessibleName = "Format DAT";
        toolbar.Controls.Add(format);
        section("2   Grille et point");
        var gridRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        AddField(gridRow, "Points par ligne", width);
        toolbar.Controls.Add(gridRow);
        toolbar.Controls.Add(mapHeightLabel);
        toolbar.Controls.Add(mapHeight);
        var coordinates = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        AddField(coordinates, "X", x);
        AddField(coordinates, "Y", y);
        toolbar.Controls.Add(coordinates);
        toolbar.Controls.Add(zigzag);
        referenceDatabase.Items.AddRange(DatabaseNames);
        referenceDatabase.SelectedIndex = 0;
        mapMode.Items.AddRange(new[] { "RGB trois bandes", "Zones spectrales" });
        mapMode.SelectedIndex = 0;
        UpdateLegend();
        section("3   Carte et analyse");
        mapMode.Width = referenceDatabase.Width = 212;
        toolbar.Controls.Add(mapMode);
        var quick = new Button { Width = 216, Height = 42, Text = "Cartographie rapide…" };
        quick.Click += delegate { OpenQuickMaps(); };
        ReaderTheme.Style(quick,true);
        toolbar.Controls.Add(quick);
        help.SetToolTip(quick, "Choisir les raies et calculer directement leurs cartes sans segmentation (DAT U16 calibrés).");
        toolbar.Controls.Add(referenceLabel);
        toolbar.Controls.Add(referenceDatabase);
        var zoneRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        zoneCountLabel.Text = "Nombre de zones";
        zoneRow.Controls.AddRange(new Control[] { zoneCountLabel, zoneCount });
        toolbar.Controls.Add(zoneRow);
        toolbar.Controls.Add(contours);
        toolbar.Controls.Add(airWavelengths);
        var spectrumView = new TabPage("Spectre");
        spectrumView.Controls.Add(plot);
        var surfaceLayout = new SplitContainer {
            Dock = DockStyle.Fill, Size = new Size(1600, 500), SplitterDistance = 800
        };
        surfaceLayout.Panel1.Controls.Add(map);
        surfaceLayout.Panel1.Controls.Add(mapLegend);
        var spectrumLayout = new SplitContainer {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(800, 900),
            SplitterDistance = 300, FixedPanel = FixedPanel.Panel1, SplitterWidth = 6
        };
        spectrumLayout.FixedPanel = FixedPanel.None;
        spectrumLayout.Resize += delegate {
            int height = spectrumLayout.ClientSize.Height;
            if (height >= 160)
                spectrumLayout.SplitterDistance = Math.Max(122, Math.Min(height - 36, height * 55 / 100));
        };
        signatureDetails.Font = detailsFont;
        spectrumLayout.Panel1.Controls.Add(surfacePlot);
        spectrumLayout.Panel2.Controls.Add(signatureDetails);
        surfaceLayout.Panel2.Controls.Add(spectrumLayout);
        surface.Controls.Add(surfaceLayout);
        views.TabPages.Add(spectrumView);
        views.TabPages.Add(surface);
        information.Controls.Add(infoText);
        information.Controls.Add(checkInfo);
        views.TabPages.Add(information);
        views.SelectedTab = surface;
        surface.BackColor = information.BackColor = spectrumView.BackColor = Color.White;
        surfaceLayout.BackColor = spectrumLayout.BackColor = ReaderTheme.Canvas;
        signatureDetails.BorderStyle = infoText.BorderStyle = BorderStyle.None;
        status.BackColor = ReaderTheme.Ink;
        status.ForeColor = Color.White;
        status.Padding = new Padding(10, 0, 10, 0);
        status.AutoEllipsis = true;
        channelBar.BackColor = materialBar.BackColor = ReaderTheme.Canvas;
        materialBar.Padding = new Padding(5, 4, 5, 5);
        views.SelectedIndexChanged += delegate { if (views.SelectedTab == information) RefreshInformation(); };
        checkInfo.Click += async delegate {
            if (path == null || sif != null) return;
            string input = path;
            int version = infoVersion;
            var selected = (SpectrumFormat)format.SelectedIndex;
            checkInfo.Enabled = false;
            infoResult = "Contrôle en cours…";
            RefreshInformation();
            var progress = new Progress<int>(value => {
                if (IsDisposed || version != infoVersion) return;
                checkInfo.Text = "Contrôle en cours… " + value + " %";
            });
            try
            {
                string result = await Task.Run(() => AcquisitionCheck.Run(input, selected,
                    value => {
                        if (version != System.Threading.Volatile.Read(ref infoVersion)) throw new OperationCanceledException();
                        ((IProgress<int>)progress).Report(value);
                    }));
                if (version == infoVersion) infoResult = result;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (version == infoVersion) infoResult = "Contrôle interrompu : " + error.Message; }
            finally { if (!IsDisposed && version == infoVersion) RefreshInformation(); }
        };
        map.PixelSelected += delegate(int column, int row) {
            if (column > x.Maximum || row > y.Maximum) return;
            updating = true;
            x.Value = column;
            y.Value = row;
            updating = false;
            RefreshSpectrum();
        };
        toolbar.Controls.Add(objective);
        var sidebar = new Panel { Dock = DockStyle.Left, Width = 260, BackColor = Color.White };
        toolbar.Dock = DockStyle.Fill;
        var actionArea = new Panel { Dock = DockStyle.Bottom, Height = 56, Padding = new Padding(14, 7, 14, 9) };
        displayMap.Dock = DockStyle.Fill;
        actionArea.Controls.Add(displayMap);
        sidebar.Controls.Add(toolbar);
        sidebar.Controls.Add(actionArea);
        toolbar.EnabledChanged += delegate { actionArea.Enabled = toolbar.Enabled; };
        toolbar.Parent.Visible = false;
        help.SetToolTip(zigzag, "Cochez si le balayage change de sens à chaque ligne.");
        help.SetToolTip(width, "Nombre de mesures sur une ligne de la carte. Vérifiez la valeur dans la configuration de l’acquisition.");
        help.SetToolTip(zoneCount, "Nombre de groupes de spectres à rechercher, de 2 à 8.");
        help.SetToolTip(referenceDatabase, "NIST pour les éléments et ALIAS. Aalto pour les matériaux. Mes étalons pour vos références.");
        help.SetToolTip(minimumPeakPercent, "Écarte les pics faibles par rapport au plus fort contraste de chaque élément.");
        zonePicker.SelectedIndexChanged += delegate { SelectZone(); };
        displayMap.Click += async delegate {
            if (path == null) return;
            string input = path;
            int columns = (int)width.Value;
            SifSpectra sifInput = sif;
            int rows = sifInput == null ? 0 : (int)mapHeight.Value;
            bool reverse = zigzag.Checked;
            bool useZones = mapMode.SelectedIndex != 0;
            int clusters = (int)zoneCount.Value;
            bool showContours = contours.Checked;
            bool air = airWavelengths.Checked;
            int database = referenceDatabase.SelectedIndex;
            bool search = useZones && database != NoReferenceDatabase;
            var selected = sifInput == null ? (SpectrumFormat)format.SelectedIndex : SpectrumFormat.Sif;
            bool multi = channels.Length > 1;
            var checkedInputs = CheckedInputs();
            if (multi && checkedInputs.Length == 0) { status.Text = "  Cochez au moins une voie."; return; }
            var reusableZones = useZones ? displayedZones : null;
            if (reusableZones == null) ClearMap();
            else ClearIdentification();
            views.SelectedTab = surface;
            materialBar.Enabled = toolbar.Enabled = false;
            channelBar.Enabled = false;
            working = true;
            UpdateGuidance();
            status.Text = "  Reconstruction de la carte…";
            var progress = mapProgress.Start();
            bool completed = false;
            try
            {
                string sourceVersion = SearchVersion.File(input);
                if (reusableZones != null && displayedZonesVersion != sourceVersion)
                {
                    ClearMap();
                    reusableZones = null;
                }
                SpectralZones zones = null;
                string[] matches = null;
                MaterialZone[] details = null;
                var image = await Task.Run(() => {
                    if (useZones)
                    {
                        zones = reusableZones ?? SpectralZones.Build(input, columns, reverse, selected, clusters,
                            value => progress.Report(search ? value * (multi ? 50 : 85) / 100 : value),
                            showContours, sifInput, rows);
                        if (reusableZones != null) progress.Report(search ? (multi ? 50 : 85) : 100);
                        if (!search) return zones.Image;
                        try
                        {
                            if (sifInput != null)
                            {
                                details = new MaterialZone[zones.Counts.Length];
                                matches = SearchSifZones(sifInput, zones, input, columns, reverse, air, database, progress, details);
                                return zones.Image;
                            }
                            details = new MaterialZone[zones.Counts.Length];
                            var inputs = multi ? checkedInputs : new[] { new CalibratedInput { Path = input, Name = Path.GetFileName(input), Wavelengths = wavelengths } };
                            matches = multi || wavelengths != null ? SearchCheckedZones(zones, inputs, input, columns, reverse, selected,
                                air, database, progress, details) : SearchZoneMeans(zones, wavelengths, air, database);
                            return zones.Image;
                        }
                        catch { if (reusableZones == null) zones.Image.Dispose(); throw; }
                    }
                    return multi ? RgbSurfaceMap.BuildCombined(input, checkedInputs, columns, reverse, selected, progress.Report)
                        : RgbSurfaceMap.Build(input, columns, reverse, selected, wavelengths, progress.Report, sifInput, rows);
                });
                if (IsDisposed) { image.Dispose(); return; }
                if (zones != null) zones.ApplyMaterials(MaterialPalette.From(details, zones.Means.Length));
                displayedZones = zones;
                displayedZonesVersion = zones == null ? null : sourceVersion;
                materialZones = details;
                BindZones();
                zoneMatches = matches;
                map.Image = image;
                UpdateLegend();
                UpdateSignatureDetails();
                status.Text = String.Format("  Carte de {0:N0} × {1:N0} pixels", image.Width, image.Height);
                completed = true;
            }
            catch (Exception error) { if (!IsDisposed) status.Text = "  " + error.Message; }
            finally
            {
                if (!IsDisposed)
                {
                    mapProgress.Finish(completed);
                    if (completed) mapProgress.Visible = false;
                    materialBar.Enabled = toolbar.Enabled = true;
                    channelBar.Enabled = true;
                    working = false;
                    UpdateGuidance();
                }
            }
        };

        var identify = identifyMaterials = new Button { Text = "Passer à l’analyse NIST", AutoSize = true };
        identify.Click += delegate {
            if (path == null) { status.Text = "  Ouvrez un fichier DAT."; return; }
            mapMode.SelectedIndex = 1;
            referenceDatabase.SelectedIndex = 0;
            displayMap.PerformClick();
        };
        aliasShortcut.Click += delegate { InspectZone(false, true); };
        inspect.Click += delegate { InspectZone(false); };

        saveStandard.Click += delegate { InspectZone(true); };
        var validate = new Button { Text = "Évaluer mes étalons…", AutoSize = true };
        validate.Click += async delegate {
            validate.Enabled = false;
            try { string report = await Task.Run(() => LocalStandards.Validate(StandardsFolder));
                if (!IsDisposed) MessageBox.Show(this, report, "Validation par échantillon physique"); }
            catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message); }
            finally { if (!IsDisposed) validate.Enabled = true; }
        };
        var legacy = new ComboBox { Width = 205, DropDownStyle = ComboBoxStyle.DropDownList };
        legacy.Items.AddRange(MaterialZone.Modes);
        legacy.SelectedIndex = 0;
        legacy.SelectedIndexChanged += delegate {
            detectionMode = legacy.SelectedIndex;
            ClearIdentification();
            status.Text = "Relancez l’identification pour appliquer le nouveau détecteur NIST.";
        };
        minimumPeakPercent.AccessibleName = "Hauteur minimale NIST en pourcentage par élément";
        minimumPeakPercent.Width = 58;
        minimumPeakPercent.ValueChanged += delegate {
            peakPercent = (int)minimumPeakPercent.Value;
            ClearIdentification();
            status.Text = "Relancez l’identification pour appliquer le seuil NIST.";
        };
        materialBar.Controls.AddRange(new Control[] { identify, zonePicker, inspect, aliasShortcut });
        var options = new Button { Text = "Réglages avancés  +", Width = 216 };
        ReaderTheme.Style(options);
        toolbar.Controls.Add(options);
        toolbar.Controls.Add(advanced);

        options.Click += delegate {
            advanced.Visible = !advanced.Visible;
            options.Text = advanced.Visible ? "Réglages avancés  −" : "Réglages avancés  +";
            if (advanced.Visible) toolbar.ScrollControlIntoView(advanced);
        };
        advanced.Controls.Add(new Label { Text = "Détection des pics NIST", AutoSize = true });
        advanced.Controls.Add(legacy);
        advanced.Controls.Add(new Label { Text = "Hauteur min. NIST (%)", AutoSize = true });
        advanced.Controls.Add(minimumPeakPercent);
        advanced.Controls.Add(airWavelengths);
        advanced.Controls.Add(contours);
        advanced.Controls.Add(saveStandard);
        advanced.Controls.Add(validate);
        help.SetToolTip(legacy, "Ajustement pour affiner les centres des pics, adaptatif pour corriger le fond ou fixe pour un seuil constant.");
        help.SetToolTip(inspect, "Examinez les raies, comparez leurs cartes et lancez l’assistant local.");
        help.SetToolTip(aliasShortcut, "Comparez la moyenne de la zone avec les raies calculées hors ligne.");
        surface.Controls.Add(materialBar);
        var export = new Button { Text = "Exporter la carte…", Width = 212 };
        export.Click += async delegate {
            if (path == null) return;
            SifSpectra sifInput = sif;
            var selected = sifInput == null ? (SpectrumFormat)format.SelectedIndex : SpectrumFormat.Sif;
            bool multi = channels.Length > 1;
            var checkedInputs = CheckedInputs();
            if (multi && checkedInputs.Length == 0) { status.Text = "  Cochez au moins une voie."; return; }
            using (var dialog = new SaveFileDialog { Filter = "Image PNG (*.png)|*.png", FileName = "surface.png" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string input = path;
                string output = dialog.FileName;
                int columns = (int)width.Value;
                int rows = sifInput == null ? 0 : (int)mapHeight.Value;
                bool reverse = zigzag.Checked;
                bool useZones = mapMode.SelectedIndex != 0;
                int clusters = (int)zoneCount.Value;
                bool showContours = contours.Checked;
                int database = referenceDatabase.SelectedIndex;
                bool air = airWavelengths.Checked;
                double[] exportAxis = wavelengths;
                toolbar.Enabled = materialBar.Enabled = false;
                channelBar.Enabled = false;
                working = true;
                UpdateGuidance();
                status.Text = map.Image == null ? "  Reconstruction de la carte…" : "  Enregistrement de la carte affichée…";
                var progress = new Progress<int>(value => status.Text = "  Reconstruction de la carte… " + value + " %");
                Bitmap displayedImage = null;
                try
                {
                    // Copier sur le fil UI pour rester indépendant d'une fermeture ou d'un changement de carte.
                    if (map.Image != null)
                        displayedImage = useZones && displayedZones != null
                            ? MaterialLegend.Export(map.Image, displayedZones.Materials, displayedZones.Counts)
                            : new Bitmap(map.Image);
                    await Task.Run(() => {
                        if (displayedImage != null)
                        {
                            displayedImage.Save(output, ImageFormat.Png);
                            return;
                        }
                        Action<int> report = value => ((IProgress<int>)progress).Report(value);
                        if (useZones)
                        {
                            var zones = SpectralZones.Build(input, columns, reverse, selected, clusters, report, showContours, sifInput, rows);
                            using (zones.Image)
                            {
                                MaterialZone[] details = null;
                                if (database != NoReferenceDatabase)
                                {
                                    details = new MaterialZone[zones.Means.Length];
                                    if (sifInput != null)
                                        SearchSifZones(sifInput, zones, input, columns, reverse, air, database, progress, details);
                                    else if (multi || exportAxis != null)
                                    {
                                        var inputs = multi ? checkedInputs : new[] { new CalibratedInput {
                                            Path = input, Name = Path.GetFileName(input), Wavelengths = exportAxis } };
                                        SearchCheckedZones(zones, inputs, input, columns, reverse, selected, air, database, progress, details);
                                    }
                                }
                                zones.ApplyMaterials(MaterialPalette.From(details, zones.Means.Length));
                                using (var image = MaterialLegend.Export(zones.Image, zones.Materials, zones.Counts))
                                    image.Save(output, ImageFormat.Png);
                            }
                        }
                        else if (multi)
                        {
                            using (var image = RgbSurfaceMap.BuildCombined(input, checkedInputs, columns, reverse, selected, report))
                                image.Save(output, ImageFormat.Png);
                        }
                        else
                        {
                            using (var image = RgbSurfaceMap.Build(input, columns, reverse, selected, wavelengths, report, sifInput, rows))
                                image.Save(output, ImageFormat.Png);
                        }
                    });
                    if (!IsDisposed) status.Text = "  Carte enregistrée dans " + output;
                }
                catch (Exception error) { if (!IsDisposed) status.Text = "  " + error.Message; }
                finally
                {
                    if (displayedImage != null) displayedImage.Dispose();
                    if (!IsDisposed)
                    {
                        toolbar.Enabled = materialBar.Enabled = true;
                        channelBar.Enabled = true;
                        working = false;
                        UpdateGuidance();
                    }
                }
            }
        };
        toolbar.Controls.Add(export);
        foreach (var button in new[] { openFolder, open, export, aliasShortcut, saveStandard, validate, checkInfo })
            ReaderTheme.Style(button);
        foreach (var button in new[] { inspect, displayMap, identify })
            ReaderTheme.Style(button, true);
        workspace = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 12, 8) };
        workspace.Controls.Add(views);
        workspace.Controls.Add(mapProgress);
        workspace.Controls.Add(channelBar);
        workspace.Controls.Add(guidance);
        views.SelectedIndexChanged += delegate { UpdateGuidance(); };
        var quickHelp = new Button { Dock = DockStyle.Right, Text = "Aide   F1", Width = 102 };
        ReaderTheme.Style(quickHelp);
        quickHelp.Click += delegate {
            MessageBox.Show(this, "Ouvrez un dossier Avantes ou un fichier DAT ou SIF. Vérifiez les points par ligne et le balayage en zigzag.\r\n\r\n" +
                "Pour voir les intensités, choisissez RGB trois bandes. Pour identifier les éléments, choisissez Zones spectrales et NIST ASD puis lancez le calcul.\r\n\r\n" +
                "Cliquez sur la carte pour choisir un point. Examinez sa zone pour contrôler plusieurs raies ou ouvrez ALIAS pour comparer le spectre théorique au signal mesuré.\r\n\r\n" +
                "Ctrl + O ouvre des fichiers. La molette zoome sur la carte. Le double-clic rétablit la vue complète.", "Premiers pas");
        };
        branding.Controls.Add(quickHelp);
        branding.Controls.SetChildIndex(quickHelp, 1);
        Controls.Add(welcome);
        Controls.Add(workspace);
        Controls.Add(sidebar);
        Controls.Add(status);
        Controls.Add(branding);
        welcome.BringToFront();
        workspace.Visible = false;
        KeyPreview = true;
        KeyDown += delegate(object sender, KeyEventArgs args) {
            if (args.KeyCode == Keys.F1) { quickHelp.PerformClick(); args.SuppressKeyPress = true; }
            if (args.Control && args.KeyCode == Keys.O && !working)
            {
                chooseFiles(this, EventArgs.Empty);
                args.SuppressKeyPress = true;
            }
        };
        open.AccessibleDescription = "Ouvre des spectres DAT ou SIF. Raccourci Ctrl+O.";
        width.ValueChanged += delegate { ClearMap(); RefreshSpectrum(); RefreshInformation(); };
        mapHeight.ValueChanged += delegate { ClearMap(); RefreshSpectrum(); RefreshInformation(); };
        x.ValueChanged += delegate { RefreshSpectrum(); };
        y.ValueChanged += delegate { RefreshSpectrum(); };
        zigzag.CheckedChanged += delegate { ClearMap(); RefreshSpectrum(); RefreshInformation(); };
        format.SelectedIndexChanged += delegate { ClearMap(); InvalidateInformation(); RefreshSpectrum(); };
        mapMode.SelectedIndexChanged += delegate { ClearMap(); UpdateLegend(); };
        referenceDatabase.SelectedIndexChanged += delegate { ClearIdentification(); UpdateLegend(); };
        zoneCount.ValueChanged += delegate { ClearMap(); };
        contours.CheckedChanged += delegate { ClearMap(); };
        airWavelengths.CheckedChanged += delegate { ClearIdentification(); UpdateLegend(); };
        Disposed += delegate {
            System.Threading.Interlocked.Increment(ref infoVersion);
            ClearMap();
            detailsFont.Dispose();
            detailsHeading.Dispose();
        };
        if (File.Exists(initialFile)) Open(initialFile);
        else status.Text = "Ctrl + O   Ouvrir des fichiers          F1   Aide au démarrage";
        RefreshInformation();
    }

    public void AnalyzeZoneExample(string folder, int column, int row)
    {
        var files = new[] { "7214028SP", "7214029SP", "7214030SP" }
            .Select(id => Path.Combine(folder, id, "spectro.dat")).ToArray();
        format.SelectedIndex = (int)SpectrumFormat.Sylvain;
        OpenFiles(files);
        if (channels.Length != 3) return;
        zigzag.Checked = true;
        x.Value = column;
        y.Value = row;
        views.SelectedTab = surface;
        displayMap.PerformClick();
    }

    static NumericUpDown Number(int min, int max, int value)
    {
        return new NumericUpDown { Minimum = min, Maximum = max, Value = value, Width = 74 };
    }

    static void AddField(FlowLayoutPanel toolbar, string name, Control field)
    {
        toolbar.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(6, 7, 0, 0) });
        toolbar.Controls.Add(field);
    }

    void Open(string file) { OpenFiles(new[] { file }); }

    void OpenFiles(string[] files)
    {
        if (files.Length == 0) return;
        if (files.Any(SifSpectra.IsSif))
        {
            if (files.Length == 1) OpenSif(files[0]);
            else MessageBox.Show(this, "Ouvrez un fichier SIF à la fois.", "Ouverture SIF");
            return;
        }
        var next = new Channel[files.Length];
        try
        {
            for (int i = 0; i < files.Length; i++)
            {
                string fileName = Path.GetFullPath(files[i]);
                if (!File.Exists(fileName)) throw new FileNotFoundException("Fichier introuvable : " + fileName);
                WavelengthCalibration calibration = WavelengthCalibration.Load(fileName);
                string name = Path.GetFileNameWithoutExtension(fileName);
                if (string.Equals(name, "spectro", StringComparison.OrdinalIgnoreCase))
                    name = Path.GetFileName(Path.GetDirectoryName(fileName));
                if (files.Length > 1 && calibration == null)
                    throw new InvalidDataException("Pour combiner les voies, il faut un JSON de calibration pour " + name + ".");
                if (i > 0 && next[0].Calibration.nx > 0 && calibration.nx > 0 &&
                    (next[0].Calibration.nx != calibration.nx || next[0].Calibration.ny != calibration.ny))
                    throw new InvalidDataException("Dimensions de cartographie différentes pour " + name + ".");
                next[i] = new Channel { Path = fileName, Name = name, Calibration = calibration,
                    Color = ChannelColors[i % ChannelColors.Length] };
            }
        }
        catch (InvalidDataException error) { MessageBox.Show(this, error.Message, "Ouverture des voies"); return; }
        catch (IOException error) { MessageBox.Show(this, error.Message, "Ouverture des voies"); return; }
        catch (UnauthorizedAccessException error) { MessageBox.Show(this, error.Message, "Ouverture des voies"); return; }
        ClearMap();
        bool restoreDatWidth = sif != null;
        sif = null;
        plot.Data = null;
        plot.HorizontalAxisLabel = surfacePlot.HorizontalAxisLabel = null;
        channels = next;
        path = next[0].Path;
        var primary = next[0].Calibration;
        wavelengths = primary == null ? null : primary.longueurs_onde;
        while (channelBar.Controls.Count > 0) channelBar.Controls[0].Dispose();
        if (next.Length > 1)
        {
            channelBar.Controls.Add(new Label { Text = "Voies du graphe", AutoSize = true, Margin = new Padding(6, 4, 8, 0) });
            foreach (Channel channel in next)
            {
                channel.Check = new CheckBox { Text = channel.Name, AutoSize = true, Checked = true, ForeColor = channel.Color };
                EventHandler changed = delegate {
                    ClearMap();
                    UpdateLegend();
                    RefreshSpectrum();
                    status.Text += "   |   Relancez la carte pour appliquer ces réglages.";
                };
                channel.Check.CheckedChanged += changed;
                var group = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(3, 0, 8, 0) };
                group.Controls.Add(channel.Check);
                channelBar.Controls.Add(group);
            }
            channelBar.Controls.Add(new Label { Text = "Grille et zones : " + next[0].Name, AutoSize = true, Margin = new Padding(12, 4, 4, 0) });
        }
        channelBar.Visible = next.Length > 1;
        mapMode.SelectedIndex = wavelengths == null ? 0 : 1;
        plot.Wavelengths = wavelengths;
        surfacePlot.Wavelengths = wavelengths;
        UpdateLegend();
        Text = "Lecteur de spectres v1.10.0 — " + (next.Length == 1 ? Path.GetFileName(path) : next.Length + " voies");
        updating = true;
        try
        {
            x.Value = 0;
            y.Value = 0;
            int recordSize = Spectrum.RecordSize((SpectrumFormat)format.SelectedIndex);
            long length = new FileInfo(path).Length;
            long count = length / recordSize;
            long side = (long)Math.Sqrt(count);
            if (primary != null && primary.nx > 0)
                width.Value = primary.nx;
            else if (side > 0 && side * side == count && length % recordSize == 0)
                width.Value = side;
            else if (restoreDatWidth)
                width.Value = datWidth;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { updating = false; }
        RefreshSpectrum();
        InvalidateInformation();
        AcquisitionReady();
    }

    void OpenSif(string file)
    {
        SifSpectra source;
        try { source = new SifSpectra(file); }
        catch (InvalidDataException error) { MessageBox.Show(this, error.Message, "Ouverture SIF"); return; }
        catch (IOException error) { MessageBox.Show(this, error.Message, "Ouverture SIF"); return; }
        catch (UnauthorizedAccessException error) { MessageBox.Show(this, error.Message, "Ouverture SIF"); return; }

        ClearMap();
        if (sif == null) datWidth = width.Value;
        sif = source;
        path = file;
        channels = new Channel[0];
        channelNotes = null;
        while (channelBar.Controls.Count > 0) channelBar.Controls[0].Dispose();
        channelBar.Visible = false;
        wavelengths = source.Axis;
        plot.Data = null;
        plot.Wavelengths = surfacePlot.Wavelengths = wavelengths;
        plot.HorizontalAxisLabel = surfacePlot.HorizontalAxisLabel = source.AxisLabel;
        updating = true;
        try
        {
            x.Value = y.Value = mapHeight.Value = 0;
            width.Value = 1;
            Match dimensions = Regex.Match(Path.GetFileNameWithoutExtension(file), @"(?:^|_)([0-9]+)[xX]([0-9]+)(?:_|$)");
            int columns, rows;
            if (dimensions.Success && int.TryParse(dimensions.Groups[1].Value, out columns) &&
                int.TryParse(dimensions.Groups[2].Value, out rows) && columns > 0 && rows > 0 &&
                (long)columns * rows == source.Count)
                width.Value = columns;
        }
        finally { updating = false; }
        Text = "Lecteur de spectres v1.10.0 — " + Path.GetFileName(path);
        UpdateLegend();
        RefreshSpectrum();
        InvalidateInformation();
        AcquisitionReady();
    }

    void InvalidateInformation()
    {
        System.Threading.Interlocked.Increment(ref infoVersion);
        infoResult = null;
        RefreshInformation();
    }

    void RefreshInformation()
    {
        if (updating) return;
        bool running = infoResult == "Contrôle en cours…";
        checkInfo.Visible = sif == null;
        checkInfo.Enabled = path != null && sif == null && !running;
        if (!running) checkInfo.Text = "Vérifier les horodatages et les intensités";
        if (path == null)
        {
            infoText.Text = "Ouvrez un fichier de spectres pour consulter ses informations.";
            return;
        }
        if (sif != null)
        {
            try
            {
                long rows = Spectrum.MapHeight(sif.Count, (int)width.Value, (int)mapHeight.Value);
                infoText.Text = string.Format("ANDOR SIF\r\n\r\nFichier : {0}\r\nSpectres : {1:N0} · {2:N0} points par spectre\r\n" +
                    "Dimensions : {3:N0} × {4:N0} · {5:N0} positions sans spectre\r\nZigzag : {6}\r\n{7} : {8:F2} à {9:F2}",
                    path, sif.Count, sif.Axis.Length, width.Value, rows, (long)width.Value * rows - sif.Count,
                    zigzag.Checked ? "activé" : "désactivé", sif.AxisLabel, sif.Axis[0], sif.Axis[sif.Axis.Length - 1]);
            }
            catch (InvalidDataException error) { infoText.Text = error.Message; }
            return;
        }
        try
        {
            var selected = (SpectrumFormat)format.SelectedIndex;
            long length = new FileInfo(path).Length;
            int size = Spectrum.RecordSize(selected);
            long spectra = length / size;
            long columns = (long)width.Value;
            long rows = spectra == 0 ? 0 : (spectra - 1) / columns + 1;
            string grid = spectra % columns == 0 ? "Grille complète" :
                string.Format("Dernière ligne partielle ({0:N0}/{1:N0} points)", spectra % columns, columns);
            string range = wavelengths == null ? "Calibration absente · indices de pixel 0 à 2047" :
                string.Format("{0:F2} à {1:F2} nm", wavelengths[0], wavelengths[wavelengths.Length - 1]);
            infoText.Text = string.Format(
                "FICHIER ET CARTOGRAPHIE\r\n\r\nFichier : {0}\r\nTaille : {1:N0} octets\r\nFormat : {2} · {3:N0} octets par spectre\r\n" +
                "Spectres complets : {4:N0}\r\nDimensions : {5:N0} × {6:N0} points · {7}\r\n" +
                "Zigzag : {8}\r\nPlage spectrale : {9}\r\nOctets restant après le dernier spectre complet : {10:N0}\r\n\r\n{11}",
                path, length, format.SelectedItem, size, spectra, columns, rows, spectra == 0 ? "Aucun spectre" : grid,
                zigzag.Checked ? "activé" : "désactivé", range, length % size,
                infoResult ?? "Lancez le contrôle pour vérifier la régularité des horodatages, la durée et les intensités.");
        }
        catch (IOException error) { infoText.Text = error.Message; }
        catch (UnauthorizedAccessException error) { infoText.Text = error.Message; }
    }

    void ClearMap()
    {
        displayedZones = null;
        displayedZonesVersion = null;
        ClearIdentification();
        Image image = map.Image;
        map.Image = null;
        if (image != null) image.Dispose();
        if (!working && !Disposing && !IsDisposed) mapProgress.Visible = false;
        UpdateGuidance();
    }

    void ClearIdentification()
    {
        materialZones = null;
        zoneMatches = null;
        if (!IsDisposed && !Disposing) BindZones();
        UpdateSignatureDetails();
        if (!IsDisposed)
        {
            if (displayedZones != null) displayedZones.ApplyMaterials(null);
            UpdateLegend();
        }
    }

    NistSignatures LoadNistSignatures(bool air, double[] axis)
    {
        string file = Path.Combine(Path.GetDirectoryName(typeof(SpectroForm).Assembly.Location), "NIST-ASD-5.12", "raies.txt");
        if (!File.Exists(file)) throw new FileNotFoundException("Base NIST introuvable à côté du lecteur : NIST-ASD-5.12\\raies.txt");
        return NistSignatures.Get(axis, file, air);
    }

    void UpdateLegend()
    {
        bool zones = mapMode.SelectedIndex != 0;
        bool isSif = sif != null;
        format.Visible = !isSif;
        mapHeightLabel.Visible = mapHeight.Visible = isSif;
        materialBar.Visible = !isSif;
        referenceLabel.Visible = referenceDatabase.Visible = zones;
        UpdateGuidance();
        contours.Visible = zoneCount.Visible = zoneCountLabel.Visible = zones;
        referenceDatabase.Enabled = zones;
        bool search = zones && referenceDatabase.SelectedIndex != NoReferenceDatabase;
        airWavelengths.Enabled = search;
        if (zones)
        {
            if (displayedZones != null) mapLegend.ShowMaterials(displayedZones);
            else mapLegend.ShowText("Chaque couleur correspondra à une zone de spectres similaires.");
            return;
        }
        if (isSif)
        {
            mapLegend.ShowText("Bleu, vert et rouge : intensités des trois bandes · " + sif.AxisLabel);
            return;
        }
        mapLegend.ShowText(channels.Length > 1 ? RgbSurfaceMap.Describe(CheckedInputs()) : RgbSurfaceMap.Describe(wavelengths));
    }

    void UpdateSignatureDetails()
    {
        surfacePlot.ZoneMean = null;
        if (signatureDetails.IsDisposed || IsDisposed || Disposing) return;
        map.SelectedPoint = new Point((int)x.Value, (int)y.Value);
        map.Invalidate();
        int point = (int)y.Value * (int)width.Value + (int)x.Value;
        int current = displayedZones == null || point >= displayedZones.Labels.Length ? -1 : displayedZones.Labels[point] - 1;
        changingZone = true;
        zonePicker.SelectedIndex = current >= 0 && current < zonePicker.Items.Count ? current : -1;
        changingZone = false;
        UpdateGuidance();
        string title = "Spectre sélectionné";
        string body = "Ouvrez un fichier pour afficher les informations du spectre.";
        if (plot.Data != null)
        {
            title = string.Format("Spectre · X {0:N0} · Y {1:N0}", x.Value, y.Value);
            int peak = -1;
            for (int p = 0; p < plot.Data.Intensity.Length; p++)
            {
                double intensity = plot.Data.Intensity[p];
                if (!double.IsNaN(intensity) && !double.IsInfinity(intensity) &&
                    (peak < 0 || intensity > plot.Data.Intensity[peak])) peak = p;
            }
            body = peak < 0 ? "Aucune intensité exploitable." : string.Format("Intensité maximale : {0:G8} à {1}",
                plot.Data.Intensity[peak], wavelengths == null ? "l'indice " + peak :
                    sif == null ? wavelengths[peak].ToString("F3") + " nm" :
                        string.Format("{0:F3} · {1}", wavelengths[peak], sif.AxisLabel));
        }
        string notes = channelNotes;
        if (displayedZones != null && plot.Data != null)
        {
            int zone = displayedZones.Labels[(int)y.Value * displayedZones.Image.Width + (int)x.Value] - 1;
            if (zone >= 0)
            {
                surfacePlot.ZoneMean = displayedZones.Means[zone];
                body += string.Format("\r\n\r\nZone {0} · {1:N0} spectres\r\n\r\n{2}",
                    zone + 1, displayedZones.Counts[zone],
                    zoneMatches == null ? "" : (zoneMatches[zone] ?? "Aucune référence avec un recouvrement suffisant.").Replace("\r\n", "\r\n\r\n"));
            }
        }
        if (!string.IsNullOrEmpty(notes)) body += "\r\n\r\n" + notes;
        signatureDetails.Clear();
        signatureDetails.SelectionFont = detailsHeading;
        signatureDetails.AppendText(title + "\r\n");
        signatureDetails.SelectionFont = detailsFont;
        signatureDetails.AppendText(body);
        signatureDetails.Select(0, 0);
        signatureDetails.ScrollToCaret();
        surfacePlot.Invalidate();
    }

    CalibratedInput[] CheckedInputs()
    {
        var selected = new System.Collections.Generic.List<CalibratedInput>();
        foreach (Channel channel in channels)
            if (channel.Check != null && channel.Check.Checked)
                selected.Add(new CalibratedInput { Path = channel.Path, Name = channel.Name,
                    Wavelengths = channel.Calibration.longueurs_onde });
        return selected.ToArray();
    }

    string[] SearchSifZones(SifSpectra source, SpectralZones zones, string input, int columns, bool zigzag,
        bool air, int database, IProgress<int> progress, MaterialZone[] details)
    {
        if (source.Wavelengths == null || source.Wavelengths.Length < 2)
            return Enumerable.Repeat("La recherche nécessite une calibration SIF en nanomètres.", zones.Counts.Length).ToArray();
        var axis = (double[])source.Wavelengths.Clone();
        int[] order = Enumerable.Range(0, axis.Length).ToArray();
        Array.Sort(axis, order);
        var inputs = new[] { new CalibratedInput { Path = input, Name = Path.GetFileName(input),
            Wavelengths = axis, PixelOrder = order } };
        var matches = SearchCheckedZones(zones, inputs, input, columns, zigzag, SpectrumFormat.Sif,
            air, database, progress, details);
        if (source.IsRaman && database != 3)
            for (int i = 0; i < matches.Length; i++)
                matches[i] = "Si l’acquisition est Raman, la comparaison avec cette base LIBS ou atomique est indicative.\r\n\r\n" + matches[i];
        return matches;
    }

    string[] SearchCheckedZones(SpectralZones zones, CalibratedInput[] inputs, string primary, int width, bool zigzag,
        SpectrumFormat format, bool air, int database, IProgress<int> progress, MaterialZone[] details)
    {
        Array.Sort(inputs, (left, right) => left.Wavelengths[0].CompareTo(right.Wavelengths[0]));
        var measured = new SpectralZones[inputs.Length];
        for (int i = 0; i < inputs.Length; i++)
        {
            measured[i] = inputs[i].Path == primary ? zones : zones.Measure(inputs[i].Path, width, zigzag, format, WavelengthCalibration.ReverseColumns(inputs[i].Path));
            if (format != SpectrumFormat.Sif) progress.Report(50 + (i + 1) * 35 / inputs.Length);
        }
        var joint = new JointSpectrum[zones.Means.Length];
        var coverage = new string[joint.Length];
        for (int z = 0; z < joint.Length; z++)
        {
            var axis = new System.Collections.Generic.List<double>();
            var intensities = new System.Collections.Generic.List<double>();
            var segments = new System.Collections.Generic.List<int>();
            var saturation = new List<bool>();
            var used = new System.Collections.Generic.List<string>();
            int segment = 0;
            double last = double.NegativeInfinity;
            for (int i = 0; i < inputs.Length; i++)
            {
                if (measured[i].Counts[z] == 0) continue;
                var wavelengths = inputs[i].Wavelengths;
                int first = Array.BinarySearch(wavelengths, last);
                first = first >= 0 ? first + 1 : ~first;
                if (first == wavelengths.Length) continue;
                used.Add(string.Format("{0} ({1:F2}–{2:F2} nm)", inputs[i].Name, wavelengths[first],
                    wavelengths[wavelengths.Length - 1]));
                for (int p = first; p < wavelengths.Length; p++)
                {
                    axis.Add(wavelengths[p]);
                    int pixel = inputs[i].PixelOrder == null ? p : inputs[i].PixelOrder[p];
                    intensities.Add(measured[i].Means[z].Intensity[pixel]);
                    var mask = measured[i].Means[z].Saturated;
                    saturation.Add(mask != null && mask[pixel]);
                    segments.Add(segment);
                }
                last = wavelengths[wavelengths.Length - 1];
                segment++;
            }
            if (axis.Count < 2) continue;
            joint[z] = new JointSpectrum { Axis = axis.ToArray(), Values = intensities.ToArray(), Segments = segments.ToArray() };
            details[z] = new MaterialZone { Spectrum = joint[z], Inputs = inputs, Air = air,
                Mode = detectionMode, MinimumPeakPercent = peakPercent, Saturation = format == SpectrumFormat.U16 ? saturation.ToArray() : null, DatabaseName = DatabaseNames[database], UsesNist = database == 0 };
            coverage[z] = string.Join(" · ", used);
        }
        var result = new string[zones.Means.Length];
        try
        {
            string root = Path.GetDirectoryName(typeof(SpectroForm).Assembly.Location);
            if (database != 0)
                result = ReferenceSpectra.Search(Path.Combine(root, database == 1 ? "ChemiCam-Tokyo" : database == 3 ? "Mes-etalons" : "Aalto-LASOLIBS"),
                    database == 1, joint, details, database == 3);
            else
            {
                string databaseFile = Path.Combine(root, "NIST-ASD-5.12", "raies.txt");
                NistSignatures reference = null;
                JointSpectrum previous = null;
                for (int z = 0; z < result.Length; z++)
                {
                    var spectrum = joint[z];
                    if (spectrum == null) continue;
                    if (details[z].Mode == 0)
                    {
                        var engine = Evidence.Get(databaseFile, air);
                        details[z].Evidence = engine;
                        result[z] = engine.Rank(details[z]);
                        continue;
                    }
                    if (previous == null || !SameGrid(previous, spectrum))
                        reference = NistSignatures.Get(spectrum.Axis, databaseFile, air, spectrum.Segments);
                    previous = spectrum;
                    NistSignatures.Candidate[] candidates;
                    result[z] = reference.Describe(spectrum.Values, out candidates, details[z].Analysis, details[z].MinimumPeakPercent) + "\r\nRaies : moyenne mesurée / NIST";
                    details[z].NistCandidates = candidates;
                }
            }
        }
        catch (IOException error) { for (int z = 0; z < result.Length; z++) result[z] = error.Message; }
        catch (InvalidDataException error) { for (int z = 0; z < result.Length; z++) result[z] = error.Message; }
        catch (UnauthorizedAccessException error) { for (int z = 0; z < result.Length; z++) result[z] = error.Message; }
        try {
            var evidence = Evidence.Get(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NIST-ASD-5.12", "raies.txt"), air);
            for (int z = 0; z < details.Length; z++) {
                var zone = details[z];
                if (zone == null) continue;
                zone.Evidence = evidence;
                if (zone.Mode == 0)
                {
                    var fits = zone.Fitted;
                    result[z] += "\r\n" + zone.SaturationReport;
                }
                var checkedElements = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var hit in zone.Hits) {
                    var items = new List<string>();
                    foreach (string element in hit.Elements) {
                        string check;
                        if (!checkedElements.TryGetValue(element, out check))
                        {
                            List<double> gap;
                            var peaks = Evidence.KeepPeaks(evidence.Find(zone, element, out gap), zone.MinimumPeakPercent);
                            check = string.Format("{0} : {1} pics dont {2} sans autre élément à ±0,06 nm", element, peaks.Length, peaks.Count(f => f.Alternatives == 0));
                            if (zone.Mode == 0) check += string.Format(" · indice {0:F1}/100", Evidence.Confidence(peaks));
                            checkedElements.Add(element, check);
                        }
                        items.Add(check);
                    }
                    result[z] += "\r\n" + hit.Name + " · " + (items.Count == 0 ? "composition non renseignée" : string.Join(" · ", items));
                }
            }
        } catch (IOException error) { for (int z=0;z<result.Length;z++) result[z] += "\r\nVérification NIST indisponible : "+error.Message; }
        for (int z = 0; z < result.Length; z++)
            result[z] = joint[z] == null ? "Aucune mesure disponible dans la zone." :
                "Classement commun · bandes mesurées\r\n" + coverage[z] + "\r\n\r\n" + result[z];
        progress.Report(100);
        return result;
    }

    static bool SameGrid(JointSpectrum left, JointSpectrum right)
    {
        if (left.Axis.Length != right.Axis.Length) return false;
        for (int i = 0; i < left.Axis.Length; i++)
            if (left.Axis[i] != right.Axis[i] || left.Segments[i] != right.Segments[i]) return false;
        return true;
    }

    string[] SearchZoneMeans(SpectralZones zones, double[] axis, bool air, int database)
    {
        var result = new string[zones.Means.Length];
        string unavailable = "La recherche nécessite le JSON de calibration.";
        if (axis != null)
        {
            try
            {
                if (database != 0)
                {
                    string root = Path.GetDirectoryName(typeof(SpectroForm).Assembly.Location);
                    return ReferenceSpectra.Search(Path.Combine(root, database == 1 ? "ChemiCam-Tokyo" : "Aalto-LASOLIBS"),
                        database == 1, axis, zones);
                }
                var reference = LoadNistSignatures(air, axis);
                for (int i = 0; i < result.Length; i++)
                {
                    if (zones.Counts[i] == 0) continue;
                    result[i] = reference.Describe(zones.Means[i].Intensity, peakPercent) + "\r\nRaies : moyenne mesurée / NIST";
                }
                return result;
            }
            catch (IOException error) { unavailable = error.Message; }
            catch (InvalidDataException error) { unavailable = error.Message; }
            catch (UnauthorizedAccessException error) { unavailable = error.Message; }
        }
        for (int i = 0; i < result.Length; i++) result[i] = unavailable;
        return result;
    }

    static string StandardsFolder { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Mes-etalons"); } }
    void InspectZone(bool save, bool showAlias = false)
    {
        int pixel = (int)y.Value * (int)width.Value + (int)x.Value;
        int z = displayedZones == null || pixel >= displayedZones.Labels.Length ? -1 : displayedZones.Labels[pixel] - 1;
        if (referenceDatabase.SelectedIndex == NoReferenceDatabase)
        {
            MessageBox.Show(this, "Choisissez une base dans le menu Base puis relancez la carte, ou cliquez sur Identifier les matériaux.",
                "Identification");
            return;
        }
        if (z < 0 || materialZones == null || materialZones[z] == null) { MessageBox.Show(this, "Calculez les zones avec une calibration en nm puis sélectionnez un pixel de la carte."); return; }
        try {
            if (save) LocalStandards.Prompt(this, StandardsFolder, materialZones[z].Spectrum);
            else using (var inspector = new MaterialInspector(materialZones[z], z + 1, (int)width.Value, displayedZones.Image.Height,
                zigzag.Checked, (SpectrumFormat)format.SelectedIndex, SelectedPixelOnGrid(materialZones[z].Spectrum.Axis),
                (int)minimumPeakPercent.Value))
            {
                if (showAlias) inspector.OpenAlias();
                inspector.ShowDialog(this);
                if (inspector.MinimumPeakPercent != (int)minimumPeakPercent.Value)
                {
                    minimumPeakPercent.Value = inspector.MinimumPeakPercent;
                    displayMap.PerformClick();
                }
            }
        } catch (Exception error) { MessageBox.Show(this, error.Message, "Identification"); }
    }

    double[] SelectedPixelOnGrid(double[] axis)
    {
        if (plot.Data == null || wavelengths == null) return null;
        var traces = plot.Combined ?? new[] { new SpectrumTrace { Data = plot.Data, Wavelengths = wavelengths } };
        var sorted = traces.OrderBy(trace => trace.Wavelengths[0]).ToArray();
        var values = Enumerable.Repeat(double.NaN, axis.Length).ToArray();
        for (int i = 0; i < axis.Length; i++)
            foreach (var trace in sorted)
            {
                int pixel = Array.BinarySearch(trace.Wavelengths, axis[i]);
                if (pixel < 0) continue;
                values[i] = trace.Data.Intensity[pixel];
                break;
            }
        return values;
    }

    void RefreshSpectrum()
    {
        if (updating || path == null) return;
        updating = true;
        plot.Data = null;
        plot.Combined = null;
        channelNotes = null;
        try
        {
            if (sif != null)
            {
                int columns = (int)width.Value;
                y.Maximum = Math.Max((sif.Count - 1) / columns, (int)mapHeight.Value - 1);
                x.Maximum = columns - 1;
                long index = Spectrum.Index((int)x.Value, (int)y.Value, columns, zigzag.Checked);
                if (index >= sif.Count)
                {
                    status.Text = "  Aucun spectre à ce point.";
                    return;
                }
                plot.Data = sif.Read((int)index);
                status.Text = string.Format("  Spectre {0:N0} / {1:N0}   |   {2:N0} points par spectre",
                    index + 1, sif.Count, sif.Axis.Length);
                return;
            }
            var selected = (SpectrumFormat)format.SelectedIndex;
            using (var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            {
                int size = Spectrum.RecordSize(selected);
                long count = reader.BaseStream.Length / size;
                if (count == 0) throw new InvalidDataException("Le fichier ne contient aucun spectre complet dans ce format.");
                if (reader.BaseStream.Length % size != 0)
                    throw new InvalidDataException("Taille incompatible avec le format choisi ou dernier spectre incomplet.");

                int columns = (int)width.Value;
                y.Maximum = (count - 1) / columns;
                int row = (int)y.Value;
                x.Maximum = columns - 1;
                bool mirrorX = channels.Length > 0 && channels[0].Calibration != null && channels[0].Calibration.miroir_x;
                long index = Spectrum.Index((int)x.Value, row, columns, zigzag.Checked, mirrorX);
                Spectrum spectrum = Spectrum.Read(reader, index, selected);
                plot.Data = spectrum;
                string timestamp = spectrum.Timestamp.ToString("N0");
                if (selected == SpectrumFormat.U16)
                    timestamp = spectrum.Timestamp == uint.MaxValue ? "absent" : timestamp + " ms";
                string range = wavelengths == null ? "" : String.Format("   |   {0:F2}–{1:F2} nm",
                    wavelengths[0], wavelengths[wavelengths.Length - 1]);
                status.Text = String.Format("  Spectre {0:N0} / {1:N0}   |   Horodatage {2}{3}",
                    index + 1, count, timestamp, range);
                if (channels.Length > 1) RefreshChannels(selected);
            }
        }
        catch (InvalidDataException error) { status.Text = "  " + error.Message; }
        catch (IOException error) { status.Text = "  " + error.Message; }
        catch (UnauthorizedAccessException error) { status.Text = "  " + error.Message; }
        finally
        {
            updating = false;
            surfacePlot.Data = plot.Data;
            surfacePlot.Combined = plot.Combined;
            UpdateSignatureDetails();
            plot.Invalidate();
            surfacePlot.Invalidate();
        }
    }

    void RefreshChannels(SpectrumFormat selected)
    {
        var traces = new System.Collections.Generic.List<SpectrumTrace>();
        var notes = new System.Collections.Generic.List<string>();
        int size = Spectrum.RecordSize(selected);
        foreach (Channel channel in channels)
        {
            if (!channel.Check.Checked) continue;
            try
            {
                Spectrum sample = plot.Data;
                if (channel.Path != path)
                {
                    using (var reader = new BinaryReader(new FileStream(channel.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                    {
                        if (reader.BaseStream.Length % size != 0)
                            throw new InvalidDataException("Taille incompatible avec le format choisi.");
                        long channelIndex = Spectrum.Index((int)x.Value, (int)y.Value, (int)width.Value, zigzag.Checked, channel.Calibration.miroir_x);
                        sample = Spectrum.Read(reader, channelIndex, selected);
                    }
                }
                traces.Add(new SpectrumTrace { Data = sample, Wavelengths = channel.Calibration.longueurs_onde,
                    Color = channel.Color });
                if (channel.Calibration.spectres_manquants > 0)
                    notes.Add(string.Format("{0} : {1:N0} spectres manquants, positions inconnues.",
                        channel.Name, channel.Calibration.spectres_manquants));
            }
            catch (InvalidDataException error) { notes.Add(channel.Name + " : " + error.Message); }
            catch (IOException error) { notes.Add(channel.Name + " : " + error.Message); }
            catch (UnauthorizedAccessException error) { notes.Add(channel.Name + " : " + error.Message); }
        }
        plot.Combined = traces.ToArray();
        notes.Insert(0, string.Format("Voies affichées : {0} · Appariement sur la grille de la première voie.", traces.Count));
        channelNotes = string.Join("\r\n", notes);
        status.Text += string.Format("   |   {0} voie(s) affichée(s)", traces.Count);
    }
}

sealed class SifSpectra
{
    const string Signature = "Andor Technology Multi-Channel File";
    readonly string path;
    public readonly long DataOffset;
    public readonly int Count;
    public readonly double[] Axis;
    public readonly double[] Wavelengths;
    public readonly string AxisLabel;
    public readonly bool IsRaman;

    public static bool IsSif(string path)
    {
        return string.Equals(Path.GetExtension(path), ".sif", StringComparison.OrdinalIgnoreCase);
    }

    public SifSpectra(string path)
    {
        this.path = path;
        using (var stream = File.OpenRead(path))
        using (var reader = new BinaryReader(stream))
        {
            string header = Encoding.ASCII.GetString(reader.ReadBytes(256 * 1024));
            if (!header.StartsWith(Signature + "\n", StringComparison.Ordinal) &&
                !header.StartsWith(Signature + "\r\n", StringComparison.Ordinal))
                throw new InvalidDataException("Le fichier ne porte pas la signature Andor SIF.");

            // The three length-prefixed axis names precede the signal dimensions.
            Match layout = Regex.Match(header,
                @"(?:\A|\n)(?<axisLength>[0-9]{1,2})\r?\n(?<axis>[A-Za-z][A-Za-z ()/-]*)(?<typeLength>[0-9]{1,2})\r?\n" +
                @"(?<type>[A-Za-z][A-Za-z ]*)(?<imageLength>[0-9]{1,2})\r?\n(?<image>[A-Za-z][A-Za-z ]*)(?:65541|65539)[ \t]+" +
                @"(?:-?[0-9]+[ \t]+){4}(?<frames>[0-9]+)[ \t]+(?<regions>[0-9]+)[ \t]+(?<total>[0-9]+)[ \t]+(?<pixels>[0-9]+)[ \t]*\r?\n");
            if (!layout.Success || Number(layout, "axisLength") != layout.Groups["axis"].Length ||
                Number(layout, "typeLength") != layout.Groups["type"].Length ||
                Number(layout, "imageLength") != layout.Groups["image"].Length)
                throw new InvalidDataException("En-tête spectral SIF non reconnu.");

            Count = (int)Number(layout, "frames");
            int pixels = (int)Number(layout, "pixels");
            if (Count < 1 || pixels < 1 || Number(layout, "regions") != 1 ||
                Number(layout, "total") != (long)Count * pixels ||
                (long)Count * pixels > stream.Length / sizeof(float))
                throw new InvalidDataException("Dimensions SIF invalides ou plusieurs régions dans un même spectre.");

            stream.Position = layout.Index + layout.Length;
            string[] region = ReadLine(stream).Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            int[] bounds = new int[6];
            if (region.Length < 7 || region[0] != "65538")
                throw new InvalidDataException("Région du détecteur SIF non reconnue.");
            for (int i = 0; i < bounds.Length; i++)
                if (!int.TryParse(region[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out bounds[i]))
                    throw new InvalidDataException("Dimensions de la région SIF invalides.");
            if (bounds[4] <= 0 || bounds[5] <= 0 ||
                1L + bounds[1] - bounds[3] != bounds[4] ||
                1L + bounds[2] - bounds[0] != (long)bounds[5] * pixels)
                throw new InvalidDataException("Le lecteur SIF attend un spectre sur une seule rangée par acquisition.");

            for (int i = 0; i < Count; i++) ReadTimestamp(stream);
            DataOffset = stream.Position;
            // Recent Solis files place a flag and, optionally, another timestamp table here.
            int flag = stream.ReadByte();
            if ((flag == '0' || flag == '1') && stream.ReadByte() == '\n')
            {
                if (flag == '1')
                    for (int i = 0; i < Count; i++) ReadTimestamp(stream);
                DataOffset = stream.Position;
            }
            if (stream.Length - DataOffset < (long)Count * pixels * sizeof(float))
                throw new InvalidDataException("Les données du fichier SIF sont incomplètes.");

            string axis = layout.Groups["axis"].Value;
            if (axis != "Raman shift" && axis != "Wavelength")
            {
                Axis = Enumerable.Range(1, pixels).Select(pixel => (double)pixel).ToArray();
                AxisLabel = "Pixel du spectre";
                return;
            }
            Match calibration = Regex.Match(header.Substring(0, layout.Index),
                @"\r?\n65540[ \t][^\r\n]*\r?\n(?<coefficients>[0-9eE+.\- \t]+)\r?\n[0-9eE+.\- \t]+\r?\n[0-9eE+.\- \t]+\r?\n(?<laser>[0-9eE+.\- \t]+)\r?\n");
            string[] terms = calibration.Groups["coefficients"].Value.Trim()
                .Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            double[] coefficients = new double[4];
            if (terms.Length != coefficients.Length)
                throw new InvalidDataException("Calibration spectrale SIF non reconnue.");
            for (int i = 0; i < coefficients.Length; i++)
                if (!double.TryParse(terms[i], NumberStyles.Float, CultureInfo.InvariantCulture, out coefficients[i]))
                    throw new InvalidDataException("Coefficient de calibration SIF invalide.");
            IsRaman = axis == "Raman shift";
            double laser = 0;
            if (IsRaman && (!double.TryParse(calibration.Groups["laser"].Value, NumberStyles.Float,
                CultureInfo.InvariantCulture, out laser) || !(laser > 0) || double.IsInfinity(laser)))
                throw new InvalidDataException("Longueur d’onde du laser absente dans le fichier SIF.");
            Axis = new double[pixels];
            Wavelengths = IsRaman ? new double[pixels] : Axis;
            for (int i = 0; i < Axis.Length; i++)
            {
                double pixel = i + 1;
                double nm = ((coefficients[3] * pixel + coefficients[2]) * pixel + coefficients[1]) * pixel + coefficients[0];
                if (!(nm > 0) || double.IsInfinity(nm))
                    throw new InvalidDataException("Longueur d’onde SIF invalide.");
                Wavelengths[i] = nm;
                if (IsRaman) Axis[i] = 1e7 * (1 / laser - 1 / nm);
            }
            AxisLabel = IsRaman ? "Déplacement Raman (cm⁻¹)" : "Longueur d’onde (nm)";
        }
    }

    static long Number(Match match, string name)
    {
        long value;
        if (!long.TryParse(match.Groups[name].Value, NumberStyles.None, CultureInfo.InvariantCulture, out value) ||
            (name != "total" && value > int.MaxValue))
            throw new InvalidDataException("Valeur numérique hors limites dans le fichier SIF.");
        return value;
    }

    static void ReadTimestamp(Stream stream)
    {
        long time;
        if (!long.TryParse(ReadLine(stream), NumberStyles.Integer, CultureInfo.InvariantCulture, out time))
            throw new InvalidDataException("Table des horodatages SIF invalide.");
    }

    static string ReadLine(Stream stream)
    {
        var line = new StringBuilder();
        for (int i = 0; i < 256; i++)
        {
            int value = stream.ReadByte();
            if (value == '\n') return line.ToString();
            if (value < 0) break;
            line.Append((char)value);
        }
        throw new InvalidDataException("En-tête SIF incomplet ou inattendu.");
    }

    public Spectrum Read(int index)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException("index");
        var spectrum = new Spectrum(Axis.Length);
        using (var reader = new BinaryReader(File.OpenRead(path)))
        {
            reader.BaseStream.Position = DataOffset + (long)index * Axis.Length * sizeof(float);
            for (int i = 0; i < Axis.Length; i++) spectrum.Intensity[i] = reader.ReadSingle();
        }
        return spectrum;
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--assistant-local-worker")
        {
            AssistantLocal.RunWorker();
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
#if ZONE3
        if (args.Length == 0) args = new[] { "--analyse-zone-3", Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Exports-Avantes-Sylvain") };
#endif
        string file = args.Length == 0
            ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spectro.dat")
            : args[0];
        if (args.Length == 2 && args[0] == "--analyse-zone-3")
        {
            var form = new SpectroForm(null);
            form.Shown += delegate { form.AnalyzeZoneExample(args[1], 249, 127); };
            Application.Run(form);
        }
        else Application.Run(new SpectroForm(file));
    }
}
