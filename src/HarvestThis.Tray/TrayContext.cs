using System.Globalization;
using HarvestThis.Core;
using HarvestThis.Core.Activity;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Sources;

namespace HarvestThis.Tray;

/// <summary>Tray icon + menu. Composition root for Core. Keep logic in Core, not here.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _stateItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _todayItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _lastItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _intensityMenu;
    private readonly NoiseEngine _engine;
    private readonly ActivityLog _log;
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 15_000 };
    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _cts = new();
    private readonly HttpClient _http = HttpNoiseExecutor.CreateHttpClient();
    private readonly Font _boldFont;
    private ActivityForm? _activityForm;
    private int _refreshQueued;

    public TrayContext()
    {
        // No Control exists yet, so Current is normally null here. A new WindowsFormsSynchronizationContext
        // on this (UI) thread marshals through the same thread context that Application.Run pumps.
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var random = new Random();
        var time = TimeProvider.System;
        _engine = new NoiseEngine(
            sources:
            [
                new SearchQueryNoiseSource(random),
            ],
            safety: new SafetyFilter(),
            // The scheduler gets its own Random: the UI thread can reach it via the Intensity setter.
            scheduler: new NoiseScheduler(new SchedulerOptions(), time, new Random()),
            rateLimiter: new RateLimiter(time),
            executor: new HttpNoiseExecutor(_http, BrowserIdentity.ForHost(time, CultureInfo.CurrentUICulture)),
            time: time,
            random: random);

        _log = new ActivityLog(time);
        _log.Attach(_engine);
        _log.Changed += QueueRefresh;

        _pauseItem = new ToolStripMenuItem("Pause", null, (_, _) => TogglePause());
        _intensityMenu = new ToolStripMenuItem("Intensity");
        foreach (var level in Enum.GetValues<Intensity>())
        {
            _intensityMenu.DropDownItems.Add(new ToolStripMenuItem(IntensityLabel(level), null, (_, _) => SetIntensity(level))
            {
                Tag = level,
                Checked = level == _engine.Intensity,
            });
        }

        var menu = new ContextMenuStrip();
        menu.Items.Add(_stateItem);
        menu.Items.Add(_todayItem);
        menu.Items.Add(_lastItem);
        menu.Items.Add(new ToolStripSeparator());
        _boldFont = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add(new ToolStripMenuItem("Recent activity…", null, (_, _) => ShowActivity()) { Font = _boldFont });
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_intensityMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => RefreshStatus();

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowActivity();

        _refreshTimer.Tick += (_, _) => RefreshStatus();
        _refreshTimer.Start();
        RefreshStatus();

        _ = Task.Run(() => _engine.RunAsync(_cts.Token));
    }

    private static string IntensityLabel(Intensity level) => level switch
    {
        // Search-only decoys are also capped per engine, so High/Max deliver less than the nominal rate today.
        Intensity.High or Intensity.Max =>
            $"{level} (up to ~{IntensityProfile.ActionsPerHour(level)}/hour, heavy bandwidth)",
        _ => $"{level} (~{IntensityProfile.ActionsPerHour(level)}/hour)",
    };

    private string StateText() => StatusText.State(_engine.IsPaused, _engine.IsActiveTime);

    /// <summary>Called from the engine thread; coalesces refreshes onto the UI thread.</summary>
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
        {
            try
            {
                _ui.Post(_ => { Volatile.Write(ref _refreshQueued, 0); RefreshStatus(); }, null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                Volatile.Write(ref _refreshQueued, 0); // message loop is gone (shutting down)
            }
        }
    }

    private void RefreshStatus()
    {
        var now = DateTimeOffset.Now;
        var today = _log.Today();
        var last = _log.Last();
        _stateItem.Text = $"Status: {StateText()} · {_engine.Intensity}";
        _todayItem.Text = StatusText.TodayLine(today);
        _lastItem.Text = StatusText.LastLine(last, now);
        _icon.Text = StatusText.Tooltip(_engine.IsPaused, _engine.IsActiveTime, _engine.Intensity, today, last, now);
        _activityForm?.RefreshView();
    }

    private void ShowActivity()
    {
        if (_activityForm is null || _activityForm.IsDisposed)
        {
            _activityForm = new ActivityForm(_log, StateText);
            _activityForm.FormClosed += (_, _) => _activityForm = null;
            _activityForm.Show();
        }
        else
        {
            _activityForm.Activate();
        }
    }

    private void SetIntensity(Intensity level)
    {
        _engine.Intensity = level;
        foreach (ToolStripMenuItem item in _intensityMenu.DropDownItems)
        {
            item.Checked = (Intensity)item.Tag! == level;
        }

        RefreshStatus();
    }

    private void TogglePause()
    {
        _engine.IsPaused = !_engine.IsPaused;
        _pauseItem.Text = _engine.IsPaused ? "Resume" : "Pause";
        RefreshStatus();
    }

    protected override void ExitThreadCore()
    {
        _cts.Cancel();
        _refreshTimer.Stop();
        _activityForm?.Close();
        _icon.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer.Dispose();
            _icon.ContextMenuStrip?.Dispose();
            _boldFont.Dispose();
            _icon.Dispose();
            _cts.Dispose();
            _http.Dispose();
        }

        base.Dispose(disposing);
    }
}
