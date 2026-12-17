using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

internal static class ReportFixtures
{
    public const string Site = "https://example.test";
    public static RunSnapshot Run() => new()
    {
        Host = "example.test",
        StartUrl = Site + "/",
        CrawledAt = DateTimeOffset.Parse("2026-01-02T12:34:56Z")
    };

    public static RunSnapshot Login()
    {
        var run = Run();
        foreach (var path in new[] { "/login", "/Login", "/login/", "/login?next=A", "/login?next=a", "/login?next=%2Fa" })
        {
            var url = Site + path;
            run.Pages.Add(new() { Url = url, Title = "Login", H1 = "Login", Indexable = true, StatusCode = 200 });
            run.Issues.Add(new() { Code = "duplicate-title", Url = url });
            run.Issues.Add(new() { Code = "duplicate-h1", Url = url });
        }
        return run;
    }
}
