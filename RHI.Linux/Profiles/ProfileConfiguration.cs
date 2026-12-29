using System.Text;
using RHI.Linux.Transactions;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

public sealed record ReShadeSettings(string? Preset = null, bool? PerformanceMode = null, bool? ShowFps = null,
    int? OverlayKey = null);
public sealed record ProfileConfigurationPreview(uint AppId, string Path, string Ini, string Sha256,
    string? PresetSha256, string ReviewToken);

public static class ProfileConfiguration
{
    public static int? GetPinnedOverlayKey(uint appId) => ProfileCatalog.Find(appId)?.OverlayKey;

    internal const string IniName = "ReShade.ini";
    private const int MaxIniBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> ConfigNames = new(StringComparer.OrdinalIgnoreCase)
        { IniName, "dxgi.ini", "d3d11.ini", "d3d12.ini" };

    internal static bool IsReShadeConfig(string name) => ConfigNames.Contains(name);

    internal static ProfileConfigurationPreview Preview(uint appId, string destination, TransactionScope scope,
        TransactionInventory installed, LinuxTransactionDirectory game, ReShadeSettings settings)
    {
        settings = settings with { OverlayKey = settings.OverlayKey ?? ProfileCatalog.Get(appId).OverlayKey };
        if (game.Names().Any(IsReShadeConfig))
            throw new TransactionRefusedException("A ReShade configuration already exists. RHI will not overwrite or adopt it.");

        string? presetHash = null;
        if (settings.Preset is { } preset)
        {
            if (preset.Length is < 5 or > 120 || !preset.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                || !char.IsAsciiLetterOrDigit(preset[0])
                || preset.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.'))
                || IsDosDevice(preset[..preset.IndexOf('.')].TrimEnd()))
                throw new TransactionRefusedException("Specify a simple preset .ini file name beside the game executable.");
            if (game.Fingerprint(preset, MaxIniBytes, gameTarget: true) is not { } expected
                || game.Read(preset, MaxIniBytes) is not { } image || image.Fingerprint != expected)
                throw new TransactionRefusedException("The selected preset is missing or changed during review.");
            string content = Utf8.GetString(image.Bytes).TrimStart('\ufeff');
            if (!PresetValidator.IsReShadePreset(content))
                throw new TransactionRefusedException("The selected file is not a recognized ReShade preset.");
            presetHash = image.Sha256;
        }
        if (settings is { Preset: null, PerformanceMode: null, ShowFps: null, OverlayKey: null })
            throw new TransactionRefusedException("Choose at least one ReShade setting.");
        if (settings.OverlayKey is < 1 or > 254)
            throw new TransactionRefusedException("The overlay key must be a Win32 virtual-key code from 1 to 254.");

        var ini = new StringBuilder();
        if (settings.Preset is not null || settings.PerformanceMode is not null)
        {
            ini.Append("[GENERAL]\r\n");
            if (settings.Preset is { } file)
                ini.Append("PresetPath=.\\").Append(file).Append("\r\n");
            if (settings.PerformanceMode is { } performance)
                ini.Append(performance ? "PerformanceMode=1\r\n" : "PerformanceMode=0\r\n");
        }
        if (settings.ShowFps is { } fps)
            ini.Append(fps ? "[OVERLAY]\r\nShowFPS=1\r\n" : "[OVERLAY]\r\nShowFPS=0\r\n");
        if (settings.OverlayKey is { } key)
            ini.Append("[INPUT]\r\nKeyOverlay=").Append(key).Append(",0,0,0\r\n");

        var contentText = ini.ToString();
        var digest = FileImage.Hash(Utf8.GetBytes(contentText));
        var review = FileImage.Hash(Utf8.GetBytes(FormattableString.Invariant(
            $"rhi-config-v1\n{appId}\n{scope.ExpectedInstallationIdentity}\n{scope.ExpectedPrefixIdentity}\n{installed.Id}\n{digest}\n{presetHash}")));
        return new(appId, Path.Combine(destination, IniName), contentText, digest, presetHash, review);
    }

    private static bool IsDosDevice(string stem)
    {
        stem = stem.ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3]);
    }

    internal static void Create(LinuxTransactionDirectory game, ProfileConfigurationPreview preview)
    {
        var image = FileImage.Create(Utf8.GetBytes(preview.Ini), 0x180); // 0600
        game.Set(IniName, null, image.Fingerprint, () => new MemoryStream(image.Bytes, writable: false),
            ".rhi-s03-reshade-ini", MaxIniBytes, gameTarget: true);
    }
}
