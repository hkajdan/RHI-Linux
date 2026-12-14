using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RHI.Linux;
using RenoDXCommander.Models;
using RenoDXCommander.Services;

var json = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    WriteIndented = true
};

try
{
    if (args is ["discover", "--json"])
    {
        Console.WriteLine(JsonSerializer.Serialize(await SteamDiscovery.DiscoverAsync(), json));
        return 0;
    }

    string? scanRoot = args switch
    {
        ["scan", "--steam-root", var root, "--json"] => root,
        ["scan", "--json", "--steam-root", var root] => root,
        _ => null
    };
    if (HasValue(scanRoot))
    {
        Console.WriteLine(JsonSerializer.Serialize(SteamScanner.Scan(scanRoot!), json));
        return 0;
    }

    if (ParsePlan(args) is { } request)
    {
        var plan = SteamPlanner.Plan(request);
        Console.WriteLine(JsonSerializer.Serialize(plan, json));
        return plan.Refusals.Count == 0 ? 0 : 3;
    }

    if (args is ["catalog", "verify", "--lock", var lockPath, "--json"] && HasValue(lockPath))
    {
        using var candidateLock = File.OpenRead(lockPath);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var result = await PlanningCatalog.VerifyRemoteAsync(http, candidateLock);
        Console.WriteLine(JsonSerializer.Serialize(result, json));
        return 0;
    }

    if (args is ["profile", "verify-vulkan-assets", "--reshade-zip", var reshadeZip,
            "--loader-zip", var loaderZip, "--renodx-addon", var addonFile, "--json"]
        && HasValue(reshadeZip) && HasValue(loaderZip) && HasValue(addonFile))
    {
        Console.WriteLine(JsonSerializer.Serialize(RHI.Linux.Profiles.Rdr2VulkanAssets.Verify(reshadeZip, loaderZip, addonFile), json));
        return 0;
    }

    if (args is ["profile", "verify-optiscaler-assets", "--archive", var optiScalerArchive, "--json"]
        && HasValue(optiScalerArchive))
    {
        var result = await RHI.Linux.Profiles.OptiScalerAssets.VerifyAsync(optiScalerArchive);
        Console.WriteLine(JsonSerializer.Serialize(result, json));
        return 0;
    }

    if (VulkanProfileCommand.Parse(args) is { } vulkan)
    {
        Console.WriteLine(JsonSerializer.Serialize(await vulkan.ExecuteAsync(), json));
        return 0;
    }

    if (ProfileCommand.Parse(args) is { } profile)
    {
        var result = await profile.ExecuteAsync();
        Console.WriteLine(JsonSerializer.Serialize(result, json));
        return result is IReadOnlyList<RHI.Linux.Profiles.ProfileUpdateOutcome> outcomes
            && outcomes.Any(outcome => outcome.Error is not null) ? 1 : 0;
    }
}
catch (RHI.Linux.Transactions.TransactionRefusedException ex)
{
    Console.Error.WriteLine($"Profile refused: {ex.Message}");
    return 3;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException
    or JsonException or InvalidDataException or HttpRequestException or BadImageFormatException
    or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
{
    var action = args.FirstOrDefault() switch
    {
        "scan" => "Steam scan", "discover" => "Steam discovery", "profile" => "Profile",
        "catalog" => "Catalog verification", _ => "Plan"
    };
    Console.Error.WriteLine($"{action} failed: {ex.Message}");
    return 1;
}

Console.Error.WriteLine("Usage: discover --json");
Console.Error.WriteLine("       scan --steam-root <path> --json");
Console.Error.WriteLine("       plan --steam-root <path> --appid <id> --json");
Console.Error.WriteLine("            [--catalog <file>] [--library <path>] [--exe <path>] [--api DX11|DX12] [--mod reshade|renodx|optiscaler]");
Console.Error.WriteLine("       catalog verify --lock <file> --json");
ProfileCommand.PrintUsage();
VulkanProfileCommand.PrintUsage();
return 2;

static bool HasValue(string? value) => !string.IsNullOrWhiteSpace(value)
    && !value.StartsWith("--", StringComparison.Ordinal);

static SteamPlanRequest? ParsePlan(string[] args)
{
    if (args.Length == 0 || args[0] != "plan")
        return null;
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 1; i < args.Length; i++)
    {
        var key = args[i];
        if (key == "--json")
        {
            if (!options.TryAdd(key, ""))
                return null;
        }
        else if (key is not ("--steam-root" or "--appid" or "--catalog" or "--library" or "--exe" or "--api" or "--mod")
                 || ++i >= args.Length || !HasValue(args[i]) || !options.TryAdd(key, args[i]))
            return null;
    }

    var mod = options.GetValueOrDefault("--mod");
    if (!options.ContainsKey("--json") || !options.TryGetValue("--steam-root", out var root)
        || mod is not (null or "reshade" or "renodx" or "optiscaler")
        || !uint.TryParse(options.GetValueOrDefault("--appid"), NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == 0)
        return null;
    GraphicsApiType? api = null;
    if (options.TryGetValue("--api", out var apiName))
    {
        api = GraphicsApiRules.ParseApiString(apiName);
        if (api is not (GraphicsApiType.DirectX11 or GraphicsApiType.DirectX12))
            return null;
    }
    return new(root, id, options.GetValueOrDefault("--catalog"), options.GetValueOrDefault("--library"),
        options.GetValueOrDefault("--exe"), api, mod switch
        {
            "renodx" => PlanMod.RenoDx,
            "optiscaler" => PlanMod.OptiScaler,
            _ => PlanMod.ReShade,
        });
}
