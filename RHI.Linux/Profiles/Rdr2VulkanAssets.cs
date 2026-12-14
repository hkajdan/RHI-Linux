using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using RHI.Linux.Transactions;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

public sealed record VulkanArchiveCheck(string Source, string Sha256, ProfileFile Dll);
public sealed record Rdr2VulkanAssetCheck(uint AppId, string ReShadeCommit, ulong ReShadeRun, VulkanArchiveCheck ReShade,
    VulkanArchiveCheck Loader, string AddonSource, ProfileFile RenoDx, bool ExperimentalProfileAvailable, bool Rdr2GameValidated);

/// <summary>Verifies and prepares the pinned inputs for the experimental RDR2 Vulkan profile.</summary>
public static class Rdr2VulkanAssets
{
    internal const string ActivationVariable = "RHI_VULKAN_RDR2";
    internal const uint AppId = Rdr2VulkanWorkflow.AppId;
    private const string Commit = "dc744a0c73d8a0b98e99e88199b9b341f0830833";
    private const ulong Run = 49179331790;
    private const string Runtime = "VulkanRT-X64-1.4.350.0-Components";
    private static readonly ArtifactPin ReShadeArchive = new(
        new($"https://nightly.link/crosire/reshade/actions/runs/{Run}/ReShade%20(64-bit).zip"),
        2519870, "61b9abc81ddfa8381df13264531f06c1c052067936cd9cbec464f85c30becbf7");
    private static readonly DllPin ReShadeDll = new("ReShade64.dll", 5704192,
        "ef60e2028591428f4f4e479e0cf0e866fe2801493e814b299756f9763073c210", MachineType.x64);
    private static readonly ArtifactPin LoaderArchive = new(
        new($"https://vulkan.lunarg.com/sdk/download/1.4.350.0/windows/{Runtime}.zip"),
        20034700, "23ce69f32cef3e2799617e2b1776cd0c71030d23a91f8375821cc40d76b185b9");
    private static readonly DllPin LoaderDll = new("vulkan-1.dll", 1740728,
        "0419974f00e82a3d619077ba414da265a774f8db9d45ad93bc1843f44b2c2c1f", MachineType.x64);
    private static readonly ArtifactPin Addon = new(
        new("https://github.com/mqhaji/renodx/releases/download/snapshot/renodx-rdr2vk.addon64"),
        4923904, "389f61de0bb1f8c7d2dfba981968a96706a8b6714ef308f31c35623619d789f3");
    private static readonly DllPin AddonDll = new("renodx-rdr2vk.addon64", Addon.Size, Addon.Sha256, MachineType.x64);

    private sealed record Payload(byte[] ReShade, byte[] Loader, byte[] Addon);

    public static Rdr2VulkanAssetCheck Verify(string reShadeZip, string loaderZip, string addon)
    {
        _ = Load(reShadeZip, loaderZip, addon);
        return new(AppId, Commit, Run, Describe(ReShadeArchive, ReShadeDll), Describe(LoaderArchive, LoaderDll),
            Addon.Url.AbsoluteUri, Describe(AddonDll), ExperimentalProfileAvailable: true, Rdr2GameValidated: false);
    }

    internal static TransactionResult ApplyVerified(FileTransactionStore store, TransactionScope scope,
        string reShadeZip, string loaderZip, string addon, string? asiRoot = null, string? asiSha256 = null)
    {
        var payload = Load(reShadeZip, loaderZip, addon);
        var manifest = CreateManifest();
        return store.ApplyPrepared(scope,
        [
            Prepare(ReShadeDll.FileName, payload.ReShade, ReShadeDll.Sha256),
            Prepare(LoaderDll.FileName, payload.Loader, LoaderDll.Sha256),
            Prepare(AddonDll.FileName, payload.Addon, AddonDll.Sha256),
            Prepare(WineVulkanRegistration.ManifestName, manifest, FileImage.Hash(manifest))
        ], new(AppId, $"nightly {Commit[..8]}", ReShadeArchive.Sha256)
        {
            PreservedAsiRoot = asiRoot,
            PreservedAsiSha256 = asiSha256
        }, registerWineVulkanLayer: true);
    }

    internal static ProfileFile[] DescribeTargets() =>
    [
        Describe(ReShadeDll), Describe(LoaderDll), Describe(AddonDll),
        DescribeManifest(CreateManifest())
    ];

    private static ProfileFile DescribeManifest(byte[] bytes) =>
        new(WineVulkanRegistration.ManifestName, FileImage.Hash(bytes), bytes.Length);

    internal static byte[] CreateManifest()
    {
        using var template = typeof(Rdr2VulkanAssets).Assembly.GetManifestResourceStream("RHI.Linux.ReShade64.json")
            ?? throw new InvalidDataException("Missing the shared ReShade layer template.");
        var manifest = JsonNode.Parse(template);
        if (manifest is not JsonObject || manifest["layer"] is not JsonObject layer
            || (string?)layer["name"] != "VK_LAYER_reshade" || (string?)layer["type"] != "GLOBAL"
            || (string?)layer["library_path"] != @".\ReShade64.dll")
            throw new InvalidDataException("Unexpected ReShade layer template.");
        layer["enable_environment"] = new JsonObject { [ActivationVariable] = "1" };
        return JsonSerializer.SerializeToUtf8Bytes(manifest);
    }

    private static PreparedTransactionFile Prepare(string name, byte[] bytes, string sha256) =>
        new(name, bytes.Length, sha256, () => new MemoryStream(bytes, writable: false));

    private static Payload Load(string reShadeZip, string loaderZip, string addon)
    {
        using var reshadeInput = File.OpenRead(reShadeZip);
        using var loaderInput = File.OpenRead(loaderZip);
        using var addonInput = File.OpenRead(addon);
        var reshade = ExtractArchive(reshadeInput, ReShadeArchive, ReShadeDll.FileName, ReShadeDll);
        var loader = ExtractArchive(loaderInput, LoaderArchive, $"{Runtime}/x64/{LoaderDll.FileName}", LoaderDll);
        if (addonInput.Length != AddonDll.Size)
            throw new InvalidDataException($"Invalid size for '{Addon.Url}'.");
        byte[] image = new byte[AddonDll.Size];
        addonInput.ReadExactly(image);
        if (addonInput.ReadByte() != -1)
            throw new InvalidDataException($"Unexpected trailing data in '{Addon.Url}'.");
        ProfileArtifacts.ValidateDll(AddonDll, image);
        return new(reshade, loader, image);
    }

    internal static VulkanArchiveCheck VerifyArchive(Stream zip, ArtifactPin pin, string member, DllPin dll)
    {
        _ = ExtractArchive(zip, pin, member, dll);
        return Describe(pin, dll);
    }

    private static byte[] ExtractArchive(Stream zip, ArtifactPin pin, string member, DllPin dll)
    {
        // Copy exactly the pinned bytes before parsing, so extraction uses the same image that was hashed.
        const int maxArchiveBytes = 24 * 1024 * 1024;
        if (pin.Size is <= 0 or > maxArchiveBytes || zip.Length != pin.Size || dll.Size is <= 0 or > FileTransactionStore.MaxFileBytes)
            throw new InvalidDataException($"Invalid size for '{pin.Url}' or its pinned member.");
        byte[] bytes = new byte[pin.Size];
        zip.ReadExactly(bytes);
        if (zip.ReadByte() != -1 || FileImage.Hash(bytes) != pin.Sha256)
            throw new InvalidDataException($"Size or SHA-256 mismatch for '{pin.Url}'.");

        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        var matches = archive.Entries.Where(entry => entry.FullName.Equals(member, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length != 1 || matches[0].FullName != member || matches[0].Length != dll.Size)
            throw new InvalidDataException($"Expected one exact '{member}' with the approved expanded size in '{pin.Url}'.");
        byte[] image = new byte[dll.Size];
        using var input = matches[0].Open();
        input.ReadExactly(image);
        if (input.ReadByte() != -1)
            throw new InvalidDataException($"Invalid expanded size for '{member}'.");
        ProfileArtifacts.ValidateDll(dll, image);
        return image;
    }

    private static VulkanArchiveCheck Describe(ArtifactPin pin, DllPin dll) =>
        new(pin.Url.AbsoluteUri, pin.Sha256, Describe(dll));

    private static ProfileFile Describe(DllPin dll) => new(dll.FileName, dll.Sha256, dll.Size);
}
