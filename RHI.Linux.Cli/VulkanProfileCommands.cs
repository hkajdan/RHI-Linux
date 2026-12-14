using RHI.Linux.Profiles;

internal sealed record VulkanProfileCommand(string Verb, string SteamRoot, string? Options, string? ReviewToken,
    string? ReShadeZip, string? LoaderZip, string? Addon, bool ConfirmedOffline, string? AsiSourceRoot)
{
    internal static VulkanProfileCommand? Parse(string[] args)
    {
        if (args is not ["profile", var verb, ..]
            || verb is not ("vulkan-preview" or "vulkan-install" or "vulkan-inventory" or "vulkan-config-init"
                or "vulkan-launch" or "vulkan-resume" or "vulkan-remove"))
            return null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            var key = args[i];
            if (key is "--json" or "--confirm-offline")
            {
                if (!flags.Add(key)) return null;
            }
            else if (key is not ("--steam-root" or "--steam-options" or "--review-token"
                or "--reshade-zip" or "--loader-zip" or "--renodx-addon" or "--keep-asi-from") || ++i >= args.Length
                || !values.TryAdd(key, args[i]))
                return null;
        }
        bool install = verb == "vulkan-install";
        bool needsOptions = install || verb == "vulkan-launch";
        bool preview = verb == "vulkan-preview";
        if (!flags.Contains("--json") || !values.TryGetValue("--steam-root", out var root) || !IsValue(root)
            || (preview || verb == "vulkan-inventory") && flags.Contains("--confirm-offline"))
            return null;
        var options = values.GetValueOrDefault("--steam-options");
        if (needsOptions && options is null || !needsOptions && !preview && options is not null)
            return null;
        var token = values.GetValueOrDefault("--review-token");
        var reshade = values.GetValueOrDefault("--reshade-zip");
        var loader = values.GetValueOrDefault("--loader-zip");
        var addon = values.GetValueOrDefault("--renodx-addon");
        if (install ? token is not { Length: 64 } || !token.All(char.IsAsciiHexDigitLower)
            || !IsValue(reshade) || !IsValue(loader) || !IsValue(addon)
            : token is not null || reshade is not null || loader is not null || addon is not null)
            return null;
        var asiRoot = values.GetValueOrDefault("--keep-asi-from");
        if (asiRoot is not null && (!(preview || install) || !IsValue(asiRoot)))
            return null;
        return new(verb, root, options, token, reshade, loader, addon, flags.Contains("--confirm-offline"), asiRoot);
    }

    private static bool IsValue(string? value) => !string.IsNullOrWhiteSpace(value)
        && !value.StartsWith("--", StringComparison.Ordinal);

    internal async Task<object> ExecuteAsync()
    {
        var workflow = new Rdr2VulkanWorkflow();
        return Verb switch
        {
            "vulkan-preview" => workflow.Preview(SteamRoot, Options, AsiSourceRoot),
            "vulkan-install" => workflow.Install(SteamRoot, Options!, ReviewToken!, ReShadeZip!, LoaderZip!, Addon!, ConfirmedOffline, AsiSourceRoot),
            "vulkan-inventory" => new { AppId = 1174180, Inventory = workflow.Inventory(SteamRoot) },
            "vulkan-config-init" => new { Path = workflow.InitializeSettings(SteamRoot, ConfirmedOffline) },
            "vulkan-launch" => await workflow.LaunchAsync(SteamRoot, Options!, ConfirmedOffline),
            "vulkan-resume" => workflow.Resume(SteamRoot, ConfirmedOffline),
            "vulkan-remove" => workflow.Remove(SteamRoot, ConfirmedOffline),
            _ => throw new InvalidOperationException("Unknown Vulkan profile command.")
        };
    }

    internal static void PrintUsage()
    {
        Console.Error.WriteLine("       profile vulkan-preview --steam-root <path> [--steam-options <current string>] --json");
        Console.Error.WriteLine("       profile vulkan-install --steam-root <path> --steam-options <current string> --review-token <token>");
        Console.Error.WriteLine("           --reshade-zip <file> --loader-zip <file> --renodx-addon <file> --confirm-offline --json");
        Console.Error.WriteLine("       profile vulkan-config-init|vulkan-resume|vulkan-remove --steam-root <path> --confirm-offline --json");
        Console.Error.WriteLine("       profile vulkan-launch --steam-root <path> --steam-options <current string> --confirm-offline --json");
        Console.Error.WriteLine("       profile vulkan-inventory --steam-root <path> --json");
        Console.Error.WriteLine("       vulkan-preview and vulkan-install: [--keep-asi-from <approved source directory>]");
    }
}
