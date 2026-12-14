using System.Text.RegularExpressions;

namespace RHI.Linux.Profiles;

public enum SteamOptionStatus { NeedsCurrentOptions, Proposed, AlreadyConfigured, ManualReview }
public sealed record SteamOptionChange(SteamOptionStatus Status, string? Original, string? Proposal);

internal static partial class SteamLaunchOptions
{
    private const string Command = "%command%";

    internal static SteamOptionChange Propose(string proxy, string? current, string? requiredArgument = null)
    {
        if (proxy is not ("dxgi.dll" or "d3d11.dll" or "d3d12.dll"))
            throw new InvalidDataException("This profile does not have a supported Wine DLL name.");
        string required = $"WINEDLLOVERRIDES=\"{Path.GetFileNameWithoutExtension(proxy)}=n,b\"";
        if (current is null)
            return new(SteamOptionStatus.NeedsCurrentOptions, null, null);
        if (current.Length > 4096 || current.Any(ch => char.IsControl(ch) && ch != '\t'))
            return new(SteamOptionStatus.ManualReview, current, null);

        SteamOptionChange Finish(string proposal)
        {
            if (requiredArgument is not null)
            {
                int commandEnd = proposal.IndexOf(Command, StringComparison.Ordinal) + Command.Length;
                var args = proposal[commandEnd..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (args.Any(arg => arg.ToLowerInvariant() is "-force-d3d12" or "-force-d3d9"
                    or "-force-vulkan" or "-force-glcore" or "-force-opengl" or "-force-metal" or "-force-gles"))
                    return new(SteamOptionStatus.ManualReview, current, null);
                if (!args.Contains(requiredArgument, StringComparer.OrdinalIgnoreCase))
                    proposal = proposal.Insert(commandEnd, " " + requiredArgument);
            }
            return new(proposal == current ? SteamOptionStatus.AlreadyConfigured : SteamOptionStatus.Proposed, current, proposal);
        }

        var trimmed = current.Trim();
        if (trimmed.StartsWith(required + " ", StringComparison.Ordinal)
            || trimmed.StartsWith(required + "\t", StringComparison.Ordinal))
        {
            var rest = trimmed[required.Length..].TrimStart();
            if (!rest.Contains("WINEDLLOVERRIDES", StringComparison.OrdinalIgnoreCase) && SimpleCommand().IsMatch(rest))
                return Finish(current);
        }

        if (trimmed.Contains("WINEDLLOVERRIDES", StringComparison.OrdinalIgnoreCase))
            return new(SteamOptionStatus.ManualReview, current, null);
        if (SimpleCommand().IsMatch(trimmed))
            return Finish(required + " " + current);
        if (trimmed.Length == 0 || trimmed.StartsWith('-') && SimpleArguments().IsMatch(trimmed))
            return Finish($"{required} {Command}" + (current.Length == 0 ? "" : " " + current));

        // No shell parsing or rewriting of user wrappers, quoting, other overrides or expansions.
        return new(SteamOptionStatus.ManualReview, current, null);
    }

    internal static SteamOptionChange ProposeRdr2Vulkan(string? current, bool keepAsi = false)
    {
        const string oldAsi = "WINEDLLOVERRIDES=\"dinput8=n,b\"";
        string required = Rdr2VulkanAssets.ActivationVariable + "=1 RESHADE_DISABLE_GRAPHICS_HOOK=1 WINEDLLOVERRIDES=\""
            + (keepAsi ? "dinput8=n,b;" : "") + "vulkan-1=n\"";
        if (current is null)
            return new(SteamOptionStatus.NeedsCurrentOptions, null, null);
        var trimmed = current.Trim();
        if (current.Length > 4096 || current.Any(c => char.IsControl(c) && c != '\t'))
            return new(SteamOptionStatus.ManualReview, current, null);
        static bool HasPrefix(string value, string prefix) => value.StartsWith(prefix + " ", StringComparison.Ordinal)
            || value.StartsWith(prefix + "\t", StringComparison.Ordinal);
        bool hasPrefix = HasPrefix(trimmed, required);
        bool hasAsi = keepAsi && !hasPrefix && HasPrefix(trimmed, oldAsi);
        if (keepAsi && !hasAsi && !hasPrefix)
            return new(SteamOptionStatus.ManualReview, current, null); // never activate a previously disabled ASI loader
        string rest = hasPrefix ? trimmed[required.Length..].TrimStart()
            : hasAsi ? trimmed[oldAsi.Length..].TrimStart() : trimmed;
        var tokens = rest.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Any(token => token.StartsWith("RHI_VULKAN_", StringComparison.OrdinalIgnoreCase)
            || token.StartsWith("RESHADE_", StringComparison.OrdinalIgnoreCase)
            || token.StartsWith("VK_", StringComparison.OrdinalIgnoreCase)
            || token.StartsWith("DISABLE_VK_LAYER_", StringComparison.OrdinalIgnoreCase)
            || token.Contains("WINEDLLOVERRIDES", StringComparison.OrdinalIgnoreCase)
            || token.Equals("-dx12", StringComparison.OrdinalIgnoreCase)
            || token.Equals("-d3d12", StringComparison.OrdinalIgnoreCase)
            || token.Equals("-online", StringComparison.OrdinalIgnoreCase)
            || token.Equals("-reddeadonline", StringComparison.OrdinalIgnoreCase)))
            return new(SteamOptionStatus.ManualReview, current, null);
        if (SimpleCommand().IsMatch(rest))
            return hasPrefix ? new(SteamOptionStatus.AlreadyConfigured, current, current)
                : new(SteamOptionStatus.Proposed, current, required + " " + (hasAsi ? rest : current));
        if (!keepAsi && !hasPrefix && (rest.Length == 0 || rest.StartsWith('-') && SimpleArguments().IsMatch(rest)))
            return new(SteamOptionStatus.Proposed, current, $"{required} {Command}" + (rest.Length == 0 ? "" : " " + current));
        return new(SteamOptionStatus.ManualReview, current, null);
    }

    [GeneratedRegex(@"^(?:[A-Za-z_][A-Za-z0-9_]*=[A-Za-z0-9._:/,+-]+[ \t]+)*%command%(?:[ \t]+[A-Za-z0-9._:/,+=-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleCommand();

    [GeneratedRegex(@"^[A-Za-z0-9._:/,+=-]+(?:[ \t]+[A-Za-z0-9._:/,+=-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleArguments();
}
