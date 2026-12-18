using System.Globalization;
using System.Text.RegularExpressions;
using MetadataExtractor;
using MetadataExtractor.Formats.Xmp;

namespace PageRank_Crawler.Evidence;

internal static class MediaMetadata
{
    // Different camera families use different maker-note names. Keep the actual directory/tag in Source.
    private static readonly Dictionary<string, string> Exif = Aliases(
        """
        aperture=FNumber|Aperture Value author=Artist author2=Windows XP Author brightness=Brightness Value cameraMaker=Make cameraModel=Model
        captureTime=Date/Time Original|DateTimeOriginal colorSpace=Color Space continousDriveMode=Continuous Drive Mode|Drive Mode
        copyright=Copyright description=Image Description digitalZoomRatio=Digital Zoom Ratio exposureBias=Exposure Bias Value
        exposureProgram=Exposure Program exposureTime=Exposure Time flashUsed=Flash focalLength=Focal Length
        focalLength35mm=Focal Length 35|35mm Film Equiv Focal Length|Focal Length 35mm Equiv focalPlaneResUnit=Focal Plane Resolution Unit
        focalPlaneXres=Focal Plane X Resolution focalPlaneYres=Focal Plane Y Resolution focusMode=Focus Mode
        imageHeight=Exif Image Height|Image Height imageWidth=Exif Image Width|Image Width iso=ISO Speed Ratings|ISO Equivalent|ISO Speed
        keywords=Windows XP Keywords lensId=Lens ID lensMaker=Lens Make lightSource=Light Source
        longFocal=Long Focal Length maxApertureAtLongFocal=Max Aperture At Max Focal|Maximum Aperture at Maximum Focal Length maxApertureAtShortFocal=Max Aperture At Min Focal|Maximum Aperture at Minimum Focal Length
        meteringMode=Metering Mode modificationTime=Date/Time|ModifyDate orientation=Orientation shortFocal=Short Focal Length
        software=Software subject=Windows XP Subject subjectDistance=Subject Distance title=Windows XP Title xResolution=X Resolution yResolution=Y Resolution
        """
    );
    private static readonly Dictionary<string, string> Iptc = Aliases(
        """
        acquireLicensePage=LicensorURL copyrightNotice=Copyright Notice|Copyright|Rights creator=By-line|Creator
        creditLine=Credit|Credit Line dateCreated=Date Created dateExpired=Expiration Date dateReleased=Release Date
        description=Caption/Abstract|Description digitalSourceType=Digital Source Type event=Event headline=Headline
        imageSupplier=Image Supplier Name keywords=Keywords|Subject licenseUrl=License modelReleaseStatus=Model Release Status
        propertyReleaseStatus=Property Release Status rightsUsageTerms=Usage Terms source=Source supplementalCategories=Supplemental Categories
        title=Object Name|Title
        """
    );

    private static string Normal(string value) =>
        string.Concat(value.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static Dictionary<string, string> Aliases(string spec)
    {
        var aliases = new Dictionary<string, string>();
        foreach (
            Match m in Regex.Matches(spec, @"(\w+)=([^=]+?)(?=\s+\w+=|$)", RegexOptions.Singleline)
        )
        foreach (var alias in m.Groups[2].Value.Trim().Split('|'))
            aliases[Normal(alias)] = m.Groups[1].Value;
        return aliases;
    }

    internal static List<EvidenceRecord> Decode(byte[] bytes, string url, EvidenceRecord asset)
    {
        var records = new List<EvidenceRecord>();
        var dirs = ImageMetadataReader.ReadMetadata(new MemoryStream(bytes, false));
        int frames = 0;
        double gifMs = 0;
        foreach (var dir in dirs)
        {
            if (dir.Name == "File Type")
            {
                asset.Put(
                    "fileFormat",
                    dir.Tags.FirstOrDefault(t => t.Name == "Detected File Type Name")?.Description
                );
            }
            var imageHeader = dir.Name is "JPEG" or "GIF Header" or "PNG-IHDR" or "WebP";
            if (dir.Name == "GIF Image")
                frames++;
            foreach (var tag in dir.Tags.Take(192))
            {
                var key = Normal(tag.Name);
                if (
                    imageHeader
                    && key is ("imagewidth" or "imageheight")
                    && dir.TryGetInt32(tag.Type, out var dimension)
                    && dimension > 0
                )
                    asset.Put(key.EndsWith("width") ? "width" : "height", dimension);
                if (
                    dir.Name == "GIF Control"
                    && key == "delay"
                    && dir.TryGetInt32(tag.Type, out var delay)
                )
                    gifMs += delay * 10d;
                if (
                    dir.Name.StartsWith("Exif", StringComparison.OrdinalIgnoreCase)
                    || dir.GetType().Namespace == "MetadataExtractor.Formats.Exif.Makernotes"
                )
                {
                    if (Exif.TryGetValue(key, out var name))
                        Add("exif", name, tag.Description, dir.Name + "." + tag.Name);
                }
                if (dir.Name == "IPTC")
                {
                    if (Iptc.TryGetValue(key, out var name))
                        Add("iptc", name, tag.Description, "IPTC." + tag.Name);
                    if (
                        key
                        is "city"
                            or "countryprimarylocationname"
                            or "countryprimarylocationcode"
                            or "provincestate"
                    )
                        Add(
                            "iptcLocation",
                            key switch
                            {
                                "city" => "city",
                                "provincestate" => "state",
                                "countryprimarylocationcode" => "countryCode",
                                _ => "country",
                            },
                            tag.Description,
                            "IPTC." + tag.Name
                        );
                }
            }
            if (dir is XmpDirectory xmp)
                foreach (var (path, value) in xmp.GetXmpProperties().Take(512))
                {
                    var segments = Regex.Replace(path, @"\[\d+\]", "").Split('/');
                    var leaf = Normal(segments[^1].Split(':')[^1]);
                    if (path.Contains("ArtworkOrObject") && leaf == "aotitle")
                        Add("iptcArtwork", "title", value, path);
                    else if (path.Contains("LocationShown") || path.Contains("LocationCreated"))
                    {
                        var field = leaf switch
                        {
                            "city" => "city",
                            "countryname" => "country",
                            "countrycode" => "countryCode",
                            "provincestate" => "state",
                            "worldregion" => "worldRegion",
                            _ => null,
                        };
                        if (field != null)
                            Add(
                                path.Contains("LocationShown")
                                    ? "iptcLocationInfo"
                                    : "iptcLocation",
                                field,
                                value,
                                path
                            );
                    }
                    else if (
                        (
                            path.StartsWith("dc:")
                            || path.StartsWith("Iptc4xmp")
                            || path.StartsWith("plus:")
                            || path.StartsWith("xmpRights:")
                            || path.StartsWith("photoshop:")
                        ) && Iptc.TryGetValue(leaf, out var name)
                    )
                        Add("iptc", name, value, path);
                }
        }
        if (frames > 0)
        {
            asset.Put("isMultiframe", frames > 1);
            asset.Put("durationMs", gifMs);
        }
        else if (asset.Values.GetValueOrDefault("fileFormat") == "JPEG")
            asset.Put("isMultiframe", false);
        return records;
        void Add(string kind, string key, string? val, string source)
        {
            if (val == null || records.Count >= 192)
                return;
            var r = EvidenceRecord.At(kind, url, source);
            r.Put(key, val);
            records.Add(r);
        }
    }
}
