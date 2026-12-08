# harvest-this

A Windows tray app that poisons the behavioral profiles tech companies build about you. It
generates plausible decoy activity (searches, page views, tracker cookies, DNS lookups) behind
rotating synthetic personas. It's a Windows take on the design of
[fauxx](https://github.com/digital-grease/fauxx) for Android.

> Status: alpha. Search decoys (with the occasional result click) and site visits that build
> up tracker cookies run behind rotating personas, in hidden Edge
> (WebView2) profiles with a plain-HTTP fallback. DNS prefetch hints in decoy pages
> add decoy names to what your network and ISP see.
> See [docs/ROADMAP.md](docs/ROADMAP.md).

![A new decoy identity coming online: the persona card with its pixel figure, handle and traits](docs/images/persona-switch.gif)

## Screenshots

Every persona gets a generated handle and a pixel figure. Figures are always masked and suited,
never a face:

![Eight sample personas with their handles](docs/images/sprites.png)

The tray menu. Point at the persona line to start a new persona or switch back to a recent one:

![The tray menu and the persona submenu](docs/images/persona-menu.png)

Recent decoy activity (decoys only, never your own browsing) and the settings:

![The signal log of recent decoys](docs/images/activity.png)

![The settings window](docs/images/settings.png)

"Your profile" is optional. It's shown empty here:

![The profile window, empty](docs/images/profile-empty.png)

Captured from a real run with a Debug build: `HarvestThis.exe --capture <folder>`. See
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## What it won't do

It never clicks ads or picks a page because it carries ads, never logs in or submits forms, only opens search results on curated or
reviewed popular sites and follows links only on curated ones (never login, account, cart or
checkout pages, and never from news sites), never touches your real browser
profile, and sends no telemetry of its own. (Decoy browsing uses Microsoft's WebView2/Edge
runtime, which may contact Microsoft services, such as updates and SmartScreen checks of
the decoy URLs, under your Windows settings.) It rate-limits itself so no site gets hammered.
All decoy content comes from curated lists, filtered against harmful and sensitive topics
(health, money trouble, legal trouble, religion, politics, sexuality and dating are left out
entirely). The filter's denylists are public: see
[src/HarvestThis.Core/Data/README.md](src/HarvestThis.Core/Data/README.md). They contain
disturbing phrases because they name what must never be searched.

DNS noise is visible to whoever runs your network's DNS, for example your employer on a
work-managed PC. Turn off the **dns** module in Settings if that matters. It needs the WebView2
runtime: the decoy browser does the lookups.

The **apps** module is off by default. Turned on, it occasionally searches the Microsoft
Store website for apps in decoy categories ("meal planner", "fishing forecast"). It only
loads the search results and never opens, installs or gets an app.

## Settings

Right-click the tray icon and choose **Settings…** to set intensity, active hours, which
modules run, and whether to start with Windows. Settings are saved to
`%APPDATA%\harvest-this\settings.json`. The Intensity menu and Pause/Resume save
automatically too.

By default decoys wait while the PC is on battery or on a metered connection (mobile data, or
Wi-Fi set as metered in Windows), and the tray shows "Waiting (on battery)". Turn either off in
Settings.

## Your profile (optional)

*Your profile…* in the tray menu lets you steer decoys away from the real you. Everything is
optional, stays on this PC (encrypted in `state.db`) and is never sent anywhere.
- **About you:** age range, kind of work, region, gender and interests. Decoys then avoid your
  interests and things typical of people like you, and favour things that aren't. It never
  asks about ethnicity, religion, sexuality, health or politics.
- **Imported ad profiles:** paste the interests an ad platform says it has inferred about you
  (for Google: My Ad Center, Manage privacy, "Categories used to show you ads"). Decoys
  avoid those and favour the rest. Import again later to see whether they changed. Only the
  labels the app recognises are kept, for up to 180 days; labels about sensitive subjects
  are dropped. An import's effect fades out after 45 days and ends at 90.
- **Is it working?** Once a platform has two imports a day or more apart, the window shows
  what changed between the earliest kept import and the latest: categories that appeared or went away, how
  much stayed the same, and how many of your own interests are still listed. Platforms also
  change on their own, so it's a sign of movement, not proof.

## Is it working?

- **Tray tooltip:** hover over the shield icon. It shows Running, Paused or Sleeping, the
  intensity, today's decoy count and when the last one went out.
- **Right-click menu:** the top lines show today's count, plus how many were blocked or
  throttled, and the last decoy query with its result.
- **Decoy persona:** the menu also describes the synthetic persona the decoys currently follow (job,
  age range and main interests) and when it's due to change. A persona lasts 30–90 days,
  across restarts. Point at that line to change it: *New persona now* starts a fresh one, and
  the list below it switches back to any of the last 10 personas, cookies and all. A persona
  you switch back to gets a new 30–90 days. Each persona has a handle (like `NEON_KESTREL-7F`)
  and a pixel-art figure. When you change persona, its identity card pops up above the tray. When one takes over on its own, a balloon tip announces it.
  *Show identity card…* brings it back. The figures are always masked and suited, never a face.
- **Recent activity:** double-click the icon, or choose *Recent activity…*. It lists the
  most recent decoys sent (up to 500) with the time, query, site and result, plus the last
  error if there was one.
- **Saved state:** the persona and the last 30 days of decoy activity are kept in
  `%APPDATA%\harvest-this\state.db`, encrypted with a key that only your Windows account can
  unlock (DPAPI). It holds decoys only, never your own browsing. To wipe it, exit the app and
  delete the file (and `state.db.bad`, if there is one).
- **Taking a break** is normal: a few times a day the app goes quiet, usually for 20 minutes
  to 2 hours, like a person stepping away. The busiest times are lunch and evening, weekends
  start later, and some days are busier than others.
- **Sleeping** is normal outside active hours. Activity starts between 07:00 and 08:30
  and stops between about 22:00 and 23:00, varying each day so the pattern isn't
  machine-regular.
- **Blocked** means a search engine refused the request (a CAPTCHA or 403). **Throttled**
  means it pushed back or didn't respond. Either way the app backs off from that engine
  automatically: from 2 minutes up to 6 hours, or longer if the site asks.

The status line says **(browser)** when decoys run in hidden Edge (WebView2) profiles, and
**(HTTP only)** when the WebView2 Runtime is missing, which is less effective. Windows 11
includes the runtime; on Windows 10, click the warning balloon to install it.

Whether the noise actually changes your ad profile is a slower question. Decoys share your
IP and look like your Edge, but they use their own isolated profiles, never your real
cookies. M8 adds a before/after comparison of your exported ad profiles.

## Develop

Development works from WSL/Linux or Windows with the .NET 10 SDK.

```bash
scripts/setup.sh        # install SDK locally if missing
scripts/check.sh        # build + test + format
scripts/publish-win.sh  # build HarvestThis.exe (win-x64)
```

## License

[AGPL-3.0-or-later](LICENSE). Third-party attributions: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Design: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). Contributor and agent guide: [CLAUDE.md](CLAUDE.md).
