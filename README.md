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
