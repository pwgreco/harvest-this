# Roadmap

## Open design questions

The repo owner decides these. Agents: raise them, don't settle them silently.

1. **SmartScreen for decoy browsing.** WebView2 checks visited URLs with Microsoft SmartScreen
   by default. Kept on for now: it protects against malicious pages, at the cost of telling
   Microsoft the decoy URLs (not the user's real browsing). Recommendation: keep it on.
   Owner to confirm or turn it off.

## Decisions (2026-12-06)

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
- [ ] M5b: Personas and TargetingEngine layers 0 and 3; category-weighted corpora (port
  fauxx query banks; generative queries instead of fixed templates); per-persona profile
  and engine
- [ ] M5c: Encrypted state.db (DPAPI): personas and the activity history persist across restarts
- [ ] M6: Search sessions with result clicks (module 1), cookie saturation (module 3),
  ad pollution as page views only (module 2)
- [ ] M7: DNS noise (module 5)
- [ ] M8: Targeting layers 1–2 (self-report, ad-profile import), app signals (module 6),
  effect measurement (compare imported ad profiles over time)
- [ ] M9: Power and metered-network awareness; winget manifest; code signing
