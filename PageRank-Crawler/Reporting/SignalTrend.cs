namespace PageRank_Crawler.Reporting;

// Direction describes the reach of a finding, never the magnitude of a metric or a ranking change.
internal static class SignalTrend
{
    internal static string Describe(HistoryRow? row) => row switch
    {
        null or { Status: "Unverified" } => "Unknown",
        { Unverified.Count: > 0 } => "Partial",
        { Status: "Baseline" } => "Baseline",
        { NetChange: null } => "Partial",
        { Status: "New" or "Regression" or "Resolved" } => row.Status,
        { Status: "Persistent", NetChange: < 0 } => "Improving",
        { Status: "Persistent", NetChange: > 0 } => "Worsening",
        { Status: "Persistent", ObservedPages: 0 } => "Unknown",
        { Status: "Persistent", PageMixChanged: true } => "Changed mix",
        { Status: "Persistent" } => "Unchanged",
        _ => "Unknown"
    };
}
