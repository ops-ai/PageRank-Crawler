# Compare internal authority offline

Run from the repo root with an existing snapshot and a **new** workbook path in an existing directory.

```bash
dotnet run --project PageRank-Crawler -- authority runs/example.test/latest.json authority.xlsx
dotnet run --project PageRank-Crawler -- authority runs/example.test/latest.json calibration.xlsx --observations later.json
```

The command uses no live services. It reads the saved pages and links and leaves the original snapshot, workbook, graph and ordinary scoring rules alone. Keep private inputs and workbooks outside source control. A report can contain URLs, anchor text, queries and edit notes.

## Review a destination

1. Start on **Method** and **Scope**. Confirm the origin, preview status, crawl coverage and assumed HTML rows.
2. **Authority** opens with the largest differences between model ranks. Filter for a high template fraction or a positive rank loss. A page with many navigation sources and zero main sources is easy to discover through common menus but has little recorded editorial support.
3. Filter **Links** by `To` to inspect sources, retained targets, saved anchor text, weights and ambiguous placements. Check the actual links on relevant pages. **Templates** shows how broadly the destination appears across navigation, headers and footers. Consider adding a helpful contextual link only where the reader would benefit. Keep useful menus.
4. A high discounted share can still reflect boilerplate. A repeated call to action inside a main element can keep full weight. A footer link that is the only exit from many pages can keep all their outgoing flow. Review content and placement before acting.

### Authority v1

All models use the same indexable, robots-allowed HTTP 200 HTML pages on the start URL's origin (scheme, host, port). URL matching is ordinal, including path case, query and trailing slash. Exclude capture errors, Search Console-only rows, non-self canonicals and noindex pages. Explicit MIME must be HTML or XHTML. Missing MIME is an assumption based on a document capture or, for legacy snapshots without an evidence version, a title or meta description. Check **Scope** for false positives. An empty population produces no scores.

When **all** otherwise eligible HTML pages are noindex, a separately labeled structural preview uses those direct URLs even if canonicals point to production. It never joins observations. Mixed crawls use only the ordinary eligible population.

Ignore external, self and nofollow links, including page nofollow. On ordinary crawls fold eligible redirects and canonicals to the saved indexable target. Keep one strongest followed placement per directed pair. Repeated anchors and multiple routes through aliases cannot add weight. Each kind's inbound count uses distinct sources by winning placement. Links uses the strongest row's recorded target and anchor, with occurrences summed across contributing rows.

| View | Pair weight |
| --- | --- |
| Equal | 1 for every retained pair |
| Placement | Current region weights of 1 main, 0.5 other or unknown, 0.4 nav, 0.3 header, 0.15 footer |
| Discounted | For a nav, header or footer winner, divide placement weight by √k. Keep other placements unchanged. |
| Main | 1 for a recorded main winner, 0 otherwise |

Here k counts **distinct sources to one resolved destination** across the three template regions together. For example, nine sources divide each template weight by three. A tenth source with a main winner keeps weight 1. Template reach divides k by the number of other eligible pages. Template fraction divides k by observed inbound sources and stays blank for zero sources. The frequency rule is a sensitivity test. It does not identify shared DOM components. Older snapshots can combine the strongest region and a follow decision from different occurrences. **EstimatedPlacement** marks an unknown region or a winning row with a count other than one. Even the main-only graph is then an estimate. A crawl cannot recover every link beyond extraction or crawl limits.

Local PageRank starts uniformly and runs 20 iterations with damping 0.85, uniform restart and uniform redistribution from dangling pages. Each source divides its flow in proportion to outgoing weights, so equal scaling of all its edges cancels. Share divides by total model score. Reported shares retain their original precision. Model ranking and calibration use shares rounded to 12 significant decimal digits to reduce floating-point noise. The top rank is 1 and ties take the mean of occupied ranks. With no main links all pages tie on Main. Rank spread is worst minus best rank. Discount losses compare Placement to Discounted, main losses compare Equal to Main. Positive losses mean rank fell or share decreased. None of these weights are Google estimates.

## Optional observations

Use a JSON array with camelCase keys. This example assumes the saved graph was captured on June 1, 2026 UTC. It illustrates the schema and intentionally lacks enough pages for a correlation.

```json
[
  {
    "url": "https://example.test/Guides",
    "start": "2026-06-08", "end": "2026-06-14",
    "market": "US", "device": "mobile", "query": "coffee guides",
    "cohort": "guides-medium-demand-low-backlinks-reviewed",
    "impressions": 240, "position": 5.2, "relevance": 0.9,
    "baselineStart": "2026-05-25", "baselineEnd": "2026-05-31",
    "baselinePosition": 8.1, "editDate": "2026-06-02",
    "editNote": "Added links from two related guides"
  },
  {
    "url": "https://example.test/Guides",
    "start": "2026-06-08", "end": "2026-06-14",
    "market": "all", "device": "all", "query": "all",
    "cohort": "guides-medium-demand-low-backlinks-reviewed",
    "verifiedGooglebotVisits": 0, "indexed": true, "canonicalAgreement": false
  }
]
```

- Require `url`, `start`, `end`, `market`, `device`, `query` and `cohort` for every row. Use literal `all` for dimensions that do not apply. Keep page-wide bot logs and URL inspection separate from query-specific exports. Keep provider, search type, language, filters and units fixed within a cohort.
- Preselect cohorts using historical demand, external backlinks, content quality and other relevant controls. Collect comparable observations independently of model scores. Use distinct cohort identifiers for different interventions, control groups or matching criteria. The tool cannot verify manual matching, bot identity, the timing of supplied data or edit isolation.
- Dates are inclusive UTC calendar days. Start outcome windows and edits strictly after the latest UTC day of crawl start or recorded page HTTP completion. Request completion uses the saved start plus elapsed milliseconds, falling back to the request start if the duration is missing. Verify crawl completion separately, especially for legacy snapshots. Exclude partial days. Include each URL once per window, market, device and query. The command rejects malformed rows, foreign origins and duplicate keys. **Observations** records unmatched URLs without substituting a canonical or lowercased URL.
- All metrics are optional. Use omission or null for unknowns. Zero is measured. Supply Search Console impressions and verified Googlebot visits as nonnegative integer counts below 2⁵³, finite average position from 1 to below 1 billion only when impressions are positive or unknown, indexed and Google canonical agreement as booleans and independent query relevance from 0 to 1. Use inspection evidence in the observation window. Do not infer zero from a missing export row.
- For a ranking change, supply all five baseline and edit fields shown above plus later position. Baseline and outcome must have equal durations. End the baseline before crawl day, then document an edit strictly after the crawl and before the outcome. Compare the same query and filters. Improvement is baseline minus later position, so 8.1 to 5.2 yields +2.9. Both positions must fit the same numeric range. To preserve ties in the workbook and comparisons, subtract in decimal arithmetic and round the change to six decimal places, with midpoints rounded away from zero. The change comparison also groups by baseline dates and edit day.

**Calibration** reports descriptive Spearman correlations by exact period, market, device, query and cohort for each model and metric. Every model uses the same eligible observations within a comparison. Average ranks are recomputed on that sample. Positive values indicate stronger authority aligned with larger counts, true indicators, higher relevance, lower position or greater improvement. Check submitted and matched rows, missing metric counts, sample size and ties (sample minus distinct values). Coverage is sample divided by all eligible pages in the graph, even for a narrow cohort. Fewer than three pairs or a constant variable leaves correlation blank with a reason. Small groups, overlapping periods, confounding, repeated tests and selective coverage can all mislead. Evaluate again on later independent windows and other sites before drawing conclusions. The report neither selects a model nor estimates causal lift.
