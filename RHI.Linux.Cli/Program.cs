using System.Text.Json;
using System.Text.Json.Serialization;
using RHI.Linux;

string? steamRoot = args switch
{
    ["scan", "--steam-root", var root, "--json"] => root,
    ["scan", "--json", "--steam-root", var root] => root,
    _ => null
};

if (string.IsNullOrWhiteSpace(steamRoot) || steamRoot.StartsWith("--", StringComparison.Ordinal))
{
    Console.Error.WriteLine("Usage: scan --steam-root <path> --json");
    return 2;
}

SteamScanResult result;
try
{
    result = SteamScanner.Scan(steamRoot);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine($"Steam scan failed: {ex.Message}");
    return 1;
}

var options = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    WriteIndented = true
};
Console.WriteLine(JsonSerializer.Serialize(result, options));
return 0;
