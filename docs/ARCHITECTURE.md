# Architecture

## Goal and reference design

harvest-this is a **Windows port of the ideas in [fauxx](https://github.com/digital-grease/fauxx)**
(Android, Kotlin, AGPL-3.0). fauxx generates continuous decoy search, browsing and DNS
activity that dilutes the profile data brokers and ad-tech build from a device.
We port its design and, where useful, its code and data (see "Licensing" below).

Effectiveness depends on two properties:

- **Attribution**: the noise has to land in profiles that get joined with the user's own,
  through the same IP, same DNS resolver, and similar device fingerprint. Like fauxx, we do
  **not** inject into the user's real browser profile or read its cookies. Decoys run in
  isolated embedded-browser profiles, one per persona.
- **Plausibility**: trackers drop noise that's easy to filter. Activity comes in human-like
  *sessions* (a burst on one topic, then a pause), during active hours, with a coherent
  persona behind it.

## Windows mapping of fauxx's concepts

| fauxx (Android) | harvest-this (Windows) |
|---|---|
| Android System WebView, per-persona profiles | **WebView2** (Edge/Chromium runtime, built into Win10/11), one user-data folder per persona |
| Foreground service + WorkManager | Tray app (`HarvestThis.Tray`) hosting `NoiseEngine`; autostart via the per-user Run key |
| OkHttp | `HttpClient` (DNS-over-HTTPS, lightweight fetches) |
| Room + SQLCipher | `settings.json` (non-sensitive) + SQLite `state.db` whose sensitive fields are AES-GCM encrypted under a DPAPI-wrapped key |
| Wi-Fi / mobile / charging ladders | AC power vs battery, metered vs unmetered (`Windows.Networking.Connectivity`) |
| F-Droid / GitHub Releases | GitHub Releases: portable zip + SHA-256 + build-provenance attestation (`.github/workflows/release.yml`) |
| MockLocationProvider | **Out of scope**. Windows apps can't be fed fake location in a useful way, and fauxx itself calls its version ineffective. |

## Modules (fauxx calls them channels)

| # | Module | What it does | Status |
|---|---|---|---|
| 1 | Search | Search sessions on Google/Bing/Yahoo (not DDG, which does not profile): a query, maybe refinements, 1–2 result clicks, short dwell. Each install/persona has a sticky primary engine. | Sessions with narrowing refinements, Referer, sticky primary engine and a rotating topic working set over HTTP (`SearchQueryNoiseSource`); result clicks in M6 |
| 2 | Ad pollution | **Page views only** of ad-supported pages in a category-weighted crawl list. Never clicks ads, never triggers conversions. Sensitive IAB categories excluded. | TODO |
| 3 | Cookie saturation | Visits categorized sites in a persona's isolated WebView2 profile to build up tracker cookies, sometimes following 1–3 same-site links (skipping login, cart and account pages). | TODO |
| 4 | Device identity | A stable, plausible Windows/Edge identity per persona (UA plus matching client hints). No canvas noise or navigator overrides. | WebView2 sends the real Edge identity; the HTTP fallback's UA uses the installed Edge major version |
| 5 | DNS noise | Page-load-shaped bursts of lookups (site plus its CDN, font and analytics hosts) through the system resolver or DoH. | TODO |
| 6 | App signals | Microsoft Store web searches for off-profile app categories. Never installs anything. Off by default. | TODO |

## Pipeline

```
 TargetingEngine ──weights──▶ INoiseSource ──NoiseAction──▶ SafetyFilter ──▶ NoiseScheduler ──▶ RateLimiter ──▶ INoiseExecutor
 (layers 0-3)                 (pure, per module)            (blocklists)      (sessions, active   (global+host,    (HTTP / WebView2 /
                                                                               hours, intensity)  backoff)         DNS)
```

| Piece | Location | Responsibility |
|---|---|---|
| `NoiseAction` | `Core/NoiseAction.cs` | Immutable description of one decoy action. |
| `INoiseSource` | `Core/Sources/` | One per module. Produces a `NoiseSession` (a topic-focused burst of `NoiseAction`s) from a `Random`. No I/O, no clock. |
| `SafetyFilter` | `Core/Safety/` | Blocks harmful or sensitive terms, harmful domains, and ad-click endpoints. Runs on *every* action. |
| `NoiseScheduler` | `Core/Scheduling/` | When: intensity-rate token bucket (at most 1 h saved, resets daily, ≤2× rate per hour), active hours with a 2-min end margin, gaps inside a session, and rate-matched breaks between sessions. |
| `RateLimiter` | `Core/Execution/` | Global spacing (2 s), per-host spacing (15 s), per-host rolling hourly cap (60), exponential backoff (throttle 2 min base, block 30 min base, max 6 h), and server `Retry-After` always honored. |
| `ExecutorRouter` | `Core/Execution/` | Routes actions to WebView2 when available, otherwise HTTP. Switches to HTTP for good after 3 browser crashes in a row. |
| `PageClassifier` / `NavigationPolicy` | `Core/Execution/` | Shared result classification for both executors; policy for navigations the *page* starts (blocks ad-click endpoints, blocklisted topics and non-web schemes). |
| `WebView2NoiseExecutor` | `Tray/` | Hidden, muted WebView2 with one isolated profile per persona (`BrowserProfiles`), under `%LOCALAPPDATA%\harvest-this\webview2`. Blocks popups, downloads, permissions, dialogs, autofill and media; dwells and scrolls like a reader; returns to about:blank after each action. Uses the real Edge UA and client hints (module 4: device identity). |
| `INoiseExecutor` | `Core/Execution/` | Performs an action and classifies the result: Success, Throttled (429/5xx/timeout), Blocked (403/999/CAPTCHA page) or Failed. `HttpNoiseExecutor` sends Edge-like headers (`BrowserIdentity`); a `WebView2NoiseExecutor` goes in Tray because it is Windows-only. |
| `NoiseEngine` | `Core/NoiseEngine.cs` | The loop that wires everything together. Started and paused by the Tray. Raises `ActionCompleted`/`Faulted` *after* backoff bookkeeping; subscriber exceptions are contained. |
| `ActivityLog` / `StatusText` | `Core/Activity/` | In-memory record of recent decoys (500) and today's totals, plus the plain-language status lines for the tray. Decoys only, never persisted (a persisted log waits for encrypted state.db). |
| `TargetingEngine` | `Core/Targeting/` (TODO) | Category weight map; see below. |
| `AppSettings` / `SettingsStore` / `SettingsApplier` | `Core/Settings/` | Non-sensitive settings (intensity, active hours, enabled modules, autostart, paused) as JSON in `%APPDATA%\harvest-this\settings.json`. Atomic writes; a corrupt file is set aside as `.bad`; values are sanitized on load. `IAutostart` abstracts start-with-Windows. |
| Tray | `Tray/` | NotifyIcon, Settings and Recent Activity windows, `RunKeyAutostart` (HKCU Run key), WebView2 host, composition root. No decision logic. |

### Targeting engine (fauxx's "Demographic Distancing Engine")

The engine produces a weight for each content category. Sources sample topics, sites and
queries from that weight map. Layer weights are multiplied, normalized to sum to 1, and
clamped at a minimum of 0.001:

- **Layer 0, base popularity:** square-root-damped popularity, so rare categories still appear.
- **Layer 1, self-report (optional):** suppresses categories typical of the user (×0.15)
  and boosts distant ones (×2.5).
- **Layer 2, ad-profile import (optional):** reads Google My Ad Center or Takeout files the
  user provides. Confirmed interests ×0.05, unseen ones ×3.
- **Layer 3, persona rotation (on by default):** a synthetic persona (age, job, interests,
  region) lives 30–90 days, and modules phase in over its first 20%.

Never model sensitive attributes (race, religion, sexuality, gender identity, disability,
politics) in rules.

### Intensity

Averages: Low 12, Medium 60, High 200, Max 500 actions/hour. An unused allowance carries
over for at most 1 hour, and no single hour may exceed 2× the rate. A topic switch needs a
pause of 30 s (Low/Medium), 9 s (High) or 5 s (Max). Activity happens only in active hours
(07:00–23:00 by default), and each power or network state has its own intensity setting.

### Rate limits and browser page loads

Rate limits apply to each decoy *navigation*: one page load per action, one action at a
time, never in parallel. A real page load also fetches subresources (CDNs, analytics, ad
scripts) from other hosts, like any browser visit. Those aren't individually rate-limited.
Redirect targets that throttle or block us *are* backed off (`ExecutionResult.RespondingHost`).
Media and fonts are refused, and so is any non-GET document request (no form submissions).

## Extension points

- **New module/source**: implement `INoiseSource` in `Core/Sources/`, register it in the
  Tray composition root, and add tests. Use `/add-noise-source`.
- **New executor**: implement `INoiseExecutor`. It must honor `CancellationToken`, and the
  engine sends it through `RateLimiter`. Windows-only executors live in Tray, behind the
  Core interface.

## Testing strategy

- Sources: seeded `Random`. Assert on shape and distribution, and that all output passes
  `SafetyFilter`.
- Scheduler, rate limiter and engine: `FakeTimeProvider`. Advance time and assert what fires.
- Executors: a fake `HttpMessageHandler`. Tests never touch the real network.
- WebView2/Tray: manual testing on Windows. Describe the steps in the PR.

## Licensing

This repo is **AGPL-3.0-or-later**. fauxx is AGPL-3.0 (the desktop companion is
AGPL-3.0-or-later), so porting its code and reusing its assets is permitted. Rules:

- Record every reuse in `THIRD_PARTY_NOTICES.md`: upstream repo, file path, commit SHA, and
  what was changed.
- Ported source files keep fauxx's copyright notice in a header comment next to ours.
- Third-party data under other licenses (e.g. Tranco, OpenStreetMap) must be compatible with
  AGPL and be attributed in the same file.
- Release binaries must ship with LICENSE and THIRD_PARTY_NOTICES.md, and a link to the
  source for the exact version.
