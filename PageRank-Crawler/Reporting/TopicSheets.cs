using OfficeOpenXml;
using PageRank_Crawler.Analysis;
using PageRank_Crawler.Models;
using static PageRank_Crawler.Reporting.WorkbookNavigation;

namespace PageRank_Crawler.Reporting;

internal static class TopicSheets
{
    private const string Clusters = "Topic Clusters", Authority = "Topic Authority";
    private const int Header = 4;
    private static readonly (string Title, int Width)[] ClusterColumns =
    [
        ("Cluster", 15), ("Inferred topic", 41), ("Graph", 20), ("Members", 17), ("Pages", 15),
        ("Review", 49), ("Representative URL", 54), ("Label basis", 30), ("Cohesion", 17),
        ("Internal pairs", 16), ("Cross in", 15), ("Cross out", 15), ("Isolate", 14)
    ];
    private static readonly (string Title, int Width)[] MemberColumns =
    [
        ("Cluster", 15), ("Page URL", 52), ("Graph", 20), ("Overview", 17), ("Topic share", 17),
        ("Inferred topic", 37), ("Restart weight", 16), ("Inside in", 16), ("Inside out", 16),
        ("Cross in", 15), ("Cross out", 15), ("Strongest cross target", 51), ("Indexable", 17),
        ("Indexability reason", 25), ("Title", 48), ("H1", 48), ("Label targeted", 18)
    ];

    internal static void Write(ExcelPackage package, RunSnapshot snapshot, int limit)
    {
        var topics = TopicAnalysis.Build(snapshot);
        var scope = topics.Pages == 0 ? "No eligible pages. Check HTTP status, media type and indexability."
            : topics.Preview ? "Preview only. No eligible indexable HTML. Showing noindex pages with saved indexability unchanged."
            : "Indexable pages only. Check Page Stats for excluded URLs.";
        scope += " Local snapshot · HTTP 200 HTML (legacy missing MIME assumed HTML). ID is local. Compare URL overlap across runs.";
        var clusters = new Writer(package, Clusters, ClusterColumns, limit, scope,
            "Weighted Louvain on followed pairs (max weight, directions summed). Editorial = main content. Structural = all regions. Cohesion = 2 × internal weight / (2 × internal + crossing weight). Labels and pillar gaps are hypotheses.");
        var authority = new Writer(package, Authority, MemberColumns, limit, scope,
            "Within each cluster, directed weighted PageRank uses label evidence for restarts (50 steps, damping 0.85). First by share represents the cluster. Blank = no internal links. Scores do not measure Google rankings. Cross counts are observed pairs.");
        GoTo(package.Workbook.Worksheets["PageRank"].Cells["H1"], Clusters, "Topics");
        foreach (var cluster in topics.Clusters)
        {
            var overview = clusters.Add(cluster.Id, cluster.Label, cluster.Projection, null, cluster.Members.Count,
                cluster.Review, cluster.Representative, cluster.Basis, cluster.Cohesion, cluster.Internal,
                cluster.Inbound, cluster.Outbound, cluster.Isolate ? "Yes" : "No");
            var first = true;
            foreach (var page in cluster.Members)
            {
                var member = authority.Add(cluster.Id, page.Url, cluster.Projection, null, page.Share, cluster.Label,
                    page.Restart, page.Inbound, page.Outbound, page.CrossIn, page.CrossOut, page.CrossTarget,
                    page.Indexable ? "Yes" : "No", page.Reason, page.Title, page.H1, page.Targeted switch { true => "Yes", false => "No", _ => null });
                if (first) Link(overview, member.Worksheet.Name, cluster.Id, "View pages");
                Link(member, overview.Worksheet.Name, cluster.Id, "View topic");
                first = false;
            }
        }
        clusters.Finish();
        authority.Finish();
    }

    private sealed class Writer
    {
        private readonly ExcelPackage _package;
        private readonly string _name, _scope, _method;
        private readonly (string Title, int Width)[] _columns;
        private readonly int _limit;
        private int _part, _row;
        private ExcelWorksheet _sheet;

        public Writer(ExcelPackage package, string name, (string Title, int Width)[] columns, int limit, string scope, string method)
        {
            _package = package;
            _name = name;
            _columns = columns;
            _limit = limit;
            _scope = scope;
            _method = method;
            _sheet = Start();
        }

        private ExcelWorksheet Start()
        {
            _row = Header;
            var sheet = _package.Workbook.Worksheets.Add(Part(_name, _part));
            sheet.TabColor = Teal;
            sheet.Cells["A1:B1"].Merge = true;
            sheet.Cells["A1"].Value = _name;
            Heading(sheet.Cells["A1:B1"], Teal, 15);
            sheet.Row(1).Height = 32;
            GoTo(sheet.Cells["C1"], _name == Clusters ? Authority : Clusters, _name == Clusters ? Authority : Clusters);
            GoTo(sheet.Cells["D1"], Summary, "Contents");
            GoTo(sheet.Cells["F1"], "Link Detail", "Link Detail");
            GoTo(sheet.Cells["G1"], "PageRank", "PageRank");
            sheet.Cells["A2:G2"].Merge = sheet.Cells["A3:G3"].Merge = true;
            sheet.Cells["A2"].Value = _scope;
            sheet.Cells["A3"].Value = _method;
            sheet.Cells["A2:G3"].Style.WrapText = true;
            sheet.Row(2).Height = sheet.Row(3).Height = 50;
            for (var i = 0; i < _columns.Length; i++)
            {
                sheet.Column(i + 1).Width = _columns[i].Width;
                sheet.Cells[Header, i + 1].Value = _columns[i].Title;
            }
            sheet.Column(_name == Clusters ? 9 : 5).Style.Numberformat.Format = "0.00%";
            return sheet;
        }

        public ExcelRange Add(params object?[] values)
        {
            if (_row == Header + _limit)
            {
                Finish();
                GoTo(_sheet.Cells["E1"], Part(_name, ++_part), "Next sheet");
                _sheet = Start();
            }
            _sheet.Row(++_row).Height = 66;
            for (var i = 0; i < values.Length; i++) _sheet.Cells[_row, i + 1].Value = values[i];
            return _sheet.Cells[_row, 4];
        }

        public void Finish() => Table(_sheet, Header, _row, _columns.Length, 2);
    }
}
