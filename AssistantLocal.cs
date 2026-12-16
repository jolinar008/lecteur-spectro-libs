using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.Threading.Tasks;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class AssistantLocal
{
    const int ContextSize = 2048;
    const int OutputLimit = 8;

    public static string EvidenceText(MaterialZone zone, string selected, int percent)
    {
        if (zone.Evidence == null) return "Base NIST indisponible.";
        return string.Format("Hauteur minimale · {0} % par élément\r\n\r\n", percent) +
            DescribeFindings(Evidence.KeepPeaks(zone.Fitted, percent), zone.SaturationReport, selected);
    }

    internal static string DescribeFindings(IEnumerable<Evidence.Finding> findings, string saturation, string selected)
    {
        var detected = findings.Where(f => f.Detected && f.Fit != null).ToArray();
        var groups = detected.GroupBy(f => f.Line.Element)
            .Select(g => new {
                Element = g.Key, Score = Evidence.Confidence(g),
                Lines = g.OrderByDescending(f => f.Weight).ThenBy(f => f.Line.Nm).ToArray()
            })
            .OrderByDescending(g => g.Score).ThenBy(g => g.Element, StringComparer.Ordinal).ToArray();

        var ranked = groups.Where(g => g.Lines.Length >= 3).Take(3).ToArray();
        var report = new StringBuilder("Éléments les mieux soutenus\r\n");
        if (detected.Length == 0)
            return report.Append("Aucun pic ajusté associé au catalogue NIST.\r\n").Append(saturation).ToString();

        if (ranked.Length == 0)
            report.AppendLine("Aucun élément n’atteint trois concordances distinctes.");
        else
        {
            bool uncertain = ranked[0].Score < 40 ||
                (ranked.Length > 1 && ranked[0].Score <= 1.25 * ranked[1].Score);
            report.AppendLine(uncertain ? "Classement incertain. Les premiers candidats à vérifier figurent ci-dessous." :
                "Piste principale : " + ranked[0].Element + ".");
        }
        foreach (var group in ranked)
        {
            report.AppendFormat(CultureInfo.CurrentCulture, "{0} · indice {1:F1}/100 · {2} concordance(s)\r\n",
                group.Element, group.Score, group.Lines.Length);
            report.AppendLine("  Raies qui pèsent le plus dans l’indice : " +
                string.Join(", ", group.Lines.Take(3).Select(f => f.Line.Nm.ToString("F4"))) + " nm.");
        }
        report.AppendLine("Les indices expriment la solidité des concordances du lecteur.");
        report.AppendLine(saturation);

        var focus = groups.FirstOrDefault(g => string.Equals(g.Element, selected, StringComparison.OrdinalIgnoreCase));
        if (focus != null && !ranked.Contains(focus))
            report.AppendFormat(CultureInfo.CurrentCulture, "\r\nÉlément demandé · {0} · indice {1:F1}/100 · {2} concordance(s)\r\n",
                focus.Element, focus.Score, focus.Lines.Length);
        else if (focus == null && !string.IsNullOrEmpty(selected))
            report.AppendLine("\r\nAucune raie ajustée pour l’élément demandé.");

        var displayed = focus != null && !ranked.Contains(focus) ? ranked.Concat(new[] { focus }).ToArray() : ranked;
        var symbols = new HashSet<string>(displayed.Select(g => g.Element), StringComparer.Ordinal);
        // Le même sommet garde la même voie et le même canal pour toutes ses attributions.
        var ambiguous = detected.GroupBy(f => new { f.Input, f.Pixel })
            .Where(g => g.Any(f => symbols.Contains(f.Line.Element)) && g.Max(f => f.Alternatives) > 0)
            .Select(g => new {
                Peak = g.First(),
                Alternatives = g.Max(f => f.Alternatives),
                Names = g.First().Fit.CandidateElements ?? g.Select(f => f.Line.Element).Distinct().ToArray(),
                Priority = g.Count(f => symbols.Contains(f.Line.Element)),
                Strength = g.Max(f => f.Contrast)
            })
            .OrderByDescending(g => g.Priority).ThenByDescending(g => g.Strength)
            .ThenBy(g => g.Peak.Fit.Center).Take(6).ToArray();

        report.AppendLine("\r\nPics ambigus à examiner");
        if (displayed.Length == 0) report.AppendLine("Aucun candidat classé ou sélectionné à examiner.");
        else if (ambiguous.Length == 0) report.AppendLine("Aucune alternative cataloguée parmi les pics retenus pour ces éléments.");
        foreach (var peak in ambiguous)
        {
            var names = peak.Names.OrderByDescending(symbols.Contains).ThenBy(name => name, StringComparer.Ordinal).ToArray();
            string more = names.Length > 8 ? string.Format(" et {0} autres", names.Length - 8) : "";
            report.AppendFormat(CultureInfo.CurrentCulture, "{0:F4} nm · {1} attribution(s) possibles · {2}{3}\r\n",
                peak.Peak.Fit.Center, peak.Alternatives + 1, string.Join(", ", names.Take(8)), more);
        }

        report.AppendLine("\r\nRaies à comparer sur les cartes");
        bool hasPair = false;
        foreach (var group in displayed)
        {
            // Les cartes soustraient le fond à ±7 canaux. Deux fenêtres d’une même voie
            // doivent être disjointes pour servir de vérifications distinctes.
            var pair = SelectMapPair(group.Lines);
            if (pair == null)
            {
                report.AppendLine(group.Element + " · aucune paire de fenêtres indépendantes exploitable.");
                continue;
            }

            hasPair = true;
            report.AppendLine(group.Element + " · " +
                (pair.Any(f => f.Alternatives > 0) ? "paire à vérifier, interférences possibles" : "paire proposée"));
            foreach (var line in pair)
            {
                string input = line.Input.Name ?? "";
                report.AppendFormat(CultureInfo.CurrentCulture,
                    "  NIST {0:F4} nm · pic {1:F4} nm · canal {2:F4} nm{3} · {4} autre(s) élément(s)\r\n",
                    line.Line.Nm, line.Fit.Center, line.Input.Wavelengths[line.Pixel],
                    input.Length == 0 ? "" : " · " + input, line.Alternatives);
            }
        }
        if (hasPair)
            report.AppendLine("Dans « Profil et raies », choisir NIST 1.4.3, vérifier l’élément, sélectionner les deux raies NIST indiquées et comparer leurs structures spatiales.");
        else
            report.AppendLine("Comparer avec un étalon ou inspecter le spectre de la zone.");
        return report.ToString().TrimEnd();
    }

    static Evidence.Finding[] SelectMapPair(Evidence.Finding[] findings)
    {
        var options = findings.Where(f => f.Pixel >= 7 && f.Pixel + 7 < f.Input.Wavelengths.Length)
            .OrderByDescending(f => f.Weight / Math.Sqrt(1 + f.Alternatives)).Take(32).ToArray();
        Evidence.Finding[] best = null;
        double bestScore = -1;
        for (int i = 0; i < options.Length; i++)
            for (int j = i + 1; j < options.Length; j++)
            {
                var a = options[i];
                var b = options[j];
                if (ReferenceEquals(a.Input, b.Input) && Math.Abs(a.Pixel - b.Pixel) <= 14) continue;
                double score = a.Weight * b.Weight / Math.Sqrt((1.0 + a.Alternatives) * (1.0 + b.Alternatives));
                if (score <= bestScore) continue;
                best = new[] { a, b };
                bestScore = score;
            }
        return best;
    }

    public static string Analyze(string facts, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string executable = typeof(AssistantLocal).Assembly.Location;
        var start = new ProcessStartInfo(executable, "--assistant-local-worker")
        {
            WorkingDirectory = Path.GetDirectoryName(executable),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using (var worker = Process.Start(start))
        {
            var output = worker.StandardOutput.ReadToEndAsync();
            var errors = worker.StandardError.ReadToEndAsync();
            var watch = Stopwatch.StartNew();
            try
            {
                // ASCII sur le canal d’entrée, pour préserver l’UTF-8 quelle que soit la page de codes Windows.
                string brief = facts.Length <= 1400 ? facts : facts.Substring(0, 1400);
                worker.StandardInput.WriteLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(brief)));
                worker.StandardInput.Close();
                while (!worker.WaitForExit(100))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (watch.Elapsed > TimeSpan.FromMinutes(2))
                        throw new TimeoutException("Le moteur IA n’a pas répondu dans les deux minutes.");
                }
                cancellation.ThrowIfCancellationRequested();
                Task.WaitAll(output, errors);
                string answer = output.Result.Trim();
                if (worker.ExitCode == 0 && answer.Length > 0) return answer;
                string detail = errors.Result.Split('\n').Select(l => l.Trim())
                    .LastOrDefault(l => l.StartsWith("Assistant IA : ", StringComparison.Ordinal));
                throw new InvalidOperationException(string.Format("Le moteur IA s’est arrêté (code 0x{0:X8}). {1}",
                    worker.ExitCode, detail ?? "Le relevé NIST reste disponible."));
            }
            finally
            {
                if (!worker.HasExited)
                {
                    try { worker.Kill(); }
                    catch (InvalidOperationException) { }
                }
            }
        }
    }

    public static void RunWorker()
    {
        Native.SetErrorMode(0x8003);
        using (var input = new StreamReader(Console.OpenStandardInput(), Encoding.ASCII))
        using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
        using (var errors = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)))
        {
            try
            {
                string encoded = input.ReadLine();
                if (string.IsNullOrEmpty(encoded) || encoded.Length > 32000)
                    throw new InvalidDataException("Relevé NIST invalide.");
                string facts = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                output.WriteLine(AnalyzeInWorker(facts));
            }
            catch (Exception error)
            {
                errors.WriteLine("Assistant IA : " + error.Message);
                Environment.ExitCode = 1;
            }
        }
    }

    static string AnalyzeInWorker(string facts)
    {
        string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IA");
        string modelPath = Path.Combine(folder, "qwen2.5-0.5b-instruct-q4_k_m.gguf");
        if (!File.Exists(modelPath) || !File.Exists(Path.Combine(folder, "llama.dll")))
            throw new FileNotFoundException("Extraire le ZIP complet et conserver le dossier IA à côté de l’exécutable.");

        LoadLibrary(Path.Combine(folder, "libomp140.x86_64.dll"));
        LoadLibrary(Path.Combine(folder, "ggml.dll"));
        LoadLibrary(Path.Combine(folder, "llama.dll"));

        // Charger le module x64 de base par chemin absolu, sans scanner les modules CPU.
        string backend = Path.Combine(folder, "ggml-cpu-x64.dll");
        LoadLibrary(backend);
        if (Native.ggml_backend_load(Utf8Z(backend)) == IntPtr.Zero)
            throw new InvalidOperationException("Le module CPU x64 n’a pas pu être initialisé.");
        Native.llama_backend_init();

        var modelParams = Native.llama_model_default_params();
        modelParams.GpuLayers = 0;
        IntPtr model = Native.llama_model_load_from_file(Utf8Z(modelPath), modelParams);
        if (model == IntPtr.Zero) throw new InvalidOperationException("Impossible de charger le modèle local.");
        try { return Generate(model, facts, CancellationToken.None); }
        finally { Native.llama_model_free(model); }
    }

    static void LoadLibrary(string path)
    {
        // Chercher les dépendances dans le dossier de la DLL et les dossiers système autorisés.
        if (Native.LoadLibraryEx(path, IntPtr.Zero, 0x1100) == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(),
                "Impossible de charger le moteur IA local et ses dépendances x64.");
    }

    static string Generate(IntPtr model, string facts, CancellationToken cancellation)
    {
        var parameters = Native.llama_context_default_params();
        parameters.Context = ContextSize;
        parameters.Batch = ContextSize;
        parameters.MicroBatch = 128;
        parameters.Threads = parameters.BatchThreads = Math.Max(1, Math.Min(6, Environment.ProcessorCount));
        var context = Native.llama_init_from_model(model, parameters);
        if (context == IntPtr.Zero) throw new InvalidOperationException("Mémoire insuffisante ou contexte IA indisponible.");
        IntPtr sampler = IntPtr.Zero;
        try
        {
            sampler = Native.llama_sampler_init_greedy();
            if (sampler == IntPtr.Zero) throw new InvalidOperationException("Échantillonneur IA indisponible.");
            IntPtr vocab = Native.llama_model_get_vocab(model);
            // Le modèle choisit une vérification parmi trois actions applicables.
            // Les mesures sont toujours affichées depuis le moteur NIST.
            string prompt = "<|im_start|>system\nRéponds uniquement A, B ou C. " +
                "A = vérifier avec un étalon si les indices sont faibles. " +
                "B = comparer les cartes de deux raies indépendantes si plusieurs éléments peuvent expliquer le signal. " +
                "C = contrôler la saturation U16 si des canaux sont saturés.<|im_end|>\n" +
                "<|im_start|>user\nQuelle vérification faut-il faire en premier ?\n" + facts +
                "<|im_end|>\n<|im_start|>assistant\n";
            byte[] input = Encoding.UTF8.GetBytes(prompt);
            var tokens = new int[ContextSize - OutputLimit];
            int count = Native.llama_tokenize(vocab, input, input.Length, tokens, tokens.Length, 0, 1);
            if (count <= 0) throw new InvalidOperationException("Le résumé dépasse la fenêtre d’analyse du modèle.");
            Decode(context, tokens, count, cancellation);
            var bytes = new byte[512];
            using (var output = new MemoryStream())
            {
                var next = new int[1];
                for (int i = 0; i < OutputLimit; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    next[0] = Native.llama_sampler_sample(sampler, context, -1);
                    if (Native.llama_vocab_is_eog(vocab, next[0])) break;
                    int length = Native.llama_token_to_piece(vocab, next[0], bytes, bytes.Length, 0, 0);
                    if (length < 0) throw new InvalidOperationException("Sortie du modèle impossible à décoder.");
                    output.Write(bytes, 0, length);
                    Decode(context, next, 1, cancellation);
                }
                string result = Encoding.UTF8.GetString(output.ToArray()).Trim();
                return VerificationSuggestion(result);
            }
        }
        finally
        {
            if (sampler != IntPtr.Zero) Native.llama_sampler_free(sampler);
            Native.llama_free(context);
        }
    }

    static string VerificationSuggestion(string choice)
    {
        switch (choice.TrimEnd('.', ' ', '\r', '\n'))
        {
            case "A":
                return "Comparer le spectre moyen de la zone à un étalon de composition connue.";
            case "B":
                return "Dans « Profil et raies », sélectionner deux raies du même élément avec peu d’alternatives, puis comparer leurs cartes.";
            case "C":
                return "Vérifier si les fenêtres des raies retenues touchent des canaux saturés U16. Comparer les raies exploitables.";
            default:
                return "Vérification proposée par défaut. Comparer le spectre moyen à un étalon de composition connue.";
        }
    }

    static void Decode(IntPtr context, int[] tokens, int count, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var pinned = GCHandle.Alloc(tokens, GCHandleType.Pinned);
        try
        {
            if (Native.llama_decode(context, Native.llama_batch_get_one(pinned.AddrOfPinnedObject(), count)) != 0)
                throw new InvalidOperationException("Le moteur local n’a pas pu traiter les données.");
        }
        finally { pinned.Free(); }
    }

    static byte[] Utf8Z(string value) { return Encoding.UTF8.GetBytes(value + "\0"); }

    // Disposition native de llama.h au tag b6500. Le ZIP embarque les DLL de ce tag.
    static class Native
    {
        const string Llama = "llama.dll";
        const CallingConvention Cdecl = CallingConvention.Cdecl;
        [StructLayout(LayoutKind.Sequential)]
        public struct ModelParams
        {
            public IntPtr Devices, BufferOverrides;
            public int GpuLayers, SplitMode, MainGpu;
            public IntPtr TensorSplit, Progress, ProgressData, KvOverrides;
            public byte VocabOnly, Mmap, Mlock, CheckTensors, ExtraBuffers;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ContextParams
        {
            public uint Context, Batch, MicroBatch, Sequences;
            public int Threads, BatchThreads, RopeScaling, Pooling, Attention, FlashAttention;
            public float RopeBase, RopeScale, YarnExt, YarnAttention, YarnFast, YarnSlow;
            public uint YarnOriginalContext;
            public float DefragThreshold;
            public IntPtr Eval, EvalData;
            public int KeyType, ValueType;
            public IntPtr Abort, AbortData;
            public byte Embeddings, OffloadKv, NoPerf, OpOffload, SwaFull, UnifiedKv;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct Batch
        {
            public int Count;
            public IntPtr Tokens, Embeddings, Positions, SequenceCounts, SequenceIds, Logits;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll")]
        public static extern uint SetErrorMode(uint mode);
        [DllImport("ggml.dll", CallingConvention = Cdecl)]
        public static extern IntPtr ggml_backend_load(byte[] path);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern void llama_backend_init();
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern ModelParams llama_model_default_params();
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern ContextParams llama_context_default_params();
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern IntPtr llama_model_load_from_file(byte[] path, ModelParams parameters);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern void llama_model_free(IntPtr model);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern IntPtr llama_init_from_model(IntPtr model, ContextParams parameters);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern void llama_free(IntPtr context);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern IntPtr llama_model_get_vocab(IntPtr model);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern int llama_tokenize(IntPtr vocab, byte[] input, int length, [Out] int[] tokens, int capacity, byte add, byte special);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern Batch llama_batch_get_one(IntPtr tokens, int count);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern int llama_decode(IntPtr context, Batch batch);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern IntPtr llama_sampler_init_greedy();
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern int llama_sampler_sample(IntPtr sampler, IntPtr context, int index);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern void llama_sampler_free(IntPtr sampler);
        [DllImport(Llama, CallingConvention = Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool llama_vocab_is_eog(IntPtr vocab, int token);
        [DllImport(Llama, CallingConvention = Cdecl)]
        public static extern int llama_token_to_piece(IntPtr vocab, int token, [Out] byte[] bytes, int length, int strip, byte special);
    }
}
