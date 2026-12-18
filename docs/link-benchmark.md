# Test link suggestions against later crawls

**Keep the [phase 4 heuristic](link-simulations.md).** The example below
fails the coverage requirement. No default ranking, website link, database
record or workbook changes when you run this offline experiment.

## Freeze the inputs

Choose the time windows, reserve a different site and record known disruptions
before examining outcomes. Keep an untouched copy of each dated snapshot and
the manifest. Do not use a rolling latest file. Use the same start URL,
crawler settings, seeds and rendering conditions within each window.

```json
{
  "pairs": [
    { "split": "temporal", "earlier": "news/jan.json", "later": "news/feb.json" },
    { "split": "temporal", "earlier": "news/feb.json", "later": "news/mar.json" },
    { "split": "site", "earlier": "shop/jan.json", "later": "shop/feb.json" },
    { "split": "site", "earlier": "shop/feb.json", "later": "shop/mar.json",
      "compromised": "Navigation release and changed sitemap seeds" }
  ]
}
```

```sh
dotnet run --project PageRank-Crawler -c Release -- benchmark manifest.json comparison.json
```

Use a new output filename. Paths are absolute or relative to the manifest.
The report records SHA-256 hashes of the manifest and both snapshots per
window, dates, versions, ranked URL pairs, scores, editorial reasons,
observations and limitations. Preserve the commit and runtime version with
it. Keep inputs and reports private. Redact URLs and account-specific details
before sharing findings.

- Supply 1–100 pairs. Missing splits produce an insufficient-evidence decision.
  Dates come from snapshot `crawledAt` values with explicit UTC offsets.
  Require strictly increasing instants within each pair. Windows for a domain
  must be chronological and nonoverlapping. Shared boundaries need identical
  snapshot bytes.
- Reserve entire registrable domains, including their subdomains, for one
  split each. Keep mirrors, affiliated sites and copies of the same content
  together. URL checks cannot detect independent domains with shared content
  or prove the original capture time.
- Mark compromised windows with a nonempty explanation. They still produce
  descriptive observations and block qualification. Changed saved crawl
  limits are flagged automatically. Unknown legacy limits, altered seeds,
  experimentation, render failures and content releases require manual review.
  Supply `"synthetic": true` at the manifest root for simulated data.

## What the experiment measures

The `snapshot-links-v1` feature set uses only the earlier local crawl. Models
fit separately on each earlier graph, including the reserved site's own
historical graph. There is no supervised training, parameter sharing, tuning
on the holdout, or use of future links to pick a shortlist. Historical files
can have later search imports. The benchmark omits GSC-only pages, imported
impressions, stored authority scores and external search plans. A workbook
using demand or mapped targets can therefore differ.

| Model | Ranking of the same eligible additions |
| --- | --- |
| `phase4-portfolio-v1` | Actual Link Opportunities addition order from the phase 4 simulation with equal inferred target weights. The score is marginal gain at each step. |
| `neighborhood-cosine128-v1` | Cosine of 128-dimensional vectors of incoming and outgoing main-link neighbors. SHA-256 of each neighbor URL selects a signed bucket. Reciprocal edges contribute twice. Collisions can distort similarity. |
| `directed-two-hop-v1` | Probability of reaching the target after two uniform choices among outgoing main links. |
| `topic-inbound-deficit-v1` | Rank unusually underlinked destinations by their shortfall from the topic mean main-link indegree divided by one plus that mean. |

Phase 4 bounds discovery at 100,000 comparisons and shortlists up to 50
additions. Reranking uses at most 100 endpoint vectors and preserves baseline
order on ties. Compare ranks within a method. Scores use different units.
The benchmark cannot detect missed opportunities outside the shortlist.

Every top 10 and top 25 is fixed before the later file is read. Match exact
case-sensitive URL pairs on mutually eligible pages. An `added` outcome means
the later crawl recorded a single direct, followed main-content placement.
When a pair occurs more than once, the saved region and follow flag can
come from different anchors. A followed menu link and a nofollow main link
can look like a followed main link. The benchmark marks every such repeated
apparent addition unknown and blocks qualification, even when some repeated
placements may be genuine. A menu or nofollow link alone does not count.
A newly crawled endpoint cannot enter the earlier shortlist.
Missing or ineligible endpoints, a changed preview scope, a source
link-count mismatch, or invalid region or weight make the observation
unknown. No backfilling.

For each source, the crawler saves `linkExtractionLimitReached` from the
rendered link list or the raw HTML fallback before grouping links. At
2,000 entries the indicator is true even if later processing drops self-links
or non-HTTP destinations. A hit in either crawl makes that source's outcomes
unknown and prevents qualification. The retained occurrence count can also
reveal a hit but cannot rule one out. Missing or null indicators in older
snapshots mark affected outcomes `provisional`. The report keeps descriptive
metrics for those windows and blocks qualification. Never fill in a missing
indicator from the retained count.

- **Precision at K** is observed additions divided by K only when every slot
  is observed. Otherwise it is null. The separate observed rate uses only
  known rows. Its 95% Wilson interval is descriptive. Suggestions share
  pages and adjacent windows share history, so this interval cannot establish
  a significant difference between models.
- **Target coverage** is distinct destinations returned divided by distinct
  destinations in the shared shortlist. **Stability** is the Jaccard overlap
  of top URL pairs with the previous window's predictions for the same start.
  It is null without comparable history or for an empty union.
- **Editor false positives** count explicit rejections only. A `not-seen`
  outcome says nothing about editorial quality. Without reviews the count
  is null. Organic performance, indexing and Google rankings remain untested.
- **Cost** reports elapsed milliseconds and managed bytes allocated on the
  calling thread during ranking. The baseline includes candidate discovery
  and simulation. Add each challenger's incremental cost to that baseline.
  These figures include warm-up effects and exclude file I/O and evaluation.
  They do not measure peak memory.

## Predeclared screen and review

Require at least two windows per split and at least five distinct added
shortlist pairs per split. Every supplied window must span at least seven
days, have 25 or more suggestions, complete observations across the shortlist,
at least one observed addition and no compromise, preview, changed limits or
truncated discovery. At both K values in **both** splits require at least
**five percentage points** higher mean precision than phase 4, weighting
windows equally, with no target coverage loss in any window.

A qualifying method can only enter `candidatesForHumanReview`. Review the
underlying paragraphs and landing pages independently of later outcomes.
Look for intent mismatches, redundant anchors and utility links. Keep an
audit of reviewer, date and rationale alongside the inputs. To score
judgments, append a `reviews` array to the corresponding pair, using exact
earlier candidate URLs and one `accept` or `reject` per reviewed pair.

```json
{ "reviews": [
  { "from": "https://temporal.example/0/A", "to": "https://temporal.example/0/C", "decision": "reject" }
] }
```

Rerun to a new report. Judgments never enter the ranking. Human review and
explicit adoption approval remain mandatory. No result switches on a model.
Use the ordinary report command for the deterministic baseline.

## Reproduce a controlled comparison

The optional Python 3 fixture generator writes six synthetic snapshots in
a new directory. The CLI itself uses only the existing .NET project.

```sh
python3 docs/link-benchmark-example.py demo
dotnet run --project PageRank-Crawler -c Release -- benchmark demo/manifest.json demo/comparison.json
```

Each synthetic domain repeats eight topic groups with links A → B, D → B and
B → C. The January 11 crawl adds A → C and January 21 adds D → C in every
group. For example, the first two-hop suggestion on January 1 links
`/0/A` to `/0/C`. The baseline starts with `/0/C` to `/0/A`.

| Method | Temporal mean P@10 | Temporal mean P@25 | Site mean P@10 | Site mean P@25 |
| --- | ---: | ---: | ---: | ---: |
| Phase 4 | 0% | 0% | 0% | 0% |
| Embedding | 0% | 2% | 5% | 2% |
| Two-hop | 80% | 32% | 80% | 32% |
| Inbound deficit | 0% | 0% | 0% | 0% |

The first two-hop top ten cover 8 of 32 targets versus the baseline's
10 of 32. The two-hop model fails the coverage test even with planted
positives. The two domains deliberately repeat a toy pattern, so this
exercise cannot demonstrate transfer to another publisher. No editors or
search results were observed. The automated leakage control shows how
sorting on later additions can manufacture 10 hits in 10 while the frozen
baseline has zero.
