using PageRank_Crawler.Crawling;
using PageRank_Crawler.Gsc;
using PageRank_Crawler.Models;
using PageRank_Crawler.Visibility;
using static PageRank_Crawler.Visibility.VisibilityReport;

namespace PageRank_Crawler.Tests;

public class VisibilityAnalysisTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.Parse("2026-01-05T15:00:00Z");
    private const string A = "https://example.org/stores/a",
        B = "https://example.org/stores/b";

    private static RunSnapshot Run() =>
        new()
        {
            Host = "example.org",
            CrawledAt = At,
            Pages = [new() { Url = A }, new() { Url = B }],
        };

    private static VisibilityInputs Plan() =>
        new()
        {
            Source = "store roster",
            ObservedAt = At,
            SearchAt = At,
            Stores =
            [
                new()
                {
                    StoreId = "a",
                    ProfileId = "profile-a",
                    Url = A,
                    Address = "10 Oak St",
                    TimeZone = "America/New_York",
                    ClosedFrom = new(2025, 12, 1),
                    ReopensOn = new(2026, 1, 5),
                },
                new()
                {
                    StoreId = "b",
                    ProfileId = "profile-b",
                    Url = B,
                    Address = "10 Oak St",
                    TimeZone = "America/New_York",
                    ExpectedOpen = false,
                },
            ],
        };

    private static ProfileInput Profile(string id, DateTimeOffset at, int count) =>
        new()
        {
            StoreId = id,
            ProfileId = "profile-" + id,
            AccountId = "group",
            Source = "owner dashboard",
            At = at,
            Status = "temporarily closed",
            ReviewCount = count,
            ReviewCoverage = "all published",
            Address = "10 Oak St",
            FieldsComplete = true,
        };

    [Fact]
    public void Reopening_colocation_reviews_and_scoped_owner_notices_have_independent_outcomes()
    {
        var run = Run();
        var plan = Plan();
        var prior = Profile("a", At.AddDays(-7), 70);
        var current = Profile("a", At, 60);
        plan.Profiles = [prior, current, Profile("b", At, 2)];
        plan.Notices =
        [
            new(
                "account suspension",
                "group",
                "owner account email",
                At,
                At,
                null,
                "manager suspended"
            ),
            new(
                "review restriction",
                "profile-b",
                "public profile warning",
                At,
                At,
                null,
                "new reviews disabled"
            ),
        ];
        VisibilityAnalysis.Apply(run, plan);
        var f = run.Visibility!.Findings;
        bool Has(int check, string store, string outcome) =>
            f.Any(r =>
                r.Check == check && r.Subject.StartsWith(store + " |") && r.Outcome == outcome
            );
        Assert.True(Has(2, "a", Discrepancy));
        Assert.True(Has(2, "b", Context));
        Assert.True(Has(3, "a", Context));
        Assert.True(Has(3, "b", Context));
        Assert.Contains(
            f,
            r => r.Check == 4 && r.Outcome == Discrepancy && r.Evidence.Contains("phone: missing")
        );
        Assert.Contains(
            f,
            r => r.Check == 5 && r.Outcome == Context && r.Evidence.Contains("count change -10")
        );
        Assert.True(Has(6, "a", Missing));
        Assert.True(Has(6, "b", Confirmed));
        var account = Assert.Single(f, r => r.Check == 7);
        Assert.Equal(Confirmed, account.Outcome);
        Assert.Contains("a/profile-a", account.Evidence);
        Assert.Contains("b/profile-b", account.Evidence);
        current.Status = "duplicate";
        current.DuplicateOf = "canonical";
        VisibilityAnalysis.Apply(run, plan);
        Assert.Contains(
            run.Visibility.Findings,
            r => r.Check == 3 && r.Outcome == Confirmed && r.Evidence.Contains("canonical")
        );
        plan.Profiles = [prior];
        VisibilityAnalysis.Apply(run, plan);
        Assert.Contains(
            run.Visibility.Findings,
            r => r.Check == 2 && r.Subject.StartsWith("a |") && r.Outcome == Missing
        );
        Assert.Contains(
            run.Visibility.Findings,
            r => r.Check == 6 && r.Subject.StartsWith("b |") && r.Outcome == Confirmed
        );
    }

    [Fact]
    public void Overnight_and_holiday_inputs_are_compared_in_the_store_time_zone()
    {
        var run = Run();
        var plan = Plan();
        plan.SearchAt = At.AddHours(-9);
        var p = Profile("a", plan.SearchAt.Value, 1);
        plan.Profiles = [p];
        plan.Stores[0].Hours.Weekly["Sunday"] = "22:00-02:00";
        plan.Stores[0].Hours.Special["2026-01-05"] = "closed";
        p.Hours.Special["2026-01-05"] = "closed";
        p.Hours.Weekly["Sunday"] = "closed";
        VisibilityAnalysis.Apply(run, plan);
        var result = Assert.Single(
            run.Visibility!.Findings,
            r => r.Check == 1 && r.Subject.StartsWith("a |")
        );
        Assert.Equal(Discrepancy, result.Outcome);
        Assert.Contains("roster open at time: yes", result.Evidence);
        Assert.Contains("profile open at time: no", result.Evidence);
    }

    [Fact]
    public void Browser_and_search_imports_use_the_crawled_page_identity()
    {
        var normalizer = new UrlNormalizer(new Uri(A), ["utm_campaign"]);
        Assert.Equal(A, BrowserProbe.Destination(A + "?utm_campaign=promo#details", normalizer));
        Assert.Equal(B, BrowserProbe.Destination(B + "#other", normalizer));
    }

    [Fact]
    public void Comparable_search_slices_and_actual_listings_preserve_distinct_evidence_after_reimport()
    {
        var run = Run();
        var plan = Plan();
        var day = new DateOnly(2025, 12, 10);
        var prior = new SearchSlice(A, "wash", "MOBILE", "usa", day, day, 7, 30, "export");
        var next = prior with
        {
            Start = day.AddDays(1),
            End = day.AddDays(1),
            Clicks = 2,
            Impressions = 20,
        };
        plan.Search =
        [
            prior,
            prior,
            next,
            next with
            {
                Page = B,
                Impressions = 500,
            },
            next with
            {
                Country = "can",
                Clicks = 999,
            },
        ];
        plan.Results = [new("wash", "mobile", "usa", At, "observed results", [A])];
        VisibilityAnalysis.Apply(run, plan);
        var r = run.Visibility!;
        var trend = Assert.Single(r.Findings, f => f.Check == 8);
        Assert.Contains("7 clicks / 30 impressions", trend.Evidence);
        Assert.Contains("2 / 20", trend.Evidence);
        Assert.Contains(
            r.Findings,
            f => f.Check == 10 && f.Source == "export" && f.Evidence.Contains(B)
        );
        Assert.Contains(
            r.Findings,
            f => f.Check == 10 && f.Source == "observed results" && !f.Evidence.Contains(B)
        );
        var import = new GscImport
        {
            VisibilitySlices = plan.Search.Select(s => s with { Page = s.Page + "?utm_campaign=promo" }).ToList(),
            Source = "api"
        };
        GscInsights.KeepCrawledHosts(import, new UrlNormalizer(new Uri(A), ["utm_campaign"]));
        Assert.Equal(A, import.VisibilitySlices[0].Page);
        VisibilityAnalysis.ApplyGsc(run, import);
        VisibilityAnalysis.ApplyGsc(run, import);
        Assert.Single(r.Findings, f => f.Check == 8 && f.Source == "GSC import: export");
        VisibilityAnalysis.ApplyGsc(run, new() { Source = "CSV" });
        Assert.DoesNotContain(r.Findings, f => f.Source == "GSC import: export");
        Assert.Contains(
            r.Findings,
            f => f.Check == 8 && f.Outcome == Missing && f.Source == "GSC import: CSV"
        );
        Assert.Contains(r.Findings, f => f.Source == "observed results");
    }

    [Fact]
    public void Owner_input_requires_explicit_times_and_normalized_crawl_targets()
    {
        var name = Path.GetTempFileName();
        var normalizer = new UrlNormalizer(new Uri(A));
        try
        {
            File.WriteAllText(
                name,
                """{"source":"fixture","observedAt":"2026-01-01T12:00:00","stores":[]}"""
            );
            Assert.Throws<System.Text.Json.JsonException>(() =>
                VisibilityInputs.Load(name, normalizer)
            );
            File.WriteAllText(
                name,
                """{"source":"fixture","observedAt":"2026-01-01T12:00:00Z","aliases":[{"url":"https://outside.example/","expectedUrl":"https://example.org/"}]}"""
            );
            Assert.Throws<InvalidDataException>(() => VisibilityInputs.Load(name, normalizer));
            File.WriteAllText(
                name,
                """{"source":"fixture","observedAt":"2026-01-01T12:00:00-05:00","stores":[{"storeId":"a","url":"https://example.org/stores/a"}]}"""
            );
            Assert.Equal(A, Assert.Single(VisibilityInputs.Load(name, normalizer).Stores).Url);
        }
        finally
        {
            File.Delete(name);
        }
    }

    [Theory]
    [InlineData("""{"literal":"winter sale","kind":"promotion"}""")]
    [InlineData("""{"literal":"winter sale","validThrough":"2025-12-31"}""")]
    public void Campaigns_require_declared_kind_and_expiry(string campaign)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(
                path,
                """{"source":"roster","observedAt":"2026-01-01T12:00:00Z","stores":[{"storeId":"a","url":"https://example.org/stores/a","campaigns":["""
                    + campaign
                    + """]}]}"""
            );
            Assert.Throws<InvalidDataException>(() =>
                VisibilityInputs.Load(path, new UrlNormalizer(new Uri(A)))
            );
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Explicit_third_party_review_subject_overrides_containing_business()
    {
        var run = Run();
        var plan = Plan();
        var store = plan.Stores[0];
        store.EntityId = A + "#owner";
        store.ControlsReviews = true;
        store.ExpectsStars = true;
        var doc = run.Pages[0].Document = new() { Rendered = new() };
        doc.Rendered!.Study.Add(new() { Kind = "schema.LocalBusiness", Subject = store.EntityId });
        doc.Rendered!.Study.Add(
            new()
            {
                Kind = "schema.Review",
                Subject = A + "#review",
                Values = new()
                {
                    ["parent"] = store.EntityId,
                    ["relation"] = "review",
                    ["itemReviewed"] = "#product",
                },
            }
        );
        VisibilityAnalysis.Apply(run, plan);
        Assert.Contains(
            run.Visibility!.Findings,
            f => f.Check == 13 && f.Subject == A && f.Outcome == Context
        );
        doc.Rendered.Study.Last().Values["itemReviewed"] = "#owner";
        VisibilityAnalysis.Apply(run, plan);
        Assert.Contains(
            run.Visibility.Findings,
            f => f.Check == 13 && f.Subject == A && f.Outcome == Discrepancy
        );
    }

    [Fact]
    public void Empty_run_reports_all_eighteen_with_provenance_without_asserting_any_penalty()
    {
        var run = Run();
        VisibilityAnalysis.ApplyGsc(run, new());
        Assert.Null(run.Visibility);
        VisibilityAnalysis.Apply(run, new());
        var findings = run.Visibility!.Findings;
        Assert.Equal(Enumerable.Range(1, 18), findings.Select(f => f.Check).Order());
        Assert.All(
            findings,
            f =>
            {
                Assert.StartsWith("https://", f.Citation);
                Assert.NotEmpty(f.Limit);
                Assert.Equal(f.Check is 15 or 16 ? Context : Missing, f.Outcome);
            }
        );
    }
}
