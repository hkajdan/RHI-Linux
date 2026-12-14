using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

/// <summary>OptiScaler proxy naming and ReShade coexistence rules, without filesystem effects.</summary>
public static class OptiScalerProxyRules
{
    public const string DefaultDllName = "dxgi.dll";
    public const string ReShadeCoexistName = "ReShade64.dll";

    public static IReadOnlyList<string> SupportedDllNames { get; } = Array.AsReadOnly<string>(
    [
        DefaultDllName, "winmm.dll", "d3d11.dll", "d3d12.dll", "dbghelp.dll",
        "version.dll", "wininet.dll", "winhttp.dll"
    ]);

    public static string DefaultFor(GraphicsApiType api) =>
        api == GraphicsApiType.Vulkan ? "winmm.dll" : DefaultDllName;

    // Preserve the upstream convention: the exact default name allows automatic selection.
    public static string Resolve(string effectiveName, GraphicsApiType api) =>
        effectiveName == DefaultDllName ? DefaultFor(api) : effectiveName;

    public static bool HasProxyConflict(string existingName, string optiScalerName) =>
        existingName.Equals(optiScalerName, StringComparison.OrdinalIgnoreCase);

    // This is a naming decision only. A deployment must verify ownership and destination separately.
    public static bool NeedsReShadeRename(string currentName, string optiScalerName) =>
        HasProxyConflict(currentName, optiScalerName)
        && !currentName.Equals(ReShadeCoexistName, StringComparison.OrdinalIgnoreCase);
}
