using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media.Imaging;

namespace RHI.Linux.Desktop;

// Browse artwork already cached by the selected Steam client; no network or cache writes.
internal static class SteamArtwork
{
    internal static string? Find(string steamRoot, uint appId, bool hero)
    {
        string id = appId.ToString(CultureInfo.InvariantCulture);
        string cache = Path.Combine(steamRoot, "appcache", "librarycache");
        var names = hero ? new[] { "library_hero", "header" } : ["library_600x900", "library_capsule"];
        string bucket = Path.Combine(cache, id);
        try
        {
            var directories = Directory.Exists(bucket)
                ? Directory.EnumerateDirectories(bucket).Order(StringComparer.Ordinal).Prepend(bucket)
                : Enumerable.Empty<string>();
            foreach (string name in names)
            foreach (string suffix in new[] { ".jpg", ".png" })
            {
                string legacy = Path.Combine(cache, id + "_" + name + suffix);
                if (File.Exists(legacy))
                    return legacy;
                foreach (string directory in directories)
                {
                    if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                        continue;
                    string candidate = Path.Combine(directory, name + suffix);
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    internal static Bitmap? Open(string? path, int width)
    {
        if (path is null)
            return null;
        try
        {
            var file = new FileInfo(path);
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > 16 * 1024 * 1024)
                return null;
            using var stream = file.OpenRead();
            return Bitmap.DecodeToWidth(stream, width);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

public sealed class CoverArtConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        SteamArtwork.Open(value as string, 250);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
