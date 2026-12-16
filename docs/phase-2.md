# Phase 2 crawl evidence

The crawl command audits the 591 phase 2 fields in revision 2 of EWC-126 against the public website, an optional owner inventory and this crawler’s own retained snapshots. [The field register](phase-2-mappings.tsv) names the source key, local measurement, baseline on phase 1 commit 757398c, previous evidence, collection plan and fixture expectation for each mapping. There were 22 existing, 209 partial and 360 missing mappings. Multiple source fields can use the same measurement.

Open **Phase 2 Fields** to find a field, its baseline and the number of matching observations. **Phase 2 Samples** shows up to 12 examples per measurement with page, subject, source and value. The snapshot retains the sampled records behind both sheets. Counts include separate raw and rendered observations. A count of zero means the run produced no value for that mapping. The availability column identifies disabled optional collectors. The catalog describes local analogues of Google fields. It supplies no ranking weights, Google history, eligibility decisions or penalty scores.

## Capture options

| Crawl configuration key | Effect when enabled |
| --- | --- |
| CaptureAssetMetadata | Inspects up to 12 declared, same-origin, robots-allowed asset references per page. A GET reads at most 2 MiB plus one byte to detect truncation. Only complete successful identity-encoded responses supply a content hash or parsed metadata. Redirects are skipped. The browser can also sample pixels from loaded same-origin images. |
| CaptureRuntimeMessages | Includes bounded console, exception and dialog text. The default captures event observations without message contents. Common credential query parameters and credential assignments are redacted. |
| CaptureNodeCreationStacks | Enables Chrome’s optional DOM creation-stack capture before navigation. A script-created node can supply a creating script URL. Its CDP node ID belongs to that document. |
| CompareDesktopNavigation | Adds a separate desktop navigation and an observed overlay-area fraction. The mobile and desktop observations use their respective viewport sizes. |
| OwnerLocationFile | Reads a local JSON array up to 4 MiB. Each entry needs a unique normalized internal URL. Optional fields are locationId, brandId, active, name, countryCode, timezone and businessRecipient. Active locations with distinct IDs in the same brand contribute to its verified count within the supplied inventory. |

For example, set the environment variable PAGERANK_Crawl__OwnerLocationFile to the path of a file containing an array like this.

~~~json
[{"url":"https://example.org/stores/east","locationId":"east","brandId":"wash","active":true,"countryCode":"US","timezone":"America/New_York"}]
~~~

## Sources, units and limits

* The rendered DOM sample covers the first 24 selected content, link, media and interactive elements. Bounds and computed lengths come from the sampled viewport in CSS pixels or the CSS value’s declared units. Color channels use 0–1. Pixel samples use a 9×8 canvas, a 64-bit horizontal luminance difference hash, a 4-bit-per-channel dominant RGB bin, and a colorful-pixel threshold of 32 between the largest and smallest channels. Transparent pixels are excluded from color fractions. A DOM sample ID and a CDP node ID have separate scopes.
* Chrome event capture records up to 96 distinct request IDs and 96 other events or redirected hops per mobile navigation. Redirect hops, failures, cancellations and observed completions retain their request ID. Client timing uses milliseconds from navigation start. CDP wallTime uses Unix seconds. Counts and area maxima describe the sample. ResourceTiming details can be hidden by the browser. A popup attempt and a browser-created popup target are separate observations.
* Publisher evidence includes raw JSON-LD, microdata and RDFa, rendered JSON-LD, and telephone links. Each representation processes up to eight JSON-LD scripts of 65,536 characters, 160 schema records and 256 scalar property observations. Entity-specific values retain their parent subject or markup path. Prices use decimal units and fractional billionths, coordinates use signed degrees or rounded E6/E7, and opening intervals use seconds since Monday midnight. Date literals retain precision and explicit offsets. Parsed telephone values require a valid international number or a supplied region.
* Image dimensions, EXIF, IPTC and XMP require a recognized container and supported tags. Rights and named location information retain source tags. A thumbnail or video preview must be explicitly associated with an original. Track cues retain timing and offsets in the joined plain cue text. The optional ffprobe executable on PATH inspects supported self-contained media through stdin with a five-second timeout. Stream-specific metrics can be absent even when the asset bytes are available.
* The history collector reads up to eight prior snapshots for the same origin and schema version. The earliest observed timestamp is bounded by the retained history. Body comparisons require successful, complete samples with the same user agent, viewport and representation. Link addition and removal require a comparable capture with sufficient coverage. The local 64-bit trigram SimHash uses a Hamming-distance threshold of four for significant change. Link changes sum the absolute differences in occurrence counts per target. The mean change interval uses successive observed upper bounds. Site time buckets are 30-day UTC intervals aligned to the Unix epoch. Local history timestamps are ISO 8601 unless the metric explicitly records epoch seconds. Counts are local to the crawl and its retained coverage.
