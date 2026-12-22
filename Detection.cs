using System;
using System.Reflection;

[assembly: AssemblyVersion("1.10.0.0")]
[assembly: AssemblyFileVersion("1.10.0.0")]

sealed class PeakAnalysis
{
    public readonly double[] Corrected;
    public readonly double[] Peaks;

    public PeakAnalysis(double[] values, int[] segments)
    {
        Corrected = new double[values.Length];
        Peaks = new double[values.Length];
        int start = 0;
        while (start < values.Length)
        {
            if (!Finite(values[start])) { start++; continue; }
            int end = start + 1;
            while (end < values.Length && Finite(values[end]) &&
                (segments == null || segments[end] == segments[start])) end++;
            Analyze(values, start, end);
            start = end;
        }
    }

    static bool Finite(double value)
    {
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    static double Median(double[] buffer, int count)
    {
        Array.Sort(buffer, 0, count);
        return (buffer[(count - 1) / 2] + buffer[count / 2]) / 2;
    }

    void Analyze(double[] raw, int start, int end)
    {
        int length = end - start;
        // SNIP linéaire à fenêtre décroissante. Chaque passe lit le fond précédent.
        var baseline = new double[length];
        var next = new double[length];
        Array.Copy(raw, start, baseline, 0, length);
        for (int radius = Math.Min(24, (length - 1) / 2); radius >= 1; radius--)
        {
            Array.Copy(baseline, next, length);
            for (int i = radius; i < length - radius; i++)
                next[i] = Math.Min(baseline[i], (baseline[i-radius] + baseline[i+radius]) / 2);
            var swap = next;
            next = baseline;
            baseline = swap;
        }
        for (int i = 0; i < length; i++) Corrected[start+i] = raw[start+i] - baseline[i];

        var work = new double[65];
        for (int p = start + 7; p < end - 7; p++)
        {
            double peak = Corrected[p];
            if (peak <= Corrected[p-1] || peak < Corrected[p+1]) continue;
            int left = Math.Max(start, p-32), right = Math.Min(end-1, p+32);
            int n = right - left;
            for (int j = 0; j < n; j++) work[j] = raw[left+j+1] - raw[left+j];
            double slope = Median(work, n);
            for (int j = 0; j < n; j++) work[j] = Math.Abs(work[j] - slope);
            // MAD des différences premières, convertie en écart type du signal.
            double noise = 1.4826 * Median(work, n) / Math.Sqrt(2);
            for (int j = 0; j <= n; j++) work[j] = Corrected[left+j];
            double prominence = peak - Median(work, n+1);
            if (prominence >= Math.Max(5, 5 * noise)) Peaks[p] = prominence;
        }
    }
}
