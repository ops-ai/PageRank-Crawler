using System.Text.Json.Nodes;
using PageRank_Crawler.Evidence;
using PageRank_Crawler.Models;
using PageRank_Crawler.Visibility;

namespace PageRank_Crawler.Tests;

public class ColumbusVisibilityTests
{
    private const string Url = "https://example.org/stores/oak/";
    private static readonly DateTimeOffset Monday = new(2026, 12, 14, 16, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("single", true)]
    [InlineData("closed with seconds", true)]
    [InlineData("flat address", true)]
    [InlineData("two branches", false)]
    [InlineData("unresolved sibling", false)]
    [InlineData("plain text sibling", false)]
    [InlineData("service availability", false)]
    [InlineData("dated holiday schedule", true)]
    [InlineData("phone only", true)]
    [InlineData("linked address", false)]
    [InlineData("unrelated reviewed business", false)]
    [InlineData("name and address", true)]
    [InlineData("other location", false)]
    [InlineData("wrong phone", false)]
    [InlineData("wrong business", false)]
    [InlineData("ambiguous", false)]
    [InlineData("different url", false)]
    [InlineData("explicit foreign id", false)]
    [InlineData("explicit owner", false)]
    public void Anonymous_hours_require_one_corroborated_business(string scenario, bool found)
    {
        var store = new StoreInput
        {
            StoreId = "oak",
            ProfileId = "profile-oak",
            Url = Url,
            Name = "Oak Wash",
            Address = "10 Oak St",
            TimeZone = "UTC",
        };
        if (scenario == "explicit owner")
            store.EntityId = Url + "#owner";
        var profile = new ProfileInput
        {
            StoreId = store.StoreId,
            ProfileId = "profile-oak",
            At = Monday,
            Source = "profile export",
            Phone = "(614) 555-0100",
        };
        var node = JsonNode
            .Parse(
                """{"@type":"LocalBusiness","name":"Oak Wash","telephone":"6145550100","address":{"@type":"PostalAddress","streetAddress":"10 Oak St"},"openingHoursSpecification":{"@type":"OpeningHoursSpecification","dayOfWeek":"Monday","opens":"07:00:00","closes":"20:00:00"}}"""
            )!
            .AsObject();
        switch (scenario)
        {
            case "closed with seconds":
                node["openingHoursSpecification"]!["opens"] = "00:00:00";
                node["openingHoursSpecification"]!["closes"] = "00:00:00";
                break;
            case "two branches":
            case "unresolved sibling":
            case "plain text sibling":
                JsonNode? sibling = scenario switch
                {
                    "two branches" => JsonNode.Parse(
                        """{"@type":"PostalAddress","streetAddress":"22 Pine St"}"""
                    ),
                    "unresolved sibling" => JsonNode.Parse("""{"@id":"#otherBranch"}"""),
                    _ => JsonValue.Create("22 Pine St"),
                };
                node["address"] = new JsonArray(node["address"]!.DeepClone(), sibling);
                break;
            case "service availability":
                node["hoursAvailable"] = node["openingHoursSpecification"]!.DeepClone();
                node.Remove("openingHoursSpecification");
                break;
            case "dated holiday schedule":
                node["specialOpeningHoursSpecification"] = JsonNode.Parse(
                    """{"@type":"OpeningHoursSpecification","validFrom":"2026-12-14","validThrough":"2026-12-14","opens":"09:00","closes":"15:00"}"""
                );
                break;
            case "flat address":
                node["address"] = "10 Oak St";
                break;
            case "phone only":
                store.Name = null;
                node["telephone"] = "+1 614-555-0100";
                break;
            case "linked address":
                node["address"] = new JsonObject
                {
                    ["@id"] = "https://example.org/unresolved-address",
                };
                break;
            case "unrelated reviewed business":
                node = new JsonObject { ["@type"] = "Review", ["itemReviewed"] = node };
                break;
            case "other location":
                node["address"]!["streetAddress"] = "110 Oak St";
                break;
            case "wrong phone":
                node["telephone"] = "6145550199";
                break;
            case "wrong business":
                node["name"] = "Oak Bakery";
                break;
            case "name and address":
                node.Remove("telephone");
                break;
            case "different url":
                node["url"] = "https://example.org/elsewhere";
                break;
            case "explicit foreign id":
                node["@id"] = "urn:business:another";
                break;
        }
        var doc = new DocumentEvidence();
        var scripts =
            scenario == "ambiguous"
                ? new[] { node.ToJsonString(), node.ToJsonString() }
                : new[] { node.ToJsonString() };
        PublisherMarkup.ReadScripts(scripts, new Uri(Url), "rendered JSON-LD", doc.Study);
        var run = Snapshot(doc);
        VisibilityAnalysis.Apply(run, new() { Stores = [store], Profiles = [profile] });
        var finding = Assert.Single(run.Visibility!.Findings, r => r.Check == 1);
        Assert.Contains(
            scenario == "dated holiday schedule" ? "rendered page 09:00-15:00"
                : scenario == "closed with seconds" ? "rendered page closed"
                : found ? "rendered page 07:00-20:00"
                : "rendered page unknown",
            finding.Evidence
        );
        Assert.Equal("missing input", finding.Outcome); // No independent roster schedule.
    }

    [Theory]
    [InlineData(
        "https://player.vimeo.com/video/1178582471?background=1&autoplay=1",
        "Vimeo background"
    )]
    [InlineData("https://player.vimeo.com/video/1178582471?autoplay=1", "Vimeo")]
    [InlineData("https://www.youtube-nocookie.com/embed/dQw4w9WgXcQ", "YouTube")]
    [InlineData("https://player.vimeo.com.example.org/video/12?background=1", null)]
    [InlineData("https://player.vimeo.com/help?background=1", null)]
    [InlineData("https://example.org/map?background=1", null)]
    public void Rendered_player_iframes_are_incidental_without_a_watch_page_goal(
        string src,
        string? evidence
    )
    {
        var run = Snapshot(new() { Embedded = [new("iframe", src)] });
        VisibilityAnalysis.Apply(run, new());
        var finding = Assert.Single(run.Visibility!.Findings, r => r.Check == 14);
        Assert.Equal(evidence == null ? "missing input" : "inapplicable", finding.Outcome);
        if (evidence != null)
        {
            Assert.Equal(Url, finding.Subject);
            Assert.Contains(evidence, finding.Evidence);
            Assert.DoesNotContain("autoplay=", finding.Evidence);
        }
    }

    private static RunSnapshot Snapshot(DocumentEvidence rendered) =>
        new()
        {
            Host = "example.org",
            CrawledAt = Monday,
            Pages =
            [
                new()
                {
                    Url = Url,
                    Document = new() { Rendered = rendered },
                },
            ],
        };
}
