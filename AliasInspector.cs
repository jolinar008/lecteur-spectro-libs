using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed class AliasInspector : TabPage
{
    readonly NumericUpDown temperature = new NumericUpDown { Minimum = 3000, Maximum = 30000,
        Value = (decimal)AliasCatalog.DefaultTemperature, Increment = 500, Width = 75 };
    readonly NumericUpDown density = new NumericUpDown { Minimum = 14, Maximum = 20, Value = 17,
        DecimalPlaces = 1, Increment = .1m, Width = 55 };
    readonly NumericUpDown resolution = new NumericUpDown { Minimum = .02m, Maximum = 1, Value = .12m,
        DecimalPlaces = 3, Increment = .01m, Width = 72 };
    readonly Button run = new Button { Text = "Comparer ALIAS et NIST", AutoSize = true };
    readonly Label status = new Label { Dock = DockStyle.Top, Height = 50, Padding = new Padding(8, 6, 8, 0) };
    readonly DataGridView table = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
        BackgroundColor = Color.White, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, MultiSelect = false };
    readonly ProfileOverlay graph = new ProfileOverlay { Dock = DockStyle.Top, Height = 225 };
    readonly ComboBox element = new ComboBox { Width = 70, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Élément du spectre théorique" };
    internal event Action<string> VerifyElement;
    readonly MaterialZone zone;
    readonly string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NIST-ASD-5.12");
    int graphRevision;
    int revision;
    readonly Func<int> readPercent;

    internal AliasInspector(MaterialZone data, Func<int> readPercent, Func<string> readElement) : base("ALIAS hors ligne")
    {
        zone = data;
        this.readPercent = readPercent;
        BackColor = Color.White;
        Padding = new Padding(6);
        var settings = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 4) };
        settings.Controls.AddRange(new Control[] {
            LabelFor("Température (K)"), temperature, LabelFor("log₁₀ densité (cm⁻³)"), density,
            LabelFor("Résolution (nm)"), resolution });
        settings.Visible = false;
        var plasma = new Button { Text = "Réglages du plasma  +", AutoSize = true };
        var verify = new Button { Text = "Voir les raies", AutoSize = true, Enabled = false };
        ReaderTheme.Style(plasma);
        ReaderTheme.Style(verify);
        plasma.Click += delegate {
            settings.Visible = !settings.Visible;
            plasma.Text = settings.Visible ? "Réglages du plasma  −" : "Réglages du plasma  +";
        };
        verify.Click += delegate {
            if (VerifyElement != null && element.SelectedItem != null) VerifyElement((string)element.SelectedItem);
        };
        var graphControls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
        var resetZoom = new Button { Text = "Vue complète", AutoSize = true };
        ReaderTheme.Style(resetZoom);
        resetZoom.Click += delegate { graph.ResetZoom(); };
        graphControls.Controls.AddRange(new Control[] { run, LabelFor("Superposer"), element, verify, resetZoom, plasma });
        graph.Measured = zone.Spectrum;
        graph.TheoreticalLegend = "Sélectionnez un élément pour afficher son spectre théorique.";
        element.Items.AddRange(zone.Evidence.ElementsInRange(zone.Spectrum.Axis));
        string lastProfileElement = null;
        Enter += delegate {
            string fromProfile = readElement();
            if (lastProfileElement != fromProfile)
            {
                lastProfileElement = fromProfile;
                int index = element.FindStringExact(fromProfile);
                if (index >= 0) element.SelectedIndex = index;
            }
        };
        graph.PeakClicked += delegate(int index, double intensity, string trace) {
            status.Text = string.Format("Pic mesuré à {0:F4} nm · {1:G6} coups. Utilisez « Voir les raies » pour vérifier les correspondances.",
                zone.Spectrum.Axis[index], intensity);
        };
        element.SelectedIndexChanged += delegate { verify.Enabled = element.SelectedItem != null; };
        element.SelectedIndexChanged += async delegate { await UpdateSpectrum(); };
        table.CurrentCellChanged += delegate {
            if (table.CurrentRow == null) return;
            string symbol = table.CurrentRow.Cells[0].Value as string;
            if (!string.IsNullOrEmpty(symbol)) element.SelectedIndex = element.FindStringExact(symbol);
        };
        foreach (var column in new[] { "Élément", "Rang ALIAS", "k det", "Raies", "Rang NIST", "Indice NIST",
            "Raies appariées · théorie / mesure (intensité théorique relative)" })
            table.Columns.Add(column, column);
        foreach (DataGridViewColumn column in table.Columns) column.SortMode = DataGridViewColumnSortMode.NotSortable;
        table.BorderStyle = BorderStyle.None;
        table.EnableHeadersVisualStyles = false;
        table.ColumnHeadersDefaultCellStyle.BackColor = ReaderTheme.Ink;
        table.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
        table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        table.ColumnHeadersHeight = 32;
        table.DefaultCellStyle.SelectionBackColor = ReaderTheme.Accent;
        table.DefaultCellStyle.SelectionForeColor = Color.White;
        table.AlternatingRowsDefaultCellStyle.BackColor = ReaderTheme.Canvas;
        table.GridColor = ReaderTheme.Border;
        table.RowTemplate.Height = 30;
        table.Columns[2].ToolTipText = "Coefficient de détection ALIAS de 0 à 1. Au-dessus de 0,5, vérifiez l’élément sur plusieurs raies.";
        table.Columns[3].ToolTipText = "Nombre de raies retrouvées sur le nombre de raies attendues.";
        table.Columns[5].ToolTipText = "Indice du classement NIST ajusté sur 100. Les deux méthodes ont des échelles différentes.";
        status.BackColor = Color.FromArgb(220, 244, 241);
        status.ForeColor = ReaderTheme.Ink;
        Resize += delegate { graph.Height = Math.Max(135, Math.Min(320, ClientSize.Height * 39 / 100)); };
        Controls.Add(table);
        Controls.Add(status);
        Controls.Add(graph);
        Controls.Add(settings);
        Controls.Add(graphControls);
        ReaderTheme.Style(run, true);
        InvalidateResult();
        run.Click += async delegate { await Compare(); };
        temperature.ValueChanged += async delegate { InvalidateResult(); await UpdateSpectrum(); };
        density.ValueChanged += async delegate { InvalidateResult(); await UpdateSpectrum(); };
        resolution.ValueChanged += async delegate { InvalidateResult(); await UpdateSpectrum(); };
    }

    static Label LabelFor(string text) { return new Label { Text = text, AutoSize = true, Padding = new Padding(0, 5, 0, 0) }; }

    internal void InvalidateResult()
    {
        revision++;
        table.Rows.Clear();
        status.Text = "Cliquez sur « Comparer ALIAS et NIST », puis choisissez une ligne pour superposer la théorie (orange) à la mesure (bleu). Seuil du profil " + readPercent() + " %.";
    }

    async Task UpdateSpectrum()
    {
        int request = ++graphRevision;
        string symbol = element.SelectedItem as string;
        graph.Theoretical = null;
        graph.TheoreticalLegend = symbol == null ? "Sélectionnez un élément." : "Calcul du spectre théorique de " + symbol + "…";
        graph.Invalidate();
        if (symbol == null) return;
        double t = (double)temperature.Value, ne = Math.Pow(10, (double)density.Value), width = (double)resolution.Value;
        try
        {
            var model = await Task.Run(() => AliasCatalog.Get(folder, zone.Air).Simulate(zone.Spectrum, symbol, t, ne, width));
            if (IsDisposed || request != graphRevision) return;
            graph.Theoretical = model;
            graph.TheoreticalLegend = model == null ? "Aucune raie ALIAS calculable dans les bandes mesurées pour " + symbol :
                string.Format("ALIAS {0} (orange) · {1:G} K · {2:G3} cm⁻³ · largeur à mi-hauteur {3:F3} nm", symbol, t, ne, width);
        }
        catch (IOException error) { if (!IsDisposed && request == graphRevision) graph.TheoreticalLegend = error.Message; }
        catch (UnauthorizedAccessException error) { if (!IsDisposed && request == graphRevision) graph.TheoreticalLegend = error.Message; }
        finally { if (!IsDisposed && request == graphRevision) graph.Invalidate(); }
    }

    async Task Compare()
    {
        int request = revision;
        int percent = readPercent();
        double t = (double)temperature.Value, ne = Math.Pow(10, (double)density.Value), width = (double)resolution.Value;
        run.Enabled = temperature.Enabled = density.Enabled = resolution.Enabled = false;
        table.Rows.Clear();
        status.Text = "Calcul des émissivités et comparaison des pics…";
        try
        {
            var comparison = await Task.Run(() => {
                var alias = AliasCatalog.Get(folder, zone.Air).Rank(zone, percent, t, ne, width);
                var nist = Evidence.RankCandidates(Evidence.KeepPeaks(zone.Fitted, percent), int.MaxValue);
                return Tuple.Create(alias, nist);
            });
            if (IsDisposed || request != revision) return;
            string selectedElement = element.SelectedItem as string;
            table.Rows.Clear();
            var aliasRanks = comparison.Item1.Where(r => r.Matched > 0).ToArray();
            var nistRanks = comparison.Item2;
            foreach (string symbol in aliasRanks.Select(r => r.Element).Union(nistRanks.Select(r => r.Element)))
            {
                int a = Array.FindIndex(aliasRanks, r => r.Element == symbol);
                int n = Array.FindIndex(nistRanks, r => r.Element == symbol);
                var row = a < 0 ? null : aliasRanks[a];
                table.Rows.Add(symbol, a < 0 ? "—" : (a + 1).ToString(),
                    row == null ? "—" : row.Score.ToString("F3"),
                    row == null ? "—" : row.Matched + "/" + row.Expected,
                    n < 0 ? "—" : (n + 1).ToString(), n < 0 ? "—" : nistRanks[n].Score.ToString("F2"),
                    row == null ? "" : row.StrongLines);
            }
            if (selectedElement != null)
                foreach (DataGridViewRow row in table.Rows)
                    if ((string)row.Cells[0].Value == selectedElement)
                    {
                        table.CurrentCell = row.Cells[0];
                        break;
                    }
            string symbolToPlot = selectedElement ?? (table.CurrentRow == null ? null : table.CurrentRow.Cells[0].Value as string);
            if (symbolToPlot != null) element.SelectedIndex = element.FindStringExact(symbolToPlot);
            status.Text = table.Rows.Count == 0 ? "Aucune concordance. Vérifiez la calibration et le seuil du profil." :
                string.Format("Seuil du profil {0} % · {1} candidat(s) avec k det > 0,5 et au moins deux raies. " +
                    "Cliquez sur une ligne pour comparer. Les scores ne donnent pas les concentrations.",
                    percent, aliasRanks.Count(r => r.Score > .5 && r.Matched >= 2));
        }
        catch (IOException error) { if (!IsDisposed) status.Text = error.Message; }
        catch (UnauthorizedAccessException error) { if (!IsDisposed) status.Text = error.Message; }
        finally
        {
            if (!IsDisposed) run.Enabled = temperature.Enabled = density.Enabled = resolution.Enabled = true;
        }
    }
}
