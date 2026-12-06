# Roadmap

## Open design questions

The repo owner decides these. Agents: raise them, don't settle them silently.

1. **Robots.txt and search endpoints.** Google, Bing and Yahoo disallow `/search` in
   robots.txt for crawlers. Decoy searches are one-at-a-time user-like navigations, not
   crawling, and fauxx does the same. Should we accept that explicitly, or limit search
   noise to WebView2 (M4), where it is ordinary browser navigation?
2. **Absolute rates on a home IP.** fauxx's Medium (60/hour) works out to ~900 searches a
   day, far above a human's. That's more noise, but also more risk that engines flag the
   household IP and show CAPTCHAs to the real user. Options: keep fauxx's rates; treat
   intensity as a daily mean shaped by a diurnal curve with "away" blocks (proposed for M5);
   or lower the search share once other modules exist. Until decided, the per-engine cap
   (60/hour per host) and block backoff limit the damage.
3. **SmartScreen for decoy browsing.** WebView2 checks visited URLs with Microsoft SmartScreen
   by default. Kept on for now: it protects against malicious pages, at the cost of telling
   Microsoft the decoy URLs (not the user's real browsing). Turn it off?

## Decisions (2026-12-06)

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
- [ ] M5: Personas and TargetingEngine layers 0 and 3; category-weighted corpora (port
  fauxx query banks; generative queries instead of fixed templates); presence model
  (diurnal curve, day-to-day variation, away blocks); encrypted state.db (DPAPI)
- [ ] M6: Search sessions with result clicks (module 1), cookie saturation (module 3),
  ad pollution as page views only (module 2)
- [ ] M7: DNS noise (module 5)
- [ ] M8: Targeting layers 1–2 (self-report, ad-profile import), app signals (module 6),
  effect measurement (compare imported ad profiles over time)
- [ ] M9: Power and metered-network awareness; winget manifest; code signing
