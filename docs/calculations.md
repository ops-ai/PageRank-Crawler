# How PageRank-Crawler works

[README and setup](../README.md) · [Commands](#commands-and-files) · [Capture](#capture-and-coverage) · [PageRank](#links-and-pagerank) · [Keywords](#keyword-targets) · [Content](#content-and-evidence) · [Findings](#repair-priorities-and-history) · [Search](#search-and-launches) · [Locations](#locations-and-visibility) · [Graphs](#graph-analysis) · [Link experiments](#link-experiments) · [Demand](#search-demand-and-competitors) · [Authority](#authority-comparisons)

Use this guide to trace a workbook value back to its inputs. Start with **Crawl Summary** to check the host, date, scope and omissions. A captured response, a score calculated from links and an observation imported from Search Console answer different questions. The crawler cannot see Google's private graph, ranking weights, penalties or reasons for choosing a result.

For a quick audit, start with [report profiles](#report-profiles). To investigate a page that receives most of its links from menus or footers, compare [placement weights](#links-and-pagerank) with the [four authority models](#authority-comparisons).

[Neo4j storage](#graph-storage-and-retention) is optional. You can generate and replay reports from local snapshots without running a graph database.

## Commands and files

Run from the repository root. For example, rebuild a saved report without contacting the site.

```sh
dotnet run --project PageRank-Crawler -- report runs/example.com/20260101-120000/snapshot.json review.xlsx --locations off
```

Use the same prefix through `--` for the [commands](../PageRank-Crawler/Program.cs) below. Protect snapshots, exports, screenshots and workbooks as carefully as the underlying pages. Separate production and staging runs, especially when they share a hostname.

| Command | Reads and does | Writes or changes |
| --- | --- | --- |
| `crawl <url>` or just `<url>` | Fetches and renders pages, analyzes the crawl and saves a graph when Neo4j is enabled | `runs/{host}/{timestamp}/snapshot.json`, optional `screens/`, archived and current `{host}.xlsx` for the newest run |
| `report <snapshot.json> <output.xlsx>` | Replays captured evidence with optional history, plan, baseline and geography. Skips Chrome and Neo4j. Only explicit `--refresh-geography` permits map downloads on replay | One validated workbook. Choose a new name to keep prior work |
| `gsc` or `gsc --csv <dir>` | Imports API or CSV evidence into the latest run across hosts in the configured directory. Both can request URLs missed by the crawl | Refreshes that snapshot and reports and attempts to sync the matching graph when enabled. Preserve a copy first if freezing evidence |
| `diff [host]` or `diff <older.json> <newer.json>` | Compares the newest two runs in scope or an explicit pair | `{host}-diff.xlsx` |
| `whatif <edits.csv> [--snapshot <file>]` | Tests `action,from,to` edits in memory against the selected snapshot or the latest run across hosts | `edits.whatif.xlsx` with an explicit snapshot, otherwise `{host}-whatif.xlsx` |
| `whatif choices.xlsx --snapshot <file>` | Validates [reviewed edits](link-simulations.md#make-a-review-copy) and simulates the accepted set | `choices.reviewed.csv` and `choices.reviewed.whatif.xlsx` |
| `benchmark <manifest.json> <new-report.json>` | Tests earlier link suggestions against later crawls and a held-out site | [Offline evaluation](link-benchmark.md) in JSON |
| `authority <snapshot.json> <new.xlsx> [--observations <file>]` | Compares four link models and optionally checks them against later observations | [Authority workbook](authority.md) |
| `authority-history <manifest.json> <history.json>` | Verifies previous inputs and replays dated model comparisons | [Calibration history](authority.md#schedule-calibration-history) in JSON |
| `graph-retention <origin> <environment> --keep N` | Previews completed Neo4j runs outside the newest N for one origin and environment | Lists candidates and counts. Deletion requires a separate [approved apply](graph-retention.md#apply-a-reviewed-preview) |
| `serp plan`, `serp collect`, `serp replay` | [Separate organic comparison](organic.md). Only collection can spend provider credits and fetch landing pages | Plan estimate, saved run evidence or comparison workbook |

Configuration starts in `appsettings.json`, with local file and `PAGERANK_` environment overrides. For example, `PAGERANK_Crawl__MaxPages` sets the page limit. See [crawl settings](../PageRank-Crawler/appsettings.json) and [defaults](../PageRank-Crawler/Configuration/AppConfig.cs). Pass `--keywords <file>` with one phrase per line when crawling. Replay can use a different planning list, but it cannot recover uncaptured page matches. Re-crawl to measure new phrases. Regeneration replaces workbook edits. Keep a review copy and store decisions in the supported input files.

### Report profiles

Use [`--profile`](../README.md#choose-the-workbook-analysis-profile) with `crawl`, a bare URL, `gsc` or `report` to override `PAGERANK_Crawl__AnalysisProfile`.

* **Quick** produces Crawl Summary, Page Stats and Issue Detail.
* **Standard** includes the audit and requested planning. It skips Link Opportunities and Authority Simulation.
* **Full** is the default and includes those analyses when available.

Profiles control workbook generation. Collection, graph storage settings, input validation and requested geography still apply. A missing tab may also reflect unavailable evidence.

## Capture and coverage

1. **Resolve addresses.** [URL normalization](../PageRank-Crawler/Crawling/UrlNormalizer.cs) resolves relative links, accepts HTTP(S), lowercases scheme and host, removes credentials, fragments, default ports and configured tracking parameters, and orders the remaining query pairs. Path case and trailing slashes survive. Internal scope uses the start host or configured aliases and compatible ports. Some graph analyses narrow that scope further.
2. **Check access.** The [robots reader](../PageRank-Crawler/Crawling/RobotsPolicy.cs) prefers matching agent groups over the wildcard, chooses the longest matching pattern and favors allow on ties. The ordinary crawler can continue with no restrictions after a missing or failed robots retrieval. Check the recorded state. The separate organic collector has stricter rules. [Cloudflare Access](../README.md#optional-cloudflare-access) limits credentials to the configured HTTPS origin and checks redirect hops. Protected requests use cookie restrictions. Authentication failures can stop publication. A protected crawl cannot demonstrate public accessibility.
3. **Build the queue.** The [runner](../PageRank-Crawler/Crawling/CrawlRunner.cs) seeds the start, configured visibility targets and sitemap URLs at depth zero. It discovers internal destinations even on nofollow links. Include and exclude patterns, robots, duplicates and limits affect coverage. Shipped settings allow 5,000 pages, discovery depth 8, 100 per URL pattern and 20,000 sitemap URLs. Patterns replace variable ID segments and group query keys independently of their values. **Crawl Traps** lists patterns with more than one discovered URL. The separate crawl-trap issue starts at 25 by default, below the per-pattern cap.
4. **Compare representations.** Raw HTTP and a mobile Chrome navigation supply response status, timing, headers, redirects, final URL, directives, rendered DOM, screenshots when enabled and browser diagnostics. Defaults include a Googlebot Smartphone user agent, a 412 × 732 viewport, four workers and a 30-second navigation timeout. A user agent provides no verified bot identity. Compare **Raw vs Rendered** for title, canonical, robots, text and links. Check errors and the selected representation before interpreting absent content.
5. **Classify each URL.** [Indexability](../PageRank-Crawler/Analysis/Indexability.cs) takes the first applicable reason in this order. Robots denial, 3xx redirect, non-200 response (zero means no recorded response), meta or HTTP `noindex`, then a nonempty canonical different from the URL. A remaining page is locally indexable. Target resolution follows redirects and canonical references with cycle protection. Inspect **Robots Blocked**, **Redirects & Canonicals** and **Page Stats** before assuming a URL belongs in a search index.

**Depth** describes discovery. **Click depth** is a breadth-first shortest path from the resolved start over followed internal links. Redirects add no click and canonicals provide no route. A stored depth of −1 for click depth means no observed path. **Orphan Pages** flags non-start sitemap addresses with no followed internal inlinks. A sitemap seed can therefore have discovery depth zero and still be an orphan.

## Links and PageRank

[Extraction](../PageRank-Crawler/Crawling/PageExtractor.cs) drops self-links and groups links by source and normalized destination. It retains anchor text, occurrence count, presence in raw HTML, follow status and region. The nearest recognized ancestor wins. `article` and `role=main` count as main. Page-level nofollow and link-level `nofollow`, `ugc` or `sponsored` can suppress flow.

| Region | Main | Other | Navigation | Header | Footer |
| --- | ---: | ---: | ---: | ---: | ---: |
| Weight | 1.00 | 0.50 | 0.40 | 0.30 | 0.15 |

**Count the right thing.** Three identical footer links on one page produce three occurrences and one directed pair. The same footer on 100 different pages can create 100 pairs. Outbound counts use saved link rows, including external links. The [Internal Links sheet](../PageRank-Crawler/Reporting/ExcelReport.cs) counts inbound internal rows even when nofollow. **Page Stats** and **PageRank** use the [followed inbound count](../PageRank-Crawler/Analysis/CrawlAnalyzer.cs). Compare **Link Detail** and its occurrence counts to explain the difference.

When a pair has multiple placements, the crawler preserves their details and prefers the strongest followed placement. For example, a nofollow link in the main text cannot raise the weight of a followed footer link. Older snapshots may combine follow status and region from different occurrences.

| Graph | Pages | Edges |
| --- | --- | --- |
| Raw `PageRank` | Internal crawl page rows before search enrichment | Internal pairs at weight 1, including nofollow. External destinations stay outside |
| `IndexablePageRank` | Indexable pages | Followed internal links from eligible sources to eligible resolved targets. Drop self-links and missing targets. Sum weights when distinct saved destinations resolve to the same pair |

The [local calculation](../PageRank-Crawler/Analysis/PageRankMath.cs) starts each of `N` pages at `1/N`. For each of 20 rounds with damping `d = 0.85`, let `D` be the current total on pages with no eligible outbound weight. For every destination `v` compute

```text
next(v) = (1 − d + d × D) / N
        + d × sum over incoming u of [rank(u) × weight(u,v) / total outgoing weight(u)]
```

For example, a source with one main link and one footer link to different eligible pages divides its outgoing flow **86.96% / 13.04%** before damping. A footer that is the only exit gets the whole outgoing flow. A placement multiplier changes relative choices at a source. It cannot by itself suppress a site-wide template. See [authority comparisons](#authority-comparisons) for a frequency adjustment.

Successful Neo4j Graph Data Science (GDS) calculations can supply stored scores. Local scores provide a fallback. Check the engine per graph. [PageRank display](../PageRank-Crawler/Reporting/PageRankDisplay.cs) keeps the original positive value, reports **score** as `100 × value / graph maximum` and **share** as `value / graph total`. Equal values share competition rank (1, 2, 2, 4). A score of 50 means half the leader's value. Compare shares within the same graph definition and check coverage across runs.

The [what-if simulation](../PageRank-Crawler/Analysis/WhatIfEngine.cs) recomputes both sides locally on the same eligible pages. Check **Warnings** for skipped edits and **PageRank Delta** for changes in authority and click depth. The [link experiment rules](#link-experiments) explain which edits qualify.

## Keyword targets

The [matcher](../PageRank-Crawler/Analysis/KeywordMatcher.cs) looks for all significant words, ignoring case, punctuation and order. It handles common plurals, state names and codes (except Maine / ME), stop words with a trailing-word exception, and some joined words. One heading or alt text must satisfy the phrase on its own. Body matches permit at most three intervening extra words. Matching measures wording. Intent and synonyms need review.

[Keyword evidence](../PageRank-Crawler/Analysis/KeywordAnalyzer.cs) comes from HTTP 200 page fields and internal anchors credited to their destination. The [score](../PageRank-Crawler/Models/CrawlModels.cs) uses binary field matches and capped counts.

```text
10 × title + 8 × H1 + 6 × URL path + 5 × description + 4 × heading + 3 × image alt
+ 3 × min(matching incoming anchor rows, 10) + min(body matches, 20)
```

A title hit, a path hit, two matching incoming anchors and five body matches alone score **27**. This score measures phrase coverage independently of PageRank and search volume.

* **Keyword Coverage** sums positive values by phrase and placement and counts contributing pages, including non-indexable pages. The rollups use total weighted score, incoming anchor hits, H1 plus heading hits, title plus description hits, alt hits and body counts.
* **Keyword Targeting** shows the highest score as `BestUrl`, breaking ties by URL regardless of eligibility. `BestIndexableTarget` requires an indexable crawl page with a title, H1 or path hit and sorts by score, then indexable PageRank, then URL. A configured phrase without such a target triggers a missing-page issue. Two or more distinct indexable crawl pages with title or H1 hits trigger a competition review. A path-only hit can satisfy coverage without triggering competition.
* The low-authority check needs at least four available indexable ranks. It selects the strongest indexable title/H1 match by keyword score, breaking ties by indexable PageRank, and flags it below the median.
* [Link Suggestions](../PageRank-Crawler/Analysis/LinkSuggester.cs) uses that target selection and proposes up to three other indexable pages per phrase with a body mention and no direct followed link to the target. It orders sources by body count then indexable PageRank and stops at 300 suggestions by default. Check the actual paragraph before adding a link.

## Content and evidence

Use **Page Stats** for page-level values, **Crawl Evidence** for the fetch, **Content** for text findings grouped by URL pattern and **Structured Data** for publisher declarations. Older snapshots may lack a measurement entirely. The two field dictionaries give metric names, units and provenance down to individual observations.

| Measurement | Calculation and limits |
| --- | --- |
| Text size and composition | [Word count](../PageRank-Crawler/Crawling/PageExtractor.cs) splits on whitespace. [Text analysis](../PageRank-Crawler/Analysis/ContentMeasures.cs) separately tokenizes visible text, counts punctuation, title terms, repeated title tokens and title terms present in the body. Word fraction is `tokens / (tokens + punctuation)` for the whole sample and its first 512 characters when defined |
| Terms and phrases | Count individual tokens, adjacent pairs and `max(0, tokens − 2)` trigram occurrences. Keep up to 32 frequent terms or pairs. Document frequency `df` counts captured documents containing the term. Inverse document frequency is `1 + ln((documents + 1)/(df + 1))` |
| Pair association | For adjacent words with joint probability `0 < p < 1`, normalized pointwise mutual information is `ln(p/(pLeft × pRight)) / −ln(p)`. Marginals use left and right positions in the same adjacent-pair sample. High association can come from repeated boilerplate |
| Near duplicates | Compare HTTP 200 pages with at least 50 words. [SimHash](../PageRank-Crawler/Analysis/SimHash.cs) hashes token trigrams and votes on 64 bits. **Near Duplicates** lists pairs differing in at most three bits. Verify the passages before consolidating |
| Page and site structure | [Site diagnostics](../PageRank-Crawler/Analysis/SiteDiagnostics.cs) and [cross-page evidence](../PageRank-Crawler/Analysis/CrossPageEvidence.cs) count incoming sources, breadcrumb references, redirects, repeated canonical-group links, external hosts, homepage outdegree and shared descriptions, including six-word prefixes and suffixes by URL pattern. Description similarity checks up to 64 other pages per template per page and retains examples within three SimHash bits. Inspect locale hints, mobile destinations, alternate languages and reciprocal links. |
| Changes over time | [Capture history](phase-2.md) consults up to eight earlier compatible snapshots. Significant text change uses a four-bit SimHash threshold. Link change sums absolute differences in occurrence counts by destination. First seen is bounded by retained history. Intervals use observed upper bounds and site buckets span 30 days |

**Field Reference** maps the [snapshot fields](phase-1-mappings.tsv) and [study measurements](phase-2-mappings.tsv) to local evidence. **Measurement Samples** shows up to 12 retained values per measurement, shared across related definitions. Zero collected observations can mean disabled collection or missing coverage. These mappings do not reveal whether a search engine uses a field.

* [Browser and publisher evidence](phase-2.md) covers transport, navigation, layout and script timings, heap, nodes, event listeners, viewport overlays, network and runtime events, frames, document markup, images, media streams, captions and change history. Runtime message text, creation stacks, extra asset reads and desktop comparison require their respective settings. Samples have limits. For example, optional asset inspection considers up to 12 eligible same-origin references per page and checks completeness before hashing.
* JSON-LD, microdata, RDFa, phone links, addresses, coordinates, offers, opening intervals and supplied owner records describe different sources. Keep the entity and representation when comparing facts. Configured URL patterns can require particular structured-data types. A type match alone cannot establish eligibility for a search feature.
* [Optional imports](phase-3.md) populate **Data Sources**, **Registry Events**, **CrUX Observations** and **Merchant Offers**. RDAP measures elapsed whole days from a recorded registration event to retrieval. CrUX supplies field percentiles by subject, period and device, separate from a single Chrome run. Merchant records join by landing URL for catalog identity and locale-specific copy comparisons. Check unmatched and ambiguous rows.

## Repair priorities and history

**Numeric Priority** on **Issue Detail** and **Opportunities** ranks individual observations. The [issue prioritizer](../PageRank-Crawler/Analysis/IssueDetector.cs) uses the original scores for the issue URL. Missing page values contribute zero.

```text
priority = round((max(PageRank, IndexablePageRank) + 0.000001) × (1 + log10(impressions + 1)), 6)
```

Rows sort by descending priority, then code and URL. A page with 99 impressions gets a multiplier of 3. Grouped repairs use the separate impact rules below.

1. **Issue Detail** contains [individual checks](../PageRank-Crawler/Analysis/IssueDetector.cs). Linked targets can be blocked, unfetched, excluded or in error. More than one redirect hop triggers a chain check. Other checks cover loops, different canonicals, orphans, URL patterns, structured data, absent titles/H1s/descriptions, repeated titles/H1s, content similarity and keyword targeting. Rendered-only links are tracked separately. A 200 page triggers rendered-content growth when it gains over 50 words and exceeds 1.5 times the raw count, or rises from fewer than 20 to over 80 words.
2. **Fix First** groups confirmed linked HTTP errors and verified redirect loops for repair. **Needs Review** holds findings requiring judgment. [Grouping](../PageRank-Crawler/Reporting/FindingBuilder.cs) connects related observations to a finding ID. In **Affected Pages**, distinguish distinct page URLs from repeated occurrences. [Repair candidates](../PageRank-Crawler/Reporting/RepairAdvisor.cs) use evidence such as store identity, address and policy paths. Verify the replacement before changing a destination.
3. [Grouped impact](../PageRank-Crawler/Reporting/FindingPriority.cs) is High for repairs with a measured path or positive clicks and Medium for other repairs. Review items retain Review. Order by impact, affected page count, measured clicks, impressions, highest raw source PageRank and finally ID. Search totals cover only affected URLs with recorded rows.
4. **Negative Signals** combines issues and [additional checks](../PageRank-Crawler/Reporting/SignalChecks.cs). Look for at least 100 raw words shrinking to a quarter or less, changed noindex directives, shared descriptions, missing hreflang return links and exact-URL CrUX p75 above 4,000 ms LCP, 500 ms INP or 0.25 CLS. The location doorway check requires multiple distinct pages for the same verified store, matching body and main content, a common single destination and no observed differentiating local utility. Shared layout alone is insufficient.
5. **Finding History** tracks subjects and affected pages across comparable captures. Baseline, New, Persistent, Regression and Resolved depend on prior observations and the ability to recheck. Partial and Unverified preserve uncertainty. [Trend](../PageRank-Crawler/Reporting/SignalTrend.cs) describes affected page count and membership. Fewer affected URLs can indicate improvement only with comparable coverage.
6. [Diff](../PageRank-Crawler/Reporting/DiffBuilder.cs) lists **Pages Added**, **Pages Removed**, **Changed**, **PageRank Movers**, **Issues Opened** and **Issues Closed**. It compares exact URLs, status, title, indexability reason and compatible evidence fields. It pairs issues by code and URL. Indexable share moves appear when both values exist and `abs(new share − old share) > 0.000001`. A missing URL in a limited run can close a diff row without verifying a repair.

Use the [worksheet inventory](../README.md#worksheet-inventory) for availability, continuation tabs and **Long Text**. Follow the evidence ID across sheets. A workbook sample cannot restore content lost at capture.

## Search and launches

**Scope first.** [Search Console](../README.md#search-console) API mode requests two adjacent finalized web windows (28 days each by default) and prioritizes URL inspections by indexable PageRank, up to 50 by default. CSV imports use available exports and lack API inspection and page/query pairing. The crawler filters page rows to internal hosts and reports exclusions. **GSC Pages** and **GSC Queries** have different denominators. Never reconstruct property totals by summing page/query rows.

* [Page metrics](../PageRank-Crawler/Gsc/GscInsights.cs) accumulate clicks and impressions on normalized URLs. CTR is clicks divided by impressions, stored as zero at zero impressions. An absent row is unknown. Page position comes from the provider row and is overwritten on a repeated normalized URL. Review row collisions and search scope.
* **Opportunities** flags measured pages at or above the nearest-rank 80th percentile of available indexable ranks with fewer than 10 impressions. Default query checks require at least 20 impressions for striking distance (`1 < average position ≤ 20`) or a phrase missing from the trimmed, lowercased keyword list. Also inspect indexable pages reported unindexed, canonical disagreement and positive-impression URLs the crawl missed. The latter can receive a separate HTTP status check.
* **Query Coverage Sample** counts distinct query terms matched in the title, description, path and title-or-description union. **Title Match** is the [impression-weighted mean](../PageRank-Crawler/Analysis/SearchCoverage.cs) of `matched distinct title terms / distinct query terms` per page or host. A separate keyword-matcher flag uses the phrase rules. **GSC Breakdown Sample** retains dimensions for investigating changes.
* **Search Scope**, **Search Targets** and **Ranking Pages** use [plan inputs](../PageRank-Crawler/Reporting/SearchPlan.cs) such as brands, ambiguous terms and explicit targets. Without an assignment, look for a single eligible title, H1 or URL match. Compare actual landing pages by impressions then clicks and check ties. Position 1 is a defense priority, above 1 and below 8 suggests improving toward first, 8–20 suggests reaching top results, and above 20 prompts relevance review. Current minus prior position is negative for improvement.
* For **Launch Checks**, pass `--baseline production.json --search-plan plan.json` on a staging replay. [Checks](../PageRank-Crawler/Reporting/LaunchChecks.cs) use baseline indexable URLs, observed traffic, redirect expectations and priority or store pages. Production paths and queries can be projected to the tested origin. Verify actual redirects, followed paths, page eligibility, hours, services and directions. A mapping expresses intent.

### Mobile organic comparison

[Organic comparison](organic.md) crosses configured keywords with locations (maximum 40 searches). Preview with `serp plan config.json`. Only use `serp collect config.json run-dir --budget N` with explicit spending authorization. A zero budget can still permit landing-page fetches. `serp replay run-dir [snapshot.json]` is offline.

**Searches** separates unknown coverage from a target unseen in retained first-page US English mobile organic results. **Organic results** preserves provider positions. **Page evidence** compares static HTML, local terms, price, hours, directions, schema and links. **Review** looks for a cue on at least two distinct higher-ranking likely store sites and absent on the target, or the reverse advantage against lower stores. Check redirects and classification. This comparison excludes Maps, ads and rendered interactions.

## Locations and visibility

* **Store Coverage** combines publisher, owner, inventory and dated visibility evidence. Join by stable identity or canonical URL, count physical locations once and retain exclusions. Review conflicting identities, closures and coming-soon pages. Eligible targets need an internal indexable self-canonical 200 page. Nearby selection also needs valid coordinates.
* `--locations cities` uses structured addresses for **Cities**, **City Locations** and matching **City Queries**. `--locations neighborhoods` uses [Overture points and overrides](../README.md#store-coverage-and-neighborhood-inputs) for **Neighborhoods**, **Nearby Stores** and **Neighborhood Queries**. Default planning is off without a mode or file. Discovery can download geography. [Distance](../PageRank-Crawler/Reporting/NeighborhoodPlanner.cs) uses the haversine formula with an Earth radius of 3,958.8 miles. Order by distance, then store ID and URL. Select the nearest distinct eligible destinations (default three). The reported radius starts at two miles or the smaller configured maximum and expands to the last required store, or the maximum if too few qualify (default five miles).
* High priority needs observed positive search activity and a suitable destination. Medium covers explicit local phrases without confirmed demand. Low includes generated ideas. City-level activity cannot by itself prove demand for a neighborhood. Check existing guides before choosing Improve, Consolidate or Defer. Create also needs verified local differentiation, a suitable parent and a distinct store selection.
* **Visibility** and **Visibility Findings** combine [18 checks](phase-4.md) for store hours and operating state, duplicate or incomplete profiles, reviews, restrictions, account notices, section and listing comparisons, freshness, mobile and locale discovery, stars, video, historical references, parking and first-screen ads. Owner records and dates can be essential. Separate observed discrepancies, confirmed platform status, context only, missing input and inapplicable checks.

## Graph analysis

Check which pages and links each analysis includes before comparing results. A **noindex preview** helps inspect staging structure and leaves the page’s indexability unchanged.

### Graph storage and retention

Enable [Neo4j](../README.md#neo4j) with `PAGERANK_Neo4j__Enabled=true` to retain graph history. The [writer](../PageRank-Crawler/Graph/Neo4jGraphStore.cs) stores pages, external destinations, keywords, queries and relationships under a unique crawl ID. Each run records the origin, environment and capture time. Read only `Complete` runs. A Search Console refresh replaces search evidence on the matching complete graph. If synchronization fails, use the local snapshot.

[Graph Data Science](../PageRank-Crawler/Graph/GraphAnalytics.cs) uses temporary projections scoped to a run for raw and weighted PageRank and editorial Louvain communities. The community graph combines followed main-content links in both directions after taking the strongest placement per direction. The workbook calculates its own partitions locally. Compare membership by URL across runs.

**Retention.** Crawling and search imports never automatically prune history. With storage enabled, [preview the retention plan](graph-retention.md) using the exact stored origin without a trailing slash and the configured environment. Supply a positive keep count with `--keep` or `PAGERANK_Neo4j__KeepCompleted`. Review the candidate IDs and counts before using `--apply <preview-hash>`.

Apply rechecks ownership, scope and graph contents in a transaction. Back up first, stop other writers, use full graph visibility and reserve crawler IDs. Records exactly imitating the schema and IDs are indistinguishable. Local files and GDS projections remain untouched.

### Topics and navigation

[Topic Clusters and Topic Authority](topic-clusters.md) use successful allowed HTML pages, normally indexable, with a noindex fallback if none qualify. Structural includes all regions. Editorial requires main content. Retain the highest positive followed weight per directed pair. Opposite directions add for weighted Louvain clustering at resolution 1. The local search allows 50 sweeps per level and 20 levels. Links determine membership. Text supplies labels afterward.

* **Cohesion** is `2 × internal weight / (2 × internal weight + crossing weight)`. An isolate has no defined cohesion. Compare memberships across runs, since cluster IDs are local.
* **Label strength** favors shared keywords, then shared title/H1 terms, using `support × ln(1 + page count / site frequency)`. A fallback heading can be only a label suggestion.
* **Topic share** runs directed PageRank within the cluster for 50 rounds at 0.85. Restart weights start at 1. For a shared keyword add 2 each for title, H1 and URL hits and 1 for heading or body support. For a shared token add 1 for title and 2 for H1. Normalize for both restarts and dangling flow. The highest share selects the representative, breaking ties by URL. Review a representative that does not target the label.
* **Pillar gap** flags a labeled editorial group of at least three without a targeting page linked from at least half its peers. Confirm that an overview would help visitors.

[Route analysis](graph-routes.md) includes usable noindex and canonicalized HTML transit pages on the start host and port.

* **Content Islands** compares structural and editorial directed shortest paths with weak components (connected when ignoring direction). A page may link out yet have no way in. Resolved HTTP redirects add zero clicks. Canonicals cannot create a route.
* **Critical Paths** identifies undirected bridges and articulation pages. Directed betweenness sums the fractions of shortest paths through a page, excluding endpoints. It uses up to 128 source pages and a visit budget. Remove one candidate page or ordered pair in memory and rerun reachability to count additional losses. At most 512 candidates are tested, fewer on large graphs. Untested means unknown.
* **Graph Changes** uses the supplied baseline to check gained and lost routes, changed intermediates and gained or lost community peers among unambiguous matches. Supply explicit redirect mappings across origins. Check actual routing separately in Launch Checks.

### Link experiments

[Link Opportunities and Authority Simulation](link-simulations.md) let you evaluate potential edits before changing the site. Start with mapped destinations, unambiguous keyword matches or shared heading terms. Check body context, topic, source share, inbound support and shared main-link neighbors (intersection divided by union). Repeated samples on three or more pages are suppressed. Existing links, including menu and nofollow placements, can disqualify additions.

Candidate discovery caps comparisons at 100,000 and shortlists up to 50 per action. A bounded greedy search recomputes marginal changes. Additions model a main link of weight 1. Removals stress-test a direct pair. Both sides recompute local PageRank and click depth. Single edits start from the original. Cumulative steps include earlier changes of the same action. Inspect losses as well as gains.

* Preferred destinations use normalized weights proportional to `1 + ln(1 + measured impressions)`, with weight 1 for missing demand. Portfolio value sums weight times share. Marginal gain compares adjacent steps. Simulation cohesion is the fraction of main-link weight inside the original fixed editorial groups.
* Set decisions on a workbook copy, then run `whatif choices.xlsx --snapshot snapshot.json`. It validates the review and exports accepted edits to `choices.reviewed.csv` and combined results to `choices.reviewed.whatif.xlsx`. Repeated actions count once and conflicting actions are skipped. Review before deploying any link.

[Benchmark](link-benchmark.md) runs `benchmark manifest.json new-report.json` offline. Freeze predictions from the earlier crawl and reserve a separate site. Compare portfolio ordering against 128-bucket neighbor cosine similarity, directed two-hop probability and topic inbound deficit relative to `1 + mean indegree`.

Precision at 10 and 25 divides later observed additions by K only with complete slots. A qualifying addition needs a direct followed main placement. Ambiguous repeats, missing endpoints or extraction caps can invalidate a comparison. Older missing cap indicators make results provisional. The known-row rate has a descriptive Wilson interval. Target coverage counts distinct suggested destinations over distinct shortlist destinations. Stability measures pair intersection over union across windows. Only explicit editor rejections count as editorial false positives. The review screen requires complete qualifying windows and at least five percentage points more mean precision at both K values in both splits without losing destination coverage. Later links measure adoption, leaving search impact untested.

### Search demand and competitors

[Demand analysis](demand.md) reads `demandExports` in the search plan. Supply local keyword volume, ranking-page and optional scoped GSC exports. The crawler does not log into keyword providers. **Demand Scope** separates provider, market, language, device, owned domain and capture date. Count a consistent volume once per declared alias group. Leave conflicts and missing values unknown.

* **Demand Communities** builds separate shared-keyword, title/H1 content and paired-query graphs. Louvain uses intersection over union of features with at least 25% overlap and at least one shared feature (two for content). Features on more than 64 pages or beyond the 250,000 candidate-pair budget can be skipped.
* **Pillar Page Gaps**, **Keyword Competition** and **Demand Landing Pages** compare intended coverage with eligible candidates and measured URLs. Positive-impression pairs determine leaders by impressions then clicks. Preserve ties. For comparable intent, duplication screens use at least 80% content overlap with three reference terms, or 80% query overlap plus 50% content overlap with two reference terms. Confirm unique utility before consolidating.
* **Competitor Gaps** compares best provider positions and owned URL alignment separately. A lower position is better. Change is current minus previous for the same scope, query, domain and URL. A domain mention alone cannot establish a ranking page. Historical exports evaluated against today's crawl describe changing search evidence only.

### Authority comparisons

[Authority](authority.md) runs `authority snapshot.json new.xlsx [--observations later.json]` offline. Check **Method** and **Scope**. Use **Authority**, **Links** and **Templates** to trace a destination's sources. All four models share eligible same-origin indexable HTML pages and retain the strongest followed placement per resolved pair. Unlike ordinary indexable PageRank, aliases cannot add weight. A fully noindex preview uses direct destinations and excludes observations.

| Model | Weight per retained pair |
| --- | --- |
| Equal | 1 |
| Placement | Region weight from the earlier table |
| Discounted | Divide a winning nav, header or footer weight by `√k`. Other placements stay unchanged |
| Main | 1 for a winning main placement, otherwise 0 |

Here `k` counts distinct winning template sources to **one destination**. With nine such sources a footer weight falls from 0.15 to 0.05. Template reach is `k / other eligible pages`. Template fraction is `k / observed inbound sources` when defined. Check estimated placements in older captures. Even discounted links may still dominate when other exits are scarce.

All four use the local 20-round calculation. Ranks use shares rounded to 12 significant digits and average tied positions. Spread is worst minus best rank. Positive rank loss means a worse rank from Placement to Discounted or Equal to Main.

**Calibration** compares model shares with later impressions, average position, verified bot visits, indexed status, canonical agreement, query relevance and position improvement. Improvement is baseline minus later position, so 8 to 5 gives **+3**. Supply separate, dated comparable cohorts. The outcome must follow the capture cutoff. Improvement also needs equal-length windows and a documented intervening edit. Spearman correlation compares average ranks on paired observations, orienting lower position as better. Fewer than three pairs or constant values leave it undefined. Coverage is paired sample size divided by eligible graph pages.

[Calibration history](authority.md#schedule-calibration-history) runs `authority-history manifest.json history.json`. Preserve the ordered manifest and all original files. Every run verifies and replays prior pairs, records hashes, separates sites, environments, periods, markets, devices, queries and cohorts, and leaves unchanged history untouched. Compare missing counts, ties and URL sample hashes before interpreting a trend. Supply exports and scheduling separately. Neither command changes the default model or establishes causal lift.
