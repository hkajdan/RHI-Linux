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

    [GeneratedRegex(@"^(?:[A-Za-z_][A-Za-z0-9_]*=[A-Za-z0-9._:/,+-]+[ \t]+)*%command%(?:[ \t]+[A-Za-z0-9._:/,+=-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleCommand();

    [GeneratedRegex(@"^[A-Za-z0-9._:/,+=-]+(?:[ \t]+[A-Za-z0-9._:/,+=-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleArguments();
}
