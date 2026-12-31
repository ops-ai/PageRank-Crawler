# PageRank-Crawler

[Getting Started](#prerequisites-mac) · [**Calculations**](docs/calculations.md) · [Graph Analysis](docs/topic-clusters.md) · [Search Console](#search-console)

PageRank-Crawler fetches raw HTML and renders pages in mobile Chrome using a Googlebot Smartphone user agent by default. It estimates indexability, models internal PageRank, identifies keyword targets and compares them with Search Console observations.

Each run writes a local snapshot and Excel report under `runs/`. **Neo4j storage is opt-in.** Set `PAGERANK_Neo4j__Enabled=true` to [retain graph history](#neo4j). Existing database contents stay in place.

For a separate, opt-in [mobile organic competitor comparison](docs/organic.md), preview a search plan offline with `dotnet run --project PageRank-Crawler -- serp plan docs/serp.example.json`. Collection requires an explicit budget and a SerpApi key.

## Prerequisites (Mac)

- Optional for Neo4j, [Docker Desktop](https://www.docker.com/products/docker-desktop/)
- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- [Google Chrome](https://www.google.com/chrome/) installed in `/Applications`, or set `CHROME_PATH`
- Optional, for Excel column auto-fit: `brew install mono-libgdiplus`

## Optional Neo4j setup (Docker)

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
| Password | `password` |

Wait until healthy:

```bash
docker compose ps
```

Use `docker compose down` to stop the service and keep its volumes. With storage disabled, crawl and Search Console commands skip the connection entirely. If the database is unavailable the crawler keeps local scores and still writes the report.

## Run a crawl

1. Add keywords, one per line, to `PageRank-Crawler/keywords.txt`.
2. Start a crawl:

```bash
dotnet run --project PageRank-Crawler -- https://example.com
```

The crawler reads `robots.txt` as Googlebot, seeds URLs from any sitemaps listed there, fetches each URL's raw HTML and a rendered mobile DOM, and stops at the page, depth, and per-pattern limits in `PageRank-Crawler/appsettings.json`. Chrome restarts after `ChromeRestartAfterPages` rendered pages, and after `ChromeRestartAfterHungRenders` consecutive hung render failures. Set either value to `0` to disable that restart trigger.

Outputs:

- `{host}.xlsx` in the working directory. Open **Fix First** for ranked repairs and **Needs Review** for decisions that need confirmation.
- `runs/{host}/{timestamp}/snapshot.json` and a copy of the workbook. Screenshots of rendered pages go in `screens/` when `TakeScreenshots` is true.
- Large crawls also write full page evidence under `runs/{host}/{timestamp}/pages/`. `snapshot.json` stays the input for `gsc`, `report`, and `diff`; those commands reload `Document` and `Study` from the sidecar files when needed. Older snapshots without a `pages/` directory still load.

Override settings with `appsettings.local.json` (gitignored) or environment variables such as `PAGERANK_Crawl__MaxPages` and `PAGERANK_Neo4j__Password`.

### Docker

Build and run the crawler in a container so Chrome stays off the host desktop:

```bash
docker compose --profile crawl build crawler
docker compose --profile crawl run --rm crawler crawl https://example.com --keywords /data/keywords.txt --profile full
```

The image includes Chrome for Testing and writes output under the mounted `docker-out/` directory, including `docker-out/runs/`. Large crawls write page sidecars in `runs/{host}/{timestamp}/pages/` so the process does not keep every document payload in RAM. The container starts as root only long enough to make that mount writable, then drops to UID 10001 before Chrome and the crawler run. Compose caps the crawler at 8 CPUs and 6 GB of memory. Put a keyword file at `docker-out/keywords.txt`, or pass another `--keywords` path that exists in the container. Override limits with `PAGERANK_Crawl__MaxPages` and the other `PAGERANK_Crawl__*` variables.

### Optional Cloudflare Access

Anonymous crawling remains the default. For a protected site, supply these environment variables to the **built crawler process** from your existing secret manager or login session. Never put credentials in URLs, command arguments, project settings or logs.

| Variable | Purpose |
| --- | --- |
| `PAGERANK_CF_ACCESS_ORIGIN` | Exact HTTPS origin matching the start URL, including a non-default port if used. No path, query or fragment. |
| `PAGERANK_CF_ACCESS_TOKEN` | Short-lived Access application token from an authorized login. |
| `PAGERANK_CF_ACCESS_CLIENT_ID` and `PAGERANK_CF_ACCESS_CLIENT_SECRET` | Alternative service token pair for an existing Service Auth policy. |

Use exactly one credential type. For an interactive [Cloudflare Access login](https://developers.cloudflare.com/cloudflare-one/access-controls/authenticate-agents/), build first, disable shell tracing and capture the login result without printing it. This example requires `cloudflared` and a Bash shell.

```bash
dotnet build PageRank-Crawler -c Release
(
  set +x
  origin=https://staging.example.com
  token=$(cloudflared access login --no-verbose "$origin") || exit 1
  test -n "$token" || exit 1
  PAGERANK_Neo4j__Enabled=false PAGERANK_Neo4j__Environment=preview \
  PAGERANK_CF_ACCESS_ORIGIN="$origin" PAGERANK_CF_ACCESS_TOKEN="$token" \
    dotnet PageRank-Crawler/bin/Release/net11.0/PageRank-Crawler.dll crawl "$origin/" --keywords PageRank-Crawler/keywords.txt
)
```

This example explicitly disables Neo4j. Enable it only if the database is authorized to retain the protected content.

The crawler consumes these variables before launching Chrome. It adds Access headers only to matching requests, including robots, sitemaps, raw pages and browser assets. Protected crawls block cookies in HTTP and a temporary Chrome profile, which can change cookie-dependent content. Redirect hops are checked individually. A protected-origin 401, 403 or Access login redirect stops publication. Keep reports and screenshots private. Authenticated results describe protected content and cannot establish public Googlebot access.

### What the crawl records

For every internal URL: status, redirect chain, canonical, robots and `noindex`, title, description, H1, word count, structured-data types, and whether the title, canonical, robots tag, or links differ between the raw HTML and the rendered DOM.

Links store anchor text, `nofollow` (including `sponsored` and `ugc`), the region they were found in (`main`, `nav`, `header`, `footer`, or `other`), and a region weight. External URLs are `:External` nodes, so they stay out of PageRank. `mailto:` and `tel:` links are ignored.

The default user agent is Googlebot Smartphone. A CDN that checks Googlebot's IP can block that agent. If a crawl comes back empty or forbidden, set `Crawl:UserAgent` to a normal mobile Chrome string, or allowlist the machine's IP.

### Other commands

```bash
dotnet run --project PageRank-Crawler -- gsc
dotnet run --project PageRank-Crawler -- report runs/example.com/20260101-120000/snapshot.json replay.xlsx
dotnet run --project PageRank-Crawler -- diff
dotnet run --project PageRank-Crawler -- whatif edits.csv
```

Use `report <snapshot.json> <output.xlsx> [--locations off|cities|neighborhoods] [--neighborhoods <file>]` to rebuild a workbook offline from a specific capture, including an older snapshot. Relative paths start in the current directory. Choose a separate `.xlsx` file. The command reopens the staged workbook to validate it before replacing any existing report. It leaves the snapshot untouched, skips the browser and Neo4j, and uses saved data and any local overrides. Only an explicit `--refresh-geography` permits a map download during replay.

A crawl saves the snapshot before publishing two matching workbooks. A Search Console refresh updates that same run, including its saved snapshot. A late older crawl updates its own archive only. Replay writes one workbook and uses earlier same-host snapshots from the capture's runs tree when available. Edits made inside Excel are lost on regeneration. Keep manual choices in the neighborhood JSON and save any annotated workbook separately.

If publication fails after the snapshot is saved, close the locked workbook or correct the reported input error. Rebuild the archived copy first. For the newest run only, also rebuild the current copy from the same snapshot and inventory. Run these commands from the original working directory, substituting the saved run, host and file paths. Use `--locations neighborhoods` to replay automatic discovery with saved points.

```bash
dotnet run --project PageRank-Crawler -- report runs/example.com/20260101-120000/snapshot.json runs/example.com/20260101-120000/example.com.xlsx --neighborhoods neighborhoods.json
dotnet run --project PageRank-Crawler -- report runs/example.com/20260101-120000/snapshot.json example.com.xlsx --neighborhoods neighborhoods.json
```

If another run has become current, replay that newer snapshot for the current workbook. Keep historical reviews under separate names.

`diff` compares the two newest snapshots for a host (`diff example.com`) or two `snapshot.json` paths. `whatif` reads a CSV and recomputes indexable PageRank without crawling again:

```csv
action,from,to
add,https://example.com/about,https://example.com/locations/dallas
remove,https://example.com/locations/dallas,https://example.com/locations/dallas?page=2
```

### Choose the workbook analysis profile

Append `--profile quick`, `--profile standard` or `--profile full` to `crawl <url>`, the bare URL shortcut, `gsc` (including `--csv`) or `report`. The flag overrides `PAGERANK_Crawl__AnalysisProfile` and the `Crawl` setting in `appsettings.local.json`, for example `{"Crawl":{"AnalysisProfile":"standard"}}`. Profile names are case insensitive. An unknown selection stops the command before crawling, importing or writing a report.

| Profile | Workbook scope |
| --- | --- |
| `quick` | Crawl Summary, Page Stats and raw Issue Detail. Check fetch and indexing problems, saved graph scores and available page clicks and impressions. Skips finding review and history, topic analysis, planning, recommendations, simulations and detailed evidence tabs. Verify raw issue coverage before prioritizing work. |
| `standard` | Normal audit with ranked findings, history, PageRank, topic diagnostics, supporting evidence and any requested planning. Skips candidate generation and simulations for Link Opportunities and Authority Simulation. |
| `full` (default) | Includes Link Opportunities and Authority Simulation for reviewing proposed link edits and exporting accepted changes with `whatif`. |

Use Crawl Summary to check which analysis ran. To compare the same saved crawl offline, write separate reports.

```sh
dotnet run --project PageRank-Crawler -- report runs/example.com/20260101-120000/snapshot.json triage.xlsx --profile quick
dotnet run --project PageRank-Crawler -- report runs/example.com/20260101-120000/snapshot.json audit.xlsx --profile full
```

Profiles control workbook cost. They leave crawling, snapshot capture, scoring, graph storage and Search Console import behavior unchanged. A quick crawl or import keeps the evidence for later replay. Each command chooses its own profile. Supply the search plan and baseline again on replay if needed.

All profiles validate supplied report inputs and protect them from output collisions. Quick skips planning sheets even when optional inputs are present. Neighborhood discovery and explicit geography refreshes can still download data. Use `--locations off` without neighborhood options to skip geography.

### Choose location planning at runtime

Append `--locations` to `crawl <url>`, the bare URL shortcut, `gsc` (including CSV imports) or `report`. The choice applies to that invocation. Use the same flag when refreshing a workbook, or set `Crawl:LocationMode` in appsettings.local.json or `PAGERANK_Crawl__LocationMode` in the environment. A command-line choice takes precedence. Crawl Summary records the mode.

| Mode | Workbook behavior |
| --- | --- |
| `off` | Omits location planning sheets and skips the neighborhood input file. SEO findings, PageRank, saved visibility evidence and closure checks for broken links are retained. |
| `cities` | Cities and City Locations group all eligible physical branches by structured locality, region and country code. The planner checks existing directory links and flags gaps for review. No landmark, coordinates, distance limit or three-store cap is needed. Inspect Store Coverage for excluded addresses and ambiguous records. |
| `neighborhoods` | Discover named neighborhoods near eligible locations. Check Neighborhoods, Nearby Stores and optional Neighborhood Queries for recommended links and evidence. No geographic file is required. |

```sh
dotnet run --project PageRank-Crawler -- crawl https://example.com --locations neighborhoods --keywords keywords.txt
dotnet run --project PageRank-Crawler -- gsc --csv export --locations neighborhoods
dotnet run --project PageRank-Crawler -- report snapshot.json local.xlsx --locations neighborhoods --discovery-radius 4 --locations-per-area 2
dotnet run --project PageRank-Crawler -- crawl https://example.com --locations cities
dotnet run --project PageRank-Crawler -- gsc --csv export --locations cities
dotnet run --project PageRank-Crawler -- report snapshot.json general.xlsx --locations off
dotnet run --project PageRank-Crawler -- report snapshot.json local.xlsx --locations neighborhoods --neighborhoods neighborhoods.json
```

Without a mode or inventory, CLI location planning is off. Setting `Crawl:NeighborhoodFile` with no mode preserves neighborhood reporting. The existing `--neighborhoods <file>` option also selects neighborhood mode and overrides both defaults. Do not combine it with `--locations cities` or `--locations off`. City and off modes ignore the configured neighborhood file, including its optional store records. Owner and visibility evidence already in the capture is still available.

### Store coverage and neighborhood inputs

On a crawl or a GSC refresh without saved points, neighborhood mode downloads [Overture Maps division points](https://docs.overturemaps.org/guides/divisions/) once. The December 2026 release is about 586 MB. The cache is under the user's local application data folder in `PageRank-Crawler/geography`. Set `Crawl:GeographyCache` to change it. The crawler checks for a new release after seven days when it needs map data. It keeps prior releases. `--refresh-geography` requests a new check, including during report replay. Cached data can be reused if the network is unavailable. Check Crawl Summary for coverage, release date and omissions. See [Overture attribution](https://docs.overturemaps.org/attribution/#divisions).

DuckDB filters the local file. Coordinates and keyword inputs stay local. Discovery uses neighborhood and microhood points with a clear locality, region and country. Distances are straight-line miles from these reference points. They do not establish boundaries, travel times or driving access. `--discovery-radius` sets the maximum in miles (default 5, greater than zero through 100). `--locations-per-area` selects up to that many distinct eligible sites (default 3, range 1–100). The search begins within two miles or the configured maximum if smaller. Missing coordinates and ineligible stores remain in Store Coverage.

New snapshots retain the complete keyword list, map points, radius, destination count and applied overrides. Offline replay reuses them. Use `--refresh-geography` to discover points for an older capture or expand its range. Supply `--keywords <file>` to replace the local analysis input or provide it for older captures. Replay does not rescan pages for new keyword hits. Run a fresh crawl to update page evidence.

**Optional overrides.** Set `Crawl:NeighborhoodFile` or pass `--neighborhoods neighborhoods.json`. Overrides supplement discovery. A new override file replaces the saved selection. Use `{"version":1}` to clear previous customizations. A malformed explicit file stops export before the report is replaced.

```json
{
  "version": 1,
  "areas": [
    {"id":"oh-cmh-short-north","city":"Columbus","region":"OH","country":"US","name":"Short North","latitude":39.9753832,"longitude":-83.004769,"source":"https://shortnorth.org/locations/goodale-park-2/","asOf":"2026-12-16"}
  ],
  "selected": ["oh-cmh-short-north"],
  "excluded": [],
  "manual": [],
  "stores": [],
  "localEvidence": []
}
```

- Supply named points in decimal degrees with a source and ISO date per area. Use a dated city inventory or a validated, attributed extract such as [GeoNames populated-place sections](https://www.geonames.org/US/statistics.html). Confirm each city association independently of store distance. Use landmarks as reference points. They do not define neighborhood boundaries.
- Add area IDs to `selected` or supply new points in `manual` using the same fields. Stable IDs must agree on country, region, city and name. Case and whitespace variations of this key merge across sources. Distinct markets stay separate. Put an unwanted area ID from the report in `excluded`. Local points take precedence over map points. Conflicting coordinates within a source are flagged.
- Each optional `stores` entry requires unique `locationId` and `url`, plus `brandId`, `address`, boolean `active`, `observedAt` (ISO timestamp with UTC offset) and `source`. Use the same stable store IDs as the captured owner and visibility records.
- Each optional `localEvidence` entry requires a known `areaId`, `source`, `asOf` (ISO date), `difference` (a verified useful local detail) and proposed `parentUrl`. Supply one record per area. Store and parent URLs must be normalized absolute HTTP(S) URLs on the snapshot host without credentials, sensitive parameters or fragments.

**Store Coverage** uses the snapshot's owner, location, address and locationGeo study records, the optional store inventory and dated visibility check 2. It joins by store ID or canonical URL, counts a physical site once and lists excluded pages separately. Without independent inventory, crawl-only coverage can miss stores. The publisher business name is the fallback brand label. A candidate needs an internal, indexable, self-canonical HTTP 200 page. Neighborhood mode also requires one valid coordinate pair. Review missing pages, directories, conflicts, inactive sites, closures and coming-soon headings before publication. Eligibility alone cannot confirm operating status.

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

`SiteUrl` is the property string from Search Console (`https://www.example.com/` or `sc-domain:example.com`). `gsc` requests two adjacent windows of finalized web data, each 28 days by default. It uses the most recent final property date in the last week, with a flagged fallback ending three days ago in Pacific time. It inspects the top pages by indexable PageRank, up to `InspectionLimit`. Inspection stops if Google returns 429.

The workbook adds **GSC Pages**, **GSC Queries** and **Opportunities**. By default, striking-distance queries have at least 20 impressions and an average position greater than 1 and at most 20. Other checks cover high PageRank with few impressions, indexing and canonical disagreements, missing keywords and search URLs the crawl missed.

### From a CSV export

Without API access, export the Performance report from Search Console (Export, then Download CSV), unzip it, and point `gsc` at the folder:

```bash
dotnet run --project PageRank-Crawler -- gsc --csv runs/gsc
```

**Crawl Summary** shows the manual export filters, file counts before host filtering, and which files were missing or supplied without rows. The reader accepts older exports with at least one of `Pages.csv` and `Queries.csv`. Use the standard English headers and include clicks, impressions, CTR and position in page and query rows. Invalid required metrics stop the import.

- `Filters.csv` records the search type and date selection. `Chart.csv` supplies the actual reporting dates and the only property totals. Without chart rows the totals are unavailable.
- `Countries.csv`, `Devices.csv` and `Search appearance.csv` describe the same property traffic from different angles. Use **GSC Breakdown Sample** to filter by dimension and source. It shows the first 10,000 breakdown rows across all files. The snapshot retains all rows. CTR is a fraction, and absent CTR or position values in breakdowns stay blank.
- `Pages.csv` contributes page metrics only for hosts covered by the crawl. **Crawl Summary** lists excluded hosts and their clicks. The page totals can differ from the property totals.
- `Queries.csv` supplies property queries without a paired URL. These rows cannot establish which page ranked or contribute to title coverage.
- CSV files carry no URL inspections. The index coverage and Google canonical checks remain unavailable.

## Compare internal link authority

Use `dotnet run --project PageRank-Crawler -- authority snapshot.json new.xlsx` to compare four views of the same saved crawl offline. The [authority guide](docs/authority.md) explains template discounts, noindex previews and optional comparisons with later observations.

## How to read the report

**Fix First** ranks confirmed repairs by impact and distinct affected pages. **Needs Review** groups decisions that need an owner. Follow either list to **Affected Pages** for the evidence and return by ID. Clear filters on the destination if a row is hidden. **Crawl Summary** links to the available sheets in tab order and gives capture limits, page counts, Search Console scope and original issue totals.

**PageRank** is the fifth tab. Open it from **Fix First** or **Crawl Summary** to see which URLs receive the most internal link authority. PageRank uses all internal links. Indexable PageRank weights link placement, excludes nofollow links and follows redirects and canonicals to eligible destinations. Both scores describe this crawl. Google search positions and Search Console traffic are separate measurements.

Each graph reports rank, relative score (100 × value / highest value), authority share (value / sum of measured values), original value and calculation source. The leader scores 100 even in a small graph. Compare shares across similar crawl scopes. **PageRank Movers** uses changes in indexable share and skips missing observations. A change of engine scale alone cannot create movement. Older captures may have unknown calculation sources.

Equal PageRank scores share a rank, with URLs in ordinal order within each tie. Blank scores mean the URL had no saved score or was outside that graph. URLs found only in Search Console stay in **Page Stats** with blank scores. Blank click depth means no path was measured. To investigate a URL, filter **Link Detail** by destination or match its evidence IDs in **Affected Pages**. Priority shows the highest impact among the associated findings.

**Negative Signals** links each current risk to its decision, example, full evidence and history. Confirmed repairs appear first, followed by investigations, ordered within each list by severity and affected pages. Severity describes potential harm. High includes broken routes, indexing loss and poor field performance. Low covers headings, descriptions, inferred keyword conflicts, weakly linked keyword targets and links seen only after rendering. Other checks default to Medium. Confidence describes the supporting observation. A measured poor field value can have High confidence while its cause still needs investigation. Keyword overlap and weak internal support are Low confidence. Filter **Affected Pages** by source URL for the same ratings and trend on individual observations. Keyword planning opportunities and missing inputs do not count as risks.

The report also checks for a drop of at least 75% from 100 or more HTML words after rendering, a change to noindex, shared descriptions, missing reciprocal hreflang annotations, poor URL-level CrUX values by device and possible doorway clusters. Doorway review requires evidence of interchangeable pages for the same verified location with a shared destination and no distinct local utility. These are review prompts. They cannot establish a Google penalty. A missing observation can reflect insufficient coverage. Reach trends describe changes in affected URLs, including changes in membership at the same count. Partial or unknown comparisons need further evidence. Open **Finding History** for resolved or unverified groups.

**Issue Detail** keeps one row per saved issue with the original code, URL, detail, priority and decision ID when assigned. Several rows can share a decision, and a single repair can affect many pages. **Opportunities** repeats the Search Console subset after import. A low-impressions issue requires both a verified performance row and a measured indexable PageRank. Older unmeasured issues stay in the raw tables for coverage only. Page performance cells distinguish verified zeroes from unavailable values (blank) and label legacy nonzero values without a row marker.

**Internal Links** counts graph rows by direction. Inbound excludes external links. Outbound includes them. **Link Detail** retains source, destination, anchor, region and occurrence count for each edge. **Keyword Coverage** combines weighted scores and separate placement totals with the number of matching pages.

**Keyword Targeting** shows one row per term recoverable from saved hits and `keyword-without-page` issues. **BestUrl** and the placement counts describe the highest scoring match. **BestIndexableTarget** requires a title, H1 or URL match on an indexable page. The strongest qualifying match wins, with ties settled by indexable PageRank and then URL. **IndexablePageRank** belongs to that target. **CompetingPages** counts distinct indexable URLs with a title or H1 match. Check the matching URLs in **Affected Pages** for shared search intent. Local pages can legitimately share brand wording. A term with matches elsewhere shows **No indexable target**. **No matches recorded** means the snapshot contains the missing-target issue alone. Page traffic cannot establish which keyword earned a click.

**Finding History** compares each check and subject across earlier captures. Replaying or reimporting a capture keeps its original identity (site, start URL and UTC crawl time). A single observation is Baseline. Comparable later observations can be New, Persistent, Resolved or Regression. Missing coverage can leave a finding Unverified or a partly rechecked group with a blank net change. Search Console query changes require matching search types and filters across equal-length reporting windows that advance with the captures. Review predecessor IDs and previous evidence before interpreting a changed group.

### Organic search and launch checks

See [dated search demand and competitor comparisons](docs/demand.md) for optional local exports, market-specific Search Console pairs and comparisons with link communities.

Use `--search-plan plan.json` with crawl, gsc or report. Every field is optional. Use the same plan on replay. Keep it outside source control if it includes customer data.

```json
{
  "brands": ["Example Fitness", "ExampleFitness"],
  "ambiguousBrands": ["example"],
  "targets": {"gym in columbus": "https://staging.example.test/columbus/"},
  "redirects": {"https://example.test/old/": "https://staging.example.test/columbus/"},
  "priorityUrls": ["https://staging.example.test/columbus/"]
}
```

```sh
dotnet run --project PageRank-Crawler -- gsc --search-plan production-plan.json
dotnet run --project PageRank-Crawler -- report staging/snapshot.json launch.xlsx --baseline production/snapshot.json --search-plan plan.json
```

Refresh the production crawl before crawling staging. The gsc command uses the latest saved crawl. Configure the matching property and read-only credentials. The [Search Analytics API](https://developers.google.com/webmaster-tools/v1/searchanalytics/query) can omit lower-volume rows. **Search Scope** lists dates, filters, supplied brand phrases and import warnings. Inspect gaps before interpreting changes.

**Search Targets** separates branded, unbranded and unknown phrases. Review the brand vocabulary, including aliases and ambiguous terms, before using this as a nonbrand baseline. Work down the high-impression searches, including positions above 1 and below 8. Negative position change means the average improved. The figures cannot establish how often a business was first, where a searcher stood or its Maps position. The API requests query totals separately from page/query pairs. **Ranking Pages** preserves the in-scope URLs in each window. Distinct pages may answer different intents. CSV exports lack this pairing, so observed URLs and unavailable comparisons remain blank. A target uses an explicit assignment or a unique indexable title, H1 or URL keyword match. When staging lacks Search Console data, the baseline supplies performance and the tested crawl still supplies target candidates.

**Launch Checks** appears with a baseline, redirect map or priority URLs. Supply old URLs from the production origin and priority URLs from the tested host. Cross-origin comparisons project the exact production origin onto the tested origin. Without an explicit list the report checks identified stores, including failed active roster pages. Coverage includes baseline indexable addresses, measured search demand and mapped paths. Check each redirect and indexability decision, followed route from the start page, and rendered clues for hours, services and directions. Unknown means the crawl could not verify it. Verify details with the operator and retest production after deployment.

### Worksheet inventory

The first four tabs are **Fix First**, **Needs Review**, **Affected Pages** and **Crawl Summary**. Use the column filters inside the tables, then clear filters on the destination before following a link to a hidden row. To inspect all sources, filter by ID. For all repairs on one page, filter by Source URL. Page counts use distinct URLs. Occurrences count observations or recorded links, including repeats.

| Section | Sheets and availability |
| --- | --- |
| Decisions | Negative Signals, Finding History and Issue Detail accompany the four opening tabs. |
| Locations | Off omits these sheets. Cities and City Locations for city mode. Store Coverage when planning is enabled and there are sites or exclusions. Neighborhoods and Nearby Stores for discovered or selected places. City Queries or Neighborhood Queries when query rows match. |
| Crawl | PageRank, Page Stats, Raw vs Rendered, Robots Blocked, Redirects & Canonicals, Orphan Pages, Crawl Traps, Near Duplicates and Structured Data. Captures with the evidence catalog also have Crawl Evidence and Content. |
| Links and keywords | Internal Links, Link Detail, Keyword Coverage and Keyword Targeting. Link Suggestions appears when suggestions exist. |
| Search Console | GSC Pages, GSC Queries, Opportunities, Title Match, GSC Breakdown Sample and Query Coverage Sample after import. Each sample shows at most 10,000 rows. |
| Visibility and imports | Visibility and Visibility Findings for saved checks. Data Sources for optional import mappings. Supplied files enable Registry Events, CrUX Observations and Merchant Offers. CrUX and merchant rows are capped at the first 10,000 per sheet. |
| Measurements | Field Reference for saved catalogs. Measurement Samples shows up to 12 retained values per metric, even when several definitions share that metric. Check the units, total observations and original capture limits before interpreting a sample. |

For both modes, **High** requires positive matched search activity and a suitable destination. **Medium** flags explicit local keyword targets without confirmed demand. **Low** includes generated ideas. Suggestions and proposed URLs need editorial review. A city query alone is insufficient to establish neighborhood demand. Property-only queries and page-attributed queries are separate views, so do not sum them. A missing query leaves demand unknown.

Neighborhoods retains manual selections even with no eligible stores. Check shortfalls, shared stores, landing pages and local evidence. **Improve** identifies existing coverage, **Consolidate** flags overlapping duplicate guides for review and **Defer** explains missing evidence. **Create** also needs positive local demand, a verified local difference, a relevant parent and a distinct store selection.

Large work lists, supporting tables and history continue on numbered tabs after 1,048,572 data rows. A decision links to the first sheet containing its evidence. Follow **Next evidence** and filter by the same ID on subsequent sheets. For neighborhoods, the decision links to the first store sheet and the first query sheet for each available scope. Use **Next sheet** or **Previous sheet** and filter by area ID and scope to see the remaining evidence.

Values over 32,767 UTF-16 units or 253 line breaks have a **Full text** key. Follow the link to **Long Text**, filter by key and read **Part** in numeric order across any continuation sheets. Concatenate the Text values without separators to recover the original. Use **Back to value** to return. These chunks do not add observations. Export cannot recover data that was missing or sampled during capture.

### Offline verification

The December 16, 2026 portal replay covered 294 URLs and 215 original issues. It yielded 6 repairs, 89 reviews, 222 evidence rows and 95 baseline entries. The six broken destinations had 13 links across six sources. The store sample had 165 geocoded pages across five brands including 14 coming-soon holds after checking secondary headings (13 from titles and H1s alone), plus five separate exclusions. Three Columbus reference points reached a third candidate at 2.58 miles (Short North), 2.35 miles (Clintonville) and 3.10 miles (German Village). Switching the manual selection kept the automatic matches. Search demand remained unknown. Those results describe one saved capture. The comparison tests use separate synthetic runs.

### Crawl checks

The crawler checks the following conditions.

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

When suggestions are available, **Link Suggestions** lists indexable pages that mention a keyword in the body and do not link to the strongest page for that keyword.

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

Use the same environment label and runs directory for the crawl and its Search Console refresh. `Neo4j:Environment` defaults to `default`. Use distinct labels and local directories for production and preview, even when they share a hostname.

```bash
export PAGERANK_Neo4j__Enabled=true
export PAGERANK_Neo4j__Environment=production
export PAGERANK_Crawl__RunsDirectory=runs/production
dotnet run --project PageRank-Crawler -- crawl https://example.com/
dotnet run --project PageRank-Crawler -- gsc
```

Set `PAGERANK_Neo4j__Uri`, `PAGERANK_Neo4j__User` and `PAGERANK_Neo4j__Password` for your Bolt endpoint. The writer uses Neo4j 4.4 syntax and needs permission to create indexes and a unique `CrawlRun.RunId` constraint. GDS 2.x provides optional analytics. Disabling the switch leaves historical data in place. Offline `report` always uses saved evidence.

Each crawl gets a fresh `graphRunId` recorded in the snapshot alongside `graphEnvironment` and `graphStatus` (`Disabled`, `Unconfirmed` or `Complete`). A `CrawlRun` stores the origin, environment, UTC capture time and ID. Page, external, keyword and query nodes all carry that ID. A second write of the same crawl ID is rejected. Failed or interrupted imports can leave `Failed`, `Cancelled` or `Loading` runs. Read only `Complete` runs. There is no automatic purge or migration. Plan storage for each retained crawl and review old or interrupted IDs before archiving. Legacy unscoped nodes and other applications' projections are left alone.

`gsc` selects the latest local snapshot across hosts in the selected runs directory. Check the property and directory first. A conflicting environment label stops the import. A successful local refresh replaces search metrics and `RANKS` relationships in one transaction only on the corresponding complete graph. Older snapshots without an ID and captures made with storage off stay local. Concurrent imports should be avoided. The local snapshot remains authoritative if graph synchronization fails.

`Page.HasSearchPerformanceRow = true` confirms a performance row, including verified zeroes. Absent metrics remain unset and older snapshots retain any nonzero observations. Inspection fields are independent of performance. A refresh clears obsolete evidence. Each page-query observation has its own `RANKS` relationship, even when different URLs normalize to the same page. Reimporting replaces those observations without accumulating copies.

Raw PageRank counts each internal source and destination pair once. Weighted PageRank uses the strongest followed placement, folds redirects and canonicals and requires indexable endpoints. Each `LINKS` relationship retains the placement, follow state, count and weight. GDS uses temporary projections unique to this run and operation. Empty projections or unavailable GDS leave local PageRank in place. Check `RawSource` and `IndexableSource` before comparing scores across runs.

Weighted GDS Louvain uses followed main-content links between eligible HTML pages, combining both directions after taking the maximum weight per direction. With no eligible indexable pages it can describe a noindex preview without changing indexability. `Communities` on the run and `gdsEditorialLouvainStatus` in the snapshot indicate `Indexable`, `Preview`, `NoEdges` or `Unavailable`. Successful assignments are on `Page.Community` and in `gdsEditorialLouvain` by URL. Community IDs are local to one run.

### Example queries

Find a completed run for the intended site and environment.

```cypher
MATCH (r:CrawlRun {Site: 'https://example.com', Environment: 'production', Status: 'Complete'})
RETURN r.RunId, r.CrawledAt, r.RawSource, r.IndexableSource, r.Communities
ORDER BY r.CrawledAt DESC LIMIT 10
```

Bind `$runId` to one of those IDs. Inspect captured pages, scores and communities.

```cypher
MATCH (r:CrawlRun {RunId: $runId, Status: 'Complete'})
MATCH (p:Page {RunId: r.RunId, Captured: true})
RETURN p.Url, p.Indexable, p.PageRank, p.IndexablePageRank, p.Community
ORDER BY p.IndexablePageRank DESC LIMIT 50
```

Review the strongest keyword matches.

```cypher
MATCH (r:CrawlRun {RunId: $runId, Status: 'Complete'})
MATCH (p:Page {RunId: r.RunId})-[t:TARGETS]->(k:Keyword {RunId: r.RunId})
RETURN p.Url, k.Keyword, t.Score, t.TitleHits, t.H1Hits, t.BodyCount
ORDER BY t.Score DESC LIMIT 50
```

Inspect imported Search Console queries.

```cypher
MATCH (run:CrawlRun {RunId: $runId, Status: 'Complete'})
MATCH (q:Query {RunId: run.RunId})-[r:RANKS]->(p:Page {RunId: run.RunId})
RETURN q.Text, p.Url, r.Impressions, r.Position
ORDER BY r.Impressions DESC LIMIT 50
```

## Tests

```bash
dotnet test PageRank-Crawler.Tests
```

`Neo4jIntegrationTests` requires a fresh empty disposable Neo4j 4.4 + GDS 2.x instance. Set `PAGERANK_DISPOSABLE_BOLT` to its loopback Bolt URI on a separate port and `PAGERANK_DISPOSABLE_PASSWORD` to its temporary neo4j password. The test writes synthetic data and skips without the URI. Discard the instance after the test.

The end-to-end test crawls a local fixture site that includes a redirect chain, a canonical, a `noindex` page, a robots.txt block, a sitemap orphan, and a link that exists only after JavaScript runs.

## Content Warehouse mapping evidence

Phase 3 adds 11 optional import mappings for CrUX, RDAP and owner merchant data. The [import guide](docs/phase-3.md) includes file formats, join rules and report examples.

Phase 4 adds 18 visibility checks. The [visibility guide](docs/phase-4.md) covers owner evidence, browser comparisons, Search Console joins and interpretation.

**Field Reference** combines 389 snapshot definitions with 591 study mappings when both catalogs are present. **Measurement Samples** gives up to 12 examples per metric. **Data Sources** lists 11 optional mappings with input filenames and retained totals when the capture supports imports. Older snapshots omit unsupported sections. See the [phase 2 capture guide](docs/phase-2.md) for the baseline audit, opt-in collectors, units and history requirements.

**Crawl Evidence** reports capture limits per URL. **Content** groups template findings with counts and example URLs. **Raw vs Rendered** preserves the changed fields. The original 389 definitions in **Field Reference** cover revision 2 of EWC-126. The checked-in [field audit](docs/phase-1-mappings.tsv) records coverage on develop at d684169, the local measurement, snapshot members, subject, units, component and fixture expectation. The source-key set is pinned by SHA-256 in the tests. The runtime records the catalog version and limits in each new snapshot. These are publisher observations and local SEO diagnostics. No Google ranking weights are available from these declarations.

The original snapshot paths use C# casing. Snapshot JSON uses camel case. A list member applies to each row in that collection. A vertical bar lists supporting members, which may need joining by URL. Raw and rendered evidence are stored separately. For example, for AnchorsAnchor.fragment filter a source page's sampled anchors, read the fragment from href, and use literal to see what the publisher wrote. The snapshot aggregates one edge per source and destination. Mixed regions or follow states are preserved under `placements` on that edge. The workbook presents page and template summaries. The snapshot retains the bounded occurrence evidence.

* DOM collections keep up to 256 observations per representation and most sample strings keep up to 1,024 UTF-16 code units. Full graph edges follow the crawler's existing extraction limits. Rendered anchor offsets and lengths count UTF-8 bytes in the concatenation of visible DOM text nodes in tree order. That stream inserts no separators. Sentence offsets use UTF-16 in the whitespace-collapsed visible-text representation. Text samples retain the first 2,048 code units. Sentences, terms and example URL lists are bounded. Raw-only pages have no layout measurements.
* Raw HTTP observations keep selected headers and actual per-hop status. Body hashes require a complete representation within the 8,000,000-byte capture limit. Parsing reads up to 2,000,000 decoded characters. Encoded, decoded, declared and browser transfer sizes are different quantities. A local source may supply bytes without Content-Length. TLS details from the raw connection belong to its initiating request. Reused connections can lack handshake metadata. Stapled OCSP bytes are unavailable from the configured clients.
* Set Crawl:CaptureNetworkIdentity to true for the browser peer address, ordered browser certificate hashes and SCT log IDs when exposed. Crawl:CompareDesktopNavigation enables a second isolated desktop navigation for each eligible mobile start. Multiple distinct desktop destinations ending at one mobile destination supply the local many-to-one observation. Crawl:RevalidateWithValidators sends an additional conditional GET on an eligible 200 response with an ETag or Last-Modified. A 304 is reported only when observed.
* The graph covers the crawled site. Registrable-domain joins use the bundled Mozilla Public Suffix List dated 2026-12-13. Incoming phrase counts use sampled anchor occurrences. Graph edge counts use aggregated occurrences. Duplicate groups use the chosen local canonical. Root and video proportions depend on the pages reached. Description near-duplicate examples use 64-bit SimHash distance at most 3 against up to 64 other descriptions in the URL template.
* Tokenizer v1 lowercases letter/digit sequences using the crawler's TextTokens implementation. Corpus IDF uses ln((N+1)/(df+1))+1. Adjacent-pair NPMI uses positional marginals within one document and is unavailable for a degenerate joint probability. Title/query fractions divide by distinct observed query terms. A declared description supplies the candidate snippet. No language detector is configured. Language hints preserve publisher declarations and crawl phase.
* Search Console API imports request property query and page/query data for both reporting windows, plus page/date, page/country, page/device, image/page and property/date separately. Each query reads at most 100,000 returned rows. Retain search type, dimension, page and reporting period when comparing observations. The workbook shows up to 10,000 breakdown and query coverage rows per sample sheet. CSV breakdowns retain the exported search type when supplied. CSV queries without pages cannot contribute to page/title coverage. Page-level zero clicks are observed only when hasSearchPerformanceRow is true. A missing inspection, skipped page, absent device comparison or blocked destination leaves the corresponding evidence unavailable.

The diff command compares stable page measures only across the same evidence version and representation. Older snapshots retain their original reports. The what-if command continues to simulate the indexable link graph.
