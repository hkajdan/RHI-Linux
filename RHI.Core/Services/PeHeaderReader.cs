using System.Buffers.Binary;

namespace RenoDXCommander.Services;

/// <summary>PE machine architecture values from the COFF header.</summary>
public enum MachineType : ushort
{
    Native  = 0x0000,
    I386    = 0x014C,
    Itanium = 0x0200,
    x64     = 0x8664,
}

public static class PeHeaderReader
{
    // Match the Windows service's inexpensive, bounded COFF probe.
    public static MachineType ReadMachine(Stream stream)
    {
        Span<byte> header = stackalloc byte[4096];
        int length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (length < 0x40 || !header.StartsWith("MZ"u8))
            return MachineType.Native;
        int offset = BinaryPrimitives.ReadInt32LittleEndian(header[0x3c..]);
        if (offset < 0x40 || offset > length - 6 || !header.Slice(offset, 4).SequenceEqual("PE\0\0"u8))
            return MachineType.Native;
        return (MachineType)BinaryPrimitives.ReadUInt16LittleEndian(header[(offset + 4)..]);
    }
}
