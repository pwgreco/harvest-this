# harvest-this

A Windows tray app that poisons the behavioral profiles tech companies build about you. It
generates plausible decoy activity (searches, page views, tracker cookies, DNS lookups) behind
rotating synthetic personas. It's a Windows take on the design of
[fauxx](https://github.com/digital-grease/fauxx) for Android.

> Status: early scaffold (M0). Only search-query noise over plain HTTP is in place. See
> [docs/ROADMAP.md](docs/ROADMAP.md).

## What it won't do

It never clicks ads, never logs in, never touches your real browser profile, and never
sends telemetry. It rate-limits itself so no site gets hammered. All decoy content comes
from curated lists, filtered against harmful and sensitive topics.

## Settings

Right-click the tray icon and choose **Settings…** to set intensity, active hours, which
modules run, and whether to start with Windows. Settings are saved to
`%APPDATA%\harvest-this\settings.json`. The Intensity menu and Pause/Resume save
automatically too.

## Is it working?

- **Tray tooltip:** hover over the shield icon. It shows Running, Paused or Sleeping, the
  intensity, today's decoy count and when the last one went out.
- **Right-click menu:** the top lines show today's count, plus how many were blocked or
  throttled, and the last decoy query with its result.
- **Recent activity:** double-click the icon, or choose *Recent activity…*. It lists the
  most recent decoys sent (up to 500) with the time, query, site and result, plus the last
  error if there was one.
  It shows decoys only (never your own browsing), and it's kept in memory, so it's cleared
  when the app exits.
- **Sleeping** is normal outside active hours. Activity starts between 07:00 and 08:30
  and stops between about 22:00 and 23:00, varying each day so the pattern isn't
  machine-regular.
- **Blocked** means a search engine refused the request (a CAPTCHA or 403). **Throttled**
  means it pushed back or didn't respond. Either way the app backs off from that engine
  automatically: from 2 minutes up to 6 hours, or longer if the site asks.

Whether the noise actually changes your ad profile is a slower question. Plain HTTP decoys
share your IP but not your browser cookies. Profile-level effects start with the WebView2
personas (M4 and M5), and M8 adds a before/after comparison of your exported ad profiles.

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
