# Roadmap

## Open design questions

The repo owner decides these. Agents: raise them, don't settle them silently.

- **Which sites may decoys open? (raised in M6)** Result clicks and followed links only go to
  sites on the curated crawl list (about 1,780 pages on about 1,440 sites). That's safe, but
  trackers only ever see clicks to that fixed set, never to Wikipedia, Reddit, YouTube or
  forums. To keep politics out, general news sites (NYT, Washington Post, Guardian, NPR,
  Reuters, AP, BBC, WSJ and others) were also removed, since any followed link on them can be
  political. The options are:
  1. Keep it curated-only (today's behaviour).
  2. Widen the allow-list with a safety-filtered Tranco top-sites list. This also enables
     popularity weighting, as fauxx does.
  3. Allow news sites back, opening the listed page only and following no links.
- **How far should DNS noise go? (raised in M7)** Decoy lookups use the system resolver and
  never connect afterwards. An ISP that sees both DNS and traffic flows could notice names that
  are resolved but never followed by a TLS connection. And if the user's Edge uses Secure DNS
  (DoH), the only plain browser-like lookups on the wire would be the decoys. The options are:
  1. Keep it as is: cheap, and it fills resolver logs that see DNS only (many ISPs).
  2. Tie each lookup burst to a real decoy visit to the same site, so lookups are followed by
     connections. This makes DNS noise part of browsing, not a separate module.
  3. Detect Secure DNS and send the noise to the same DoH resolver, or skip DNS noise when it's on.
  Today it's on by default for new installs.

- **Code signing? (raised in M9)** Releases are unsigned, so SmartScreen warns on first run.
  The repo stays private for now (see Decisions), which rules out option 1 until it's public.
  The options are:
  1. SignPath Foundation: free for open-source projects, signs in CI. It needs a public repo
     with an OSI license (AGPL qualifies) and an application to SignPath.
  2. Azure Trusted Signing: about $10 a month, signs in CI. It needs identity validation of
     the owner, as a person or a business.
  3. Stay unsigned and rely on the checksum and build-provenance attestation.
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
- **Repo visibility:** keep the repo private for now. SignPath Foundation signing and the
  winget submission both need it public, so they wait.
- **Gender in the self-report:** offer it as an optional field (male or female, as in fauxx),
  and use all 15 of fauxx's distance rules that name it. It only steers decoys away from the
  user; personas never get a gender, and it's stored encrypted like the rest of the
  self-report. This is the one exception to guardrail 5's list.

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
  ad pollution as page views only (module 2)
- [x] M7: DNS noise (module 5)
- [x] M8a: Targeting layers 1–2: self-report and pasted ad-profile import ("Your profile")
- [x] M8b: Effect measurement (compare imported ad profiles over time)
- [x] M8c: App signals (module 6)
- [x] M9a: Power and metered-network awareness; winget manifest generator
- [ ] M9b: Code signing and winget submission (waiting on the open questions above)

## Later (not yet scheduled)

- Second result click in some search sessions (back to the results, open another), as fauxx allows.
- Popularity weighting of crawl-list sites (needs the Tranco list; see the open question above).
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
