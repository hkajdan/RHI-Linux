using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;
using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

public static class PeGraphicsApi
{
    private const int ImportReadSize = 65536;

    private static readonly Dictionary<string, GraphicsApiType> DllMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["d3d8.dll"]      = GraphicsApiType.DirectX8,
        ["d3d9.dll"]      = GraphicsApiType.DirectX9,
        ["d3d10.dll"]     = GraphicsApiType.DirectX10,
        ["d3d10_1.dll"]   = GraphicsApiType.DirectX10,
        ["d3d11.dll"]     = GraphicsApiType.DirectX11,
        ["d3d12.dll"]     = GraphicsApiType.DirectX12,
        ["vulkan-1.dll"]  = GraphicsApiType.Vulkan,
        ["opengl32.dll"]  = GraphicsApiType.OpenGL,
    };

    /// <summary>
    /// Priority order: higher value = higher priority.
    /// DX12 > Vulkan > DX11 > DX10 > OpenGL > DX9 > DX8.
    /// </summary>
    private static readonly Dictionary<GraphicsApiType, int> Priority = new()
    {
        [GraphicsApiType.DirectX12] = 7,
        [GraphicsApiType.Vulkan]    = 6,
        [GraphicsApiType.DirectX11] = 5,
        [GraphicsApiType.DirectX10] = 4,
        [GraphicsApiType.OpenGL]    = 3,
        [GraphicsApiType.DirectX9]  = 2,
        [GraphicsApiType.DirectX8]  = 1,
        [GraphicsApiType.Unknown]   = 0,
    };

    public sealed record Detection(GraphicsApiType Primary, IReadOnlySet<GraphicsApiType> All, bool DxgiInference);

    public static Detection Read(Stream stream)
    {
        using var reader = new PEReader(stream, PEStreamOptions.LeaveOpen);
        var headers = reader.PEHeaders;
        var pe = headers.PEHeader;
        if (pe is null || pe.ImportTableDirectory.RelativeVirtualAddress == 0)
            return new(GraphicsApiType.Unknown, new HashSet<GraphicsApiType>(), false);

        var regular = ReadImports(stream, headers, pe.ImportTableDirectory, 20, 12);
        var delayed = ReadImports(stream, headers, pe.DelayImportTableDirectory, 32, 4);
        var regularApis = regular.Where(DllMap.ContainsKey).Select(name => DllMap[name]).ToHashSet();
        var delayedApis = delayed.Where(DllMap.ContainsKey).Select(name => DllMap[name]).ToHashSet();
        var best = Best(regularApis);
        var dxgi = regular.Contains("dxgi.dll");
        bool inferred = dxgi && Priority[best] < Priority[GraphicsApiType.DirectX11];
        var primary = inferred
            ? GraphicsApiType.DirectX12
            : Priority[best] >= Priority[GraphicsApiType.DirectX11] ? best : Best(regularApis.Concat(delayedApis));

        // Preserve the upstream distinction: the all-APIs badge includes delay imports,
        // and does not infer a DX12 badge from DXGI if there is any explicit regular D3D import.
        var all = new HashSet<GraphicsApiType>(regularApis);
        if (dxgi && !regularApis.Any(api => api is >= GraphicsApiType.DirectX8 and <= GraphicsApiType.DirectX12))
            all.Add(GraphicsApiType.DirectX12);
        all.UnionWith(delayedApis);
        return new(primary, all, inferred);
    }

    private static GraphicsApiType Best(IEnumerable<GraphicsApiType> apis) =>
        apis.DefaultIfEmpty(GraphicsApiType.Unknown).MaxBy(api => Priority[api]);

    private static HashSet<string> ReadImports(Stream stream, PEHeaders headers, DirectoryEntry table, int stride, int nameOffset)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (table.RelativeVirtualAddress == 0 || table.Size < stride
            || !TryMap(stream, headers, table.RelativeVirtualAddress, out long offset, out int available))
            return names;

        var buffer = new byte[Math.Min(Math.Min(table.Size, available), ImportReadSize)];
        stream.Position = offset;
        int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        Span<byte> nameBuffer = stackalloc byte[256];
        for (int i = 0; i <= read - stride; i += stride)
        {
            int rva = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(i + nameOffset));
            if (rva == 0)
                break;
            // PE delay-import descriptors with absolute addresses are not evidence here.
            if (stride == 32 && (buffer[i] & 1) == 0)
                continue;
            if (!TryMap(stream, headers, rva, out var namePosition, out var nameSize))
                continue;
            stream.Position = namePosition;
            var bytes = nameBuffer[..Math.Min(nameBuffer.Length, nameSize)];
            int count = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            int end = bytes[..count].IndexOf((byte)0);
            if (end > 0)
                names.Add(Encoding.ASCII.GetString(bytes[..end]));
        }
        return names;
    }

    private static bool TryMap(Stream stream, PEHeaders headers, int rva, out long offset, out int available)
    {
        foreach (var section in headers.SectionHeaders)
        {
            long delta = (long)rva - section.VirtualAddress;
            if (section.PointerToRawData < 0 || delta < 0 || delta >= section.VirtualSize || delta >= section.SizeOfRawData)
                continue;
            offset = section.PointerToRawData + delta;
            long length = Math.Min(stream.Length - offset, section.SizeOfRawData - delta);
            if (length > 0)
            {
                available = (int)length;
                return true;
            }
        }
        offset = 0;
        available = 0;
        return false;
    }
}
