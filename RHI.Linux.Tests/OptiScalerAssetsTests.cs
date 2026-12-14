using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using RHI.Linux.Profiles;
using RHI.Shared.Tests;
using RenoDXCommander.Services;
using Xunit;

namespace RHI.Linux.Tests;

public sealed class OptiScalerAssetsTests
{
    private const string DllName = "OptiScaler.dll";
    private const string IniName = "OptiScaler.ini";
    private static readonly byte[] Ini = "[inputs]\n"u8.ToArray();

    [Fact]
    public async Task VerifiesOnlyTheTwoPinnedRootMembers()
    {
        byte[] dll = MakeDll();
        byte[] archive = Pack((DllName, dll), (IniName, Ini), ("setup_linux.sh", "not executed"u8.ToArray()));
        await Verify(archive, Pin(archive), PinDll(dll), PinIni());
    }

    [Theory]
    [InlineData("nested/OptiScaler.dll", false)]
    [InlineData("OPTISCALER.DLL", false)]
    [InlineData("nested/OptiScaler.ini", true)]
    [InlineData("OPTISCALER.INI", true)]
    public async Task RefusesAmbiguousMembers(string duplicate, bool config)
    {
        byte[] dll = MakeDll();
        byte[] archive = Pack((DllName, dll), (IniName, Ini), (duplicate, config ? Ini : dll));
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(archive, Pin(archive), PinDll(dll), PinIni()));
    }

    [Fact]
    public async Task RefusesNestedOnlyAndChecksMemberSizeHashAndArchitecture()
    {
        byte[] dll = MakeDll();
        byte[] nested = Pack((DllName, dll), ("nested/" + IniName, Ini));
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(nested, Pin(nested), PinDll(dll), PinIni()));

        byte[] archive = Pack((DllName, dll), (IniName, Ini));
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(archive, Pin(archive), PinDll(dll),
            PinIni() with { Size = Ini.Length + 1 }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(archive, Pin(archive), PinDll(dll),
            PinIni() with { Sha256 = Hash("bad"u8.ToArray()) }));

        byte[] x86 = MakeDll(false);
        byte[] incorrectPe = Pack((DllName, x86), (IniName, Ini));
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(incorrectPe, Pin(incorrectPe), PinDll(x86), PinIni()));
    }

    [Fact]
    public async Task RefusesModifiedOrTruncatedArchiveBeforeParsing()
    {
        byte[] dll = MakeDll();
        byte[] archive = Pack((DllName, dll), (IniName, Ini));
        var pin = Pin(archive);
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(archive[..^1], pin, PinDll(dll), PinIni()));
        archive[^1] ^= 0xff;
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(archive, pin, PinDll(dll), PinIni()));
    }

    private static async Task Verify(byte[] archive, ArtifactPin pin, DllPin dll, ProfileFile ini)
    {
        using var buffer = new MemoryStream(archive);
        await OptiScalerAssets.VerifyArchiveAsync(buffer, pin, dll, ini, CancellationToken.None);
    }

    private static ArtifactPin Pin(byte[] archive) => new(new("https://example.invalid/optiscaler.7z"), archive.Length, Hash(archive));
    private static DllPin PinDll(byte[] dll) => new(DllName, dll.Length, Hash(dll), MachineType.x64);
    private static ProfileFile PinIni() => new(IniName, Hash(Ini), Ini.Length);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] MakeDll(bool x64 = true)
    {
        byte[] pe = SharedCoreTests.MakePe(x64, "kernel32.dll");
        BinaryPrimitives.WriteUInt16LittleEndian(pe.AsSpan(0x96), 0x2002);
        return pe;
    }

    private static byte[] Pack(params (string Name, byte[] Contents)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, contents) in files)
            {
                using var output = zip.CreateEntry(name).Open();
                output.Write(contents);
            }
        return buffer.ToArray();
    }
}
