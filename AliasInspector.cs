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
    readonly MaterialZone zone;
    readonly string folder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "NIST-ASD-5.12");
    int graphRevision;
    int revision;
    readonly Func<int> readPercent;

    internal AliasInspector(MaterialZone data, Func<int> readPercent, Func<string> readElement) : base("ALIAS hors ligne")
    {
        zone = data;
        this.readPercent = readPercent;
        var settings = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 4) };
        settings.Controls.AddRange(new Control[] {
            LabelFor("Température (K)"), temperature, LabelFor("log₁₀ densité (cm⁻³)"), density,
            LabelFor("Résolution (nm)"), resolution, run });
        var graphControls = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 2, 8, 2) };
        var resetZoom = new Button { Text = "Vue complète", AutoSize = true };
        ReaderTheme.Style(resetZoom);
        resetZoom.Click += delegate { graph.ResetZoom(); };
        graphControls.Controls.AddRange(new Control[] { LabelFor("Élément à superposer"), element, resetZoom });
        graph.Measured = zone.Spectrum;
        graph.TheoreticalLegend = "Sélectionnez un élément pour afficher son spectre théorique.";
        element.Items.AddRange(zone.Evidence.ElementsInRange(zone.Spectrum.Axis));
        Enter += delegate {
            if (element.SelectedIndex < 0) element.SelectedIndex = element.FindStringExact(readElement());
        };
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
        Controls.Add(table);
        Controls.Add(status);
        Controls.Add(graph);
        Controls.Add(graphControls);
        Controls.Add(settings);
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
        status.Text = "Jauge de Profil et raies : " + readPercent() + " %. Comparaison avec NIST 1.4.3 ajusté. " +
            "ALIAS calcule les émissivités relatives des raies I et II. Les indices ne sont pas des teneurs.";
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
            status.Text = string.Format("Jauge {0} % · {1:G} K · {2:G3} cm⁻³ · résolution {3:F3} nm. " +
                "{4} candidat(s) ALIAS au-dessus de k det = 0,5 · {5} avec au moins deux raies.", percent, t, ne, width,
                aliasRanks.Count(r => r.Score > .5), aliasRanks.Count(r => r.Score > .5 && r.Matched >= 2));
        }
        catch (IOException error) { if (!IsDisposed) status.Text = error.Message; }
        catch (UnauthorizedAccessException error) { if (!IsDisposed) status.Text = error.Message; }
        finally
        {
            if (!IsDisposed) run.Enabled = temperature.Enabled = density.Enabled = resolution.Enabled = true;
        }
    }
}
