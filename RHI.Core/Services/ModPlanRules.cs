using RenoDXCommander.Models;

namespace RenoDXCommander.Services;

public enum PlanMod { ReShade, RenoDx, OptiScaler }

public static class ModPlanRules
{
    public sealed record Decision(GraphicsApiType Api, string? ApiSource, IReadOnlyList<GraphicsApiType> ApiChoices,
        string? ProxyName, string? RenoDxSnapshot, IReadOnlyList<string> Risks, IReadOnlyList<string> Refusals);

    // Deliberately narrower than WinUI installation. No matching by approximate names.
    public static Decision Evaluate(RemoteManifest catalog, string gameName, MachineType machine,
        PeGraphicsApi.Detection imports, GraphicsApiType? userApi, PlanMod mod)
    {
        bool optiScaler = mod == PlanMod.OptiScaler;
        bool renoDx = mod == PlanMod.RenoDx;
        var refusals = new List<string>();
        var risks = new List<string>();
        if (machine is not (MachineType.I386 or MachineType.x64))
            refusals.Add("unsupported-pe-machine");
        if (catalog.Blacklist?.Contains(gameName, StringComparer.OrdinalIgnoreCase) == true
            || catalog.BlacklistPrefixes?.Any(prefix => !string.IsNullOrEmpty(prefix)
                && gameName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) == true)
            refusals.Add("catalog-blacklisted");
        if (catalog.ForceExternalOnly?.ContainsKey(gameName) == true)
            refusals.Add("catalog-external-only");
        if (catalog.GacSymlinkGames?.ContainsKey(gameName) == true)
            refusals.Add("catalog-gac-install");
        if (catalog.InstallWarnings?.TryGetValue(gameName, out var warnings) == true)
            foreach (var warning in warnings.OrderBy(w => w.Key, StringComparer.OrdinalIgnoreCase))
                if (warning.Key.Equals(optiScaler ? "optiscaler" : "reshade", StringComparison.OrdinalIgnoreCase)
                    || renoDx && warning.Key.Equals("renodx", StringComparison.OrdinalIgnoreCase))
                    risks.Add($"catalog-warning: {warning.Value}");

        var choices = imports.All.ToHashSet();
        if (imports.Primary != GraphicsApiType.Unknown)
            choices.Add(imports.Primary);
        string source = imports.DxgiInference ? "pe-dxgi-inference" : "pe-imports";
        if (catalog.GraphicsApiOverrides?.TryGetValue(gameName, out var configured) == true)
        {
            source = "catalog";
            var parsed = (configured ?? "").Split(',').Select(GraphicsApiRules.ParseApiString).ToArray();
            if (parsed.Contains(GraphicsApiType.Unknown))
                refusals.Add("catalog-api-unknown");
            choices = parsed.Where(a => a != GraphicsApiType.Unknown).ToHashSet();
        }
        else if (imports.DxgiInference)
            risks.Add("dxgi-import-does-not-confirm-d3d12");

        GraphicsApiType api = GraphicsApiType.Unknown;
        if (userApi is { } selected)
        {
            if (choices.Count > 0 && !choices.Contains(selected))
                refusals.Add("api-choice-not-in-evidence");
            else
            {
                api = selected;
                source = "user";
            }
        }
        else if (choices.Count == 1)
            api = choices.Single();
        else
            refusals.Add(choices.Count > 1 ? "choose-api" : "api-unknown");

        string? proxy = null;
        if (optiScaler)
        {
            if (machine != MachineType.x64)
                refusals.Add("optiscaler-requires-x64");
            if (api != GraphicsApiType.Unknown && api != GraphicsApiType.DirectX12)
                refusals.Add("api-out-of-scope");
            if (api == GraphicsApiType.DirectX12 && source == "pe-dxgi-inference")
                refusals.Add("optiscaler-confirm-dx12");
            if (api == GraphicsApiType.DirectX12 && refusals.Count == 0)
                proxy = OptiScalerProxyRules.DefaultFor(api);
        }
        else if (api is GraphicsApiType.DirectX11 or GraphicsApiType.DirectX12)
        {
            var names = catalog.DllNameOverrides?.GetValueOrDefault(gameName);
            proxy = names?.ReShade?.Trim();
            if (string.IsNullOrEmpty(proxy))
                proxy = GraphicsApiRules.ResolveAutoReShadeFilename(new HashSet<GraphicsApiType> { api }) ?? "dxgi.dll";
            if (!IsSimpleFileName(proxy) || !proxy.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                proxy = null;
                refusals.Add("catalog-proxy-name-invalid");
            }
        }
        else if (api != GraphicsApiType.Unknown)
            refusals.Add("api-out-of-scope");

        string? snapshot = null;
        if (renoDx)
        {
            string? url = catalog.SnapshotOverrides?.GetValueOrDefault(gameName);
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                snapshot = uri.AbsoluteUri;
            else
                refusals.Add("no-catalog-renodx-snapshot");
        }

        return new(api, api == GraphicsApiType.Unknown ? null : source, choices.Order().ToArray(),
            proxy, snapshot, risks, refusals);
    }

    public static bool IsSimpleFileName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..")
        && name.IndexOfAny(['/', '\\', ':', '\0']) < 0 && !name.Any(char.IsControl);
}
