using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Tests;

public class KeywordMatchingTests
{
    [Fact]
    public void Small_words_and_punctuation_between_the_words_do_not_stop_a_match()
    {
        Assert.Contains("book shop dublin oh", Found("Book Shop in Dublin, OH", "book shop dublin oh"));
    }

    [Fact]
    public void Small_words_in_the_keyword_are_not_required_on_the_page()
    {
        Assert.Contains("book shop in dublin", Found("Dublin Book Shop", "book shop in dublin"));
    }

    [Fact]
    public void Word_order_does_not_matter()
    {
        Assert.Contains("book shop dublin", Found("Dublin Corner Book Shop", "book shop dublin"));
    }

    [Fact]
    public void Every_word_of_the_keyword_is_required()
    {
        Assert.Empty(Found("Dublin Book Shop", "used book shop dublin"));
    }

    [Fact]
    public void A_word_repeated_in_the_keyword_must_be_repeated_on_the_page()
    {
        Assert.Empty(Found("Red Book Shop", "red red"));
        Assert.Contains("red red", Found("Red Red Corner Book Shop", "red red"));
    }

    [Theory]
    [InlineData("Book Shop", "book shops")]
    [InlineData("Book Shops", "book shop")]
    [InlineData("Annual Memberships", "annual membership")]
    [InlineData("Red Tool Boxes", "red tool box")]
    public void Singular_and_plural_count_as_the_same_word(string text, string keyword)
    {
        Assert.Contains(keyword, Found(text, keyword));
    }

    [Theory]
    [InlineData("Glass Book Shop", "glass", "Glass", "Glas")]
    [InlineData("Campus Book Shop", "campus", "Campus", "Campu")]
    public void Words_that_only_end_in_s_are_left_whole(string text, string keyword, string whole, string trimmed)
    {
        Assert.Contains(keyword, Found(text, keyword));
        Assert.Empty(Found(text.Replace(whole, trimmed), keyword));
    }

    [Fact]
    public void A_keyword_written_as_one_word_matches_the_two_words_on_the_page()
    {
        Assert.Contains("bookshop near me", Found("Find a book shop near me", "bookshop near me"));
    }

    [Theory]
    [InlineData("Book Shop - Dublin, OH", "book shop dublin ohio")]
    [InlineData("Book Shop in Dublin, Ohio", "book shop dublin oh")]
    [InlineData("Book Shop - Elizabeth City, NC", "book shop elizabeth city north carolina")]
    [InlineData("Book Shop in Richmond, Indiana", "book shop richmond in")]
    public void A_state_name_and_its_code_count_as_the_same_word(string text, string keyword)
    {
        Assert.Contains(keyword, Found(text, keyword));
    }

    [Fact]
    public void West_Virginia_is_not_Virginia()
    {
        Assert.Empty(Found("Book Shop in Charleston, West Virginia", "book shop charleston va"));
    }

    [Fact]
    public void Near_me_does_not_match_a_page_about_Maine()
    {
        Assert.Empty(Found("Book Shop near Portland, Maine", "book shop near me"));
    }

    [Fact]
    public void A_small_word_at_the_end_of_a_keyword_is_kept_because_it_is_usually_a_state()
    {
        Assert.Empty(Found("Book Shop Richmond, VA", "book shop richmond in"));
        Assert.Contains("book shop richmond in", Found("Book Shop Richmond, IN", "book shop richmond in"));
    }

    [Fact]
    public void Whole_words_only()
    {
        Assert.Empty(Found("Bookmark catalog", "book"));
    }

    [Fact]
    public void Body_text_counts_each_place_where_the_words_are_close_together()
    {
        var filler = string.Join(' ', Enumerable.Repeat("filler", 30));
        var text = $"Visit our book shop in downtown Dublin today. {filler} Dublin is a city. {filler} The Dublin book shop is open.";

        Assert.Equal(2, new KeywordMatcher(["book shop dublin"]).Count(text)["book shop dublin"]);
    }

    [Fact]
    public void Body_text_does_not_count_words_that_are_far_apart()
    {
        var filler = string.Join(' ', Enumerable.Repeat("filler", 30));

        Assert.Empty(new KeywordMatcher(["book shop dublin"]).Count($"Our book shop is open. {filler} Dublin is a city."));
    }

    [Fact]
    public void Words_in_two_different_headings_do_not_add_up_to_a_keyword()
    {
        var page = new PageSnapshot { Url = "https://example.com/a", StatusCode = 200, Headings = ["Book Shop", "Dublin"] };
        var together = new PageSnapshot { Url = "https://example.com/b", StatusCode = 200, Headings = ["Hours", "Dublin Book Shop"] };

        var hits = KeywordAnalyzer.Analyze([page, together], [], ["book shop dublin"]);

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
            Title = "Red Red Corner Book Shop - Dublin, OH | Find a book shop near me"
        };

        var hits = KeywordAnalyzer.Analyze([page], [], ["red red book shop dublin ohio", "book shop columbus"]);

        Assert.Equal(1, hits.Single().TitleHits);
        Assert.Equal("red red book shop dublin ohio", hits.Single().Keyword);
    }

    private static IReadOnlyCollection<string> Found(string text, string keyword)
        => new KeywordMatcher([keyword]).Find(text);
}
