using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace PageRank_Crawler.Evidence;

internal static class MediaStreams
{
    internal static async Task<List<EvidenceRecord>> ProbeAsync(
        byte[] bytes,
        string url,
        CancellationToken token
    )
    {
        // Only self-contained containers; the demuxer receives bytes through stdin and cannot open files or network URLs.
        var psi = new ProcessStartInfo("ffprobe")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (
            var a in new[]
            {
                "-v",
                "error",
                "-protocol_whitelist",
                "pipe",
                "-format_whitelist",
                "mov,matroska,webm,mp3,wav,ogg",
                "-max_streams",
                "32",
                "-probesize",
                "2097152",
                "-analyzeduration",
                "1000000",
                "-show_entries",
                "stream=index,codec_type,duration,width,height,channels,bit_rate:format=duration",
                "-of",
                "json",
                "pipe:0",
            }
        )
            psi.ArgumentList.Add(a);
        using var process = new Process { StartInfo = psi };
        var records = new List<EvidenceRecord>();
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return records;
        }
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(token);
        bound.CancelAfter(TimeSpan.FromSeconds(5));
        using var registration = bound.Token.Register(() =>
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException) { }
        });
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(bound.Token);
            var errors = process.StandardError.ReadToEndAsync(bound.Token);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(bytes, bound.Token);
            }
            catch (IOException) { }
            finally
            {
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(bound.Token);
            await errors;
            var json = await output;
            if (process.ExitCode != 0)
                return records;
            using var data = JsonDocument.Parse(json);
            if (!data.RootElement.TryGetProperty("streams", out var streams))
                return records;
            var audioOnly =
                streams.EnumerateArray().Any(x => Get(x, "codec_type") == "audio")
                && !streams.EnumerateArray().Any(x => Get(x, "codec_type") == "video");
            foreach (var s in streams.EnumerateArray().Take(32))
            {
                var kind = Get(s, "codec_type");
                var r = EvidenceRecord.At("stream", url, "ffprobe stream " + Get(s, "index"));
                r.Put("audioOnly", audioOnly);
                r.Put("kind", kind);
                var duration = Number(Get(s, "duration"));
                if (kind == "video")
                {
                    r.Put("durationSec", duration);
                    r.Put("width", Get(s, "width"));
                    r.Put("height", Get(s, "height"));
                }
                if (kind == "audio")
                {
                    r.Put("channels", Get(s, "channels"));
                    r.Put("audioDurationSec", duration);
                    if (audioOnly && data.RootElement.TryGetProperty("format", out var f))
                        r.Put("estimatedAudioSec", Number(Get(f, "duration")));
                }
                records.Add(r);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return records;
        static string? Get(JsonElement e, string key) =>
            e.TryGetProperty(key, out var v) ? v.ToString() : null;
        static double? Number(string? s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && double.IsFinite(n)
            && n >= 0
                ? n
                : null;
    }
}
