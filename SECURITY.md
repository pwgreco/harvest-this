# Security policy

## Reporting a vulnerability

Please report security problems privately through GitHub:
**Security → Report a vulnerability** on this repository
([direct link](https://github.com/pwgreco/harvest-this/security/advisories/new)).
Please don't open a public issue for them.

Useful things to include: what an attacker could do, the steps to reproduce, and the
harvest-this version (from the release zip's name).

This is a one-person project, so replies can take a few days. You'll get an answer either
way, and credit in the advisory if you want it.

## Supported versions

Only the latest release gets fixes. harvest-this is alpha software.

## What counts

Anything that breaks the app's promises, for example:

- the user's real browsing, cookies or browser profile being read or exposed
- data in `state.db` (personas, imported ad profiles, self-report) leaking or readable by
  another Windows account
- decoy traffic escaping the safety filter, the rate limits or the isolated browser profiles
- the app sending anything other than decoy traffic (it has no telemetry)
- a tampered or unverifiable release

Content that slips past the safety lists (a decoy about a topic that should be blocked) can
be reported as a normal issue, unless it could put someone at risk.
