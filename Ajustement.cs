using System;
using System.Collections.Generic;
using System.Linq;

sealed class FittedPeak
{
    public double Center, Sigma, Gamma, Quality, Strength;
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
    public List<Finding> FitLines(MaterialZone zone)
    {
        var s = zone.Spectrum;
        var profile = zone.CorrectedProfile;
        var results = new List<Finding>();
        for (int p = 7; p < s.Axis.Length-7; p++)
        {
            if (profile.Peaks[p] <= 0) continue;
            if (zone.Saturation != null && zone.Saturation.Skip(p-4).Take(9).Any(v => v))
            {
                zone.RejectedSaturated++;
                continue;
            }
            var fit = FittedPeak.Fit(s.Axis, profile.Corrected, p);
            if (fit == null) continue;
            fit.Strength = profile.Peaks[p];
            var nearby = new Dictionary<string,Line>();
            for (int i = Lower(axis,fit.Center-.06); i < axis.Length && axis[i] <= fit.Center+.06; i++)
            {
                int k = Lower(s.Axis,axis[i]);
                if (k >= s.Axis.Length || s.Segments[k] != s.Segments[p] ||
                    (k > 0 && s.Axis[k] != axis[i] && s.Segments[k-1] != s.Segments[p])) continue;
                Line earlier;
                if (!nearby.TryGetValue(lines[i].Element,out earlier) ||
                    Math.Abs(axis[i]-fit.Center) < Math.Abs(earlier.Nm-fit.Center))
                    nearby[lines[i].Element] = lines[i];
            }
            var input = zone.Inputs.First(i => Array.BinarySearch(i.Wavelengths,s.Axis[p]) >= 0);
            foreach (var line in nearby.Values)
                results.Add(new Finding { Line=line, Input=input, Pixel=Array.BinarySearch(input.Wavelengths,s.Axis[p]),
                    Fit=fit, Detected=true, Alternatives=nearby.Count-1, Contrast=fit.Strength });
        }
        return results.OrderByDescending(f => f.Weight).ThenBy(f => f.Line.Nm)
            .GroupBy(f => new { f.Line.Element, f.Line.Nm }).Select(g => g.First()).ToList();
    }

    public static double Confidence(IEnumerable<Finding> matches)
    {
        return 100 * matches.Where(f => f.Detected).OrderByDescending(f => f.Weight)
            .Take(6).Sum(f => f.Weight)/6;
    }

    public string Rank(MaterialZone zone)
    {
        var groups = zone.Fitted.GroupBy(f => f.Line.Element).Where(g => g.Count() >= 3);
        zone.NistCandidates = groups.Select(g => new NistSignatures.Candidate {
            Element=g.Key, Peaks=g.Count(), Score=Confidence(g) })
            .OrderByDescending(c => c.Score).ThenBy(c => c.Element,StringComparer.Ordinal).Take(3).ToArray();
        var result = new List<string>();
        var ranked = zone.NistCandidates;
        if (ranked.Length == 0) result.Add("Aucun candidat avec trois raies distinctes.");
        else if (ranked[0].Score < 40 || (ranked.Length > 1 && ranked[0].Score <= 1.25*ranked[1].Score))
            result.Add("Classement incertain");
        else result.Add("Piste principale : " + ranked[0].Element);
        foreach (var c in ranked)
        {
            result.Add(string.Format("{0} · {1} raies · indice {2:F1}/100", c.Element,c.Peaks,c.Score));
            result.Add(string.Join(", ", zone.Fitted.Where(f => f.Line.Element == c.Element).Take(6)
                .Select(f => string.Format("{0:F3}/{1:F3}", f.Fit.Center,f.Line.Nm))));
        }
        result.Add("Centres ajustés / NIST (nm) · indice expérimental");
        return string.Join("\r\n", result);
    }
}
