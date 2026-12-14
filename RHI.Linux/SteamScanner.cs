using System.Globalization;

namespace RHI.Linux;

public enum SteamPrefixStatus { Found, Missing, Uncertain, Ambiguous }
public enum SteamPrefixCandidateStatus { Present, Incomplete, Unreadable }

public sealed record SteamPrefixCandidate(string Path, SteamPrefixCandidateStatus Status);
public sealed record SteamPrefix(SteamPrefixStatus Status, IReadOnlyList<SteamPrefixCandidate> Candidates);
public sealed record SteamGame(uint AppId, string? Name, string Library, string GameDirectory, bool GameDirectoryExists,
    bool DuplicateAppId, SteamPrefix Prefix);
public sealed record SteamScanDiagnostic(string Code, string Path);
public sealed record SteamScanResult(IReadOnlyList<SteamGame> Games, IReadOnlyList<SteamScanDiagnostic> Diagnostics);

public static class SteamScanner
{
    private sealed record Installation(uint AppId, string? Name, string Library, string GameDirectory);

    public static SteamScanResult Scan(string steamRoot) => Scan(steamRoot, out _);

    internal static SteamScanResult Scan(string steamRoot, out IReadOnlyList<string> declaredLibraries)
    {
        steamRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(steamRoot));
        var diagnostics = new List<SteamScanDiagnostic>();
        var libraries = new SortedSet<string>(StringComparer.Ordinal) { steamRoot };
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        bool complete = ReadLibraries(vdf, libraries, diagnostics);
        declaredLibraries = libraries.ToArray();
        var available = new List<string>();
        var installations = new List<Installation>();

        foreach (var library in libraries)
        {
            string[] manifests;
            try
            {
                manifests = Directory.GetFiles(Path.Combine(library, "steamapps"), "appmanifest_*.acf");
            }
            catch (Exception ex) when (library != steamRoot && ex is IOException or UnauthorizedAccessException)
            {
                diagnostics.Add(new("library-unavailable", library));
                complete = false;
                continue;
            }

            available.Add(library);
            foreach (var manifest in manifests)
                if (ReadManifest(library, manifest, diagnostics) is { } installation)
                    installations.Add(installation);
        }

        var games = new List<SteamGame>();
        foreach (var group in installations.OrderBy(i => i.AppId)
                     .ThenBy(i => i.Library, StringComparer.Ordinal).ThenBy(i => i.GameDirectory, StringComparer.Ordinal)
                     .GroupBy(i => i.AppId))
        {
            bool duplicate = group.Skip(1).Any();
            var prefix = InspectPrefix(group.Key, available, complete, duplicate);
            foreach (var installation in group)
                games.Add(new(installation.AppId, installation.Name, installation.Library, installation.GameDirectory,
                    Directory.Exists(installation.GameDirectory), duplicate, prefix));
        }

        return new(games, diagnostics.OrderBy(d => d.Path, StringComparer.Ordinal)
            .ThenBy(d => d.Code, StringComparer.Ordinal).ToArray());
    }

    private static bool ReadLibraries(string path, SortedSet<string> libraries, List<SteamScanDiagnostic> diagnostics)
    {
        SteamKeyValues.Entry root;
        try
        {
            root = SteamKeyValues.Read(File.ReadAllText(path), "libraryfolders");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            string code = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => "library-list-missing",
                FormatException => "library-list-invalid",
                _ => "library-list-unreadable"
            };
            diagnostics.Add(new(code, path));
            return false;
        }

        bool complete = true;
        foreach (var entry in root.Children!)
        {
            // Non-numeric entries are Steam metadata, not library slots.
            if (!TryReadId(entry.Key, out _))
                continue;

            try
            {
                // Older Steam files map the slot directly to a path.
                var value = entry.Children is null ? entry.Value : entry.Find("path")?.Value;
                if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
                    throw new FormatException("Library path must be absolute.");
                libraries.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or IOException)
            {
                diagnostics.Add(new("library-entry-invalid", path));
                complete = false;
            }
        }
        return complete;
    }

    private static Installation? ReadManifest(string library, string path, List<SteamScanDiagnostic> diagnostics)
    {
        try
        {
            const string filePrefix = "appmanifest_";
            var state = SteamKeyValues.Read(File.ReadAllText(path), "AppState");
            var id = state.Find("appid")?.Value;
            var directory = state.Find("installdir")?.Value;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(directory))
            {
                diagnostics.Add(new("manifest-incomplete", path));
                return null;
            }

            if (!TryReadId(id, out uint appId) || appId == 0
                || !TryReadId(Path.GetFileNameWithoutExtension(path).AsSpan(filePrefix.Length), out uint filenameId)
                || filenameId != appId || directory is "." or ".." || directory.IndexOfAny(['/', '\\', '\0']) >= 0)
                throw new FormatException("Invalid AppID or install directory.");

            var name = state.Find("name")?.Value;
            return new(appId, name, library, Path.Combine(library, "steamapps", "common", directory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            diagnostics.Add(new(ex is FormatException ? "manifest-invalid" : "manifest-unreadable", path));
            return null;
        }
    }

    private static SteamPrefix InspectPrefix(uint appId, List<string> libraries, bool complete, bool duplicate)
    {
        var candidates = new List<SteamPrefixCandidate>();
        foreach (var library in libraries)
        {
            var compat = Path.Combine(library, "steamapps", "compatdata", appId.ToString(CultureInfo.InvariantCulture));
            var pfx = Path.Combine(compat, "pfx");
            try
            {
                if (Attributes(compat) is not { } attributes)
                    continue;
                bool present = attributes.HasFlag(FileAttributes.Directory)
                    && Attributes(pfx) is { } pfxAttributes && pfxAttributes.HasFlag(FileAttributes.Directory);
                candidates.Add(new(pfx, present ? SteamPrefixCandidateStatus.Present : SteamPrefixCandidateStatus.Incomplete));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                candidates.Add(new(pfx, SteamPrefixCandidateStatus.Unreadable));
            }
        }

        var status = candidates.Count switch
        {
            > 1 => SteamPrefixStatus.Ambiguous,
            1 when duplicate => SteamPrefixStatus.Ambiguous,
            1 when complete && candidates[0].Status == SteamPrefixCandidateStatus.Present => SteamPrefixStatus.Found,
            0 when complete => SteamPrefixStatus.Missing,
            _ => SteamPrefixStatus.Uncertain
        };
        return new(status, candidates);
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static bool TryReadId(ReadOnlySpan<char> value, out uint id) =>
        uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}
