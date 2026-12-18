using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OfficeOpenXml;
using PageRank_Crawler.Imports;
using PageRank_Crawler.Models;
using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class OptionalImportTests
{
    private const string Origin = "https://wash.example";

    private static SnapshotPage Page(string path, string lang = "en-US") =>
        new()
        {
            Url = Origin + path,
            FinalUrl = Origin + path,
            StatusCode = 200,
            Title = "Monthly Wash",
            MetaDescription = "Wash, wax and shine",
            Document = new() { Rendered = new() { Language = lang } },
        };

    private static JsonElement Json(string s) => JsonSerializer.Deserialize<JsonElement>(s);

    private static JsonElement Crux(
        string scope,
        string subject,
        string device,
        string metrics,
        int end = 29
    ) =>
        Json(
            "{\"record\":{\"key\":"
                + JsonSerializer.Serialize(
                    new Dictionary<string, string> { [scope] = subject, ["formFactor"] = device }
                )
                + ",\"collectionPeriod\":{\"firstDate\":{\"year\":2024,\"month\":2,\"day\":2},\"lastDate\":{\"year\":2024,\"month\":2,\"day\":"
                + end
                + "}},\"metrics\":{"
                + metrics
                + "}}}"
        );

    private const string Cls =
        "\"cumulative_layout_shift\":{\"histogram\":[{\"start\":\"0.00\",\"density\":0.90}],\"percentiles\":{\"p75\":\"0.08\"}}";
    private const string Inp = "\"interaction_to_next_paint\":{\"percentiles\":{\"p75\":190}}";
    private const string Lcp = "\"largest_contentful_paint\":{\"percentiles\":{\"p75\":2300}}";

    [Fact]
    public void Crux_prefers_exact_device_url_and_keeps_missing_metrics_and_origin_scope()
    {
        var source = new[]
        {
            Crux("origin", Origin, "PHONE", Inp + "," + Lcp),
            Crux("url", Origin + "/Case", "PHONE", Cls),
            Crux("origin", Origin, "DESKTOP", Inp + "," + Lcp),
            Crux("url", Origin + "/Case", "PHONE", Lcp, 28),
            Crux("url", Origin + "/Case", "TABLET", Lcp),
            Json("""{"error":{"code":404,"status":"NOT_FOUND"}}"""),
        };
        var result = CruxImport.Read(
            source,
            [Page("/Case"), Page("/case"), new() { Url = "https://another.example/Case" }]
        );
        Assert.Equal(4, result.Count);
        var exact = Assert.Single(result, r => r.Scope == "URL");
        Assert.Equal(0.08m, exact.ClsP75);
        Assert.Null(exact.InpP75Ms);
        Assert.Null(exact.LcpP75Ms);
        Assert.Equal(new DateOnly(2024, 2, 29), exact.PeriodEnd);
        Assert.Equal(Origin + "/Case", exact.Subject);
        var desktop = Assert.Single(
            result,
            r => r.Page == Origin + "/Case" && r.FormFactor == "DESKTOP"
        );
        Assert.Equal(Origin, desktop.Subject);
        Assert.Equal(190, desktop.InpP75Ms);
        Assert.Equal(2300, desktop.LcpP75Ms);
        Assert.All(
            result.Where(r => r.Page.EndsWith("/case")),
            r => Assert.Equal("origin", r.Scope)
        );
        Assert.Empty(
            CruxImport.Read(
                [
                    Crux(
                        "url",
                        Origin + "/Case",
                        "PHONE",
                        "\"interaction_to_next_paint\":{\"histogram\":[]}"
                    ),
                ],
                [Page("/Case")]
            )
        );
        Assert.Throws<InvalidDataException>(() =>
            CruxImport.Read(
                [source[1], Crux("url", Origin + "/Case", "PHONE", Lcp)],
                [Page("/Case")]
            )
        );
    }

    [Fact]
    public void Crux_uses_only_provider_attested_normalization_and_retains_the_measured_subject()
    {
        var response = Crux("url", Origin + "/store", "PHONE", Cls);
        var normalized = JsonSerializer.SerializeToElement(
            new
            {
                record = response.GetProperty("record"),
                urlNormalizationDetails = new
                {
                    originalUrl = Origin + "/store?plan=one",
                    normalizedUrl = Origin + "/store",
                },
            }
        );
        var row = Assert.Single(
            CruxImport.Read([normalized], [Page("/store?plan=one"), Page("/store?plan=two")])
        );
        Assert.Equal("normalized URL", row.Scope);
        Assert.Equal(Origin + "/store", row.Subject);
    }

    private static JsonElement Rdap(
        string domain,
        string events,
        string retrieved = "2025-01-11T00:00:00Z",
        string extra = ""
    ) =>
        Json(
            "{\"registryUrl\":\"https://registry.example/rdap/domain/"
                + domain
                + "\",\"retrievedAt\":\""
                + retrieved
                + "\",\"response\":{\"objectClassName\":\"domain\",\"ldhName\":\""
                + domain
                + "\",\"events\":["
                + events
                + "]"
                + extra
                + "}}"
        );

    private static string Event(string action, string when) =>
        JsonSerializer.Serialize(new { eventAction = action, eventDate = when });

    [Fact]
    public void Rdap_uses_registry_domain_and_latest_visible_registration_with_utc_provenance()
    {
        var run = new RunSnapshot { StartUrl = "https://store.shop.example.co.uk/path" };
        var events = string.Join(
            ",",
            Event("registration", "2000-06-01T00:00:00Z"),
            Event("reregistration", "2024-12-31T19:00:00-05:00"),
            Event("expiration", "2035-06-01T00:00:00Z"),
            Event("last changed", "2025-01-10T00:00:00Z")
        );
        var row = Assert.Single(
            RdapImport.Read([Rdap("example.co.uk", events), Rdap("unrelated.co.uk", events)], run)
        );
        Assert.Equal("example.co.uk", row.Domain);
        Assert.Equal("reregistration", row.EventAction);
        Assert.Equal(10, row.RegistryAgeDays);
        Assert.Equal(10958, row.LastCreationDaysSince1995);
        Assert.Equal("https://registry.example/rdap/domain/example.co.uk", row.RegistryUrl);

        var privateSuffix = new RunSnapshot { StartUrl = "https://store.github.io/" };
        var single = Assert.Single(
            RdapImport.Read(
                [
                    Rdap("store.github.io", events),
                    Rdap("github.io", Event("registration", "2025-01-01T00:00:00Z")),
                ],
                privateSuffix
            )
        );
        Assert.Equal("github.io", single.Domain);
        Assert.Equal(10, single.RegistryAgeDays);
        Assert.Null(single.LastCreationDaysSince1995);
    }

    [Fact]
    public void Rdap_missing_redacted_and_future_events_cannot_create_a_registration_date()
    {
        var run = new RunSnapshot { StartUrl = Origin };
        var row = Assert.Single(
            RdapImport.Read(
                [
                    Rdap(
                        "wash.example",
                        Event("registration", "2001-01-01T00:00:00Z"),
                        "2024-01-01T00:00:00Z"
                    ),
                    Rdap(
                        "wash.example",
                        Event("expiration", "2029-01-01T00:00:00Z")
                            + ","
                            + Event("reregistration", "2028-01-01T00:00:00Z")
                    ),
                ],
                run
            )
        );
        Assert.Null(row.RegistryAgeDays);
        Assert.Null(row.EventDate);
        var redacted = Assert.Single(
            RdapImport.Read(
                [
                    Rdap(
                        "wash.example",
                        Event("reregistration", "2025-01-01T00:00:00Z"),
                        extra: ",\"redacted\":[{\"prePath\":\"$.events[1]\"}]"
                    ),
                ],
                run
            )
        );
        Assert.Equal(10, redacted.RegistryAgeDays);
        Assert.Null(redacted.LastCreationDaysSince1995);
        Assert.Contains("incomplete", redacted.Coverage);
        Assert.Empty(
            RdapImport.Read([Rdap("wash.example", "")], new() { StartUrl = "http://127.0.0.1/" })
        );
    }

    private const string Header = "accountId,itemId,country,language,link,title,description\n";

    private static List<MerchantObservation> Merchant(string csv, params SnapshotPage[] pages)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Header + csv));
        return MerchantImport.Read(input, pages);
    }

    [Fact]
    public void Merchant_preserves_account_item_country_language_and_explicit_page_matches()
    {
        var result = Merchant(
            """
            123,001,US,en,https://wash.example/store,Monthly   Wash,"Wash, wax and shine"
            456,001,CA,fr,https://wash.example/fr,Nettoyage,"Autre
            description"
            123,001,CA,en,https://wash.example/canada,Pass,Canadian offer
            123,001,US,es,https://wash.example/store,Mensual,Oferta
            777,004,US,en,https://wash.example/missing,Missing,Missing
            """,
            Page("/store"),
            Page("/fr", "fr-CA"),
            Page("/canada", "en-CA")
        );
        Assert.Equal(5, result.Count);
        var us = Assert.Single(
            result,
            r => r.Country == "US" && r.Language == "en" && r.AccountId == "123"
        );
        Assert.Equal("001", us.ItemId);
        Assert.True(us.TitleMatches);
        Assert.True(us.DescriptionMatches);
        var fr = Assert.Single(result, r => r.AccountId == "456");
        Assert.False(fr.TitleMatches);
        Assert.False(fr.DescriptionMatches);
        Assert.True(
            fr.FeedDescription!.Contains("Autre") && fr.FeedDescription.Contains("description")
        );
        Assert.Null(Assert.Single(result, r => r.Language == "es").TitleMatches);
        var missing = Assert.Single(result, r => r.ItemId == "004");
        Assert.Equal("unmatched landing URL", missing.Coverage);
        Assert.Null(missing.PageTitle);
        Assert.Equal(3, result.Count(r => r.Coverage == "matched"));
    }

    [Fact]
    public void Merchant_withholds_comparison_for_shared_identity_partial_copy_or_redirect()
    {
        var page = Page("/offer");
        page.Document!.Rendered!.DescriptionCaptureTruncated = true;
        var csv = "1,1,US,en,https://wash.example/offer,Wash,Wash";
        var result = Merchant(csv + "\n" + csv.Replace("1,1,US", "2,1,US"), page);
        Assert.All(
            result,
            r =>
            {
                Assert.Contains("ambiguous", r.Coverage);
                Assert.Null(r.TitleMatches);
            }
        );
        var partial = Assert.Single(Merchant(csv, page));
        Assert.False(partial.TitleMatches);
        Assert.Null(partial.DescriptionMatches);
        page.StatusCode = 302;
        Assert.Null(Assert.Single(Merchant(csv, page)).TitleMatches);
        Assert.Throws<InvalidDataException>(() =>
            Merchant(csv + "\n" + csv.Replace("/offer", "/other"), page)
        );
    }

    [Fact]
    public void Merchant_fragment_variants_require_an_observed_fragment()
    {
        var csv = "1,red,US,en,https://wash.example/offer#red,Monthly Wash,Wash";
        var plain = Page("/offer");
        var unmatched = Assert.Single(Merchant(csv, plain));
        Assert.EndsWith("#red", unmatched.LandingUrl);
        Assert.Equal("unmatched landing URL", unmatched.Coverage);
        Assert.Null(unmatched.TitleMatches);
        var variant = Page("/offer#red");
        variant.Document!.BrowserUrl = plain.Url;
        Assert.Null(Assert.Single(Merchant(csv, variant)).TitleMatches);
        variant.Document.BrowserUrl = variant.Url;
        Assert.True(Assert.Single(Merchant(csv, variant)).TitleMatches);
    }

    [Fact]
    public void Conflicts_only_in_superseded_captures_are_independent_of_file_order()
    {
        var run = new RunSnapshot { StartUrl = Origin, Pages = [Page("/store")] };
        var crux = new[]
        {
            Crux("url", Origin + "/store", "PHONE", Lcp, 28),
            Crux("url", Origin + "/store", "PHONE", Inp, 28),
            Crux("url", Origin + "/store", "PHONE", Cls, 29),
        };
        var rdap = new[]
        {
            Rdap(
                "wash.example",
                Event("registration", "2000-01-01T00:00:00Z"),
                "2024-01-01T00:00:00Z"
            ),
            Rdap(
                "wash.example",
                Event("registration", "2001-01-01T00:00:00Z"),
                "2024-01-01T00:00:00Z"
            ),
            Rdap("wash.example", Event("reregistration", "2025-01-01T00:00:00Z")),
        };
        foreach (var i in new[] { 0, 1, 2 })
        foreach (var j in new[] { 0, 1, 2 }.Where(x => x != i))
        {
            int k = 3 - i - j;
            Assert.Equal(
                0.08m,
                Assert.Single(CruxImport.Read([crux[i], crux[j], crux[k]], run.Pages)).ClsP75
            );
            Assert.Equal(
                10,
                Assert.Single(RdapImport.Read([rdap[i], rdap[j], rdap[k]], run)).RegistryAgeDays
            );
        }
        foreach (var records in new[] { new[] { rdap[0], rdap[1] }, new[] { rdap[1], rdap[0] } })
            Assert.Throws<InvalidDataException>(() => RdapImport.Read(records, run));
        foreach (var records in new[] { new[] { crux[0], crux[1] }, new[] { crux[1], crux[0] } })
            Assert.Throws<InvalidDataException>(() => CruxImport.Read(records, run.Pages));
    }

    [Fact]
    public async Task All_eleven_fields_survive_the_snapshot_and_export_with_counts()
    {
        var dir = Directory.CreateTempSubdirectory("crawler-import-test-");
        try
        {
            string Write(string name, string content)
            {
                var path = Path.Combine(dir.FullName, name);
                File.WriteAllText(path, content);
                return path;
            }
            var config = new ImportFiles
            {
                Crux = Write(
                    "crux.json",
                    JsonSerializer.Serialize(
                        new[]
                        {
                            Crux("url", Origin + "/store", "PHONE", Cls + "," + Inp + "," + Lcp),
                            Crux("origin", Origin, "DESKTOP", Lcp),
                        }
                    )
                ),
                Rdap = Write(
                    "rdap.json",
                    Rdap("wash.example", Event("registration", "2001-01-01T00:00:00Z")).GetRawText()
                ),
                Merchant = Write(
                    "merchant.csv",
                    Header + "123,001,US,en," + Origin + "/store,Monthly Wash,Other"
                ),
            };
            var run = new RunSnapshot
            {
                Host = "wash.example",
                StartUrl = Origin,
                Pages = [Page("/store")],
            };
            OptionalImports.Apply(run, config);
            var root = Path.Combine(dir.FullName, "runs", "wash.example", "20250101-000000");
            await RunSnapshotStore.SaveAsync(run, root, default);
            var saved = RunSnapshotStore.Load(Path.Combine(root, "snapshot.json"));
            var index = ImportReport.Fields(saved.OptionalImports!).ToList();
            var digest = SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    string.Join('\n', index.Select(r => r.SourceKey).Order(StringComparer.Ordinal))
                )
            );
            Assert.Equal(
                "3f7bb93ce3e3c26ecfb2579682f56aa5eedede9f1bea0b94a72f90eb94e3afd6",
                Convert.ToHexStringLower(digest)
            );
            Assert.Equal(11, index.Select(r => r.SourceKey).Distinct().Count());
            Assert.All(index, r => Assert.True(r.Observations > 0));
            Assert.Equal("merchant.csv", saved.OptionalImports!.MerchantFile);
            var file = Path.Combine(dir.FullName, "report.xlsx");
            ExcelReport.Write(saved, file);
            using var book = new ExcelPackage(new FileInfo(file));
            Assert.Equal(11, book.Workbook.Worksheets["Data Sources"].Dimension.End.Row - 1);
            var cruxSheet = book.Workbook.Worksheets["CrUX Observations"];
            Assert.Equal(3, cruxSheet.Dimension.End.Row);
            Assert.Equal("2024-02-02", cruxSheet.Cells["E2"].Text);
            Assert.Equal("2024-02-29", cruxSheet.Cells["F2"].Text);
            Assert.Equal(
                "2025-01-11T00:00:00.0000000+00:00",
                book.Workbook.Worksheets["Registry Events"].Cells["C2"].Text
            );
            Assert.Equal(2, book.Workbook.Worksheets["Registry Events"].Dimension.End.Row);
            Assert.Equal(2, book.Workbook.Worksheets["Merchant Offers"].Dimension.End.Row);
            OptionalImports.Apply(run, new());
            Assert.All(
                ImportReport.Fields(run.OptionalImports!),
                r =>
                {
                    Assert.Equal(0, r.Observations);
                    Assert.Equal("input not supplied", r.Availability);
                }
            );
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
