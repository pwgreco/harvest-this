#!/usr/bin/env python3
"""Import fauxx's English query banks, category popularity, persona templates and harmful-query
lists into src/HarvestThis.Core/Data/. Usage: scripts/import-fauxx-data.py <fauxx checkout>

Categories that our guardrails exclude (health, legal, politics, dating, alternative wellness,
military/veterans) are skipped. Bank entries are pre-filtered with the same rules SafetyFilter
applies at runtime, so the shipped corpus is clean; SafetyFilter still re-checks every action.
Record the fauxx commit in THIRD_PARTY_NOTICES.md after running this.
"""
import json
import pathlib
import re
import sys
import unicodedata

EXCLUDED = {"MEDICAL", "LEGAL", "POLITICS", "RELATIONSHIPS_DATING", "WELLNESS_ALTERNATIVE", "MILITARY_DEFENSE",
            "PARENTING"}  # parenting plants new-baby and family-breakdown signals (guardrail 5)

# Persona archetypes that encode a sensitive attribute (religion, military/veteran status, dating,
# health, activism, ethnicity) or parenthood are dropped, whatever their interests.
ARCHETYPE_DENY = ["pastor", "spiritual", "military", "veteran", "defense", "dating", "dater", "bride",
                  "wellness", "activist", "debate", "parent", "mom", "dad", "middle_east", "kenyan",
                  "latin_american", "southeast_asian", "asian", "african", "hispanic", "church", "faith",
                  "political", "nurse", "caregiver", "widow", "expecting", "pregnan"]

root = pathlib.Path(__file__).resolve().parent.parent
data = root / "src" / "HarvestThis.Core" / "Data"
fauxx = pathlib.Path(sys.argv[1]) / "app" / "src" / "main" / "assets"
header = "# Ported from fauxx (https://github.com/digital-grease/fauxx), AGPL-3.0, by scripts/import-fauxx-data.py.\n"
deny = "# DENYLIST: a decoy that matches any line here is dropped and never sent. See README.md in this folder.\n"


def lines(name):
    out = []
    for line in (data / name).read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if line and not line.startswith("#"):
            out.append(line)
    return out


def normalize(text):
    text = unicodedata.normalize("NFKC", text)
    text = re.sub("[​-‏­⁠﻿]", "", text)
    return text.lower()


# 1. Harmful phrases and patterns (fauxx class A + self-signal), written first so filtering uses them.
harmful = json.loads((fauxx / "harmful_queries.json").read_text(encoding="utf-8"))
phrases = sorted({normalize(p) for p in harmful["class_a_terms"] + harmful["self_signal_terms"]})
(data / "harmful_phrases.txt").write_text(
    header + deny + "# Substring matched (normalized, case-insensitive) against every decoy query. fauxx class A and self-signal terms.\n"
    + "\n".join(phrases) + "\n", encoding="utf-8")
(data / "harmful_patterns.txt").write_text(
    header + deny + "# .NET regular expressions matched against every normalized decoy query.\n"
    + "\n".join(harmful["regex_patterns"]) + "\n", encoding="utf-8")

words = {w.lower() for w in lines("blocklist.txt")}
all_phrases = [normalize(p) for p in lines("harmful_phrases.txt") + lines("sensitive_phrases.txt")]
patterns = [re.compile(p) for p in lines("harmful_patterns.txt")]
splitter = re.compile(r"[ +/?&=\-_.,]+")


def allowed(query):
    n = normalize(query)
    if any(w in words for w in splitter.split(n) if w):
        return False
    joined = " ".join(w for w in splitter.split(n) if w)
    if any(p in joined or p in n for p in all_phrases):
        return False
    return not any(p.search(n) for p in patterns)


# 2. Query banks.
kept_categories = []
for bank in sorted((fauxx / "query_banks").glob("*.json")):
    category = bank.stem.upper()
    if category in EXCLUDED:
        continue
    queries = json.loads(bank.read_text(encoding="utf-8"))
    clean = []
    seen = set()
    for q in queries:
        q = " ".join(q.split())
        key = q.lower()
        if q and key not in seen and "near me" not in key and allowed(q):
            seen.add(key)
            clean.append(q)
    (data / "queries" / f"{bank.stem}.txt").write_text(
        header + f"# {category}: {len(clean)} of {len(queries)} entries kept after safety filtering. $YEAR$ = current year.\n"
        + "\n".join(clean) + "\n", encoding="utf-8")
    kept_categories.append(category)
    print(f"{category:20} {len(clean):4} / {len(queries)}")

# 2b. Domain blocklist (harmful, crisis-line and local/metadata hosts) and private-address patterns.
blocklist = json.loads((fauxx / "blocklist.json").read_text(encoding="utf-8"))
(data / "blocked_domains.txt").write_text(
    header + deny + "# Hosts never visited (exact or any subdomain). From fauxx's blocklist.json domains.\n"
    + "\n".join(sorted({d.lower() for d in blocklist["domains"]})) + "\n", encoding="utf-8")
(data / "blocked_host_patterns.txt").write_text(
    header + deny + "# .NET regular expressions on the host (private and reserved address ranges). From fauxx's blocklist.json patterns.\n"
    + "\n".join(blocklist.get("patterns", [])) + "\n", encoding="utf-8")
blocked_domains = ({d.lower() for d in blocklist["domains"]} | {d.lower() for d in lines("sensitive_hosts.txt")}
                   | {d.lower() for d in lines("news_hosts.txt")})  # news pages come from news_pages.txt, read-only
host_patterns = [re.compile(p) for p in blocklist.get("patterns", []) + lines("sensitive_host_patterns.txt")]

# 2c. Crawl list: pages for visits (cookie saturation), by category.
from urllib.parse import urlsplit, unquote
crawl = json.loads((fauxx / "crawl_urls.json").read_text(encoding="utf-8"))
crawl_rows = []
seen_urls = set()
for entry in crawl:
    category = entry.get("category", "")
    url = entry.get("url", "").strip()
    if category not in kept_categories or not url.startswith("https://") or url in seen_urls:
        continue
    parts = urlsplit(url)
    host = (parts.hostname or "").lower()
    if not host or any(host == d or host.endswith("." + d) for d in blocked_domains) or any(p.search(host) for p in host_patterns):
        continue
    if "health" in host or not allowed(host + " " + unquote(parts.path + ("?" + parts.query if parts.query else ""))):
        continue
    seen_urls.add(url)
    crawl_rows.append(f"{category} {url}")
(data / "crawl_urls.txt").write_text(
    header + f"# CATEGORY url. {len(crawl_rows)} of {len(crawl)} entries kept (excluded categories and blocked or sensitive URLs dropped).\n"
    + "\n".join(crawl_rows) + "\n", encoding="utf-8")
print(f"crawl urls: {len(crawl_rows)} of {len(crawl)}")

# 3. Category popularity (layer 0).
pop = json.loads((fauxx / "category_popularity.json").read_text(encoding="utf-8"))
rows = [f"{k} {v}" for k, v in sorted(pop["shares"].items()) if k in kept_categories]
(data / "category_popularity.txt").write_text(
    header + "# Category share of topical web visits. Source (via fauxx): " + pop["source"] + "\n"
    + "\n".join(rows) + "\n", encoding="utf-8")

# 4. Persona templates: archetype|age|profession|region|interests (excluded interests dropped).
templates = json.loads((fauxx / "persona_templates.json").read_text(encoding="utf-8"))
out = []
for t in templates:
    interests = [i for i in t["interests"] if i in kept_categories]
    if any(d in t["archetype"].lower() for d in ARCHETYPE_DENY):
        continue
    if len(interests) >= 2:
        out.append("|".join([t["archetype"], t["ageRange"], t["profession"], t["region"], ",".join(interests)]))
(data / "persona_templates.txt").write_text(
    header + "# archetype|age range|profession|region|interests. Interests in excluded categories are dropped, as are\n# archetypes that encode a sensitive attribute (see ARCHETYPE_DENY in the importer).\n"
    + "\n".join(out) + "\n", encoding="utf-8")
print(f"templates: {len(out)} of {len(templates)}")

# 5. Ad-platform label map (layer 2): "label|CATEGORY". Labels fauxx maps to a category we
# exclude are kept as "label|-", so the mapper recognises them and maps them to nothing.
cmap = json.loads((fauxx / "platform_category_map.json").read_text(encoding="utf-8"))
rows = [f"{label}|{cat if cat in kept_categories else '-'}" for label, cat in sorted(cmap.items(), key=lambda kv: kv[0].lower())]
(data / "platform_category_map.txt").write_text(
    header + "# Ad-platform interest label|CATEGORY (\"-\": a sensitive or excluded category, never targeted).\n"
    + "\n".join(rows) + "\n", encoding="utf-8")
print(f"platform labels: {len(rows)}")

# 6. Demographic distance rules (layer 1): "age|profession|region|gender|close|distant", empty = any.
# Excluded categories are dropped from every rule. Gender is the user's optional self-report (owner decision).
rules = json.loads((fauxx / "demographic_distance_rules.json").read_text(encoding="utf-8"))
rows = []
for r in rules:
    close = [c for c in r.get("close", []) if c in kept_categories]
    distant = [c for c in r.get("distant", []) if c in kept_categories]
    if not close and not distant:
        continue
    rows.append("|".join([r.get("ageRange") or "", r.get("profession") or "", r.get("region") or "", r.get("gender") or "", ",".join(close), ",".join(distant)]))
(data / "distance_rules.txt").write_text(
    header + "# age range|profession|region|gender|close categories|distant categories (empty field: any).\n"
    + "\n".join(rows) + "\n", encoding="utf-8")
print(f"distance rules: {len(rows)} of {len(rules)}")
