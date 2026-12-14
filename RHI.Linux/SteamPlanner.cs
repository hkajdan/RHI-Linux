using RenoDXCommander.Models;
using RenoDXCommander.Services;

namespace RHI.Linux;

public sealed record SteamPlanRequest(string SteamRoot, uint AppId, string? Catalog = null, string? Library = null,
    string? Exe = null, GraphicsApiType? Api = null, PlanMod Mod = PlanMod.ReShade);
public sealed record PlanFile(string Path, bool Occupied);
public sealed record SteamPlan(uint AppId, int CatalogVersion, string CatalogSha256, string? CatalogCommit,
    string SoftwareUpstreamTag, string SoftwareUpstreamCommit, string Mod,
    IReadOnlyList<SteamGame> Installations, SteamGame? Game, IReadOnlyList<string> Executables,
    string? Executable, string? Architecture, GraphicsApiType? Api, string? ApiSource,
    IReadOnlyList<GraphicsApiType> ApiChoices, IReadOnlyList<PlanFile> Files, string? RenoDxSnapshot,
    IReadOnlyList<string> Risks, IReadOnlyList<string> Refusals, IReadOnlyList<SteamScanDiagnostic> Diagnostics);

public static class SteamPlanner
{
    // Software baseline, intentionally independent of catalog/manifest.lock.json.
    private const string UpstreamTag = "RHI-2.9.6.9";
    private const string UpstreamCommit = "658c4b1971d9c3850eb62b607d89951c69eb1c68";

    public static SteamPlan Plan(SteamPlanRequest request)
    {
        var snapshot = PlanningCatalog.Load(request.Catalog);
        var catalog = snapshot.Manifest;
        var scan = SteamScanner.Scan(request.SteamRoot);
        var installations = scan.Games.Where(game => game.AppId == request.AppId).ToArray();
        SteamGame? game = null;
        string[] executables = [];
        string? executable = null;
        MachineType? machine = null;
        ModPlanRules.Decision? decision = null;
        var files = new List<PlanFile>();
        var risks = new List<string>();
        var refusals = new List<string>();

        SteamPlan Finish() => new(request.AppId, catalog.Version, snapshot.Sha256, snapshot.Commit,
            UpstreamTag, UpstreamCommit, request.Mod switch
            {
                PlanMod.RenoDx => "ReShade + RenoDX",
                PlanMod.OptiScaler => "OptiScaler",
                _ => "ReShade",
            },
            installations, game, executables, executable, machine switch
            {
                MachineType.I386 => "x86",
                MachineType.x64 => "x64",
                null => null,
                _ => "unknown-or-unsupported"
            },
            decision?.Api is { } api && api != GraphicsApiType.Unknown ? api : null, decision?.ApiSource,
            decision?.ApiChoices ?? [], files, decision?.RenoDxSnapshot, risks, refusals, scan.Diagnostics);

        var library = request.Library is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Library));
        var matches = installations.Where(item => library is null || item.Library == library).ToArray();
        if (matches.Length != 1)
        {
            refusals.Add(matches.Length > 1 ? "choose-library" : "installation-not-found");
            return Finish();
        }
        if (library is null && scan.Diagnostics.Any(item => item.Code.StartsWith("library-", StringComparison.Ordinal)))
        {
            refusals.Add("choose-library-incomplete-discovery");
            return Finish();
        }
        game = matches[0];
        if (!game.GameDirectoryExists)
        {
            refusals.Add("game-directory-missing");
            return Finish();
        }

        string name = string.IsNullOrWhiteSpace(game.Name) ? Path.GetFileName(game.GameDirectory) : game.Name;
        if (string.IsNullOrWhiteSpace(game.Name))
            risks.Add("catalog-match-uses-directory-name");
        if (game.Prefix.Status != SteamPrefixStatus.Found)
            risks.Add($"prefix-{game.Prefix.Status.ToString().ToLowerInvariant()}");
        risks.Add("proton-loading-and-anti-cheat-not-verified");
        if (catalog.InstallPathOverrides?.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) == true
            || catalog.InstallPathMigrations?.Keys.Contains(name, StringComparer.OrdinalIgnoreCase) == true)
            risks.Add("catalog-install-path-not-applied-preview-is-next-to-chosen-exe");
        if (request.Mod == PlanMod.RenoDx)
            risks.Add("renodx-snapshot-not-downloaded-or-inspected");
        if (request.Mod == PlanMod.OptiScaler)
            risks.Add("optiscaler-proxy-only-artifacts-and-loading-not-verified");

        try
        {
            if (!HasNoLinksBelow(game.Library, game.GameDirectory))
            {
                refusals.Add("linked-game-directory");
                return Finish();
            }

            executables = Directory.EnumerateFiles(game.GameDirectory)
                .Where(IsExe).Order(StringComparer.Ordinal).ToArray();
            if (request.Exe is null)
            {
                refusals.Add("choose-executable");
                return Finish();
            }

            var path = Path.GetFullPath(request.Exe, game.GameDirectory);
            if (!IsExe(path) || !IsBelow(game.GameDirectory, path) || !HasNoLinksBelow(game.Library, path)
                || !File.Exists(path))
            {
                refusals.Add("executable-not-a-file-inside-game");
                return Finish();
            }

            executable = path;
            using var stream = new FileStream(executable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            machine = PeHeaderReader.ReadMachine(stream);
            stream.Position = 0;
            var imports = PeGraphicsApi.Read(stream);
            decision = ModPlanRules.Evaluate(catalog, name, machine.Value, imports, request.Api, request.Mod);
            refusals.AddRange(decision.Refusals);
            risks.AddRange(decision.Risks);
            if (decision.ProxyName is { } proxy)
            {
                var directory = Path.GetDirectoryName(executable)!;
                var names = Directory.EnumerateFileSystemEntries(directory).Select(entry => Path.GetFileName(entry))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var occupied = names.Contains(proxy);
                files.Add(new(Path.Combine(directory, proxy), occupied));
                if (occupied)
                    refusals.Add("proxy-target-occupied");

                if (request.Mod == PlanMod.OptiScaler)
                {
                    if (names.Any(Profiles.ProfileWorkflow.IsAntiCheatMarker)
                        || (directory != game.GameDirectory && Directory.EnumerateFileSystemEntries(game.GameDirectory)
                            .Select(entry => Path.GetFileName(entry)).Any(Profiles.ProfileWorkflow.IsAntiCheatMarker)))
                        refusals.Add("anti-cheat-marker");
                    if (names.Any(name => !OptiScalerProxyRules.HasProxyConflict(name, proxy)
                        && HasUnsupportedOptiScalerCoexistence(name)))
                        refusals.Add("optiscaler-coexistence-not-reviewed");
                }
            }
        }
        catch (BadImageFormatException)
        {
            refusals.Add("invalid-pe-image");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            refusals.Add("game-files-unreadable");
        }

        return Finish();
    }

    // A name can show that coexistence needs review; it cannot establish a file's owner.
    private static bool HasUnsupportedOptiScalerCoexistence(string name) =>
        OptiScalerProxyRules.SupportedDllNames.Contains(name, StringComparer.OrdinalIgnoreCase)
        || name.Equals(OptiScalerProxyRules.ReShadeCoexistName, StringComparison.OrdinalIgnoreCase)
        || name.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase)
        || name.Equals("OptiScaler", StringComparison.OrdinalIgnoreCase)
        || name.Equals("OptiScaler.ini", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(name).ToLowerInvariant() is ".asi" or ".addon" or ".addon32" or ".addon64";

    private static bool IsExe(string path) => Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsBelow(string directory, string path) =>
        path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar,
            StringComparison.Ordinal) && path != directory;

    private static bool HasNoLinksBelow(string directory, string path)
    {
        if (!IsBelow(directory, path))
            return false;
        foreach (var part in Path.GetRelativePath(directory, path).Split(Path.DirectorySeparatorChar))
        {
            directory = Path.Combine(directory, part);
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                return false;
        }
        return true;
    }
}
