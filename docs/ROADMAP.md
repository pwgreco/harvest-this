# Roadmap

## Open design questions

The repo owner decides these. Agents: raise them, don't settle them silently.

- **Publish to winget? (raised in M9)** `scripts/winget-manifest.sh vX.Y.Z` writes the
  manifests for a release (portable zip, WebView2 runtime as a dependency). Submitting them
  to microsoft/winget-pkgs needs a public repo and a published release, and the
  package then shows up in public search. Deferred while the repo is private; when it goes
  public, which identifier (today `pwgreco.HarvestThis`)?

## Decisions (2026-12-06)

- **SmartScreen for decoy browsing:** keep it on. WebView2 checks the decoy URLs with
  Microsoft SmartScreen, which protects against malicious pages. The cost is that Microsoft
  sees the decoy URLs, but never the user's real browsing.
- **Search endpoints and robots.txt:** keep sending decoy searches to engines' `/search`
  pages over both HTTP and WebView2. These are one-at-a-time, user-like navigations, not
  crawling, and the same as fauxx.
- **Absolute rates:** spread decoys like a real day. Intensity is a *daily mean*, shaped by
  a diurnal curve (lunch and evening peaks), day-to-day variation, and a few "away" blocks.
  Built in M5a (presence model).
- **License:** AGPL-3.0-or-later. fauxx code and data may be reused, with every reuse
  recorded in THIRD_PARTY_NOTICES.md.
- **Browsing:** WebView2 with an isolated profile for each persona, never the user's real
  browser profile (same as fauxx).
- **fauxx-desktop:** stay standalone and don't implement its sync protocol yet. Use field
  names in the persona format that match fauxx-desktop's where practical, so LAN sync can be
  added once their format is stable (they say on-disk and interface formats may still change).
  Their `device_interop_vector.json` would be the test fixture.
- **Storage:** non-sensitive settings go in JSON at `%APPDATA%\harvest-this\settings.json`.
  Sensitive data goes in SQLite at `%APPDATA%\harvest-this\state.db` from M5 on:
  self-reported demographics, imported ad profiles and the action log, with those fields
  encrypted (AES-GCM) under a key wrapped with DPAPI (`ProtectedData`, CurrentUser scope).
  No SQLCipher.
- **Distribution:** GitHub Releases with a portable win-x64 zip (exe, LICENSE,
  THIRD_PARTY_NOTICES.md), a SHA-256 checksum, and a GitHub build-provenance attestation.
  Unsigned for now, so SmartScreen will warn. Autostart uses the per-user Run key
  (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`), no admin. Check for the
  WebView2 runtime at startup and link to Microsoft's bootstrapper if it's missing.
  Later: winget once stable. MSIX only after code signing is set up (SignPath OSS).
- **Repo visibility (2026-12-07):** make the repo public. SignPath Foundation signing and
  the winget submission, which both need it, can go ahead. The safety denylists stay plain
  text, explained in `src/HarvestThis.Core/Data/README.md`, so anyone can check them.
- **Ad pollution (2026-12-07):** removed. Module 2 (page views aimed at ad-supported
  commercial pages) is gone, so nothing the app does can be read as ad fraud. Decoy visits
  still load whatever ads a page has, and never click them (guardrail 1).
- **Code signing:** stay unsigned, relying on the SHA-256 checksum and the build-provenance
  attestation; SmartScreen warns on first run. SignPath Foundation (free, needs a public repo)
  or Azure Trusted Signing can be revisited later.
- **Which sites decoys may open (M6 question):** options 2 and 3, built after M9a.
  - Search result clicks may also go to the web's top sites: the Majestic Million's top
    11,515, minus adult, gambling, government, health, money-risk, political, religious,
    military, dating, news and social or media-hosting sites by automated filters and a full
    review, leaving about 7,600 (`Data/popular_sites.txt`), matched exactly (no tenants such as
    `someone.blogspot.com`). Majestic rather than Tranco: Tranco folds in Cloudflare
    Radar data under CC BY-NC 4.0, which doesn't fit bundling a large derived list in an AGPL
    app; Majestic is CC BY 3.0 and one of Tranco's own sources.
  - Mainstream news sites are back, read-only: decoys open a non-political section page
    (travel, food, tech, sport, arts) or a search result there, and never follow a link.
    Partisan outlets stay blocked.
  - Crawl-list visits are weighted by real-web popularity, as fauxx does.
  - Only curated sites are read on (same-site links), and not curated sites the review
    flagged as news-like or close to money, debt or health (`Data/read_only_hosts.txt`). Top
    sites only get the landing page. News is capped at 12% of a category's visits and is
    never a persona favourite.
- **DNS noise (M7 question):** keep it, shaped like a browser's link prefetching rather than
  page loads that never happen: 1–3 names per page, from the links on pages decoys actually
  load, timed with the browsing. Built in M11 as dns-prefetch hints in the decoy pages, so the
  decoy browser does the lookups itself (the realism review showed lookups from the app's own
  process are easy to tell apart). Secure DNS isn't detected: that would mean reading the
  user's real browser profile (guardrail 3). Without WebView2 there is no DNS noise.
- **Gender in the self-report:** offer it as an optional field (male or female, as in fauxx),
  and use all 15 of fauxx's distance rules that name it. It only steers decoys away from the
  user; personas never get a gender, and it's stored encrypted like the rest of the
  self-report. This is the one exception to guardrail 5's list.
- **Look and persona sprites (2026-12-07):** the UI goes neon night-city (Blade Runner,
  Cyberpunk 2077 and Hackers as mood, nothing copied). When a persona takes over, a card shows a pixel
  sprite of it. Personas get generated handles, never names (guardrail 4). Sprites are fully suited
  and masked, in neon colours, so they never show skin tone, race or gender (guardrail 5). Everything is
  drawn locally in code: no image service, no new packages.

## Milestones

Each milestone goes through the feature loop in CLAUDE.md: build, check, review, fix, commit.

- [x] M0: Scaffold with Core/Tray split, agent setup, HTTP search-query noise, safety
  filter, rate limiter, basic scheduler, tray pause/exit, CI and release workflows
- [x] M1: Intensity levels (Low 12 / Medium 60 / High 200 / Max 500 actions per hour),
  session-based scheduling (bursts, topic-switch pauses, hourly cap, active hours), more
  search engines, intensity menu in the tray
- [x] M2: Activity visibility: tray tooltip and menu status, a Recent Activity window,
  last-error display. In memory only; a persisted action log is sensitive and waits for
  the encrypted state.db (M5)
- [x] M3: Settings UI (intensity, active hours, modules) persisted to settings.json;
  autostart toggle (Run key)
- [x] M4: WebView2 runtime check and executor, per-persona profiles, device identity (module 4)
- [x] M5a: Presence model: intensity as a daily mean, shaped by a diurnal curve (weekday and
  weekend), day-to-day variation and about 3 away blocks per day ("Taking a break" status)
- [x] M5b: Personas and TargetingEngine layers 0 and 3; category-weighted corpora (port
  fauxx query banks; generative queries instead of fixed templates); per-persona profile
  and engine
- [x] M5c: Encrypted state.db (DPAPI): personas and the activity history persist across restarts
- [x] M6: Search sessions with result clicks (module 1), cookie saturation (module 3),
  ad pollution as page views only (module 2; removed 2026-12-07, see Decisions)
- [x] M7: DNS noise (module 5)
- [x] M8a: Targeting layers 1–2: self-report and pasted ad-profile import ("Your profile")
- [x] M8b: Effect measurement (compare imported ad profiles over time)
- [x] M8c: App signals (module 6)
- [x] M9a: Power and metered-network awareness; winget manifest generator
- [ ] M9b: winget submission (waiting for a public repo; releases stay unsigned by decision)
- [x] M10: Wider sites: reviewed top-sites allow-list for result clicks, read-only news
  sections, popularity-weighted visits
- [x] M11: DNS noise shaped like link prefetching

## Later (not yet scheduled)

- From the M11 realism review, not done: hinted hosts are outbound-link sites, while real
  pages mostly hint their third-party resource hosts, so an observer with DNS and traffic flows
  (an ISP) could notice hinted top sites that are never connected to. The effect is small
  against a real browser's dozens of lookups per page. Hinting resource hosts, or some
  non-allow-listed outbound hosts, would need a guardrail review.
- From the M10 realism review, not done:
  - News section fronts are never read on, which is itself a pattern. Following one link
    inside the same non-political section (`/sport/…`) would fix it, but it changes the
    owner's "open the page, follow nothing" decision: owner call.
  - Landing-only visits to top sites never click on. Allowing 20–30% one-link follows would
    need the same owner call for uncurated sites.
  - Big sites with a single listed page repeat that exact URL; add pages per big site.
  - `.edu` and `.gov` sites rank high in Pets and Agriculture (Cornell above AKC); down-weight
    institutional sites that aren't topic leaders.

- Second result click in some search sessions (back to the results, open another), as fauxx allows.
- Zero follow-up links at Max intensity, so Max spends its budget on breadth.
- Persona generation that knows the user's profile: soft-weight templates away from the
  user's close and confirmed categories, and avoid personas with the user's own profession
  and age range (M8a realism review). Layers 1–2 are already clamped and spare the persona's
  interests, so this is polish.
- A control series for effect measurement (fauxx's "control" imports from an account that
  gets no decoys), to tell the decoys' effect apart from the platform's own changes.
- App signals: open an app's detail page from some store searches (a page view, never "Get"),
  and bunch store sessions into a few bursts a week. Needs a store-specific link pick in the
  WebView2 executor and a clock-aware cap (M8c realism review).
