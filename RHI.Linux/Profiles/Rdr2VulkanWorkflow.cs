using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using RHI.Linux.Transactions;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

public sealed record Rdr2VulkanPreview(uint AppId, string GameDirectory, string Prefix, SteamOptionChange SteamOptions,
    IReadOnlyList<ProfileFile> Files, IReadOnlyList<string> Blockers, string ReviewToken);

/// <summary>Experimental, offline-only Steam profile for the pinned RDR2 Vulkan build.</summary>
public sealed class Rdr2VulkanWorkflow
{
    public const uint AppId = 1174180;
    private const string Executable = "RDR2.exe";
    private const string SettingsDirectory = "drive_c/users/steamuser/Documents/Rockstar Games/Red Dead Redemption 2/Settings";
    private static readonly HashSet<string> ConflictingProxies = new(StringComparer.OrdinalIgnoreCase)
        { "dxgi.dll", "d3d11.dll", "d3d12.dll", "d3d9.dll", "opengl32.dll", "dinput8.dll", "version.dll", "winmm.dll", "dsound.dll" };
    private readonly FileTransactionStore store;
    private readonly Func<Uri, CancellationToken, Task<SteamDispatchStatus>> dispatch;

    public Rdr2VulkanWorkflow() : this(new(), ProfileWorkflow.OpenSteamAsync) { }

    internal Rdr2VulkanWorkflow(FileTransactionStore store, Func<Uri, CancellationToken, Task<SteamDispatchStatus>> dispatch) =>
        (this.store, this.dispatch) = (store, dispatch);

    public Rdr2VulkanPreview Preview(string steamRoot, string? currentOptions)
    {
        var scope = Resolve(steamRoot);
        return Review(scope, currentOptions);
    }

    public TransactionResult Install(string steamRoot, string currentOptions, string reviewToken, string reshadeZip,
        string loaderZip, string addon, bool confirmedOffline)
    {
        ProfileWorkflow.ConfirmOffline(confirmedOffline);
        var scope = Resolve(steamRoot);
        var review = Review(scope, currentOptions);
        if (review.ReviewToken != reviewToken)
            throw new TransactionRefusedException("The installation, prefix, files or options changed. Review the Vulkan profile again.");
        if (review.Blockers.FirstOrDefault() is { } blocker)
            throw new TransactionRefusedException(blocker);
        return Rdr2VulkanAssets.ApplyVerified(store, scope, reshadeZip, loaderZip, addon);
    }

    public TransactionInventory? Inventory(string steamRoot)
    {
        var scope = Resolve(steamRoot);
        return store.PublishedInventory(scope) is { } inventory ? RequireOwned(scope, inventory) : null;
    }

    public TransactionResult Resume(string steamRoot, bool confirmedOffline, string? reviewedId = null)
    {
        ProfileWorkflow.ConfirmOffline(confirmedOffline);
        var scope = Resolve(steamRoot);
        var inventory = RequireOwned(scope, store.Inventory(scope));
        RequireReviewed(inventory, reviewedId);
        if (inventory.Phase == TransactionPhase.Applying)
            CheckRuntime(scope);
        return store.Resume(scope, inventory.Id);
    }

    public TransactionResult Remove(string steamRoot, bool confirmedOffline, string? reviewedId = null)
    {
        ProfileWorkflow.ConfirmOffline(confirmedOffline);
        var scope = Resolve(steamRoot);
        var inventory = RequireOwned(scope, store.Inventory(scope));
        RequireReviewed(inventory, reviewedId);
        return store.Remove(scope, inventory.Id);
    }

    public string InitializeSettings(string steamRoot, bool confirmedOffline, string? reviewedId = null)
    {
        ProfileWorkflow.ConfirmOffline(confirmedOffline);
        var scope = Resolve(steamRoot);
        CheckRuntime(scope);
        return store.WithVerifiedInstallation(scope, (game, inventory) =>
        {
            RequireReviewed(RequireOwned(scope, inventory), reviewedId);
            if (game.Names().Any(ProfileConfiguration.IsReShadeConfig))
                throw new TransactionRefusedException("A ReShade INI already exists. It will not be overwritten.");
            // End, not Home (the Rockstar overlay uses Home). ReShade may rewrite this user-owned INI.
            var bytes = Encoding.ASCII.GetBytes("[INPUT]\r\nKeyOverlay=35,0,0,0\r\n");
            var image = FileImage.Create(bytes, 0x180);
            game.Set(ProfileConfiguration.IniName, null, image.Fingerprint, () => new MemoryStream(bytes, writable: false),
                ".rhi-s03-rdr2-ini", MaxSettingsBytes, gameTarget: true);
            return Path.Combine(scope.InstallationDirectory, ProfileConfiguration.IniName);
        });
    }

    public async Task<ProfileLaunch> LaunchAsync(string steamRoot, string currentOptions, bool confirmedOffline,
        CancellationToken cancellation = default, string? reviewedId = null)
    {
        ProfileWorkflow.ConfirmOffline(confirmedOffline);
        var scope = Resolve(steamRoot);
        CheckRuntime(scope);
        if (SteamLaunchOptions.ProposeRdr2Vulkan(currentOptions).Status != SteamOptionStatus.AlreadyConfigured)
            throw new TransactionRefusedException("Apply the reviewed Vulkan launch options in Steam first and pass the actual options.");
        var published = RequireOwned(scope, store.PublishedInventory(scope));
        RequireReviewed(published, reviewedId);
        store.WithVerifiedInstallation(scope, (game, inventory) =>
        {
            if (RequireOwned(scope, inventory).Id != published.Id)
                throw new TransactionRefusedException("The selected Vulkan transaction changed before launch.");
            if (game.Fingerprint(ProfileConfiguration.IniName, MaxSettingsBytes, gameTarget: true) is null)
                throw new TransactionRefusedException("Initialize or review ReShade.ini before launching this Vulkan profile.");
            return true;
        });
        var uri = new Uri("steam://rungameid/1174180");
        return new(uri, await dispatch(uri, cancellation));
    }

    private static TransactionScope Resolve(string steamRoot)
    {
        var scan = SteamScanner.Scan(steamRoot);
        var games = scan.Games.Where(game => game.AppId == Rdr2VulkanAssets.AppId).ToArray();
        if (games.Length != 1 || scan.Diagnostics.Any(item => item.Code.StartsWith("library-", StringComparison.Ordinal)))
            throw new TransactionRefusedException("The Vulkan profile needs one RDR2 installation in fully discovered libraries.");
        var selection = games[0];
        if (!selection.GameDirectoryExists || selection.Prefix.Status != SteamPrefixStatus.Found)
            throw new TransactionRefusedException("RDR2 needs an existing game directory and one initialized Proton prefix.");
        string prefix = selection.Prefix.Candidates.Single().Path;
        using var root = LinuxTransactionDirectory.Open(selection.GameDirectory);
        using var proton = LinuxTransactionDirectory.Open(prefix);
        // Refuse even a different name for the same prefix; path equality alone misses bind mounts.
        foreach (var other in scan.Games.Where(game => game.AppId != Rdr2VulkanAssets.AppId)
            .SelectMany(game => game.Prefix.Candidates).Where(candidate => candidate.Status == SteamPrefixCandidateStatus.Present)
            .Select(candidate => candidate.Path).Distinct(StringComparer.Ordinal))
        {
            using var otherPrefix = LinuxTransactionDirectory.Open(other);
            if (otherPrefix.Identity == proton.Identity)
                throw new TransactionRefusedException("The discovered Proton prefix is shared by another Steam game.");
        }
        return new(selection.GameDirectory, prefix)
        {
            ExpectedInstallationIdentity = root.Identity,
            ExpectedPrefixIdentity = proton.Identity
        };
    }

    private static Rdr2VulkanPreview Review(TransactionScope scope, string? currentOptions)
    {
        var blockers = RuntimeBlockers(scope).ToList();
        using var game = OpenChecked(scope);
        var names = game.Names().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = Rdr2VulkanAssets.DescribeTargets();
        foreach (var file in targets)
            if (names.Contains(file.Path))
                blockers.Add($"Target already exists: {file.Path}.");
        if (names.Any(ProfileConfiguration.IsReShadeConfig))
            blockers.Add("A ReShade INI already exists. Review it manually; this profile will not overwrite it.");
        var options = SteamLaunchOptions.ProposeRdr2Vulkan(currentOptions);
        if (options.Proposal is null)
            blockers.Add("Provide the current Steam options or resolve conflicts manually. No launch options are edited by RHI.");
        using var proton = LinuxTransactionDirectory.Open(scope.PrefixDirectory!);
        if (proton.Identity != scope.ExpectedPrefixIdentity)
            throw new TransactionRefusedException("The prefix changed during review.");
        proton.RequireDefaultWineZDrive();
        var name = WineVulkanRegistration.NameFor(scope.InstallationDirectory);
        if (WineVulkanRegistration.Inspect(WineVulkanRegistration.ReadHive(proton), name).IsRegistered)
            blockers.Add("The RHI Vulkan registry value already exists; it cannot be adopted.");
        var view = new Rdr2VulkanPreview(Rdr2VulkanAssets.AppId, scope.InstallationDirectory, scope.PrefixDirectory!, options,
            targets.Select(file => file with { Path = Path.Combine(scope.InstallationDirectory, file.Path) }).ToArray(), blockers, "");
        var token = FileImage.Hash(JsonSerializer.SerializeToUtf8Bytes(new { scope.ExpectedInstallationIdentity, scope.ExpectedPrefixIdentity, view }));
        return view with { ReviewToken = token };
    }

    private const int MaxSettingsBytes = 1024 * 1024;

    private static void CheckRuntime(TransactionScope scope)
    {
        if (RuntimeBlockers(scope).FirstOrDefault() is { } blocker)
            throw new TransactionRefusedException(blocker);
    }

    private static IReadOnlyList<string> RuntimeBlockers(TransactionScope scope)
    {
        var blockers = new List<string>();
        using var game = OpenChecked(scope);
        using var stream = game.OpenForInspection(Executable);
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        if (PeHeaderReader.ReadMachine(stream) != MachineType.x64 || pe.PEHeaders.PEHeader is null || pe.PEHeaders.IsDll)
            blockers.Add("The expected x64 RDR2.exe could not be verified.");
        if (!UsesVulkan(scope))
            blockers.Add("RDR2 Vulkan is not confirmed in system.xml. Check the renderer before continuing.");
        foreach (var name in game.Names().Order(StringComparer.Ordinal))
        {
            var extension = Path.GetExtension(name);
            if (ProfileWorkflow.IsAntiCheatMarker(name) || name.Contains("BattlEye", StringComparison.OrdinalIgnoreCase)
                || ConflictingProxies.Contains(name) || extension.Equals(".asi", StringComparison.OrdinalIgnoreCase)
                || extension.StartsWith(".addon", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("renodx-rdr2vk.addon64", StringComparison.OrdinalIgnoreCase))
                blockers.Add($"Unvalidated coexistence: {name}. RHI will not remove it.");
        }
        return blockers;
    }

    private static LinuxTransactionDirectory OpenChecked(TransactionScope scope)
    {
        var game = LinuxTransactionDirectory.Open(scope.InstallationDirectory);
        if (game.Identity == scope.ExpectedInstallationIdentity)
            return game;
        game.Dispose();
        throw new TransactionRefusedException("The RDR2 installation changed after selection.");
    }

    private static bool UsesVulkan(TransactionScope scope)
    {
        try
        {
            using var settings = LinuxTransactionDirectory.Open(Path.Combine(scope.PrefixDirectory!, SettingsDirectory));
            using var xml = settings.OpenReadable("system.xml", MaxSettingsBytes, gameTarget: true, out _, out _);
            if (xml is null)
                return false;
            using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = MaxSettingsBytes });
            var apis = XDocument.Load(reader).Root?.Elements("advancedGraphics").Elements("API").Take(2).ToArray();
            return apis is [var api] && api.Value.Trim() == "kSettingAPI_Vulkan";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException) { return false; }
    }

    private static void RequireReviewed(TransactionInventory inventory, string? reviewedId)
    {
        if (reviewedId is not null && reviewedId != inventory.Id)
            throw new TransactionRefusedException("The selected Vulkan transaction changed. Review it again.");
    }

    private static TransactionInventory RequireOwned(TransactionScope scope, TransactionInventory? inventory)
    {
        if (inventory?.Profile?.AppId != Rdr2VulkanAssets.AppId
            || inventory.WineVulkanRegistryValue != WineVulkanRegistration.NameFor(scope.InstallationDirectory))
            throw new TransactionRefusedException("This installation has no RHI-managed RDR2 Vulkan transaction.");
        return inventory;
    }
}
