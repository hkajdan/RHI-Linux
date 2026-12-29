using RenoDXCommander.Models;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

internal sealed record ArtifactPin(Uri Url, int Size, string Sha256);
internal sealed record DllPin(string FileName, int Size, string Sha256, MachineType Machine);
internal sealed record RenoDxProfile(uint AppId, string Name, string Executable, GraphicsApiType Api,
    string Proxy, ArtifactPin Installer, DllPin ReShade, ArtifactPin Addon, DllPin RenoDx, string? RequiredGameArgument = null,
    string ReShadeVersion = ProfileCatalog.ReShadeVersion, int? OverlayKey = null);

internal static class ProfileCatalog
{
    internal const string ReShadeVersion = "6.9.0";
    private static readonly ArtifactPin Installer = new(
        new("https://reshade.me/downloads/ReShade_Setup_6.9.0_Addon.exe"), 4436008,
        "838cff900d7a3f43825ec53bdeb48cf16db0583096005b05d144f0336312bddc");
    private static readonly DllPin ReShade64 = new("ReShade64.dll", 5761536,
        "3077d9683d2a567dc86c2d936d817b6e9cb7bdd31f060eb8223f6abd6addc75b", MachineType.x64);

    public static RenoDxProfile Get(uint appId) =>
        Find(appId) ?? throw new InvalidDataException("This AppID has no approved profile.");

    internal static RenoDxProfile? Find(uint appId) => FindS06(appId) ?? FindS08(appId);

    internal static RenoDxProfile? FindS08(uint appId) => appId switch
    {
        2668510 => new(2668510, "Red Dead Redemption (DX12, single-player only)", "RDR.exe",
            GraphicsApiType.DirectX12, "dxgi.dll", Installer,
            ReShade64,
            new(new("https://mqhaji.github.io/renodx/renodx-rdr1.addon64"),
                2060288, "1a773b4379194016dd57366e7f02fc34307263a55459a17d92c1c301284ea081"),
            new("renodx-rdr1.addon64", 2060288, "1a773b4379194016dd57366e7f02fc34307263a55459a17d92c1c301284ea081",
                MachineType.x64), OverlayKey: 35),
        _ => null
    };

    // Keep these original pins readable for pre-S07 journals without an AppID or version stamp.
    internal static RenoDxProfile? FindS06(uint appId) => appId switch
    {
        220240 => new(220240, "Far Cry 3 (DX11, single-player only)", "bin/farcry3_d3d11.exe",
            GraphicsApiType.DirectX11, "dxgi.dll", Installer,
            new("ReShade32.dll", 4502528, "e1225ed83ba10bdc7f0e4fbded28fbfe514eb8f57da7b1b86b88b1d6a962f67f", MachineType.I386),
            new(new("https://renodx.com/renodx-duniaengine.addon32"), 5501440, "c64e0239315d93d92409b80fb00fc6237874ff3f9b072b4f3420f46e5af75ffd"),
            new("renodx-duniaengine.addon32", 5501440, "c64e0239315d93d92409b80fb00fc6237874ff3f9b072b4f3420f46e5af75ffd", MachineType.I386)),
        1462040 => new(1462040, "FINAL FANTASY VII REMAKE INTERGRADE", "End/Binaries/Win64/ff7remake_.exe",
            GraphicsApiType.DirectX12, "dxgi.dll", Installer,
            ReShade64,
            new(new("https://renodx.com/renodx-ff7remake.addon64"), 2893312, "e3536164367dec23f0a54a402b093e19b3dbf9874f012c78e4b2a4f215b91b44"),
            new("renodx-ff7remake.addon64", 2893312, "e3536164367dec23f0a54a402b093e19b3dbf9874f012c78e4b2a4f215b91b44", MachineType.x64)),
        1771300 => new(1771300, "Kingdom Come: Deliverance II", "Bin/Win64MasterMasterSteamPGO/KingdomCome.exe",
            GraphicsApiType.DirectX12, "dxgi.dll", Installer,
            ReShade64,
            new(new("https://renodx.com/renodx-kingdomcome2.addon64"), 2220032, "a2a1c37fbfde8f0e3d11c5c07b60118d211959ae32e4123b474dfc1492b55db3"),
            new("renodx-kingdomcome2.addon64", 2220032, "a2a1c37fbfde8f0e3d11c5c07b60118d211959ae32e4123b474dfc1492b55db3", MachineType.x64)),
        632360 => new(632360, "Risk of Rain 2 (DX11, single-player only)", "Risk of Rain 2.exe",
            GraphicsApiType.DirectX11, "dxgi.dll", Installer,
            ReShade64,
            new(new("https://notvoosh.github.io/renodx/renodx-unityengine.addon64"), 155663360, "498544ea30a74fe2c5638912206237d4c6c60264441a002c034540728f254dde"),
            new("renodx-unityengine.addon64", 155663360, "498544ea30a74fe2c5638912206237d4c6c60264441a002c034540728f254dde", MachineType.x64),
            "-force-d3d11"),
        _ => null
    };
}
