# Audit internal navigation

Replay a saved crawl to see which pages visitors can reach by following links from the exact crawl start.

```sh
dotnet run --project PageRank-Crawler -- report staging/snapshot.json routes.xlsx \
  --baseline production/snapshot.json --search-plan plan.json
```

Both flags are optional. A plan can contain the following fields.

```json
{
  "priorityUrls": ["https://stage.example.test/stores/A/"],
  "targets": {"north location": "https://stage.example.test/stores/A/"},
  "redirects": {
    "https://example.test/": "https://stage.example.test/",
    "https://example.test/finder": "https://stage.example.test/find/",
    "https://example.test/StoreA": "https://stage.example.test/stores/A/"
  }
}
```

## Content Islands

Filter to **Structural** to see all followed internal links, including navigation. Compare **Editorial** to isolate links saved in the main content region. Verify region capture on old snapshots. Missing regions contribute only to Structural. Each directed pair of final pages counts once, even for repeated menus, multiple placements or aliases. A direct link takes precedence as evidence. Otherwise the first ordinal href wins. Page and link nofollow suppress outgoing clicks.

A breadth-first search from the resolved start supplies click counts and a reproducible shortest route. Ties use ordinal destination URLs, preserving case, query and trailing slash. HTTP 301, 302, 303, 307 and 308 hops to a captured internal destination cost no extra clicks. Brackets show observed status or identify final-only evidence. Canonical tags do not supply a path. Use **Previous URL** and **Link href** to reconstruct paths longer than the 16-click display window. Cells over 8,192 characters show a truncation notice. Replay with the same inputs for the complete analysis.

The graph includes successful, allowed HTTP 200 HTML pages on the start host and port, including noindex and canonicalized transit pages. Legacy missing MIME is assumed HTML. The preview label identifies a run with no eligible indexable page and observed noindex content. Indexability stays unchanged. A missing start, failed response, invalid redirect or uncrawled target leaves coverage unknown.

Use **Weak component** and **Graph** together to list the disconnected set. A guide may link out to the rest of the site and share its weak component yet have no way in. **Sitemap-only candidate** means a non-start sitemap page with no observed structural inlinks. Depth zero is also possible for manually seeded URLs. Seed provenance cannot be inferred from depth. Check crawl caps, pattern omissions and unresolved links before adding a route. A missing path in the capture does not prove a live outage.

For a location check, filter **Target evidence** to priority URLs, query assignments or store candidates. Look for the finder in **Shortest click path**. If another route is shorter, verify the finder itself is reachable, then filter **Link Detail** to its outgoing links and check the destination, redirects and nofollow. Confirm store status and identity before recommending edits.

## Critical Paths

Weak bridges and articulation pages come from an undirected traversal. Each displayed row tests one removal by repeating directed search from the start. Removing an ordered link pair suppresses all its placements and aliases in that direction. A reverse link remains. Losing a page excludes the removed page itself. A zero means no additional loss, even when an undirected cut exists. Inspect the witness URL, path and alternate. The report lists up to three affected target examples and counts distinct resolved targets. Removing the start eliminates the entry point by definition.

Betweenness is the sum of fractions of directed shortest paths through each intermediate page, excluding endpoints. Equal scores share a rank. Within each graph, Brandes uses all sources up to 128, then evenly spaced source indices in ordinal URL order. The sample shrinks further to fit 12 million page-plus-pair visits, with at least one source on a nonempty graph. The raw sum is comparable within that graph and sample only.

Candidates include bridges, articulations, the top 20 positive betweenness ranks, shortest-path tree edges and internal tree pages. Every actual loss must interrupt the original route. Test up to 512 candidates, fewer when 20 million page-plus-pair visits would be exceeded, with at least one test when candidates exist. Prefer page and tree checks, then downstream target counts, weak cuts, subtree size and score. The sheet shows tested and total counts. Untested candidates remain unknown.

## Graph Changes

Pair baseline and tested URLs explicitly with **redirects**. For destinations expressed on the production origin the report substitutes the tested origin, keeping the exact suffix. Only same-origin runs fall back to identical URLs. Unmapped cross-origin paths and unavailable destinations remain unknown. The plan expresses expected routing. **Launch Checks** covers observed redirects. Gained and lost routes compare observed reachability when both pages and starts are present. Compare the paths as well, since identical depth can hide changed intermediate pages.

Community shifts use the weighted Topic Clusters partitions independently for each snapshot and graph. Only unambiguous one-to-one matches with topic evidence on both sides form the comparison set. A shift counts lost and gained mapped peers of the matched page. Local cluster IDs identify rows within each run. Missing peers, redirects and differences in indexability can reduce comparison coverage. These diagnostics describe saved crawls and make no prediction about Google rankings.
