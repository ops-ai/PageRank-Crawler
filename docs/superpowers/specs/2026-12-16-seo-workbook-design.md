# SEO crawl workbook design

Approved on December 16, 2026 for PageRank-Crawler. [Design brief and interactive preview](https://chatgpt.com/space/page_e8039ac08b808191b6601250a64f46b6) · [Implementation plan](../plans/2026-12-16-seo-workbook.md)

A reader opening the SEO crawl workbook should see which issues to fix first, find the affected pages, and verify the evidence behind each finding.

## In scope

- **Rank by impact first.** Put the most consequential issues first. Within the same impact level, show findings affecting more distinct pages first. Count each affected URL once per finding.

- **Show one shared problem per row on Fix First.** Group findings that someone can address together. Link each group to the full list of affected pages and the observations that support it.

- **Keep investigations on Needs Review.** A confirmed problem stays on Fix First even when the remedy needs verification. State the verification step on that row. Use Needs Review when the evidence leaves the existence of a problem open to judgment.

- **Deliver one comprehensive workbook.** Open on Fix First. Put detailed analysis and reference tabs at the end. Use names readers can understand without knowing the implementation phases.

## Seven design decisions

The December 16 portal preview groups 215 source issue rows into six confirmed fixes and 89 reviews. Those 95 findings form the first baseline. Each reference leads to the underlying evidence. Counts reflect this snapshot and the proposed grouping rules.

### Prioritization and repair decisions

**1. Show a likely repair and the evidence for it.** Keep a confirmed broken link on Fix First. Show the failed URL, a possible replacement, the reason for the match, and the next step. When identity or availability is uncertain, call out the exact fact an editor needs to verify before editing.

| Example | Crawl evidence | Suggested action |
| --- | --- | --- |
| West Liberty | The broken path names 2310. The similar page names 2336, returned 200 and displayed “Location Coming Soon!” | Confirm the store identity and opening status before choosing a URL. |
| Oxford | The path ending in `153-south-washington-st/` returned 404. The brand directory links to the working `153-south-washington-street/` page, whose structured address agrees. | Show the working page as a likely match with both supporting facts. |
| Privacy policy | The broken policy link appears on the membership terms page. Both `/privacy-notice` and `/website-and-mobile-privacy-notice` returned 200. | Ask the content owner which policy applies. |

**2. Rank by consequence and observed reach.** Use issue severity, evidence of a path from the homepage, internal PageRank, and available Search Console clicks and impressions to explain impact. Sort within impact levels by distinct affected page count. Show absent traffic data as unknown. In the preview, five broken destinations have a referring page reachable from home. Livonia has one referring page with no observed path and appears below them. Source PageRank breaks otherwise equal ties. These are illustrative priority rules.

**Work by source page.** Thirteen broken links appear on six source pages. Eight links occur on three directories with no observed incoming links. Filter Affected Pages by source URL to see the five edits on `/locations/locations-ewc` together.

**3. Give orphan pages the appropriate review.** The 43 sitemap URLs with no observed incoming links lead to three decisions. Review where the 23 indexable pages belong in navigation. Check indexing and sitemap intent for the 19 noindex pages. Verify the destination and sitemap entry for the redirect.

**4. Consolidate checks that require one decision.** The same six Login URLs share a title and H1. Give the editor one question about the login flow with both observations per URL. Preserve each underlying check, and keep unrelated fixes separate even when they affect the same page. The preview combines two title and H1 pairs of groups and consolidates 37 orphan review groups into three. That reduces 125 reviews to 89.

### Neighborhood planning and progress across crawls

**5. Discover neighborhoods across brands.** Compare a geographic inventory and editor selections with the complete store inventory. Use place names in titles as evidence of existing coverage. The preview checks 165 geocoded pages across five brands. Thirteen have coming-soon headings and are held for verification. Keep the geographic source, date, brand, excluded locations and reasons visible.

**6. Recommend create, improve or defer.** Show the opportunity assessment above the nearby stores. Consider search demand, existing directories and location pages, shared destinations, operating status, and distinctive local information. Recommend where to link from and which stores to link to. In the sample, Short North and German Village share two of three candidates. Improve existing Short North coverage and defer a dedicated German Village guide until local demand and the guide’s distinctive value are clearer.

**7. Track findings across comparable crawls.** Show a stable finding ID on the work list, in the evidence and in Finding History. Keep the ID tied to the site, issue and subject when priority, link counts, row order or wording change. Track each underlying observation so a regrouping alone cannot create a resolution.

| Status | Evidence required |
| --- | --- |
| Baseline | First comparable observation. Two copies of the same snapshot count once. |
| New | A comparable earlier check ran without this finding. |
| Persistent | The issue remains. Show previous and current affected page counts, URLs gained or lost, and the net change. |
| Resolved | The same subjects were rechecked successfully and the issue cleared. |
| Regression | The issue returned after a verified resolution. |
| Unverified | The subject was skipped, coverage changed, or the relevant input was unavailable. Keep the last verified state visible. |

The portal run has one distinct snapshot. The preview demonstrates the baseline and navigation back to evidence. Later states need comparable runs to verify.

## Workbook layout

On **Fix First**, show the recommended action, the reason for its priority, and the number of distinct affected pages. Include a linked count of groups awaiting review. Count confirmed fixes and review groups separately.

On **Needs Review**, state what the crawler observed, why the observation may be intentional, and what to verify before making a change. Apply the same grouping rule to both lists. A shared problem appears in only one list.

Link each group to its entries on **Affected Pages**. Show the observed value, evidence source, and a way back to the group. Where there is no page URL, use the actual subject, such as a keyword or business profile.

### Design review using the portal crawl

The examples and interactive preview use the December 16, 2026 portal crawl. The suggested destinations, priority labels and neighborhood recommendations illustrate editorial decisions. Browser interactions demonstrate the intended Excel workflow.

**Fix First**

| Impact | What to fix | Why it matters | Pages to edit | Evidence |
| --- | --- | --- | --- | --- |
| High | Repair links to Pittsburgh West Liberty | Three location directories send visitors to a 404 page. | 3 | View links |

Selecting **View links** opens the group on **Affected Pages**. The broken destination appears once above the referring pages so the reader can see which URL failed and where to make the edits.

**Affected Pages · Pittsburgh West Liberty**

Destination `/locations/clean-express/pittsburgh-2310-west-liberty-avenue` returned **HTTP 404**. The crawler found the link in the main content of all three pages.

| Page to edit | Link text to find | Page status |
| --- | --- | --- |
| `/locations/locations-clean-express` | Clean Express - Pittsburgh West Liberty | 200 |
| `/locations/locations-clean-express-pittsburgh` | Clean Express - Pittsburgh West Liberty | 200 |
| `/locations/locations-ewc` | Clean Express - Pittsburgh West Liberty | 200 |

Use **Back to Fix First** to return to the same finding. Check the street number and opening status before editing these three links.

**Needs Review**

| Observation | Question to resolve | Pages | Evidence |
| --- | --- | --- | --- |
| Six URLs share the title and H1 “Login” | Do they show the same login form with different return paths? | 6 | View pages |

**View pages** opens all six rows on Affected Pages, including `/login` and `/login?ec=302&startURL=%2Fmembership`. Show the full path, title and H1 for each. **Back to Needs Review** returns to the same group.

**Data Sources** shows the 11 optional field mappings that lacked input. These count toward data coverage only.

**How grouping works.** The portal crawl found 48 URLs sharing 19 repeated titles. Grouping by the exact title puts the three West Toledo stores together and the six Login URLs in their own group. For broken links, group by destination and list the referring pages where someone can edit the links. Count distinct pages separately from individual links.

## Tab names and order

Open with **Fix First → Needs Review → Affected Pages → Crawl Summary**. Follow with **Neighborhoods**, **Store Coverage**, and **Finding History**, then the technical reports and reference material.

### Neighborhood discovery and manual selection

**Use both sources.** Discover nearby neighborhoods using geographic data, existing store pages and available search demand. Let editors select additional neighborhoods to investigate. Show each neighborhood once per city, with both sources visible if a discovery overlaps a manual selection. Removing a manual selection keeps any independent discovery visible.

**Use an adaptive radius.** Start at two miles and expand only as far as the third suitable location, up to five miles. Show how many qualified within two miles and flag the stores added by expanding the search. When fewer than three qualify within five miles, show the available candidates and the shortfall. Apply the same rule to discovered and manually selected neighborhoods.

**Preview assumptions.** Use straight-line distance from a named landmark. Show the nearest three distinct candidates when more qualify. Store pages must have coordinates, return HTTP 200, be indexable and name themselves as canonical. Display “Coming Soon” pages as holds outside the candidate count. Verify operating status and driving access before publishing. Fixed distances remain available for comparison in the preview.

| Columbus neighborhood | Candidates within 2 mi | Radius to reach three | Third candidate |
| --- | --- | --- | --- |
| Short North | 2 | 2.58 mi | 1390 W Mound St |
| Clintonville | 1 | 2.35 mi | 2431 Silver Dr |
| German Village | 0 | 3.10 mi | 664 E 5th Ave |

**Interactive example.** The preview checks three named Columbus landmarks against nearby stores. All three areas qualify geographically. Only Short North and Clintonville have a matching nearby page title. Choose neighborhoods to mark an existing area or add a Columbus neighborhood by name and coordinates. Manual selections last until reload. The example uses a small geographic sample. Broader area coverage and search-demand analysis require additional inputs.

**Reference points.** Clintonville uses the [Park of Roses](https://tools.bgci.org/garden.php?ftrBGCImem=&ftrCountry=All&ftrIAReg=&ftrKeyword=&id=5158). German Village uses [Schiller Park](https://columbusrecparks.com/parks/schiller-park/) and its [published coordinates](https://en.wikipedia.org/wiki/Schiller_Park_%28Columbus%2C_Ohio%29).

**Short North, Columbus.** Within two straight-line miles of [Goodale Park](https://shortnorth.org/locations/goodale-park-2/), 664 E 5th Ave and 904 W Fifth Ave qualify. The 992 Dublin Rd page said “Location Coming Soon!” at crawl time, so the preview shows it on hold and extends the search to 1390 W Mound St.

**What the editor sees.** Expand the assessment to see shared stores and suggested links. Open each store’s page evidence for its title, H1, HTTP response, indexability, canonical status, and coordinates. The Columbus directory already links directly to all three Short North candidates. The 664 E 5th Ave title mentions Short North.

**Local value.** A guide should help someone choose a store using verified access routes, services or hours. Check whether existing pages already answer the question. The portal run has no Search Console data, so demand remains unknown. [Google’s doorway abuse guidance](https://developers.google.com/search/docs/essentials/spam-policies#doorway-abuse) informs this review.

### Detailed reports and reference

Use a linked contents list on Crawl Summary and color-coded tabs to help readers navigate. Group detailed analysis by technical SEO, content, internal links, and search visibility. Finish with Data Sources, Field Reference, and Measurement Samples.

| Current tab | Proposed destination | Reader’s question |
| --- | --- | --- |
| Mapping Index and Phase 2 Fields | Field Reference | What does the crawler measure, and which fields did it observe? |
| Phase 2 Samples | Measurement Samples | What example values did the crawler collect? |
| Phase 3 Fields | Data Sources | Which optional inputs were supplied, and which checks depend on them? |

The current sample sheet shows up to 12 examples per metric across the crawl. Use the underlying observations for Affected Pages. If a saved crawl lacks evidence, explain the gap at the finding.

## How to verify the design

- The portal workbook opens with confirmed problems ranked by impact, then by distinct affected pages. Readers can see the number of investigations even when there are no confirmed fixes.

- The West Liberty Avenue group shows one failed destination and exactly three distinct referring pages. Each row identifies the link to edit. Following either example to the evidence and back returns the reader to the same group.

- All 48 duplicate-title URLs remain traceable across 19 title groups. The six Login URLs share one review entry.

- Missing inputs, context-only observations, and inapplicable checks stay out of both work lists. The detailed reports retain the source and availability information.

- A store awaiting opening verification does not fill a candidate slot. Include a third eligible store exactly five miles away. Show a shortfall when the third is farther away.

- The baseline has 95 distinct references. A duplicate snapshot cannot generate progress. Check a later comparable run for a persistent issue, a verified resolution and a regression. A skipped page must remain unverified.

- Verify finding references and return links after sorting and filtering in Excel. Account for all 28 original worksheets when consolidating reports, including raw and rendered differences, template findings, visibility details and optional imports.

## Approaches considered

- **One visible workbook, selected.** Keep fixes, investigations, affected pages and advanced data in one file. Linked contents and grouped tabs reduce the navigation cost. A pair of workbooks would be easier to skim separately but could drift apart. Hidden worksheets make specialist evidence harder to discover.
- **One row per shared decision, selected.** The 48 title rows become 19 actionable groups. Grouping by check alone conceals independent problems. Starting with one row per URL repeats work. Users can still filter Affected Pages by URL.
- **Impact before reach, selected.** Consequence, navigation and available search data inform priority. Page count orders similar findings. Reach alone would favour large groups of intentional variants.
- **Adaptive nearby search, selected.** A fixed radius leaves sparse neighborhoods empty. Driving time needs routing evidence outside this design. The selected approach ranks physical sites within a bounded straight-line radius.

## Scope and discretion

The deliverable is the generated Excel workbook. Website changes, publishing guides, and editing Business Profiles require separate decisions. The mockup illustrates interactions and representative classifications. Its data and operating status describe one saved crawl. Exact Excel navigation, file formats, matching thresholds and test fixtures are engineering choices documented in the plan.
