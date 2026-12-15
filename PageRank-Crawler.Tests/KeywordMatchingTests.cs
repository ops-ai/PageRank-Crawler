using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public class KeywordMatchingTests
{
    [Fact]
    public void Small_words_and_punctuation_between_the_words_do_not_stop_a_match()
    {
        Assert.Contains("car wash dublin oh", Found("Car Wash in Dublin, OH", "car wash dublin oh"));
    }

    [Fact]
    public void Small_words_in_the_keyword_are_not_required_on_the_page()
    {
        Assert.Contains("car wash in dublin", Found("Dublin Car Wash", "car wash in dublin"));
    }

    [Fact]
    public void Word_order_does_not_matter()
    {
        Assert.Contains("car wash dublin", Found("Dublin Express Car Wash", "car wash dublin"));
    }

    [Fact]
    public void Every_word_of_the_keyword_is_required()
    {
        Assert.Empty(Found("Dublin Car Wash", "touchless car wash dublin"));
    }

    [Fact]
    public void A_word_repeated_in_the_keyword_must_be_repeated_on_the_page()
    {
        Assert.Empty(Found("Moo Car Wash", "moo moo"));
        Assert.Contains("moo moo", Found("Moo Moo Express Car Wash", "moo moo"));
    }

    [Theory]
    [InlineData("Car Wash", "car washes")]
    [InlineData("Car Washes", "car wash")]
    [InlineData("Unlimited Memberships", "unlimited membership")]
    [InlineData("Flying Ace Express Car Wash", "flying aces car wash")]
    public void Singular_and_plural_count_as_the_same_word(string text, string keyword)
    {
        Assert.Contains(keyword, Found(text, keyword));
    }

    [Theory]
    [InlineData("Express Car Wash", "express")]
    [InlineData("Columbus Car Wash", "columbus")]
    public void Words_that_only_end_in_s_are_left_whole(string text, string keyword)
    {
        Assert.Contains(keyword, Found(text, keyword));
        Assert.Empty(Found(text.Replace("Express", "Expres").Replace("Columbus", "Columbu"), keyword));
    }

    [Fact]
    public void A_keyword_written_as_one_word_matches_the_two_words_on_the_page()
    {
        Assert.Contains("carwash near me", Found("Find a car wash near me", "carwash near me"));
    }

    [Theory]
    [InlineData("Car Wash - Dublin, OH", "car wash dublin ohio")]
    [InlineData("Car Wash in Dublin, Ohio", "car wash dublin oh")]
    [InlineData("Car Wash - Elizabeth City, NC", "car wash elizabeth city north carolina")]
    [InlineData("Car Wash in Richmond, Indiana", "car wash richmond in")]
    public void A_state_name_and_its_code_count_as_the_same_word(string text, string keyword)
    {
        Assert.Contains(keyword, Found(text, keyword));
    }

    [Fact]
    public void West_Virginia_is_not_Virginia()
    {
        Assert.Empty(Found("Car Wash in Charleston, West Virginia", "car wash charleston va"));
    }

    [Fact]
    public void Near_me_does_not_match_a_page_about_Maine()
    {
        Assert.Empty(Found("Car Wash near Portland, Maine", "car wash near me"));
    }

    [Fact]
    public void A_small_word_at_the_end_of_a_keyword_is_kept_because_it_is_usually_a_state()
    {
        Assert.Empty(Found("Car Wash Richmond, VA", "car wash richmond in"));
        Assert.Contains("car wash richmond in", Found("Car Wash Richmond, IN", "car wash richmond in"));
    }

    [Fact]
    public void Whole_words_only()
    {
        Assert.Empty(Found("Carpet cleaning", "car"));
    }

    [Fact]
    public void Body_text_counts_each_place_where_the_words_are_close_together()
    {
        var filler = string.Join(' ', Enumerable.Repeat("filler", 30));
        var text = $"Visit our car wash in downtown Dublin today. {filler} Dublin is a city. {filler} The Dublin car wash is open.";

        Assert.Equal(2, new KeywordMatcher(["car wash dublin"]).Count(text)["car wash dublin"]);
    }

    [Fact]
    public void Body_text_does_not_count_words_that_are_far_apart()
    {
        var filler = string.Join(' ', Enumerable.Repeat("filler", 30));

        Assert.Empty(new KeywordMatcher(["car wash dublin"]).Count($"Our car wash is open. {filler} Dublin is a city."));
    }

    [Fact]
    public void Words_in_two_different_headings_do_not_add_up_to_a_keyword()
    {
        var page = new PageSnapshot { Url = "https://example.com/a", StatusCode = 200, Headings = ["Car Wash", "Dublin"] };
        var together = new PageSnapshot { Url = "https://example.com/b", StatusCode = 200, Headings = ["Hours", "Dublin Car Wash"] };

        var hits = KeywordAnalyzer.Analyze([page, together], [], ["car wash dublin"]);

        Assert.DoesNotContain(hits, hit => hit.Url.EndsWith("/a"));
        Assert.Equal(1, hits.Single(hit => hit.Url.EndsWith("/b")).HeadingHits);
    }

    [Fact]
    public void A_title_with_extra_words_between_still_targets_the_keyword()
    {
        var page = new PageSnapshot
        {
            Url = "https://example.com/locations/dublin",
            StatusCode = 200,
            Title = "Moo Moo Express Car Wash - Dublin, OH | Find a car wash near me"
        };

        var hits = KeywordAnalyzer.Analyze([page], [], ["moo moo car wash dublin ohio", "car wash columbus"]);

        Assert.Equal(1, hits.Single().TitleHits);
        Assert.Equal("moo moo car wash dublin ohio", hits.Single().Keyword);
    }

    private static IReadOnlyCollection<string> Found(string text, string keyword)
        => new KeywordMatcher([keyword]).Find(text);
}
