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
| OkHttp | `HttpClient` (lightweight fetches) |
| Room + SQLCipher | `settings.json` (non-sensitive) + SQLite `state.db` (`StateStore`) whose sensitive fields are AES-GCM encrypted under a DPAPI-wrapped key |
| Wi-Fi / mobile / charging ladders | AC power vs battery, metered vs unmetered (`Windows.Networking.Connectivity`) |
| F-Droid / GitHub Releases | GitHub Releases: portable zip + SHA-256 + build-provenance attestation (`.github/workflows/release.yml`) |
| MockLocationProvider | **Out of scope**. Windows apps can't be fed fake location in a useful way, and fauxx itself calls its version ineffective. |

## Modules (fauxx calls them channels)

| # | Module | What it does | Status |
|---|---|---|---|
| 1 | Search | Search sessions on Google/Bing/Yahoo (not DDG, which does not profile): a query, maybe refinements, 1–2 result clicks, short dwell. Each install/persona has a sticky primary engine. | Sessions seeded from fauxx's category query banks and reshaped into typed-style keywords (`QueryShaper`), aimed by the targeting engine. Follow-ups are reformulations or related queries and carry a Referer. A sticky per-install engine; a rotating category working set that always includes persona interests (`SearchQueryNoiseSource`, `QueryBank`). In 55–85% of sessions (a persona habit) the browser opens one organic result from the last results page (`LinkPicker.PickResult`): never an ad-flagged, engine or app-store link, only an allow-listed site (`CrawlList.MayOpenResult`: a curated site, or one of about 7,600 reviewed top sites from `Data/popular_sites.txt`, matched exactly). The rank follows real click-through (55% the first result); if the chosen result isn't allow-listed, the next two are considered, else no click. The result page is opened only: nothing is followed from it. Engine redirect links are judged by the result they wrap |
| 2 | Ad pollution | fauxx: page views of ad-supported pages in a category-weighted crawl list. | **Not ported** (removed 2026-12-07, owner decision): no decoy picks a page because it carries ads, so nothing can be read as ad fraud. Ads still load as on any page a decoy visits; they are never clicked. A settings file that still lists "ads" has it dropped on load |
| 3 | Cookie saturation | Visits categorized sites in a persona's isolated WebView2 profile to build up tracker cookies, sometimes following 1–3 same-site links (skipping login, cart and account pages). | `SiteVisitNoiseSource` ("browse"): a crawl-list page (`CrawlList`, ported from fauxx, plus read-only news section pages) aimed by the targeting weights. Within a category a site is drawn by real-web popularity (`SitePopularity`: rank^-0.7, no site above 30%, news sites together at most 12%), then a page of it. Each persona has 5–15 favourite sites in its interests (popular ones more likely, never news), which get 30–60% of those visits. 45–75% of visits (a persona habit) to curated sites that aren't read-only (`CrawlList.MayReadOn`: not news, not `Data/read_only_hosts.txt`) follow 1–3 same-site links (`LinkPicker.PickSameSite`, main-content links preferred, never ads), each rate-limited. Weight 0.35: about 41% of sessions with the default modules (search gets the rest) |
| 4 | Device identity | A stable, plausible Windows/Edge identity per persona (UA plus matching client hints). No canvas noise or navigator overrides. | WebView2 sends the real Edge identity; the HTTP fallback's UA uses the installed Edge major version |
| 5 | DNS noise | The decoy browser's own DNS prefetching of sites a decoy page links to. | `DnsPrefetch` ("dns" in Settings, shown when WebView2 is present): as each decoy page arrives, on 60% of pages the browser executor adds `<link rel="dns-prefetch">` hints for 1–3 of the first few allow-listed other sites the page links to (never ads, engines or app stores; `SafetyFilter.IsAllowedHost` and `CrawlList.MayOpenResult`). Edge's own resolver then looks them up: in parallel, at page time, from the browser process, with its usual record types and Secure DNS setting. Nothing connects. Each hinted host is logged as a dns lookup. There is no separate DNS source or executor: page-load lookups come from the real visits, and lookups made by the app itself would look different from the browser's. Without WebView2 there is no DNS noise. Secure DNS isn't detected, since that would mean reading the user's real browser profile. |
| 6 | App signals | Microsoft Store web searches for off-profile app categories. Never installs anything. Off by default. | `AppStoreNoiseSource` ("apps", weight 0.02, not in the default modules): a session is one search on `apps.microsoft.com/search?query=…`, with a 30% chance of a second one (60% of those a refinement with a modifier such as "free" or "for windows", else another phrase in the category). A persona's first store session, and 30% of later ones, start on the store's home page, which becomes the Referer. Phrases come from `Data/app_keywords.txt`, 8 per category (fauxx's EN table plus short generics and app names); the last 20 used are skipped. Like fauxx, 25% of off-interest searches move to a persona interest. Only the home and results pages load: no link following, no result click, and `ms-windows-store:` and other external schemes are blocked (`NavigationPolicy`, `LaunchingExternalUriScheme`). Dwell has a median of about 6 s (home about 4 s), shaped like the other sources (`DwellTime`). Language and region are left to the browser |

## Pipeline

```
 TargetingEngine ──weights──▶ INoiseSource ──NoiseAction──▶ SafetyFilter ──▶ NoiseScheduler ──▶ RateLimiter ──▶ INoiseExecutor
 (layers 0-3)                 (pure, per module)            (blocklists)      (sessions, active   (global+host,    (HTTP / WebView2)
                                                                               hours, intensity)  backoff)
```

| Piece | Location | Responsibility |
|---|---|---|
| `NoiseAction` | `Core/NoiseAction.cs` | Immutable description of one decoy action. |
| `INoiseSource` | `Core/Sources/` | One per module. Produces a `NoiseSession` (a topic-focused burst of `NoiseAction`s) from a `Random`. No I/O, no clock. |
| `SafetyFilter` | `Core/Safety/` | Blocks harmful or sensitive terms (whole words, phrases and regexes, after NFKC and zero-width folding), harmful and sensitive hosts (fauxx's domain blocklist, `sensitive_hosts.txt`, any host containing "health", private and reserved addresses), and ad-click endpoints. Runs on *every* action and on every corpus line. |
| `NoiseScheduler` | `Core/Scheduling/` | When: intensity-rate token bucket (at most 1 h saved, resets daily, ≤2× rate per hour), active hours with a 2-min end margin, gaps inside a session, and rate-matched breaks between sessions. |
| `RateLimiter` | `Core/Execution/` | Global spacing (2 s), per-host spacing (15 s), per-host rolling hourly cap (60), exponential backoff (throttle 2 min base, block 30 min base, max 6 h), and server `Retry-After` always honored. |
| `ExecutorRouter` | `Core/Execution/` | Routes actions to WebView2 when available, otherwise HTTP. Switches to HTTP for good after 3 browser crashes in a row. |
| `PageClassifier` / `NavigationPolicy` | `Core/Execution/` | Shared result classification for both executors; policy for navigations the *page* starts (blocks ad-click endpoints, blocklisted topics and non-web schemes). |
| `WebView2NoiseExecutor` | `Tray/` | Hidden, muted WebView2 with one isolated profile per persona (`BrowserProfiles`), under `%LOCALAPPDATA%\harvest-this\webview2`. Blocks popups, downloads, permissions, dialogs, autofill and media; dwells and scrolls like a reader; may click one organic result or follow same-site links that `LinkPicker` chose, with trusted DevTools mouse input at an uncovered point on the link (a script click if there's none). While a decoy is on a page, top-level navigations are cancelled if they leave the chosen site or reach a login, account, cart or checkout page; returns to about:blank after each action. Uses the real Edge UA and client hints (module 4: device identity). |
| `INoiseExecutor` | `Core/Execution/` | Performs an action and classifies the result: Success, Throttled (429/5xx/timeout), Blocked (403/999/CAPTCHA page) or Failed. `HttpNoiseExecutor` sends Edge-like headers (`BrowserIdentity`); a `WebView2NoiseExecutor` goes in Tray because it is Windows-only. |
| `NoiseEngine` | `Core/NoiseEngine.cs` | The loop that wires everything together. Picks each session's source by `INoiseSource.Weight` (search 0.5, browse 0.35, apps 0.02, normalized over the enabled modules; dns is not a source but a browser setting). Started and paused by the Tray. Raises `ActionCompleted`/`Faulted` *after* backoff bookkeeping; subscriber exceptions are contained. |
| `ActivityLog` / `StatusText` | `Core/Activity/` | Record of recent decoys (500 in memory) and today's totals, plus the plain-language status lines for the tray. Decoys only. Each entry is saved to `StateStore` and restored at startup. |
| `StateStore` / `FieldCipher` / `IKeyProtector` | `Core/State/` | Encrypted SQLite `%APPDATA%\harvest-this\state.db`: personas (the last 10) and the decoy activity log (30 days, at most 20,000 rows). Each sensitive field is AES-256-GCM encrypted under a random data key, with its table and row bound as associated data. The data key is wrapped by DPAPI (CurrentUser, `DpapiKeyProtector` in Tray). Only row ids, persona creation times and activity timestamps are stored in plain. An unreadable database (corrupt, or a key this account can't unwrap) is set aside as `.bad`, and the app starts fresh. If state can't be opened, it runs without persistence. |
| `TargetingEngine` / `PersonaRotation` / `PersonaGenerator` / `TargetingInputs` | `Core/Targeting/` | Category weight map from layers 0–3 (see below); the live persona, whose id picks the isolated browser profile. `TargetingInputs` carries the user's self-report and ad-profile imports. |
| `CrawlList` / `SitePopularity` | `Core/Sources/` | Which sites decoys may open. fauxx's curated pages per category (`Data/crawl_urls.txt`) plus non-political section pages of mainstream news sites (`Data/news_pages.txt`), re-filtered on load. Result clicks may go to those sites or to reviewed top sites (`Data/popular_sites.txt`, Majestic Million, built by `scripts/build-popular-sites.py`; `MayOpenResult`). Links are followed only from curated sites that aren't read-only (`MayReadOn`): news sites (`Data/news_hosts.txt`) and curated sites the review flagged (`Data/read_only_hosts.txt`) are opened but never read on. `SitePopularity` weights visits by Majestic rank (`Data/crawl_site_ranks.txt`). Partisan outlets and other sensitive sites are in `Data/sensitive_hosts.txt`, which `SafetyFilter` blocks everywhere. |
| `LinkPicker` / `INavigationGate` | `Core/Execution/` | Pure rules for which link on a loaded page a browser decoy may open (see modules 1 and 3): never a link the page marks as an ad or sponsored, a login, account, cart or checkout page (by path, path token, host label or query), a site's own click redirector, or a download. Also the scripts that list links and find an uncovered point on one. Every extra page load asks the gate (`RateLimiter`) first and reports the outcome back. |
| `PersonaHandle` / `PersonaSprite` | `Core/Look/` | Display only, derived from the persona id: a handle such as `NEON_KESTREL-7F` (two words from `Data/handle_*.txt` plus two hex digits; never a person's name, guardrail 4) and a 16×24 pixel figure. The figure is always fully suited (helmet and visor, gloves, boots) in neon and neutral colours, so it shows no skin, face, race or gender (guardrail 5). Helmet, visor and suit vary by id and lean by age range; the profession picks a prop and the first two interests pick accessories. Tests pin the palette and check that no colour is skin-like. |
| `CyberTheme` / `PersonaCardForm` | `Tray/` | The neon look: dark panels, terminal font, neon menu renderer, a drawn tray icon (dimmed while paused or held), dark title bars via DWM. The persona card pops up above the tray when a persona takes over (or from the menu), with the sprite, handle and traits typed out, plus scanlines and glitch bursts. A persona that took over on its own is announced with a balloon tip first, and clicking it opens the card. The card never takes focus, closes on click, and closes itself after 20 s unless the pointer is on it. |
| `TrayContext.Capture` / `GifWriter` | `Tray/Capture/` | README screenshots, **Debug builds only** (excluded from Release in the csproj). `HarvestThis.exe --capture <folder> [--capture-wait <seconds>]` runs the app normally, then opens its own menu, card and windows, saves PNGs and looping GIFs of exactly their bounds, and exits. It never changes the persona, and the profile window is captured empty. `GifWriter` is a small LZW GIF encoder, because GDI+ writes neither frame delays nor a loop count. |
| `PersonaHabits` / `DwellTime` | `Core/Targeting/`, `Core/Sources/` | Per-persona click chance, follow habit, reading speed and favourite sites, derived from the persona id. Dwell is a mix: 18% quick bounces, a lognormal body, 4% long reads. |
| `QueryBank` | `Core/Sources/` | fauxx's English query banks per `Category` (`Data/queries/`), re-filtered through `SafetyFilter` on load; `$YEAR$` resolves to the current year. |
| `AppSettings` / `SettingsStore` / `SettingsApplier` | `Core/Settings/` | Non-sensitive settings (intensity, active hours, enabled modules, autostart, paused) as JSON in `%APPDATA%\harvest-this\settings.json`. Atomic writes; a corrupt file is set aside as `.bad`; values are sanitized on load. `IAutostart` abstracts start-with-Windows. |
| Tray | `Tray/` | NotifyIcon, Settings and Recent Activity windows, `RunKeyAutostart` (HKCU Run key), WebView2 host, composition root. No decision logic. |

### Targeting engine (fauxx's "Demographic Distancing Engine")

The engine produces a weight for each content category. Sources sample topics, sites and
queries from that weight map. Layer weights are multiplied, normalized to sum to 1, and
clamped at a minimum of 0.005:

- **Layer 0, base popularity:** square-root-damped popularity, so rare categories still appear.
- **Layer 1, self-report (optional):** suppresses categories typical of the user (×0.3)
  and boosts distant ones (×2.5).
- **Layer 2, ad-profile import (optional):** reads Google My Ad Center or Takeout files the
  user provides. Confirmed interests ×0.2, unseen ones ×2.
- **Layer 3, persona rotation (on by default):** a synthetic persona (age, job, interests,
  region) lives 30–90 days, and modules phase in over its first 20%.

Never model sensitive attributes (race, religion, sexuality, gender identity, disability,
politics) in rules. The user's optional self-reported gender is the one exception (owner
decision): it only selects distance rules, and personas never get one.

**Layers 1 and 2 (M8a).** Both are neutral until the user fills them in, in the tray's
*Your profile…* window. `TargetingInputs` holds them and the Tray saves them encrypted in
state.db (`self_report` and `ad_snapshots` tables).
- **Layer 1, self-report (`SelfReportLayer`):** the user may give an age range, kind of work,
  region, gender (male or female, as in fauxx) and interests. Their interests, and categories
  that fauxx's distance rules (`Data/distance_rules.txt`, all 75 rules) call close to them,
  weigh 0.3. Distant ones weigh 2.5, and close wins. A rule applies when every field it
  names matches, so a rule that names a gender never applies when none is given.
- **Layer 2, ad-profile import (`AdProfileImport`, `CategoryMapper`, `AdProfileLayer`):**
  - The user pastes the interest list an ad platform shows them (Google's My Ad Center:
    "Categories used to show you ads"). Labels map to categories via fauxx's table
    (`Data/platform_category_map.txt`), whole-word category names, then keyword rules.
  - Sensitive labels (health, dating, parenting, politics and others) map to nothing.
  - Each platform's latest import sets confirmed categories to 0.2, or 0.1 if they were also
    in an import from that platform at least a day earlier (a quick re-paste isn't evidence).
    Everything absent weighs 2. An import has full effect for 45 days, then fades out by 90
    (weights are raised to a power that falls from 1 to 0), so the mix never jumps in a day.
  - Only labels that map to a category are kept (encrypted), for measurement: imports from
    the last 180 days, at most 20 per platform (`AdProfileHistory`).
- **Combining layers 1 and 2 (`TargetingEngine.UserFactor`):** their product is jittered
  per persona (×0.7–1.4, stable per persona and category), clamped to [0.25, 3], and never
  below 0.5 for the persona's own interests. fauxx's stacked numbers reach ×0.003, which
  makes the decoys the exact complement of the user: the same holes in every persona, which
  can be read as negative space, and personas that never browse what they claim to like.
- **Effect measurement (M8b, `ProfileEffect`):** per platform, compares the earliest kept
  import with the latest (at least a day apart): categories added and gone, Jaccard overlap,
  and how many of the user's self-reported interests each lists. These are shown under *Is it
  working?* in the profile window (`ProfileText.Effect`), with the caveat that platforms change
  on their own. fauxx's Laplace-smoothed KL drift is computed too (`PlatformEffect.Drift`) but
  not shown, since a number in nats means little to a user. Computed on demand from the stored imports;
  nothing new is stored.

**Built in M5b: layers 0 and 3.**
- **Categories:** 25 of fauxx's 32. MEDICAL, LEGAL, POLITICS, RELATIONSHIPS_DATING,
  WELLNESS_ALTERNATIVE, MILITARY_DEFENSE and PARENTING are dropped under guardrail 5.
  Parenting is dropped because it plants new-baby and family-breakdown signals.
- **Layer 0:** the square root of each category's share of web visits, scaled to average 1,
  with a floor of 0.1.
- **Layer 3:** a persona's interests weigh 1.79 and the rest 0.345. These are fauxx's numbers.
- **Personas:**
  - Built from fauxx's templates: age range, profession, region and 2–3 interests.
    Templates whose archetype encodes a sensitive attribute are dropped, and archetype names
    are never shown.
  - Up to 2 more interests are drawn by popularity, with at most 5 in total.
  - A new persona may share at most 60% of its traits with the previous one.
- **Final mix:** the product of the layers, normalized, with a floor of 0.5% per category.
- **Not ported yet:**
  - fauxx's staggered per-channel adoption. We have only one channel so far.
  - Joint sampling of demographics.
- **Changing personas at will:** the tray's persona submenu can generate a new persona now
  (`PersonaRotation.RotateNow`) or switch back to a saved one (`SwitchTo`). It keeps its id and
  traits, so it also keeps its browser profile and habits, and gets a fresh 30–90 day lifetime
  (`PersonaGenerator.Renew`). The persona it replaces has its `ActiveUntil` cut to now and is
  saved (`Retired` event).
- **Persistence:** personas are saved to `state.db` (the last 10 by creation time), so the live
  one survives restarts. At startup, the live persona is the saved one with the latest
  `ActiveUntil` (`PersonaRotation.LastActive`): a replaced persona's lifetime ends when it was
  replaced, so this is right after a switch back too. The browser profiles (`decoy-*`
  folders) of saved personas are kept; at startup the others are deleted.

### Intensity and presence

Intensity is a **daily mean** (owner decision): Low 12, Medium 60, High 200, Max 500
actions/hour averaged over the active window. A `DayPlan` per window shapes it:
- **Diurnal curve:** quieter mornings, lunch and evening peaks on weekdays; a later, flatter
  curve on weekends. Each hour's weight gets per-day jitter (±15%), so no two days match.
  Weights follow real local time (`TimeProvider.LocalTimeZone`), so DST doesn't shift them.
- **Day multiplier:** lognormal, mean about 1, clamped to 0.5–1.6.
- **Away blocks ("Taking a break"):**
  - Count is Poisson with mean 3 (0–5), only in windows of 4 h or more.
  - Length is lognormal, median 50 min, 20–180 min.
  - Starts lean toward lunch and dinner.
  - On weekends there's often a lie-in of 30–120 min at the start of the day.
- **Edge ramps:** activity ramps over 10 minutes at window and break edges, with no step. The
  token bucket empties across a break, so activity picks up gradually afterwards.
- **Soft ceiling:** the rate multiplier is compressed smoothly towards 1.8×, so the hard 2×
  hourly cap rarely triggers. A flat-top at exactly 2× would be a tell.

Away time and the curve are renormalized so each day's expected total equals the mean rate ×
window length × multiplier, up to the soft ceiling. In practice the ceiling costs about 2.5% on
average. The token bucket accrues the shaped rate. An unused allowance carries over for at most
1 hour, and no single hour may exceed 2× the rate.

A plan lives for one window. Changing only the end hour trims it and keeps the day. A new
start re-rolls it. A per-install or per-persona chronotype (phase shift) comes with personas
in M5b.

A topic switch needs a pause of 30 s (Low/Medium), 9 s (High) or 5 s (Max). Activity happens
only in active hours (07:00–23:00 by default), and each power or network state has its own
intensity setting.

### Rate limits and browser page loads

Rate limits apply to each decoy *navigation*, one at a time, never in parallel. An action
is one page load, plus any result click or followed links: each of those is a navigation of
its own that waits for `RateLimiter` (via `INavigationGate`, at most 20 s, else the chain
stops) and reports throttles and blocks back to it. A click the page swallows contacts no one,
so it isn't reported. A chain stops on any failure, and a redirect off the chosen site is
cancelled before it loads. Each followed page is logged as its own visit. A real page load also fetches subresources (CDNs, analytics, ad
scripts) from other hosts, like any browser visit. Those aren't individually rate-limited.
Redirect targets that throttle or block us *are* backed off (`ExecutionResult.RespondingHost`).
Media and fonts are refused, and so is any non-GET document request (no form submissions).

### Battery and metered connections (M9)

Guardrail 7: decoys wait while the PC runs on battery or its connection is metered, unless the
user turns either off in Settings (`AppSettings.PauseOnBattery`, `PauseOnMetered`, both on by
default, including for older settings files). `MachinePolicy.HoldReason` decides from a
`MachineState`; the Tray reads that state (`MachineMonitor`: `PowerStatus.PowerLineStatus`, and
the Network List Manager's connection cost through COM, decoded by `ConnectionCost`) before the
engine starts, every 15 s, on power and network-change events, and after any settings change,
always off the UI thread. `NoiseEngine.HoldReason` stops sessions like Pause does, but never
changes the user's saved Pause. Both cancel the running session's token, so a page load, dwell
or link chain in flight stops at once. The tray shows "Waiting (on battery)". A state that
can't be read counts as plugged in and unmetered (fail open).

## Extension points

- **New module/source**: implement `INoiseSource` in `Core/Sources/`, register it in the
  Tray composition root, and add tests. Use `/add-noise-source`.
- **New executor**: implement `INoiseExecutor`. It must honor `CancellationToken`, and the
  engine sends it through `RateLimiter`. Windows-only executors live in Tray, behind the
  Core interface.

## Testing strategy

- Sources: seeded `Random`. Assert on shape and distribution, and that all output passes
  `SafetyFilter`. Every shipped query bank line must pass it too.
- Corpora ported from fauxx are regenerated with `scripts/import-fauxx-data.py <fauxx checkout>`.
  Update the commit in THIRD_PARTY_NOTICES.md when you rerun it.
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
