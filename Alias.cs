using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

sealed class AliasCatalog
{
    internal const double DefaultTemperature = 9000;
    internal const double DefaultDensity = 1e17;

    sealed class Transition
    {
        public double Nm, AkiTimesWeight, EnergyEv;
        public int Stage;
    }

    sealed class Peak
    {
        public double Nm, Intensity, Contrast;
        public int Segment;
    }

    sealed class Match
    {
        public Peak Theory, Measured;
    }

    internal sealed class Result
    {
        public string Element;
        public double Score, Similarity, Shift;
        public int Matched, Expected;
        public string StrongLines;
    }

    readonly Dictionary<string, List<Transition>> elements = new Dictionary<string, List<Transition>>();
    readonly Dictionary<string, double> ionization = new Dictionary<string, double>();
    static readonly SearchCache<AliasCatalog> cache = new SearchCache<AliasCatalog>(2);

    internal static AliasCatalog Get(string folder, bool air)
    {
        string lines = Path.Combine(folder, "raies.txt"), ions = Path.Combine(folder, "ionisation.txt");
        return cache.Get(SearchVersion.File(lines) + "|" + SearchVersion.File(ions) + "|" + air,
            () => new AliasCatalog(lines, ions, air));
    }

    AliasCatalog(string lines, string ions, bool air)
    {
        foreach (var row in File.ReadLines(ions).Skip(1))
        {
            var f = row.Split('\t');
            double energy;
            if (f.Length <= 10 || f[2].Trim('"') != "0" || !Number(f[10], out energy) || energy <= 0) continue;
            string name = f[1].Trim('"');
            if (name.EndsWith(" I", StringComparison.Ordinal))
                ionization[name.Substring(0, name.Length - 2)] = energy;
        }

        using (var reader = File.OpenText(lines))
        {
            var header = (reader.ReadLine() ?? "").Split('\t');
            if (header.Length < 19 || header[7] != "Aki(s^-1)" || header[10] != "Ek(cm-1)" || header[18] != "g_k")
                throw new InvalidDataException("Colonnes des paramètres atomiques ALIAS introuvables dans raies.txt.");
            string row;
            while ((row = reader.ReadLine()) != null)
            {
                var f = row.Split('\t');
                double nm, aki, upper, weight;
                if (f.Length < 19 || (f[1] != "1" && f[1] != "2") ||
                    (!Number(f[2], out nm) && !Number(f[4], out nm)) || nm <= 0 ||
                    !Number(f[7], out aki) || aki <= 0 ||
                    !Number(f[10], out upper) || upper < 0 ||
                    !Number(f[18], out weight) || weight <= 0) continue;
                if (!ionization.ContainsKey(f[0])) continue;
                List<Transition> set;
                if (!elements.TryGetValue(f[0], out set))
                    elements.Add(f[0], set = new List<Transition>());
                set.Add(new Transition { Nm = NistWavelength.ForComparison(f, nm, air),
                    Stage = f[1] == "1" ? 0 : 1, AkiTimesWeight = aki * weight, EnergyEv = upper / 8065.544005 });
            }
        }
        if (elements.Count == 0) throw new InvalidDataException("Aucune transition exploitable pour ALIAS.");
    }

    static bool Number(string value, out double result)
    {
        return double.TryParse(value.Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out result)
            && !double.IsNaN(result) && !double.IsInfinity(result);
    }

    IEnumerable<Peak> TheoreticalLines(JointSpectrum spectrum, string element, double temperature,
        double density, bool[] searchable = null)
    {
        List<Transition> transitions;
        if (!elements.TryGetValue(element, out transitions)) yield break;
        double thermalEv = 8.617333262e-5 * temperature;
        // Saha en cm^-3. Le dénominateur commun aux deux étages d'ionisation
        // s'annule lorsque les émissivités sont normalisées par élément.
        double ionFactor = 4.829366e15 * Math.Pow(temperature, 1.5) / density *
            Math.Exp(-ionization[element] / thermalEv);
        foreach (var line in transitions)
        {
            int p = Array.BinarySearch(spectrum.Axis, line.Nm);
            if (p < 0)
            {
                p = ~p;
                if (p == 0 || p == spectrum.Axis.Length || spectrum.Segments[p - 1] != spectrum.Segments[p]) continue;
                if (line.Nm - spectrum.Axis[p - 1] < spectrum.Axis[p] - line.Nm) p--;
            }
            if (searchable != null && !searchable[p]) continue;
            double intensity = line.AkiTimesWeight * Math.Exp(-line.EnergyEv / thermalEv);
            if (line.Stage == 1) intensity *= ionFactor;
            if (intensity > 0) yield return new Peak { Nm = line.Nm, Intensity = intensity, Segment = spectrum.Segments[p] };
        }
    }

    internal JointSpectrum Simulate(JointSpectrum spectrum, string element, double temperature,
        double density, double resolutionNm)
    {
        var lines = TheoreticalLines(spectrum, element, temperature, density)
            .GroupBy(line => line.Segment).ToDictionary(band => band.Key, band => band.ToArray());
        if (lines.Count == 0) return null;
        double sigma = resolutionNm / (2 * Math.Sqrt(2 * Math.Log(2)));
        double radius = 4 * sigma;
        var axis = new List<double>();
        var values = new List<double>();
        var segments = new List<int>();
        for (int start = 0; start < spectrum.Axis.Length;)
        {
            int segment = spectrum.Segments[start];
            int end = start + 1;
            while (end < spectrum.Axis.Length && spectrum.Segments[end] == segment) end++;
            double low = spectrum.Axis[start], high = spectrum.Axis[end - 1];
            var samples = new SortedSet<double>(spectrum.Axis.Skip(start).Take(end - start));
            Peak[] band;
            if (!lines.TryGetValue(segment, out band)) band = new Peak[0];
            // Échantillonne aussi autour des centres pour conserver les raies plus
            // étroites que l'intervalle entre deux canaux du spectromètre.
            foreach (var line in band)
                for (int offset = -8; offset <= 8; offset++)
                {
                    double nm = line.Nm + offset * sigma / 2;
                    if (nm >= low && nm <= high) samples.Add(nm);
                }
            double[] grid = samples.ToArray();
            var intensity = new double[grid.Length];
            foreach (var line in band)
            {
                int first = Array.BinarySearch(grid, line.Nm - radius);
                if (first < 0) first = ~first;
                for (int i = first; i < grid.Length && grid[i] <= line.Nm + radius; i++)
                {
                    double distance = (grid[i] - line.Nm) / sigma;
                    intensity[i] += line.Intensity * Math.Exp(-.5 * distance * distance);
                }
            }
            axis.AddRange(grid);
            values.AddRange(intensity);
            segments.AddRange(Enumerable.Repeat(segment, grid.Length));
            start = end;
        }
        return new JointSpectrum { Axis = axis.ToArray(), Values = values.ToArray(), Segments = segments.ToArray() };
    }

    internal Result[] Rank(MaterialZone zone, int percent, double temperature, double density, double resolutionNm)
    {
        var spectrum = zone.Spectrum;
        double half = resolutionNm / 2;
        var measured = new List<Peak>();
        var searchable = new bool[spectrum.Axis.Length];
        var profile = zone.CorrectedProfile;
        for (int p = 7; p < spectrum.Axis.Length - 7; p++)
        {
            int segment = spectrum.Segments[p];
            if (spectrum.Segments[p - 7] != segment || spectrum.Segments[p + 7] != segment ||
                double.IsNaN(spectrum.Values[p])) continue;
            if (zone.Saturation != null && Array.IndexOf(zone.Saturation, true, p - 4, 9) >= 0) continue;
            searchable[p] = true;
            if (profile.Peaks[p] <= 0) continue;
            var fit = FittedPeak.Fit(spectrum.Axis, profile.Corrected, p);
            if (fit != null)
                measured.Add(new Peak { Nm = fit.Center, Intensity = profile.Corrected[p], Contrast = profile.Peaks[p], Segment = segment });
        }
        var measuredBands = measured.GroupBy(p => p.Segment)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Nm).ToArray());
        var results = new List<Result>();
        foreach (string element in elements.Keys)
        {
            var expected = TheoreticalLines(spectrum, element, temperature, density, searchable).ToArray();
            if (expected.Length == 0) continue;
            var matches = new List<Match>();
            foreach (var band in expected.GroupBy(p => p.Segment))
            {
                Peak[] observed;
                if (!measuredBands.TryGetValue(band.Key, out observed)) observed = new Peak[0];
                var remaining = band.OrderBy(p => p.Nm).ToList();
                var used = new HashSet<Peak>();
                while (remaining.Count > 0)
                {
                    var strongest = remaining.OrderByDescending(p => p.Intensity).First();
                    double total = remaining.Where(p => Math.Abs(p.Nm - strongest.Nm) <= half).Sum(p => p.Intensity);
                    remaining.RemoveAll(p => Math.Abs(p.Nm - strongest.Nm) <= half);
                    strongest.Intensity = total;
                    var nearest = observed.Where(p => !used.Contains(p) && Math.Abs(p.Nm - strongest.Nm) <= half)
                        .OrderBy(p => Math.Abs(p.Nm - strongest.Nm)).FirstOrDefault();
                    if (nearest != null) used.Add(nearest);
                    matches.Add(new Match { Theory = strongest, Measured = nearest });
                }
            }
            double cutoff = matches.Where(m => m.Measured != null).Select(m => m.Measured.Contrast)
                .DefaultIfEmpty(0).Max() * percent / 100;
            foreach (var match in matches)
                if (match.Measured != null && match.Measured.Contrast < cutoff) match.Measured = null;
            results.Add(Score(element, matches, resolutionNm));
        }
        return results.OrderByDescending(r => r.Score).ThenByDescending(r => r.Matched)
            .ThenBy(r => r.Element, StringComparer.Ordinal).ToArray();
    }

    static Result Score(string element, List<Match> matches, double resolutionNm)
    {
        var ordered = matches.OrderByDescending(m => m.Theory.Intensity).ToArray();
        double maximum = ordered[0].Theory.Intensity;
        double threshold = maximum / 10;
        int binSize = ordered.Length >= 20 ? 10 : 4;
        var bins = ordered.Select((m, i) => new { Match = m, Bin = i / binSize }).GroupBy(row => row.Bin)
            .Where(bin => bin.Count() == binSize)
            .Select(bin => new { Rate = bin.Count(row => row.Match.Measured != null) / (double)binSize,
                Minimum = bin.Min(row => row.Match.Theory.Intensity) }).ToArray();
        if (bins.Any(bin => bin.Rate > .5))
            threshold = bins.Where(bin => bin.Rate >= .3).Min(bin => bin.Minimum);

        var kept = ordered.Where(m => m.Theory.Intensity >= threshold).ToArray();
        var detected = kept.Where(m => m.Measured != null).ToArray();
        var result = new Result { Element = element, Expected = kept.Length, Matched = detected.Length, StrongLines = "" };
        if (detected.Length == 0) return result;
        double dot = detected.Sum(m => m.Theory.Intensity / maximum * m.Measured.Intensity);
        double theoryNorm = detected.Sum(m => Math.Pow(m.Theory.Intensity / maximum, 2));
        double observedNorm = detected.Sum(m => m.Measured.Intensity * m.Measured.Intensity);
        result.Similarity = Math.Min(1, dot / Math.Sqrt(theoryNorm * observedNorm));
        double matchedIntensity = detected.Sum(m => m.Theory.Intensity);
        result.Shift = detected.Sum(m => m.Theory.Intensity *
            (1 - Math.Abs(m.Theory.Nm - m.Measured.Nm) / resolutionNm)) / matchedIntensity;
        int n = detected.Length;
        result.Score = matchedIntensity / kept.Sum(m => m.Theory.Intensity) * (result.Shift + (n - 1) * result.Similarity) / n;
        result.StrongLines = string.Join("  |  ", detected.Take(5).Select(m =>
            string.Format("{0:F3}/{1:F3} nm ({2:F0} %)", m.Theory.Nm, m.Measured.Nm, 100 * m.Theory.Intensity / maximum)));
        return result;
    }
}
