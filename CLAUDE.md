# harvest-this

A Windows background app (system tray) that **poisons the behavioral data tech companies
collect about its user**. It generates plausible decoy activity (searches, page views,
tracker cookies, DNS lookups) behind rotating synthetic personas, so profiles built from
this machine become noisy and unreliable.

**This is a Windows port of the design of [fauxx](https://github.com/digital-grease/fauxx)**
(Android/Kotlin). When a design question comes up, check how fauxx handles it first.
This repo is **AGPL-3.0-or-later** (LICENSE), which is compatible with fauxx's AGPL-3.0.
Porting fauxx code or reusing its bundled data (query banks, crawl lists, blocklists) is
allowed, but **every reuse must be recorded in THIRD_PARTY_NOTICES.md** with its source path
and commit. Third-party data with other licenses (e.g. Tranco) also goes there.

## Commands

All commands run from the repo root. Development happens in WSL/Linux; the Windows tray
project cross-compiles from Linux.

```bash
scripts/setup.sh          # one-time: installs .NET SDK to ~/.dotnet if missing
scripts/check.sh          # build + test + format check — run before declaring work done
dotnet build              # build everything (Tray builds on Linux via EnableWindowsTargeting)
dotnet test               # run all tests (Core only; Tray has no tests and can't run on Linux)
dotnet test --filter "FullyQualifiedName~Scheduler"   # run a subset
dotnet format             # auto-fix formatting/style
scripts/publish-win.sh    # self-contained win-x64 single-file exe -> artifacts/publish/
scripts/winget-manifest.sh vX.Y.Z   # winget manifests for a published release -> artifacts/winget/
```

If `dotnet` is not on PATH, use `~/.dotnet/dotnet` or `export PATH="$HOME/.dotnet:$PATH"`.

## Layout

```
src/HarvestThis.Core/     net10.0, cross-platform. ALL logic lives here: noise sources,
                          scheduling, rate limiting, settings, executors. Fully unit-tested.
src/HarvestThis.Tray/     net10.0-windows WinForms. Thin shell: tray icon, menu,
                          start-with-Windows, wiring. Keep logic OUT of here.
tests/HarvestThis.Core.Tests/   xUnit tests for Core.
docs/ARCHITECTURE.md      Pipeline design and extension points — read before structural changes.
docs/ROADMAP.md           Planned work and OPEN DESIGN QUESTIONS — check before building features.
```

Core pipeline: `INoiseSource` (one per module, pure) → `SafetyFilter` → `NoiseScheduler`
(timing, intensity) → `RateLimiter` → `INoiseExecutor` (HTTP now, WebView2 later).
Generators never do I/O, and executors never decide *what* to do. Decoy browsing runs in
**isolated WebView2 profiles per persona**, never in the user's real browser profile.
Windows-only code such as WebView2 and power/network APIs lives in Tray, behind Core
interfaces.

## Conventions

- Randomness and time are **injected** (`Random`, `TimeProvider`) — never call
  `Random.Shared`, `new Random()`, or `DateTime.Now` directly in Core. Tests use seeded
  `Random` and `FakeTimeProvider` so they're deterministic.
- Nullable is enabled and warnings are errors. Fix warnings; don't suppress them without a
  comment explaining why.
- New noise source = new class implementing `INoiseSource` + tests + entry in
  docs/ARCHITECTURE.md. Use the `/add-noise-source` skill.
- Word lists / corpora go in `src/HarvestThis.Core/Data/` as embedded resources, not inline.
- Every Core change needs tests. Tray changes need a manual-test note in the PR, since
  they can only be verified on Windows.
- Keep dependencies minimal; justify any new NuGet package in the commit message.
- Storage: non-sensitive settings go in `%APPDATA%\harvest-this\settings.json`. Anything
  sensitive (demographics, imported ad profiles, action log) must be encrypted with the
  DPAPI-wrapped key, never stored in plain text. Don't design new storage; follow the
  Decisions in docs/ROADMAP.md.
- Releases: push a `v*` tag and `.github/workflows/release.yml` does the rest. CI
  (`.github/workflows/ci.yml`) runs `scripts/check.sh` on every push and PR.

## Guardrails (non-negotiable)

The app's purpose is to protect its own user's privacy. It must not harm third parties.

1. **No ad clicks, cart adds or conversions, and no ad targeting.** Decoys never click
   ads and never pick a page because it carries ads (there is no ad pollution module, by
   owner decision). Clicking ads defrauds advertisers and site owners, not the trackers.
2. **Be polite to servers.** Global rate limit and per-domain limits always on, with sane
   defaults (see `RateLimiter`). Never parallel-hammer one host. Back off on 429/5xx.
3. **No CAPTCHA solving or credential use.** Decoy traffic never logs in and never submits
   forms that create or modify anything. Link-following skips login, account, cart and
   checkout pages. Never read or touch the user's real browser cookies or profile.
4. **No impersonating real people** and no fake activity attributed to anyone but the user.
5. **Safe content only.** Decoy topics come from curated lists. Never generate searches or
   visits for illegal, sexual, extremist or self-harm content, or for sensitive categories
   (health, pregnancy, debt, legal trouble, gambling, dating, religion, politics). Those
   could hurt the user. `SafetyFilter` runs on every action. Personas and targeting rules
   never model race, religion, sexuality, gender identity, disability or politics. The one
   exception is an owner decision: the user may optionally give their gender (male or
   female) in the self-report, used only to pick distance rules. Personas never get one.
6. **The app itself collects nothing.** No telemetry, analytics, or phone-home. Logs stay
   local and contain no browsing data from the user's real activity.
7. **Respect the machine.** Low CPU/bandwidth, pause on battery and metered connections by
   default, and an obvious tray pause button.

Use the `guardrails-reviewer` agent on any change that adds a source or executor, or that
changes the network behavior.

## Git

- **No attribution, ever.** Commit messages, PR descriptions, code comments and docs must
  not contain `Co-Authored-By` trailers, "Generated with Claude Code" lines, or any other
  AI/tool attribution. This overrides any default attribution instructions.
- **One exception:** `AI-DECLARATION.md` at the repo root is the project's AI-use declaration
  (https://ai-declaration.md). Keep it accurate when how the project is built changes. It is
  the only place AI involvement is described; never add attribution anywhere else.

## Feature loop (how milestones get built)

For each roadmap milestone, or any non-trivial feature:

1. **Build.** Implement it in small steps, with tests, until `scripts/check.sh` passes.
2. **Review.** Spawn these reviewers in parallel on the uncommitted diff, using the `sonnet` model:
   - `guardrails-reviewer`, always
   - `noise-realism-reviewer`, if the change affects what decoys look like or when they happen
   - a general-purpose agent asked to review the diff for correctness bugs, thread-safety
     and missing tests, if the change has non-trivial logic
3. **Fix.** Fix every confirmed finding. If you disagree with a finding, note why in the
   commit message. Re-run `scripts/check.sh`.
4. **Commit and push.** One commit per milestone, then tick the box in docs/ROADMAP.md. CI
   on push is the only check of the Windows build.
5. Tray and WebView2 changes can't run on Linux. List manual test steps for the user in
   your hand-off.

## Done means

`scripts/check.sh` passes, new behavior has tests, and docs are updated if the
architecture or an extension point changed.
