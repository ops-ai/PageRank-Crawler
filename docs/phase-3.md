# Phase 3 optional imports

The 11 optional import mappings in [EWC-126](https://linear.app/opsai/issue/EWC-126/map-every-google-content-warehouse-field-to-a-pagerank-crawler) all needed new data sources on the phase 2 base, commit c29a326.

| Source fields | Baseline evidence | Phase 3 output |
| --- | --- | --- |
| IndexingMobileVoltCoreWebVitals.cls, .inp, .lcp | Local browser timing only | CrUX field p75 for CLS (unitless), INP and LCP (milliseconds) |
| IndexingMobileVoltVoltPerDocData.desktopCwv, .mobileCwv | Local desktop and mobile navigations | Desktop and phone records with their own subject, scope and collection period |
| PerDocData.domainAge | Registrable-domain parsing | Whole elapsed days from an observed registry event to retrieval |
| RegistrationInfo.createdDate | Crawl first-seen history | Registry event, UTC offset, retrieval time and conditional local day encoding |
| QualityShoppingShoppingAttachmentOffer.merchantAccountId, .merchantItemId | Publisher-declared offers | Account and item IDs from the supplied catalog, joined by landing URL |
| QualityShoppingShoppingAttachmentProduct.nonDisplayableTitle, .nonDisplayableDescription | Page title and meta description | Owner-feed and page copy, with comparison results for the matched offer and locale |

## Run a crawl

Supply any combination of these local files. Each path can be absolute or relative to the process working directory. The limit per file is 32 MiB.

~~~sh
export PAGERANK_Crawl__Imports__Crux=/data/crux.json
export PAGERANK_Crawl__Imports__Rdap=/data/rdap.json
export PAGERANK_Crawl__Imports__Merchant=/data/merchant.csv
dotnet run --project PageRank-Crawler -- crawl https://wash.example/
~~~

The crawl reads the files locally. The snapshot stores the input filenames, retained observations and comparison evidence. The **Data Sources** worksheet lists all 11 keys, including inputs that were omitted and measurements with no matching data. **CrUX Observations** and **Merchant Offers** show the first 10,000 associations or offers. TotalRows counts retained records per source before sampling. Observations counts matches per mapping. Each file name and snapshot path identifies the source. **Registry Events** shows the record for the start URL’s registrable domain. Snapshots without optional-import evidence omit these sheets. Crawl Summary identifies the coverage gap.

### CrUX responses

Save one successful CrUX queryRecord response or a JSON array of responses. A query returning a 404 can be included as an error response. An empty array records an input with no coverage. Save both URL and origin responses to enable fallback. The CrUX API supplies the source measurements and collection periods. [Chrome UX Report API](https://developer.chrome.com/docs/crux/api)

~~~json
{"record":{"key":{"url":"https://wash.example/pass","formFactor":"PHONE"},
  "collectionPeriod":{"firstDate":{"year":2025,"month":1,"day":1},"lastDate":{"year":2025,"month":1,"day":28}},
  "metrics":{"cumulative_layout_shift":{"percentiles":{"p75":"0.08"}},
    "interaction_to_next_paint":{"percentiles":{"p75":175}},"largest_contentful_paint":{"percentiles":{"p75":2200}}}}}
~~~

For each page and form factor, the importer selects a usable exact URL record first, then a same-origin URL normalization explicitly documented by CrUX, then an origin record. The latest period ending date wins within each scope and device. Conflicting values tied at the latest period end invalidate the file. Missing metrics stay empty within the selected record. A shared origin record can be associated with multiple pages, so the field index counts page associations. PHONE and DESKTOP are handled independently. Records combining form factors and TABLET records do not populate these device mappings.

### RDAP capture

Wrap the registry response with the URL that supplied it and the time it was retrieved. Multiple captures can be supplied in a JSON array. The importer reads only top-level domain events. Domain matching supports internationalized names and uses registry boundaries in the public suffix list, including for sites on private hosting suffixes. [RDAP response format](https://www.rfc-editor.org/rfc/rfc9083.html) and [registered event actions](https://www.iana.org/assignments/rdap-json-values/rdap-json-values.xhtml)

~~~json
{"registryUrl":"https://registry.example/rdap/domain/wash.example","retrievedAt":"2025-03-15T00:00:00Z",
 "response":{"objectClassName":"domain","ldhName":"wash.example","events":[
   {"eventAction":"registration","eventDate":"2010-01-01T00:00:00Z"},
   {"eventAction":"reregistration","eventDate":"2024-01-15T00:00:00Z"}]}}
~~~

The most recently retrieved matching response supplies the latest visible registration or reregistration as of retrieval. Conflicting records at the latest retrieval instant invalidate the file. Expiry, update and transfer events cannot establish creation. An explicit reregistration can also supply a local 15-bit day offset from 1995-01-01 when the visible event history supports the calculation. A registration date alone supplies the observed event and its age. A matching response with missing dates is recorded with its coverage status. These values describe registry evidence. Google’s historical registration data and its interpretation of domain age remain unavailable.

### Owner merchant catalog

Use an authorized export. Add the account, country and language context from the source catalog to each row. Supply a CSV header containing accountId, itemId, country, language and link. Title and description are optional. IDs are case-sensitive strings and leading zeroes are retained. Quoted commas and multiline descriptions are supported.

~~~csv
accountId,itemId,country,language,link,title,description
123,0007,US,en,https://wash.example/pass,Monthly Wash,"Wash, wax and shine"
456,0007,CA,fr,https://wash.example/fr/pass,Lavage mensuel,Lavage et cire
~~~

The importer preserves the account/item/country/language identity and matches the supplied landing URL, including path case, query, trailing slash and fragment. A fragment-specific offer requires a matching observed page and browser URL for copy comparison. Identical duplicate offers collapse. Conflicting rows for one identity invalidate the file. Unmatched and ambiguous URLs remain visible with a coverage reason. A comparison requires fetched landing content, a compatible declared page language, a compatible country when the page declares a region, and an unambiguous offer for that locale. The comparison uses case-sensitive text after whitespace normalization. Unavailable or truncated copy yields an empty comparison. The title and description in the feed are owner-supplied values. Google’s internal non-displayable fields remain unavailable. [Merchant product data specification](https://support.google.com/merchants/answer/7052112)
