using HarvestThis.Core.Targeting;

namespace HarvestThis.Tray;

/// <summary>
/// "Your profile": what the user chooses to tell the app (targeting layer 1) and the ad profiles
/// they paste in (layer 2), so decoys steer away from the real them. Everything stays on this
/// PC, encrypted in state.db. The window edits <see cref="TargetingInputs"/> and saves through
/// the callbacks; it holds no logic of its own.
/// </summary>
internal sealed class ProfileForm : Form
{
    private const string NotSet = "(not set)";

    private readonly TargetingInputs _inputs;
    private readonly Action<SelfReport?> _saveSelfReport;
    private readonly Action<AdProfileSnapshot> _addSnapshot;
    private readonly Action _deleteSnapshots;
    private readonly TimeProvider _time;
    private readonly ComboBox _age = Combo();
    private readonly ComboBox _work = Combo();
    private readonly ComboBox _region = Combo();
    private readonly ComboBox _gender = Combo();
    private readonly CheckedListBox _interests = new() { Height = 220, Width = 320, CheckOnClick = true, MultiColumn = true, ColumnWidth = 155 };
    private readonly ComboBox _platform = Combo();
    private readonly TextBox _paste = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, Width = 420, Height = 110, AcceptsReturn = true };
    private readonly Label _preview = new() { AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = SystemColors.GrayText };
    private readonly ListBox _imports = new() { Width = 420, Height = 70 };
    private readonly Label _effect = new() { AutoSize = true, MaximumSize = new Size(420, 0) };

    public ProfileForm(TargetingInputs inputs, Action<SelfReport?> saveSelfReport, Action<AdProfileSnapshot> addSnapshot, Action deleteSnapshots, TimeProvider time, bool canStore)
    {
        _inputs = inputs;
        _saveSelfReport = saveSelfReport;
        _addSnapshot = addSnapshot;
        _deleteSnapshots = deleteSnapshots;
        _time = time;

        Text = "harvest-this: your profile";
        Icon = SystemIcons.Shield;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        Fill(_age, SelfReport.AgeRanges, ProfileText.Age);
        Fill(_work, SelfReport.Professions, ProfileText.Profession);
        Fill(_region, SelfReport.Regions, ProfileText.Region);
        Fill(_gender, SelfReport.Genders, ProfileText.Gender);
        foreach (var category in Categories.All)
        {
            _interests.Items.Add(new Choice<Category>(category, ProfileText.Category(category)));
        }

        foreach (var platform in AdProfileImport.Platforms)
        {
            _platform.Items.Add(platform);
        }

        _platform.SelectedIndex = 0;
        LoadSelfReport(inputs.SelfReport);
        RefreshImports();
        _paste.TextChanged += (_, _) => _preview.Text = ProfileText.ImportPreview(_paste.Text);
        _preview.Text = ProfileText.ImportPreview(string.Empty);

        var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        layout.Controls.Add(Note(canStore
            ? "All optional. Decoys steer away from what you enter here. It stays on this PC, encrypted, and is never sent anywhere."
            : "Saved state is unavailable this session, so what you enter here is used now but not kept."));

        var about = new TableLayoutPanel { AutoSize = true, ColumnCount = 2 };
        void Row(string label, Control control)
        {
            about.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 12, 0) });
            about.Controls.Add(control);
        }

        Row("Age", _age);
        Row("Work", _work);
        Row("Region", _region);
        Row("Gender", _gender);
        Row("Your interests", _interests);
        var saveAbout = new Button { Text = "Save", AutoSize = true };
        var clearAbout = new Button { Text = "Clear", AutoSize = true };
        saveAbout.Click += (_, _) => SaveSelfReport();
        clearAbout.Click += (_, _) =>
        {
            LoadSelfReport(null);
            _inputs.SelfReport = null;
            _saveSelfReport(null);
            RefreshEffect();
        };
        var aboutButtons = new FlowLayoutPanel { AutoSize = true };
        aboutButtons.Controls.Add(saveAbout);
        aboutButtons.Controls.Add(clearAbout);
        Row(string.Empty, aboutButtons);
        layout.Controls.Add(Group("About you", about));

        var import = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        import.Controls.Add(Note(
            "Copy the interests an ad platform says it has inferred about you, and paste them here. For Google: My Ad Center, " +
            "Manage privacy, \"Categories used to show you ads\". Decoys then avoid those and favour the rest."));
        var platformRow = new FlowLayoutPanel { AutoSize = true };
        platformRow.Controls.Add(new Label { Text = "From", AutoSize = true, Padding = new Padding(0, 6, 6, 0) });
        platformRow.Controls.Add(_platform);
        import.Controls.Add(platformRow);
        import.Controls.Add(_paste);
        import.Controls.Add(_preview);
        var importButton = new Button { Text = "Import", AutoSize = true };
        importButton.Click += (_, _) => Import();
        var deleteImports = new Button { Text = "Delete all imports", AutoSize = true };
        deleteImports.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Delete every imported ad profile?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                _inputs.Snapshots = [];
                _deleteSnapshots();
                RefreshImports();
            }
        };
        var importButtons = new FlowLayoutPanel { AutoSize = true };
        importButtons.Controls.Add(importButton);
        importButtons.Controls.Add(deleteImports);
        import.Controls.Add(importButtons);
        import.Controls.Add(_imports);
        layout.Controls.Add(Group("Imported ad profiles", import));
        layout.Controls.Add(Group("Is it working?", _effect));

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true, Anchor = AnchorStyles.Right };
        CancelButton = close;
        layout.Controls.Add(close);
        Controls.Add(layout);
    }

    private static ComboBox Combo() => new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };

    private static Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(440, 0), ForeColor = SystemColors.GrayText, Padding = new Padding(0, 0, 0, 6) };

    private static GroupBox Group(string title, Control content)
    {
        content.Dock = DockStyle.Fill;
        var box = new GroupBox { Text = title, AutoSize = true, Padding = new Padding(8), Width = 460 };
        box.Controls.Add(content);
        return box;
    }

    private static void Fill(ComboBox box, IReadOnlyList<string> codes, Func<string, string> label)
    {
        box.Items.Add(new Choice<string?>(null, NotSet));
        foreach (var code in codes)
        {
            box.Items.Add(new Choice<string?>(code, label(code)));
        }

        box.SelectedIndex = 0;
    }

    private static void Select(ComboBox box, string? code)
    {
        box.SelectedIndex = Math.Max(0, box.Items.Cast<Choice<string?>>().ToList().FindIndex(c => c.Value == code));
    }

    private void LoadSelfReport(SelfReport? report)
    {
        Select(_age, report?.AgeRange);
        Select(_work, report?.Profession);
        Select(_region, report?.Region);
        Select(_gender, report?.Gender);
        for (var i = 0; i < _interests.Items.Count; i++)
        {
            _interests.SetItemChecked(i, report?.Interests.Contains(((Choice<Category>)_interests.Items[i]).Value) == true);
        }
    }

    private void SaveSelfReport()
    {
        var report = new SelfReport(
            ((Choice<string?>?)_age.SelectedItem)?.Value,
            ((Choice<string?>?)_work.SelectedItem)?.Value,
            ((Choice<string?>?)_region.SelectedItem)?.Value,
            [.. _interests.CheckedItems.Cast<Choice<Category>>().Select(c => c.Value)],
            ((Choice<string?>?)_gender.SelectedItem)?.Value);
        var saved = report.IsEmpty ? null : report;
        _inputs.SelfReport = saved;
        _saveSelfReport(saved);
        RefreshEffect();
    }

    private void Import()
    {
        var snapshot = AdProfileImport.Snapshot(_paste.Text, (string)(_platform.SelectedItem ?? "Other"), _time.GetUtcNow());
        if (snapshot is null)
        {
            MessageBox.Show(this, ProfileText.ImportPreview(_paste.Text), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _inputs.Snapshots = AdProfileHistory.Keep([.. _inputs.Snapshots, snapshot], snapshot.At); // same pruning as state.db
        _addSnapshot(snapshot);
        _paste.Clear();
        RefreshImports();
    }

    private void RefreshImports()
    {
        _imports.Items.Clear();
        foreach (var snapshot in _inputs.Snapshots.OrderByDescending(s => s.At))
        {
            _imports.Items.Add(ProfileText.Snapshot(snapshot, _time.LocalTimeZone));
        }

        if (_imports.Items.Count == 0)
        {
            _imports.Items.Add("No imports yet.");
        }

        RefreshEffect();
    }

    private void RefreshEffect()
    {
        var effects = ProfileEffect.Compute(_inputs.Snapshots, _inputs.SelfReport);
        _effect.Text = string.Join(Environment.NewLine, ProfileText.Effect(effects, _time.LocalTimeZone, _time.GetUtcNow()));
    }

    private sealed record Choice<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }
}
