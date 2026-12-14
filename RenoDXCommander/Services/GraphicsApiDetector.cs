using System.Collections.Concurrent;
using System.Text.Json;
using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

/// <summary>
/// Detects the graphics API used by a game executable by reading its PE import table.
/// </summary>
public static class GraphicsApiDetector
{
    // ── API detection cache ───────────────────────────────────────────────────────
    private static readonly ConcurrentDictionary<string, HashSet<GraphicsApiType>> _apiCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions s_compactJson = new() { WriteIndented = false };
    private static int _cacheLoaded;
    private static readonly object _cacheLoadLock = new();

    private static string CacheFilePath => RhiPaths.Combine("api_cache.json");

    /// <summary>
    /// Builds a cache key that includes the file's last write time so stale entries
    /// are automatically invalidated when games update.
    /// </summary>
    private static string MakeCacheKey(string filePath, DateTime lastWriteUtc)
        => $"{filePath}|{lastWriteUtc.Ticks}";

    /// <summary>
    /// Loads the API detection cache from disk once if not already loaded (thread-safe).
    /// </summary>
    public static void EnsureCacheLoaded()
    {
        if (Volatile.Read(ref _cacheLoaded) != 0) return;
        lock (_cacheLoadLock)
        {
            if (_cacheLoaded != 0) return;
            LoadCacheCore();
            Volatile.Write(ref _cacheLoaded, 1);
        }
    }

    /// <summary>
    /// Loads the API detection cache from disk into memory.
    /// </summary>
    public static void LoadCache()
    {
        lock (_cacheLoadLock)
        {
            LoadCacheCore();
            Volatile.Write(ref _cacheLoaded, 1);
        }
    }

    private static void LoadCacheCore()
    {
        try
        {
            var path = CacheFilePath;
            if (!File.Exists(path)) return;

            var json = File.ReadAllText(path);
            var dict = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(json);
            if (dict == null) return;

            foreach (var (key, apiNames) in dict)
            {
                var apis = new HashSet<GraphicsApiType>();
                foreach (var name in apiNames)
                {
                    if (Enum.TryParse<GraphicsApiType>(name, out var api))
                        apis.Add(api);
                }
                _apiCache[key] = apis;
            }
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[GraphicsApiDetector.LoadCache] Failed to load cache — {ex.Message}");
        }
    }

    /// <summary>
    /// Persists the in-memory API detection cache to disk.
    /// Call after card building completes.
    /// </summary>
    public static void SaveCache()
    {
        try
        {
            var dir = Path.GetDirectoryName(CacheFilePath)!;
            Directory.CreateDirectory(dir);

            var dict = new Dictionary<string, List<string>>(_apiCache.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, apis) in _apiCache)
                dict[key] = apis.Select(a => a.ToString()).ToList();

            var json = JsonSerializer.Serialize(dict, s_compactJson);
            File.WriteAllText(CacheFilePath, json);
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[GraphicsApiDetector.SaveCache] Failed to save cache — {ex.Message}");
        }
    }

    /// <summary>
    /// Clears the in-memory API detection cache. Called on full refresh.
    /// </summary>
    public static void ClearCache()
    {
        _apiCache.Clear();
        Volatile.Write(ref _cacheLoaded, 1);
    }

    /// <summary>Returns the presumed primary graphics API from PE imports.</summary>
    public static GraphicsApiType Detect(string exePath)
    {
        if (string.IsNullOrEmpty(exePath))
            return GraphicsApiType.Unknown;

        try
        {
            using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return PeGraphicsApi.Read(stream).Primary;
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[GraphicsApiDetector] Error reading '{exePath}': {ex.Message}");
            return GraphicsApiType.Unknown;
        }
    }

    /// <summary>
    /// Reads the PE import table and returns ALL graphics APIs found,
    /// not just the highest-priority one. Returns an empty set on error.
    /// </summary>
    public static HashSet<GraphicsApiType> DetectAllApis(string exePath)
    {
        var result = new HashSet<GraphicsApiType>();

        if (string.IsNullOrEmpty(exePath))
            return result;

        EnsureCacheLoaded();

        // Check cache first (keyed by path + last write time)
        try
        {
            var lastWrite = File.GetLastWriteTimeUtc(exePath);
            var cacheKey = MakeCacheKey(exePath, lastWrite);
            if (_apiCache.TryGetValue(cacheKey, out var cached))
                return new HashSet<GraphicsApiType>(cached);
        }
        catch { /* file may not exist yet — proceed with detection */ }

        try
        {
            using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            result.UnionWith(PeGraphicsApi.Read(stream).All);

            // Store result in cache
            try
            {
                var lwt = File.GetLastWriteTimeUtc(exePath);
                _apiCache[MakeCacheKey(exePath, lwt)] = result;
            }
            catch { /* best-effort caching */ }

            return result;
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[GraphicsApiDetector] Error in DetectAllApis for '{exePath}': {ex.Message}");
            return result;
        }
    }

    /// <summary>
    /// Returns true if the API set contains both a DirectX API (DirectX8–12) and Vulkan,
    /// indicating a dual-API game.
    /// </summary>
    public static bool IsDualApi(HashSet<GraphicsApiType> apis)
    {
        if (apis == null || !apis.Contains(GraphicsApiType.Vulkan))
            return false;

        return apis.Contains(GraphicsApiType.DirectX8) ||
               apis.Contains(GraphicsApiType.DirectX9) ||
               apis.Contains(GraphicsApiType.DirectX10) ||
               apis.Contains(GraphicsApiType.DirectX11) ||
               apis.Contains(GraphicsApiType.DirectX12);
    }

    /// <summary>
    /// Returns the short display label for a <see cref="GraphicsApiType"/> value.
    /// </summary>
    public static string GetLabel(GraphicsApiType api) => api switch
    {
        GraphicsApiType.DirectX8  => "DX8",
        GraphicsApiType.DirectX9  => "DX9",
        GraphicsApiType.DirectX10 => "DX10",
        GraphicsApiType.DirectX11 => "DX11",
        GraphicsApiType.DirectX12 => "DX12",
        GraphicsApiType.Vulkan    => "VLK",
        GraphicsApiType.OpenGL    => "OGL",
        _                         => "",
    };

    /// <summary>
    /// Builds a display label from a set of detected APIs, filtering out legacy/alternative
    /// APIs when a modern API is present. Valid multi-API combos: DX11/12 + VLK only.
    /// OGL, DX9, DX10, DX8 only appear alone.
    /// </summary>
    public static string GetMultiLabel(HashSet<GraphicsApiType> apis, GraphicsApiType primary)
    {
        if (apis.Count <= 1) return GetLabel(primary);

        var hasDx = apis.Contains(GraphicsApiType.DirectX11) || apis.Contains(GraphicsApiType.DirectX12);
        var hasVlk = apis.Contains(GraphicsApiType.Vulkan);

        // DX11/12 + Vulkan (native dual-API games)
        if (hasDx && hasVlk)
            return "DX11/12 / VLK";

        // Legacy DX (8/9/10) + Vulkan via DXVK — show original API alongside VLK
        if (hasVlk)
        {
            if (apis.Contains(GraphicsApiType.DirectX9))  return "DX9 / VLK";
            if (apis.Contains(GraphicsApiType.DirectX10)) return "DX10 / VLK";
            if (apis.Contains(GraphicsApiType.DirectX8))  return "DX8 / VLK";
        }

        // Otherwise just show the primary
        return GetLabel(primary);
    }

    /// <summary>
    /// Detects the graphics API for a Unity game by reading its boot.config file.
    /// Unity's <c>gfx-device-type</c> setting maps to a graphics API; when absent,
    /// Unity defaults to DirectX 11 on Windows.
    /// </summary>
    /// <param name="installPath">The game's install directory (where the exe lives).</param>
    /// <returns>The detected API, or <see cref="GraphicsApiType.Unknown"/> if no Unity data folder is found.</returns>
    public static GraphicsApiType DetectUnityFromBootConfig(string installPath)
    {
        try
        {
            // Find the _Data folder (e.g. "AI-LIMIT_Data")
            foreach (var dir in Directory.GetDirectories(installPath))
            {
                if (!Path.GetFileName(dir).EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                    continue;

                var bootConfig = Path.Combine(dir, "boot.config");
                if (!File.Exists(bootConfig))
                {
                    // Old Unity builds (Unity 5 and earlier) don't have boot.config
                    // but the _Data folder is still a definitive Unity signal.
                    // Unity defaults to DX11 on Windows.
                    return GraphicsApiType.DirectX11;
                }

                // Parse key=value lines looking for gfx-device-type
                foreach (var line in File.ReadLines(bootConfig))
                {
                    var trimmed = line.Trim();
                    if (!trimmed.StartsWith("gfx-device-type=", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var valueStr = trimmed.Substring("gfx-device-type=".Length).Trim();
                    if (int.TryParse(valueStr, out int deviceType))
                    {
                        return deviceType switch
                        {
                            2  => GraphicsApiType.DirectX9,
                            17 => GraphicsApiType.DirectX11,
                            18 => GraphicsApiType.DirectX12,
                            21 => GraphicsApiType.Vulkan,
                            4  => GraphicsApiType.OpenGL,
                            _  => GraphicsApiType.DirectX11, // unknown value → Unity default
                        };
                    }
                }

                // boot.config exists but no gfx-device-type → Unity defaults to DX11 on Windows
                return GraphicsApiType.DirectX11;
            }
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[GraphicsApiDetector] Error reading Unity boot.config in '{installPath}': {ex.Message}");
        }

        return GraphicsApiType.Unknown;
    }

    public static GraphicsApiType ParseApiString(string? value) => GraphicsApiRules.ParseApiString(value);

    public static HashSet<GraphicsApiType> ParseApiStrings(string? value) => GraphicsApiRules.ParseApiStrings(value);

}
