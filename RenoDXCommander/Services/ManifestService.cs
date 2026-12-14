using System.Text.Json;
using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

/// <summary>
/// Fetches, caches, and provides the remote game manifest.
/// The manifest is a single JSON file hosted on GitHub that provides
/// centralized game configuration (wiki name overrides, UE-Extended flags,
/// native HDR games, notes, blacklist, etc.).
/// </summary>
public class ManifestService : IManifestService
{
    private readonly HttpClient _http;
    private readonly GitHubETagCache _etagCache;

    public ManifestService(HttpClient http, GitHubETagCache etagCache)
    {
        _http = http;
        _etagCache = etagCache;
    }
    /// <summary>GitHub API endpoint — no CDN cache delay, reflects commits instantly.</summary>
    private const string GitHubApiUrl =
        "https://api.github.com/repos/RankFTW/RHI/contents/manifest.json";

    /// <summary>Fallback raw URL — uses GitHub CDN (may be up to ~5 min behind HEAD).</summary>
    private const string RawFallbackUrl =
        "https://raw.githubusercontent.com/RankFTW/RHI/main/manifest.json";

    private static readonly string CachePath = RhiPaths.Combine("manifest.json");

    /// <summary>
    /// Fetches the manifest from the GitHub API (instant updates). Falls back
    /// to the raw CDN URL, then to the local cache.
    /// Returns null if all sources are unavailable.
    /// </summary>
    public async Task<RemoteManifest?> FetchAsync()
    {
        // Try GitHub API first (no CDN delay)
        string? json = null;
        try
        {
            json = await FetchViaGitHubApiAsync().ConfigureAwait(false);
            CrashReporter.Log("[ManifestService.FetchAsync] Fetched via GitHub API");
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[ManifestService.FetchAsync] GitHub API failed — {ex.Message}, trying raw URL...");
        }

        // Fallback to raw.githubusercontent.com
        if (json == null)
        {
            try
            {
                json = await _http.GetStringAsync(RawFallbackUrl).ConfigureAwait(false);
                CrashReporter.Log("[ManifestService.FetchAsync] Fetched via raw fallback URL");
            }
            catch (Exception ex)
            {
                CrashReporter.Log($"[ManifestService.FetchAsync] Raw fetch also failed — {ex.Message}, trying cache...");
            }
        }

        if (json == null)
            return LoadCached();

        try
        {
            var manifest = ManifestCatalog.Read(json);
            if (manifest != null)
            {
                // Cache for offline use
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
                    await File.WriteAllTextAsync(CachePath, json).ConfigureAwait(false);
                }
                catch (Exception ex) { CrashReporter.Log($"[ManifestService.FetchAsync] Cache write failed for '{CachePath}' — {ex.Message}"); }
            }
            CrashReporter.Log($"[ManifestService.FetchAsync] Fetched: v{manifest?.Version}, " +
                $"{manifest?.WikiNameOverrides?.Count ?? 0} name overrides, " +
                $"{manifest?.GameNotes?.Count ?? 0} game notes");
            return manifest;
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[ManifestService.FetchAsync] Deserialization failed — {ex.Message}, trying cache...");
            return LoadCached();
        }
    }

    /// <summary>
    /// Fetches manifest JSON via the GitHub Contents API which returns
    /// base64-encoded file content with no CDN caching delay.
    /// </summary>
    private async Task<string> FetchViaGitHubApiAsync()
    {
        var apiJson = await _etagCache.GetWithETagAsync(_http, GitHubApiUrl).ConfigureAwait(false);
        if (apiJson == null)
            throw new HttpRequestException("GitHub API returned error for manifest");

        using var doc = JsonDocument.Parse(apiJson);
        var root = doc.RootElement;

        var contentBase64 = root.GetProperty("content").GetString()
            ?? throw new InvalidOperationException("GitHub API response missing 'content' field");

        // GitHub returns base64 with embedded newlines — strip them before decoding
        contentBase64 = contentBase64.Replace("\n", "").Replace("\r", "");
        var bytes = Convert.FromBase64String(contentBase64);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    /// <summary>
    /// Loads the manifest from the local cache file.
    /// Returns null if no cache exists or the file is corrupt.
    /// </summary>
    public RemoteManifest? LoadCached()
    {
        try
        {
            if (!File.Exists(CachePath)) return null;
            var json = File.ReadAllText(CachePath);
            var manifest = ManifestCatalog.Read(json);
            CrashReporter.Log($"[ManifestService.LoadCached] Loaded from cache: v{manifest?.Version}");
            return manifest;
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[ManifestService.LoadCached] Cache load failed — {ex.Message}");
            return null;
        }
    }

    internal static void Normalize(RemoteManifest m) => ManifestCatalog.Normalize(m);
}
