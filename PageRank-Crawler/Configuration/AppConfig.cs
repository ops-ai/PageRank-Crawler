namespace PageRank_Crawler.Configuration;

public sealed class AppConfig
{
    public Neo4jConfig Neo4j { get; set; } = new();

    public CrawlConfig Crawl { get; set; } = new();

    public GscConfig Gsc { get; set; } = new();
}

public sealed class Neo4jConfig
{
    public bool Enabled { get; set; }

    public int? KeepCompleted { get; set; }

    public string Environment { get; set; } = "default";

    public string Uri { get; set; } = "bolt://localhost:7687";

    public string User { get; set; } = "neo4j";

    public string Password { get; set; } = "password";
}

public sealed class CrawlConfig
{
    public const string DefaultUserAgent =
        "Mozilla/5.0 (Linux; Android 6.0.1; Nexus 5X Build/MMB29P) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.6778.139 Mobile Safari/537.36 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)";

    // Optional second navigation for device comparisons. Each comparison uses a fresh isolated context.
    public bool CompareDesktopNavigation { get; set; }
    public bool CaptureRuntimeMessages { get; set; }
    public bool CaptureNodeCreationStacks { get; set; }

    public bool CaptureAssetMetadata { get; set; }
    public Imports.ImportFiles Imports { get; set; } = new();
    public string? AnalysisProfile { get; set; }
    public string? LocationMode { get; set; }
    public string? GeographyCache { get; set; }
    public string? NeighborhoodFile { get; set; }
    public string? VisibilityFile { get; set; }
    internal Visibility.VisibilityInputs Visibility { get; set; } = new();
    public string? OwnerLocationFile { get; set; }
    public bool RevalidateWithValidators { get; set; }
    public bool CaptureNetworkIdentity { get; set; }
    public string DesktopUserAgent { get; set; } =
        "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)";

    public string UserAgent { get; set; } = DefaultUserAgent;

    public int ViewportWidth { get; set; } = 412;

    public int ViewportHeight { get; set; } = 732;

    public int Concurrency { get; set; } = 4;

    public int MaxPages { get; set; } = 5000;

    public int MaxDepth { get; set; } = 8;

    public int MaxPerPattern { get; set; } = 100;

    public int NavigationTimeoutMs { get; set; } = 30000;

    public int ChromeRestartAfterPages { get; set; } = 2000;

    public int ChromeRestartAfterHungRenders { get; set; } = 3;

    public List<string> IncludePatterns { get; set; } = [];

    public List<string> ExcludePatterns { get; set; } = [];

    public List<string> IgnoredQueryParameters { get; set; } = [];

    public List<string> HostAliases { get; set; } = [];

    public bool TakeScreenshots { get; set; } = true;

    public string RunsDirectory { get; set; } = "runs";

    public string KeywordsFile { get; set; } = "keywords.txt";

    public int CrawlTrapThreshold { get; set; } = 25;

    public int MaxSitemapUrls { get; set; } = 20000;

    public List<StructuredDataExpectation> StructuredDataExpectations { get; set; } = [];
}

public sealed class StructuredDataExpectation
{
    public string UrlPattern { get; set; } = "";

    public List<string> RequiredTypes { get; set; } = [];
}

public sealed class GscConfig
{
    public string SiteUrl { get; set; } = "";

    public string CredentialsPath { get; set; } = "";

    public int InspectionLimit { get; set; } = 50;

    public int LookbackDays { get; set; } = 28;

    public int StrikingDistanceMinImpressions { get; set; } = 20;

    public int MissingKeywordMinImpressions { get; set; } = 20;

    public int LowImpressionThreshold { get; set; } = 10;
}
