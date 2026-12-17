# SEO Crawl Workbook Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Generate one navigable Excel report that tells an editor what to fix, where to fix it, which neighborhoods merit new content and what changed since earlier crawls.

**Architecture:** Project the saved RunSnapshot into evidence, findings, store coverage and history before writing worksheets. Reuse this projection for crawl, Search Console enrichment and an offline report replay. Keep the current raw detector results and two-run diff available for existing consumers.

**Tech Stack:** C# on .NET 11, EPPlus 8.7.3, System.Text.Json, xUnit 2.9.3 and the existing solution. Use local fixtures and saved snapshots for report validation.

**Spec:** [Approved design](../specs/2026-12-16-seo-workbook-design.md) · [Interactive review](https://chatgpt.com/space/page_e8039ac08b808191b6601250a64f46b6). Read both this plan and the design before execution.

## Global Constraints

- Base reviewed on December 16, 2026: [PR #5](https://github.com/ops-ai/PageRank-Crawler/pull/5) at `a7c195be380293190d5c20f27ab9dd72e27f9739`. Start on a dedicated implementation branch containing all four phases. Verify ancestry again before coding.
- One visible workbook. Open on **Fix First → Needs Review → Affected Pages → Crawl Summary**. Give each shared decision one primary row. Order by impact, then distinct affected pages. Link every row to the full supporting evidence and back.
- Preserve raw issues, original URLs, source, date, limits and provenance. Missing inputs, context and inapplicable checks stay out of action counts. Unknown data stays unknown. An absent GSC row is different from measured zero.
- Discover and accept manual neighborhoods across brands. Seek three distinct suitable stores, starting at 2 miles and stopping at 5. Report shortfalls, holds and straight-line distance.
- Preserve the current public `ExcelReport.Write(RunSnapshot snapshot, string path)` entry point, both crawl output paths, old snapshot loading, `diff` and `whatif`. Keep optional sections conditional.
- Keep customer snapshots, private profile data, credentials and generated reports outside Git. Build small synthetic equivalents for tests. Commits omit co-author trailers.

## Review Focus

1. A 404 has a plausible replacement with a different street number or a future opening. Show the contradiction before anyone edits a link (T3).
2. Sorting changes row positions, filters hide targets and hostile cell text looks like a formula. Preserve safe navigation and literal values (T4).
3. Two cities share a name, sites have several URLs, and a nearby store is closed. Deduplicate the physical site and preserve sourced holds (T6–7).
4. A GSC reimport or latest.json copy appears to be another run. Preserve one observation per real crawl and never infer progress from a missing check (T8).
5. The source has more evidence than the sample cap or a worksheet can hold. Keep counts exact and every finding traceable, including older captures without evidence (T5, T10).

---

## Delivery sequence and file map

Before T1, record the base result of `dotnet test PageRank-Crawler.sln` and the git SHA. Use three reviewable increments on the same feature branch. Reach a working report at each boundary. The engineering choices below are proposed defaults for the approved experience.

| Increment | Tasks | Result and dependency |
| --- | --- | --- |
| A · Repairs | T1–T5 | Replay a saved crawl. Ship a working issue-first workbook with all existing evidence accessible. |
| B · Neighborhoods | T6–T7 | Add geographic discovery, manual selections and page assessments using A’s writer and evidence. |
| C · Comparison and release | T8–T10 | Compare compatible runs, integrate normal commands and verify the complete workbook. T8 can start after T2. |

Paths below use **App** = `PageRank-Crawler/` and **Tests** = `PageRank-Crawler.Tests/`. Each task lists the files it owns. Reuse the fixture builders created in T2 for subsequent tests. Use existing namespaces, nullable reference types and internal types visible to Tests. Test snippets give the required assertions on the fixture described in the same step. Use per-test temporary folders and dispose packages before reopening files. For each filtered command, require at least one executed test and zero failures on green.

### T1 · Replay a saved crawl without recrawling

**Files:** Create App `Commands/ReportCommand.cs`, Tests `ReportCommandTests.cs`. Modify App `Program.cs`, `Reporting/ExcelReport.cs` and `README.md`.

**Interfaces:** Consume `RunSnapshotStore.Load(string path)` and the two-argument writer. Add `ReportCommand.Run(AppConfig config, string[] args)` for `report <snapshot.json> <output.xlsx>`. Add `internal static void ExcelReport.WriteCopies(RunSnapshot snapshot, IReadOnlyList<string> paths)` as the shared publication path. The existing writer delegates to it with one path.

- [ ] Write `Replay_reads_legacy_snapshot_without_side_effects`. Use a minimal pre-evidence JSON with one page. Assert `Assert.Equal(before, File.ReadAllBytes(input))` and `Assert.True(File.Exists(output))`. Test invalid JSON, identical input and output, and a failed write against an existing report with `Assert.Equal(original, File.ReadAllBytes(output))`.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~ReportCommandTests`. Expect missing report dispatch or a missing method.
- [ ] Add dispatch and usage to Program. Resolve explicit paths, require a distinct .xlsx destination, load only the selected capture and write through the existing EPPlus code. Exclude crawler, browser, remote imports, graph and snapshot saves. Render once to a temporary sibling, reopen to validate, and atomically replace the destination. For two copies stage both first and restore any earlier replacement if publication fails. Clean temporary files in finally.
- [ ] Run the same filtered command and `dotnet run --project PageRank-Crawler -- --help`. Expect green and the report usage line. Document offline replay.
- [ ] Commit the listed files with `git commit -m "Add offline workbook replay for saved crawls"` after staging only this task.

### T2 · Group observations into stable, auditable decisions

**Files:** Create App `Reporting/Findings.cs`, `Reporting/FindingBuilder.cs`, Tests `FindingBuilderTests.cs` and `ReportFixtures.cs`. Modify App `Reporting/IssueGuide.cs` where copy is missing.

**Interfaces:** Add `FindingBuilder.Build(RunSnapshot run) : IReadOnlyList<Finding>`. Use `Finding(Id, Family, Subject, List, Action, Reason, Evidence)` with string fields, enum `WorkList { Fix, Review }` and `IReadOnlyList<FindingEvidence>`. Evidence carries string Check, Subject, PageUrl, SourceUrl, TargetUrl, Value, Source, Limit, DateTimeOffset? ObservedAt and int Occurrences. Use nullable URLs for non-page subjects. Derive distinct page count from source URLs for broken links and affected URLs for page checks. Keep linked source observations separate from display rows.

- [ ] Write `One_login_decision_preserves_both_checks` with six URLs including case-sensitive paths and distinct return queries. Assert `Assert.Single(groups)`, `Assert.Equal(6, group.PageCount)`, `Assert.Equal(12, group.Evidence.Count)`. Change one H1 to split the sets. For orphans assert `Assert.Equal(new[] { 1, 19, 23 }, counts.Order().ToArray())`. Test an unknown issue, a missing URL, a visibility discrepancy and a context-only result.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~FindingBuilderTests`. Expect missing projection types.
- [ ] Define `int Finding.PageCount` and `FindingBuilder.Id(string host, string family, string subject) : string`. Hash an unambiguous length-prefixed UTF-8 tuple with SHA-256, using lower-case host and ordinal subject data. Preserve URL path case, query and slash using the stored normalized URLs. Display SEO- plus a collision-checked digest prefix and retain the full key. Exclude rank, mutable copy, row position and group size. Treat preview ID strings as examples.
- [ ] Adapt RunSnapshot.Issues and Links using typed page fields and NearDuplicate pairs. Group broken links by destination with all relevant source, target, region, anchor and Count evidence. For missing edges show the recorded detail and evidence gap. Group title and H1 independently by exact value. Merge matching values only when the subject sets and editorial decision match. Preserve the two atomic check keys. Group orphan-page by indexable, noindex and redirect. Route ambiguous cases to review with the exact reason. For the EWC fixture, group missing H1s and descriptions separately under `/locations/locations-*` directories or `/locations/{brand}/{store}` templates, otherwise by exact URL. Outside those templates, only group when the same edit applies. For near-duplicates keep the detector’s comparison URL and each partner. Combine unassigned keyword settings in one configuration review. Preserve page-level fallback, paired similarity evidence and individual query terms in a keyword-settings group.
- [ ] Route verified broken links and demonstrated redirect loops to Fix. Keep uncertain policy, intent, content, keyword and search opportunities in Review. Use IssueGuide for defaults. Preserve unknown actionable issue codes in Review with their detail. Route actionable visibility discrepancies and adverse confirmed statuses by check, surface and store/profile identity to Review unless the concrete repair is confirmed. Retain source, time, citation and limit. Keep benign, missing, context and inapplicable observations in coverage. Reconcile each input issue with exactly one decision even when links fan out.
- [ ] Rerun the filtered tests. Expect stable IDs after reordering, revised evidence and score changes, plus distinct IDs for different hosts and targets. Stage the task and commit `Group report findings and preserve source observations`.

### T3 · Explain priority and suggest supported destinations

**Files:** Create App `Reporting/RepairAdvisor.cs`, `Reporting/FindingPriority.cs` and Tests `RepairAndPriorityTests.cs`.

**Interfaces:** `RepairAdvisor.Suggest(RunSnapshot run, Finding finding) : IReadOnlyList<RepairCandidate>` returns URL, confidence label, supporting facts and required verification. `FindingPriority.Rank(RunSnapshot run, IReadOnlyList<Finding> findings) : IReadOnlyList<RankedFinding>` pairs each finding with impact, explanation, source PageRank, nullable clicks/impressions and candidate list.

- [ ] Write `Oxford_is_supported_West_Liberty_requires_verification`. Assert `Assert.Equal("Strong match", oxford.Label)`, `Assert.Equal("Verify address", west.Label)` and `Assert.Contains("2336", west.Reason)`. Test a single address match marked coming soon, two plausible policy pages, a redirected target, and no candidate. In `Impact_precedes_reach` assert `Assert.Equal(reachable.Id, ordered.First().Finding.Id)` over a larger unreachable group and `Assert.Null(ordered.First().Clicks)` when GSC is absent.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~RepairAndPriorityTests`. Expect missing ranking and candidate methods.
- [ ] Index internal HTTP 200 candidates once. Compare verified store ID, brand, city, normalized street number and street tokens, directory anchors and structured address. Normalize abbreviations for comparison only. Demand matching identity or matching address with independent support for strong matches. Surface conflicting numbers, closures and coming-soon evidence ahead of similarity. Show plausible alternatives for ambiguous policies. When nothing supports a replacement, present the verification step alone. Preserve the exact destination URLs.
- [ ] Expose `string RepairCandidate.Label`, `string RepairCandidate.Reason` and `double? RankedFinding.Clicks`. Rank demonstrated access failures on navigable paths High, equivalent failures seen only on unreachable sources Medium, and lower-consequence advisory findings in Review. Use ClickDepth, source PageRank and observed GSC rows to explain exposure. A source with verified search clicks also has reach. Distinguish a missing path measurement from observed unreachability. Sort impact descending, unique affected pages descending, then observed clicks, impressions, maximum source PageRank and stable ID. Deduplicate source metrics. Leave raw Issue.Priority for existing callers.
- [ ] Rerun the filter. Verify reach, missing traffic, adverse status and tie cases pass. Stage and commit `Explain repair priority and qualify possible destinations`.

### T4 · Deliver the Excel repair workflow

**Files:** Create App `Reporting/ActionSheets.cs`, `Reporting/WorkbookNavigation.cs`, Tests `ActionSheetTests.cs`. Modify App `Reporting/ExcelReport.cs` and Tests `ExcelReportTests.cs`.

**Interfaces:** `ActionSheets.Write(ExcelPackage package, IReadOnlyList<RankedFinding> findings)` writes the first three tables. `WorkbookNavigation.Link(ExcelRange cell, string sheetName, string findingId, string label)` navigates by ID. Reuse AddSummary as Crawl Summary.

- [ ] Write `Finding_round_trip_survives_row_reordering`. Open the generated file with EPPlus and assert `Assert.Equal(new[] { "Fix First", "Needs Review", "Affected Pages", "Crawl Summary" }, names.Take(4).ToArray())`. Verify three distinct source pages for one 404, matching IDs in both directions, a review count with zero fixes and literal URL/title text beginning with formula punctuation. Move the old Summary assertions to the named sheet and preserve every count and Search Console assertion.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter "FullyQualifiedName~ActionSheetTests|FullyQualifiedName~ExcelReportTests"`. Expect the old Summary-first order to fail.
- [ ] Feed T2–T3 to the two-argument writer. Put Impact, What to fix, Why it matters, Pages to edit, Evidence and ID on Fix First. Include a linked review count and a meaningful empty state. Show observed issue, decision question, page count, evidence and ID on Needs Review. In Affected Pages repeat ID, source, target, link text, exact observation, count, suggested replacement, confidence, verification, source time, limitation and return link as applicable. Retain filterable URLs. Display both page and occurrence totals.
- [ ] Use Excel tables with frozen headings, bounded widths, wrap, active first sheet and color plus text for section cues. Use internal HYPERLINK with MATCH over the destination ID column and a row-relative lookup of the current row’s ID, using controlled sheet names and escaped constants only. Repeat visible IDs and give a clear-filter and find-by-ID fallback for hidden rows. Write imported strings via Value. Reuse the report’s license initialization. Include a contents link on each detail sheet.
- [ ] Rerun the filter and verify legacy, empty, sorted and adversarial inputs pass. Stage and commit `Open the SEO workbook on ranked repairs and linked evidence`.

### T5 · Preserve evidence and replace phase labels

**Files:** Modify App `Reporting/ExcelReport.cs`, Tests `OptionalImportTests.cs`, `README.md` and `docs/phase-2.md`, `docs/phase-3.md`, `docs/phase-4.md`. Create App `Reporting/ReferenceSheets.cs` and Tests `WorkbookCoverageTests.cs`.

**Interfaces:** `ReferenceSheets.Write(ExcelPackage package, RunSnapshot run)` consumes MappingCatalog.Rows, PhaseTwoReport.Fields/Samples, ImportReport.Fields and VisibilityReport. Use the same worksheet registry for tab order, contents and validation.

- [ ] Write `Reference_counts_do_not_multiply_samples`. Assert `Assert.Equal(980, definitionCount)`, `Assert.Equal(11, importMappingCount)` on a complete fixture and `Assert.Equal(12, sampleCount)` for a metric with 13 observations shared by several mappings. Update the Phase 3 Fields assertion to count the optional mappings on Data Sources. Save and reopen each fixture, including an old snapshot and a GSC-enriched copy.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter "FullyQualifiedName~WorkbookCoverageTests|FullyQualifiedName~OptionalImportTests"`. Expect missing destination sheets.
- [ ] Implement the migration table below. Keep version-dependent sections and data provenance. State supplied, absent, disabled, incomplete, observed zero or sampled as applicable. Give totals before sampling, and source paths, units and original identifiers for traceability. Never derive the evidence list from the 12 samples. Keep equivalent raw columns in the destination tables or linked technical detail sheets when row types differ.
- [ ] Add a source-to-destination inventory test for all 28 portal worksheets and conditional outputs. Rerun the filter. Verify no phase-labelled worksheet or broken summary link. Update the guides, stage and commit `Organize technical results and coverage by reader task`.

| Original sheets | Destination or retained detail |
| --- | --- |
| Summary, Issues | First four sheets, preserving issue codes, raw detail, legacy priority and totals |
| Visibility Checks, Visibility Findings | Visibility summary plus subject evidence, citations, outcomes and limits |
| Phase 3 Fields, Phase 2 Fields, Phase 2 Samples, Mapping Index | Data Sources, Field Reference (389 + 591), Measurement Samples |
| Crawl Evidence, Template Findings, Raw vs Rendered, Page Stats | Crawl Evidence, Content and Page Stats with template counts, example URLs, render differences and capture limits |
| Inbound Links, Outbound Links, Link Suggestions | Internal Links with direction and source and target evidence. Keep suggestions conditional |
| Keywords Used, Keyword Targeting, Keywords in links, Keywords in headings, Keywords in meta tags, Keywords in img alt, Keywords in content | Keyword coverage and targeting with separate placement measures. Explain empty inputs |
| Robots Blocked, Redirects and Canonicals, Orphans, Crawl Traps, Near Duplicates, Structured Data | Keep each diagnostic and URL. Use Redirects & Canonicals and Orphan Pages as in the preview |
| Additional conditional sheets | Preserve CrUX Observations, Registry Events, Merchant Offers, GSC Breakdown Sample, Query Coverage Sample, Title Match, GSC Pages, GSC Queries and Opportunities when supplied |

### T6 · Reconcile stores and geographic inputs

**Files:** Create App `Reporting/StoreCoverage.cs`, `Reporting/NeighborhoodInputs.cs` and Tests `StoreCoverageTests.cs`. Modify App `Configuration/AppConfig.cs`, `Commands/ReportCommand.cs`, `Reporting/ExcelReport.cs` and `README.md`.

**Interfaces:** Add nullable `CrawlConfig.NeighborhoodFile`. `NeighborhoodInputs.Load(string? path) : NeighborhoodInputs` reads a versioned local JSON file. `StoreCoverage.Build(RunSnapshot run, NeighborhoodInputs inputs) : IReadOnlyList<StoreSite>` returns physical identity, brand, canonical page, coordinates, eligibility, exclusion reason, source and observation time. Add an optional final `NeighborhoodInputs? inputs = null` parameter to WriteCopies. Replay accepts `--neighborhoods <file>` over the configured path.

- [ ] Write `Duplicate_representations_count_once_and_conflicts_are_held`. Supply two raw/rendered geo observations for the same site, a second URL for its owner ID, one other brand, a directory containing several businesses, a closed store and a coming-soon store. Assert `Assert.Equal(2, sites.Count(s => s.Eligible))` and `Assert.Contains(sites, s => s.Reason == "Coming soon")`. Cover invalid and conflicting coordinates, owner-only sites and absent owner data.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~StoreCoverageTests`. Expect missing store types.
- [ ] Define the JSON contract in the README using this minimal example. Source name, date and coordinates belong to each imported area. Optional stores carry locationId, brandId, url, address, active, observedAt and source. Optional local evidence records carry area ID, dated source, useful verified difference and proposed parent URL. Validate non-finite or out-of-range coordinates, missing provenance, conflicting IDs and external parent URLs with actionable field errors. Missing optional input produces a coverage note. Reject malformed explicit files before replacing the report.

```json
{
  "version": 1,
  "areas": [
    {"id":"oh-cmh-short-north","city":"Columbus","region":"OH","country":"US","name":"Short North","latitude":39.9753832,"longitude":-83.004769,"source":"https://shortnorth.org/locations/goodale-park-2/","asOf":"2026-12-16"}
  ],
  "selected": ["oh-cmh-short-north"],
  "manual": [],
  "stores": [],
  "localEvidence": []
}
```

- [ ] Read a dated geographic inventory of named points for the markets in scope. A city-maintained inventory or an attributed extract of [GeoNames populated-place sections](https://www.geonames.org/US/statistics.html) can supply candidates after city association and validation. Use explicit market keys. Never infer municipality from nearest store. Support manual entries with the same schema. Merge by stable place ID or unambiguous country, region, city and normalized name. Preserve both discovery and editor selection, flag coordinate disagreement and keep same-named towns distinct. Input files persist between exports. Replaying a snapshot refreshes the workbook without a browser, graph write or live geocoding.
- [ ] Reuse SnapshotPage.Study owner, address and geo records from PhaseTwoAnalysis and PublisherAnalysis. Reconcile optional store inventory and dated visibility inputs by verified ID or canonical URL. Prefer physical identity, flag ambiguous joins and deduplicate URLs and raw/rendered observations. Require an internal, HTTP 200, indexable, self-canonical store page with one valid coordinate pair. Hold closed, inactive, contradictory and coming-soon sites. Show excluded records and missing pages with individual reasons. Label crawl-only coverage when there is no independent inventory. Add `StoreCoverage.Write(ExcelPackage package, IReadOnlyList<StoreSite> sites)` for Store Coverage and document the data source. Avoid assuming all businesses have EWC URL paths.
- [ ] Rerun the filter and check counts, holds and provenance. Stage and commit `Reconcile cross-brand store coverage and neighborhood inputs`.

### T7 · Produce neighborhood opportunities and link recommendations

**Files:** Create App `Reporting/NeighborhoodPlanner.cs`, `Reporting/NeighborhoodSheets.cs`, Tests `NeighborhoodPlannerTests.cs`. Modify App `Reporting/ExcelReport.cs`.

**Interfaces:** `NeighborhoodPlanner.Build(RunSnapshot run, NeighborhoodInputs inputs, IReadOnlyList<StoreSite> stores) : IReadOnlyList<NeighborhoodPlan>`. Each plan exposes place ID, source flags, reference point, candidate IDs, held sites, exact distances, radius, parent and destination URLs, overlap, decision, rationale, demand and evidence. `NeighborhoodSheets.Write(ExcelPackage package, IReadOnlyList<NeighborhoodPlan> plans)` writes summary and store detail linked by area ID.

- [ ] Write `Expands_to_third_eligible_site_only`. With exact test distances 1.2, 1.61, 1.83 held and 2.58, assert `Assert.Equal(2.58, plan.RadiusMiles, 2)`, `Assert.Equal(3, plan.CandidateIds.Count)`. Use `NeighborhoodPlanner.Select(IReadOnlyList<(StoreSite Site, double Miles)> distances) : StoreSelection` to test exact thresholds and return RadiusMiles and CandidateIds. Test three inside 2, a tie, exactly 5, 5.001, zero candidates, duplicated store URLs and a location on the other side of a city boundary. Assert fewer than three at the cap when appropriate. Test manual additions, removal of a manual flag on an automatic match, unknown GSC, multiple brands, conflicting identities, and matching neighborhoods with different cities.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~NeighborhoodPlannerTests`. Expect missing planner.
- [ ] Search the inventory for neighborhoods within five miles of eligible physical sites, independent of existing page titles. Union explicit selections including zero-result places. Use Haversine miles with radius 3958.8, full precision for comparisons, distance then stable store ID for ties and two decimals for display. Keep three nearest eligible sites and the count within two. Stop at max(2, third distance) or five for a shortfall. List holds separately. Label candidates beyond two miles. Verify road access and actual operating status before publication.
- [ ] Inspect current internal links including redirect paths, parent directories, existing landing pages and store title coverage. Compute overlap by distinct store ID. Join relevant query evidence by unambiguous neighborhood and market, stating the GSC window and limits. Keep absent data unknown and property-only queries separate from page-attributed traffic. For each destination show address-specific anchor text, existing or missing link, source page, URL and evidence.
- [ ] Test `Decision_uses_demand_and_local_value` with `Assert.Equal("Create", verified.Decision)`, `Assert.Equal("Improve", covered.Decision)` and `Assert.Equal("Defer", unknown.Decision)`. Create requires positive observed local demand, suitable stores, an identifiable parent, verified useful local detail and an unmet need. Improve when existing coverage can answer the question. Defer when evidence is sparse or the proposed page repeats another guide. Show the missing evidence and overlap. No fixed density of stores alone justifies a new page.
- [ ] Export Neighborhoods, Store Coverage and links to the evidence in both directions. Rerun the filter. Check the example neighborhoods in the approved design, then stage and commit `Recommend neighborhood coverage and adaptive store links`.

### T8 · Track verified changes across comparable crawls

**Files:** Create App `Reporting/FindingHistory.cs`, `Reporting/HistorySheet.cs`, Tests `FindingHistoryTests.cs`. Read App `Reporting/RunSnapshotStore.cs` and `Reporting/DiffBuilder.cs` for existing contracts. Modify App `Reporting/ExcelReport.cs`.

**Interfaces:** `FindingHistory.Compare(RunSnapshot current, IEnumerable<RunSnapshot> prior) : IReadOnlyList<HistoryRow>` and `HistorySheet.Write(ExcelPackage package, IReadOnlyList<HistoryRow> rows)`. HistoryRow includes finding ID, status, last verified state and time, previous and observed page counts, nullable net change, added, removed and unverified subjects, and scope note.

- [ ] Write `Repeat_import_is_one_baseline` and `Recheck_requires_evidence`. Assert `Assert.Equal("Baseline", first.Status)`, `Assert.Equal("Persistent", partial.Status)`, `Assert.Null(partial.NetChange)`, `Assert.Single(partial.Unverified)`. Exercise clear → new → present → cleared → recurring. Require `Assert.Equal("Regression", recurring.Status)`. Test a failed fetch, missing GSC, changed crawl limits, missing historical file, other host, duplicate latest copy and a split or merged group.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~FindingHistoryTests`. Expect missing comparison API.
- [ ] Read earlier same-host snapshots through RunSnapshotStore.List in crawl-time order. Use normalized site, start URL and UTC CrawledAt for run identity. Exclude the current capture, latest aliases, future runs and duplicate copies. Fold one saved run at a time into compact keys and coverage. Preserve the separate eight-run measurement history policy in CrawlCommand. Reuse the existing history-gap convention for unreadable inputs.
- [ ] Match atomic checks by typed subject before assigning group history. A changed label, ordering, severity, source count or joined secondary check cannot imply resolution. Preserve query, keyword and store identity for subjects with blank URLs. Compare link occurrences by source and target. Link predecessor groups when a membership split or merge changes presentation. Do not use DiffBuilder's code-plus-URL key for this richer comparison.
- [ ] Apply the six states in the design. A positive observation in both runs is Persistent. If one of three sources still fails, one cleared and one was skipped, show one observed, one verified removal, one unverified and unknown net change. With no current positive and incomplete coverage use Unverified. A verified clear requires each previously affected subject to have a successful comparable recheck or a verified source edit removing the problem. Changed limits or missing inputs invalidate only affected checks. Never claim a resolution from absence alone.
- [ ] Use `HistoryRow.Status` and `HistoryRow.Unverified` for the state and outstanding subject list. Render Finding History after Store Coverage. Retain the prior evidence for resolved items, show baseline for a single run and support a return path for current items. Rerun the filter and existing diff tests. Stage and commit `Track comparable finding history and partial rechecks`.

### T9 · Use one reporting path for crawl, GSC and replay

**Files:** Modify App `Commands/CrawlCommand.cs`, `Commands/GscCommand.cs`, `Commands/ReportCommand.cs` and `Reporting/ExcelReport.cs`. Create App `Reporting/ReportPublisher.cs` and Tests `ReportPublisherTests.cs`.

**Interfaces:** `ReportPublisher.Publish(RunSnapshot run, string runsRoot, NeighborhoodInputs inputs, IReadOnlyList<string> paths, CancellationToken cancellationToken) : void`. Extend T6 WriteCopies with an optional final `IReadOnlyList<HistoryRow>? history = null`. Direct Write calls default to a baseline. All three commands pass the same prepared inputs, history and projection to the writer.

- [ ] Write `Crawl_and_Gsc_refresh_publish_matching_copies`. Given two local output paths assert `Assert.Equal(File.ReadAllBytes(first), File.ReadAllBytes(second))`. Enrich the same run with a fixture export and assert `Assert.Equal(before.Id, after.Id)` for an unchanged issue, plus an updated traffic explanation. Exercise a locked destination, interrupted write and repeat attempt. Assert no mixed-version pair after a recoverable failure.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~ReportPublisherTests`. Expect missing publication wiring.
- [ ] Publish after final crawl scores or GSC enrichment and the existing snapshot save. Load inputs once per invocation, consume T8 history once, and serialize the report once for both destinations. Serialize competing publication to the same host, recheck latest identity before updating the current copy, and preserve a completed newer run. Report a failed or cancelled export accurately with the replay path. No changes to graph, browser or snapshot selection semantics.
- [ ] Rerun the filter plus RunSnapshotStoreTests and SearchConsoleCsvTests. Verify that GSC updates one existing run and an offline replay leaves the archived snapshot untouched. Stage and commit `Share verified workbook publication across commands`.

### T10 · Validate the full report and run the portal pilot

**Files:** Create Tests `WorkbookAcceptanceTests.cs`. Modify App `Reporting/ExcelReport.cs`, `Reporting/ActionSheets.cs`, Tests `EndToEndCrawlTests.cs` and `README.md` with the worksheet inventory. Keep local pilot inputs outside version control.

- [ ] Write `Workbook_round_trip_preserves_every_finding`. Assert `Assert.Empty(unmappedIssues)`, `Assert.Empty(danglingLinks)`, `Assert.Equal(expectedDistinctSources, displayedCount)` and `Assert.Equal(expectedEvidenceRows, exportedRows)`. Include zero issues, optional sources, an older capture, missing link edges, repeated metrics, Unicode, long cell values, formula-looking content and an injected small row limit for overflow.
- [ ] Run `dotnet test PageRank-Crawler.Tests --filter FullyQualifiedName~WorkbookAcceptanceTests`. Verify a failing overflow or coverage case before completing the writer.
- [ ] Split oversized evidence into numbered continuations within Excel limits. Preserve the finding ID, chunk order, original aggregate counts and return links. Label preexisting source sampling and missing data. Add section links, column filters, readable widths and exact units. Reopen the result programmatically and reconcile the source inventory. Extra conditional or continuation tabs are allowed.
- [ ] Run `dotnet test PageRank-Crawler.sln` with the repository’s existing browser prerequisites. Require zero failures and record any skipped integrations. Keep network-dependent checks separate. Compare against the pre-T1 result.
- [ ] Replay the December 16 capture below from the repo root. Replace the input paths with authorized local equivalents when needed. Build the local JSON using the T6 schema with city Columbus, region OH, country US, and the three reference sources in the design. Use (39.9753832, −83.004769) for Short North, (40.042024, −83.019488) for Clintonville and (39.9419, −82.9928) for German Village. Use ASCII minus signs in JSON. Verify the file exists before starting. Preserve the original report.

```sh
dotnet run --project PageRank-Crawler -- report /private/tmp/ewc-portal-workbook.NwNYMd/runs/portal.expresswashconcepts.com/20261216-114735/snapshot.json /private/tmp/ewc-portal-workbook-review.xlsx --neighborhoods /private/tmp/ewc-portal-neighborhoods.json
```

- [ ] Check the pilot matrix below in Excel. Sort and filter Fix First and Affected Pages, follow West Liberty and Login in both directions, then change a manual selection and replay. Verify visible URLs, source labels and readable evidence at normal zoom. Resolve any count difference against raw observations before adjusting a target. Keep the actual report separate from synthetic history demonstrations.
- [ ] Document the new command, data formats, refresh and snapshot semantics, evidence limits and verified results. Run `git diff --check` and the acceptance filter again. Expect clean output and all assertions green. Stage only this task's tracked deliverables and commit `Verify the complete SEO workbook and document replay`.

## Pilot acceptance matrix

These counts are checks against one saved input. Never use them as defaults in code.

| Check | Expected for the approved capture |
| --- | --- |
| Crawl summary | 294 URLs, 266 HTTP 200, 21 redirects, 6 HTTP 404, 1 HTTP 403, 247 indexable |
| Decision lists | 215 source issue rows mapped to 6 confirmed repairs and 89 reviews, 95 baseline references. No inferred historical progress |
| Link repair | 6 broken destinations, 13 links across 6 sources. 5 edits on the EWC directory. West Liberty has 3 sources and a street number conflict. Oxford has a supported match |
| Review | 48 URLs in 19 title groups. One Login decision for 6 URLs and both title and H1. Orphans split 23 / 19 / 1 |
| Store sample | 165 location pages with one coordinate pair across five brands. 13 coming-soon holds. Exclusion records counted separately |
| Geographic shortlist | Short North 2.58 mi, Clintonville 2.35 mi, German Village 3.10 mi. Two shared destinations between Short North and German Village. Search demand unknown |
| Evidence | 980 definition rows, 11 optional mappings, 2,466 samples. 1,073 visibility observations reconcile to 885 context, 171 inapplicable and 17 missing input |
| Comparison | Repeat snapshot and reimport stay one baseline. Synthetic later runs prove new, persistent, resolved, regression and unverified states separately |
