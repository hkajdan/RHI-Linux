using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RenoDXCommander.Models;
using RenoDXCommander.Services;

namespace RHI.Linux;

public sealed record CatalogVerification(string CatalogCommit, string CatalogSha256, int CatalogVersion);

public static class PlanningCatalog
{
    internal const int MaxManifestBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly JsonSerializerOptions LockOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false
    };
    private sealed record Pin(string Commit, string Sha256);

    internal sealed record Snapshot(RemoteManifest Manifest, string Sha256, string? Commit);

    internal static Snapshot Load(string? localPath)
    {
        if (localPath is not null)
        {
            using var local = File.OpenRead(localPath);
            return Parse(ReadBounded(local, MaxManifestBytes), null);
        }

        using var locked = OpenResource("manifest.lock.json");
        using var manifest = OpenResource("manifest.json");
        return Parse(ReadBounded(manifest, MaxManifestBytes), ReadPin(locked));
    }

    public static async Task<CatalogVerification> VerifyRemoteAsync(HttpClient client, Stream lockFile)
    {
        var pin = ReadPin(lockFile);
        var uri = $"https://raw.githubusercontent.com/RankFTW/RHI/{pin.Commit}/manifest.json";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxManifestBytes)
            throw new InvalidDataException("Game catalog exceeds the size limit.");
        using var body = await response.Content.ReadAsStreamAsync(timeout.Token);
        byte[] buffer = new byte[MaxManifestBytes + 1];
        int length = await body.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
        if (length > MaxManifestBytes)
            throw new InvalidDataException("Game catalog exceeds the size limit.");

        var snapshot = Parse(buffer.AsSpan(0, length), pin);
        return new(pin.Commit, snapshot.Sha256, snapshot.Manifest.Version);
    }

    private static Stream OpenResource(string name) =>
        typeof(PlanningCatalog).Assembly.GetManifestResourceStream("RHI.Linux.Catalog." + name)
        ?? throw new InvalidDataException($"Missing bundled catalog resource: {name}.");

    private static Pin ReadPin(Stream stream)
    {
        var pin = JsonSerializer.Deserialize<Pin>(ReadBounded(stream, 4096), LockOptions);
        if (pin is null || !IsLowerHex(pin.Commit, 40) || !IsLowerHex(pin.Sha256, 64))
            throw new FormatException("Expected a catalog lock with a full commit and SHA-256 in lowercase hex.");
        return pin;
    }

    private static bool IsLowerHex(string? value, int length) =>
        value?.Length == length && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static Snapshot Parse(ReadOnlySpan<byte> bytes, Pin? pin)
    {
        string digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (pin is not null && digest != pin.Sha256)
            throw new InvalidDataException("Game catalog SHA-256 does not match the lock.");
        string json = Utf8.GetString(bytes);
        if (json.StartsWith('\uFEFF'))
            json = json[1..];
        return new(ManifestCatalog.ReadForPlanning(json), digest, pin?.Commit);
    }

    private static ReadOnlySpan<byte> ReadBounded(Stream stream, int limit)
    {
        byte[] buffer = new byte[limit + 1];
        int length = stream.ReadAtLeast(buffer, buffer.Length, false);
        if (length > limit)
            throw new InvalidDataException("Game catalog or lock exceeds the size limit.");
        return buffer.AsSpan(0, length);
    }
}
