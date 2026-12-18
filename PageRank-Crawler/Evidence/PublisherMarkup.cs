using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace PageRank_Crawler.Evidence;

internal static class PublisherMarkup
{
    internal const int ScriptLimit = 8,
        TextLimit = 65536,
        RecordLimit = 160;
    private static readonly HashSet<string> Properties = new(
        (
            """
            name legalName alternateName headline alternativeHeadline description articleSection datePublished dateCreated dateModified startDate endDate validFrom validThrough opens closes dayOfWeek
            addressCountry countryCode addressRegion addressLocality postalCode streetAddress postOfficeBoxNumber dependentLocality subLocality addressCounty
            streetNumber streetName premiseName subPremiseName dependentThoroughfareName sortingCode postalCodeExtension languageCode inLanguage
            latitude longitude telephone openingHours timeZone hoursAvailable menu hasMenu sameAs url contentUrl thumbnailUrl embedUrl caption transcript duration
            license acquireLicensePage copyrightNotice copyrightHolder copyrightYear creditText creator author position item itemListElement identifier
            brand price priceCurrency lowPrice highPrice minPrice maxPrice itemCondition gtin gtin8 gtin12 gtin13 gtin14 isbn bookEdition
            applicationCategory applicationSubCategory operatingSystem softwareVersion fileSize countriesSupported availableOnDevice featureList
            screenshot image genre ratingValue ratingCount reviewCount reviewBody releaseNotes downloadUrl installUrl publisher target urlTemplate
            inAppPurchase value currency shippingDestination applicableCountry returnFees shippingRate freeShippingThreshold monetaryAmount eligibleRegion
            itemReviewed offers vendor seller applicationSuite isAccessibleForFree potentialAction mainEntityOfPage width height keywords
            """
        ).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
        StringComparer.OrdinalIgnoreCase
    );
    private static readonly Dictionary<string, string> Inferred = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["item"] = "Thing",
        ["creator"] = "Person",
        ["addressCountry"] = "Country",
        ["address"] = "PostalAddress",
        ["geo"] = "GeoCoordinates",
        ["openingHoursSpecification"] = "OpeningHoursSpecification",
        ["specialOpeningHoursSpecification"] = "OpeningHoursSpecification",
        ["offers"] = "Offer",
        ["itemListElement"] = "ListItem",
        ["aggregateRating"] = "AggregateRating",
        ["review"] = "Review",
        ["image"] = "ImageObject",
        ["shippingDetails"] = "OfferShippingDetails",
        ["hasMerchantReturnPolicy"] = "MerchantReturnPolicy",
        ["shippingRate"] = "MonetaryAmount",
        ["priceSpecification"] = "PriceSpecification",
    };

    private static string Term(string s) => s.Trim().TrimEnd('/').Split('/', '!', '#', ':').Last();

    internal static List<EvidenceRecord> Read(IDocument doc, Uri basis)
    {
        var records = new List<EvidenceRecord>();
        var scripts = doc.QuerySelectorAll("script[type='application/ld+json']")
            .Take(ScriptLimit)
            .Select(s => s.TextContent);
        ReadScripts(scripts, basis, "raw JSON-LD", records);
        var scopes = new Dictionary<IElement, EvidenceRecord>();
        foreach (var scope in doc.QuerySelectorAll("[itemscope][itemtype],[typeof]").Take(48))
        {
            if (records.Count >= RecordLimit)
                break;
            var micro = scope.HasAttribute("itemscope");
            var kind = (scope.GetAttribute(micro ? "itemtype" : "typeof") ?? "")
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            if (kind == null)
                continue;
            var id = scope.GetAttribute(micro ? "itemid" : "about") ?? "node-" + records.Count;
            var row = EvidenceRecord.At(
                "schema." + Term(kind),
                id,
                micro ? "raw microdata" : "raw RDFa"
            );
            row.Put("type", Term(kind));
            scopes[scope] = row;
            if (
                scope.ParentElement?.Closest("[itemscope],[typeof]") is { } parent
                && scopes.TryGetValue(parent, out var parentRecord)
            )
            {
                row.Put("parent", parentRecord.Subject);
                row.Put("parentType", parentRecord.Values["type"]);
                row.Put("relation", scope.GetAttribute(micro ? "itemprop" : "property"));
            }
            foreach (var e in scope.QuerySelectorAll(micro ? "[itemprop]" : "[property]").Take(96))
            {
                if (
                    e.ParentElement?.Closest("[itemscope],[typeof]") != scope
                    || e.Matches("[itemscope],[typeof],input,textarea,select,script,style")
                )
                    continue;
                var prop = Term(e.GetAttribute(micro ? "itemprop" : "property") ?? "");
                if (!Properties.Contains(prop))
                    continue;
                var val =
                    e.GetAttribute("content")
                    ?? e.GetAttribute("datetime")
                    ?? e.GetAttribute("href")
                    ?? e.GetAttribute("src")
                    ?? e.TextContent.Trim();
                row.Put(prop, val);
            }
            records.Add(row);
        }
        foreach (var a in doc.QuerySelectorAll("a[href^='tel:']").Take(8))
        {
            var r = EvidenceRecord.At("telephone", basis.AbsoluteUri, "publisher tel link");
            r.Put("raw", a.GetAttribute("href")?[4..]);
            records.Add(r);
        }
        return records;
    }

    internal static void ReadScripts(
        IEnumerable<string> scripts,
        Uri basis,
        string source,
        List<EvidenceRecord> records
    )
    {
        var index = 0;
        var initialCount = records.Count;
        foreach (var script in scripts.Take(ScriptLimit))
        {
            var root = "script[" + (index++) + "]";
            if (script.Length > TextLimit)
            {
                State("size limit");
                continue;
            }
            try
            {
                using var doc = JsonDocument.Parse(
                    script,
                    new JsonDocumentOptions { MaxDepth = 32 }
                );
                Visit(doc.RootElement, root, "", "", "", 0);
            }
            catch (JsonException)
            {
                State("invalid JSON");
            }
            void State(string state)
            {
                var r = EvidenceRecord.At("markupState", root, source);
                r.Put("state", state);
                records.Add(r);
            }
        }
        void Visit(
            JsonElement item,
            string path,
            string relation,
            string parent,
            string parentType,
            int depth
        )
        {
            if (depth > 12 || records.Count - initialCount >= RecordLimit)
                return;
            if (item.ValueKind == JsonValueKind.Array)
            {
                var n = 0;
                foreach (var child in item.EnumerateArray().Take(24))
                    Visit(child, path + "[" + (n++) + "]", relation, parent, parentType, depth + 1);
                return;
            }
            if (item.ValueKind != JsonValueKind.Object)
                return;
            string[] types = [];
            if (item.TryGetProperty("@type", out var t))
                types =
                    t.ValueKind == JsonValueKind.String ? [Term(t.GetString()!)]
                    : t.ValueKind == JsonValueKind.Array
                        ? t.EnumerateArray()
                            .Where(x => x.ValueKind == JsonValueKind.String)
                            .Take(4)
                            .Select(x => Term(x.GetString()!))
                            .ToArray()
                    : [];
            if (types.Length == 0 && Inferred.TryGetValue(relation, out var inferred))
                types = [inferred];
            var id = path;
            if (
                item.TryGetProperty("@id", out var ident)
                && ident.ValueKind == JsonValueKind.String
                && Uri.TryCreate(basis, ident.GetString(), out var uri)
                && uri.Scheme is "http" or "https"
            )
                id = uri.AbsoluteUri;
            foreach (
                var type in types.Where(type => Regex.IsMatch(type, @"^[A-Za-z][A-Za-z0-9]{0,63}$"))
            )
            {
                var r = EvidenceRecord.At("schema." + type, id, source + " " + path);
                r.Put("type", type);
                r.Put("path", path);
                if (id == path && ident.ValueKind != JsonValueKind.Undefined)
                    r.Put("unresolvedId", true);
                r.Put("parent", parent);
                r.Put("parentType", parentType);
                r.Put("relation", relation);
                if (item.TryGetProperty("address", out var address))
                {
                    // Record multiplicity before child sampling can drop a branch address.
                    if (address.ValueKind == JsonValueKind.Array && address.GetArrayLength() > 1)
                        r.Put("multipleAddresses", true);
                    else if (
                        address.ValueKind == JsonValueKind.String
                        && (
                            item.TryGetProperty("openingHoursSpecification", out _)
                            || item.TryGetProperty("specialOpeningHoursSpecification", out _)
                        )
                    )
                        r.Put("address", address.GetString());
                }
                foreach (var prop in item.EnumerateObject().Take(96))
                {
                    var key = Term(prop.Name);
                    if (!Properties.Contains(key))
                        continue;
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        var values = prop
                            .Value.EnumerateArray()
                            .Take(16)
                            .Select(Scalar)
                            .Where(v => v != null);
                        r.Put(key, string.Join(" | ", values));
                    }
                    else
                    {
                        r.Put(key, Scalar(prop.Value));
                        if (r.Values.ContainsKey(key))
                            r.Put("jsonType." + key, prop.Value.ValueKind.ToString());
                    }
                }
                records.Add(r);
            }
            foreach (var prop in item.EnumerateObject().Take(96))
                if (prop.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                    Visit(
                        prop.Value,
                        path + "." + prop.Name,
                        Term(prop.Name),
                        id,
                        types.FirstOrDefault() ?? parentType,
                        depth + 1
                    );
        }
    }

    private static string? Scalar(JsonElement v) =>
        v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            JsonValueKind.Object
                when v.TryGetProperty("@id", out var id) && id.ValueKind == JsonValueKind.String =>
                id.GetString(),
            _ => null,
        };
}
