using System;
using System.Collections.Generic;
using System.Linq;

sealed class FittedPeak
{
    public double Center, Sigma, Gamma, Quality, Strength;
    public string[] CandidateElements;
    public string Model { get { return Gamma == 0 ? "Gauss" : "Voigt"; } }

    // Transformée de Fourier du produit des fonctions caractéristiques.
    // Les facteurs constants sont absorbés par l'amplitude ajustée.
    public static double Shape(double x, double sigma, double gamma)
    {
        if (gamma == 0) return Math.Exp(-.5 * x * x / (sigma * sigma));
        double step = 7 / (64 * sigma);
        double factor = 2 * Math.Cos(x * step);
        double previous = 1, current = factor / 2, sum = 1;
        for (int j = 1; j <= 64; j++)
        {
            double t = j * step;
            int weight = j == 64 ? 1 : (j % 2 == 0 ? 2 : 4);
            sum += weight * current * Math.Exp(-.5 * sigma * sigma * t * t - gamma * t);
            double next = factor * current - previous;
            previous = current;
            current = next;
        }
        return sum * step / 3;
    }

    public static FittedPeak Fit(double[] axis, double[] signal, int p)
    {
        double unit = (axis[p+4] - axis[p-4]) / 8;
        if (!(unit > 0)) return null;
        double mean = 0, variance = 0;
        for (int i = p-4; i <= p+4; i++) mean += signal[i] / 9;
        for (int i = p-4; i <= p+4; i++) variance += Math.Pow(signal[i]-mean, 2);
        if (!(variance > 0)) return null;
        var best = new FittedPeak { Center = axis[p], Sigma = unit, Quality = -1 };
        // À centre et largeurs fixés, résoudre amplitude et constante par moindres carrés.
        Action<double,double,double> trial = (center,sigma,gamma) => {
            if (sigma < .45*unit || sigma > 3*unit || gamma < 0 || gamma > 2.5*unit ||
                Math.Abs(center-axis[p]) > .75*unit) return;
            double sum = 0, squares = 0, product = 0;
            for (int i = p-4; i <= p+4; i++)
            {
                double v = Shape(axis[i]-center, sigma, gamma);
                sum += v;
                squares += v*v;
                product += v*(signal[i]-mean);
            }
            double spread = squares - sum*sum/9;
            if (product <= 0 || spread <= 0) return;
            double quality = Math.Min(1, product*product/(spread*variance));
            if (quality > best.Quality)
                best = new FittedPeak { Center=center, Sigma=sigma, Gamma=gamma, Quality=quality };
        };
        for (int j = 2; j <= 12; j++) trial(axis[p], j*unit/4, 0);
        for (int pass = 0; pass < 2; pass++)
        {
            var gaussian = best;
            if (pass == 1)
                for (int j = 1; j <= 4; j++)
                    trial(gaussian.Center, Math.Max(.45*unit, gaussian.Sigma-j*.25*unit), j*.5*unit);
            for (double delta = unit*.5; delta >= unit/64; delta /= 2)
            {
                var old = best;
                trial(old.Center-delta, old.Sigma, old.Gamma);
                trial(old.Center+delta, old.Sigma, old.Gamma);
                old = best;
                trial(old.Center, old.Sigma-delta, old.Gamma);
                trial(old.Center, old.Sigma+delta, old.Gamma);
                if (pass == 0) continue;
                old = best;
                trial(old.Center, old.Sigma, old.Gamma+delta);
                trial(old.Center, old.Sigma, old.Gamma-delta);
            }
            if (pass == 1 && best.Quality < gaussian.Quality + .0005) best = gaussian;
        }
        return best.Quality >= .80 ? best : null;
    }
}

sealed partial class Evidence
{
    // Par catalogue et milieu (air/vide), une seule grille de référence en mémoire.
    sealed class ReferenceGrid {
        public double[] Axis;
        public int[] Segments;
        public Dictionary<Tuple<int,string,int>,List<Line>> Lines;
        public Dictionary<Tuple<int,string,int>,double> Maxima;
    }
    readonly object gridLock=new object();
    ReferenceGrid lastGrid;
    ReferenceGrid References(JointSpectrum s){
        lock(gridLock){
            if(lastGrid!=null && lastGrid.Axis.SequenceEqual(s.Axis) &&
               lastGrid.Segments.SequenceEqual(s.Segments))return lastGrid;
            return lastGrid=PrepareGrid(s);
        }
    }
    ReferenceGrid PrepareGrid(JointSpectrum s){
        var referenceLines = new Dictionary<Tuple<int, string, int>, List<Line>>();
        var strongestLines = new Dictionary<Tuple<int, string, int>, double>();
        for (int first = 0; first < s.Axis.Length;)
        {
            int segment = s.Segments[first];
            int end = first + 1;
            while (end < s.Axis.Length && s.Segments[end] == segment) end++;
            if (end - first > 14)
                for (int i = Lower(axis, s.Axis[first + 7]); i < axis.Length && axis[i] <= s.Axis[end - 8]; i++)
                {
                    var line = lines[i];
                    if (double.IsNaN(line.ReferenceIntensity)) continue;
                    var key = Tuple.Create(segment, line.Element, line.Ion);
                    double previous;
                    strongestLines.TryGetValue(key, out previous);
                    strongestLines[key] = Math.Max(previous, line.ReferenceIntensity);
                    List<Line> ranked;
                    if (!referenceLines.TryGetValue(key, out ranked))
                        referenceLines[key] = ranked = new List<Line>();
                    ranked.Add(line);
                }
            first = end;
        }
        foreach(var key in referenceLines.Keys.ToArray())
            referenceLines[key]=referenceLines[key].OrderByDescending(l=>l.ReferenceIntensity).Take(6).ToList();
        return new ReferenceGrid{Axis=(double[])s.Axis.Clone(),Segments=(int[])s.Segments.Clone(),
            Lines=referenceLines,Maxima=strongestLines};
    }

    public List<Finding> FitLines(MaterialZone zone)
    {
        var s = zone.Spectrum;
        var profile = zone.CorrectedProfile;
        var results = new List<Finding>();
        var strongestPeaks = new Dictionary<int, double>();
        var grid = References(s);
        var referenceLines = grid.Lines;
        var strongestLines = grid.Maxima;
        for(int first=0;first<s.Axis.Length;){
            int segment=s.Segments[first],end=first+1;
            while(end<s.Axis.Length && s.Segments[end]==segment)end++;
            double maximum = 0;
            for (int p = first + 7; p < end - 7; p++)
                if (profile.Peaks[p] > maximum && !TouchesSaturation(zone, p)) maximum = profile.Peaks[p];
            strongestPeaks[segment] = maximum;
            first=end;
        }
        var overallMaximum = strongestPeaks.Values.DefaultIfEmpty(0).Max();
        var peakSegments = new Dictionary<Finding, int>();
        for (int p = 7; p < s.Axis.Length-7; p++)
        {
            if (profile.Peaks[p] <= 0) continue;
            if (TouchesSaturation(zone, p))
            {
                zone.RejectedSaturated++;
                continue;
            }
            var fit = FittedPeak.Fit(s.Axis, profile.Corrected, p);
            if (fit == null) continue;
            fit.Strength = profile.Peaks[p];
            var nearby = new Dictionary<string, Finding>();
            for (int i = Lower(axis,fit.Center-.06); i < axis.Length && axis[i] <= fit.Center+.06; i++)
            {
                int k = Lower(s.Axis,axis[i]);
                if (k >= s.Axis.Length || s.Segments[k] != s.Segments[p] ||
                    (k > 0 && s.Axis[k] != axis[i] && s.Segments[k-1] != s.Segments[p])) continue;
                var line = lines[i];
                double referenceMaximum;
                strongestLines.TryGetValue(Tuple.Create(s.Segments[p], line.Element, line.Ion), out referenceMaximum);
                double reference = referenceMaximum <= 0 ? .25 :
                    double.IsNaN(line.ReferenceIntensity) ? .15 :
                    Math.Sqrt(Math.Min(1, line.ReferenceIntensity / referenceMaximum));
                double agreement = Math.Exp(-.5 * Math.Pow((line.Nm - fit.Center) / .025, 2));
                double weight = agreement * reference;
                Finding earlier;
                if (!nearby.TryGetValue(line.Element, out earlier) || weight > earlier.Weight)
                    nearby[line.Element] = new Finding { Line = line, Weight = weight };
            }
            var input = zone.Inputs.First(i => Array.BinarySearch(i.Wavelengths,s.Axis[p]) >= 0);
            fit.CandidateElements = nearby.Keys.OrderBy(symbol => symbol, StringComparer.Ordinal).ToArray();
            int pixel = Array.BinarySearch(input.Wavelengths, s.Axis[p]);
            double measured = Math.Sqrt(fit.Strength / Math.Max(fit.Strength, strongestPeaks[s.Segments[p]]));
            double competition = nearby.Values.Sum(f => f.Weight);
            var leaders=nearby.Values.OrderByDescending(f=>f.Weight).Take(2).ToArray();
            double firstWeight=leaders.Length>0?leaders[0].Weight:0;
            double secondWeight=leaders.Length>1?leaders[1].Weight:0;
            foreach (var finding in nearby.Values)
            {
                // Comparer avant la pondération par la qualité du pic.
                double rival=finding==leaders[0]?secondWeight:firstWeight;
                finding.Contested=rival>0 && finding.Weight<=1.25*rival;
                finding.Input = input;
                finding.Pixel = pixel;
                finding.Fit = fit;
                finding.Detected = true;
                finding.Alternatives = nearby.Count - 1;
                finding.Contrast = fit.Strength;
                finding.Weight *= fit.Quality * measured / Math.Sqrt(1 + Math.Max(0, competition - finding.Weight));
                finding.Weight *= Math.Pow(strongestPeaks[s.Segments[p]] / overallMaximum, .25);
                peakSegments[finding] = s.Segments[p];
                results.Add(finding);
            }
        }
        foreach (var group in results.GroupBy(f => Tuple.Create(peakSegments[f], f.Line.Element, f.Line.Ion)))
        {
            List<Line> references;
            if (!referenceLines.TryGetValue(group.Key, out references)) continue;
            var expected = references;
            double maximum = strongestLines[group.Key];
            double covered = 0, total = 0;
            foreach (var line in expected)
            {
                double relative = Math.Sqrt(line.ReferenceIntensity / maximum);
                total += relative;
                if (group.Any(f => Math.Abs(f.Line.Nm - line.Nm) <= .06 && f.Weight >= .08))
                    covered += relative;
            }
            // Les intensités de catalogue dépendent de la source. Une raie absente
            // atténue le score sans entraîner à elle seule un rejet.
            double coverage = (1 + covered) / (1 + total);
            foreach (var finding in group) finding.Weight *= coverage;
        }
        return results.OrderByDescending(f => f.Weight).ThenBy(f => f.Line.Nm)
            .GroupBy(f => new { f.Line.Element, f.Line.Nm }).Select(g => g.First()).ToList();
    }

    static bool TouchesSaturation(MaterialZone zone, int p)
    {
        if (zone.Saturation == null) return false;
        for (int i = p - 4; i <= p + 4; i++)
            if (zone.Saturation[i]) return true;
        return false;
    }

    public static double Confidence(IEnumerable<Finding> matches)
    {
        double[] strongest = matches.Where(f => f.Detected)
            .Select(f => f.Weight * (f.Contested ? .8 : 1)).OrderByDescending(w=>w).Take(3).ToArray();
        return strongest.Length == 3 ? 100 * Math.Pow(strongest[0] * strongest[1] * strongest[2], 1.0/3) : 0;
    }

    internal static double MinimumContrast(IEnumerable<Finding> detected, int percent)
    {
        return detected.Select(f => f.Contrast).DefaultIfEmpty(0).Max() * percent / 100;
    }

    internal static Finding[] KeepPeaks(IEnumerable<Finding> findings, int percent)
    {
        var detected = findings.Where(f => f.Detected).ToArray();
        if (percent == 0) return detected;
        return detected.GroupBy(f => f.Line.Element).SelectMany(group => {
            double threshold = MinimumContrast(group, percent);
            return group.Where(f => f.Contrast >= threshold);
        }).ToArray();
    }

    internal static NistSignatures.Candidate[] RankCandidates(IEnumerable<Finding> retained, int limit = 6)
    {
        return retained.GroupBy(f => f.Line.Element).Where(g => g.Count() >= 3)
            .Select(g => new NistSignatures.Candidate { Element = g.Key, Peaks = g.Count(), Score = Confidence(g) })
            .OrderByDescending(c => c.Score).ThenBy(c => c.Element, StringComparer.Ordinal).Take(limit).ToArray();
    }

    public string Rank(MaterialZone zone)
    {
        var retained = KeepPeaks(zone.Fitted, zone.MinimumPeakPercent);
        zone.NistCandidates = RankCandidates(retained);
        var result = new List<string>();
        var ranked = zone.NistCandidates;
        if (ranked.Length == 0) result.Add("Aucun candidat avec trois raies distinctes.");
        else if (ranked[0].Score < 40 || (ranked.Length > 1 && ranked[0].Score <= 1.25*ranked[1].Score))
            result.Add("Classement incertain");
        else result.Add("Piste principale : " + ranked[0].Element);
        foreach (var c in ranked.Take(3))
        {
            result.Add(string.Format("{0} · {1} raies · indice {2:F1}/100 · {3} disputées", c.Element,c.Peaks,c.Score, retained.Count(f=>f.Line.Element==c.Element && f.Contested)));
            result.Add(string.Join(", ", retained.Where(f => f.Line.Element == c.Element).Take(6)
                .Select(f => string.Format("{0:F3}/{1:F3}", f.Fit.Center,f.Line.Nm))));
        }
        result.Add("Centres ajustés / NIST (nm) · indice pondéré par le signal et les raies de référence");
        return string.Join("\r\n", result);
    }
}
