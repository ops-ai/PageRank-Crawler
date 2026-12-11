namespace PageRank_Crawler.Crawling;

public static class ChromeLocator
{
    public static string Find()
    {
        var configured = Environment.GetEnvironmentVariable("CHROME_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;

        if (OperatingSystem.IsWindows())
        {
            const string windows = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            if (File.Exists(windows))
                return windows;
        }

        if (OperatingSystem.IsMacOS())
        {
            const string mac = "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome";
            if (File.Exists(mac))
                return mac;
        }

        if (OperatingSystem.IsLinux())
        {
            foreach (var path in new[] { "/usr/bin/google-chrome", "/usr/bin/google-chrome-stable", "/usr/bin/chromium", "/usr/bin/chromium-browser" })
            {
                if (File.Exists(path))
                    return path;
            }
        }

        throw new FileNotFoundException("Google Chrome was not found. Install Chrome or set CHROME_PATH.");
    }
}
