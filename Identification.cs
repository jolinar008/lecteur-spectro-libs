using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class MaterialZone
{
    public JointSpectrum Spectrum;
    public CalibratedInput[] Inputs;
    public bool Air;
    public ReferenceSpectra.Hit[] Hits = new ReferenceSpectra.Hit[0];
    public NistSignatures.Candidate[] NistCandidates = new NistSignatures.Candidate[0];
    public string DatabaseName;
    public bool UsesNist;
    public Evidence Evidence;
    public static readonly string[] Modes = { "NIST 1.9.0 · ajustement", "NIST 1.2.1 · adaptatif", "NIST 1.0.0 · fixe" };
    public int Mode;
    public int MinimumPeakPercent;
    public bool Adaptive { get { return Mode != 2; } }
    public bool[] Saturation;
    public int RejectedSaturated;
    public string SaturationReport
    {
        get { return Saturation == null ? "Saturation non évaluée (hors U16)" :
            string.Format("U16 · {0} canaux saturés · {1} pics exclus", Saturation.Count(v => v), RejectedSaturated); }
    }
    readonly object profileLock = new object();
    List<Evidence.Finding> fitted;
    public List<Evidence.Finding> Fitted
    {
        get { lock (profileLock) return fitted ?? (fitted = Evidence.FitLines(this)); }
    }
    PeakAnalysis analysis;
    public PeakAnalysis CorrectedProfile
    {
        get { lock (profileLock) return analysis ?? (analysis = new PeakAnalysis(Spectrum.Values, Spectrum.Segments)); }
    }
    public PeakAnalysis Analysis { get { return Adaptive ? CorrectedProfile : null; } }

    public static string[] Elements(string root, string name, string source, bool tokyo, bool standard)
    {
        if (standard) return new string[0];
        if (tokyo)
        {
            string path = Path.Combine(root, "sampleDB", name + ".txt");
            if (!File.Exists(path)) return new string[0];
            return File.ReadAllText(path).Split(';').Select(s => s.Trim().Split(','))
                .Where(f => f.Length == 2 && System.Text.RegularExpressions.Regex.IsMatch(f[0], "^[A-Z][a-z]?$") && Positive(f[1]))
                .Select(f => f[0]).Distinct().ToArray();
        }
        if (source == "elements") return new[] { name.TrimEnd("0123456789".ToCharArray()) };
        switch (name.Split('_')[0].ToLowerInvariant())
        {
            case "baryte": case "barite": return new[] { "Ba", "S", "O" };
            case "adularia": case "microcline": case "orthoclase": return new[] { "K", "Al", "Si", "O" };
            case "albite": return new[] { "Na", "Al", "Si", "O" };
            case "quartz": return new[] { "Si", "O" };
            case "calcite": return new[] { "Ca", "C", "O" };
            case "pyrite": return new[] { "Fe", "S" };
            case "hematite": case "magnetite": return new[] { "Fe", "O" };
            default: return new string[0];
        }
    }

    static bool Positive(string value)
    {
        double n;
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n > 0;
    }
}

sealed partial class Evidence
{
    public const int DefaultMinimumPeakPercent = 20;
    public sealed class Line
    {
        public string Element;
        public double Nm;
        public double Intensity, ReferenceIntensity;
        public int Ion;
    }
    public sealed class Finding
    {
        public Line Line;
        public CalibratedInput Input;
        public int Pixel, Alternatives;
        public bool Contested;
        public double Contrast;
        public bool Detected;
        public FittedPeak Fit;
        public double Weight;
        public override string ToString()
        {
            if (Fit != null)
                return string.Format("{0} {1:F4} nm · {2} {3:F4} nm · Δ {4:+0.0000;-0.0000;0} nm · R² {5:F3} · {6} autres éléments",
                    Line.Element, Line.Nm, Fit.Model, Fit.Center, Fit.Center-Line.Nm, Fit.Quality, Alternatives);
            return string.Format("{0} {1:F3} nm (NIST)  ·  {2}  ·  {3} autre(s) élément(s) à ±0,06 nm",
                Line.Element, Line.Nm, Detected ? "pic mesuré à " + Input.Wavelengths[Pixel].ToString("F3") + " nm" :
                "aucun pic concordant", Alternatives);
        }
    }
    readonly Line[] lines;
    readonly double[] axis;
    sealed class ElementIndex
    {
        public Line[] Lines;
        public double[] Axis;
    }
    readonly Dictionary<string, ElementIndex> byElement;
    static readonly SearchCache<Evidence> cache = new SearchCache<Evidence>(2);
    public static Evidence Get(string file, bool air)
    {
        return cache.Get(SearchVersion.File(file) + "|" + air, () => new Evidence(file, air));
    }
    public Evidence(string file, bool air)
    {
        lines = NistCatalog.Get(file, air).Entries.Select(row => new Line {
            Nm = row.Nm, Element = row.Element, Intensity = row.Intensity,
            ReferenceIntensity = row.ReferenceIntensity, Ion = row.Ion }).OrderBy(l => l.Nm).ToArray();
        axis = lines.Select(l => l.Nm).ToArray();
        byElement = lines.GroupBy(line => line.Element).ToDictionary(group => group.Key, group => {
            var selected = group.ToArray();
            return new ElementIndex { Lines = selected, Axis = selected.Select(line => line.Nm).ToArray() };
        }, StringComparer.Ordinal);
    }
    static bool Parse(string s, out double n)
    {
        return double.TryParse(s.Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n > 0 && !double.IsInfinity(n);
    }
    static int Lower(double[] a, double v) { int i = Array.BinarySearch(a, v); if (i < 0) return ~i; while (i > 0 && a[i-1] == v) i--; return i; }
    public string[] ElementsInRange(double[] wavelengths)
    {
        int first = Lower(axis, wavelengths[0]), last = Lower(axis, wavelengths[wavelengths.Length - 1]);
        return lines.Skip(first).Take(last - first).Select(line => line.Element).Distinct()
            .OrderBy(element => element, StringComparer.Ordinal).ToArray();
    }
    public Line[] ReferenceLines(JointSpectrum spectrum, string element)
    {
        var result = new List<Line>();
        ElementIndex index;
        if (!byElement.TryGetValue(element, out index)) return result.ToArray();
        for (int j = Lower(index.Axis, spectrum.Axis[0]); j < index.Axis.Length && index.Axis[j] <= spectrum.Axis.Last(); j++)
        {
            int p = Lower(spectrum.Axis, index.Axis[j]);
            if (p > 0 && spectrum.Axis[p] != index.Axis[j] && spectrum.Segments[p - 1] != spectrum.Segments[p]) continue;
            result.Add(index.Lines[j]);
        }
        return result.ToArray();
    }
    public List<Finding> Find(MaterialZone zone, string element, out List<double> gap)
    {
        if (zone.Mode == 0)
        {
            gap = new List<double>();
            return zone.Fitted.Where(f => f.Line.Element == element).ToList();
        }
        return FindWithProfile(zone, element, out gap, zone.Analysis);
    }

    public List<Finding> FindWithProfile(MaterialZone zone, string element, out List<double> gap, PeakAnalysis profile, bool positionsOnly = false)
    {
        var s = zone.Spectrum;
        var found = new Dictionary<int, Finding>();
        gap = new List<double>();
        ElementIndex index;
        if (!byElement.TryGetValue(element, out index)) return new List<Finding>();
        for (int j = Lower(index.Axis, s.Axis[0]); j < index.Axis.Length && index.Axis[j] <= s.Axis.Last(); j++)
        {
            Line l = index.Lines[j];
            int p = Lower(s.Axis, l.Nm);
            if (p > 0 && s.Axis[p] != l.Nm && s.Segments[p-1] != s.Segments[p]) { gap.Add(l.Nm); continue; }
            if (p > 0 && l.Nm - s.Axis[p-1] < s.Axis[p] - l.Nm) p--;
            int center = p;
            double best = double.NegativeInfinity;
            for (int k = Lower(s.Axis, l.Nm - .06); !positionsOnly && k < s.Axis.Length && s.Axis[k] <= l.Nm + .06; k++)
            {
                if (k < 7 || k+7 >= s.Axis.Length || s.Segments[k-7] != s.Segments[k+7] || s.Segments[k] != s.Segments[center]) continue;
                if (profile != null)
                {
                    if (profile.Peaks[k] > 0 && profile.Peaks[k] > best)
                    {
                        best = profile.Peaks[k];
                        p = k;
                    }
                    continue;
                }
                double bg = (s.Values[k-7] + s.Values[k+7]) / 2;
                double contrast = s.Values[k] - bg;
                if (s.Values[k] > s.Values[k-1] && s.Values[k] >= s.Values[k+1] && contrast >= Math.Max(100, .12*bg) && contrast > best)
                { best = contrast; p = k; }
            }
            var input = zone.Inputs.First(i => Array.BinarySearch(i.Wavelengths, s.Axis[p]) >= 0);
            int pixel = Array.BinarySearch(input.Wavelengths, s.Axis[p]);
            if (pixel < 7 || pixel+7 >= input.Wavelengths.Length) continue;
            var other = new HashSet<string>();
            for (int k = Lower(axis, s.Axis[p] - .06); k < axis.Length && axis[k] <= s.Axis[p]+.06; k++)
                if (lines[k].Element != element) other.Add(lines[k].Element);
            var item = new Finding { Line = l, Input = input, Pixel = pixel, Detected = best > double.NegativeInfinity,
                Alternatives = other.Count, Contrast = best };
            Finding old;
            if (!found.TryGetValue(p, out old) || (item.Detected && !old.Detected) ||
                (item.Detected == old.Detected && Math.Abs(l.Nm-s.Axis[p]) < Math.Abs(old.Line.Nm-s.Axis[p]))) found[p] = item;
        }
        return found.Values.OrderByDescending(f => f.Detected).ThenBy(f => f.Alternatives).ThenByDescending(f => f.Contrast).ToList();
    }
}

static class NistWavelength
{
    public static double ForComparison(string[] fields, double tabulated, bool air)
    {
        // The bundled ASD export uses the standard mixed convention despite its column labels:
        // vacuum outside the 200–2000 nm band and air inside it.
        if (air) return tabulated;
        bool tabulatedInAir = tabulated >= 200 && tabulated < 2000;
        if (fields.Length > 10 && (Math.Abs(tabulated - 200) < 0.1 || Math.Abs(tabulated - 2000) < 1))
        {
            double lower, upper;
            if (double.TryParse(fields[9].Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out lower) &&
                double.TryParse(fields[10].Trim('"'), NumberStyles.Float, CultureInfo.InvariantCulture, out upper))
                tabulatedInAir = upper - lower > 5000 && upper - lower < 50000;
        }
        if (!tabulatedInAir) return tabulated;
        double vacuum = tabulated;
        for (int i = 0; i < 2; i++)
        {
            double sigmaSquared = Math.Pow(1000 / vacuum, 2);
            vacuum = tabulated * (1 + 1e-8 * (8060.51 + 2480990 / (132.274 - sigmaSquared) +
                17455.7 / (39.32957 - sigmaSquared)));
        }
        return vacuum;
    }
}

sealed class LocalStandards
{
    public string Material, Specimen;
    public double[] Axis, Values;
    public int[] Segments;
    public static IEnumerable<LocalStandards> Read(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (string file in Directory.GetFiles(folder, "*.std"))
        using (var r = new BinaryReader(File.OpenRead(file)))
        {
            if (r.ReadInt32() != 1) throw new InvalidDataException("Étalon incompatible : " + file);
            var sample = new LocalStandards { Material = r.ReadString(), Specimen = r.ReadString() };
            int n = r.ReadInt32();
            if (n < 2 || n*20L != r.BaseStream.Length-r.BaseStream.Position) throw new InvalidDataException("Étalon incomplet : " + file);
            sample.Axis = new double[n]; sample.Values = new double[n]; sample.Segments = new int[n];
            for (int i=0; i<n; i++) { sample.Axis[i]=r.ReadDouble(); sample.Values[i]=r.ReadDouble(); sample.Segments[i]=r.ReadInt32(); }
            yield return sample;
        }
    }
    public static void Prompt(Form owner, string folder, JointSpectrum s)
    {
        using (var form = new Form { Text="Enregistrer la moyenne de la zone sélectionnée", ClientSize=new Size(500,180), StartPosition=FormStartPosition.CenterParent })
        {
            var material = new TextBox { Left=12, Top=33, Width=470 };
            var specimen = new TextBox { Left=12, Top=93, Width=470 };
            var save = new Button { Left=360,Top=137,Text="Enregistrer",AutoSize=true, DialogResult=DialogResult.OK, Enabled=false };
            EventHandler change = delegate { save.Enabled=material.Text.Trim().Length>0 && specimen.Text.Trim().Length>0; };
            material.TextChanged+=change; specimen.TextChanged+=change;
            form.Controls.AddRange(new Control[]{ new Label { Left=12,Top=10,AutoSize=true,Text="Matériau connu" },material,
                new Label { Left=12,Top=69,AutoSize=true,Text="Identifiant physique unique (réutiliser pour les tirs du même échantillon)" }, specimen, save });
            form.AcceptButton=save;
            if (form.ShowDialog(owner)!=DialogResult.OK) return;
            Directory.CreateDirectory(folder);
            string file=Path.Combine(folder,Guid.NewGuid().ToString("N"));
            try {
                using(var w=new BinaryWriter(File.Create(file+".tmp"))) {
                    w.Write(1); w.Write(material.Text.Trim()); w.Write(specimen.Text.Trim()); w.Write(s.Axis.Length);
                    for(int i=0;i<s.Axis.Length;i++){w.Write(s.Axis[i]); w.Write(s.Values[i]); w.Write(s.Segments[i]);}
                }
                File.Move(file+".tmp",file+".std");
            } finally { if(File.Exists(file+".tmp")) File.Delete(file+".tmp"); }
            MessageBox.Show(owner,"Étalon enregistré dans "+folder);
        }
    }
    public static string Validate(string folder)
    {
        var samples=Read(folder).ToList();
        if(samples.Select(s=>s.Specimen).Distinct(StringComparer.OrdinalIgnoreCase).Count()<2)
            return "Enregistrez plusieurs échantillons physiques distincts de chaque matériau pour évaluer la classification.";
        var report=new System.Text.StringBuilder("Échantillon écarté de l’apprentissage · matériau connu → proposition");
        foreach(var test in samples) {
            double best=double.NegativeInfinity; string label="indéterminé";
            var grid=Enumerable.Range(0,1024).Select(i=>test.Axis[0]+i*(test.Axis.Last()-test.Axis[0])/1023).ToArray();
            var measured=ReferenceSpectra.Interpolate(test.Axis,test.Values,grid,test.Segments);
            foreach(var train in samples.Where(s=>!string.Equals(s.Specimen,test.Specimen,StringComparison.OrdinalIgnoreCase))) {
                var y=ReferenceSpectra.Interpolate(train.Axis,train.Values,grid,train.Segments);
                int n,total; double score=ReferenceSpectra.Similarity(measured,y,out n,out total);
                if(score>best){ best=score; label=train.Material; }
            }
            report.AppendFormat("\r\n{0} · {1} → {2}",test.Specimen,test.Material,label);
        }
        return report.ToString();
    }
}

sealed class ProfileOverlay : Control
{
    public JointSpectrum Measured;
    public double[] Corrected;
    public JointSpectrum Theoretical;
    public string TheoreticalLegend;
    public double[] Pixel;
    public ReferenceSpectra.Hit Candidate;
    public Evidence.Line[] ReferenceLines = new Evidence.Line[0];
    public double[] SelectedLines = new double[0];
    public string DatabaseName;
    public string ReferenceElement;
    public bool ReferenceMatchesOnly;
    public event Action<int, double, string> PeakClicked;
    double zoomStart = double.NaN, zoomEnd;
    int selectedPeak = -1;
    double[] selectedTrace;
    Rectangle plotBounds;

    public ProfileOverlay()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.White;
        TabStop = true;
        AccessibleName = "Profil spectral. Molette pour zoomer ou dézoomer. Double-clic pour réinitialiser.";
    }

    double ViewStart { get { return double.IsNaN(zoomStart) ? Measured.Axis[0] : zoomStart; } }
    double ViewEnd { get { return double.IsNaN(zoomStart) ? Measured.Axis.Last() : zoomEnd; } }

    public void ResetZoom()
    {
        zoomStart = double.NaN;
        Invalidate();
    }

    public void ClearPeak()
    {
        selectedPeak = -1;
        selectedTrace = null;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        if (!ContainsFocus) Focus();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Measured == null || !plotBounds.Contains(e.Location) || e.Delta == 0) return;
        double full = Measured.Axis.Last() - Measured.Axis[0];
        double span = ViewEnd - ViewStart;
        double min = Math.Min(1, full);
        double next = Math.Max(min, Math.Min(full, span * Math.Pow(1.5, -e.Delta / 120.0)));
        if (next >= full) { ResetZoom(); return; }
        double fraction = (e.X - plotBounds.Left) / (double)plotBounds.Width;
        double anchor = ViewStart + span * fraction;
        zoomStart = Math.Max(Measured.Axis[0], Math.Min(Measured.Axis.Last() - next, anchor - next * fraction));
        zoomEnd = zoomStart + next;
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && plotBounds.Contains(e.Location)) ResetZoom();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (Measured == null || e.Button != MouseButtons.Left || !plotBounds.Contains(e.Location)) return;
        double radius = Math.Max(6, Font.Height * .65);
        double best = radius * radius;
        int closest = -1;
        double[] chosen = null;
        var mean = Corrected ?? Measured.Values;
        foreach (var trace in new[] { mean, Corrected == null ? Pixel : null })
        {
            if (trace == null) continue;
            double max = VisibleMaximum(trace);
            for (int i = 1; i < trace.Length - 1; i++)
            {
                if (Measured.Axis[i] < ViewStart || Measured.Axis[i] > ViewEnd ||
                    Measured.Segments[i-1] != Measured.Segments[i+1] ||
                    !IsFinite(trace[i-1]) || !IsFinite(trace[i]) || !IsFinite(trace[i+1]) ||
                    trace[i] <= 0 || trace[i] <= trace[i-1] || trace[i] < trace[i+1]) continue;
                PointF peak = TracePoint(i, trace, max);
                double dx = peak.X - e.X, dy = peak.Y - e.Y;
                double distance = dx*dx + dy*dy;
                if (distance > best) continue;
                best = distance;
                closest = i;
                chosen = trace;
            }
        }
        if (closest < 0) return;
        selectedPeak = closest;
        selectedTrace = chosen;
        Invalidate();
        if (PeakClicked != null)
            PeakClicked(closest, chosen[closest], chosen == Pixel ? "Pixel" :
                Corrected == null ? "Moyenne de zone" : "Moyenne corrigée SNIP");
    }

    double VisibleMaximum(double[] data)
    {
        double max = 0;
        for (int i = 0; i < data.Length; i++)
            if (Measured.Axis[i] >= ViewStart && Measured.Axis[i] <= ViewEnd && IsFinite(data[i]))
                max = Math.Max(max, Math.Abs(data[i]));
        return max > 0 ? max : 1;
    }

    float PlotX(double nm)
    {
        return plotBounds.Left + (float)((nm - ViewStart) / (ViewEnd - ViewStart)) * plotBounds.Width;
    }

    PointF TracePoint(int i, double[] data, double max)
    {
        return new PointF(PlotX(Measured.Axis[i]),
            plotBounds.Bottom - (float)Math.Min(1, Math.Max(0, data[i] / max)) * plotBounds.Height);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if(Measured==null) return;
        var s=Measured;
        var r=Candidate==null ? null : ReferenceSpectra.Interpolate(Candidate.Axis,Candidate.Values,s.Axis);
        bool nist = r == null && !string.IsNullOrEmpty(ReferenceElement);
        var rect=new Rectangle(50,48,Width-80,Height-(nist ? 108 : 80));
        plotBounds = rect;
        if(rect.Width<5 || rect.Height<5) return;
        e.Graphics.DrawRectangle(Pens.Gray,rect);
        e.Graphics.DrawString((Corrected != null ? "Moyenne corrigée SNIP (bleu)" : Pixel == null ? "Moyenne de la zone (bleu)" : "Moyenne de la zone (bleu) · Pixel sélectionné (vert)") +
            " · Signaux normalisés séparément",
            Font, Brushes.Black, 7, 5);
        string reference = r != null ? DatabaseName + " · " + Candidate.Name + " (orange)" :
            nist ? DatabaseName + " · positions de " + ReferenceElement + " (orange) · " + ReferenceLines.Length +
                (ReferenceMatchesOnly ? " raie(s) concordante(s)" : " raie(s), toutes") : "Aucun profil de référence affiché";
        if (TheoreticalLegend != null) reference = TheoreticalLegend;
        if (SelectedLines.Length > 0) reference += " · Sélection (violet)";
        TextRenderer.DrawText(e.Graphics, reference, Font, new Rectangle(5, 23, Width - 10, 23), Color.Black,
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        double span = ViewEnd - ViewStart;
        if (span <= 0) return;
        foreach(var label in new[]{0,1,2,3,4}) {
            double fraction=label/4.0;
            string tick = (ViewStart + fraction * span).ToString(span < 20 ? "F3" : "F1") + " nm";
            float labelWidth = e.Graphics.MeasureString(tick, Font).Width;
            float left = Math.Max(0, Math.Min(Width - labelWidth, rect.Left + (float)fraction * rect.Width - labelWidth / 2));
            e.Graphics.DrawString(tick, Font, Brushes.Black, left, rect.Bottom + (nist ? 32 : 4));
        }
        if (nist)
        {
            // ASD relative intensities come from different sources and are not a predicted LIBS spectrum.
            // Keep wavelength markers in their own lane, without inventing intensities for missing values.
            int bottom = rect.Bottom + 26;
            e.Graphics.DrawString("NIST", Font, Brushes.DarkOrange, 7, bottom-14);
            e.Graphics.DrawLine(Pens.Gainsboro, rect.Left, bottom, rect.Right, bottom);
            foreach (var line in ReferenceLines)
            {
                if (!IsFinite(line.Nm) || line.Nm < ViewStart || line.Nm > ViewEnd) continue;
                float x = PlotX(line.Nm);
                e.Graphics.DrawLine(Pens.DarkOrange, x, bottom, x, bottom-14);
            }
        }
        var state = e.Graphics.Save();
        e.Graphics.SetClip(Rectangle.Inflate(rect, 1, 1));
        DrawTrace(e.Graphics, r, Pens.DarkOrange);
        DrawTrace(e.Graphics, Corrected ?? s.Values, Pens.RoyalBlue);
        if (Corrected == null) DrawTrace(e.Graphics, Pixel, Pens.SeaGreen);
        DrawTheoretical(e.Graphics);
        e.Graphics.Restore(state);
        if (selectedPeak >= 0 && s.Axis[selectedPeak] >= ViewStart && s.Axis[selectedPeak] <= ViewEnd)
        {
            var point = TracePoint(selectedPeak, selectedTrace, VisibleMaximum(selectedTrace));
            e.Graphics.FillEllipse(Brushes.DarkViolet, point.X-4, point.Y-4, 8, 8);
            e.Graphics.DrawEllipse(Pens.White, point.X-4, point.Y-4, 8, 8);
        }
        using (var marker = new Pen(Color.DarkViolet) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
            foreach (double nm in SelectedLines)
            {
                if (nm < ViewStart || nm > ViewEnd) continue;
                float x = PlotX(nm);
                e.Graphics.DrawLine(marker, x, rect.Top, x, rect.Bottom+(nist ? 26 : 0));
            }
    }

    void DrawTheoretical(Graphics graphics)
    {
        var model = Theoretical;
        if (model == null) return;
        int first = Array.BinarySearch(model.Axis, ViewStart);
        int last = Array.BinarySearch(model.Axis, ViewEnd);
        first = first < 0 ? ~first : first;
        last = last < 0 ? ~last - 1 : last;
        double max = 0;
        for (int i = first; i <= last; i++) max = Math.Max(max, model.Values[i]);
        if (max <= 0) return;

        first = Math.Max(0, first - 1);
        last = Math.Min(model.Axis.Length - 1, last + 1);
        var points = new List<PointF>();
        using (var pen = new Pen(Color.DarkOrange, 1.5f))
        {
            for (int i = first; i <= last; i++)
            {
                if (points.Count > 0 && model.Segments[i] != model.Segments[i - 1])
                {
                    if (points.Count > 1) graphics.DrawLines(pen, points.ToArray());
                    points.Clear();
                }
                points.Add(new PointF(PlotX(model.Axis[i]),
                    plotBounds.Bottom - (float)Math.Min(1, model.Values[i] / max) * plotBounds.Height));
            }
            if (points.Count > 1) graphics.DrawLines(pen, points.ToArray());
        }
    }

    void DrawTrace(Graphics graphics, double[] data, Pen pen)
    {
        if (data == null) return;
        double max = VisibleMaximum(data);
        PointF? previous = null;
        for (int i = 0; i < data.Length; i++)
        {
            if (!IsFinite(data[i])) { previous = null; continue; }
            var point = TracePoint(i, data, max);
            if (previous.HasValue && Measured.Segments[i] == Measured.Segments[i - 1])
                graphics.DrawLine(pen, previous.Value, point);
            previous = point;
        }
    }
    static bool IsFinite(double value) { return !double.IsNaN(value) && !double.IsInfinity(value); }
}

sealed class MaterialInspector : Form
{
    readonly ComboBox candidates=new ComboBox { Width=230,DropDownStyle=ComboBoxStyle.DropDownList };
    readonly ComboBox elements=new ComboBox { Width=80 };
    readonly ListBox lines=new ListBox { Dock=DockStyle.Fill, SelectionMode=SelectionMode.MultiExtended };
    readonly Label summary=new Label { Dock=DockStyle.Top, Height=74, Padding=new Padding(8,5,4,0) };
    readonly ProfileOverlay overlay = new ProfileOverlay { Dock = DockStyle.Fill };
    readonly TrackBar peakThreshold = new TrackBar {
        Dock = DockStyle.Fill, Orientation = Orientation.Vertical, Minimum = 0, Maximum = 100,
        TickFrequency = 25, SmallChange = 1, LargeChange = 10, Enabled = false,
        AccessibleName = "Hauteur minimale, pourcentage du pic concordant le plus fort"
    };
    readonly Label peakThresholdLabel = new Label { Dock = DockStyle.Top, Height = 62,
        Text = "Hauteur min.\r\n0 %", TextAlign = ContentAlignment.MiddleCenter };
    readonly ComboBox adaptive = new ComboBox { Width=205, DropDownStyle=ComboBoxStyle.DropDownList };
    readonly CheckBox detectedOnly=new CheckBox { Text="Pics concordants uniquement", AutoSize=true, Checked=true };
    readonly Button draw=new Button { Text="Cartographier la sélection", AutoSize=true, Enabled=false };
    readonly Label mapStatus=new Label { Dock=DockStyle.Top, Height=44, Padding=new Padding(8,5,4,0) };
    List<Evidence.Finding> verified = new List<Evidence.Finding>();
    string verificationSummary, verifiedElement;
    int verificationGaps;
    List<Evidence.Finding> fixedFindings, adaptiveFindings, fittedFindings;
    NistSignatures.Candidate[] shownCandidates;
    bool updatingCandidates;
    public int MinimumPeakPercent { get { return peakThreshold.Value; } }
    readonly MaterialZone zone;
    readonly TabControl tabs=new ReadableTabs { Dock=DockStyle.Fill };
    readonly FlowLayoutPanel images=new FlowLayoutPanel { Dock=DockStyle.Fill, AutoScroll=true };
    readonly int columns,rows;
    readonly bool reverse;
    readonly SpectrumFormat format;

    AliasInspector alias;
    public void OpenAlias()
    {
        if (alias != null) tabs.SelectedTab = alias;
    }

    public MaterialInspector(MaterialZone data,int number,int width,int height,bool zigzag,SpectrumFormat selected,
        double[] pixel = null, int minimumPeakPercent = Evidence.DefaultMinimumPeakPercent)
    {
        peakThreshold.Value = minimumPeakPercent;
        zone=data; columns=width; rows=height; reverse=zigzag; format=selected;
        Text="Identification · zone "+number+" · "+data.DatabaseName;
        StartPosition=FormStartPosition.CenterParent; ClientSize=new Size(1130,680);
        Font = new Font("Segoe UI", 10);
        ForeColor = ReaderTheme.Ink;
        BackColor = ReaderTheme.Canvas;
        MinimumSize = new Size(780,520);
        var bar=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true };
        var find=new Button { Text="Vérifier avec NIST", AutoSize=true };
        bar.Controls.AddRange(new Control[] { new Label { Text="Candidat · "+data.DatabaseName, AutoSize=true }, candidates });
        adaptive.Items.AddRange(MaterialZone.Modes);
        adaptive.SelectedIndex = zone.Mode;
        bar.Controls.Add(adaptive);
        var corrected = new CheckBox { Text = "Afficher la moyenne corrigée", AutoSize = true };
        corrected.CheckedChanged += delegate {
            overlay.Corrected = corrected.Checked ? zone.CorrectedProfile.Corrected : null;
        };
        bar.Controls.Add(corrected);
        var resetZoom = new Button { Text = "Vue complète", AutoSize = true };
        ReaderTheme.Style(resetZoom);
        resetZoom.Click += delegate { overlay.ResetZoom(); };
        var peakReadout = new Label { Dock = DockStyle.Top, Height = 30, Padding = new Padding(8, 6, 8, 0),
            ForeColor = ReaderTheme.Ink, AutoEllipsis = true, Text = "Cliquez sur le sommet d’un pic. Molette pour zoomer ou dézoomer." };
        bar.Controls.Add(resetZoom);
        string peakHelp = peakReadout.Text;
        EventHandler resetPeakReadout = delegate { peakReadout.Text = peakHelp; overlay.ClearPeak(); };
        corrected.CheckedChanged += resetPeakReadout;
        adaptive.SelectedIndexChanged += resetPeakReadout;
        elements.TextChanged += resetPeakReadout;
        overlay.PeakClicked += delegate(int index, double intensity, string trace) {
            double nm = zone.Spectrum.Axis[index];
            if (verificationSummary == null && !string.IsNullOrWhiteSpace(elements.Text)) ShowLines();
            int matchIndex = -1;
            double best = double.PositiveInfinity;
            for (int i = 0; i < lines.Items.Count; i++)
            {
                var finding = (Evidence.Finding)lines.Items[i];
                if (!finding.Detected) continue;
                double measured = finding.Input.Wavelengths[finding.Pixel];
                if (measured != nm) continue;
                double delta = Math.Abs(finding.Line.Nm - (finding.Fit == null ? nm : finding.Fit.Center));
                if (delta >= best) continue;
                best = delta;
                matchIndex = i;
            }
            lines.ClearSelected();
            string matchText = "Aucune concordance dans la liste pour ce pic";
            if (matchIndex >= 0)
            {
                lines.SetSelected(matchIndex, true);
                lines.TopIndex = Math.Max(0, matchIndex - 2);
                var finding = (Evidence.Finding)lines.Items[matchIndex];
                matchText = string.Format("{0} · raie NIST {1:F4} nm", finding.Line.Element, finding.Line.Nm);
            }
            peakReadout.Text = string.Format("{0} · {1:F4} nm · {2:G6} coups · {3}", trace, nm, intensity, matchText);
        };
        adaptive.SelectedIndexChanged += delegate {
            if (verificationSummary != null) ShowLines();
            RefreshRankedCandidates();
        };
        var verification = new FlowLayoutPanel { Dock=DockStyle.Top, AutoSize=true, Padding=new Padding(5,2,0,2) };
        verification.Controls.AddRange(new Control[] { new Label { Text="Élément à vérifier", AutoSize=true }, elements, find, detectedOnly, draw });
        ReaderTheme.Style(find, true);
        ReaderTheme.Style(draw);
        bar.Padding = new Padding(8, 6, 8, 4);
        var profile=new TabPage("Profil et raies") { BackColor = Color.White };
        profile.Controls.Add(lines);
        profile.Controls.Add(summary);
        profile.Controls.Add(verification);
        profile.Controls.Add(peakReadout);
        var graph = new Panel { Dock = DockStyle.Top, Height = 230, BackColor = Color.White };
        var gauge = new Panel { Dock = DockStyle.Right, Width = 135, Padding = new Padding(3), BackColor = ReaderTheme.Canvas };
        var resetThreshold = new Button { Dock = DockStyle.Bottom, Text = "Tout afficher", AutoSize = true };
        ReaderTheme.Style(resetThreshold);
        resetThreshold.Click += delegate { peakThreshold.Value = 0; };
        peakThreshold.ValueChanged += delegate { UpdateLineList(); RefreshRankedCandidates(); };
        gauge.Controls.Add(peakThreshold);
        gauge.Controls.Add(resetThreshold);
        gauge.Controls.Add(peakThresholdLabel);
        graph.Controls.Add(overlay);
        graph.Controls.Add(gauge);
        profile.Controls.Add(graph);
        profile.Resize += delegate { graph.Height = Math.Max(150, Math.Min(330, profile.Height * 40 / 100)); };
        lines.HorizontalScrollbar = true;
        lines.Font = new Font("Segoe UI", 10);
        lines.BackColor = Color.White;
        lines.IntegralHeight = false;
        lines.BorderStyle = BorderStyle.None;
        summary.BackColor = ReaderTheme.Canvas;
        peakReadout.BackColor = Color.FromArgb(220, 244, 241);
        peakReadout.ForeColor = ReaderTheme.Accent;
        candidates.AccessibleName = "Candidat de la zone";
        elements.AccessibleName = "Symbole chimique à vérifier";
        adaptive.AccessibleName = "Mode de détection des pics";
        elements.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        elements.AutoCompleteSource = AutoCompleteSource.ListItems;
        elements.SelectionChangeCommitted += delegate {
            BeginInvoke(new Action(() => { if (!IsDisposed) ShowLines(); }));
        };
        var maps=new TabPage("Cartes de raies") { BackColor = Color.White };
        var backToLines = new Button { Dock = DockStyle.Bottom, Text = "Choisir les raies dans le profil", Height = 40 };
        ReaderTheme.Style(backToLines);
        backToLines.Click += delegate { tabs.SelectedTab = profile; };
        maps.Controls.Add(images);
        maps.Controls.Add(mapStatus);
        maps.Controls.Add(backToLines);
        mapStatus.Text="Vérifiez un élément dans l’onglet Profil et raies, puis sélectionnez les raies à cartographier.";
        tabs.TabPages.Add(profile); tabs.TabPages.Add(maps);
        if (data.UsesNist && data.Evidence != null)
        {
            alias = new AliasInspector(data, () => MinimumPeakPercent, () => elements.Text.Trim());
            alias.VerifyElement += delegate(string symbol) {
                elements.Text = symbol;
                ShowLines();
            };
            tabs.TabPages.Add(alias);
            peakThreshold.ValueChanged += delegate { alias.InvalidateResult(); };
        }
        AddLocalAssistant(elements);
        Controls.Add(tabs);
        Controls.Add(bar);
        tabs.SelectedIndexChanged += delegate {
            bar.Visible = tabs.SelectedTab == profile;
            AcceptButton = tabs.SelectedTab == profile ? find : null;
        };
        overlay.Measured=data.Spectrum;
        overlay.Pixel=pixel;
        overlay.DatabaseName=data.DatabaseName;
        shownCandidates = data.NistCandidates;
        if (data.UsesNist)
            foreach (var candidate in shownCandidates)
                candidates.Items.Add(string.Format("{0} · {1} pics · score {2:F2}", candidate.Element, candidate.Peaks, candidate.Score));
        else
            foreach(var h in data.Hits) candidates.Items.Add(h.Name+" · similarité "+h.Score.ToString("F3"));
        candidates.Enabled=candidates.Items.Count>0;
        candidates.SelectedIndexChanged+=delegate {
            if (updatingCandidates || candidates.SelectedIndex < 0) return;
            if (data.UsesNist)
            {
                string element = shownCandidates[candidates.SelectedIndex].Element;
                elements.Items.Clear();
                FillElements(new[] { element });
                elements.SelectedIndex = 0;
                ShowLines();
                return;
            }
            var h=data.Hits[candidates.SelectedIndex]; overlay.Candidate=h; overlay.Invalidate();
            elements.Items.Clear(); elements.Text="";
            FillElements(h.Elements);
            if(h.Elements.Length>0) elements.SelectedIndex=0;
            else ResetVerification();
        };
        elements.TextChanged+=delegate { ResetVerification(); };
        detectedOnly.CheckedChanged+=delegate { UpdateLineList(); };
        lines.SelectedIndexChanged+=delegate {
            var chosen = lines.SelectedItems.Cast<Evidence.Finding>().ToArray();
            draw.Enabled = chosen.Length > 0 && chosen.Length <= 6;
            draw.Text = chosen.Length == 0 ? "Cartographier la sélection" :
                chosen.Length > 6 ? "Limite de 6 raies" : "Cartographier (" + chosen.Length + "/6)";
            overlay.SelectedLines = chosen.Select(item => item.Detected ?
                item.Input.Wavelengths[item.Pixel] : item.Line.Nm).ToArray();
            overlay.Invalidate();
        };
        AcceptButton=find;
        find.Click+=delegate { ShowLines(); };
        draw.Click+=async delegate {
            var chosen=lines.SelectedItems.Cast<Evidence.Finding>().ToArray();
            if(chosen.Length==0) { MessageBox.Show(this,"Sélectionnez une ou plusieurs raies dans la liste (Ctrl + clic)."); return; }
            if(chosen.Length>6) { MessageBox.Show(this,"Sélectionnez au maximum six cartes à comparer côte à côte."); return; }
            bar.Enabled=verification.Enabled=false;
            tabs.SelectedTab=maps;
            ClearImages();
            mapStatus.Text=string.Format("Calcul de {0} carte(s) de {1} × {2} points…", chosen.Length, columns, rows);
            try {
                var scales=new double[chosen.Length];
                var result=await Task.Run(()=>BuildMaps(chosen, scales));
                if(IsDisposed) {foreach(var bitmap in result) bitmap.Dispose(); return;}
                for(int i=0;i<result.Length;i++) {
                    var panel=new Panel {Width=340,Height=355};
                    panel.Controls.Add(new PictureBox {Dock=DockStyle.Fill,Image=result[i],SizeMode=PictureBoxSizeMode.Zoom});
                    panel.Controls.Add(new Label { Dock=DockStyle.Top, Height=61, Text=string.Format(
                        "{0} · raie NIST {1:F3} nm\r\nCanal cartographié {2:F3} nm · {3}\r\nContraste de 0 à {4:G4} coups",
                        chosen[i].Line.Element, chosen[i].Line.Nm, chosen[i].Input.Wavelengths[chosen[i].Pixel],
                        chosen[i].Detected ? "pic concordant" : "aucun pic concordant dans la zone", scales[i]) });
                    images.Controls.Add(panel);
                }
                mapStatus.Text="Noir = contraste nul · orange = contraste élevé · gris = sans mesure.\r\nFond local soustrait. Les cartes ont chacune leur échelle.";
            } catch(Exception ex){if(!IsDisposed) mapStatus.Text="Calcul interrompu. "+ex.Message;}
            finally {if(!IsDisposed) bar.Enabled=verification.Enabled=true;}
        };
        FormClosed+=delegate { ClearImages(); };
        if(candidates.Items.Count>0) candidates.SelectedIndex=0;
        else
        {
            FillElements(new string[0]);
            ResetVerification();
        }
    }
    void FillElements(string[] preferred)
    {
        var available=zone.Evidence==null ? new string[0] : zone.Evidence.ElementsInRange(zone.Spectrum.Axis);
        foreach(var element in preferred.Concat(available).Distinct()) elements.Items.Add(element);
    }
    void ClearImages()
    {
        foreach(var pic in images.Controls.Cast<Control>().SelectMany(p=>p.Controls.OfType<PictureBox>()))
            if(pic.Image!=null) pic.Image.Dispose();
        while(images.Controls.Count>0) images.Controls[0].Dispose();
    }
    void AddLocalAssistant(ComboBox elements)
    {
        var page = new TabPage("Assistant local") { BackColor = Color.White, Padding = new Padding(12) };
        var controls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        var analyze = new Button { Text = "Analyser la zone", AutoSize = true, Enabled = zone.Evidence != null };
        var cancel = new Button { Text = "Annuler", AutoSize = true, Enabled = false };
        var output = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, BackColor = Color.White,
            Text = zone.Evidence == null ? "La base NIST est nécessaire pour analyser la zone." :
                "Consultez les éléments les mieux soutenus, les pics ambigus et les raies à comparer sur les cartes." };
        ReaderTheme.Style(analyze, true);
        ReaderTheme.Style(cancel);
        var assistantHint = new Label { Dock = DockStyle.Top, Height = 48, BackColor = ReaderTheme.Canvas,
            Padding = new Padding(8, 5, 8, 4) };
        page.Enter += delegate {
            assistantHint.Text = "Analyse hors ligne de la zone · NIST ajusté · seuil " + MinimumPeakPercent +
                " %. Vérifiez les raies proposées dans le profil et sur les cartes.";
        };
        output.BorderStyle = BorderStyle.None;
        controls.Controls.AddRange(new Control[] { analyze, cancel });
        page.Controls.Add(output);
        page.Controls.Add(assistantHint);
        page.Controls.Add(controls);
        tabs.TabPages.Add(page);

        System.Threading.CancellationTokenSource active = null;
        cancel.Click += delegate { if (active != null) active.Cancel(); };
        FormClosed += delegate { if (active != null) active.Cancel(); };
        peakThreshold.ValueChanged += delegate {
            if (active != null) active.Cancel();
            output.Text = "Seuil modifié. Relancez l’analyse pour obtenir le rapport filtré.";
        };
        analyze.Click += async delegate {
            active = new System.Threading.CancellationTokenSource();
            var token = active.Token;
            string selected = elements.Text.Trim();
            int percent = MinimumPeakPercent;
            analyze.Enabled = false;
            cancel.Enabled = true;
            output.Text = "Analyse locale en cours…";
            string facts = "";
            try
            {
                facts = await Task.Run(() => AssistantLocal.EvidenceText(zone, selected, percent), token);
                token.ThrowIfCancellationRequested();
                if (IsDisposed) return;
                output.Text = facts;
                if (Evidence.KeepPeaks(zone.Fitted, percent).Length == 0) return;
                string suggestion = await Task.Run(() => AssistantLocal.Analyze(facts, token), token);
                if (!IsDisposed && !token.IsCancellationRequested) output.AppendText("\r\n\r\nVérification complémentaire proposée par le modèle\r\n" + suggestion);
            }
            catch (OperationCanceledException)
            {
                if (!IsDisposed && facts.Length == 0 && percent == MinimumPeakPercent) output.Text = "Analyse annulée.";
            }
            catch (Exception error)
            {
                if (!IsDisposed && !token.IsCancellationRequested) output.Text = facts.Length == 0 ? "Analyse indisponible. " + error.Message :
                    facts + "\r\n\r\nSuggestion du modèle indisponible. " + error.Message;
            }
            finally
            {
                active.Dispose();
                active = null;
                if (!IsDisposed) { analyze.Enabled = true; cancel.Enabled = false; }
            }
        };
    }

    void ShowLines()
    {
        ResetVerification();
        tabs.SelectedIndex=0;
        string element = elements.Text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(element, "^[a-zA-Z]{1,2}$"))
        {
            summary.Text = "Choisissez ou saisissez un symbole chimique, par exemple Ti, puis lancez la vérification.";
            elements.Focus();
            return;
        }
        if (zone.Evidence == null) return;
        element = char.ToUpperInvariant(element[0]) + element.Substring(1).ToLowerInvariant();
        if (zone.UsesNist && shownCandidates != null)
        {
            updatingCandidates = true;
            try { candidates.SelectedIndex = Array.FindIndex(shownCandidates, c => c.Element == element); }
            finally { updatingCandidates = false; }
        }
        ShowNistReference(element);
        List<double> gap;
        var classic = zone.Evidence.FindWithProfile(zone, element, out gap, null);
        var modern = zone.Evidence.FindWithProfile(zone, element, out gap, zone.CorrectedProfile);
        var fitted = zone.Fitted.Where(f => f.Line.Element == element).ToList();
        var matched = new HashSet<double>(fitted.Select(f => f.Line.Nm));
        var missing = zone.Evidence.FindWithProfile(zone, element, out gap, null, true)
            .Where(f => !matched.Contains(f.Line.Nm));
        verified = adaptive.SelectedIndex == 0 ? fitted.Concat(missing).ToList() :
            adaptive.SelectedIndex == 1 ? modern : classic;
        verifiedElement = element;
        verificationGaps = gap.Count;
        fixedFindings = classic;
        adaptiveFindings = modern;
        fittedFindings = fitted;
        verificationSummary = "";
        UpdateLineList();
        if (lines.Items.Count > 0)
        {
            if (((Evidence.Finding)lines.Items[0]).Detected) lines.SetSelected(0, true);
            if (Visible) lines.Focus();
        }
    }

    void ShowNistReference(string element)
    {
        if (!zone.UsesNist || zone.Evidence == null) return;
        overlay.ReferenceLines = zone.Evidence.ReferenceLines(zone.Spectrum, element);
        overlay.ReferenceElement = element;
        overlay.ReferenceMatchesOnly = false;
        overlay.Invalidate();
    }

    void ResetVerification()
    {
        verified = new List<Evidence.Finding>();
        verifiedElement = null;
        verificationSummary = null;
        UpdateLineList();
    }

    void RefreshRankedCandidates()
    {
        if (!zone.UsesNist || zone.Evidence == null) return;
        try
        {
            NistSignatures.Candidate[] ranked;
            if (adaptive.SelectedIndex == 0)
                ranked = Evidence.RankCandidates(Evidence.KeepPeaks(zone.Fitted, MinimumPeakPercent));
            else
            {
                string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NIST-ASD-5.12", "raies.txt");
                var reference = NistSignatures.Get(zone.Spectrum.Axis, file, zone.Air, zone.Spectrum.Segments);
                reference.Describe(zone.Spectrum.Values, out ranked,
                    adaptive.SelectedIndex == 1 ? zone.CorrectedProfile : null, MinimumPeakPercent);
            }
            string selected = elements.Text.Trim();
            updatingCandidates = true;
            candidates.BeginUpdate();
            try
            {
                shownCandidates = ranked;
                candidates.Items.Clear();
                foreach (var candidate in ranked)
                    candidates.Items.Add(string.Format("{0} · {1} pics · score {2:F2}", candidate.Element, candidate.Peaks, candidate.Score));
                candidates.SelectedIndex = Array.FindIndex(ranked, c => c.Element == selected);
                candidates.Enabled = ranked.Length > 0;
            }
            finally { candidates.EndUpdate(); updatingCandidates = false; }
        }
        catch (IOException error) { summary.Text = error.Message; }
        catch (UnauthorizedAccessException error) { summary.Text = error.Message; }
    }

    void UpdateLineList()
    {
        ShowNistReference(elements.Text.Trim());
        var detected = verified.Where(item => item.Detected).ToArray();
        double threshold = Evidence.MinimumContrast(detected, MinimumPeakPercent);
        var retained = new HashSet<Evidence.Finding>(Evidence.KeepPeaks(detected, MinimumPeakPercent));
        peakThreshold.Enabled = zone.Evidence != null;
        if (verifiedElement != null)
        {
            var fitted = Evidence.KeepPeaks(fittedFindings, MinimumPeakPercent);
            verificationSummary = string.Format(
                "{0} · Pics retenus · 1.0.0 : {1} · 1.2.1 : {2} · 1.9.0 : {3} · Indice 1.9.0 : {4:F1}/100\r\n{5}",
                verifiedElement, Evidence.KeepPeaks(fixedFindings, MinimumPeakPercent).Length,
                Evidence.KeepPeaks(adaptiveFindings, MinimumPeakPercent).Length,
                fitted.Length, Evidence.Confidence(fitted), zone.SaturationReport);
            if (verificationGaps > 0)
                verificationSummary += string.Format(" {0} raie(s) hors bandes mesurées.", verificationGaps);
        }
        peakThresholdLabel.Text = string.Format("Hauteur min. {0} %\r\n{1:G3} coups", peakThreshold.Value, threshold);
        if (verificationSummary != null && detectedOnly.Checked && overlay.ReferenceElement != null)
        {
            overlay.ReferenceMatchesOnly = true;
            overlay.ReferenceLines = detected.Where(retained.Contains).Select(item => item.Line).ToArray();
        }

        var selected = new HashSet<Evidence.Finding>(lines.SelectedItems.Cast<Evidence.Finding>());
        lines.BeginUpdate();
        try
        {
            lines.Items.Clear();
            draw.Enabled = false;
            draw.Text = "Cartographier la sélection";
            overlay.SelectedLines = new double[0];
            overlay.Invalidate();
            foreach (var item in verified)
            {
                if (item.Detected ? !retained.Contains(item) : detectedOnly.Checked) continue;
                int index = lines.Items.Add(item);
                if (selected.Contains(item)) lines.SetSelected(index, true);
            }
        }
        finally { lines.EndUpdate(); }
        if (verificationSummary == null)
            summary.Text = zone.Evidence == null ? "Base NIST indisponible pour la vérification des raies." :
                "Choisissez un élément, puis cliquez sur Vérifier avec NIST pour rechercher ses pics dans la moyenne de la zone.";
        else if (verified.Count == 0)
            summary.Text = verificationSummary + "\r\nAucune raie exploitable dans la plage mesurée.";
        else if (detected.Length == 0 && detectedOnly.Checked)
            summary.Text = verificationSummary + "\r\nDécochez « Pics concordants uniquement » pour afficher et cartographier les positions attendues.";
        else
            summary.Text = verificationSummary + string.Format("\r\nJauge : {0}/{1} pics concordants affichés. Ctrl + clic pour sélectionner les raies à cartographier.",
                retained.Count, detected.Length);
    }

    Bitmap[] BuildMaps(Evidence.Finding[] selected, double[] scales)
    {
        return LineMaps.Build(selected, scales, columns, rows, reverse, format);
    }
}

static class LineMaps
{
    public static Bitmap[] Build(Evidence.Finding[] selected, double[] scales, int columns, int rows,
        bool reverse, SpectrumFormat format)
    {
        int count=checked(columns*rows), size=Spectrum.RecordSize(format);
        var maps=selected.Select(f=>Enumerable.Repeat(float.NaN,count).ToArray()).ToArray();
        foreach(var group in Enumerable.Range(0,selected.Length).GroupBy(i=>selected[i].Input.Path)) {
            var indices=group.ToArray();
            bool mirrorX = format != SpectrumFormat.Sif && WavelengthCalibration.ReverseColumns(group.Key);
            using(var stream=new FileStream(group.Key,FileMode.Open,FileAccess.Read,FileShare.Read,
                1024*1024,FileOptions.SequentialScan)) {
                const int recordsPerBlock=256;
                byte[] block=new byte[checked(size*recordsPerBlock)];
                int total=(int)Math.Min(count,stream.Length/size);
                for(int first=0;first<total;) {
                    int records=Math.Min(recordsPerBlock,total-first), bytes=records*size;
                    int at=0;
                    while(at<bytes){int got=stream.Read(block,at,bytes-at);if(got==0)throw new EndOfStreamException();at+=got;}
                    for(int r=0;r<records;r++) {
                        int n=first+r, y=n/columns, x=n%columns, start=r*size;
                        int pos=(int)Spectrum.Index(x,y,columns,reverse,mirrorX);
                        foreach(int i in indices) {
                            int p=selected[i].Pixel;
                            double contrast=Value(block,start,p,format)-(Value(block,start,p-7,format)+Value(block,start,p+7,format))/2;
                            if(!double.IsNaN(contrast) && !double.IsInfinity(contrast)) maps[i][pos]=(float)Math.Max(0,contrast);
                        }
                    }
                    first+=records;
                }
            }
        }
        var output=new List<Bitmap>();
        try {
            foreach(var values in maps) {
                double scale=Scale(values);
                scales[output.Count]=scale;
                output.Add(Render(values,scale,columns,rows));
            }
            return output.ToArray();
        } catch {foreach(var b in output)b.Dispose();throw;}
    }
    static double Value(byte[] bytes,int start,int pixel,SpectrumFormat format)
    {
        return format==SpectrumFormat.U16?BitConverter.ToUInt16(bytes,start+2*pixel):pixel==0?double.NaN:BitConverter.ToDouble(bytes,start+8*pixel);
    }

    public static double Scale(float[] values)
    {
        // Travailler sur une copie : l'ordre spatial des intensités doit rester intact.
        var finite=values.Where(v=>!float.IsNaN(v)).ToArray();
        if(finite.Length==0) return 1;
        int k=(int)((finite.Length-1)*.99), lo=0, hi=finite.Length-1;
        int budget=2*(int)Math.Log(finite.Length,2)+2;
        while(lo<hi) {
            // Repli borné pour les distributions défavorables à la sélection rapide.
            if(budget--==0) { Array.Sort(finite,lo,hi-lo+1); break; }
            float pivot=finite[lo+(hi-lo)/2];
            int lt=lo, i=lo, gt=hi;
            while(i<=gt) {
                if(finite[i]<pivot) {float t=finite[lt];finite[lt++]=finite[i];finite[i++]=t;}
                else if(finite[i]>pivot) {float t=finite[gt];finite[gt--]=finite[i];finite[i]=t;}
                else i++;
            }
            if(k<lt) hi=lt-1;
            else if(k>gt) lo=gt+1;
            else break;
        }
        return Math.Max(1,finite[k]);
    }

    public static Bitmap Render(float[] values,double scale,int columns,int rows)
    {
        var bitmap=new Bitmap(columns,rows,PixelFormat.Format32bppArgb);
        try {
            var bits=bitmap.LockBits(new Rectangle(0,0,columns,rows),ImageLockMode.WriteOnly,bitmap.PixelFormat);
            try {
                var colors=new int[columns];
                for(int y=0;y<rows;y++) {
                    for(int x=0;x<columns;x++) {
                        float value=values[y*columns+x];
                        int v=float.IsNaN(value)?0:(int)(255*Math.Min(1,value/scale));
                        colors[x]=float.IsNaN(value)?Color.Gray.ToArgb():unchecked((int)0xFF000000)|(v<<16)|((v/2)<<8);
                    }
                    Marshal.Copy(colors,0,IntPtr.Add(bits.Scan0,y*bits.Stride),columns);
                }
            } finally {bitmap.UnlockBits(bits);}
            return bitmap;
        } catch {bitmap.Dispose();throw;}
    }
}

sealed class MaterialStyle
{
    public readonly string Key, Name;
    public readonly int Color;
    public readonly bool Ambiguous;
    public MaterialStyle(string key, string name, int color, bool ambiguous = false)
    { Key = key; Name = name; Color = color; Ambiguous = ambiguous; }
}

static class MaterialPalette
{
    public const int IronColor = 0xC8CDD2;
    public static readonly MaterialStyle Unknown = new MaterialStyle("unknown", "Non identifié", 0x515A63);
    static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
        {"Fe","Fer (Fe)"},{"Al","Aluminium (Al)"},{"Si","Silicium (Si)"},{"Ca","Calcium (Ca)"},
        {"Cr","Chrome (Cr)"},{"Cu","Cuivre (Cu)"},{"U","Uranium (U)"},{"S","Soufre (S)"},
        {"Pb","Plomb (Pb)"},{"Zn","Zinc (Zn)"},{"Mg","Magnésium (Mg)"},{"Na","Sodium (Na)"},
        {"K","Potassium (K)"},{"Ti","Titane (Ti)"},{"Ni","Nickel (Ni)"}
    };
    static readonly Dictionary<string, int> Colors = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) {
        {"Fe",IronColor},{"Al",0x77AADD},{"Si",0xDDBB66},{"Ca",0xEE9955},{"Cr",0x66AA88},
        {"Cu",0xCC8866},{"U",0xAA77BB},{"S",0xDDCC55},{"Pb",0x7788AA},{"Zn",0x55AAAA},
        {"Mg",0x88BB77},{"Na",0xCC8899},{"K",0xAA99CC},{"Ti",0x88AACC},{"Ni",0xBB9966}
    };

    public static MaterialStyle ForName(string name, bool ambiguous = false)
    {
        string key = (name ?? "").Trim();
        if (key.Length == 0) return Unknown;
        if (string.Equals(key,"fer",StringComparison.OrdinalIgnoreCase) ||
            string.Equals(key,"iron",StringComparison.OrdinalIgnoreCase) ||
            string.Equals(key,"fer pur",StringComparison.OrdinalIgnoreCase)) key = "Fe";
        string display;
        if (!Names.TryGetValue(key, out display)) display = char.ToUpperInvariant(key[0]) + key.Substring(1);
        int color;
        if (!Colors.TryGetValue(key, out color))
        {
            // FNV-1a explicite : independant du numero de zone et de String.GetHashCode().
            uint hash = 2166136261;
            unchecked { foreach (char c in key.ToLowerInvariant()) { hash ^= c; hash *= 16777619; } }
            double hue = (hash % 360) / 60.0, chroma = .38, m = .43;
            double x = chroma * (1 - Math.Abs(hue % 2 - 1));
            double r = 0, g = 0, b = 0;
            if (hue < 1) { r=chroma;g=x; } else if (hue < 2) {r=x;g=chroma;}
            else if (hue < 3) {g=chroma;b=x;} else if (hue < 4) {g=x;b=chroma;}
            else if (hue < 5) {r=x;b=chroma;} else {r=chroma;b=x;}
            color = ((int)Math.Round((r+m)*255)<<16) | ((int)Math.Round((g+m)*255)<<8) | (int)Math.Round((b+m)*255);
        }
        return new MaterialStyle(key.ToLowerInvariant(), display, color, ambiguous);
    }

    public static MaterialStyle[] From(MaterialZone[] details, int count)
    {
        var result = Enumerable.Repeat(Unknown, count).ToArray();
        if (details == null) return result;
        for (int i = 0; i < Math.Min(count, details.Length); i++)
        {
            var zone = details[i];
            if (zone == null) continue;
            if (zone.UsesNist)
            {
                if (zone.NistCandidates.Length == 0) continue;
                var best = zone.NistCandidates[0];
                if (zone.Mode == 0 && best.Score < 40)
                {
                    result[i] = new MaterialStyle("uncertain", "Indéterminé", Unknown.Color);
                    continue;
                }
                bool ambiguous = zone.NistCandidates.Length > 1 && best.Score <= zone.NistCandidates[1].Score * 1.25;
                result[i] = ForName(best.Element, ambiguous);
            }
            else if (zone.Hits.Length > 0)
            {
                var hit = zone.Hits[0];
                string name = hit.Source == "elements" && hit.Elements != null && hit.Elements.Length == 1
                    ? hit.Elements[0] : hit.Source == "mineraux"
                    ? System.Text.RegularExpressions.Regex.Replace(hit.Name, @"_\d+$", "") : hit.Name;
                result[i] = ForName(name);
            }
        }
        return result;
    }

    public static List<MaterialStyle> Legend(MaterialStyle[] materials, int[] counts, long pixels)
    {
        var result = new List<MaterialStyle>();
        foreach (var group in Enumerable.Range(0, counts.Length).Where(i => counts[i] > 0).GroupBy(i => materials[i].Key))
        {
            int[] zones = group.ToArray();
            var first = materials[zones[0]];
            bool ambiguous = zones.Any(i => materials[i].Ambiguous);
            string label = first.Name + (ambiguous ? " ?" : "") + " · " + (zones.Length == 1 ? "zone " : "zones ") +
                string.Join(", ", zones.Select(i => (i+1).ToString()).ToArray());
            result.Add(new MaterialStyle(first.Key, label, first.Color, ambiguous));
        }
        if (counts.Sum(v => (long)v) < pixels) result.Add(new MaterialStyle("missing", "Sans mesure", 0));
        return result;
    }
    public static string Caption(IEnumerable<MaterialStyle> materials)
    {
        bool known = materials.Any(m => m.Key != "unknown" && m.Key != "missing");
        return (known ? "Matériaux proposés · à vérifier" : "Matériaux non identifiés") +
            " · luminosité : signal mesuré" + (materials.Any(m => m.Ambiguous) ? " · ? : classement ambigu" : "");
    }
}

sealed class MaterialLegend : FlowLayoutPanel
{
    Label caption;
    public MaterialLegend()
    {
        Dock = DockStyle.Bottom; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        WrapContents = true; Padding = new Padding(6,3,6,3); BackColor = Color.WhiteSmoke;
        AccessibleName = "Légende des matériaux";
    }
    void ClearItems()
    {
        caption = null;
        while (Controls.Count > 0) Controls[0].Dispose();
    }
    void AddCaption(string text)
    {
        caption = new Label { Text = text, AutoSize = true, Margin = new Padding(3,3,3,4),
            MaximumSize = new Size(Math.Max(100, ClientSize.Width - Padding.Horizontal), 0) };
        Controls.Add(caption); SetFlowBreak(caption, true);
    }
    public void ShowText(string text)
    {
        SuspendLayout();
        try { ClearItems(); AddCaption(text); } finally { ResumeLayout(true); }
    }
    public void ShowMaterials(SpectralZones zones)
    {
        var items = MaterialPalette.Legend(zones.Materials, zones.Counts, (long)zones.Image.Width * zones.Image.Height);
        SuspendLayout();
        try
        {
            ClearItems(); AddCaption(MaterialPalette.Caption(items));
            foreach (var material in items)
            {
                var item = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    WrapContents = false, Margin = new Padding(3,2,12,2) };
                item.Controls.Add(new Panel { BackColor = Color.FromArgb(unchecked((int)0xFF000000) | material.Color),
                    BorderStyle = BorderStyle.FixedSingle, Size = new Size(16,16), Margin = new Padding(0,1,5,0) });
                item.Controls.Add(new Label { Text = material.Name, AutoSize = true, Margin = new Padding(0) });
                Controls.Add(item);
            }
        }
        finally { ResumeLayout(true); }
    }
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (caption != null) caption.MaximumSize = new Size(Math.Max(100, ClientSize.Width - Padding.Horizontal), 0);
    }
    static int DrawLegend(Graphics graphics, Font font, int width, List<MaterialStyle> items, bool draw)
    {
        string title = MaterialPalette.Caption(items);
        int available = width - 16;
        int y = 8 + (int)Math.Ceiling(graphics.MeasureString(title, font, available).Height) + 8;
        if (draw) graphics.DrawString(title, font, Brushes.Black, new RectangleF(8,8,available,y-8));
        int x = 8, rowHeight = 0;
        foreach (var item in items)
        {
            SizeF text = graphics.MeasureString(item.Name, font, available - 24);
            int itemWidth = Math.Min(available, 28 + (int)Math.Ceiling(text.Width));
            if (x + itemWidth > width - 8 && x > 8) { x = 8; y += rowHeight + 5; rowHeight = 0; }
            int height = Math.Max(20, (int)Math.Ceiling(text.Height));
            if (draw)
            {
                using (var brush = new SolidBrush(Color.FromArgb(unchecked((int)0xFF000000) | item.Color)))
                    graphics.FillRectangle(brush, x, y+2, 14, 14);
                graphics.DrawRectangle(Pens.DimGray, x, y+2, 14, 14);
                graphics.DrawString(item.Name, font, Brushes.Black, new RectangleF(x+20,y,itemWidth-20,height+2));
            }
            x += itemWidth + 12; rowHeight = Math.Max(rowHeight, height);
        }
        return y + rowHeight + 8;
    }
    public static Bitmap Export(Bitmap map, MaterialStyle[] materials, int[] counts)
    {
        int width = Math.Max(320, map.Width);
        var items = MaterialPalette.Legend(materials, counts, (long)map.Width * map.Height);
        using (var font = new Font("Segoe UI", 10))
        using (var probe = new Bitmap(1,1))
        using (var measure = Graphics.FromImage(probe))
        {
            int height = DrawLegend(measure, font, width, items, false);
            var result = new Bitmap(width, map.Height + height);
            try
            {
                using (var graphics = Graphics.FromImage(result))
                {
                    graphics.Clear(Color.White);
                    graphics.DrawImageUnscaled(map,0,0);
                    graphics.TranslateTransform(0,map.Height);
                    DrawLegend(graphics,font,width,items,true);
                }
                return result;
            }
            catch { result.Dispose(); throw; }
        }
    }
}
