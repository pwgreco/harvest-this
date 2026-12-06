# Roadmap

## Open design questions

The repo owner decides these. Agents: raise them, don't settle them silently.

- _None open._ Put new ones here.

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
  Sensitive data goes in SQLite at `%APPDATA%\harvest-this\state.db` from M4 on:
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

- [x] M0: Scaffold with Core/Tray split, agent setup, HTTP search-query noise, safety
  filter, rate limiter, basic scheduler, tray pause/exit, CI and release workflows
- [ ] M1: Intensity levels and session-based scheduling (bursts, topic-switch pauses,
  hourly cap, active hours)
- [ ] M2: Settings UI (intensity, active hours, modules) persisted to settings.json;
  autostart toggle (Run key)
- [ ] M3: WebView2 runtime check and executor, per-persona profiles, device identity (module 4)
- [ ] M4: Personas and TargetingEngine layers 0 and 3; category-weighted corpora;
  encrypted state.db (DPAPI)
- [ ] M5: Search sessions with result clicks (module 1), cookie saturation (module 3),
  ad pollution as page views only (module 2)
- [ ] M6: DNS noise (module 5)
- [ ] M7: Targeting layers 1–2 (self-report, ad-profile import), app signals (module 6)
- [ ] M8: Power and metered-network awareness; winget manifest; code signing
