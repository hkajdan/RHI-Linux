using System.Diagnostics;

namespace RHI.Linux;

public enum SteamSourceKind { Native, Flatpak }
public enum SteamHostAccess { Readable, Missing, PermissionDenied, Unavailable }
public enum SteamSandboxAccess { NotApplicable, Unknown, Hidden, ReadOnly, ReadWrite }
public sealed record SteamLibraryAccess(string Path, SteamHostAccess Host, SteamSandboxAccess Sandbox);
public sealed record SteamSource(SteamSourceKind Kind, string Root, SteamScanResult Scan,
    IReadOnlyList<SteamLibraryAccess> Libraries);
public sealed record SteamDiscoveryResult(IReadOnlyList<SteamSource> Sources);

public static class SteamDiscovery
{
    private const string FlatpakId = "com.valvesoftware.Steam";

    public static Task<SteamDiscoveryResult> DiscoverAsync(string? explicitRoot = null, CancellationToken cancellation = default) =>
        DiscoverAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetEnvironmentVariable("XDG_DATA_HOME"), explicitRoot, QueryFlatpakAsync, cancellation);

    internal static async Task<SteamDiscoveryResult> DiscoverAsync(string home, string? dataHome, string? explicitRoot,
        Func<string, CancellationToken, Task<SteamSandboxAccess>> probe, CancellationToken cancellation = default)
    {
        if (!Path.IsPathFullyQualified(home))
            throw new IOException("Cannot locate the home directory for Steam discovery.");
        var flatpak = Path.Combine(home, ".var/app", FlatpakId);
        var candidates = new List<(SteamSourceKind Kind, string Path)>();
        if (explicitRoot is not null)
        {
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(explicitRoot));
            var kind = path.StartsWith(flatpak + "/", StringComparison.Ordinal) ? SteamSourceKind.Flatpak : SteamSourceKind.Native;
            candidates.Add((kind, path));
        }
        else
        {
            if (dataHome is not null && Path.IsPathFullyQualified(dataHome))
                candidates.Add((SteamSourceKind.Native, Path.Combine(dataHome, "Steam")));
            candidates.AddRange([
                (SteamSourceKind.Native, Path.Combine(home, ".local/share/Steam")),
                (SteamSourceKind.Native, Path.Combine(home, ".steam/steam")),
                (SteamSourceKind.Native, Path.Combine(home, ".steam/root")),
                (SteamSourceKind.Native, Path.Combine(home, ".steam/debian-installation")),
                (SteamSourceKind.Flatpak, Path.Combine(flatpak, ".local/share/Steam")),
                (SteamSourceKind.Flatpak, Path.Combine(flatpak, ".steam/steam")),
                (SteamSourceKind.Flatpak, Path.Combine(flatpak, ".steam/root"))
            ]);
        }

        var sources = new List<SteamSource>();
        var seen = new HashSet<(SteamSourceKind, string)>();
        foreach (var (kind, path) in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            var host = InspectHostAccess(path);
            if (explicitRoot is null && host == SteamHostAccess.Missing)
                continue;
            // Native and Flatpak often expose multiple aliases of the same root.
            string identity = path;
            if (host == SteamHostAccess.Readable)
            {
                try
                {
                    var target = new DirectoryInfo(path).ResolveLinkTarget(true)?.FullName;
                    if (target is not null)
                        identity = Path.TrimEndingDirectorySeparator(target);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (!seen.Add((kind, identity)))
                continue;

            IReadOnlyList<string> libraries = [path];
            SteamScanResult scan;
            if (host == SteamHostAccess.Readable)
            {
                try { scan = SteamScanner.Scan(path, out libraries); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    host = InspectHostAccess(path);
                    if (host == SteamHostAccess.Readable)
                        host = SteamHostAccess.Unavailable;
                    scan = RootUnavailable(path);
                }
            }
            else
                scan = RootUnavailable(path);

            var access = new List<SteamLibraryAccess>();
            foreach (var library in libraries)
            {
                cancellation.ThrowIfCancellationRequested();
                var sandbox = kind == SteamSourceKind.Flatpak
                    ? await probe(library, cancellation)
                    : SteamSandboxAccess.NotApplicable;
                access.Add(new(library, library == path ? host : InspectHostAccess(library), sandbox));
            }
            sources.Add(new(kind, path, scan, access));
        }
        return new(sources);
    }

    private static SteamScanResult RootUnavailable(string path) => new([], [new("steam-root-unavailable", path)]);

    internal static SteamHostAccess InspectHostAccess(string library)
    {
        try
        {
            // Merely testing Directory.Exists conflates a missing mount with EACCES.
            using var entries = Directory.EnumerateFileSystemEntries(Path.Combine(library, "steamapps")).GetEnumerator();
            entries.MoveNext();
            return SteamHostAccess.Readable;
        }
        catch (UnauthorizedAccessException) { return SteamHostAccess.PermissionDenied; }
        catch (DirectoryNotFoundException) { return SteamHostAccess.Missing; }
        catch (IOException) { return SteamHostAccess.Unavailable; }
    }

    internal static SteamSandboxAccess ParseSandboxAccess(string result) => result.Trim() switch
    {
        "hidden" => SteamSandboxAccess.Hidden,
        "read-only" => SteamSandboxAccess.ReadOnly,
        "read-write" => SteamSandboxAccess.ReadWrite,
        _ => SteamSandboxAccess.Unknown
    };

    private static async Task<SteamSandboxAccess> QueryFlatpakAsync(string path, CancellationToken cancellation)
    {
        // Query effective static permissions for exactly this library. This does not start Steam or edit an override.
        var start = new ProcessStartInfo("flatpak")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.Environment["LC_ALL"] = "C";
        start.ArgumentList.Add("info");
        start.ArgumentList.Add("--file-access=" + path);
        start.ArgumentList.Add(FlatpakId);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return SteamSandboxAccess.Unknown;
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(stdout, stderr);
                return process.ExitCode == 0 ? ParseSandboxAccess(await stdout) : SteamSandboxAccess.Unknown;
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                try { await Task.WhenAll(stdout, stderr); }
                catch (OperationCanceledException) { }
                cancellation.ThrowIfCancellationRequested();
                return SteamSandboxAccess.Unknown;
            }
        }
        catch (System.ComponentModel.Win32Exception) { return SteamSandboxAccess.Unknown; }
    }
}
