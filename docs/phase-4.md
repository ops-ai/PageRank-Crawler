# Phase 4 visibility checks

Run `crawl` as usual. The snapshot gains a `visibility` section. The workbook’s **Visibility** worksheet lists all 18 checks, their sources and their coverage before Phase 4. It also counts each recorded outcome by check. **Visibility Findings** retains the individual observations, including missing input, context and inapplicable checks. Those three outcomes stay out of the decision lists. Each finding records the surface, subject, timestamp, source, outcome, evidence and measurement limit. These findings have no effect on internal PageRank or severity.

## Owner evidence

Set `Crawl:VisibilityFile` in local configuration, or set `PAGERANK_Crawl__VisibilityFile` to the path of a UTF-8 JSON file. Without one, the crawl can still report browser layout and incidental media observations. Owner-dependent checks report missing input. Old snapshots can still be opened and enriched.

The following example uses fictional public store facts. Use a source label and an observation timestamp with an explicit UTC offset. Enter public facts and shareable identifiers only. Source labels, store identifiers and notice details appear in the report. Use a local file outside version control for owner records.

```json
{
  "source": "approved operations roster, revision 48",
  "observedAt": "2026-12-15T17:00:00Z",
  "searchAt": "2026-12-15T17:30:00Z",
  "stores": [{
    "storeId": "oak", "profileId": "gbp-oak", "url": "https://example.org/stores/oak",
    "name": "Oak Wash", "address": "10 Oak St", "phone": "555-0100", "category": "Car wash",
    "timeZone": "America/Chicago", "hoursText": "8 AM to 6 PM", "services": ["Hand wash"],
    "hours": {"weekly": {"Tuesday": "08:00-18:00"}, "special": {"2026-12-25": "closed"}},
    "closedFrom": "2026-12-01", "reopensOn": "2026-12-14",
    "entityId": "https://example.org/stores/oak#store", "expectsStars": true, "controlsReviews": true,
    "campaigns": [{"literal": "December 2025 wash offer", "kind": "promotion", "validThrough": "2025-12-31"}]
  }],
  "profiles": [{
    "storeId": "oak", "profileId": "gbp-oak", "accountId": "central",
    "at": "2026-12-15T17:00:00Z", "source": "owned Business Profile export",
    "status": "temporarily closed", "landingUrl": "https://example.org/stores/oak",
    "address": "10 Oak St", "phone": "555-0100", "category": "Car wash", "fieldsComplete": true,
    "hours": {"weekly": {"Tuesday": "08:00-18:00"}}, "reviewCount": 24, "rating": 4.3,
    "reviewCoverage": "all published reviews"
  }],
  "notices": [{
    "kind": "review restriction", "subject": "gbp-oak", "source": "owner notice",
    "at": "2026-12-15T14:00:00Z", "start": "2026-12-15T14:00:00Z", "detail": "New reviews paused"
  }],
  "finders": [{"url": "https://example.org/locations", "variants": [{"storeId": "oak", "language": "fr-CA"}]}],
  "aliases": [{"url": "https://example.org/old-oak", "expectedUrl": "https://example.org/stores/oak"}],
  "watchPages": [{"url": "https://example.org/watch", "playerUrl": "https://example.org/media/wash.mp4"}]
}
```

Use normalized crawl URLs with exact path case and trailing slashes. Configure owned alias hosts in `Crawl:HostAliases`. Configured store, finder, alias and watch URLs are seeds subject to normal crawl limits and robots decisions. Store facts are compared as literal text with case and whitespace normalization. Include the public wording of each fact. Per-store desktop and per-finder locale comparisons open additional browser contexts. The input limit is 16 MiB. Each store supports 64 distinct facts and each finder eight variants.

## Reading the checks

| Checks | Evidence and interpretation |
| --- | --- |
| 1–2. Hours and closure | Use local weekday schedules and date-specific overrides. Enter `closed` or comma-separated 24-hour time intervals. Overnight intervals end the following morning. Missing days are unknown. Store and profile hours are compared to dated or regular rendered opening-hours specifications on the matched business entity. When no owner ID is configured and the business omits both its ID and URL, hours can be attributed to one matching street address corroborated by a name or phone. Conflicting identifiers, multiple addresses on an anonymous business, or multiple matching entities leave the hours unknown. Only opening-hours and special-opening-hours properties supply store schedules. A closure runs from `closedFrom` up to `reopensOn`. For a known operating state without dates, use `expectedOpen`. A profile observation predating a transition cannot establish the new state. |
| 3–4. Duplicates and profile completeness | Join both stable IDs. Only supply `status: "duplicate"` for an explicit profile status. Set `duplicateOf` if the canonical ID is known. Co-located stores stay distinct. Set `fieldsComplete` only for an export that covers all compared fields. A partial export can leave fields unknown. |
| 5–7. Reviews, restrictions and accounts | Trends compare dated observations with the same source and review coverage. Use `kind: "review restriction"` with a profile ID or `kind: "account suspension"` with a management account ID. Supply the notice source, effective start, optional end, observation date and actual restriction. Account findings enumerate matched store/profile IDs. |
| 8 and 10. Sections and listings | Run `gsc` to import two adjacent periods of page/query/device/country rows. Directory comparisons require matching pages and exact query, device, country and source. Coverage is limited to returned rows. Alternatively supply `search` records with `page, query, device, country, start, end, clicks, impressions, source`. Dates are inclusive. For actual result observations supply `results` records with `query, device, country, at, source, pages`. Shared impressions or booking links do not establish a doorway or a ranking cause. |
| 9. Freshness | Each campaign needs the exact visible fact, its kind and the last approved local date. Evergreen content has no expiry check. |
| 11–12. Mobile and locale discovery | Inspect desktop and mobile DOMs before interaction. Collapsed content already present counts. Each configured finder compares a fresh default mobile request with an explicit language request and denied geolocation. A finding records both requests, target links and sampled default crawl reachability. Browser observations do not establish Google’s crawl coverage. |
| 13–14. Stars and video | Supply the store’s schema ID (or matching name and URL), expectation of organic stars and control of reviews. Inspect the reviewed entity. The player URL must match the intended video resource or embedded frame. Findings include layout and player state. On pages without a watch-page goal the report identifies incidental HTML videos, Vimeo player iframes (including background mode), and YouTube video embeds. Add `decision, decisionAt, decisionSource` only with owner Search Console video-indexing evidence. |
| 15–16. Historical references | The merchant-experience and user-blocking announcements remain dated context. Their inputs and current use are unavailable. |
| 17–18. Parking and first-screen ads | Compare approved destinations with observed redirects and parking text. Viewport evidence records identifiable ads, their positioning, substantive content position and the screenshot when `Crawl:TakeScreenshots` is enabled. Inspect the screenshot and overlay evidence together. Historical guidance supplies no current severity threshold. |

The five outcomes are **observed discrepancy**, **confirmed platform status**, **context only**, **missing input** and **inapplicable**. A missing owner record, blocked crawl or incomplete browser sample can prevent a conclusion. The two historical reference checks always yield context.
