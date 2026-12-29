using System.Globalization;
using RHI.Linux.Profiles;

internal sealed record ProfileCommand(string Verb, uint AppId, string? SteamRoot, string? Options, bool ConfirmedOffline,
    ReShadeSettings? Settings, string? ReviewToken)
{
    internal static ProfileCommand? Parse(string[] args)
    {
        if (args is not ["profile", var verb, ..]
            || verb is not ("preview" or "verify-assets" or "install" or "resume" or "remove" or "launch"
                or "inventory" or "update" or "update-all" or "no-mods" or "config-preview" or "config-init"))
            return null;
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            var key = args[i];
            if (key is "--json" or "--confirm-offline")
            {
                if (!flags.Add(key))
                    return null;
            }
            else if (key is not ("--appid" or "--steam-root" or "--steam-options" or "--preset" or "--performance-mode"
                or "--show-fps" or "--overlay-key" or "--review-token") || ++i >= args.Length
                || !values.TryAdd(key, args[i]))
                return null;
        }
        uint id = 0;
        if (!flags.Contains("--json") || (verb == "update-all" ? values.ContainsKey("--appid")
            : !uint.TryParse(values.GetValueOrDefault("--appid"), NumberStyles.None, CultureInfo.InvariantCulture, out id) || id == 0))
            return null;
        string? root = values.GetValueOrDefault("--steam-root");
        string? options = values.GetValueOrDefault("--steam-options");
        bool confirmed = flags.Contains("--confirm-offline");
        if (verb == "verify-assets" ? root is not null || options is not null || confirmed : string.IsNullOrWhiteSpace(root)
            || root.StartsWith("--", StringComparison.Ordinal))
            return null;
        if (options is not null && verb is not ("preview" or "install" or "launch")
            || confirmed && verb is "preview" or "remove" or "inventory" or "config-preview")
            return null;

        string? preset = values.GetValueOrDefault("--preset");
        string? performance = values.GetValueOrDefault("--performance-mode");
        string? fps = values.GetValueOrDefault("--show-fps");
        string? overlay = values.GetValueOrDefault("--overlay-key");
        if (!TryParseOverlayKey(overlay, out int? overlayKey))
            return null;
        string? reviewToken = values.GetValueOrDefault("--review-token");
        bool configuring = verb is "config-preview" or "config-init";
        bool hasSettings = preset is not null || performance is not null || fps is not null || overlayKey is not null;
        if ((configuring && !hasSettings && ProfileConfiguration.GetPinnedOverlayKey(id) is null)
            || (!configuring && hasSettings)
            || performance is not (null or "on" or "off") || fps is not (null or "on" or "off")
            || (verb == "config-init" ? reviewToken is not { Length: 64 } || !reviewToken.All(char.IsAsciiHexDigitLower)
                : reviewToken is not null))
            return null;
        ReShadeSettings? settings = configuring
            ? new(preset, ParseToggle(performance), ParseToggle(fps), overlayKey) : null;
        return new(verb, id, root, options, confirmed, settings, reviewToken);
    }

    private static bool? ParseToggle(string? value) => value is null ? null : value == "on";

    private static bool TryParseOverlayKey(string? value, out int? key)
    {
        key = null;
        if (value is null)
            return true;
        if (value.Equals("end", StringComparison.OrdinalIgnoreCase))
            key = 35;
        else if (value.Equals("home", StringComparison.OrdinalIgnoreCase))
            key = 36;
        else if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int code) || code is < 1 or > 254)
            return false;
        else
            key = code;
        return true;
    }

    internal async Task<object> ExecuteAsync()
    {
        var workflow = new ProfileWorkflow();
        return Verb switch
        {
            "verify-assets" => await workflow.VerifyAssetsAsync(AppId),
            "preview" => workflow.Preview(SteamRoot!, AppId, Options),
            "install" => await workflow.InstallAsync(SteamRoot!, AppId, Options, ConfirmedOffline),
            "resume" => workflow.Resume(SteamRoot!, AppId, ConfirmedOffline),
            "remove" => workflow.Remove(SteamRoot!, AppId),
            "launch" => await workflow.LaunchAsync(SteamRoot!, AppId, Options, ConfirmedOffline),
            "inventory" => new { AppId, Inventory = workflow.GetManagedInventory(SteamRoot!, AppId) },
            "update" => await workflow.UpdateAsync(SteamRoot!, AppId, ConfirmedOffline),
            "update-all" => await workflow.UpdateAllAsync(SteamRoot!, ConfirmedOffline),
            "no-mods" => workflow.WithoutManagedMods(SteamRoot!, AppId, ConfirmedOffline),
            "config-preview" => workflow.PreviewConfiguration(SteamRoot!, AppId, Settings!),
            "config-init" => workflow.InitializeConfiguration(SteamRoot!, AppId, Settings!, ReviewToken!, ConfirmedOffline),
            _ => throw new InvalidOperationException("Unknown profile command.")
        };
    }

    internal static void PrintUsage()
    {
        Console.Error.WriteLine("       profile verify-assets --appid <id> --json");
        Console.Error.WriteLine("       profile verify-vulkan-assets --reshade-zip <file> --loader-zip <file> --renodx-addon <file> --json");
        Console.Error.WriteLine("       profile verify-optiscaler-assets --archive <file> --json");
        Console.Error.WriteLine("       profile preview|install|resume|remove|launch --steam-root <path> --appid <id> --json");
        Console.Error.WriteLine("           [--steam-options <current string>] [--confirm-offline for install, resume, launch]");
        Console.Error.WriteLine("       profile inventory --steam-root <path> --appid <id> --json");
        Console.Error.WriteLine("       profile update|no-mods --steam-root <path> --appid <id> --confirm-offline --json");
        Console.Error.WriteLine("       profile update-all --steam-root <path> --confirm-offline --json");
        Console.Error.WriteLine("       profile config-preview|config-init --steam-root <path> --appid <id> --json");
        Console.Error.WriteLine("           [--preset <local.ini>] [--performance-mode on|off] [--show-fps on|off]");
        Console.Error.WriteLine("           [--overlay-key end|home|<1-254>] (RDR1 defaults to End, even without another setting)");
        Console.Error.WriteLine("           config-init requires --review-token <token> and --confirm-offline");
    }
}
