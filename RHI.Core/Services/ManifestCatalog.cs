using System.Text.Json;
using System.Text.Json.Serialization;
using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

public static class ManifestCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    // Preserve the Windows cache/fetch contract; planning has a stricter format gate.
    public static RemoteManifest? Read(string json)
    {
        var manifest = JsonSerializer.Deserialize<RemoteManifest>(json, JsonOptions);
        if (manifest is not null)
            Normalize(manifest);
        return manifest;
    }

    public static RemoteManifest ReadForPlanning(string json)
    {
        var manifest = Read(json);
        if (manifest is null || manifest.Version != 2)
            throw new FormatException("Planning requires a version 2 game catalog.");

        // Planning accepts additive metadata but never ignores a declared requirement it cannot apply.
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var properties = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in doc.RootElement.EnumerateObject())
            if (!properties.TryAdd(property.Name, property.Value))
                throw new FormatException("Ambiguous game catalog property names.");
        if (properties.TryGetValue("requiredFields", out var fields))
        {
            if (fields.ValueKind != JsonValueKind.Array)
                throw new FormatException("Expected a requiredFields array in the game catalog.");
            foreach (var field in fields.EnumerateArray())
            {
                if (field.ValueKind != JsonValueKind.String
                    || field.GetString() is not ("version" or "blacklist" or "blacklistPrefixes"
                        or "forceExternalOnly" or "graphicsApiOverrides" or "dllNameOverrides"
                        or "gacSymlinkGames" or "installWarnings" or "snapshotOverrides")
                    || !properties.TryGetValue(field.GetString()!, out var value)
                    || value.ValueKind == JsonValueKind.Null)
                    throw new FormatException("Required catalog field is absent or not supported by planning.");
            }
        }
        return manifest;
    }

    /// <summary>
    /// Rebuilds dictionary properties with case-insensitive string comparers
    /// so game-name lookups are forgiving of casing differences.
    /// </summary>
    public static void Normalize(RemoteManifest m)
    {
        if (m.WikiNameOverrides != null)
            m.WikiNameOverrides = new Dictionary<string, string>(m.WikiNameOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.LumaNameOverrides != null)
            m.LumaNameOverrides = new Dictionary<string, string>(m.LumaNameOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.GameNotes != null)
            m.GameNotes = new Dictionary<string, GameNoteEntry>(m.GameNotes, StringComparer.OrdinalIgnoreCase);
        if (m.ForceExternalOnly != null)
            m.ForceExternalOnly = new Dictionary<string, ForceExternalEntry>(m.ForceExternalOnly, StringComparer.OrdinalIgnoreCase);
        if (m.InstallPathOverrides != null)
            m.InstallPathOverrides = new Dictionary<string, string>(m.InstallPathOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.InstallPathMigrations != null)
            m.InstallPathMigrations = new Dictionary<string, string>(m.InstallPathMigrations, StringComparer.OrdinalIgnoreCase);
        if (m.WikiStatusOverrides != null)
            m.WikiStatusOverrides = new Dictionary<string, string>(m.WikiStatusOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.SnapshotOverrides != null)
            m.SnapshotOverrides = new Dictionary<string, string>(m.SnapshotOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.LumaGameNotes != null)
            m.LumaGameNotes = new Dictionary<string, GameNoteEntry>(m.LumaGameNotes, StringComparer.OrdinalIgnoreCase);
        if (m.EngineOverrides != null)
            m.EngineOverrides = new Dictionary<string, string>(m.EngineOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.DllNameOverrides != null)
            m.DllNameOverrides = new Dictionary<string, ManifestDllNames>(m.DllNameOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.RtxEncoreDllNames != null)
            m.RtxEncoreDllNames = new Dictionary<string, string>(m.RtxEncoreDllNames, StringComparer.OrdinalIgnoreCase);
        if (m.GraphicsApiOverrides != null)
            m.GraphicsApiOverrides = new Dictionary<string, string>(m.GraphicsApiOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.DlssPathOverrides != null)
            m.DlssPathOverrides = new Dictionary<string, string>(m.DlssPathOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.StreamlinePathOverrides != null)
            m.StreamlinePathOverrides = new Dictionary<string, string>(m.StreamlinePathOverrides, StringComparer.OrdinalIgnoreCase);
        if (m.DonationUrls != null)
            m.DonationUrls = new Dictionary<string, string>(m.DonationUrls, StringComparer.OrdinalIgnoreCase);
        if (m.PatreonUrls != null)
            m.PatreonUrls = new Dictionary<string, string>(m.PatreonUrls, StringComparer.OrdinalIgnoreCase);
        if (m.AuthorDisplayNames != null)
            m.AuthorDisplayNames = new Dictionary<string, string>(m.AuthorDisplayNames, StringComparer.OrdinalIgnoreCase);
        if (m.GacSymlinkGames != null)
            m.GacSymlinkGames = new Dictionary<string, string>(m.GacSymlinkGames, StringComparer.OrdinalIgnoreCase);
        if (m.OptiScalerWikiNames != null)
            m.OptiScalerWikiNames = new Dictionary<string, string>(m.OptiScalerWikiNames, StringComparer.OrdinalIgnoreCase);
        if (m.ReshadeGameInfo != null)
            m.ReshadeGameInfo = new Dictionary<string, GameNoteEntry>(m.ReshadeGameInfo, StringComparer.OrdinalIgnoreCase);
        if (m.RelimiterGameInfo != null)
            m.RelimiterGameInfo = new Dictionary<string, GameNoteEntry>(m.RelimiterGameInfo, StringComparer.OrdinalIgnoreCase);
        if (m.DisplayCommanderGameInfo != null)
            m.DisplayCommanderGameInfo = new Dictionary<string, GameNoteEntry>(m.DisplayCommanderGameInfo, StringComparer.OrdinalIgnoreCase);
        if (m.ReframeworkGameInfo != null)
            m.ReframeworkGameInfo = new Dictionary<string, GameNoteEntry>(m.ReframeworkGameInfo, StringComparer.OrdinalIgnoreCase);
        if (m.OptiScalerGameInfo != null)
            m.OptiScalerGameInfo = new Dictionary<string, GameNoteEntry>(m.OptiScalerGameInfo, StringComparer.OrdinalIgnoreCase);
        if (m.LumaGameInfo != null)
            m.LumaGameInfo = new Dictionary<string, GameNoteEntry>(m.LumaGameInfo, StringComparer.OrdinalIgnoreCase);
        if (m.InstallWarnings != null)
            m.InstallWarnings = new Dictionary<string, Dictionary<string, string>>(m.InstallWarnings, StringComparer.OrdinalIgnoreCase);
    }
}
