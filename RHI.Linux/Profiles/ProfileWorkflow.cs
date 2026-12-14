using System.Diagnostics;
using System.Reflection.PortableExecutable;
using RHI.Linux.Transactions;
using RenoDXCommander.Models;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

public sealed record ProfileFile(string Path, string Sha256, int Size);
public sealed record ProfilePreview(uint AppId, string Game, string Executable, GraphicsApiType Api, string Architecture,
    string Prefix, SteamOptionChange SteamOptions, IReadOnlyList<ProfileFile> Files,
    IReadOnlyList<string> OccupiedTargets, IReadOnlyList<string> OtherCollisions, IReadOnlyList<string> Risks)
{
    public IReadOnlyList<string> InstallBlockers { get; init; } = [];
}
public sealed record ProfileTarget(GraphicsApiType Api, string Architecture);
public sealed record ProfileAssetCheck(uint AppId, string ReShadeVersion, string InstallerSha256, IReadOnlyList<ProfileFile> Files);
public sealed record ProfileUpdateOutcome(uint AppId, TransactionResult? Result, string? Error);
public sealed record ProfileNoMods(TransactionResult Restoration, string Remainder);
public enum SteamDispatchStatus { HandlerExited, HandlerStillRunning }
public sealed record ProfileLaunch(Uri SteamUri, SteamDispatchStatus DispatchStatus);

public sealed class ProfileWorkflow
{
    private static readonly HashSet<string> OtherProxyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dxgi.dll", "d3d11.dll", "d3d12.dll", "d3d9.dll", "d3d10.dll", "d3d10core.dll",
        "opengl32.dll", "ReShade32.dll", "ReShade64.dll", "dinput8.dll", "winmm.dll", "version.dll"
    };
    private static readonly HashSet<string> AntiCheatMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat.exe", "EasyAntiCheat_EOS.exe",
        "EasyAntiCheat_Setup.exe", "EasyAntiCheat_EOS_Setup.exe", "BattlEye", "BEService.exe", "start_protected_game.exe"
    };
    private readonly FileTransactionStore store;
    private readonly Func<uint, RenoDxProfile> select;
    private readonly Func<RenoDxProfile, CancellationToken, Task<VerifiedProfileArtifacts>> fetch;
    private readonly Func<Uri, CancellationToken, Task<SteamDispatchStatus>> launch;

    private sealed record Resolved(RenoDxProfile Profile, TransactionScope Scope, ProfilePreview Preview);

    public sealed class ReviewedPlan
    {
        internal ReviewedPlan(string root, TransactionScope scope, ProfilePreview preview) =>
            (Root, Scope, Preview) = (root, scope, preview);

        internal string Root { get; }
        internal TransactionScope Scope { get; }
        public ProfilePreview Preview { get; }
    }

    public ProfileWorkflow() : this(new(), ProfileCatalog.Get, FetchOfficialAsync, OpenSteamAsync) { }

    internal ProfileWorkflow(FileTransactionStore store, Func<uint, RenoDxProfile> select,
        Func<RenoDxProfile, CancellationToken, Task<VerifiedProfileArtifacts>> fetch,
        Func<Uri, CancellationToken, Task<SteamDispatchStatus>> launch) =>
        (this.store, this.select, this.fetch, this.launch) = (store, select, fetch, launch);

    public static bool HasPinnedProfile(uint appId) => ProfileCatalog.Find(appId) is not null;

    public static ProfileTarget? GetPinnedTarget(uint appId) => ProfileCatalog.Find(appId) is { } profile
        ? new(profile.Api, profile.ReShade.Machine == MachineType.I386 ? "32-bit" : "64-bit")
        : null;

    public async Task<ProfileAssetCheck> VerifyAssetsAsync(uint appId, CancellationToken cancellation = default)
    {
        var profile = select(appId);
        using var payloads = await LoadArtifacts(profile, cancellation);
        return new(appId, profile.ReShadeVersion, profile.Installer.Sha256, Files(profile, null));
    }

    public ProfilePreview Preview(string steamRoot, uint appId, string? currentOptions) =>
        Resolve(steamRoot, appId, currentOptions).Preview;

    public ReviewedPlan Review(string steamRoot, uint appId, string? currentOptions)
    {
        string root = Path.GetFullPath(steamRoot);
        var target = Resolve(root, appId, currentOptions);
        return new(root, target.Scope, target.Preview);
    }

    public Task<TransactionResult> InstallReviewedAsync(ReviewedPlan review, bool confirmedOffline,
        CancellationToken cancellation = default) =>
        InstallCoreAsync(review.Root, review.Preview.AppId, review.Preview.SteamOptions.Original,
            confirmedOffline, review, cancellation);

    public Task<TransactionResult> InstallAsync(string steamRoot, uint appId, string? currentOptions,
        bool confirmedOffline, CancellationToken cancellation = default) =>
        InstallCoreAsync(steamRoot, appId, currentOptions, confirmedOffline, null, cancellation);

    private async Task<TransactionResult> InstallCoreAsync(string steamRoot, uint appId, string? currentOptions,
        bool confirmedOffline, ReviewedPlan? review, CancellationToken cancellation)
    {
        ConfirmOffline(confirmedOffline);
        var target = Resolve(steamRoot, appId, currentOptions);
        if (review is not null && (review.Scope != target.Scope
            || !review.Preview.OccupiedTargets.SequenceEqual(target.Preview.OccupiedTargets)
            || review.Preview.SteamOptions != target.Preview.SteamOptions
            || !review.Preview.Files.SequenceEqual(target.Preview.Files)))
            throw new TransactionRefusedException("The selected installation, prefix or files changed. Review the plan again.");
        if (target.Preview.OccupiedTargets.Count > 0)
        {
            CheckSafetyCollisions(target);
            var installed = EnsureProfileOwnership(target, store.VerifyInstalled(target.Scope));
            if (!SameTargets(target, installed))
                throw new TransactionRefusedException("The selected profile has different target names. Remove the old profile first.");
            return new(false, installed);
        }
        CheckInstall(target);
        using var payloads = await LoadArtifacts(target.Profile, cancellation);
        cancellation.ThrowIfCancellationRequested();

        var current = Resolve(steamRoot, appId, currentOptions);
        CheckSameProfile(target, current);
        CheckInstall(current);
        return store.ApplyPrepared(current.Scope, Prepare(current.Profile, payloads), Pin(current.Profile));
    }

    public async Task<TransactionResult> UpdateAsync(string steamRoot, uint appId, bool confirmedOffline,
        CancellationToken cancellation = default, string? reviewedTransactionId = null)
    {
        ConfirmOffline(confirmedOffline);
        var target = Resolve(steamRoot, appId, null);
        CheckSafetyCollisions(target);
        var inventory = EnsureProfileOwnership(target, store.VerifyInstalled(target.Scope));
        RequireReviewedInventory(inventory, reviewedTransactionId);
        if (!SameTargets(target, inventory))
            throw new TransactionRefusedException("This update changes target names. Remove the old profile before installing the new one.");
        if ((inventory.Profile is null || inventory.Profile == Pin(target.Profile))
            && inventory.Files.Any(file => file.Name == target.Profile.Proxy && file.InstalledSha256 == target.Profile.ReShade.Sha256)
            && inventory.Files.Any(file => file.Name == target.Profile.RenoDx.FileName && file.InstalledSha256 == target.Profile.RenoDx.Sha256))
            return new(false, inventory);

        using var payloads = await LoadArtifacts(target.Profile, cancellation);
        cancellation.ThrowIfCancellationRequested();
        var current = Resolve(steamRoot, appId, null);
        CheckSameProfile(target, current);
        CheckSafetyCollisions(current);
        return store.UpdatePrepared(current.Scope, inventory.Id, Prepare(current.Profile, payloads), Pin(current.Profile));
    }

    public async Task<IReadOnlyList<ProfileUpdateOutcome>> UpdateAllAsync(string steamRoot, bool confirmedOffline,
        CancellationToken cancellation = default, Func<uint, Task>? verifyGameAccess = null)
    {
        ConfirmOffline(confirmedOffline);
        var scan = SteamScanner.Scan(steamRoot);
        if (scan.Diagnostics.Any(item => item.Code.StartsWith("library-", StringComparison.Ordinal)))
            throw new TransactionRefusedException("Update All requires fully discovered Steam libraries.");
        var results = new List<ProfileUpdateOutcome>();
        foreach (var appId in scan.Games.Select(game => game.AppId).Distinct().Order())
        {
            cancellation.ThrowIfCancellationRequested();
            if (!HasPinnedProfile(appId))
                continue;
            try
            {
                if (GetManagedInventory(steamRoot, appId) is not { Phase: not TransactionPhase.Removed } inventory)
                    continue;
                if (verifyGameAccess is not null)
                    await verifyGameAccess(appId);
                results.Add(new(appId, await UpdateAsync(steamRoot, appId, true, cancellation, inventory.Id), null));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException
                or UnauthorizedAccessException or BadImageFormatException or TimeoutException or System.ComponentModel.Win32Exception
                || ex is OperationCanceledException && !cancellation.IsCancellationRequested)
            {
                results.Add(new(appId, null, ex.Message));
            }
        }
        return results;
    }

    public ProfileConfigurationPreview PreviewConfiguration(string steamRoot, uint appId, ReShadeSettings settings)
    {
        var target = Resolve(steamRoot, appId, null);
        CheckSafetyCollisions(target);
        var inventory = store.PublishedInventory(target.Scope)
            ?? throw new TransactionRefusedException("Install the approved profile before configuring ReShade.");
        CheckConfigurationTarget(target, inventory);
        using var game = LinuxTransactionDirectory.Open(target.Scope.InstallationDirectory);
        if (game.Identity != target.Scope.ExpectedInstallationIdentity)
            throw new TransactionRefusedException("The selected installation changed during review.");
        return ProfileConfiguration.Preview(appId, target.Scope.InstallationDirectory, target.Scope, inventory, game, settings);
    }

    public ProfileConfigurationPreview InitializeConfiguration(string steamRoot, uint appId, ReShadeSettings settings,
        string reviewToken, bool confirmedOffline)
    {
        ConfirmOffline(confirmedOffline);
        var target = Resolve(steamRoot, appId, null);
        CheckSafetyCollisions(target);
        return store.WithVerifiedInstallation(target.Scope, (game, inventory) =>
        {
            CheckConfigurationTarget(target, inventory);
            var plan = ProfileConfiguration.Preview(appId, target.Scope.InstallationDirectory, target.Scope, inventory, game, settings);
            if (!StringComparer.Ordinal.Equals(plan.ReviewToken, reviewToken))
                throw new TransactionRefusedException("The configuration, preset or installed profile changed. Review it again.");
            ProfileConfiguration.Create(game, plan);
            return plan;
        });
    }

    private static void CheckConfigurationTarget(Resolved target, TransactionInventory inventory)
    {
        EnsureProfileOwnership(target, inventory);
        if (inventory.Phase != TransactionPhase.Installed || !SameTargets(target, inventory))
            throw new TransactionRefusedException("This profile does not have a current completed installation.");
    }

    public ProfileNoMods WithoutManagedMods(string steamRoot, uint appId, bool confirmedOffline,
        string? reviewedTransactionId = null)
    {
        ConfirmOffline(confirmedOffline);
        return new(Remove(steamRoot, appId, reviewedTransactionId),
            "Only RHI-managed files were restored. Check Steam launch options and third-party mods manually before launching in Steam.");
    }

    private static void CheckSameProfile(Resolved target, Resolved current)
    {
        if (current.Scope != target.Scope || Pin(current.Profile) != Pin(target.Profile)
            || !current.Preview.Files.SequenceEqual(target.Preview.Files))
            throw new TransactionRefusedException("The selected installation, prefix or approved profile changed during download.");
    }

    private static TransactionProfile Pin(RenoDxProfile profile) =>
        new(profile.AppId, profile.ReShadeVersion, profile.Installer.Sha256);

    private static PreparedTransactionFile[] Prepare(RenoDxProfile profile, VerifiedProfileArtifacts payloads) =>
    [
        new(profile.Proxy, profile.ReShade.Size, profile.ReShade.Sha256, payloads.OpenReShade),
        new(profile.RenoDx.FileName, profile.RenoDx.Size, profile.RenoDx.Sha256, payloads.OpenRenoDx)
    ];

    public TransactionResult Resume(string steamRoot, uint appId, bool confirmedOffline, string? reviewedTransactionId = null)
    {
        ConfirmOffline(confirmedOffline);
        var target = Resolve(steamRoot, appId, null, restoring: true);
        var inventory = RequireProfileOwnership(target);
        RequireReviewedInventory(inventory, reviewedTransactionId);
        if (inventory.Phase is TransactionPhase.Applying or TransactionPhase.Updating)
        {
            var current = Resolve(steamRoot, appId, null);
            if (current.Scope != target.Scope)
                throw new TransactionRefusedException("The selected installation or prefix changed.");
            CheckSafetyCollisions(current);
        }
        return store.Resume(target.Scope, inventory.Id);
    }

    public TransactionInventory? GetManagedInventory(string steamRoot, uint appId)
    {
        var target = Resolve(steamRoot, appId, null, restoring: true);
        var inventory = store.PublishedInventory(target.Scope);
        return inventory is null ? null : EnsureProfileOwnership(target, inventory);
    }

    public TransactionResult Remove(string steamRoot, uint appId, string? reviewedTransactionId = null)
    {
        // Removal does not depend on Steam launch options or a working download.
        var target = Resolve(steamRoot, appId, null, restoring: true);
        var inventory = RequireProfileOwnership(target);
        RequireReviewedInventory(inventory, reviewedTransactionId);
        return store.Remove(target.Scope, inventory.Id);
    }

    private static void RequireReviewedInventory(TransactionInventory inventory, string? reviewedTransactionId)
    {
        if (reviewedTransactionId is not null && reviewedTransactionId != inventory.Id)
            throw new TransactionRefusedException("The managed transaction changed. Review the installed files again.");
    }

    public async Task<ProfileLaunch> LaunchAsync(string steamRoot, uint appId, string? currentOptions, bool confirmedOffline,
        CancellationToken cancellation = default, string? reviewedTransactionId = null)
    {
        ConfirmOffline(confirmedOffline);
        var target = Resolve(steamRoot, appId, currentOptions);
        CheckSafetyCollisions(target);
        if (target.Preview.SteamOptions.Status != SteamOptionStatus.AlreadyConfigured)
            throw new TransactionRefusedException("Set the reviewed launch options in Steam first and pass the resulting value.");
        var inventory = EnsureProfileOwnership(target, store.VerifyInstalled(target.Scope));
        if (!SameTargets(target, inventory) || reviewedTransactionId is not null && reviewedTransactionId != inventory.Id)
            throw new TransactionRefusedException("The installed transaction changed. Review the current profile before launching.");
        var uri = new Uri(FormattableString.Invariant($"steam://rungameid/{appId}"));
        return new(uri, await launch(uri, cancellation));
    }

    private Resolved Resolve(string steamRoot, uint appId, string? currentOptions, bool restoring = false)
    {
        var profile = select(appId);
        var scan = SteamScanner.Scan(steamRoot);
        var games = scan.Games.Where(game => game.AppId == appId).ToArray();
        if (games.Length != 1 || scan.Diagnostics.Any(item => item.Code.StartsWith("library-", StringComparison.Ordinal)))
            throw new TransactionRefusedException("The profile requires a single Steam installation in fully discovered libraries.");
        var game = games[0];
        if (!game.GameDirectoryExists || game.Prefix.Status != SteamPrefixStatus.Found)
            throw new TransactionRefusedException("The profile requires an existing game and a single known Proton prefix; initialize it unmodded in Steam first.");

        var executable = Path.Combine(game.GameDirectory, profile.Executable);
        var directory = Path.GetDirectoryName(executable)!;
        var prefix = game.Prefix.Candidates.Single().Path;
        using var root = LinuxTransactionDirectory.Open(game.GameDirectory);
        using var parent = LinuxTransactionDirectory.Open(directory);
        using var proton = LinuxTransactionDirectory.Open(prefix);
        using var stream = parent.OpenForInspection(Path.GetFileName(executable));
        var machine = PeHeaderReader.ReadMachine(stream);
        stream.Position = 0;
        using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
        if (machine != profile.ReShade.Machine || pe.PEHeaders.PEHeader is null || pe.PEHeaders.IsDll)
            throw new TransactionRefusedException("The selected game executable does not have the PE format and architecture of this profile.");

        var names = parent.Names().ToArray();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { profile.Proxy, profile.RenoDx.FileName };
        var occupied = names.Where(targets.Contains).Order(StringComparer.Ordinal).ToArray();
        var collisions = names.Where(name => !targets.Contains(name) && (OtherProxyNames.Contains(name)
            || Path.GetExtension(name) is { } ext && IsAddon(ext))).Order(StringComparer.Ordinal).ToArray();
        if (!restoring && root.Names().Concat(names).Any(IsAntiCheatMarker))
            throw new TransactionRefusedException("Anti-cheat files were found; this offline profile must not be used.");
        bool hasConfig = names.Any(ProfileConfiguration.IsReShadeConfig);
        var options = SteamLaunchOptions.Propose(profile.Proxy, currentOptions, profile.RequiredGameArgument);
        var risks = new List<string>
        {
            "offline-only; no anti-cheat bypass or detection guarantee",
            "choose the profile API in the game/launcher; the Steam URI does not select a renderer",
            "ReShade/RenoDX may create settings or logs at launch; rollback only removes files owned by RHI"
        };
        var blockers = new List<string>();
        if (collisions.Length > 0)
            blockers.Add("Other proxies/add-ons already exist; do not combine this profile with them.");
        if (hasConfig)
            blockers.Add("Existing ReShade configuration needs manual review; it will not be overwritten.");
        if (options.Status is not (SteamOptionStatus.Proposed or SteamOptionStatus.AlreadyConfigured))
            blockers.Add("Supply the current Steam options or resolve conflicts manually before installing.");
        return new(profile, new(directory, prefix)
        {
            ExpectedInstallationIdentity = parent.Identity,
            ExpectedPrefixIdentity = proton.Identity
        }, new(appId, profile.Name, executable, profile.Api,
            profile.ReShade.Machine == MachineType.I386 ? "x86" : "x64", prefix, options,
            Files(profile, directory), occupied, collisions, risks) { InstallBlockers = blockers });
    }

    private static bool IsAddon(string extension) => extension.Equals(".addon", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".addon32", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".addon64", StringComparison.OrdinalIgnoreCase);

    internal static bool IsAntiCheatMarker(string name) => AntiCheatMarkers.Contains(name);

    internal static void ConfirmOffline(bool confirmed)
    {
        if (!confirmed)
            throw new TransactionRefusedException("Confirm single-player use without active anti-cheat before operating on a profile.");
    }

    private static void CheckSafetyCollisions(Resolved target)
    {
        if (target.Preview.OtherCollisions.Count != 0)
            throw new TransactionRefusedException("Other proxies/add-ons already exist; do not combine this profile with them.");
    }

    private static void CheckInstall(Resolved target)
    {
        if (target.Preview.InstallBlockers.FirstOrDefault() is { } blocker)
            throw new TransactionRefusedException(blocker);
    }

    private TransactionInventory RequireProfileOwnership(Resolved target) =>
        EnsureProfileOwnership(target, store.Inventory(target.Scope)
            ?? throw new TransactionRefusedException("This profile is not managed by the transaction store."));

    private static TransactionInventory EnsureProfileOwnership(Resolved target, TransactionInventory inventory)
    {
        if (inventory.Profile is { } profile)
        {
            if (profile.AppId != target.Profile.AppId)
                throw new TransactionRefusedException("The transaction belongs to a different Steam AppID.");
            return inventory;
        }
        // Pre-S07 journals have no AppID: only an exact set of approved file pins qualifies.
        if (!MatchesUnlabelled(target.Profile, inventory)
            && (ProfileCatalog.FindS06(target.Profile.AppId) is not { } legacy || !MatchesUnlabelled(legacy, inventory)))
            throw new TransactionRefusedException("The current transaction does not belong to this pinned profile.");
        return inventory;
    }

    private static bool MatchesUnlabelled(RenoDxProfile profile, TransactionInventory inventory) =>
        inventory.Files.Count == 2 && inventory.Files.Any(file => file.Name == profile.Proxy
            && file.OriginalSha256 is null && file.InstalledSha256 == profile.ReShade.Sha256)
        && inventory.Files.Any(file => file.Name == profile.RenoDx.FileName
            && file.OriginalSha256 is null && file.InstalledSha256 == profile.RenoDx.Sha256);

    private static bool SameTargets(Resolved target, TransactionInventory inventory) =>
        inventory.Files.Count == 2 && inventory.Files.Any(file => file.Name == target.Profile.Proxy)
        && inventory.Files.Any(file => file.Name == target.Profile.RenoDx.FileName);

    private static ProfileFile[] Files(RenoDxProfile profile, string? directory) =>
    [
        new(directory is null ? profile.ReShade.FileName : Path.Combine(directory, profile.Proxy),
            profile.ReShade.Sha256, profile.ReShade.Size),
        new(directory is null ? profile.RenoDx.FileName : Path.Combine(directory, profile.RenoDx.FileName),
            profile.RenoDx.Sha256, profile.RenoDx.Size)
    ];

    private async Task<VerifiedProfileArtifacts> LoadArtifacts(RenoDxProfile profile, CancellationToken cancellation)
    {
        var payloads = await fetch(profile, cancellation);
        try
        {
            using var reshade = payloads.OpenReShade();
            using var addon = payloads.OpenRenoDx();
            ProfileArtifacts.ValidateDll(profile.ReShade, reshade);
            ProfileArtifacts.ValidateDll(profile.RenoDx, addon);
            return payloads;
        }
        catch
        {
            payloads.Dispose();
            throw;
        }
    }

    private static async Task<VerifiedProfileArtifacts> FetchOfficialAsync(RenoDxProfile profile, CancellationToken cancellation)
    {
        using var client = ProfileArtifacts.CreateClient();
        return await new ProfileArtifacts(client).FetchAsync(profile, cancellation);
    }

    internal static async Task<SteamDispatchStatus> OpenSteamAsync(Uri uri, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        // xdg-open may stay attached to the Steam client it started. Give it independent stdio
        // so neither the JSON stream nor its caller stays attached to that client.
        var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
        const string dispatch = """
            exec </dev/null >/dev/null 2>&1
            command -v xdg-open >/dev/null && command -v xdg-mime >/dev/null || exit 127
            handler=$(xdg-mime query default x-scheme-handler/steam) && [ -n "$handler" ] || exit 125
            exec xdg-open "$1"
            """;
        foreach (var argument in new[] { "-c", dispatch, "rhi-steam-uri", uri.AbsoluteUri })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the Steam URI handler.");
        return await ObserveHandlerAsync(process, TimeSpan.FromSeconds(3), cancellation);
    }

    internal static async Task<SteamDispatchStatus> ObserveHandlerAsync(Process process, TimeSpan grace,
        CancellationToken cancellation)
    {
        using var observation = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        observation.CancelAfter(grace);
        try { await process.WaitForExitAsync(observation.Token); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // A live handler is not a failure. Never kill Steam or its launcher after dispatch.
            return SteamDispatchStatus.HandlerStillRunning;
        }
        if (process.ExitCode is 125 or 127)
            throw new IOException("No Steam URI handler is available. Install a Steam client and register steam:// with your desktop (xdg-utils).");
        if (process.ExitCode != 0)
            throw new IOException($"The Steam URI handler returned {process.ExitCode}. Check the default Steam client for steam://.");
        return SteamDispatchStatus.HandlerExited;
    }
}
