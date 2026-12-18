using System.Text;
using PageRank_Crawler.Evidence;

namespace PageRank_Crawler.Tests;

public class PhaseTwoAssetMetadataTests
{
    [Fact]
    public void Reads_camera_and_rights_tags_from_their_respective_namespaces()
    {
        // TIFF IFD0 Make tag, one ASCII value stored at offset 26.
        byte[] tiff =
        [
            0x49,
            0x49,
            42,
            0,
            8,
            0,
            0,
            0,
            1,
            0,
            0x0f,
            1,
            2,
            0,
            8,
            0,
            0,
            0,
            26,
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            .. Encoding.ASCII.GetBytes("Fixture\0"),
        ];
        var xmp = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/"
              xmlns:xmpRights="http://ns.adobe.com/xap/1.0/rights/" photoshop:Credit="Studio One" xmpRights:WebStatement="https://example.org/terms"/>
            </rdf:RDF></x:xmpmeta>
            """;
        List<byte> jpeg = [0xff, 0xd8];
        App1([.. Encoding.ASCII.GetBytes("Exif\0\0"), .. tiff]);
        App1([
            .. Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0"),
            .. Encoding.UTF8.GetBytes(xmp),
        ]);
        jpeg.AddRange([0xff, 0xd9]);
        var r = EvidenceRecord.At("asset", "image.jpg", "fixture");
        var tags = MediaMetadata.Decode([.. jpeg], "image.jpg", r);
        Assert.Contains(
            tags,
            x =>
                x.Kind == "exif"
                && x.Values.GetValueOrDefault("cameraMaker") == "Fixture"
                && x.Source.Contains("Make")
        );
        Assert.Contains(
            tags,
            x => x.Kind == "iptc" && x.Values.GetValueOrDefault("creditLine") == "Studio One"
        );
        Assert.DoesNotContain(tags, x => x.Values.ContainsKey("licenseUrl"));
        void App1(byte[] data)
        {
            var length = data.Length + 2;
            jpeg.AddRange([0xff, 0xe1, (byte)(length >> 8), (byte)length, .. data]);
        }
    }

    [Fact]
    public void Complete_animated_gif_uses_control_delay_and_frame_count()
    {
        byte[] gif =
        [
            .. Encoding.ASCII.GetBytes("GIF89a"),
            1,
            0,
            1,
            0,
            0x80,
            0,
            0,
            0,
            0,
            0,
            255,
            255,
            255,
            .. Frame(4),
            .. Frame(6),
            0x3b,
        ];
        var r = EvidenceRecord.At("asset", "two.gif", "fixture");
        MediaMetadata.Decode(gif, "two.gif", r);
        Assert.Equal("true", r.Values["isMultiframe"]);
        Assert.Equal("100", r.Values["durationMs"]);
        static byte[] Frame(byte delay) =>
            [0x21, 0xf9, 4, 0, delay, 0, 0, 0, 0x2c, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 1, 0];
    }
}
