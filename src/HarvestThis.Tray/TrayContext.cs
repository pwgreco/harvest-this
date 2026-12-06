using System.Globalization;
using HarvestThis.Core;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Sources;

namespace HarvestThis.Tray;

/// <summary>Tray icon + menu. Composition root for Core. Keep logic in Core, not here.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _intensityMenu;
    private readonly NoiseEngine _engine;
    private readonly CancellationTokenSource _cts = new();
    private readonly HttpClient _http = HttpNoiseExecutor.CreateHttpClient();

    public TrayContext()
    {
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

        _pauseItem = new ToolStripMenuItem("Pause", null, (_, _) => TogglePause());
        var intensityMenu = new ToolStripMenuItem("Intensity");
        foreach (var level in Enum.GetValues<Intensity>())
        {
            var item = new ToolStripMenuItem(
                IntensityLabel(level),
                null,
                (_, _) => SetIntensity(level))
            {
                Tag = level,
                Checked = level == _engine.Intensity,
            };
            intensityMenu.DropDownItems.Add(item);
        }

        _intensityMenu = intensityMenu;

        var menu = new ContextMenuStrip();
        menu.Items.Add(_pauseItem);
        menu.Items.Add(intensityMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = "harvest-this: running",
            ContextMenuStrip = menu,
            Visible = true,
        };

        _ = Task.Run(() => _engine.RunAsync(_cts.Token));
    }

    private void SetIntensity(Intensity level)
    {
        _engine.Intensity = level;
        foreach (ToolStripMenuItem item in _intensityMenu.DropDownItems)
        {
            item.Checked = (Intensity)item.Tag! == level;
        }
    }

    private static string IntensityLabel(Intensity level) => level switch
    {
        // Search-only decoys are also capped per engine, so High/Max deliver less than the nominal rate today.
        Intensity.High or Intensity.Max =>
            $"{level} (up to ~{IntensityProfile.ActionsPerHour(level)}/hour, heavy bandwidth)",
        _ => $"{level} (~{IntensityProfile.ActionsPerHour(level)}/hour)",
    };

    private void TogglePause()
    {
        _engine.IsPaused = !_engine.IsPaused;
        _pauseItem.Text = _engine.IsPaused ? "Resume" : "Pause";
        _icon.Text = _engine.IsPaused ? "harvest-this: paused" : "harvest-this: running";
    }

    protected override void ExitThreadCore()
    {
        _cts.Cancel();
        _icon.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Dispose();
            _cts.Dispose();
            _http.Dispose();
        }

        base.Dispose(disposing);
    }
}
