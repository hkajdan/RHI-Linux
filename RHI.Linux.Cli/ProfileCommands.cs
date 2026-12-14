using System.Globalization;
using RHI.Linux.Profiles;

internal sealed record ProfileCommand(string Verb, uint AppId, string? SteamRoot, string? Options, bool ConfirmedOffline)
{
    internal static ProfileCommand? Parse(string[] args)
    {
        if (args is not ["profile", var verb, ..]
            || verb is not ("preview" or "verify-assets" or "install" or "resume" or "remove" or "launch"))
            return null;
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 2; i < args.Length; i++)
        {
            var key = args[i];
            if (key is "--json" or "--confirm-offline")
            {
                if (!flags.Add(key))
                    return null;
            }
            else if (key is not ("--appid" or "--steam-root" or "--steam-options") || ++i >= args.Length
                || !values.TryAdd(key, args[i]))
                return null;
        }
        if (!flags.Contains("--json") || !uint.TryParse(values.GetValueOrDefault("--appid"), NumberStyles.None,
            CultureInfo.InvariantCulture, out uint id) || id == 0)
            return null;
        string? root = values.GetValueOrDefault("--steam-root");
        string? options = values.GetValueOrDefault("--steam-options");
        bool confirmed = flags.Contains("--confirm-offline");
        if (verb == "verify-assets" ? root is not null || options is not null || confirmed : string.IsNullOrWhiteSpace(root)
            || root.StartsWith("--", StringComparison.Ordinal))
            return null;
        if ((verb is "resume" or "remove") && options is not null || (verb is "preview" or "remove") && confirmed)
            return null;
        return new(verb, id, root, options, confirmed);
    }

    internal async Task<object> ExecuteAsync()
    {
        var workflow = new ProfileWorkflow();
        return Verb switch
        {
            "verify-assets" => await workflow.VerifyAssetsAsync(AppId),
            "preview" => workflow.Preview(SteamRoot!, AppId, Options),
            "install" => await workflow.InstallAsync(SteamRoot!, AppId, Options, ConfirmedOffline),
            "resume" => workflow.Resume(SteamRoot!, AppId, ConfirmedOffline),
            "remove" => workflow.Remove(SteamRoot!, AppId),
            "launch" => new { steamUri = (await workflow.LaunchAsync(SteamRoot!, AppId, Options, ConfirmedOffline)).AbsoluteUri },
            _ => throw new InvalidOperationException("Unknown profile command.")
        };
    }

    internal static void PrintUsage()
    {
        Console.Error.WriteLine("       profile verify-assets --appid <id> --json");
        Console.Error.WriteLine("       profile preview|install|resume|remove|launch --steam-root <path> --appid <id> --json");
        Console.Error.WriteLine("           [--steam-options <current string>] [--confirm-offline for install, resume, launch]");
    }
}
