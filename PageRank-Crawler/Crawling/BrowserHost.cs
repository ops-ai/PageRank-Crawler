using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PageRank_Crawler.Configuration;
using PuppeteerSharp;

namespace PageRank_Crawler.Crawling;

internal sealed class BrowserHost : IAsyncDisposable
{
    private readonly CrawlConfig _config;
    private readonly ILogger _logger;
    private readonly string? _userDataDir;
    private readonly Uri? _accessOrigin;
    private readonly bool _ownsBrowser;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(15);
    private IBrowser? _browser;
    private int _inFlight;
    private int _rendersSinceLaunch;
    private int _hungStreak;
    private int _generation;
    private bool _recycleRequested;
    private bool _disposed;
    private TaskCompletionSource _idle = NewIdle();

    private BrowserHost(
        CrawlConfig config,
        ILogger logger,
        IBrowser browser,
        bool ownsBrowser,
        string? userDataDir,
        Uri? accessOrigin)
    {
        _config = config;
        _logger = logger;
        _browser = browser;
        _ownsBrowser = ownsBrowser;
        _userDataDir = userDataDir;
        _accessOrigin = accessOrigin;
        _generation = 1;
    }

    internal int Generation => _generation;

    internal static async Task<BrowserHost> StartAsync(
        CrawlConfig config,
        ILogger logger,
        string? userDataDir,
        Uri? accessOrigin,
        CancellationToken cancellationToken)
    {
        var browser = await LaunchAsync(config, userDataDir).ConfigureAwait(false);
        var host = new BrowserHost(config, logger, browser, ownsBrowser: true, userDataDir, accessOrigin);
        try
        {
            if (accessOrigin != null)
                await ProtectedBrowserProfile.VerifyAsync(browser, accessOrigin).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return host;
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static BrowserHost Attach(IBrowser browser, CrawlConfig config, ILogger logger)
        => new(config, logger, browser, ownsBrowser: false, userDataDir: null, accessOrigin: null);

    internal async Task<BrowserLease> AcquireAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            Task? waitForIdle = null;
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (NeedsRestartUnlocked())
                {
                    if (_inFlight > 0)
                    {
                        waitForIdle = _idle.Task;
                    }
                    else
                    {
                        await RestartUnlockedAsync().ConfigureAwait(false);
                    }
                }

                if (waitForIdle == null)
                {
                    var browser = _browser ?? throw new InvalidOperationException("Chrome is not running.");
                    _inFlight++;
                    return new BrowserLease(this, browser);
                }
            }
            finally
            {
                _gate.Release();
            }

            await waitForIdle.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    internal async Task ReleaseAsync(string? error)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_inFlight > 0)
                _inFlight--;
            _rendersSinceLaunch++;
            if (ChromeRecycle.IsHungFailure(error) || _browser == null || _browser.IsClosed)
                _hungStreak++;
            else
                _hungStreak = 0;

            if (ChromeRecycle.ShouldRestart(
                    _rendersSinceLaunch,
                    _hungStreak,
                    _config.ChromeRestartAfterPages,
                    _config.ChromeRestartAfterHungRenders))
                _recycleRequested = true;

            if (_inFlight == 0)
            {
                _idle.TrySetResult();
                _idle = NewIdle();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
                return;
            _disposed = true;
            _idle.TrySetResult();
            await CloseBrowserUnlockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool NeedsRestartUnlocked()
        => _ownsBrowser && (_recycleRequested || _browser == null || _browser.IsClosed);

    private async Task RestartUnlockedAsync()
    {
        _logger.LogInformation(
            "Restarting Chrome after {Renders} renders and {Hung} hung failures",
            _rendersSinceLaunch,
            _hungStreak);
        await CloseBrowserUnlockedAsync().ConfigureAwait(false);
        var replacement = await LaunchAsync(_config, _userDataDir).ConfigureAwait(false);
        try
        {
            if (_accessOrigin != null)
                await ProtectedBrowserProfile.VerifyAsync(replacement, _accessOrigin).ConfigureAwait(false);
        }
        catch
        {
            _browser = replacement;
            await CloseBrowserUnlockedAsync().ConfigureAwait(false);
            throw;
        }

        _browser = replacement;
        _rendersSinceLaunch = 0;
        _hungStreak = 0;
        _recycleRequested = false;
        _generation++;
        _logger.LogInformation("Chrome restarted");
    }

    private async Task CloseBrowserUnlockedAsync()
    {
        var browser = _browser;
        _browser = null;
        if (browser == null || !_ownsBrowser)
            return;

        try
        {
            var close = browser.CloseAsync();
            var finished = await Task.WhenAny(close, Task.Delay(CloseTimeout)).ConfigureAwait(false);
            if (finished != close)
            {
                _logger.LogWarning(
                    "Chrome close timed out after {TimeoutSeconds}s; killing the process",
                    CloseTimeout.TotalSeconds);
                KillBrowserProcess(browser);
            }
            else
            {
                await close.ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not close Chrome cleanly");
            KillBrowserProcess(browser);
        }

        browser.Dispose();
    }

    private void KillBrowserProcess(IBrowser browser)
    {
        try
        {
            var process = browser.Process;
            if (process is { HasExited: false })
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not kill the Chrome process");
        }
    }

    private static Task<IBrowser> LaunchAsync(CrawlConfig config, string? userDataDir)
        => Puppeteer.LaunchAsync(new LaunchOptions
        {
            Headless = true,
            UserDataDir = userDataDir,
            ExecutablePath = ChromeLocator.Find(),
            Browser = SupportedBrowser.Chrome,
            Args = LaunchArgs(),
            DefaultViewport = new ViewPortOptions
            {
                Width = config.ViewportWidth,
                Height = config.ViewportHeight,
                IsMobile = true,
                HasTouch = true
            }
        });

    private static string[] LaunchArgs()
    {
        if (File.Exists("/.dockerenv")
            || string.Equals(Environment.GetEnvironmentVariable("PAGERANK_CHROME_NO_SANDBOX"), "true", StringComparison.OrdinalIgnoreCase))
            return ["--disable-dev-shm-usage", "--no-first-run", "--no-default-browser-check", "--no-sandbox", "--disable-gpu"];

        return ["--disable-dev-shm-usage", "--no-first-run", "--no-default-browser-check"];
    }

    private static TaskCompletionSource NewIdle()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class BrowserLease : IAsyncDisposable
{
    private readonly BrowserHost _host;
    private int _released;

    internal BrowserLease(BrowserHost host, IBrowser browser)
    {
        _host = host;
        Browser = browser;
    }

    internal IBrowser Browser { get; }

    internal string? Error { get; set; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _released, 1) == 1)
            return;
        await _host.ReleaseAsync(Error).ConfigureAwait(false);
    }
}
