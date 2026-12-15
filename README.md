# PageRank-Crawler

Crawls a site the way Googlebot Smartphone fetches and renders it, then reports how Google is likely to interpret that crawl: which URLs are indexable, where PageRank actually flows, which keywords have a clear target page, and how that compares with Search Console.

The latest crawl is stored in Neo4j. Each run also writes an Excel report and a snapshot under `runs/` so later crawls can be compared.

## Prerequisites (Mac)

- [Docker Desktop](https://www.docker.com/products/docker-desktop/)
- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- [Google Chrome](https://www.google.com/chrome/) installed in `/Applications`, or set `CHROME_PATH`
- Optional, for Excel column auto-fit: `brew install mono-libgdiplus`

## Start Neo4j (Docker)

From the repo root:

```bash
docker compose up -d
```

This starts **Neo4j 4.4 Community** with **APOC** and **Graph Data Science (GDS)** plugins.

| Setting | Value |
|---------|-------|
| Browser | http://localhost:7474 |
| Bolt | `bolt://localhost:7687` |
| User | `neo4j` |
| Password | `P@ssw0rd1` |

Wait until healthy:

```bash
docker compose ps
```

Stop / reset:

```bash
docker compose down          # keep data
docker compose down -v       # wipe volumes
```

The report is still written if Neo4j is down. The graph is not.

## Run a crawl

1. Add keywords, one per line, to `PageRank-Crawler/keywords.txt`.
2. Start a crawl:

```bash
dotnet run --project PageRank-Crawler -- https://example.com
```

The crawler reads `robots.txt` as Googlebot, seeds URLs from any sitemaps listed there, fetches each URL's raw HTML and a rendered mobile DOM, and stops at the page, depth, and per-pattern limits in `PageRank-Crawler/appsettings.json`.

Outputs:

- `{host}.xlsx` in the working directory. The first sheet is **Issues**, ordered by PageRank and impressions.
- `runs/{host}/{timestamp}/snapshot.json` and a copy of the workbook. Screenshots of rendered pages go in `screens/` when `TakeScreenshots` is true.

Override settings with `appsettings.local.json` (gitignored) or environment variables such as `PAGERANK_Crawl__MaxPages` and `PAGERANK_Neo4j__Password`.

### What the crawl records

For every internal URL: status, redirect chain, canonical, robots and `noindex`, title, description, H1, word count, structured-data types, and whether the title, canonical, robots tag, or links differ between the raw HTML and the rendered DOM.

Links store anchor text, `nofollow` (including `sponsored` and `ugc`), the region they were found in (`main`, `nav`, `header`, `footer`, or `other`), and a region weight. External URLs are `:External` nodes, so they stay out of PageRank. `mailto:` and `tel:` links are ignored.

The default user agent is Googlebot Smartphone. A CDN that checks Googlebot's IP can block that agent. If a crawl comes back empty or forbidden, set `Crawl:UserAgent` to a normal mobile Chrome string, or allowlist the machine's IP.

### Other commands

```bash
dotnet run --project PageRank-Crawler -- gsc
dotnet run --project PageRank-Crawler -- diff
dotnet run --project PageRank-Crawler -- whatif edits.csv
```

`diff` compares the two newest snapshots for a host (`diff example.com`) or two `snapshot.json` paths. `whatif` reads a CSV and recomputes indexable PageRank without crawling again:

```csv
action,from,to
add,https://example.com/about,https://example.com/locations/dallas
remove,https://example.com/locations/dallas,https://example.com/locations/dallas?page=2
```

## Search Console

Share the property with a service account, then set:

```json
"Gsc": {
  "SiteUrl": "https://www.example.com/",
  "CredentialsPath": "/absolute/path/service-account.json",
  "InspectionLimit": 50,
  "LookbackDays": 28
}
```

`SiteUrl` is the property string from Search Console (`https://www.example.com/` or `sc-domain:example.com`). `gsc` pulls Search Analytics for the last 28 days (ending two days ago) and inspects the top pages by indexable PageRank, up to `InspectionLimit`. Inspection has a daily quota; the import stops if Google returns 429.

The workbook then adds **GSC Pages**, **GSC Queries**, and **Opportunities**: high PageRank with few impressions, queries sitting in positions 8-20, pages we consider indexable that Google has not indexed, canonicals Google disagrees with, queries missing from `keywords.txt`, and URLs Google already ranks that this crawl never reached.

### From a CSV export

Without API access, export the Performance report from Search Console (Export, then Download CSV), unzip it, and point `gsc` at the folder:

```bash
dotnet run --project PageRank-Crawler -- gsc --csv runs/gsc
```

It reads `Pages.csv`, `Queries.csv` and `Chart.csv`. An export has less in it than the API:

- Queries come without the page that ranked, so query rows have no URL.
- There is no URL inspection data, so the "not indexed" and "Google chose another canonical" checks are skipped.
- A domain property covers every host. Rows for hosts outside the crawl are left out, and the Summary sheet lists them with their clicks.

## How to read the report

**Summary** is the first sheet: page counts, the Search Console period and totals, and each issue type with its row count, what it means and what to do.

**Issues** is the list to work from. Rules added across the crawl:

- Blocked by robots.txt but linked, `noindex` pages that are linked, 4xx/5xx pages that are linked, redirect chains and loops, canonicals that point elsewhere.
- Titles, descriptions, or links that only appear after JavaScript runs. Missing or duplicate titles, H1s, and descriptions.
- Orphan sitemap URLs, URL patterns that explode (the filter-combination crawl trap), and near-duplicate body text.
- Keyword cannibalization, keywords with no title/H1/URL target, and title keywords whose best page is below the median indexable PageRank.
- Missing structured data. Add expectations in config, matched as regular expressions:

```json
"StructuredDataExpectations": [
  { "UrlPattern": "/locations/", "RequiredTypes": ["LocalBusiness"] }
]
```

**Link Suggestions** lists indexable pages that mention a keyword in the body and do not link to the strongest page for that keyword.

### How a keyword is matched

A keyword counts when all of its words are present, not only as an exact phrase. This follows how a search engine reads a page:

- Case and punctuation are ignored: `Book Shop - Dublin, OH` holds `book shop dublin oh`.
- Small words (a, an, and, at, by, for, in, of, on, or, the, to, with) are ignored, on the page and in the keyword. A small word at the end of a keyword is kept, because there it is usually a state: `book shop richmond in`.
- Word order is ignored: `Dublin Book Shop` holds `book shop dublin`.
- Singular and plural are one word: `book shops` and `book shop`.
- A US state name and its code are one word: `ohio` and `oh`. Maine is the exception, because its code would make `near me` match pages about Maine.
- A keyword written as one word matches the two words on the page: `bookshop` and `book shop`. The reverse is not matched.

In a title, H1, heading, meta description, image alt text, URL or link text, the words can stand anywhere in that one text. Two headings do not add up to one keyword. In body text the words must stand close together, with at most three other words among them, and each such place counts once.

What this does not do: synonyms (`bookstore` for `book shop`), misspellings, and the way Google answers `near me` from where the searcher is.

**Page Stats** includes both scores. `PageRank` is the unweighted graph of every internal page. `IndexablePageRank` keeps only indexable pages, follows redirects and canonicals to their target, drops `nofollow` edges, and weights the rest by where the link sits on the page.

## Neo4j

Uses Neo4j **4.4** (ARM-friendly on Apple Silicon) with Bolt via Neo4jClient. APOC and GDS are installed by Docker. A crawl replaces the graph. `TARGETS` replaced the old `KEYUSED` relationship.

### Example queries

Pages and the keywords they target:

```cypher
MATCH (p:Page)-[t:TARGETS]->(k:Keyword)
RETURN p.Url, k.Keyword, t.Score, t.TitleHits, t.H1Hits, t.BodyCount
ORDER BY t.Score DESC
LIMIT 50
```

Indexable PageRank:

```cypher
MATCH (p:Page)
WHERE p.Indexable = true
RETURN p.Url, p.PageRank, p.IndexablePageRank, p.ClickDepth
ORDER BY p.IndexablePageRank DESC
```

Queries Google is showing, from a `gsc` import:

```cypher
MATCH (q:Query)-[r:RANKS]->(p:Page)
RETURN q.Text, p.Url, r.Impressions, r.Position
ORDER BY r.Impressions DESC
LIMIT 50
```

GDS still writes `PageRank` on `Page` nodes, `IndexablePageRank` from the indexable weighted projection, and `Community` from Louvain when that procedure is available. The Excel scores are what the report uses; if GDS succeeds they are read back onto the snapshot before the workbook is written.

## Tests

```bash
dotnet test PageRank-Crawler.Tests
```

The end-to-end test crawls a local fixture site that includes a redirect chain, a canonical, a `noindex` page, a robots.txt block, a sitemap orphan, and a link that exists only after JavaScript runs.
