using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using RHI.Linux.Profiles;
using RHI.Shared.Tests;
using RenoDXCommander.Services;
using Xunit;
using static RHI.Linux.Tests.TransactionFixtureProcess;

namespace RHI.Linux.Tests;

public sealed class Rdr2VulkanAssetsTests
{
    private const string Member = "Runtime/x64/vulkan-1.dll";

    [Fact]
    public void LayerUsesAnAdjacentDllAndRequiresExplicitProcessActivation()
    {
        using var manifest = JsonDocument.Parse(Rdr2VulkanAssets.CreateManifest());
        var layer = manifest.RootElement.GetProperty("layer");
        Assert.Equal(@".\ReShade64.dll", layer.GetProperty("library_path").GetString());
        var activation = Assert.Single(layer.GetProperty("enable_environment").EnumerateObject());
        Assert.Equal(Rdr2VulkanAssets.ActivationVariable, activation.Name);
        Assert.Equal("1", activation.Value.GetString());
        Assert.Equal("1", layer.GetProperty("disable_environment").GetProperty("DISABLE_VK_LAYER_reshade_2").GetString());
    }

    [Fact]
    public void ChecksExactPinnedMemberWithoutConfusingTheX86Sibling()
    {
        byte[] image = Dll(true);
        var zip = Archive((Member, image), ("Runtime/x86/vulkan-1.dll", Dll(false)));
        var result = Rdr2VulkanAssets.VerifyArchive(new MemoryStream(zip), Pin(zip), Member, PinDll(image));
        Assert.Equal(Hash(zip), result.Sha256);
        Assert.Equal(new ProfileFile("vulkan-1.dll", Hash(image), image.Length), result.Dll);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RejectsWrongOrCaseAmbiguousMembers(bool wrongPath)
    {
        byte[] image = Dll(true);
        var zip = wrongPath ? Archive(("nested/" + Member, image))
            : Archive((Member, image), (Member.ToUpperInvariant(), image));
        Assert.Throws<InvalidDataException>(() =>
            Rdr2VulkanAssets.VerifyArchive(new MemoryStream(zip), Pin(zip), Member, PinDll(image)));
    }

    [Fact]
    public void RejectsAlteredArchiveWrongExpandedSizeAndWrongArchitecture()
    {
        byte[] x86 = Dll(false);
        var zip = Archive((Member, x86));
        var pin = Pin(zip);
        var dll = PinDll(x86);
        Assert.Throws<InvalidDataException>(() =>
            Rdr2VulkanAssets.VerifyArchive(new MemoryStream(zip), pin, Member, dll));
        Assert.Throws<InvalidDataException>(() =>
            Rdr2VulkanAssets.VerifyArchive(new MemoryStream(zip), pin, Member, dll with { Size = dll.Size + 1 }));
        zip[^1] ^= 0xff;
        Assert.Throws<InvalidDataException>(() =>
            Rdr2VulkanAssets.VerifyArchive(new MemoryStream(zip), pin, Member, dll));
    }

    private static ArtifactPin Pin(byte[] zip) => new(new("https://example.invalid/runtime.zip"), zip.Length, Hash(zip));
    private static DllPin PinDll(byte[] image) => new("vulkan-1.dll", image.Length, Hash(image), MachineType.x64);

    private static byte[] Dll(bool x64)
    {
        byte[] pe = SharedCoreTests.MakePe(x64, "kernel32.dll");
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(0x96), 0x2002); // executable image + DLL
        return pe;
    }

    private static byte[] Archive(params (string Name, byte[] Bytes)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in files)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(bytes);
            }
        return buffer.ToArray();
    }
}
