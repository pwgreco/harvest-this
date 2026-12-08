using HarvestThis.Core.Activity;
using HarvestThis.Core.Execution;

namespace HarvestThis.Tray;

/// <summary>
/// Shows recent decoy actions and today's totals. Read-only. TrayContext drives refreshes on the
/// UI thread; the form never subscribes to engine-thread events itself.
/// </summary>
internal sealed class ActivityForm : Form
{
    private readonly ActivityLog _log;
    private readonly Func<string> _state;
    private readonly Label _summary = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), UseMnemonic = false };
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };

    private readonly Label _note = new()
    {
        Dock = DockStyle.Bottom,
        AutoSize = true,
        Padding = new Padding(8),
        UseMnemonic = false,
        ForeColor = CyberTheme.Dim,
        Text = "Only decoy activity is shown. Your own browsing is never read or recorded.\n" +
               "This list is kept in memory and cleared when the app exits.",
    };

    private long _shownVersion = -1;

    public ActivityForm(ActivityLog log, Func<string> state)
    {
        _log = log;
        _state = state;
        Text = CyberTheme.Title("signal log");
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Width = 820;
        Height = 520;
        StartPosition = FormStartPosition.CenterScreen;

        _list.Columns.Add("Time", 90);
        _list.Columns.Add("Type", 70);
        _list.Columns.Add("Query / page", 330);
        _list.Columns.Add("Site", 160);
        _list.Columns.Add("Result", 140);

        Controls.Add(_list);
        Controls.Add(_summary);
        Controls.Add(_note);
        CyberTheme.Apply(this);
        _summary.ForeColor = CyberTheme.Amber;

        // Column widths in characters of the terminal font, so they hold their content at any DPI.
        int[] chars = [10, 8, 40, 26, 18];
        for (var i = 0; i < chars.Length; i++)
        {
            _list.Columns[i].Width = CyberTheme.CharsWide(chars[i]);
        }

        Width = Math.Max(Width, chars.Sum(CyberTheme.CharsWide) + SystemInformation.VerticalScrollBarWidth + CyberTheme.CharsWide(3));
        RefreshView();
    }

    /// <summary>Updates the summary; rebuilds the list only if the log changed. UI thread only.</summary>
    public void RefreshView()
    {
        var now = DateTimeOffset.Now;
        var fault = _log.LastFault();
        _summary.Text = $"{_state()} · {StatusText.TodayLine(_log.Today())}" +
            (fault is { } f ? $"\nLast error ({StatusText.Ago(f.At, now)}): {f.Message}" : string.Empty);

        var version = _log.Version;
        if (version == _shownVersion)
        {
            return;
        }

        _shownVersion = version;
        var entries = _log.Recent();
        var items = new ListViewItem[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var item = new ListViewItem(e.At.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture));
            item.SubItems.Add(e.Kind.ToString());
            item.SubItems.Add(e.Query ?? string.Empty);
            item.SubItems.Add(e.Host);
            item.SubItems.Add(StatusText.Describe(e.Outcome));
            if (e.Outcome != ExecutionOutcome.Success)
            {
                item.ForeColor = CyberTheme.Dim;
            }

            items[i] = item;
        }

        // Keep the reader's place: new rows arrive at the top, so shift by the number added.
        var topIndex = _list.TopItem?.Index ?? 0;
        var added = Math.Max(0, entries.Count - _list.Items.Count);
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(items);
        _list.EndUpdate();
        if (topIndex > 0 && _list.Items.Count > 0)
        {
            _list.TopItem = _list.Items[Math.Min(topIndex + added, _list.Items.Count - 1)];
        }
    }
}
