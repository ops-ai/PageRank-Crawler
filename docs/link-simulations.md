# Review contextual link edits offline

Use a saved snapshot and an optional [search plan](../README.md). The workbook
contains local estimates for editorial review. It never publishes links. Scores
cannot predict search rankings, indexing or traffic.

```sh
dotnet run --project PageRank-Crawler -- report snapshot.json review.xlsx --locations off --search-plan plan.json
```

A plan can specify the preferred landing page even without Search Console data.
Use exact tested URLs. When a baseline is supplied, an explicit redirect mapping
takes precedence and baseline URLs are projected to the tested origin by path
and query. Check that these proposed routes actually correspond.

```json
{
  "brands": ["Toggly"],
  "targets": {
    "feature flags": "https://preview.example.org/feature-flags",
    "feature flag": "https://preview.example.org/feature-flags"
  },
  "priorityUrls": ["https://preview.example.org/sdks"]
}
```

## Make a review copy

1. Open **Link Opportunities**. Review the anchor, evidence, source, destination
   and possible loss. Check the surrounding paragraph and user intent. The
   **remove** rows stress-test existing links. They are never removal advice.
2. Set **Decision** to **Accept** or **Reject** on the rows you review. Leave
   other cells unchanged. Save a separate copy as `choices.xlsx` and close it.
   The command reads every continuation sheet, including filtered rows.
3. Run the command below. It checks the recorded crawl time and start URL and
   validates each accepted pair against the supplied snapshot. It exports
   only accepted edits to `choices.reviewed.csv`, then runs the combined
   simulation in `choices.reviewed.whatif.xlsx`. With no accepted rows or
   an existing CSV, export stops. Use a fresh copy name for another review.

```sh
dotnet run --project PageRank-Crawler -- whatif choices.xlsx --snapshot snapshot.json
```

To replay that CSV independently, run `whatif choices.reviewed.csv --snapshot snapshot.json`.
The delta workbook is replaced. Preserve the reviewed workbook for anchors,
evidence and rejections. The CSV carries just `action,from,to` and quotes
URLs containing commas. Repeated actions count once. Conflicts skip both
actions for the same pair with a warning. The legacy `whatif edits.csv`
still uses the latest available snapshot across hosts and writes
`<host>-whatif.xlsx`. Prefer an explicit snapshot to avoid using another crawl.

## Read the evidence

**Link Suggestions** preserves the older crawl-time keyword list. **Link
Opportunities** recalculates from saved evidence and the current plan.
Targets come from mapped queries, unambiguous title/H1 keyword matches or
specific shared heading terms. The analysis looks for a main, article or
paragraph sample, suppresses repeated samples seen on three or more pages,
and uses visible-body counts when samples are absent. Heading-only proposals
need editorial placement. Shared neighbor overlap measures intersection over
union of incoming and outgoing main-content neighbors. Weak inbound coverage,
preferred destinations, source share, topic membership, context and overlap
influence the shortlist. A menu, nofollow placement or redirect to the
destination already counts as a link. Known near-duplicate destinations and
common utility paths are withheld.

**Authority Simulation** starts additions and removals separately from the
original graph. A single row tests one edit alone. A cumulative row includes
all earlier steps for the same action. Portfolio rows mark steps 10, 25 and 50
when available. Compare the newest target with its original share. Marginal
change compares the preferred portfolio with the previous step. Total losses
include all declining pages, including an edited target. The delta workbook
lists every page for the combination actually accepted.

- Both sides use local directed PageRank, 20 iterations and damping 0.85.
  Uniform restarts include disconnected nodes. Stored scores are ignored.
  Followed pairs across all regions use their maximum positive finite weight.
  Adds model one main-content placement with weight 1. Removal drops every
  placement for a direct pair. Redirect aliases are excluded from removals.
- The projection uses eligible internal HTTP 200 HTML. Missing legacy MIME
  is treated as HTML. In a noindex-only preview, same-path and query
  cross-origin canonicals are permitted. Raw indexability stays unchanged.
  Depth counts directed clicks from the resolved crawl start. Redirects
  add no clicks. Unreached sources cannot produce recommendations. Blank
  depths in the delta workbook mean no observed path.
- Cohesion is the fraction of main-link weight within the original editorial
  communities. Blank means no weight. The partition remains fixed so changes
  reflect edits. Coverage depends on the saved crawl and region samples.
- Preferred pages are distinct eligible mapped targets and priority URLs.
  Without either list, the shortlisted addition destinations stand in.
  Each starts at weight 1 plus the natural logarithm of one plus its measured
  page impressions. Missing demand keeps weight 1. Divide by total weight
  before multiplying by shares and summing. With no eligible portfolio,
  weighted fields are blank and marginal gain uses the edited target.
- Candidate discovery stops at 100,000 comparisons and reports truncation.
  The shortlist gives different destinations a turn before filling up to 50
  rows per action. Each step recomputes marginal effects for the first
  remaining candidates in editorial order, then selects the greatest gain
  even when all choices have costs. The window is 100,000 divided by
  pages plus pairs, rounded down and bounded to 1–50. The workbook reports
  its size. This greedy order cannot guarantee a global optimum.
