using HarvestThis.Core.Execution;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Settings;

namespace HarvestThis.Tray;

/// <summary>
/// Edits the user-facing parts of <see cref="AppSettings"/>. <see cref="ApplyTo"/> merges only those
/// fields into the *current* settings, so a pause toggled from the tray while the dialog was open survives.
/// </summary>
internal sealed class SettingsForm : Form
{
    private readonly ComboBox _intensity = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly NumericUpDown _start = new() { Minimum = 0, Maximum = 23, Width = 60 };
    private readonly NumericUpDown _end = new() { Minimum = 0, Maximum = 23, Width = 60 };
    private readonly CheckedListBox _modules = new() { Height = 95, Width = 260, CheckOnClick = true };
    private readonly CheckBox _autostart = new() { Text = "Start with Windows", AutoSize = true };
    private readonly CheckBox _pauseOnBattery = new() { Text = "Wait while on battery", AutoSize = true };
    private readonly CheckBox _pauseOnMetered = new() { Text = "Wait on a metered connection", AutoSize = true };

    public SettingsForm(AppSettings current, IReadOnlyList<string> availableModules)
    {
        Text = "harvest-this: settings";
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

        foreach (var level in Enum.GetValues<Intensity>())
        {
            _intensity.Items.Add(level);
        }

        _intensity.SelectedItem = current.Intensity;
        _start.Value = current.ActiveStartHour;
        _end.Value = current.ActiveEndHour;
        foreach (var module in availableModules)
        {
            _modules.Items.Add(module, current.EnabledModules.Contains(module, StringComparer.OrdinalIgnoreCase));
        }

        _autostart.Checked = current.StartWithWindows;
        _pauseOnBattery.Checked = current.PauseOnBattery;
        _pauseOnMetered.Checked = current.PauseOnMetered;

        var hours = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        hours.Controls.Add(_start);
        hours.Controls.Add(new Label { Text = "to", AutoSize = true, Padding = new Padding(4, 6, 4, 0) });
        hours.Controls.Add(_end);
        hours.Controls.Add(new Label { Text = ":00 (local time)", AutoSize = true, Padding = new Padding(0, 6, 0, 0) });

        var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        AcceptButton = ok;
        // At least one module that runs sessions: dns alone only adds hints to decoy pages, so with
        // nothing else checked no decoy would ever run.
        static bool RunsSessions(object item) => !string.Equals((string)item, DnsPrefetch.ModuleName, StringComparison.OrdinalIgnoreCase);
        void UpdateOk(ItemCheckEventArgs? pending = null) => ok.Enabled = Enumerable.Range(0, _modules.Items.Count)
            .Any(i => RunsSessions(_modules.Items[i]) && (pending?.Index == i ? pending.NewValue == CheckState.Checked : _modules.GetItemChecked(i)));
        _modules.ItemCheck += (_, e) => UpdateOk(e);
        UpdateOk();
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        void Row(string label, Control control)
        {
            grid.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 12, 0) });
            grid.Controls.Add(control);
        }

        Row("Intensity", _intensity);
        Row("Active hours", hours);
        Row("Modules", _modules);
        Row(string.Empty, _autostart);
        Row(string.Empty, _pauseOnBattery);
        Row(string.Empty, _pauseOnMetered);
        grid.Controls.Add(new Label
        {
            Text = "Activity start and end vary by up to 90 minutes each day, so the pattern isn't machine-regular.",
            AutoSize = true,
            MaximumSize = new Size(380, 0),
            ForeColor = SystemColors.GrayText,
        });
        grid.SetColumnSpan(grid.Controls[^1], 2);
        grid.Controls.Add(buttons);
        grid.SetColumnSpan(buttons, 2);
        Controls.Add(grid);
    }

    public AppSettings ApplyTo(AppSettings current) => current with
    {
        Intensity = (Intensity)(_intensity.SelectedItem ?? current.Intensity),
        ActiveStartHour = (int)_start.Value,
        ActiveEndHour = (int)_end.Value,
        // Modules this form didn't offer (dns without WebView2) keep their setting, so installing
        // WebView2 later brings them back as they were.
        EnabledModules =
        [
            .. _modules.CheckedItems.Cast<string>(),
            .. current.EnabledModules.Where(m => !_modules.Items.Cast<string>().Contains(m, StringComparer.OrdinalIgnoreCase)),
        ],
        StartWithWindows = _autostart.Checked,
        PauseOnBattery = _pauseOnBattery.Checked,
        PauseOnMetered = _pauseOnMetered.Checked,
    };
}
