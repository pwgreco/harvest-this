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
    private readonly NoiseEngine _engine;
    private readonly CancellationTokenSource _cts = new();
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public TrayContext()
    {
        var random = new Random();
        var time = TimeProvider.System;
        _engine = new NoiseEngine(
            sources:
            [
                new SearchQueryNoiseSource(
                [
                    "https://www.google.com/search?q={0}",
                    "https://www.bing.com/search?q={0}",
                ]),
            ],
            safety: new SafetyFilter(),
            scheduler: new NoiseScheduler(new SchedulerOptions(), time, random),
            rateLimiter: new RateLimiter(time),
            executor: new HttpNoiseExecutor(_http),
            time: time,
            random: random);

        _pauseItem = new ToolStripMenuItem("Pause", null, (_, _) => TogglePause());
        var menu = new ContextMenuStrip();
        menu.Items.Add(_pauseItem);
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
