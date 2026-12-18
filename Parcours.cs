using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

sealed partial class SpectroForm
{
    FlowLayoutPanel toolbar;
    Panel workspace;
    readonly ToolTip help = new ToolTip { AutoPopDelay = 18000, InitialDelay = 350, ReshowDelay = 100 };
    readonly Label guidance = new Label { Dock = DockStyle.Top, Height = 50, BackColor = Color.FromArgb(220, 244, 241),
        ForeColor = Color.FromArgb(10, 78, 79), Padding = new Padding(12, 3, 10, 3), TextAlign = ContentAlignment.MiddleLeft };
    readonly Label sourceName = new Label { AutoEllipsis = true, Width = 222, Height = 24 };
    readonly Label objective = new Label { AutoSize = true, MaximumSize = new Size(215, 0), ForeColor = ReaderTheme.Muted };
    readonly Button inspect = new Button { Text = "Examiner la zone", AutoSize = true };
    readonly Button aliasShortcut = new Button { Text = "Comparer avec ALIAS", AutoSize = true };
    readonly Button saveStandard = new Button { Text = "Enregistrer un étalon…", AutoSize = true };
    readonly Button displayMap = new Button { Width = 216, Text = "Calculer la carte" };
    readonly ComboBox zonePicker = new ComboBox { Width = 174, DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "Zone de la carte à examiner" };
    readonly Panel welcome = new Panel { Dock = DockStyle.Fill, BackColor = ReaderTheme.Canvas, AutoScroll = true };
    readonly FlowLayoutPanel advanced = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, Margin = Padding.Empty, Visible = false };
    bool changingZone;
    bool working;

    void BuildWelcome(EventHandler chooseFiles, EventHandler chooseFolder)
    {
        var card = new Panel { Size = new Size(740, 374), BackColor = Color.White };
        var heading = new Label { Text = "Ouvrir une acquisition", Left = 36, Top = 30, Width = 660, Height = 48,
            Font = new Font("Segoe UI", 21, FontStyle.Bold) };
        var description = new Label { Left = 38, Top = 89, Width = 660, Height = 44, ForeColor = ReaderTheme.Muted,
            Text = "Glissez ici un dossier de mesures ou des fichiers DAT ou SIF depuis l’Explorateur Windows." };
        card.Controls.AddRange(new Control[] { heading, description });
        Action<int, string, string, EventHandler> option = (left, title, detail, action) => {
            var button = new Button { Left = left, Top = 144, Width = 314, Height = 48, Text = title };
            ReaderTheme.Style(button, left == 38);
            button.Click += action;
            card.Controls.Add(button);
            card.Controls.Add(new Label { Left = left, Top = 206, Width = 305, Height = 78,
                Text = detail, ForeColor = ReaderTheme.Muted });
        };
        option(38, "Ouvrir un dossier de voies…", "Plusieurs spectromètres Avantes ? Sélectionnez le dossier qui contient les sous-dossiers de chaque voie.", chooseFolder);
        option(388, "Choisir des fichiers…", "Pour une acquisition Andor, ouvrez un seul fichier SIF. Pour Avantes, choisissez un ou plusieurs fichiers DAT.", chooseFiles);
        card.Controls.Add(new Label { Left = 38, Top = 297, Width = 665, Height = 55,
            Text = "Pour identifier les éléments d’un fichier DAT, gardez sa calibration longueurs-onde-nm.json dans le même dossier.",
            ForeColor = ReaderTheme.Accent });
        welcome.Controls.Add(card);
        welcome.Resize += delegate {
            card.Left = Math.Max(0, (welcome.ClientSize.Width - card.Width) / 2);
            card.Top = Math.Max(0, (welcome.ClientSize.Height - card.Height) / 2);
        };
        AllowDrop = true;
        DragEnter += delegate(object sender, DragEventArgs e) {
            e.Effect = !working && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        };
        DragDrop += delegate(object sender, DragEventArgs e) {
            if (working) return;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0) return;
            if (files.Length == 1 && Directory.Exists(files[0])) OpenFolder(files[0]);
            else if (files.All(file => File.Exists(file) && (SifSpectra.IsSif(file) ||
                string.Equals(Path.GetExtension(file), ".dat", StringComparison.OrdinalIgnoreCase)))) OpenFiles(files);
            else MessageBox.Show(this, "Déposez un seul dossier, un fichier SIF ou des fichiers DAT.", "Ouvrir une acquisition");
        };
        Disposed += delegate { help.Dispose(); heading.Font.Dispose(); };
    }

    void OpenFolder(string folder)
    {
        try
        {
            var files = Directory.GetFiles(folder, "*.dat").Concat(
                Directory.GetDirectories(folder).SelectMany(dir => Directory.GetFiles(dir, "*.dat")))
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0) throw new InvalidDataException("Aucun fichier DAT ici. Choisissez le dossier contenant les voies ou ouvrez un fichier SIF.");
            OpenFiles(files);
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Ouverture des voies"); }
    }

    void AcquisitionReady()
    {
        welcome.Visible = false;
        toolbar.Parent.Visible = workspace.Visible = true;
        views.SelectedTab = surface;
        sourceName.Text = channels.Length > 1 ? channels.Length + " voies  ·  " + channels[0].Name : Path.GetFileName(path);
        help.SetToolTip(sourceName, path);
        UpdateGuidance();
    }

    void UpdateGuidance()
    {
        if (IsDisposed || Disposing || path == null || identifyMaterials == null) return;
        bool zones = mapMode.SelectedIndex == 1;
        bool nist = zones && referenceDatabase.SelectedIndex == 0;
        bool calibrated = sif == null ? wavelengths != null : sif.Wavelengths != null;
        bool selected = channels.Length < 2 || channels.Any(c => c.Check != null && c.Check.Checked);
        bool hasResult = zonePicker.SelectedIndex >= 0 && materialZones != null &&
            zonePicker.SelectedIndex < materialZones.Length && materialZones[zonePicker.SelectedIndex] != null;
        materialBar.Visible = sif == null && (!zones || materialZones != null);
        inspect.Visible = saveStandard.Visible = zones;
        inspect.Enabled = saveStandard.Enabled = hasResult;
        aliasShortcut.Visible = nist;
        aliasShortcut.Enabled = hasResult && materialZones[zonePicker.SelectedIndex].Evidence != null;
        zonePicker.Visible = materialZones != null;
        displayMap.Enabled = selected && (!zones || referenceDatabase.SelectedIndex == NoReferenceDatabase || calibrated);
        displayMap.Text = !zones ? "Afficher la carte RGB" : referenceDatabase.SelectedIndex == NoReferenceDatabase ?
            "Calculer les zones" : nist ? "Identifier les éléments" : "Identifier les matériaux";
        identifyMaterials.Visible = !zones;
        identifyMaterials.Enabled = selected && calibrated;
        objective.Text = !zones ? "Visualisez les intensités en trois bandes de couleur." :
            nist ? "NIST propose des éléments par zone. ALIAS compare ensuite les pics à la théorie." :
            referenceDatabase.SelectedIndex == NoReferenceDatabase ? "Regroupez les spectres similaires sans rechercher de référence." :
            "Comparez chaque zone aux spectres de la bibliothèque choisie.";
        if (working) guidance.Text = "Traitement en cours. Les réglages seront disponibles à la fin de l’opération.";
        else if (!selected) guidance.Text = "Cochez au moins une voie au-dessus de la carte pour continuer.";
        else if (!calibrated && zones && referenceDatabase.SelectedIndex != NoReferenceDatabase)
            guidance.Text = "Calibration en nm absente. Choisissez « Aucune » pour calculer les zones ou ouvrez une acquisition calibrée.";
        else if (plot.Data == null) guidance.Text = status.Text.Trim() + " Vérifiez le format et les coordonnées du point.";
        else if (views.SelectedTab == information) guidance.Text = "Vérifiez ici le format et les dimensions de l’acquisition. Revenez dans Cartographie pour analyser les zones.";
        else if (views.SelectedIndex == 0) guidance.Text = "Changez X et Y pour parcourir les points. L’onglet Cartographie permet de choisir un point sur l’image.";
        else if (hasResult) guidance.Text = "Choisissez une zone sur la carte ou dans la liste. « Examiner la zone » affiche les raies.";
        else if (materialZones != null) guidance.Text = "Sélectionnez un point mesuré sur la carte pour examiner sa zone.";
        else if (map.Image != null && !zones) guidance.Text = "Cliquez sur la carte pour afficher un spectre. Utilisez la molette pour zoomer ou double-cliquez pour revenir à la vue complète.";
        else if (displayedZones != null && referenceDatabase.SelectedIndex == NoReferenceDatabase)
            guidance.Text = "Cliquez sur une zone pour lire sa moyenne. Choisissez NIST ASD pour rechercher ses éléments.";
        else guidance.Text = "Vérifiez les points par ligne et le sens du balayage, puis cliquez sur « " + displayMap.Text + " ».";
    }

    void BindZones()
    {
        changingZone = true;
        try
        {
            zonePicker.Items.Clear();
            if (materialZones != null)
                for (int i = 0; i < materialZones.Length; i++)
                    zonePicker.Items.Add(string.Format("Zone {0} · {1:N0} points", i + 1, displayedZones.Counts[i]));
        }
        finally { changingZone = false; }
    }

    void SelectZone()
    {
        if (changingZone || displayedZones == null || zonePicker.SelectedIndex < 0) return;
        int target = zonePicker.SelectedIndex + 1;
        int point = Array.FindIndex(displayedZones.Labels, label => label == target);
        if (point < 0)
        {
            guidance.Text = "Cette zone est vide. Choisissez une autre zone de la liste.";
            inspect.Enabled = saveStandard.Enabled = aliasShortcut.Enabled = false;
            return;
        }
        updating = true;
        x.Value = point % displayedZones.Image.Width;
        y.Value = point / displayedZones.Image.Width;
        updating = false;
        RefreshSpectrum();
    }
}
