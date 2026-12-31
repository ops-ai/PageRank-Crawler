using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PageRank_Crawler.Models;

namespace PageRank_Crawler.Crawling;

public static class PageSpillStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string PagesDirectory(string runDirectory)
        => Path.Combine(runDirectory, "pages");

    public static string FileName(string url)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        return hash.ToLowerInvariant() + ".json";
    }

    public static string PathFor(string runDirectory, string url)
        => Path.Combine(PagesDirectory(runDirectory), FileName(url));

    public static void Write(string runDirectory, PageSnapshot page)
    {
        Directory.CreateDirectory(PagesDirectory(runDirectory));
        WriteJson(PathFor(runDirectory, page.Url), page);
    }

    public static void Write(string runDirectory, SnapshotPage page)
    {
        Directory.CreateDirectory(PagesDirectory(runDirectory));
        WriteJson(PathFor(runDirectory, page.Url), page);
    }

    public static PageSnapshot? TryLoadPage(string runDirectory, string url)
    {
        var path = PathFor(runDirectory, url);
        if (!File.Exists(path))
            return null;

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<PageSnapshot>(stream, JsonOptions);
    }

    public static SnapshotPage? TryLoadSnapshotPage(string runDirectory, string url)
    {
        var path = PathFor(runDirectory, url);
        if (!File.Exists(path))
            return null;

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<SnapshotPage>(stream, JsonOptions);
    }

    public static IReadOnlyList<PageSnapshot> Reload(CrawlResult crawl)
    {
        if (string.IsNullOrWhiteSpace(crawl.RunDirectory)
            || !Directory.Exists(PagesDirectory(crawl.RunDirectory)))
            return crawl.Pages;

        return crawl.Pages
            .Select(page => TryLoadPage(crawl.RunDirectory, page.Url) ?? page)
            .ToList();
    }

    public static PageSnapshot Compact(PageSnapshot source)
    {
        return new PageSnapshot
        {
            Url = source.Url,
            FinalUrl = source.FinalUrl,
            StatusCode = source.StatusCode,
            Depth = source.Depth,
            InSitemap = source.InSitemap,
            RobotsAllowed = source.RobotsAllowed,
            Title = source.Title,
            RawTitle = source.RawTitle,
            TitleDiffers = source.TitleDiffers,
            MetaDescription = source.MetaDescription,
            H1 = source.H1,
            Headings = [.. source.Headings],
            Canonical = source.Canonical,
            RawCanonical = source.RawCanonical,
            CanonicalDiffers = source.CanonicalDiffers,
            MetaRobots = source.MetaRobots,
            RawMetaRobots = source.RawMetaRobots,
            MetaRobotsDiffers = source.MetaRobotsDiffers,
            XRobotsTag = source.XRobotsTag,
            WordCount = source.WordCount,
            RawWordCount = source.RawWordCount,
            LinkExtractionLimitReached = source.LinkExtractionLimitReached,
            RenderedOnlyLinks = source.RenderedOnlyLinks,
            RenderedOnlyLinkSample = source.RenderedOnlyLinkSample,
            JsonLdTypes = [.. source.JsonLdTypes],
            VisibleText = source.VisibleText,
            ImgAlts = [.. source.ImgAlts],
            Redirects = [.. source.Redirects],
            Links = [.. source.Links],
            LayoutDuration = source.LayoutDuration,
            ScriptDuration = source.ScriptDuration,
            TaskDuration = source.TaskDuration,
            JsHeapUsedSize = source.JsHeapUsedSize,
            JsHeapTotalSize = source.JsHeapTotalSize,
            Nodes = source.Nodes,
            JsEventListeners = source.JsEventListeners,
            Error = source.Error
        };
    }

    private static void WriteJson<T>(string path, T value)
    {
        var suffix = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(suffix))
                JsonSerializer.Serialize(stream, value, JsonOptions);
            File.Move(suffix, path, true);
        }
        finally
        {
            if (File.Exists(suffix))
                File.Delete(suffix);
        }
    }
}
