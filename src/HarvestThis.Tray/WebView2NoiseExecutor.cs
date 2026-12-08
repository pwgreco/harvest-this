using System.Text.Json;
using HarvestThis.Core;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
using HarvestThis.Core.Sources;
using Microsoft.Web.WebView2.Core;

namespace HarvestThis.Tray;

/// <summary>
/// Performs decoy actions in a muted WebView2 (Edge) parented to an invisible window, with one
/// isolated profile per persona, so trackers see real browser traffic: JavaScript, cookies, client
/// hints and Edge's own TLS fingerprint. It never uses the user's real browser profile.
/// Locked down:
/// - popups, downloads, permissions, dialogs and autofill are blocked
/// - media and font downloads are refused
/// - any non-GET document request (a form submit) is refused
/// - every top-level and frame navigation the page starts goes through <see cref="NavigationPolicy"/>
/// All WebView2 calls happen on the UI thread, one action at a time.
/// </summary>
internal sealed class WebView2NoiseExecutor : INoiseExecutor, IDisposable
{
    public static readonly TimeSpan NavigationTimeout = TimeSpan.FromSeconds(30);

    /// <summary>At most this many persona browsers stay alive; the least recently used is closed (guardrail 7).</summary>
    public const int MaxLiveControllers = 2;

    /// <summary>Microsoft's Evergreen WebView2 bootstrapper page, offered when the runtime is missing.</summary>
    public const string RuntimeDownloadUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    /// <summary>Most links followed from one page, whatever the action asks for.</summary>
    public const int MaxFollowLinks = 3;

    /// <summary>How long a trusted click may take to start a navigation before the script click is tried.</summary>
    public static readonly TimeSpan TrustedClickGrace = TimeSpan.FromSeconds(3);

    /// <summary>How long a click may take to start a navigation at all.</summary>
    public static readonly TimeSpan ClickStartTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Longest wait for the rate limiter before a follow-up is dropped.</summary>
    public static readonly TimeSpan MaxFollowWait = TimeSpan.FromSeconds(20);

    private const string PageProbeScript =
        "JSON.stringify({ t: (document.documentElement ? document.documentElement.innerText : '').slice(0, 20000), v: document.visibilityState })";

    private readonly Control _host;
    private readonly string _userDataFolder;
    private readonly SafetyFilter _safety;
    private readonly INavigationGate _navigationGate;
    private readonly CrawlList _crawl;
    private readonly Func<bool>? _prefetch;
    private readonly Random _random = new(); // Tray-side; only used on the UI thread
    private readonly Dictionary<string, (CoreWebView2Controller Controller, DateTimeOffset LastUsed)> _controllers = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CoreWebView2Environment? _environment;
    private TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>? _pending;
    private ulong _currentNavigationId;
    private bool _awaitingOwnNavigationStart;
    private string? _passThroughHost; // an engine's redirect page we click through to a result (one hop)
    private Uri? _expectedSite;       // top-level navigations must stay on this site while it's set
    private Uri? _requested;          // the exact address we asked for (already vetted)
    private TaskCompletionSource? _started; // set when our click's navigation starts
    private bool _reportedHidden;
    private bool _disposed;

    /// <param name="host">A control on the UI thread whose window handle parents the browsers.</param>
    /// <param name="navigationGate">Rate limits every extra page a decoy opens (result clicks, followed links).</param>
    /// <param name="crawl">The curated sites a result click may land on.</param>
    /// <param name="prefetch">Whether DNS noise (module 5) is on: decoy pages then get dns-prefetch hints (<see cref="DnsPrefetch"/>). Null: never.</param>
    public WebView2NoiseExecutor(Control host, string userDataFolder, SafetyFilter safety, INavigationGate navigationGate, CrawlList crawl, Func<bool>? prefetch = null)
    {
        _prefetch = prefetch;
        _host = host;
        _userDataFolder = userDataFolder;
        _safety = safety;
        _navigationGate = navigationGate;
        _crawl = crawl;
    }

    /// <summary>One-off diagnostics worth showing the user, e.g. pages reporting themselves hidden.</summary>
    public event Action<string>? Diagnostic;

    /// <summary>The installed WebView2 runtime version, or null if it isn't installed.</summary>
    public static string? InstalledVersion()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Deletes decoy browser profiles (folders named <c>decoy-*</c> in the user data folder) not in
    /// <paramref name="keep"/> (the saved personas', so one switched back to keeps its cookies), so
    /// forgotten personas' cookies and storage don't pile up. Call before the browser starts. Never touches anything without the decoy prefix; failures are ignored.
    /// </summary>
    public static void DeleteRetiredProfiles(string userDataFolder, IReadOnlySet<string> keep)
    {
        // Only ever an absolute folder of ours (an empty LocalApplicationData would make it relative).
        if (!Path.IsPathFullyQualified(userDataFolder) || !userDataFolder.Contains("harvest-this", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var profiles = Path.Combine(userDataFolder, "EBWebView");
        List<string> dirs;
        try
        {
            dirs = Directory.Exists(profiles) ? [.. Directory.EnumerateDirectories(profiles, "decoy-*")] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var dir in dirs)
        {
            try
            {
                if (keep.Contains(Path.GetFileName(dir))
                    || new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue; // a saved persona's profile, or a link we didn't make
                }

                Directory.Delete(dir, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use or locked: try again next start.
            }
        }
    }

    public static string DefaultUserDataFolder() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "harvest-this", "webview2");

    public async Task<ExecutionResult> ExecuteAsync(NoiseAction action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var tcs = new TaskCompletionSource<ExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _host.BeginInvoke(new Action(async () =>
            {
                try
                {
                    tcs.TrySetResult(await RunOnUiThreadAsync(action, cancellationToken));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }));

            // WaitAsync: if the UI loop has stopped, cancellation still releases us.
            return await tcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is not OperationCanceledException)
        {
            // Shutdown races (closed controllers) must read as cancellation, not as a browser crash.
            throw new OperationCanceledException("Cancelled during shutdown.", ex, cancellationToken);
        }
        finally
        {
            _gate.Release(); // the gate is never disposed, so this can't throw at shutdown
        }
    }

    private async Task<ExecutionResult> RunOnUiThreadAsync(NoiseAction action, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var web = (await GetControllerAsync(BrowserProfiles.NameFor(action.PersonaId))).CoreWebView2;

        var completed = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = completed;
        _awaitingOwnNavigationStart = true;
        _expectedSite = action.Target;
        _requested = action.Target;
        try
        {
            if (action.Referrer is { } referrer)
            {
                var request = _environment!.CreateWebResourceRequest(
                    action.Target.AbsoluteUri, "GET", null, $"Referer: {referrer.AbsoluteUri}");
                web.NavigateWithWebResourceRequest(request);
            }
            else
            {
                web.Navigate(action.Target.AbsoluteUri);
            }

            CoreWebView2NavigationCompletedEventArgs result;
            try
            {
                result = await completed.Task.WaitAsync(NavigationTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                TryRun(web.Stop);
                return new ExecutionResult(ExecutionOutcome.Throttled);
            }

            var final = Uri.TryCreate(web.Source, UriKind.Absolute, out var source) ? source : action.Target;
            if (!result.IsSuccess && result.HttpStatusCode == 0)
            {
                return new ExecutionResult(ClassifyNetworkError(result.WebErrorStatus));
            }

            var (text, visibility) = await ProbePageAsync(web);
            if (visibility == "hidden" && !_reportedHidden)
            {
                _reportedHidden = true;
                Diagnostic?.Invoke("Decoy pages report themselves as hidden, so some trackers may not count the visits.");
            }

            var verdict = PageClassifier.Classify(result.HttpStatusCode, action.Target, final, text, null);
            if (verdict.Outcome != ExecutionOutcome.Success)
            {
                return verdict;
            }

            _expectedSite = final;
            var prefetched = new List<string>();
            await PrefetchAsync(web, final, prefetched, cancellationToken);
            await DwellAsync(web, action.Dwell ?? TimeSpan.FromSeconds(5), cancellationToken);
            var followed = await FollowLinksAsync(web, action, final, prefetched, cancellationToken);
            return verdict with
            {
                FollowedPages = followed.Count == 0 ? null : followed,
                PrefetchedHosts = prefetched.Count == 0 ? null : prefetched,
            };
        }
        finally
        {
            _pending = null;
            _currentNavigationId = 0;
            _awaitingOwnNavigationStart = false;
            _expectedSite = null;
            _requested = null;

            // Leave the page so its scripts, timers and media stop using CPU and bandwidth (guardrail 7).
            if (!_disposed)
            {
                TryRun(() => web.Navigate("about:blank"));
            }
        }
    }

    /// <summary>
    /// After the page itself: open one organic result (<see cref="NoiseAction.ClickResult"/>), then up
    /// to <see cref="NoiseAction.FollowLinks"/> same-site links, the way a reader clicks on. Each
    /// pick comes from <see cref="LinkPicker"/> (no ads, no login/cart/checkout pages, allow-listed
    /// sites only for result clicks, no reading on from news or uncurated sites) and each page load passes the rate limiter first. Any failure, a
    /// throttled host or a redirect off the site ends the chain. Returns the pages that loaded.
    /// </summary>
    private async Task<List<Uri>> FollowLinksAsync(CoreWebView2 web, NoiseAction action, Uri current, List<string> prefetched, CancellationToken cancellationToken)
    {
        var followed = new List<Uri>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { LinkPicker.Normalize(current) };
        var steps = (action.ClickResult ? 1 : 0) + Math.Clamp(action.FollowLinks, 0, MaxFollowLinks);
        for (var step = 0; step < steps; step++)
        {
            var links = LinkPicker.ParseLinks(await RunScriptAsync(web, LinkPicker.CollectLinksScript));
            var choice = action.ClickResult && step == 0
                ? LinkPicker.PickResult(links, _crawl.MayOpenResult, _safety, _random)
                : LinkPicker.PickSameSite(links, current, visited, _crawl.MayReadOn, _safety, _random);
            if (choice is null)
            {
                break;
            }

            var host = choice.Destination.Host;
            var wait = _navigationGate.TimeUntilAllowed(host);
            if (wait > MaxFollowWait)
            {
                break; // that site is backing off or busy; a person would go elsewhere too
            }

            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            if (!_navigationGate.TryAcquire(host))
            {
                break;
            }

            ExecutionOutcome outcome;
            Uri? landed;
            bool contacted;
            try
            {
                (outcome, landed, contacted) = await ClickAndWaitAsync(web, choice, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                break; // the browser died mid-chain: keep the pages that already loaded
            }

            if (contacted)
            {
                _navigationGate.Report(host, new ExecutionResult(outcome, RespondingHost: host));
            }

            if (outcome != ExecutionOutcome.Success || landed is null)
            {
                break;
            }

            if (!LinkPicker.IsSameSiteOrSubdomain(landed, choice.Destination) || LinkPicker.IsSkipped(landed, string.Empty))
            {
                break; // ended up somewhere we didn't pick: leave without counting or reading it
            }

            followed.Add(landed);
            visited.Add(LinkPicker.Normalize(landed));
            current = landed;
            _expectedSite = landed;
            await PrefetchAsync(web, landed, prefetched, cancellationToken);
            await DwellAsync(web, FollowDwell(), cancellationToken);
        }

        return followed;
    }

    /// <summary>
    /// Clicks the chosen link and waits for the page it opens. Returns the outcome, where it landed,
    /// and whether a request went out at all (a click the page swallowed contacts nobody, so it
    /// mustn't count against the site).
    /// </summary>
    private async Task<(ExecutionOutcome Outcome, Uri? Landed, bool Contacted)> ClickAndWaitAsync(CoreWebView2 web, LinkChoice choice, CancellationToken cancellationToken)
    {
        var completed = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending = completed;
        _started = started;
        _currentNavigationId = 0;
        _awaitingOwnNavigationStart = true;
        _expectedSite = choice.Destination;
        _requested = Uri.TryCreate(choice.Link.Href, UriKind.Absolute, out var href) ? href : null;
        _passThroughHost = href is not null && !LinkPicker.IsSameSite(href, choice.Destination) ? href.Host : null;
        try
        {
            if (!await ClickAsync(web, choice.Link, started.Task, cancellationToken))
            {
                return (ExecutionOutcome.Failed, null, false); // the link changed or vanished
            }

            try
            {
                await started.Task.WaitAsync(ClickStartTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                return (ExecutionOutcome.Failed, null, false); // the page swallowed the click
            }

            CoreWebView2NavigationCompletedEventArgs result;
            try
            {
                result = await completed.Task.WaitAsync(NavigationTimeout, cancellationToken);
            }
            catch (TimeoutException)
            {
                TryRun(web.Stop);
                return (ExecutionOutcome.Throttled, null, true);
            }

            if (!result.IsSuccess && result.HttpStatusCode == 0)
            {
                return (ClassifyNetworkError(result.WebErrorStatus), null, true);
            }

            var landed = Uri.TryCreate(web.Source, UriKind.Absolute, out var source) ? source : choice.Destination;
            var (text, _) = await ProbePageAsync(web);
            var verdict = PageClassifier.Classify(result.HttpStatusCode, choice.Destination, landed, text, null);
            return (verdict.Outcome, landed, true);
        }
        finally
        {
            _pending = null;
            _started = null;
            _currentNavigationId = 0;
            _awaitingOwnNavigationStart = false;
            _passThroughHost = null;
        }
    }

    /// <summary>
    /// A person's click: the pointer moves to a point on the link, presses and releases, sent as
    /// trusted input through the DevTools protocol. Only if no uncovered point on the link exists,
    /// or the input doesn't start a navigation, does it fall back to a script click. Returns false
    /// if the link is gone.
    /// </summary>
    private async Task<bool> ClickAsync(CoreWebView2 web, PageLink link, Task started, CancellationToken cancellationToken)
    {
        if (LinkPicker.ParsePoint(await RunScriptAsync(web, LinkPicker.PrepareClickScript(link))) is var (x, y))
        {
            try
            {
                await MouseAsync(web, "mouseMoved", Math.Max(0, x - 30 - _random.Next(80)), Math.Max(0, y - 10 - _random.Next(50)));
                await Task.Delay(90 + _random.Next(160), cancellationToken);
                await MouseAsync(web, "mouseMoved", x, y);
                await Task.Delay(70 + _random.Next(180), cancellationToken);
                await MouseAsync(web, "mousePressed", x, y);
                await Task.Delay(50 + _random.Next(80), cancellationToken);
                await MouseAsync(web, "mouseReleased", x, y);
                if (await Task.WhenAny(started, Task.Delay(TrustedClickGrace, cancellationToken)) == started)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                // DevTools input unavailable: use the script click below.
            }
        }

        return await RunScriptAsync(web, LinkPicker.ClickScript(link)) == "true";
    }

    private static Task<string> MouseAsync(CoreWebView2 web, string type, int x, int y)
    {
        var button = type == "mouseMoved" ? "none" : "left";
        var clicks = type == "mouseMoved" ? 0 : 1;
        return web.CallDevToolsProtocolMethodAsync(
            "Input.dispatchMouseEvent",
            $$"""{"type":"{{type}}","x":{{x}},"y":{{y}},"button":"{{button}}","clickCount":{{clicks}}}""");
    }

    /// <summary>Time on a followed page: median about 20 s, between 8 s and 60 s.</summary>
    private TimeSpan FollowDwell() => DwellTime.Sample(_random, 20, 8, 60);

    /// <summary>
    /// DNS noise (module 5), when on: as the page arrives, adds dns-prefetch hints for 1–3 of the
    /// allow-listed sites it links to, so the decoy browser itself looks them up (<see cref="DnsPrefetch"/>).
    /// Adds what it hinted to <paramref name="prefetched"/>, without repeats.
    /// </summary>
    private async Task PrefetchAsync(CoreWebView2 web, Uri page, List<string> prefetched, CancellationToken cancellationToken)
    {
        if (_prefetch?.Invoke() != true)
        {
            return;
        }

        var links = LinkPicker.ParseLinks(await RunScriptAsync(web, LinkPicker.CollectLinksScript));
        var hosts = DnsPrefetch.Pick(DnsPrefetch.Candidates(page, links, _safety, _crawl.MayOpenResult), _random)
            .Where(h => !prefetched.Contains(h))
            .ToList();
        if (hosts.Count == 0)
        {
            return;
        }

        // A moment after load, so the hints aren't always the very last lookups of the page.
        await Task.Delay(TimeSpan.FromMilliseconds(_random.Next(100, 1500)), cancellationToken);
        if (DnsPrefetch.ParseAdded(await RunScriptAsync(web, DnsPrefetch.HintScript(hosts))) == hosts.Count)
        {
            prefetched.AddRange(hosts); // log only hints that were really added
        }
    }

    private static async Task<string?> RunScriptAsync(CoreWebView2 web, string script)
    {
        try
        {
            return await web.ExecuteScriptAsync(script);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Reads like a person: wait, scroll a bit, wait. A failure here just ends the dwell early.</summary>
    private static async Task DwellAsync(CoreWebView2 web, TimeSpan dwell, CancellationToken cancellationToken)
    {
        var half = dwell / 2;
        await Task.Delay(half, cancellationToken);
        try
        {
            await web.ExecuteScriptAsync("window.scrollBy(0, 300 + Math.floor(Math.random() * 500))");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return; // page went away or renderer died; the visit itself already happened
        }

        await Task.Delay(dwell - half, cancellationToken);
    }

    private static async Task<(string? Text, string? Visibility)> ProbePageAsync(CoreWebView2 web)
    {
        try
        {
            // ExecuteScriptAsync returns JSON; our script returns a JSON string, so decode twice.
            var outer = JsonSerializer.Deserialize<string>(await web.ExecuteScriptAsync(PageProbeScript));
            if (outer is null)
            {
                return (null, null);
            }

            using var doc = JsonDocument.Parse(outer);
            return (doc.RootElement.GetProperty("t").GetString(), doc.RootElement.GetProperty("v").GetString());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return (null, null);
        }
    }

    private static ExecutionOutcome ClassifyNetworkError(CoreWebView2WebErrorStatus status) => status switch
    {
        CoreWebView2WebErrorStatus.Timeout or
        CoreWebView2WebErrorStatus.ConnectionAborted or
        CoreWebView2WebErrorStatus.ConnectionReset or
        CoreWebView2WebErrorStatus.ServerUnreachable or
        CoreWebView2WebErrorStatus.CannotConnect => ExecutionOutcome.Throttled,
        _ => ExecutionOutcome.Failed, // DNS, offline, cert errors, navigations our policy cancelled
    };

    private async Task<CoreWebView2Controller> GetControllerAsync(string profileName)
    {
        if (_controllers.TryGetValue(profileName, out var existing))
        {
            _controllers[profileName] = (existing.Controller, DateTimeOffset.UtcNow);
            return existing.Controller;
        }

        // Keep memory bounded: close the least recently used persona browser.
        while (_controllers.Count >= MaxLiveControllers)
        {
            var oldest = _controllers.MinBy(kv => kv.Value.LastUsed);
            _controllers.Remove(oldest.Key);
            TryRun(oldest.Value.Controller.Close);
        }

        _environment ??= await CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: _userDataFolder,
            options: new CoreWebView2EnvironmentOptions
            {
                AreBrowserExtensionsEnabled = false,
                // Pages must see themselves as visible (real engagement) even though nothing is on screen.
                AdditionalBrowserArguments =
                    "--autoplay-policy=user-gesture-required --disable-features=CalculateNativeWinOcclusion",
            });

        var options = _environment.CreateCoreWebView2ControllerOptions();
        options.ProfileName = profileName;
        options.IsInPrivateModeEnabled = false; // cookies must persist: that's the point of a persona
        var controller = await _environment.CreateCoreWebView2ControllerAsync(_host.Handle, options);
        try
        {
            Configure(controller);
        }
        catch
        {
            TryRun(controller.Close);
            throw;
        }

        _controllers[profileName] = (controller, DateTimeOffset.UtcNow);
        return controller;
    }

    private void Configure(CoreWebView2Controller controller)
    {
        // Visible to Chromium (so pages aren't "hidden"), but the parent window is never shown.
        controller.IsVisible = true;
        controller.Bounds = new Rectangle(0, 0, 1366, 768);

        var web = controller.CoreWebView2;
        web.IsMuted = true;
        var settings = web.Settings;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        // SmartScreen stays on (the default): malware protection while loading decoy pages
        // outweighs the decoy URLs it sends to Microsoft. Owner decision, see docs/ROADMAP.md.

        web.NewWindowRequested += (_, e) => e.Handled = true; // popups and popunders go nowhere
        web.DownloadStarting += (_, e) => e.Cancel = true;
        web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true; // never ms-windows-store:, mailto: etc., however a page asks
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        web.NavigationStarting += (_, e) =>
        {
            var parsed = Uri.TryCreate(e.Uri, UriKind.Absolute, out var target);
            if (!parsed || !NavigationPolicy.Allow(target!, _safety))
            {
                e.Cancel = true;
                return;
            }

            var web2 = target!.Scheme is "http" or "https";
            if (web2 && _expectedSite is { } expected && !Equals(target, _requested))
            {
                // While a decoy is on a page, the page may only move within the site we chose, and
                // never to an account, login, cart or checkout page (guardrails 1 to 3). The one
                // exception is an engine's own redirect page on the way to the result we picked.
                var viaEngine = _passThroughHost is { } pass && string.Equals(target.Host, pass, StringComparison.OrdinalIgnoreCase);
                if ((!viaEngine && !LinkPicker.IsSameSiteOrSubdomain(target, expected)) || LinkPicker.IsSkipped(target, string.Empty))
                {
                    e.Cancel = true;
                    return;
                }
            }

            if (_awaitingOwnNavigationStart)
            {
                _awaitingOwnNavigationStart = false;
                _currentNavigationId = e.NavigationId; // redirects keep the same id
                _started?.TrySetResult();
            }
            else if (_passThroughHost is { } pass && web2 && !string.Equals(target.Host, pass, StringComparison.OrdinalIgnoreCase))
            {
                _currentNavigationId = e.NavigationId; // the engine's redirect page sent us on to the result
                _passThroughHost = null;               // only once
            }
        };
        web.FrameNavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) || !NavigationPolicy.Allow(target, _safety))
            {
                e.Cancel = true; // ad iframes can't auto-follow click endpoints either
            }
        };
        web.NavigationCompleted += (_, e) =>
        {
            // Only the completion of *our* navigation counts, not about:blank or a page's own reload.
            if (_currentNavigationId != 0 && e.NavigationId == _currentNavigationId)
            {
                if (_passThroughHost is { } pass && Uri.TryCreate(web.Source, UriKind.Absolute, out var at)
                    && string.Equals(at.Host, pass, StringComparison.OrdinalIgnoreCase))
                {
                    return; // still on the engine's redirect page; its onward navigation is the one we want
                }

                _pending?.TrySetResult(e);
            }
        };
        web.ProcessFailed += (_, _) => _host.BeginInvoke(ResetAfterCrash);

        // Refuse media and fonts (bandwidth, guardrail 7), and any form submission (guardrail 3).
        const CoreWebView2WebResourceRequestSourceKinds all = CoreWebView2WebResourceRequestSourceKinds.All;
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Media, all);
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Font, all);
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document, all);
        web.WebResourceRequested += (_, e) =>
        {
            var isDocument = e.ResourceContext == CoreWebView2WebResourceContext.Document;
            if (!isDocument || !string.Equals(e.Request.Method, "GET", StringComparison.OrdinalIgnoreCase))
            {
                e.Response = _environment!.CreateWebResourceResponse(null, 403, "Blocked", string.Empty);
            }
        };
    }

    /// <summary>A browser process died: drop everything so the next action starts fresh.</summary>
    private void ResetAfterCrash()
    {
        foreach (var (controller, _) in _controllers.Values)
        {
            TryRun(controller.Close);
        }

        _controllers.Clear();
        _environment = null;
        _pending?.TrySetException(new InvalidOperationException("The WebView2 browser process failed."));
    }

    private static void TryRun(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The controller is already closed or the process is gone.
        }
    }

    /// <summary>Closes all browsers. Call on the UI thread.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pending?.TrySetCanceled();
        foreach (var (controller, _) in _controllers.Values)
        {
            TryRun(controller.Close);
        }

        _controllers.Clear();
    }
}
