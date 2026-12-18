using System.Globalization;
using System.Text.RegularExpressions;
using PageRank_Crawler.Models;
using PhoneNumbers;

namespace PageRank_Crawler.Evidence;

internal static class PublisherAnalysis
{
    private static readonly string[] Week =
    [
        "Monday",
        "Tuesday",
        "Wednesday",
        "Thursday",
        "Friday",
        "Saturday",
        "Sunday",
    ];
    private static readonly HashSet<string> Businesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "LocalBusiness",
        "AutomotiveBusiness",
        "AutoWash",
        "Restaurant",
        "Store",
        "Organization",
        "ProfessionalService",
        "HealthAndBeautyBusiness",
        "FoodEstablishment",
    };

    internal static void Analyze(
        SnapshotPage page,
        DocumentEvidence doc,
        IReadOnlyList<EvidenceRecord> input,
        EvidenceRecord? owner
    )
    {
        var schemas = input
            .Where(r => r.Kind.StartsWith("schema.", StringComparison.Ordinal))
            .ToList();
        var children = schemas.ToLookup(r => r.Values.GetValueOrDefault("parent") ?? "");
        var byId = schemas.GroupBy(r => r.Subject).ToDictionary(g => g.Key, g => g.First());
        var propertiesLeft = 256;
        foreach (var e in schemas)
        {
            var type = e.Kind[7..];
            var v = e.Values;
            string? Get(string key) => v.GetValueOrDefault(key);
            var parent = byId.GetValueOrDefault(Get("parent") ?? "");
            var isBusiness = Businesses.Contains(type);
            EvidenceRecord Row(string k)
            {
                var r = EvidenceRecord.At(k, e.Subject, e.Source);
                page.Study.Add(r);
                return r;
            }

            {
                var r = Row("entity");
                r.Put("name", Get("name"));
                r.Put("type", type);
                r.Put("profileUrl", Get("sameAs"));
            }
            if (isBusiness)
            {
                var loc = Row("location");
                loc.Put("name", Get("name"));
                loc.Put("url", page.Url);
                loc.Put("menuUrl", Get("menu") ?? Get("hasMenu"));
                var types = children[e.Subject].Select(c => c.Kind).ToHashSet();
                if (
                    types.Contains("schema.OpeningHoursSpecification")
                    || Get("openingHours") != null
                )
                    loc.Put("hoursSource", e.Source);
                loc.Put(
                    "evidence",
                    string.Join(
                        ", ",
                        types
                            .Where(k =>
                                k
                                    is "schema.PostalAddress"
                                        or "schema.GeoCoordinates"
                                        or "schema.OpeningHoursSpecification"
                            )
                            .Select(k => k[7..])
                            .Append(owner == null ? "owner match unavailable" : "owner URL matched")
                    )
                );
                if (Get("telephone") is { } number)
                    Phone(
                        page,
                        e.Subject,
                        e.Source,
                        number,
                        owner?.Values.GetValueOrDefault("countryCode")
                    );
            }
            if (
                type == "PostalAddress"
                && (parent == null || Businesses.Contains(parent.Kind[7..]))
            )
            {
                var r = Row("address");
                foreach (var (local, prop) in Addresses)
                    r.Put(local, Get(prop));
                var country =
                    Get("addressCountry")
                    ?? children[e.Subject]
                        .FirstOrDefault(child =>
                            child.Values.GetValueOrDefault("relation") == "addressCountry"
                        )
                        ?.Values.GetValueOrDefault("name");
                r.Put("country", country);
                r.Put(
                    "countryCode",
                    Country(country) ?? owner?.Values.GetValueOrDefault("countryCode")
                );
                r.Put(
                    "organization",
                    parent?.Values.GetValueOrDefault("name")
                        ?? owner?.Values.GetValueOrDefault("name")
                );
                r.Put("recipients", owner?.Values.GetValueOrDefault("businessRecipient"));
            }
            if (type == "ItemList" && Get("name") is { } listTitle)
                Row("offer").Put("listTitle", listTitle);
            if (type == "ReserveAction")
            {
                var target =
                    Get("target")
                    ?? children[e.Subject]
                        .FirstOrDefault(c => c.Values.GetValueOrDefault("relation") == "target")
                        ?.Values.GetValueOrDefault("urlTemplate");
                if (
                    Uri.TryCreate(new Uri(page.Url), target, out var action)
                    && !string.IsNullOrWhiteSpace(target)
                    && action.Scheme is ("http" or "https")
                )
                    Row("reservation").Put("target", action.AbsoluteUri);
            }
            if (type == "Periodical" && Get("name") is { } publication)
                Row("publication").Put("name", publication);
            if (type == "GeoCoordinates")
            {
                var r = Row("geo");
                r.Put("locationName", parent?.Values.GetValueOrDefault("name") ?? Get("name"));
                var local =
                    parent != null
                    && Get("relation") == "geo"
                    && (
                        Businesses.Contains(parent.Kind[7..])
                        || (
                            parent.Kind == "schema.Place"
                            && owner != null
                            && (
                                parent.Subject == page.Url
                                || parent.Values.GetValueOrDefault("url") == page.Url
                            )
                        )
                    )
                        ? Row("locationGeo")
                        : null;
                Coordinate("latitude", "lat", 90);
                Coordinate("longitude", "lng", 180);
                void Coordinate(string key, string prefix, int limit)
                {
                    if (
                        decimal.TryParse(
                            Get(key),
                            NumberStyles.Float,
                            CultureInfo.InvariantCulture,
                            out var n
                        )
                        && n >= -limit
                        && n <= limit
                    )
                    {
                        local?.Put(
                            prefix + "E6",
                            decimal.Round(n * 1000000, 0, MidpointRounding.AwayFromZero)
                        );
                        local?.Put(
                            prefix + "E7",
                            decimal.Round(n * 10000000, 0, MidpointRounding.AwayFromZero)
                        );
                        r.Put(key, n);
                        r.Put(
                            prefix + "E6",
                            decimal.Round(n * 1000000, 0, MidpointRounding.AwayFromZero)
                        );
                        r.Put(
                            prefix + "E7",
                            decimal.Round(n * 10000000, 0, MidpointRounding.AwayFromZero)
                        );
                    }
                }
            }
            if (type == "OpeningHoursSpecification")
                Hours(page, e);
            if (type is "Product" or "Offer" or "AggregateOffer" or "PriceSpecification")
            {
                var r = Row("offer");
                r.Put("title", Get("name") ?? parent?.Values.GetValueOrDefault("name"));
                r.Put("fullTitle", Get("name") ?? parent?.Values.GetValueOrDefault("name"));
                if (Get("name") != null && Get("relation") == "itemListElement")
                    r.Put("listTitle", Get("name"));
                r.Put("condition", Get("itemCondition"));
                foreach (var key in new[] { "gtin", "gtin8", "gtin12", "gtin13", "gtin14" })
                    if (ValidGtin(Get(key)))
                        r.Put("gtinValue", Get(key));
                r.Put("priceCurrency", Get("priceCurrency"));
                r.Put("price", Get("price"));
                foreach (
                    var (key, prop) in new[]
                    {
                        ("priceValue", "price"),
                        ("minPriceValue", "lowPrice"),
                        ("maxPriceValue", "highPrice"),
                    }
                )
                    if (Decimal(Get(prop)) is { } n)
                        r.Put(key, n);
                if (
                    Decimal(Get("price")) is { } price
                    && Get("priceCurrency") is { } currency
                    && Regex.IsMatch(currency, "^[A-Z]{3}$")
                    && price >= long.MinValue
                    && price <= long.MaxValue
                )
                {
                    var money = Row("money");
                    money.Put("currencyCode", currency);
                    money.Put("units", decimal.Truncate(price));
                    money.Put(
                        "nanos",
                        decimal.Truncate((price - decimal.Truncate(price)) * 1000000000)
                    );
                }
                if (parent?.Kind == "schema.SoftwareApplication")
                {
                    var s = Row("softwareOffer");
                    s.Put("countryCode", Get("eligibleRegion") ?? Get("applicableCountry"));
                    s.Put("price", Get("price"));
                    s.Put("currencyCode", Get("priceCurrency"));
                }
                if (parent?.Kind is "schema.NewsArticle" or "schema.Article" or "schema.Periodical")
                {
                    var s = Row("publication");
                    s.Put(
                        "name",
                        parent.Values.GetValueOrDefault("name")
                            ?? parent.Values.GetValueOrDefault("headline")
                    );
                    s.Put("currency", Get("priceCurrency"));
                    s.Put("price", Get("price"));
                }
            }
            if (
                type == "MonetaryAmount"
                && Get("relation") == "shippingRate"
                && Decimal(Get("value")) is { } fee
            )
            {
                var r = Row("offer");
                r.Put("isFreeDelivery", fee == 0);
                r.Put("destination", parent?.Values.GetValueOrDefault("shippingDestination"));
                r.Put("currency", Get("currency"));
                r.Put("threshold", parent?.Values.GetValueOrDefault("freeShippingThreshold"));
            }
            if (type == "MerchantReturnPolicy" && Get("returnFees") is { } fees)
            {
                var r = Row("offer");
                r.Put("isFreeReturn", fees.EndsWith("FreeReturn", StringComparison.Ordinal));
                r.Put("destination", Get("applicableCountry"));
            }
            if (type == "SoftwareApplication")
            {
                var r = Row("software");
                foreach (var (key, prop) in Software)
                    r.Put(key, Get(prop));
                foreach (var child in children[e.Subject])
                {
                    var c = child.Values;
                    string? Pick(string k) => c.GetValueOrDefault(k);
                    switch (child.Kind)
                    {
                        case "schema.Offer":
                            var appPrice = EvidenceRecord.At(
                                "software",
                                child.Subject,
                                child.Source
                            );
                            appPrice.Put("application", e.Subject);
                            appPrice.Put("price", Pick("price"));
                            appPrice.Put("currency", Pick("priceCurrency"));
                            page.Study.Add(appPrice);
                            break;
                        case "schema.AggregateRating":
                            r.Put("rating", Pick("ratingValue"));
                            r.Put("ratingCount", Pick("ratingCount"));
                            r.Put("reviewCount", Pick("reviewCount"));
                            break;
                        case "schema.Review":
                            r.Put(
                                "reviewAuthor",
                                Pick("author")
                                    ?? children[child.Subject]
                                        .FirstOrDefault(x =>
                                            x.Values.GetValueOrDefault("relation") == "author"
                                        )
                                        ?.Values.GetValueOrDefault("name")
                            );
                            break;
                        case "schema.Organization" when Pick("relation") is "publisher" or "vendor":
                            r.Put("vendor", Pick("name"));
                            r.Put("vendorUrl", Pick("url"));
                            r.Put("vendorDeclaredPage", Pick("mainEntityOfPage"));
                            break;
                        case "schema.ImageObject":
                            var screen = Pick("relation") == "screenshot";
                            r.Put(
                                screen ? "screenUrlHref" : "iconUrlHref",
                                Pick("contentUrl") ?? Pick("url")
                            );
                            r.Put(
                                screen ? "screenUrlThumbnail" : "iconUrlThumbnail",
                                Pick("thumbnailUrl")
                            );
                            break;
                    }
                }
            }
            if (type == "Product")
            {
                var imageRefs = children[e.Subject]
                    .Where(c =>
                        c.Kind == "schema.ImageObject"
                        && c.Values.GetValueOrDefault("relation") == "image"
                    )
                    .Select(c =>
                        c.Values.GetValueOrDefault("contentUrl")
                        ?? c.Values.GetValueOrDefault("url")
                    )
                    .Concat(
                        (Get("image") ?? "").Split(" | ", StringSplitOptions.RemoveEmptyEntries)
                    );
                foreach (var href in imageRefs.OfType<string>().Distinct())
                {
                    if (
                        !Uri.TryCreate(
                            Uri.TryCreate(doc.BaseUri, UriKind.Absolute, out var basis)
                                ? basis
                                : new Uri(page.Url),
                            href,
                            out var image
                        )
                    )
                        continue;
                    var asset = (
                        page.Document?.Rendered ?? page.Document?.Raw
                    )?.Study.FirstOrDefault(a =>
                        a.Kind == "asset"
                        && a.Subject == image.AbsoluteUri
                        && a.Values.GetValueOrDefault("state") == "complete"
                    );
                    if (asset == null)
                        continue;
                    var dims = EvidenceRecord.At("productImage", asset.Subject, asset.Source);
                    dims.Put("product", e.Subject);
                    dims.Put("width", asset.Values.GetValueOrDefault("width"));
                    dims.Put("height", asset.Values.GetValueOrDefault("height"));
                    page.Study.Add(dims);
                }
            }
            if (type == "ImageObject")
            {
                var r = Row("rights");
                Rights(r, e);
            }
            if (
                type == "ListItem"
                && (
                    parent?.Kind == "schema.BreadcrumbList" || Get("parentType") == "BreadcrumbList"
                )
            )
            {
                var item = children[e.Subject]
                    .FirstOrDefault(x => x.Values.GetValueOrDefault("relation") == "item");
                var r = Row("crumb");
                r.Put("position", Get("position"));
                r.Put("title", Get("name") ?? item?.Values.GetValueOrDefault("name"));
                var target =
                    Get("item")
                    ?? item?.Values.GetValueOrDefault("url")
                    ?? (item?.Subject.StartsWith("http") == true ? item.Subject : null);
                if (
                    target != null
                    && Uri.TryCreate(new Uri(page.Url), target, out var u)
                    && u.Scheme is "http" or "https"
                )
                    r.Put("url", u.AbsoluteUri);
            }
            if (type == "Book" && ValidIsbn(Get("isbn")))
            {
                var r = Row("book");
                r.Put("isbn", Get("isbn"));
            }
            if (type is "DiscussionForumPosting" or "QAPage" or "DisambiguationPage")
            {
                var r = Row("pageType");
                r.Put(
                    type switch
                    {
                        "QAPage" => "isQnaPage",
                        "DisambiguationPage" => "isDisambiguationPage",
                        _ => "isForumPage",
                    },
                    true
                );
            }
            foreach (
                var k in new[]
                {
                    "datePublished",
                    "dateCreated",
                    "dateModified",
                    "startDate",
                    "endDate",
                    "validFrom",
                    "validThrough",
                }
            )
                if (Get(k) is { } value)
                    Date(page, e.Subject, e.Source + " " + k, value, k, type);
            if (
                Get("startDate") != null
                || Get("endDate") != null
                || Get("validFrom") != null
                || Get("validThrough") != null
            )
            {
                var r = Row("interval");
                r.Put("start", Get("startDate") ?? Get("validFrom"));
                r.Put("end", Get("endDate") ?? Get("validThrough"));
            }
            foreach (
                var pair in v.Where(p =>
                        !p.Key.StartsWith("jsonType.", StringComparison.Ordinal)
                        && p.Key is not ("path" or "parent" or "parentType" or "relation" or "type")
                    )
                    .Take(24)
            )
            {
                if (propertiesLeft <= 0)
                    break;
                propertiesLeft--;
                var r = Row("property");
                r.Put("name", pair.Key);
                r.Put("value", pair.Value);
                if (Get("jsonType." + pair.Key) is null or "String")
                    r.Put("text", pair.Value);
                r.Put("source", e.Source);
                r.Put("type", type);
                if (
                    Get("jsonType." + pair.Key) == "Number"
                    && long.TryParse(
                        pair.Value,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var number
                    )
                )
                    r.Put("integer", number);
            }
            if (parent != null)
            {
                var r = Row("property");
                r.Put("name", Get("relation"));
                r.Put("subobject", e.Subject);
                r.Put("source", e.Source);
                r.Put("type", parent.Kind[7..]);
            }
        }
        foreach (var t in input.Where(x => x.Kind == "telephone" && x.Values.ContainsKey("raw")))
            Phone(
                page,
                t.Subject,
                t.Source,
                t.Values["raw"],
                owner?.Values.GetValueOrDefault("countryCode")
            );
        foreach (
            var d in doc.Dates.Concat(
                doc.Metadata.Where(m =>
                    m.Name is "article:published_time" or "article:modified_time"
                )
            )
        )
            Date(page, page.Url, d.Name, d.Value, d.Name, "");
    }

    private static readonly (string, string)[] Addresses =
    [
        ("street", "streetAddress"),
        ("region", "addressRegion"),
        ("locality", "addressLocality"),
        ("postalCode", "postalCode"),
        ("sublocality", "subLocality"),
        ("county", "addressCounty"),
        ("languageCode", "inLanguage"),
        ("postBoxNumber", "postOfficeBoxNumber"),
        ("sortingCode", "sortingCode"),
        ("postalCodeNumberExtension", "postalCodeExtension"),
        ("premiseName", "premiseName"),
        ("subPremiseName", "subPremiseName"),
        ("thoroughfareName", "streetName"),
        ("thoroughfareNumber", "streetNumber"),
        ("dependentThoroughfareName", "dependentThoroughfareName"),
    ];
    private static readonly (string, string)[] Software =
    [
        ("applicationUrl", "url"),
        ("category", "applicationCategory"),
        ("countriesSupported", "countriesSupported"),
        ("description", "description"),
        ("genre", "genre"),
        ("iconUrlHref", "image"),
        ("inAppPurchase", "inAppPurchase"),
        ("langLocale", "inLanguage"),
        ("lastUpdated", "dateModified"),
        ("name", "name"),
        ("operatingSystems", "operatingSystem"),
        ("releaseDate", "datePublished"),
        ("screenUrlHref", "screenshot"),
        ("size", "fileSize"),
        ("subcategory", "applicationSubCategory"),
        ("vendor", "publisher"),
    ];

    private static decimal? Decimal(string? text) =>
        decimal.TryParse(
            text,
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out var n
        )
            ? n
            : null;

    private static string? Country(string? value) =>
        value is { Length: 2 } && value.All(char.IsAsciiLetter) ? value.ToUpperInvariant() : null;

    internal static bool ValidGtin(string? v) =>
        v != null
        && v.Length is 8 or 12 or 13 or 14
        && v.All(char.IsAsciiDigit)
        && v.Reverse().Select((ch, i) => (ch - '0') * (i % 2 == 0 ? 1 : 3)).Sum() % 10 == 0;

    internal static bool ValidIsbn(string? text)
    {
        var v = text?.Replace("-", "").Replace(" ", "");
        if (v?.Length == 13)
            return (v.StartsWith("978") || v.StartsWith("979")) && ValidGtin(v);
        return v?.Length == 10
            && v[..9].All(char.IsAsciiDigit)
            && (char.IsAsciiDigit(v[9]) || v[9] == 'X')
            && v.Select((ch, i) => (ch == 'X' ? 10 : ch - '0') * (10 - i)).Sum() % 11 == 0;
    }

    private static void Phone(
        SnapshotPage page,
        string subject,
        string source,
        string raw,
        string? region
    )
    {
        var r = EvidenceRecord.At("phone", subject, source);
        r.Put("rawInput", raw);
        page.Study.Add(r);
        var util = PhoneNumberUtil.GetInstance();
        try
        {
            var n = util.ParseAndKeepRawInput(raw, region ?? "ZZ");
            if (!util.IsValidNumber(n))
                return;
            var national = util.GetNationalSignificantNumber(n);
            r.Put("nationalNumber", national);
            r.Put("countryCode", n.CountryCode);
            r.Put("countryCodeSource", n.CountryCodeSource.ToString());
            r.Put("extension", n.Extension);
            r.Put("italianLeadingZero", national.StartsWith('0'));
            if (national.StartsWith('0'))
                r.Put("numberOfLeadingZeros", national.TakeWhile(c => c == '0').Count());
            var area = util.GetLengthOfGeographicalAreaCode(n);
            if (area > 0 && area <= national.Length)
                r.Put("areaCode", national[..area]);
            r.Put(
                "nationalPrefix",
                util.GetNddPrefixForRegion(util.GetRegionCodeForNumber(n), true)
            );
        }
        catch (NumberParseException) { }
    }

    internal static bool Article(string type) =>
        type.EndsWith("Article", StringComparison.Ordinal)
        || type is "BlogPosting" or "LiveBlogPosting" or "Report";

    internal static void Date(
        SnapshotPage page,
        string subject,
        string source,
        string value,
        string field,
        string type
    )
    {
        var m = Regex.Match(
            value,
            @"^(\d{4})(?:-(\d{2})(?:-(\d{2})(?:[T ](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d{1,9}))?)?(Z|[+-]\d{2}:\d{2})?)?)?)?$"
        );
        if (!m.Success)
            return;
        int P(int i, int missing = 0) =>
            m.Groups[i].Success
                ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture)
                : missing;
        int y = P(1),
            mo = P(2, 1),
            d = P(3, 1);
        if (
            y < 1
            || mo is < 1 or > 12
            || d < 1
            || d > DateTime.DaysInMonth(y, mo)
            || P(4) > 23
            || P(5) > 59
            || P(6) > 59
        )
            return;
        var zone = m.Groups[8].Value;
        if (
            zone.Length == 6
            && (
                int.Parse(zone[1..3]) > 14
                || int.Parse(zone[4..]) >= 60
                || zone[1..3] == "14" && zone[4..] != "00"
            )
        )
            return;
        var r = EvidenceRecord.At("date", subject, source);
        page.Study.Add(r);
        r.Put("literal", value);
        var keys = new[] { "year", "month", "day", "hours", "minutes", "seconds" };
        for (int i = 1; i <= 6; i++)
            if (m.Groups[i].Success)
                r.Put(keys[i - 1], P(i));
        if (m.Groups[7].Success)
            r.Put("nanos", int.Parse(m.Groups[7].Value.PadRight(9, '0')));
        r.Put(
            "precisionMark",
            m.Groups[7].Success
                ? "fraction"
                : keys[Enumerable.Range(1, 6).Last(i => m.Groups[i].Success) - 1]
        );
        r.Put("fromExplicitTimeZone", m.Groups[8].Success);
        if (
            m.Groups[8].Success
            && DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var instant
            )
        )
        {
            r.Put("utcOffset", m.Groups[8].Value);
            r.Put("timeZoneOffsetSeconds", instant.Offset.TotalSeconds);
            r.Put("instant", instant.ToUnixTimeSeconds());
            if (field == "article:published_time" || field == "datePublished" && Article(type))
                r.Put("bylineInstant", instant.ToUnixTimeSeconds());
        }
        if (field == "article:published_time" || field == "datePublished" && Article(type))
            r.Put("bylineDate", value);
        if (type.EndsWith("Event") && field == "startDate")
            r.Put("eventDate", value);
    }

    private static void Hours(SnapshotPage page, EvidenceRecord e)
    {
        foreach (var key in new[] { "opens", "closes" })
            if (
                e.Values.TryGetValue(key, out var value)
                && TimeOnly.TryParseExact(
                    value,
                    ["HH:mm", "HH:mm:ss", "HH:mm:ss.FFFFFFF"],
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var time
                )
            )
            {
                var t = EvidenceRecord.At("time", e.Subject, e.Source + " " + key);
                t.Put("hours", time.Hour);
                t.Put("minutes", time.Minute);
                if (value.Count(c => c == ':') == 2)
                    t.Put("seconds", time.Second);
                if (value.Contains('.'))
                    t.Put("nanos", (time.Ticks % TimeSpan.TicksPerSecond) * 100);
                page.Study.Add(t);
            }
        if (
            !TimeOnly.TryParse(
                e.Values.GetValueOrDefault("opens"),
                CultureInfo.InvariantCulture,
                out var open
            )
            || !TimeOnly.TryParse(
                e.Values.GetValueOrDefault("closes"),
                CultureInfo.InvariantCulture,
                out var close
            )
        )
            return;
        foreach (var item in (e.Values.GetValueOrDefault("dayOfWeek") ?? "").Split(" | "))
        {
            var day = item.Split('/').Last();
            var index = Array.IndexOf(Week, day);
            if (index < 0)
                continue;
            var start = index * 86400 + open.ToTimeSpan().TotalSeconds;
            var end = index * 86400 + close.ToTimeSpan().TotalSeconds + (close < open ? 86400 : 0);
            Add(start, Math.Min(end, 604800));
            if (end > 604800)
                Add(0, end - 604800);
            void Add(double a, double b)
            {
                var r = EvidenceRecord.At("hours", e.Subject, e.Source);
                r.Put("day", day);
                r.Put("startWeekSecond", a);
                r.Put("endWeekSecond", b);
                r.Put("closed", open == close);
                r.Put("validFrom", e.Values.GetValueOrDefault("validFrom"));
                r.Put("validThrough", e.Values.GetValueOrDefault("validThrough"));
                page.Study.Add(r);
            }
        }
    }

    internal static void Rights(EvidenceRecord r, EvidenceRecord e)
    {
        foreach (
            var (field, key) in new[]
            {
                ("licenseUrl", "license"),
                ("licenseUrl", "licenseUrl"),
                ("acquireLicensePage", "acquireLicensePage"),
                ("creditText", "creditText"),
                ("creditText", "creditLine"),
                ("copyrightNotice", "copyrightNotice"),
                ("creator", "creator"),
                ("creator", "author"),
            }
        )
        {
            if (e.Values.TryGetValue(key, out var value))
            {
                r.Put(field, value);
                r.Put("source", e.Source);
                r.Put(
                    field switch
                    {
                        "creditText" => "creditSource",
                        "copyrightNotice" => "copyrightSource",
                        "creator" => "creatorSource",
                        _ => "licenseSource",
                    },
                    e.Source
                );
            }
        }
        if (
            r.Values.TryGetValue("licenseUrl", out var u)
            && Uri.TryCreate(u, UriKind.Absolute, out var license)
            && license.Host == "creativecommons.org"
        )
        {
            var parts = license.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0] == "licenses")
            {
                r.Put("licenseType", "CC " + parts[1]);
                r.Put(
                    "isRetiredCcUrl",
                    parts[1] is "sampling" or "sampling+" or "nc-sampling+" or "devnations"
                );
            }
        }
    }
}
