# Data

Word lists, site lists and query banks the app is built with. They are embedded in the
binary at build time; nothing here is downloaded at run time.

## Safety lists (denylists)

Some of these files contain disturbing phrases: weapons, self-harm, abuse, drugs and
similar. **They are denylists.** They exist so that harvest-this never sends a decoy
search or visit about those topics. Nothing in them is ever searched or visited.

Decoys come from curated query banks and site lists that don't contain such topics in the
first place. `SafetyFilter` (`src/HarvestThis.Core/Safety/SafetyFilter.cs`) is a backstop on
top: it checks every decoy action just before it goes out and drops any that matches a line
in these lists. The lists are specific and sometimes graphic because a filter can only
catch what it names, and a decoy about a dangerous or sensitive subject could hurt the
person running the app.

They are kept as plain text on purpose, so anyone can check what is blocked and suggest
additions.

| File | What it blocks | How it matches |
|---|---|---|
| `blocklist.txt` | Words that must never appear in a decoy query or URL, including dating, religion and politics terms | Whole words, case-insensitive |
| `harmful_phrases.txt` | Harmful topics: violence, weapons, self-harm, abuse, crime. From fauxx's safety list | Substring of the normalized query, host and URL path |
| `harmful_patterns.txt` | The same topics, as regular expressions. From fauxx | .NET regex on the normalized query, host and URL path |
| `sensitive_phrases.txt` | Topics that could plant a sensitive signal about the user: health, money trouble, legal trouble, immigration | Substring of the normalized query, host and URL path |
| `blocked_domains.txt` | Harmful sites, crisis lines, and local or cloud-metadata addresses. From fauxx | Exact host or any subdomain |
| `blocked_host_patterns.txt` | Private and reserved IP address ranges. From fauxx | .NET regex on the host |
| `sensitive_hosts.txt` | Sites whose visit alone plants a sensitive signal (health, money trouble, caregiving, legal) | Exact host or any subdomain |
| `sensitive_host_patterns.txt` | Sensitive sites not listed by name, such as government health and immigration sites | .NET regex on the host |

Before matching, text is NFKC-normalized and zero-width characters are removed, so
fullwidth or split-up spellings don't slip through.

Files marked "from fauxx" were imported from [fauxx](https://github.com/digital-grease/fauxx)
(AGPL-3.0) by `scripts/import-fauxx-data.py`; see `THIRD_PARTY_NOTICES.md`. Found a gap?
Open an issue or a pull request. Additions are welcome, and lines are never removed without
review.

## Other data

- `queries/`: search query banks per interest category (from fauxx, safety-filtered).
- `crawl_urls.txt`, `news_pages.txt`, `news_hosts.txt`, `read_only_hosts.txt`: sites decoy
  visits may open, and which of them are read-only (no link following).
- `popular_sites.txt`, `crawl_site_ranks.txt`: reviewed top sites that search result clicks
  may open, and site popularity for weighting visits.
- `persona_templates.txt`, `distance_rules.txt`, `category_popularity.txt`,
  `platform_category_map.txt`, `app_keywords.txt`: personas and targeting.
- `handle_prefixes.txt`, `handle_suffixes.txt`: words for persona display handles such as
  `NEON_KESTREL-7F`. They're display-only, and no word may read as a person's name.
