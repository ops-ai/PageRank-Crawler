# Compare mobile organic landing pages

Use this separate command to find patterns worth checking on a designated store page. A normal crawl, Search Console import or workbook replay never starts a SerpApi search. The comparison needs .NET 11 and uses the project's Excel writer. It runs without Neo4j, Chrome or a Maps API.

## Plan offline

From the repository root, copy the [synthetic example](serp.example.json) to the ignored `serp.local.json`. Replace the example markets, domains, keywords and schema types before collection. The example uses reserved domains and does not identify actual branches.

```sh
cp docs/serp.example.json serp.local.json
dotnet run --project PageRank-Crawler -- serp plan serp.local.json
```

- Choose distinct nonbranded `keywords`. Every location gets every keyword. Five phrases and eight locations give 40 searches. Select fewer by removing entries. Plans above 40 are rejected.
- For each market, use the exact [SerpApi location name](https://serpapi.com/locations-api), a public canonical `target` URL including its correct path case and trailing slash, and `localTerms` such as town, neighborhood or street names. Planning validates inputs locally and cannot confirm provider availability. Use distinct locations. A city-level search does not measure a particular street corner.
- Other pages on a target's registrable domain are marked as owned. Add optional `ownDomains` for other brands, `directories` for known aggregators, and `storeTypes` for relevant Schema.org subtypes. Use lowercase domain names without schemes or paths. Each domain rule covers the whole registrable site. Omit unused optional arrays.
- Keep files under `runs/` private. They contain the selected markets, queries, page URLs and observations. Supply only public URLs and terms. Never put credentials in JSON or commands.

## Collect only with paid-search authorization

Supply `SERPAPI_API_KEY` through the process environment from your secret store. The following command **can spend search credits and contact public sites**. Run it only after reviewing the plan and approving the spend.

```sh
dotnet run --project PageRank-Crawler -- serp collect serp.local.json runs/organic/2026-W50 --budget 40
```

One directory represents one measurement. Use a fresh directory for each weekly sample. Nothing schedules or starts a new week automatically. The [Google Search API](https://serpapi.com/search-api) requests US English mobile results with `start=0`, one request per query and location. Only [organic results](https://serpapi.com/organic-results) are read. There is no pagination, Maps grid, ad capture, forced cache refresh or retry. Provider caching may affect the observation time. Compare the request timestamp with the provider processing timestamp when available.

The required budget is a ceiling on new search attempts for the invocation. The first invocation also fixes a run ceiling. If the remaining plan exceeds either limit, collection fails before making requests. Searches are reserved in `organic-run.json` before dispatch. Repeating the same plan and directory skips reserved searches, including failed and interrupted ones, and reuses saved page observations. Changed plans require a new directory. A new directory can spend again. The local limit applies only to this run directory.

A provider failure stops new searches for that invocation. Inspect Searches for the failed and unattempted rows. Rerunning collection can finish unattempted rows. Exit 2 means incomplete search coverage, 1 indicates an input or command error and 130 indicates cancellation. Even a successful run can have missing page evidence. Collection with budget zero may still fetch missing pages. Use replay for zero network traffic.

## Replay offline

```sh
dotnet run --project PageRank-Crawler -- serp replay runs/organic/2026-W50
dotnet run --project PageRank-Crawler -- serp replay runs/organic/2026-W50 runs/your-site/your-run/snapshot.json
```

Both forms replace `organic.xlsx` in the run directory using the local cache. The optional existing crawler snapshot adds inbound counts and, where a rendered document was captured, rendered word and rendered-only link counts for exact matching successful pages. Check its timestamp separately. Replay never recrawls a page or uses an API key.

## Read the workbook

1. **Searches** shows coverage by location and keyword. Check status, provider location, timestamps and designated URL before interpreting positions. Unseen means the target was absent from retained first-page URLs. Unknown means search evidence is unavailable. Another owned URL is recorded separately.
2. **Review** highlights a cue seen on at least two distinct higher-ranked likely store sites but absent from the target HTML. For example, inspect the listed store URLs and check whether visitors can find accurate branch hours on the target. A target advantage reverses this comparison against lower-ranked stores. Benchmark rows have no observed target rank. A blank sheet can mean insufficient comparable evidence.
3. **Organic results** preserves provider positions and page types, including skipped results. Exact URL matching ignores fragments and tracking-only queries. Other parameterized or unsafe URLs are withheld. Redirects do not transfer rank to the destination.
4. **Page evidence** shows titles, H1s, matched local terms, English pricing, hours and direction cues, JSON-LD types, and distinct same-host destinations among up to 2,000 HTML anchors. A dash means no cue observed in that sample. Missing evidence stays blank. Text matching can pick up navigation and boilerplate. Check the rendered page and validate structured data before changing content.
5. **Method** summarizes the limitations. Classification uses URL patterns and JSON-LD. Verify the intent and physical branch manually. The associations cannot explain Google's ranking decisions or measure backlinks, authority, personalization or local-pack visibility.

## Fetch boundaries and tests

Only designated targets for successful searches and eligible organic URLs are considered. Known directories, platforms, article paths and other owned pages are skipped. Unrecognized pages may need an HTML fetch to classify. Store classification uses a store-like path or a recognized JSON-LD type. Listings, unknown pages, blocked requests, detected challenges and pages with fewer than ten body words cannot support a finding.

Collection uses a separate static HTTP client with no cookies, proxy, browser, script execution, subresources or link traversal. Requests use default HTTP(S) ports and connect directly to checked public IPv4 addresses. IPv6-only sites are unavailable. Each origin needs a usable robots policy for `PageRankCrawler` or a 404/410 for robots.txt. Redirected robots files and other retrieval failures block the origin. Landing pages allow three same-site redirects with destination checks and no HTTPS downgrade. Requests start at least one second apart, with a 12-second timeout per fetch. UTF-8 robots files are limited to 512,000 bytes and HTML to 2,000,000 bytes.

Run the fixture tests without a key or any live searches.

```sh
dotnet test --filter FullyQualifiedName~SerpTests
dotnet test
```
