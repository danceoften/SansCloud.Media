using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using System;
using System.IO;
using System.Linq;

namespace SansCloud.Media;

public sealed record class MediaMetadata(
    DateTime? CaptureDate,
    string? CameraModel,
    double? Latitude,
    double? Longitude)
{
    public static readonly MediaMetadata Empty = new(null, null, null, null);

    public string FormatLogSuffix()
    {
        bool hasCamera = !string.IsNullOrWhiteSpace(CameraModel);
        bool hasGps = Latitude.HasValue && Longitude.HasValue;

        if (!hasCamera && !hasGps)
            return string.Empty;

        if (hasCamera && hasGps)
            return $" | {CameraModel} | {Latitude!.Value:F4}, {Longitude!.Value:F4}";

        if (hasCamera)
            return $" | {CameraModel}";

        return $" | {Latitude!.Value:F4}, {Longitude!.Value:F4}";
    }
}

public static class MediaMetadataHelper
{
    public static MediaMetadata ReadMetadata(string filePath)
    {
        try
        {
            var directories = ImageMetadataReader.ReadMetadata(filePath);

            DateTime? captureDate = ExtractCaptureDate(directories);
            string? cameraModel = ExtractCameraModel(directories);
            (double? lat, double? lon) = ExtractGps(directories);

            return new MediaMetadata(captureDate, cameraModel, lat, lon);
        }
        catch (ImageProcessingException)
        {
            // Formato non supportato o privo di metadati riconosciuti (es. .nomedia)
            return MediaMetadata.Empty;
        }
        catch (IOException)
        {
            return MediaMetadata.Empty;
        }
        catch (Exception)
        {
            return MediaMetadata.Empty;
        }
    }

    public static DateTime? TryGetCaptureDate(string filePath) => ReadMetadata(filePath).CaptureDate;

    private static DateTime? ExtractCaptureDate(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        var subIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
        if (subIfd != null)
        {
            if (subIfd.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out DateTime original) && IsValidDate(original))
                return original;

            if (subIfd.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out DateTime digitized) && IsValidDate(digitized))
                return digitized;
        }

        var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
        if (ifd0 != null && ifd0.TryGetDateTime(ExifDirectoryBase.TagDateTime, out DateTime ifdDate) && IsValidDate(ifdDate))
            return ifdDate;

        var qtHeader = directories.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();
        if (qtHeader != null && qtHeader.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out DateTime created) && IsValidDate(created))
            return created;

        return null;
    }

    private static string? ExtractCameraModel(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
        if (ifd0 == null)
            return null;

        string? model = ifd0.GetString(ExifDirectoryBase.TagModel)?.Trim();
        if (string.IsNullOrWhiteSpace(model))
            return null;

        string? make = ifd0.GetString(ExifDirectoryBase.TagMake)?.Trim();
        if (!string.IsNullOrWhiteSpace(make) && !model.StartsWith(make, StringComparison.OrdinalIgnoreCase))
            return $"{make} {model}";

        return model;
    }

    private static (double? Latitude, double? Longitude) ExtractGps(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        var gps = directories.OfType<GpsDirectory>().FirstOrDefault();
        if (gps == null)
            return (null, null);

        if (gps.TryGetGeoLocation(out GeoLocation location) && !location.IsZero)
            return (location.Latitude, location.Longitude);

        return (null, null);
    }

    private static bool IsValidDate(DateTime date)
    {
        // Evita date segnaposto (es. epoch QuickTime 1904-01-01)
        return date.Year >= 2000 && date <= DateTime.Now.AddDays(1);
    }
}
