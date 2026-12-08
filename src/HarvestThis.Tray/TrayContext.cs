using System.Globalization;
using System.Net.NetworkInformation;
using HarvestThis.Core;
using HarvestThis.Core.Activity;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Look;
using HarvestThis.Core.Machine;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Settings;
using HarvestThis.Core.Sources;
using HarvestThis.Core.State;
using HarvestThis.Core.Targeting;
using Microsoft.Win32;

namespace HarvestThis.Tray;

/// <summary>Tray icon + menu. Composition root for Core. Keep logic in Core, not here.</summary>
internal sealed partial class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _stateItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _todayItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _lastItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _personaItem = new();
    private readonly PersonaRotation _personas;
    private readonly StateStore? _state;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _intensityMenu;
    private readonly NoiseEngine _engine;
    private readonly ActivityLog _log;
    private readonly System.Windows.Forms.Timer _refreshTimer = new() { Interval = 15_000 };
    private readonly SynchronizationContext _ui;
    private int _machineCheckQueued;
    private readonly CancellationTokenSource _cts = new();
    private readonly HttpClient _http = HttpNoiseExecutor.CreateHttpClient();
    private readonly BrowserHostForm _browserHost = new();
    private readonly WebView2NoiseExecutor? _browser;
    private readonly ExecutorRouter _executor;
    private readonly Font _boldFont;
    private readonly SettingsStore _store = new(SettingsStore.DefaultPath());
    private readonly RunKeyAutostart _autostart = new();
    private const string RuntimeMissingWarning =
        "Microsoft Edge WebView2 Runtime isn't installed, so decoys use plain HTTP (less effective). Click to download it.";

    private readonly List<string> _startupWarnings = [];
    private string? _lastBalloon;
    private const string NewPersonaBalloon = "persona";
    private volatile bool _changingPersona; // set on the UI thread around a user-requested change
    private readonly int _uiThreadId = Environment.CurrentManagedThreadId;
    private volatile AppSettings _settings; // also read by machine checks on the thread pool
    private bool _canSave;
    private SettingsForm? _settingsForm;
    private ActivityForm? _activityForm;
    private ProfileForm? _profileForm;
    private PersonaCardForm? _cardForm;
    private readonly TargetingInputs _targetingInputs = new();
    private int _refreshQueued;

    public TrayContext()
    {
        // No Control exists yet, so Current is normally null here. A new WindowsFormsSynchronizationContext
        // on this (UI) thread marshals through the same thread context that Application.Run pumps.
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        var random = new Random();
        var time = TimeProvider.System;
        var safety = new SafetyFilter();
        var rateLimiter = new RateLimiter(time);
        var crawl = new CrawlList(safety);
        _ = Task.Run(crawl.Preload); // filter the top-sites list off the UI thread, before the first result click

        // Decoys run in hidden WebView2 profiles when the runtime is installed, else over plain HTTP.
        var edgeVersion = WebView2NoiseExecutor.InstalledVersion();
        var http = new HttpNoiseExecutor(_http, BrowserIdentity.ForHost(time, CultureInfo.CurrentUICulture, edgeVersion));
        if (edgeVersion is not null)
        {
            _browser = new WebView2NoiseExecutor(_browserHost, WebView2NoiseExecutor.DefaultUserDataFolder(), safety, rateLimiter, crawl,
                prefetch: () => _settings is { } s && s.EnabledModules.Contains(DnsPrefetch.ModuleName, StringComparer.OrdinalIgnoreCase));
            _browser.Diagnostic += message => _log?.RecordFault(new InvalidOperationException(message));
        }
        else
        {
            _startupWarnings.Add(RuntimeMissingWarning);
        }

        // Encrypted state.db (DPAPI-wrapped key): personas and the decoy activity log survive restarts.
        StateOpenResult opened;
        try
        {
            opened = StateStore.Open(StateStore.DefaultPath(), new DpapiKeyProtector());
        }
#pragma warning disable CA1031 // Open never throws by contract; this is belt and braces so startup can't fail on state.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            opened = new StateOpenResult(null, StateOpenStatus.Unavailable, ex.Message);
        }

        _state = opened.Store;
        switch (opened.Status)
        {
            case StateOpenStatus.Reset:
                _startupWarnings.Add("Saved state couldn't be read and was set aside (state.db.bad). Starting with a new persona.");
                break;
            case StateOpenStatus.Unavailable:
                _startupWarnings.Add("Couldn't open the saved state, so personas and history won't be kept this session.");
                break;
        }

        // Layer 0 (popularity) x layer 3 (persona) aim the search source.
        _personas = new PersonaRotation(new PersonaGenerator(), time, new Random(), PersonaRotation.LastActive(SafeState(s => s.LoadPersonas()) ?? []));
        SafeState(s => s.SavePersona(_personas.Current));
        _personas.Retired += retired =>
        {
            if (retired.Id != _personas.Current.Id) // switched straight back: Rotated saves it as live
            {
                SafeState(s => s.SavePersona(retired));
            }
        };
        _personas.Rotated += _ =>
        {
            SafeState(s => s.SavePersona(_personas.Current)); // save Current: events can arrive out of order
            if (_changingPersona && Environment.CurrentManagedThreadId == _uiThreadId)
            {
                ShowPersonaCard(isNew: true); // the user asked: we're on the UI thread, inside ChangePersona
            }
            else
            {
                PostToUi(AnnounceNewPersona); // a lifetime ran out, maybe on the engine thread: don't pop up unasked
            }
        };
        // Layers 1 and 2: what the user told us and the ad profiles they imported (encrypted in state.db).
        _targetingInputs.SelfReport = SafeState(s => s.LoadSelfReport());
        _targetingInputs.Snapshots = SafeState(s => s.LoadAdSnapshots()) ?? [];
        var targeting = new TargetingEngine(_personas, time, inputs: _targetingInputs);
        var recent = new RecentVisits(); // shared, so browse and ads don't open the same page minutes apart
        if (edgeVersion is not null)
        {
            // Saved personas keep their browser profiles (cookies, storage), so switching back to one
            // resumes it; profiles of personas no longer saved are deleted.
            var keep = BrowserProfiles.NamesFor([_personas.Current.Id, .. (SafeState(s => s.LoadPersonas()) ?? []).Select(p => p.Id)]);
            _ = Task.Run(() => WebView2NoiseExecutor.DeleteRetiredProfiles(WebView2NoiseExecutor.DefaultUserDataFolder(), keep));
        }

        _executor = new ExecutorRouter(_browser ?? (INoiseExecutor)http, http, () => _browser is not null);
        _executor.PreferredFailed += ex => _log?.RecordFault(new InvalidOperationException($"Browser decoy failed, used HTTP instead: {ex.Message}", ex));
        _engine = new NoiseEngine(
            sources:
            [
                new SearchQueryNoiseSource(
                    // Seeded per Windows user and machine so the primary engine survives restarts (never leaves the PC).
                    new Random(StableHash.Of(Environment.MachineName + "|" + Environment.UserName)),
                    targeting,
                    new QueryBank(safety)),
                new SiteVisitNoiseSource(targeting, crawl, recent),
                new AppStoreNoiseSource(targeting), // off by default: not in AppSettings' default modules
            ],
            safety: safety,
            // The scheduler gets its own Random: the UI thread can reach it via the Intensity setter.
            scheduler: new NoiseScheduler(new SchedulerOptions(), time, new Random()),
            rateLimiter: rateLimiter,
            executor: _executor,
            time: time,
            random: random);

        var loaded = _store.Load();
        _canSave = loaded.CanSave;
        _settings = loaded.Settings;
        if (loaded.IsFallback)
        {
            // Not the user's real choices: start paused and leave autostart as it is.
            _settings = _settings with { Paused = true, StartWithWindows = _autostart.IsEnabled };
            _startupWarnings.Add(loaded.Status == SettingsLoadStatus.Corrupt
                ? "Settings file was damaged and has been set aside (settings.json.bad). Started paused with defaults."
                : "Couldn't read the settings file. Started paused; changes won't be saved until it's readable.");
        }

        TryApply(_settings, applyAutostart: !loaded.IsFallback);

        _log = new ActivityLog(time);
        SafeState(s =>
        {
            var now = time.GetLocalNow();
            s.PruneActivity(now);

            // All of today's entries (for the totals), or the most recent ones if today has fewer.
            var today = s.LoadActivity(new DateTimeOffset(now.Date, now.Offset), StateStore.MaxActivityRows);
            _log.Restore(today.Count >= ActivityLog.DefaultCapacity
                ? today
                : s.LoadActivity(now - StateStore.ActivityRetention, ActivityLog.DefaultCapacity));
        });
        _log.Recorded += entry => SafeState(s => s.AppendActivity(entry));
        _log.Attach(_engine);
        _log.Changed += QueueRefresh;

        _pauseItem = new ToolStripMenuItem(_engine.IsPaused ? "Resume" : "Pause", null, (_, _) => TogglePause());
        _intensityMenu = new ToolStripMenuItem("Intensity");
        foreach (var level in Enum.GetValues<Intensity>())
        {
            _intensityMenu.DropDownItems.Add(new ToolStripMenuItem(IntensityLabel(level), null, (_, _) => SetIntensity(level))
            {
                Tag = level,
                Checked = level == _engine.Intensity,
            });
        }

        ToolStripManager.Renderer = CyberTheme.MenuRenderer(); // the tray menu and its submenus
        var menu = new ContextMenuStrip { Font = CyberTheme.Mono };
        menu.Items.Add(_stateItem);
        menu.Items.Add(_todayItem);
        menu.Items.Add(_lastItem);
        _personaItem.DropDownItems.Add(new ToolStripMenuItem("New persona now")); // replaced on opening; makes it a submenu
        _personaItem.DropDown.ImageScalingSize = new Size(PersonaSprite.Height, PersonaSprite.Height);
        _personaItem.DropDownOpening += (_, _) => FillPersonaMenu();
        menu.Items.Add(_personaItem);
        menu.Items.Add(new ToolStripSeparator());
        _boldFont = new Font(menu.Font, FontStyle.Bold);
        menu.Items.Add(new ToolStripMenuItem("Recent activity…", null, (_, _) => ShowActivity()) { Font = _boldFont });
        menu.Items.Add(_pauseItem);
        menu.Items.Add(_intensityMenu);
        menu.Items.Add("Your profile…", null, (_, _) => ShowProfile());
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => RefreshStatus();

        _icon = new NotifyIcon
        {
            Icon = CyberTheme.AppIcon(paused: false),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowActivity();
        _icon.BalloonTipClicked += (_, _) =>
        {
            if (_lastBalloon == NewPersonaBalloon)
            {
                ShowPersonaCard(isNew: true);
                return;
            }

            if (_lastBalloon != RuntimeMissingWarning)
            {
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(WebView2NoiseExecutor.RuntimeDownloadUrl) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // No default browser registered; nothing more to do.
            }
        };

        _refreshTimer.Tick += (_, _) =>
        {
            QueueMachineCheck();
            RefreshStatus();
        };
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        _refreshTimer.Start();
        RefreshStatus();
        foreach (var warning in _startupWarnings)
        {
            Warn(warning);
        }

        _ = Task.Run(() =>
        {
            ApplyMachineState(); // before the first decoy: never one on battery or metered data by default
            return _engine.RunAsync(_cts.Token);
        });
        StartCaptureIfRequested();
    }

    /// <summary>README captures (Capture/TrayContext.Capture.cs, Debug builds only); a no-op otherwise.</summary>
    partial void StartCaptureIfRequested();

    private static string IntensityLabel(Intensity level) => level switch
    {
        // Search-only decoys are also capped per engine, so High/Max deliver less than the nominal rate today.
        Intensity.High or Intensity.Max =>
            $"{level} (up to ~{IntensityProfile.ActionsPerHour(level)}/hour, heavy bandwidth)",
        _ => $"{level} (~{IntensityProfile.ActionsPerHour(level)}/hour)",
    };

    /// <summary>Holds decoys on battery or a metered connection, as the settings say (guardrail 7). Off the UI thread: the COM read can block.</summary>
    private void ApplyMachineState() => _engine.HoldReason = MachinePolicy.HoldReason(MachineMonitor.Read(), _settings);

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e) => QueueMachineCheck();

    private void OnNetworkChanged(object? sender, EventArgs e) => QueueMachineCheck();

    /// <summary>Re-reads the machine state on the thread pool (coalesced), then refreshes the tray.</summary>
    private void QueueMachineCheck()
    {
        if (Interlocked.Exchange(ref _machineCheckQueued, 1) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    ApplyMachineState();
                }
                finally
                {
                    Volatile.Write(ref _machineCheckQueued, 0);
                }

                QueueRefresh();
            });
        }
    }

    private string StateText() =>
        StatusText.State(_engine.IsPaused, _engine.ScheduleState, _engine.EnabledSources.Count > 0, _engine.AwayUntil, _engine.HoldReason) +
        (_executor.UsingPreferred && _browser is not null ? " (browser)" : " (HTTP only)");

    private void Warn(string message)
    {
        _lastBalloon = message;
        _icon.ShowBalloonTip(8000, "harvest-this", message, ToolTipIcon.Warning);
    }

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
        _personaItem.Text = StatusText.PersonaLine(_personas.Current);
        _icon.Text = StatusText.Tooltip(StateText(), _engine.Intensity, today, last, now);
        var icon = CyberTheme.AppIcon(paused: _engine.IsPaused || _engine.HoldReason is not null);
        if (!ReferenceEquals(_icon.Icon, icon))
        {
            _icon.Icon = icon;
        }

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

    private void SetIntensity(Intensity level) => Update(_settings with { Intensity = level });

    /// <summary>The modules Settings offers: the engine's sources, plus "dns" when the decoy browser is there to prefetch.</summary>
    private IReadOnlyList<string> ModuleNames() =>
        _browser is null ? _engine.AvailableSources : [.. _engine.AvailableSources, DnsPrefetch.ModuleName];

    private void TogglePause() => Update(_settings with { Paused = !_engine.IsPaused });

    /// <summary>"Decoy persona" submenu: generate a new persona, or switch back to a saved one.</summary>
    private void FillPersonaMenu()
    {
        var items = _personaItem.DropDownItems;
        var old = items.Cast<ToolStripItem>().ToList();
        items.Clear();
        foreach (var item in old)
        {
            item.Image?.Dispose();
            item.Dispose();
        }

        items.Add(new ToolStripMenuItem("Show identity card…", null, (_, _) => ShowPersonaCard(isNew: false)) { Font = CyberTheme.MonoBold });
        items.Add(new ToolStripMenuItem("New persona now", null, (_, _) => ChangePersona(() => _personas.RotateNow())));
        var choices = PersonaRotation.Choices(_personas.Current, SafeState(s => s.LoadPersonas()) ?? []);
        if (choices.Count < 2)
        {
            return; // nothing saved to switch back to
        }

        items.Add(new ToolStripSeparator());
        items.Add(new ToolStripMenuItem("Switch to:") { Enabled = false });
        foreach (var persona in choices)
        {
            items.Add(new ToolStripMenuItem(StatusText.PersonaChoice(persona).Replace("&", "&&", StringComparison.Ordinal),
                CyberTheme.SpriteThumbnail(PersonaSprite.For(persona)),
                (_, _) => ChangePersona(() => _personas.SwitchTo(persona)))
            {
                Checked = persona.Id == _personas.Current.Id,
            });
        }
    }

    private void ChangePersona(Func<Persona> change)
    {
        _changingPersona = true;
        try
        {
            change(); // Rotated shows the new persona's card
        }
        finally
        {
            _changingPersona = false;
        }

        RefreshStatus();
    }

    /// <summary>A balloon for a persona that took over on its own; clicking it opens the card. UI thread only.</summary>
    private void AnnounceNewPersona()
    {
        _lastBalloon = NewPersonaBalloon;
        _icon.ShowBalloonTip(8000, "harvest-this", $"New decoy identity online: {PersonaHandle.For(_personas.Current)}. Click to view.", ToolTipIcon.Info);
        RefreshStatus();
    }

    /// <summary>Shows a persona's card (the live one by default), replacing one that is already up. UI thread only.</summary>
    private void ShowPersonaCard(bool isNew, Persona? persona = null)
    {
        _cardForm?.Close();
        var card = _cardForm = new PersonaCardForm(persona ?? _personas.Current, isNew);
        card.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_cardForm, card))
            {
                _cardForm = null;
            }

            card.Dispose();
        };
        card.Show();
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread, unless the message loop is gone (shutting down).</summary>
    private void PostToUi(Action action)
    {
        try
        {
            _ui.Post(_ => action(), null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
        }
    }

    private void ShowProfile()
    {
        if (_profileForm is not null)
        {
            _profileForm.Activate();
            return;
        }

        using var form = _profileForm = new ProfileForm(
            _targetingInputs,
            report => SafeState(s => s.SaveSelfReport(report)),
            snapshot => SafeState(s => s.AddAdSnapshot(snapshot)),
            () => SafeState(s => s.DeleteAdSnapshots()),
            TimeProvider.System,
            canStore: _state is not null);
        try
        {
            form.ShowDialog();
        }
        finally
        {
            _profileForm = null;
        }
    }

    private void ShowSettings()
    {
        if (_settingsForm is not null)
        {
            _settingsForm.Activate();
            return;
        }

        using var form = _settingsForm = new SettingsForm(_settings, ModuleNames());
        try
        {
            if (form.ShowDialog() == DialogResult.OK)
            {
                Update(form.ApplyTo(_settings)); // merge into the current settings, not the snapshot
            }
        }
        finally
        {
            _settingsForm = null;
        }
    }

    /// <summary>Applies new settings, persists them, and refreshes the menu.</summary>
    private void Update(AppSettings settings)
    {
        _settings = settings.Sanitized();
        TryApply(_settings, applyAutostart: true);
        _settings = _settings with { StartWithWindows = _autostart.IsEnabled }; // reflect what actually happened
        QueueMachineCheck();

        if (!_canSave)
        {
            // The file on disk couldn't be read: try again, and only save once it is readable.
            var retry = _store.Load();
            _canSave = retry.CanSave;
        }

        if (_canSave)
        {
            try
            {
                _store.Save(_settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Warn($"Couldn't save settings: {ex.Message}");
            }
        }

        foreach (ToolStripMenuItem item in _intensityMenu.DropDownItems)
        {
            item.Checked = (Intensity)item.Tag! == _engine.Intensity;
        }

        _pauseItem.Text = _engine.IsPaused ? "Resume" : "Pause";
        RefreshStatus();
    }

    private void TryApply(AppSettings settings, bool applyAutostart)
    {
        try
        {
            SettingsApplier.Apply(settings, _engine, applyAutostart ? _autostart : null);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // Registry write refused (e.g. policy). Everything except autostart was applied first.
            var message = $"Couldn't change start-with-Windows: {ex.Message}";
            if (_icon is null)
            {
                _startupWarnings.Add(message); // shown once the icon exists
            }
            else
            {
                Warn(message);
            }
        }
    }

    protected override void ExitThreadCore()
    {
        _cts.Cancel();
        _refreshTimer.Stop();
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        _browser?.Dispose();
        _activityForm?.Close();
        _cardForm?.Close();
        _icon.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer.Dispose();
            foreach (ToolStripItem item in _personaItem.DropDownItems)
            {
                item.Image?.Dispose(); // ToolStrip doesn't dispose item images
            }

            _icon.ContextMenuStrip?.Dispose();
            _boldFont.Dispose();
            _icon.Dispose();
            _cts.Dispose();
            _http.Dispose();
            _browserHost.Dispose();
            _state?.Dispose();
        }

        base.Dispose(disposing);
    }

    // State is best-effort: a failed read or write must never stop decoys or the tray.
    private void SafeState(Action<StateStore> action) => SafeState<object?>(s =>
    {
        action(s);
        return null;
    });

    private T? SafeState<T>(Func<StateStore, T> func)
    {
        if (_state is null)
        {
            return default;
        }

        try
        {
            return func(_state);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or ObjectDisposedException
            or System.Security.Cryptography.CryptographicException or InvalidOperationException
            or System.Text.Json.JsonException or ArgumentException)
        {
            _log?.RecordFault(new InvalidOperationException("Saving state failed: " + ex.Message, ex));
            return default;
        }
    }
}
