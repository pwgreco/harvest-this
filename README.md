# harvest-this

A Windows tray app that poisons the behavioral profiles tech companies build about you. It
generates plausible decoy activity (searches, page views, tracker cookies, DNS lookups) behind
rotating synthetic personas. It's a Windows take on the design of
[fauxx](https://github.com/digital-grease/fauxx) for Android.

> **Status: alpha.** Search decoys (with the occasional result click) and site visits that build
> up tracker cookies run behind rotating personas, in hidden Edge (WebView2) profiles with a
> plain-HTTP fallback. DNS prefetch hints in decoy pages add decoy names to what your network
> and ISP see. See [docs/ROADMAP.md](docs/ROADMAP.md).

<p align="center">
  <img src="docs/images/persona-switch.gif" width="520" alt="A new decoy identity coming online: the persona card with its pixel figure, handle and traits">
  <br>
  <sub>A new decoy identity coming online.</sub>
</p>

**Contents:** [Install](#install) · [What it does](#what-it-does) ·
[What it won't do](#what-it-wont-do) · [Personas](#personas) · [Using it](#using-it) ·
[Is it working?](#is-it-working) · [Develop](#develop) · [License](#license)

---

## Install

1. Download the latest `harvest-this-<version>-win-x64.zip` from
   [Releases](https://github.com/pwgreco/harvest-this/releases).
2. Optionally, check it against the `.sha256` file that comes with it.
3. Unzip it anywhere and run `HarvestThis.exe`. A neon **H** appears in the system tray.

Releases aren't code-signed yet, so Windows SmartScreen warns on first run. Choose
**More info → Run anyway**. Windows 11 includes the WebView2 runtime that decoy browsing uses.
On Windows 10, click the warning balloon to install it. Without it, decoys fall back to plain
HTTP, which is less effective.

---

## What it does

- **Searches** on Google, Bing and Yahoo in short sessions: a query, maybe a refinement, and
  sometimes one click on an organic result.
- **Site visits** that build up tracker cookies, sometimes reading on to a few pages of the
  same site.
- **DNS lookups** of sites linked from decoy pages, done by the decoy browser the way Edge
  prefetches links.
- **App store searches** on the Microsoft Store website. This module is off by default.

The app runs all of this behind one synthetic persona at a time, in a hidden browser profile
of its own. It paces itself like a person: busier at lunch and in the evening, with breaks,
and asleep outside active hours.

---

## What it won't do

- **No ads:** it never clicks an ad, and never picks a page because it carries ads.
- **No accounts:** it never logs in or submits a form, and never opens login, account, cart or
  checkout pages.
- **Only reviewed sites:** it opens search results only on curated or reviewed popular sites,
  and follows links only on curated ones, never from news sites.
- **Hands off your browser:** it never touches your real browser profile or cookies.
- **No telemetry:** the app sends nothing about you.
  - Decoy browsing uses Microsoft's WebView2 (Edge) runtime, which may contact Microsoft
    services under your Windows settings, for updates and SmartScreen checks of decoy URLs.
- **Polite to servers:** it rate-limits itself, so no site gets hammered.
- **Safe topics only:** all decoy content comes from curated lists, filtered against harmful
  and sensitive topics.
  - Health, money trouble, legal trouble, religion, politics, sexuality and dating are left
    out entirely.
  - The filter's denylists are public: see
    [src/HarvestThis.Core/Data/README.md](src/HarvestThis.Core/Data/README.md). They contain
    disturbing phrases, because they name what must never be searched.

Two modules are worth knowing about:

- **dns:** these lookups are visible to whoever runs your network's DNS, for example your
  employer on a work-managed PC. Turn the module off in Settings if that matters. It needs the
  WebView2 runtime.
- **apps** (off by default): it occasionally searches the Microsoft Store website for apps in
  decoy categories ("meal planner", "fishing forecast"). It only loads the search results, and
  never opens, installs or gets an app.

---

## Personas

Decoys follow one synthetic persona at a time: a job, an age range, a region and a few
interests. Personas are never modeled on race, religion, sexuality, health or politics.

- **Lifetime:** a persona lasts 30–90 days, across restarts, then a new one takes over. A
  balloon tip announces it.
- **Handle and figure:** each persona has a generated handle such as `NEON_KESTREL-7F`, never a
  real-sounding name, and a pixel-art figure. Figures are always masked and suited, never a
  face.
- **Changing it yourself:** in the tray menu, point at the persona line.
  - *New persona now* starts a fresh one.
  - The list below switches back to any of the last 10 personas, cookies and all. A persona you
    switch back to gets a new 30–90 days.
  - *Show identity card…* brings up the current persona's card.

<p align="center">
  <img src="docs/images/sprites.png" width="640" alt="Eight sample personas with their handles">
  <br>
  <sub>Sample personas.</sub>
</p>

<p align="center">
  <img src="docs/images/persona-menu.png" width="820" alt="The tray menu and the persona submenu">
  <br>
  <sub>The tray menu (left) and the persona submenu (right).</sub>
</p>

---

## Using it

### Settings

Right-click the tray icon and choose **Settings…** to set:
- the intensity
- the active hours
- which modules run
- whether to start with Windows

By default decoys also wait while the PC is on battery or on a metered connection, such as
mobile data or Wi-Fi set as metered in Windows. Turn either off here.

Settings are saved to `%APPDATA%\harvest-this\settings.json`. The tray's Intensity menu and
Pause/Resume save automatically too.

<p align="center">
  <img src="docs/images/settings.png" width="380" alt="The settings window">
</p>

### Your profile (optional)

*Your profile…* in the tray menu lets you steer decoys away from the real you. Everything is
optional, stays on this PC (encrypted in `state.db`) and is never sent anywhere.

- **About you:** your age range, kind of work, region, gender and interests.
  - Decoys then avoid your interests and things typical of people like you, and favour things
    that aren't.
  - It never asks about ethnicity, religion, sexuality, health or politics.
- **Imported ad profiles:** paste the interests an ad platform says it has inferred about you.
  For Google, that's My Ad Center, Manage privacy, "Categories used to show you ads".
  - Decoys avoid those interests and favour the rest.
  - Only labels the app recognises are kept, for up to 180 days. Labels about sensitive
    subjects are dropped.
  - An import's effect fades out after 45 days and ends at 90.
- **Measuring the effect:** import again later to see what changed.
  - Once a platform has two imports a day or more apart, the window compares the earliest kept
    import with the latest.
  - It shows categories that appeared or went away, how much stayed the same, and how many of
    your own interests are still listed.
  - Platforms also change on their own, so this is a sign of movement, not proof.

<details>
<summary>Screenshot of the profile window (empty)</summary>
<p align="center">
  <img src="docs/images/profile-empty.png" width="420" alt="The profile window, empty">
</p>
</details>

---

## Is it working?

- **Tray tooltip:** hover over the tray icon. It shows Running, Paused or Sleeping, the
  intensity, today's decoy count and when the last one went out.
- **Tray menu:** the top lines show today's count, how many were blocked or throttled, and the
  last decoy with its result.
- **Recent activity:** double-click the icon, or choose *Recent activity…*. It lists up to 500
  recent decoys with the time, query, site and result, plus the last error if there was one.

<p align="center">
  <img src="docs/images/activity.png" width="640" alt="The signal log of recent decoys">
  <br>
  <sub>Recent activity: decoys only, never your own browsing.</sub>
</p>

### What the status means

- **(browser)** means decoys run in hidden Edge (WebView2) profiles.
- **(HTTP only)** means the WebView2 runtime is missing, which is less effective (see
  [Install](#install)).
- **Taking a break** is normal: a few times a day the app goes quiet, usually for 20 minutes
  to 2 hours, like a person stepping away. The busiest times are lunch and evening, weekends
  start later, and some days are busier than others.
- **Sleeping** is normal outside active hours. Activity starts between 07:00 and 08:30 and stops
  between about 22:00 and 23:00. The times vary each day, so the pattern isn't
  machine-regular.
- **Blocked** means a search engine refused the request (a CAPTCHA or a 403).
- **Throttled** means a search engine pushed back or didn't respond.
- After a block or a throttle, the app backs off from that engine automatically: from 2
  minutes up to 6 hours, or longer if the site asks.

### Saved state

- **What's saved:** the personas and the last 30 days of decoy activity, in
  `%APPDATA%\harvest-this\state.db`.
- **Encryption:** it's encrypted with a key that only your Windows account can unlock (DPAPI).
- **Decoys only:** it never holds your own browsing.
- **To wipe it:** exit the app and delete the file, and `state.db.bad` if there is one.

### Does it change your ad profile?

That's a slower question. Decoys share your IP and look like your Edge, but they use their own
isolated profiles, never your real cookies. To measure it, use *Measuring the effect* under
[Your profile](#your-profile-optional).

---

## Develop

Development works from WSL/Linux or Windows with the .NET 10 SDK.

```bash
scripts/setup.sh        # install SDK locally if missing
scripts/check.sh        # build + test + format
scripts/publish-win.sh  # build HarvestThis.exe (win-x64)
```

The screenshots above come from a real run of a Debug build:
`HarvestThis.exe --capture <folder>`. Design: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
Contributor and agent guide: [CLAUDE.md](CLAUDE.md).

---

## License

[AGPL-3.0-or-later](LICENSE). Third-party attributions:
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
