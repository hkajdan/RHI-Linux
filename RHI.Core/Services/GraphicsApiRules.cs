using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

public static class GraphicsApiRules
{
    /// <summary>
    /// Parses a graphics API string from the manifest into a <see cref="GraphicsApiType"/>.
    /// Accepts values like "DX8", "DX9", "DX10", "DX11", "DX12", "Vulkan", "OpenGL".
    /// Returns <see cref="GraphicsApiType.Unknown"/> for unrecognized values.
    /// </summary>
    public static GraphicsApiType ParseApiString(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return GraphicsApiType.Unknown;

        return value.Trim().ToUpperInvariant() switch
        {
            "DX8"    => GraphicsApiType.DirectX8,
            "DX9"    => GraphicsApiType.DirectX9,
            "DX10"   => GraphicsApiType.DirectX10,
            "DX11"   => GraphicsApiType.DirectX11,
            "DX12"   => GraphicsApiType.DirectX12,
            "VULKAN" => GraphicsApiType.Vulkan,
            "VLK"    => GraphicsApiType.Vulkan,
            "OPENGL" => GraphicsApiType.OpenGL,
            "OGL"    => GraphicsApiType.OpenGL,
            _        => GraphicsApiType.Unknown,
        };
    }
    /// <summary>
    /// Parses a comma-separated list of API tags (e.g. "DX12, VLK") into a set
    /// of GraphicsApiType values. Unknown tokens are silently ignored.
    /// Returns an empty set if the input is null/empty or contains no valid tokens.
    /// </summary>
    public static HashSet<GraphicsApiType> ParseApiStrings(string? value)
    {
        var result = new HashSet<GraphicsApiType>();
        if (string.IsNullOrWhiteSpace(value))
            return result;

        foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var api = ParseApiString(token);
            if (api != GraphicsApiType.Unknown)
                result.Add(api);
        }

        return result;
    }

    /// <summary>
    /// Returns the ReShade DLL filename implied by the game's detected graphics APIs,
    /// or <c>null</c> when the default <c>dxgi.dll</c> should be used.
    /// DX9 takes precedence over OpenGL if both are present.
    /// </summary>
    public static string? ResolveAutoReShadeFilename(IReadOnlySet<GraphicsApiType> detectedApis)
    {
        // DX11/DX12 take precedence — many games import d3d9.dll for legacy reasons
        // even though they primarily use DX11/DX12.
        if (detectedApis.Contains(GraphicsApiType.DirectX11) || detectedApis.Contains(GraphicsApiType.DirectX12))
            return null; // fall through to default dxgi.dll
        if (detectedApis.Contains(GraphicsApiType.DirectX9))
            return "d3d9.dll";
        if (detectedApis.Contains(GraphicsApiType.DirectX8))
            return "d3d8.dll";
        if (detectedApis.Count == 1 && detectedApis.Contains(GraphicsApiType.OpenGL))
            return "opengl32.dll";
        return null; // fall through to default dxgi.dll
    }
}
