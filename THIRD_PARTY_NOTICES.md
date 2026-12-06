# Third-party notices

harvest-this is licensed under AGPL-3.0-or-later (see LICENSE). It is a Windows port of the
design of fauxx. Record every piece of code or data taken from another project below.

## Design reference

- **fauxx**: https://github.com/digital-grease/fauxx, AGPL-3.0. Architecture, module set,
  targeting engine and guardrails are modeled on it.

## Dependencies redistributed in release builds

- **Microsoft.Web.WebView2 SDK 1.0.4370.26** (NuGet `Microsoft.Web.WebView2`, including
  `WebView2Loader.dll` bundled in the exe). License text below. The WebView2 *runtime* is not
  redistributed: the app uses the copy installed on Windows, under Microsoft's own terms.

```
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors 
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

### State storage (M5c)

- **Microsoft.Data.Sqlite 11.0.0** (NuGet, with `Microsoft.Data.Sqlite.Core`): MIT, .NET Foundation.
- **System.Security.Cryptography.ProtectedData 11.0.0** (NuGet): MIT, .NET Foundation.

```
The MIT License (MIT)

Copyright (c) .NET Foundation and Contributors

All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

- **SQLitePCLRaw 3.0.5** (`SQLitePCLRaw.core`, `.provider.e_sqlite3`, `.config.e_sqlite3`,
  `.bundle_e_sqlite3`), by Eric Sink: Apache License 2.0. The full text is in
  `licenses/Apache-2.0.txt`, which ships in the release zip.
- **SQLite 3.53.4** (NuGet package `SQLite` 3.53.4, the native `e_sqlite3` library bundled in the exe): public
  domain, https://sqlite.org/copyright.html.

## Reused code and data

| What (path here) | Source (repo, path, commit) | License | Changes |
|---|---|---|---|
| English query banks (`src/HarvestThis.Core/Data/queries/*.txt`) | fauxx, `app/src/main/assets/query_banks/*.json`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | 25 of 32 categories (MEDICAL, LEGAL, POLITICS, RELATIONSHIPS_DATING, WELLNESS_ALTERNATIVE, MILITARY_DEFENSE and PARENTING dropped). Converted to one query per line, de-duplicated, "near me" queries dropped, and filtered through this repo's SafetyFilter lists. Used as a seed: `QueryShaper` reshapes lines before they go out. Imported by `scripts/import-fauxx-data.py`. |
| Harmful-query phrases and patterns (`Data/harmful_phrases.txt`, `Data/harmful_patterns.txt`) | fauxx, `app/src/main/assets/harmful_queries.json`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Class A and self-signal terms merged and normalized; regex patterns copied. |
| Persona templates (`Data/persona_templates.txt`) | fauxx, `app/src/main/assets/persona_templates.json`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Converted to a line format; interests in dropped categories removed; templates left with fewer than 2 interests, or whose archetype encodes a sensitive attribute or parenthood, skipped (64 of 89 kept). Archetype names are not shown to the user. |
| Category popularity shares (`Data/category_popularity.txt`) | fauxx, `app/src/main/assets/category_popularity.json`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9`; derived from H. S. Xavier, "The Web unpacked" (arXiv:2404.17095), https://github.com/cewebbr/web-unpacked (SimilarWeb visits, Aug–Oct 2023) | AGPL-3.0 (fauxx); upstream data repo GPL-3.0 | Shares for the dropped categories removed. |
| Crawl list (`Data/crawl_urls.txt`) | fauxx, `app/src/main/assets/crawl_urls.json`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | 1,769 of 2,573 entries kept: dropped categories, blocklisted and sensitive hosts (`Data/sensitive_hosts.txt`, `Data/sensitive_host_patterns.txt` (this repo's), any host containing "health") removed; converted to "CATEGORY url" lines. Hosts in `Data/news_hosts.txt` are left out too (six of their non-political section pages moved to this repo's `Data/news_pages.txt`, read-only). Curated sites flagged in the top-sites review are read-only (`Data/read_only_hosts.txt`, this repo's). fauxx's Tranco popularity weights are not used (Majestic ranks are, below), so no Tranco data is redistributed. |
| Top sites and site ranks (`Data/popular_sites.txt`, `Data/crawl_site_ranks.txt`) | Majestic Million, https://majestic.com/reports/majestic-million, downloaded 2026-12-06 | CC BY 3.0 | `scripts/build-popular-sites.py`: ranks 1–11,515 filtered to 7,641 domains (adult, gambling, government, sensitive, news and social or media-hosting sites removed, plus a manual review); ranks of crawl-list sites. Removal used StevenBlack's porn-only and gambling-only host lists (https://github.com/StevenBlack/hosts, MIT); nothing from those lists ships. |
| Site popularity weighting (`Core/Sources/SitePopularity.cs`) | fauxx, `app/src/main/java/com/fauxx/data/crawllist/SitePopularity.kt`, `SiteHabits.kt`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Re-implemented in C#: the rank^-0.7 power law with a rank cap of 100, the 30% per-site cap, and popularity-weighted favourites. Ranks from Majestic instead of Tranco. |
| Host blocklist (`Data/blocked_domains.txt`, `Data/blocked_host_patterns.txt`) | fauxx, `app/src/main/assets/blocklist.json`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Domains and host regexes copied into line files. |
| Result-click and same-site link rules (`Core/Execution/LinkPicker.cs`), per-persona habits and favourite sites (`Core/Targeting/PersonaHabits.cs`, `SiteVisitNoiseSource`) | fauxx, `SerpLinkSelector.kt`, `SameSiteLinks.kt`, `SearchHabits.kt`, `SiteBrowsing.kt`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Re-implemented in C# with our own ranges; the curated-site allow-list for result clicks, engine-redirect unwrapping, ad-flagging and trusted-click checks are this repo's. |
| DNS noise burst design and typical third-party hosts (`Core/Execution/PageDependencies.cs`, `DnsNoiseExecutor.cs`) | fauxx, `PageDependencies.kt`, `DnsNoiseModule.kt`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Re-implemented in C#; the 18-host typical list copied (reordered by load stage, with our own frequencies). Hosts are learned from Resource Timing entries instead of request interception; waves, dropout and merging are this repo's. |
| Demographic distance rules (`Data/distance_rules.txt`) and ad-platform label map (`Data/platform_category_map.txt`) | fauxx, `app/src/main/assets/demographic_distance_rules.json`, `platform_category_map.json`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Converted to line formats by `scripts/import-fauxx-data.py`. All 75 rules kept, including the 15 that use gender; excluded categories removed from rules; labels mapped to excluded categories kept as "-" (never targeted). |
| Targeting layers 1 and 2 (`Core/Targeting/SelfReport.cs`, `AdProfile.cs`) | fauxx, `SelfReportLayer.kt`, `DemographicDistanceMap.kt`, `AdversarialScraperLayer.kt`, `CategoryMapper.kt`, `MyAdCenterCategoryImporter.kt`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Re-implemented in C#. Gender is male or female only (no "prefer not to say": leave it unset); no free-text interests; sensitive labels map to nothing; imports have full effect for 45 days and fade out by 90 instead of lasting 7; softer weights, clamped. |
| Effect measurement drift (`Core/Targeting/ProfileEffect.cs`) | fauxx, `app/src/main/java/com/fauxx/targeting/layer2/ProfileDriftMetric.kt`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Re-implemented in C#: the Laplace-smoothed KL of the latest import from the earliest, per platform. Added: per-platform category changes, overlap, and how many self-reported interests each import lists. No control-account series. |
| App signals (`Core/Sources/AppStoreNoiseSource.cs`, first phrase per category in `Core/Data/app_keywords.txt`) | fauxx, `app/src/main/java/com/fauxx/engine/modules/AppSignalModule.kt`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Re-implemented in C# for the Microsoft Store website instead of Google Play. Sensitive categories dropped; seven original phrases added per category; home-page entry, refinements and an optional second search per session. |
| Targeting design: layer 0 weighting, persona rotation weights (1.79 / 0.345), 30–90 day lifetimes, refinement templates | fauxx, `CategoryPopularityLayer.kt`, `PersonaRotationLayer.kt`, `PersonaGenerator.kt`, `SearchRefinements.kt`, `55e4ebacf627b043dd1ac4348c6e4fbf37d2dec9` | AGPL-3.0 | Re-implemented in C# (`Core/Targeting/`, `SearchQueryNoiseSource`, `QueryBank`); no staggered per-channel adoption yet. fauxx's refinement templates are not used as-is: the keyword shaping, reformulation modifiers and reddit/youtube suffixes in `QueryShaper` are original to this repo. |
