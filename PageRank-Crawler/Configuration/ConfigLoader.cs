using Microsoft.Extensions.Configuration;

namespace PageRank_Crawler.Configuration;

public static class ConfigLoader
{
    public static AppConfig Load()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .AddJsonFile(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.local.json"), optional: true)
            .AddEnvironmentVariables("PAGERANK_")
            .Build();

        var config = new AppConfig();
        configuration.Bind(config);
        return config;
    }

    public static string ResolveExistingPath(string configured)
    {
        if (Path.IsPathRooted(configured) && File.Exists(configured))
            return configured;

        var fromBase = Path.Combine(AppContext.BaseDirectory, configured);
        if (File.Exists(fromBase))
            return fromBase;

        var fromCwd = Path.Combine(Directory.GetCurrentDirectory(), configured);
        if (File.Exists(fromCwd))
            return fromCwd;

        return fromBase;
    }
}
