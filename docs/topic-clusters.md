# Reviewing internal link communities

Open **Topic Clusters** from PageRank or Crawl Summary. Start with Editorial.
Use **View pages** to open the first matching Topic Authority table, then
filter by Cluster and follow **Next sheet** if the group spans several tabs.
Use **View topic** to return. Compare the same URL in Structural. A page
connected only in Structural may depend on menus or lack main-region markup.
Check Link Detail before changing a page. A topic label is inferred from page
content. It is separate from the links that determined membership.

## What the snapshot supports

Both views use crawled, robots-allowed HTTP 200 pages without a fetch error.
They accept HTML and XHTML and assume HTML if older snapshots lack media
types. The normal population is indexable pages. If there are none, the
preview view uses only pages marked noindex. Check the deployment environment
separately. The report does not change indexability or verify production.

Each graph counts one followed internal pair per direction, keeping its
highest positive finite placement weight. Repetitions contribute no extra
weight. Both endpoints must be in scope. Self-links, missing destinations
and page-level nofollow sources are excluded. Structural uses all regions.
Editorial requires the saved main region, which also covers articles.
Main can still contain boilerplate. Missing region evidence cannot establish
an editorial link. Older snapshots can collapse mixed placements and
nofollow evidence into one pair. Check the page when that distinction matters.

## Reading the results

- Local weighted Louvain uses resolution 1. Directions add for partitioning.
  Nodes are visited in ordinal URL order and communities are contracted
  between levels. The bounded search stops after at most 50 sweeps per level
  and 20 levels. Other engines can find different partitions. Compare URL
  membership overlap across runs. Cluster IDs have meaning only in one report.
- Internal pairs and cross counts retain direction. Cohesion is twice the
  internal weight divided by twice the internal weight plus all crossing
  weight. An isolate has no incident pairs. Its cohesion and authority are
  blank. A connected singleton can have zero cohesion.
- Labels favor keywords supported by at least two pages, then shared title
  and H1 terms. Support counts are discounted by site frequency using
  `count × ln(1 + pages / frequency)`. A site-wide term cannot distinguish
  smaller clusters. A single heading or title is shown as a fallback only.
- Topic share is directed, weighted PageRank inside the cluster. Each page
  starts with a restart weight of one. For a shared keyword, title, H1
  and URL hits add two each and any heading or body hit adds one more. For a
  shared token, title adds one and H1 adds two. Restarts and dangling mass
  follow those normalized weights. Without shared terms, restarts are
  uniform. The calculation runs 50 iterations at damping 0.85. Shares sum
  to one within a linked cluster. The highest share, with URL as tiebreaker,
  selects the representative. A singleton represents itself.
- **Label targeted** requires a keyword hit in the title, H1 or URL, or
  a title/H1 match for a shared token. It stays blank without a shared label.
  A topic mismatch flags a representative without that evidence, even if it
  mentions the keyword elsewhere. Review the inferred topic and links before
  treating the top-ranked page as a pillar.
- A possible pillar gap means an editorial group of at least three pages
  with a shared label lacks a page targeting the label and receiving links from
  at least half its peers. Check whether one overview would genuinely help
  readers. This heuristic does not measure search demand or Google rankings.
