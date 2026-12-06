using System.Text.Json;
using HarvestThis.Core;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Safety;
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

    private const string PageProbeScript =
        "JSON.stringify({ t: (document.documentElement ? document.documentElement.innerText : '').slice(0, 20000), v: document.visibilityState })";

    private readonly Control _host;
    private readonly string _userDataFolder;
    private readonly SafetyFilter _safety;
    private readonly Dictionary<string, (CoreWebView2Controller Controller, DateTimeOffset LastUsed)> _controllers = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CoreWebView2Environment? _environment;
    private TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>? _pending;
    private ulong _currentNavigationId;
    private bool _awaitingOwnNavigationStart;
    private bool _reportedHidden;
    private bool _disposed;

    /// <param name="host">A control on the UI thread whose window handle parents the browsers.</param>
    public WebView2NoiseExecutor(Control host, string userDataFolder, SafetyFilter safety)
    {
        _host = host;
        _userDataFolder = userDataFolder;
        _safety = safety;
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
    /// Deletes decoy browser profiles (folders named <c>decoy-*</c> in the user data folder) other than
    /// <paramref name="keep"/>, so retired personas' cookies and storage don't pile up. Call before
    /// the browser starts. Never touches anything without the decoy prefix; failures are ignored.
    /// </summary>
    public static void DeleteRetiredProfiles(string userDataFolder, string keep)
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
                if (string.Equals(Path.GetFileName(dir), keep, StringComparison.OrdinalIgnoreCase)
                    || new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue; // the live profile, or a link we didn't make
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
            if (verdict.Outcome == ExecutionOutcome.Success)
            {
                await DwellAsync(web, action.Dwell ?? TimeSpan.FromSeconds(5), cancellationToken);
            }

            return verdict;
        }
        finally
        {
            _pending = null;
            _currentNavigationId = 0;
            _awaitingOwnNavigationStart = false;

            // Leave the page so its scripts, timers and media stop using CPU and bandwidth (guardrail 7).
            if (!_disposed)
            {
                TryRun(() => web.Navigate("about:blank"));
            }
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
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        web.NavigationStarting += (_, e) =>
        {
            if (_awaitingOwnNavigationStart)
            {
                _awaitingOwnNavigationStart = false;
                _currentNavigationId = e.NavigationId; // redirects keep the same id
            }

            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) || !NavigationPolicy.Allow(target, _safety))
            {
                e.Cancel = true;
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
