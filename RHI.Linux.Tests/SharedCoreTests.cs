using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using RenoDXCommander.Models;
using RenoDXCommander.Services;
using Xunit;

namespace RHI.Shared.Tests;

public sealed class SharedCoreTests
{
    internal static string CatalogPath => Path.Combine(AppContext.BaseDirectory, "Fixtures", "manifest-2.9.6.9.json");

    [Fact]
    public void ReadsPinnedStableCatalogAndUsesItsCaseInsensitiveRules()
    {
        var bytes = File.ReadAllBytes(CatalogPath);
        Assert.Equal("7f05700950f75467ba94da315ef5c05d5399e9ff2c53ea2f3f9161bbe6a26615",
            Convert.ToHexStringLower(SHA256.HashData(bytes)));
        var catalog = ManifestCatalog.ReadForPlanning(Encoding.UTF8.GetString(bytes));
        Assert.Equal("d3d11.dll", catalog.DllNameOverrides!["guild wars 2"].ReShade);
        var decision = ModPlanRules.Evaluate(catalog, "guild wars 2", MachineType.x64, Dx11(), null, PlanMod.ReShade);
        Assert.Equal(GraphicsApiType.DirectX11, decision.Api);
        Assert.Equal("d3d11.dll", decision.ProxyName);
        Assert.Empty(decision.Refusals);
    }

    [Fact]
    public void RenoDxIsOnlyProposedWhenThePinnedCatalogProvidesAnExplicitSnapshot()
    {
        var catalog = ManifestCatalog.ReadForPlanning(File.ReadAllText(CatalogPath));
        var direct = ModPlanRules.Evaluate(catalog, "ace combat™7: skies unknown", MachineType.x64, Dx11(), null, PlanMod.RenoDx);
        Assert.Equal("https://marat569.github.io/renodx/renodx-ue-extended.addon64", direct.RenoDxSnapshot);
        var missing = ModPlanRules.Evaluate(catalog, "No Catalog Mod", MachineType.x64, Dx11(), null, PlanMod.RenoDx);
        Assert.Null(missing.RenoDxSnapshot);
        Assert.Contains("no-catalog-renodx-snapshot", missing.Refusals);
    }

    [Fact]
    public void IgnoresOptionalUnknownFieldsButRefusesUnknownRequiredFormat()
    {
        var catalog = ManifestCatalog.ReadForPlanning("""{"version":"2","futureOptional":{"feature":99}}""");
        Assert.Equal(2, catalog.Version);
        Assert.Throws<FormatException>(() => ManifestCatalog.ReadForPlanning("""{"version":3,"futureSemantics":true}"""));
        Assert.Throws<FormatException>(() => ManifestCatalog.ReadForPlanning("""{"futureOptional":true}"""));
        Assert.Throws<FormatException>(() =>
            ManifestCatalog.ReadForPlanning("""{"version":2,"requiredFields":["futureRequired"],"futureRequired":true}"""));
        Assert.Throws<FormatException>(() => ManifestCatalog.ReadForPlanning("""{"version":2,"requiredFields":["blacklist"]}"""));
        Assert.NotNull(ManifestCatalog.ReadForPlanning("""{"version":2,"requiredFields":["blacklist"],"blacklist":[]}"""));
        Assert.Throws<FormatException>(() =>
            ManifestCatalog.ReadForPlanning("""{"version":2,"RequiredFields":["futureRequired"]}"""));
        Assert.Throws<FormatException>(() =>
            ManifestCatalog.ReadForPlanning("""{"version":2,"requiredFields":[],"RequiredFields":["futureRequired"]}"""));
        Assert.Throws<FormatException>(() =>
            ManifestCatalog.ReadForPlanning("""{"version":2,"RequiredFields":["futureRequired"]}"""));
        Assert.Throws<FormatException>(() =>
            ManifestCatalog.ReadForPlanning("""{"version":2,"requiredFields":[],"RequiredFields":["futureRequired"]}"""));
    }

    [Theory]
    [InlineData(false, "d3d11.dll", null, MachineType.I386, GraphicsApiType.DirectX11, false)]
    [InlineData(true, "d3d12.dll", null, MachineType.x64, GraphicsApiType.DirectX12, false)]
    [InlineData(true, "dxgi.dll", null, MachineType.x64, GraphicsApiType.DirectX12, true)]
    [InlineData(true, "d3d11.dll", "d3d12.dll", MachineType.x64, GraphicsApiType.DirectX11, false)]
    public void ReadsSyntheticPeAndPreservesPrimaryVsDelayImports(bool x64, string regular, string? delayed,
        MachineType machine, GraphicsApiType primary, bool inferred)
    {
        using var stream = new MemoryStream(MakePe(x64, regular, delayed));
        Assert.Equal(machine, PeHeaderReader.ReadMachine(stream));
        stream.Position = 0;
        var graphics = PeGraphicsApi.Read(stream);
        Assert.Equal(primary, graphics.Primary);
        Assert.Equal(inferred, graphics.DxgiInference);
        Assert.Contains(primary, graphics.All);
        if (delayed is not null)
            Assert.Contains(GraphicsApiType.DirectX12, graphics.All);
    }

    [Fact]
    public void RequiresApiChoiceWhenThereAreTwoAndRefusesInvalidProxyOverride()
    {
        var catalog = ManifestCatalog.ReadForPlanning("""
            {"version":2,"graphicsApiOverrides":{"My Game":"DX11, DX12"},
            "dllNameOverrides":{"My Game":{"reshade":"../proxy.dll"}}}
            """);
        var ambiguous = ModPlanRules.Evaluate(catalog, "my game", MachineType.x64, Dx11(), null, PlanMod.ReShade);
        Assert.Contains("choose-api", ambiguous.Refusals);
        var chosen = ModPlanRules.Evaluate(catalog, "my game", MachineType.x64, Dx11(), GraphicsApiType.DirectX12, PlanMod.ReShade);
        Assert.Equal("user", chosen.ApiSource);
        Assert.Contains("catalog-proxy-name-invalid", chosen.Refusals);
        Assert.Null(chosen.ProxyName);
    }

    [Fact]
    public void ReShadePolicyRetainsLegacyNamesAndDx11Priority()
    {
        Assert.Equal("d3d9.dll", GraphicsApiRules.ResolveAutoReShadeFilename(
            new HashSet<GraphicsApiType> { GraphicsApiType.DirectX9, GraphicsApiType.OpenGL }));
        Assert.Null(GraphicsApiRules.ResolveAutoReShadeFilename(
            new HashSet<GraphicsApiType> { GraphicsApiType.DirectX11, GraphicsApiType.DirectX9 }));
    }

    [Fact]
    public void OptiScalerDoesNotTreatDxgiInferenceAsConfirmedDx12()
    {
        var catalog = ManifestCatalog.ReadForPlanning("""{"version":2}""");
        using var stream = new MemoryStream(MakePe(true, "dxgi.dll"));
        var imports = PeGraphicsApi.Read(stream);
        var inferred = ModPlanRules.Evaluate(catalog, "Fixture", MachineType.x64, imports, null, PlanMod.OptiScaler);
        Assert.Contains("optiscaler-confirm-dx12", inferred.Refusals);
        Assert.Null(inferred.ProxyName);

        var confirmed = ModPlanRules.Evaluate(catalog, "Fixture", MachineType.x64, imports,
            GraphicsApiType.DirectX12, PlanMod.OptiScaler);
        Assert.Empty(confirmed.Refusals);
        Assert.Equal("dxgi.dll", confirmed.ProxyName);
    }

    [Theory]
    [InlineData("dxgi.dll", GraphicsApiType.DirectX11, "dxgi.dll")]
    [InlineData("dxgi.dll", GraphicsApiType.DirectX12, "dxgi.dll")]
    [InlineData("dxgi.dll", GraphicsApiType.Vulkan, "winmm.dll")]
    [InlineData("version.dll", GraphicsApiType.Vulkan, "version.dll")]
    [InlineData("DXGI.DLL", GraphicsApiType.Vulkan, "DXGI.DLL")]
    public void OptiScalerProxyPreservesUpstreamSelection(string configured, GraphicsApiType api, string expected) =>
        Assert.Equal(expected, OptiScalerProxyRules.Resolve(configured, api));

    [Theory]
    [InlineData("DXGI.DLL", "dxgi.dll", true)]
    [InlineData("d3d12.dll", "dxgi.dll", false)]
    [InlineData("reshade64.dll", "ReShade64.dll", false)]
    public void OptiScalerOnlyRenamesReShadeForAProxyConflict(string existing, string target, bool expected) =>
        Assert.Equal(expected, OptiScalerProxyRules.NeedsReShadeRename(existing, target));

    [Fact]
    public void RejectsOutOfRangeCoffOffset()
    {
        byte[] bytes = MakePe(true, "d3d11.dll");
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3c), int.MaxValue);
        using var stream = new MemoryStream(bytes);
        Assert.Equal(MachineType.Native, PeHeaderReader.ReadMachine(stream));
        stream.Position = 0;
        Assert.Throws<BadImageFormatException>(() => PeGraphicsApi.Read(stream));
    }

    private static PeGraphicsApi.Detection Dx11() =>
        new(GraphicsApiType.DirectX11, new HashSet<GraphicsApiType> { GraphicsApiType.DirectX11 }, false);

    // Data-only PE images containing just the headers and one import section. Never executed.
    internal static byte[] MakePe(bool x64, string regular, string? delayed = null)
    {
        var bytes = new byte[0x400];
        void Word(int offset, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value);
        void Dword(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
        void Ascii(int offset, string value) => Encoding.ASCII.GetBytes(value).CopyTo(bytes, offset);

        Ascii(0, "MZ");
        Dword(0x3c, 0x80);
        Ascii(0x80, "PE");
        Word(0x84, x64 ? (ushort)0x8664 : (ushort)0x14c);
        Word(0x86, 1);
        ushort optionalSize = x64 ? (ushort)240 : (ushort)224;
        Word(0x94, optionalSize);
        Word(0x96, 2);
        const int opt = 0x98;
        Word(opt, x64 ? (ushort)0x20b : (ushort)0x10b);
        Dword(opt + 32, 0x1000);
        Dword(opt + 36, 0x200);
        Dword(opt + 56, 0x2000);
        Dword(opt + 60, 0x200);
        int directory = opt + (x64 ? 112 : 96);
        Dword(directory - 4, 16);
        Dword(directory + 8, 0x1000);
        Dword(directory + 12, 40);
        int section = opt + optionalSize;
        Ascii(section, ".idata");
        Dword(section + 8, 0x200);
        Dword(section + 12, 0x1000);
        Dword(section + 16, 0x200);
        Dword(section + 20, 0x200);
        Dword(0x20c, 0x1100);
        Ascii(0x300, regular);
        if (delayed is not null)
        {
            Dword(directory + 13 * 8, 0x1080);
            Dword(directory + 13 * 8 + 4, 64);
            Dword(0x280, 1); // delay descriptor uses RVAs
            Dword(0x284, 0x1160);
            Ascii(0x360, delayed);
        }
        return bytes;
    }
}
