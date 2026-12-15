using PageRank_Crawler.Reporting;

namespace PageRank_Crawler.Tests;

public class RunSnapshotStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pagerank-runs-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Latest_across_hosts_follows_the_run_time_not_the_host_name()
    {
        Write("z.example", "20200101-000000");
        Write("a.example", "20260101-000000");

        var latest = RunSnapshotStore.Latest(_directory, null);

        Assert.Contains($"{Path.DirectorySeparatorChar}a.example{Path.DirectorySeparatorChar}", latest);
    }

    private void Write(string host, string stamp)
    {
        var directory = Path.Combine(_directory, host, stamp);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "snapshot.json"), "{}");
    }
}
