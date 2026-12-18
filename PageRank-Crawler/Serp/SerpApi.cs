using System.Text.Json;

namespace PageRank_Crawler.Serp;

internal static class SerpApi
{
    internal static async Task<Search> FirstPage(HttpClient api, string key, Search request, CancellationToken token)
    {
        try
        {
            var url = "https://serpapi.com/search.json?engine=google&device=mobile&gl=us&hl=en&start=0" +
                $"&q={Uri.EscapeDataString(request.Keyword)}&location={Uri.EscapeDataString(request.Location)}" +
                $"&api_key={Uri.EscapeDataString(key)}";
            using var response = await api.GetAsync(url, token);
            if (!response.IsSuccessStatusCode)
                return request with { Status = $"SerpApi HTTP {(int)response.StatusCode}" };

            // Never archive raw envelopes, echoed errors, request URLs or credentials.
            var body = await response.Content.ReadAsStringAsync(token);
            bool Echo(string? value) => value != null && (value.Contains(key, StringComparison.Ordinal) ||
                Uri.UnescapeDataString(value).Contains(key, StringComparison.Ordinal));
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            static string? Field(JsonElement node, string name) =>
                node.TryGetProperty(name, out var field) ? field.GetString() : null;

            if (root.TryGetProperty("error", out _) || !root.TryGetProperty("search_metadata", out var metadata) ||
                Field(metadata, "status") != "Success" || !root.TryGetProperty("organic_results", out var items) ||
                items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 50)
                return request with { Status = "Missing or unsuccessful organic response" };

            var results = new List<Organic>();
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("position", out var rank) || !rank.TryGetInt32(out var position) ||
                    position < 1 || results.Any(r => r.Position == position) || Field(item, "link") is not { Length: > 0 } link)
                    return request with { Status = "Malformed organic result" };
                results.Add(new(position, PublicWeb.Clean(link), Field(item, "title") ?? ""));
            }
            var search = request with
            {
                Status = "Success", Results = results.OrderBy(r => r.Position).ToArray(),
                ProcessedAt = Field(metadata, "processed_at"),
                ResolvedLocation = root.TryGetProperty("search_parameters", out var parameters)
                    ? Field(parameters, "location_used") : null
            };
            if (Echo(search.ProcessedAt) || Echo(search.ResolvedLocation) ||
                results.Any(r => Echo(r.Title) || Echo(r.Url)))
                return request with { Status = "Unsafe response" };
            return search;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }
        catch (Exception)
        {
            // Transport errors can include api_key in the message or inner exception.
            return request with { Status = "SerpApi request or parsing failed" };
        }
    }
}
