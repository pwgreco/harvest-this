#!/usr/bin/env python3
"""Build src/HarvestThis.Core/Data/popular_sites.txt: the top sites on the web, most popular
first, minus anything sensitive. Usage: scripts/build-popular-sites.py <work dir> [max rank]

The ranking is the Majestic Million (CC BY 3.0, https://majestic.com/reports/majestic-million).
Adult and gambling sites are removed with StevenBlack's porn-only and gambling-only host lists
(MIT, https://github.com/StevenBlack/hosts); only the removals are used, nothing from those
lists ships. Then the same host checks the app applies at runtime (blocked and sensitive hosts,
sensitive host patterns, blocklisted words), and a few rules of our own: no government or
military sites, no URL shorteners, no hosts whose name suggests adult, health, money-risk,
political, religious, military or dating content, and no news sites except the mainstream ones
in news_hosts.txt (read-only there: decoys open the page and follow no links). The result was
then reviewed by hand: sensitive finds went into sensitive_hosts.txt (blocked everywhere), and
news and infrastructure into scripts/popular-sites-excluded.txt, so a rerun stays clean. SafetyFilter still re-checks every page the app opens.

It also writes crawl_site_ranks.txt: the Majestic rank of each crawl-list site (from the whole
million), for popularity weighting. Downloads go to <work dir>; record the download date in
THIRD_PARTY_NOTICES.md after running this.
"""
import csv
import datetime
import pathlib
import re
import sys
import urllib.request

root = pathlib.Path(__file__).resolve().parent.parent
data = root / "src" / "HarvestThis.Core" / "Data"
work = pathlib.Path(sys.argv[1])
# Sites ranked up to here were reviewed by hand (2026-12-06). Raising it adds unreviewed sites:
# review the new ones before shipping, and put what the review finds in sensitive_hosts.txt or
# popular-sites-excluded.txt.
max_rank = int(sys.argv[2]) if len(sys.argv) > 2 else 11_515
work.mkdir(parents=True, exist_ok=True)

SOURCES = {
    "majestic_million.csv": "https://downloads.majestic.com/majestic_million.csv",
    "porn-only.hosts": "https://raw.githubusercontent.com/StevenBlack/hosts/master/alternates/porn-only/hosts",
    "gambling-only.hosts": "https://raw.githubusercontent.com/StevenBlack/hosts/master/alternates/gambling-only/hosts",
}
for name, url in SOURCES.items():
    if not (work / name).exists():
        print(f"downloading {url}")
        urllib.request.urlretrieve(url, work / name)


def lines(name):
    out = []
    for line in (data / name).read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if line and not line.startswith("#"):
            out.append(line)
    return out


def hosts_file(name):
    out = set()
    for line in (work / name).read_text(encoding="utf-8", errors="replace").splitlines():
        parts = line.split("#", 1)[0].split()
        if len(parts) >= 2 and parts[0] in ("0.0.0.0", "127.0.0.1"):
            out.add(parts[1].lower().removeprefix("www."))
    return out


def on_list(host, domains):
    labels = host.split(".")
    return any(".".join(labels[i:]) in domains for i in range(len(labels) - 1))


denied = hosts_file("porn-only.hosts") | hosts_file("gambling-only.hosts")
news = {d.lower() for d in lines("news_hosts.txt")}
excluded = {line.strip().lower() for line in (root / "scripts" / "popular-sites-excluded.txt").read_text(encoding="utf-8").splitlines()
            if line.strip() and not line.startswith("#")}
blocked = {d.lower() for d in lines("blocked_domains.txt") + lines("sensitive_hosts.txt")}
patterns = [re.compile(p) for p in lines("blocked_host_patterns.txt") + lines("sensitive_host_patterns.txt")]
words = {w.lower() for w in lines("blocklist.txt")}
phrases = [p.lower().replace(" ", "") for p in lines("harmful_phrases.txt") + lines("sensitive_phrases.txt") if len(p) >= 5]
ADULT = re.compile(r"porn|xxx|hentai|xvideo|xhamster|onlyfans|camgirl|escort|nude|naked|fetish|milf|erotic|"
                   r"redtube|youporn|chaturbate|stripchat|livejasmin|bongacams|spankbang|brazzers|(^|[.-])sex|sex([.-]|$)")
GOVERNMENT = re.compile(r"(^|\.)(gov|mil)(\.[a-z]{2})?$|(^|\.)gov\.|(^|\.)gouv\.|(^|\.)gob\.|(^|\.)go\.(jp|kr|th|id|ke|tz|ug)$")
# Removal only, so false positives just cost a site: "bet" also drops betanews.com.
SENSITIVE_WORDS = re.compile(
    r"health|medic|medscape|clinic|pharma|drug|goodrx|cancer|diabet|nurs(e|ing)|hospital|wellness|"
    r"crypto|coin|bitcoin|btc|binance|bybit|blockchain|forex|trading|invest|"
    r"bet|casino|slot|spin|lotto|lotter|bingo|poker|jackpot|"
    r"politic|gop|democrat|republic|liberal|conservativ|patriot|trump|biden|election|vote|"
    r"church|bible|christ|catholic|vatican|islam|muslim|quran|jewish|torah|jesus|mormon|lds|faith|pray|gospel|"
    r"baptist|hindu|buddh|sikh|(^|[.-])god([.-]|$)|"
    r"military|army|navy|defen[cs]e|veteran|"
    r"dating|singles|tinder|bumble|okcupid|cupid|eharmony|hookup|affair|grindr")
NEWS_WORDS = re.compile(r"news|times|post|herald|tribune|daily|gazette|journal|telegraph|press|chronicle|"
                        r"observer|guardian|independent|mail|courier|sentinel|examiner|standard|bulletin|report")
SHORTENERS = {"bit.ly", "t.co", "goo.gl", "tinyurl.com", "ow.ly", "is.gd", "buff.ly", "rebrand.ly", "cutt.ly",
              "shorturl.at", "tiny.cc", "lnkd.in", "fb.me", "youtu.be", "amzn.to", "dlvr.it", "trib.al"}

kept, dropped, seen = [], {}, set()
with open(work / "majestic_million.csv", newline="", encoding="utf-8") as f:
    for row in csv.DictReader(f):
        if int(row["GlobalRank"]) > max_rank:
            break
        host = row["Domain"].strip().lower().removeprefix("www.")
        tokens = [t for t in re.split(r"[.-]", host) if t]
        reason = ("adult or gambling list" if on_list(host, denied)
                  else "blocked or sensitive host" if on_list(host, blocked)
                  else "host pattern" if any(p.search(host) for p in patterns)
                  else "adult word" if ADULT.search(host)
                  else "government" if GOVERNMENT.search(host)
                  else "shortener" if host in SHORTENERS
                  else "excluded in review" if host in excluded
                  else None if on_list(host, news)
                  else "sensitive word" if SENSITIVE_WORDS.search(host)
                  else "news" if NEWS_WORDS.search(host)
                  else "blocklisted word" if any(t in words for t in tokens)
                  else "sensitive phrase" if any(p in host.replace("-", "") for p in phrases)
                  else None)
        if reason:
            dropped[reason] = dropped.get(reason, 0) + 1
        elif host not in seen:  # www.x.com and x.com are one site
            seen.add(host)
            kept.append(host)

today = datetime.date.today().isoformat()
(data / "popular_sites.txt").write_text(
    f"# Top sites by the Majestic Million (CC BY 3.0, https://majestic.com/reports/majestic-million), downloaded {today},\n"
    f"# ranks 1 to {max_rank}, most popular first, by scripts/build-popular-sites.py. {len(kept)} kept; adult, gambling, government and\n"
    "# sensitive sites removed. Only an allow-list and a popularity ranking: SafetyFilter still checks every page.\n"
    + "\n".join(kept) + "\n", encoding="utf-8")
print(f"kept {len(kept)}; dropped {dropped}")

# Ranks of the crawl list's sites, from the whole million (they're curated, so no filtering).
crawl_sites = set()
for line in lines("crawl_urls.txt") + lines("news_pages.txt"):
    host = line.split(" ", 1)[1].split("/")[2].lower().removeprefix("www.")
    crawl_sites.add(host)
ranks = {}
with open(work / "majestic_million.csv", newline="", encoding="utf-8") as f:
    for row in csv.DictReader(f):
        domain = row["Domain"].strip().lower().removeprefix("www.")
        if domain not in ranks:
            ranks[domain] = int(row["GlobalRank"])
rows = []
for site in sorted(crawl_sites):
    labels = site.split(".")
    match = next((".".join(labels[i:]) for i in range(len(labels) - 1) if ".".join(labels[i:]) in ranks), None)
    if match:
        rows.append(f"{match} {ranks[match]}")
rows = sorted(set(rows))
(data / "crawl_site_ranks.txt").write_text(
    f"# Majestic Million rank (CC BY 3.0, https://majestic.com/reports/majestic-million, downloaded {today}) of each\n"
    "# crawl-list site that has one, by scripts/build-popular-sites.py: \"domain rank\". Sites without a rank count as unranked.\n"
    + "\n".join(rows) + "\n", encoding="utf-8")
print(f"crawl site ranks: {len(rows)} of {len(crawl_sites)} sites")
