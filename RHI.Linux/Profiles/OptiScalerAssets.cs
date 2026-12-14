using RHI.Linux.Transactions;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

public sealed record OptiScalerAssetCheck(string Version, string Source, ulong AssetId, int ArchiveSize,
    string ArchiveSha256, ProfileFile ProxySource, ProfileFile ConfigTemplate, bool ProtonLoadingValidated);

/// <summary>Qualifies local copies of the pinned OptiScaler inputs. Does not install or run them.</summary>
public static class OptiScalerAssets
{
    private const string Version = "v0.9.5";
    private const ulong AssetId = 756098611;
    private static readonly ArtifactPin Archive = new(
        new($"https://github.com/optiscaler/OptiScaler/releases/download/{Version}/Optiscaler_0.9.5-final.20261116.7z"),
        70418897, "77e3ed76bed04e1fb32bacb5a72799ff172f3da22ed5231c0cf3e84fe6761662");
    private static readonly DllPin Dll = new("OptiScaler.dll", 26052912,
        "e2300905b2b7e6e14c8c4b02c0c555c4582fafc92a2e36e117ce027b7e259d59", MachineType.x64);
    private static readonly ProfileFile Ini = new("OptiScaler.ini",
        "4f3314dc1fc4ecad800b2ce99c2adf972eda3954504dc3a273487ddaab75924d", 47713);

    public static async Task<OptiScalerAssetCheck> VerifyAsync(string path, CancellationToken cancellation = default)
    {
        using var input = File.OpenRead(path);
        await VerifyArchiveAsync(input, Archive, Dll, Ini, cancellation);
        return new(Version, Archive.Url.AbsoluteUri, AssetId, Archive.Size, Archive.Sha256,
            new(Dll.FileName, Dll.Sha256, Dll.Size), Ini, ProtonLoadingValidated: false);
    }

    internal static async Task VerifyArchiveAsync(Stream input, ArtifactPin archive, DllPin dll, ProfileFile ini,
        CancellationToken cancellation)
    {
        const int maxArchiveSize = 80 * 1024 * 1024;
        const int maxIniSize = 128 * 1024;
        if (archive.Size is <= 0 or > maxArchiveSize || input.Length != archive.Size
            || dll.Size is <= 0 or > FileTransactionStore.MaxFileBytes || ini.Size is <= 0 or > maxIniSize)
            throw new InvalidDataException("Unexpected OptiScaler archive or member size.");

        // Snapshot the archive so 7-Zip sees exactly the same bytes we verify.
        var bytes = new byte[archive.Size];
        await input.ReadExactlyAsync(bytes, cancellation);
        if (input.ReadByte() != -1 || FileImage.Hash(bytes) != archive.Sha256)
            throw new InvalidDataException($"Size or SHA-256 mismatch for '{archive.Url}'.");

        var members = await SevenZipMember.ExtractRootMembersAsync(bytes,
            [(dll.FileName, dll.Size), (ini.Path, ini.Size)], cancellation);
        ProfileArtifacts.ValidateDll(dll, members[dll.FileName]);
        if (FileImage.Hash(members[ini.Path]) != ini.Sha256)
            throw new InvalidDataException($"SHA-256 mismatch for '{ini.Path}'.");
    }
}
