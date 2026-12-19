# Compare search evidence with page communities

Run `report snapshot.json review.xlsx --search-plan plan.json` with a local
plan. The same option works with crawl and gsc. Keep plans, exports and
workbooks private. The report reads the specified files locally. It never
requests a provider account, fetches ranking URLs or edits website content.

```json
{
  "brands": ["Example Fitness"],
  "targets": {"gym in columbus": "https://preview.example.test/Columbus/"},
  "demandExports": [
    {
      "source": "Ubersuggest",
      "market": "US",
      "language": "en",
      "captured": "2026-01-02",
      "siteDomain": "example.test",
      "keywords": "terms.csv",
      "rankings": "positions.csv",
      "gsc": "scoped-search.csv"
    }
  ]
}
```

Use one entry per provider, country, language, device, owned domain and
capture date. Supply a two-letter country code and an ISO date. The optional
`device` defaults to unknown. Unknown and all are separate scopes. The owned
domain defaults to the tested host. Set it explicitly when testing a preview.
Use sanitized UTF-8 CSVs with headers. Relative paths start at the plan's
directory. For rows without scope columns, verify the scope before declaring
it in the plan. If supplied, Market, Country, Language, Device, Date and
Retrieved must agree with the entry. Use a single capture per file.

## Local files

**keywords** requires Keyword and Monthly searches. Leave volume blank for
unknown and enter 0 only for a reported zero. Optional columns include Alias
of, Volume source, Cluster, Intent and Editorial action. Only the plan's
targets set preferred URLs. Older preferred path columns are ignored.

```csv
Keyword,Monthly searches,Alias of,Cluster,Intent,Editorial action
gym in columbus,90,,Local,Visit,Verify hours and directions
gym columbus,90,gym in columbus,Local,Visit,Check place intent
```

Use Alias of for a confirmed variant of an exact keyword in that file. No
chains. Variants share one preferred destination, with conflicting choices
rejected. Case and whitespace normalize for demand matching. CSV terms
retain punctuation, so C# and C++ can have separate volumes. The existing
search plan validates target keys by their words. It rejects keys that
reduce to the same words, such as C# and C++. Use separate plans to test
those two assignments.

The report preserves reported volumes and counts a consistent
volume once per explicit alias or case/spacing group per capture. Conflicts
leave the counted volume blank. Providers can group other variants such as
singulars and plurals. **Do not sum these estimates as a market total.**

**rankings** is optional. Retain each distinct domain, query and HTTP(S) URL.
Include the owned domain if available. Use positive integer positions. Supply
Lost and a blank position only for explicit evidence of a loss. Missing
competitor rows, export limits and missing owned positions stay unknown.

```csv
Query,Domain,Position,Ranking URL,Status
gym in columbus,peer.test,7,https://peer.test/Gym,Ranked
gym in columbus,example.test,,https://example.test/old/,Lost
```

The importer also accepts country-specific headers such as Monthly searches
US and US position, Ranking URL as exported, and English / United States for
the US English map. Use the separate ranking-page file for URL evidence.
Domain-only columns, estimated visits and secondary volume figures are
ignored. A bulk map alone cannot establish a ranking destination.

**gsc** is an optional scoped Search Console export. Supply a single window
ending on or before the capture date. Position may be blank. Use blank Page
for a property observation. Keep query-page rows separate. Do not fabricate
pairs by joining independent Queries.csv and Pages.csv tables.

```csv
Query,Page,Impressions,Clicks,Position,Start,End
gym in columbus,,30,2,5.2,2025-12-01,2025-12-31
gym in columbus,https://preview.example.test/Columbus/,18,1,6,2025-12-01,2025-12-31
```

Use `--baseline` to allow production page URLs alongside preview URLs.
Explicit redirects take precedence over exact path and query projection
across those two origins. Keep URL case, slash and query. This comparison
does not verify routing. To use saved, unsegmented performance data, omit
gsc and set `useSnapshotGsc` to true with market ALL, language all and
device all. The tested snapshot takes precedence over its baseline. Consult
Search Scope for coverage warnings. Keep aggregate snapshot metrics separate
from country-specific evidence.

## Reading the workbook

1. Verify source, dates, crawl, preview status and file coverage in **Demand
   Scope**. Historical captures reuse the tested crawl and current plan.
   They describe changes in provider evidence, not historical site changes.
2. Compare **Demand Communities** with [Topic Authority](topic-clusters.md)
   using the URL and Editorial or Structural ID. K groups share keyword
   hits in titles, H1s or URLs. C groups share title/H1 tokens. Q groups
   share exact paired GSC queries in this capture. Brand-only keyword hits
   and configured brand tokens in headings are excluded from similarity.
   They remain available for target checks. These are text proxies for
   topics, without entity identification or search-engine authority scores.
3. Inspect **Pillar Page Gaps** for preferred pages, editorial cluster size,
   matching members, other URLs, map actions and proposed checks. A missing
   hit can reflect keyword capture. Verify Page Stats and Link Detail.
4. In **Keyword Competition**, compare the preferred destination or first
   available candidate with each alternative. Inspect **Demand Landing Pages**
   for original URLs, clicks, impressions and average positions. Measured
   zeroes remain visible here. Only page pairs with positive impressions
   contribute to GSC leaders, competition and query groups. The highest
   impression count leads, then most clicks. Exact ties remain visible. Property
   metrics repeat across candidate comparisons. Never sum those rows or
   infer property totals from page observations.
5. **Competitor Gaps** shows the best returned peer and owned ranking plus
   each source URL. OwnedRankAlignment compares the best currently ranked
   owned URLs with the preferred destination independently of GSC. Review
   any mismatch even if the owned page outranks its peers. The report
   preserves ties and maps redirects and baseline paths before comparison.
   Missing targets, absent or lost-only owned ranks, and origins that remain
   different after mapping leave alignment unknown.

   Change is current minus previous position for the same
   provider, scope, exact query, domain and URL in adjacent supplied captures.
   Negative indicates improvement. Check coverage before attributing gaps.

The three similarity graphs use weighted Louvain separately. The weight is
shared features divided by the union. Edges require at least 25% overlap
and at least one shared feature, or two for content. Features on more than
64 pages and features exceeding the 250,000 candidate-pair budget are skipped
when counting shared features. Demand Scope reports skips. Blank groups have
no qualifying edge. Group IDs are local to the graph and capture.

Pair comparisons use the full feature sets. Local and visit intent, structural
address evidence, tutorials and benchmarks prompt separate review. Other
pairs flag possible duplication with at least 80% content overlap and three
reference terms, or 80% query overlap plus 50% content overlap and two
reference terms. These heuristics cannot establish causality or justify a
merge. Check full page content, user needs and unique local utility first.
