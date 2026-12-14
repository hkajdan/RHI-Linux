using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using RHI.Linux.Transactions;
using RenoDXCommander.Services;

namespace RHI.Linux.Profiles;

public sealed record Rdr2PreservedMod(string Name, string? LinkTarget, string Sha256, int Size);
public sealed record Rdr2VulkanPreview(uint AppId, string GameDirectory, string Prefix, SteamOptionChange SteamOptions,
    IReadOnlyList<ProfileFile> Files, IReadOnlyList<string> Blockers, string ReviewToken,
    string? AsiSourceRoot, IReadOnlyList<Rdr2PreservedMod> PreservedAsiMods);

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

    public Rdr2VulkanPreview Preview(string steamRoot, string? currentOptions, string? asiSourceRoot = null)
    {
        var scope = Resolve(steamRoot);
        return Review(scope, currentOptions, NormalizeAsiRoot(scope, asiSourceRoot));
    }

    public TransactionResult Install(string steamRoot, string currentOptions, string reviewToken, string reshadeZip,
        string loaderZip, string addon, bool confirmedOffline, string? asiSourceRoot = null)
    {
        ProfileWorkflow.ConfirmOffline(confirmedOffline);
        var scope = Resolve(steamRoot);
        var review = Review(scope, currentOptions, NormalizeAsiRoot(scope, asiSourceRoot));
        if (review.ReviewToken != reviewToken)
            throw new TransactionRefusedException("The installation, prefix, files or options changed. Review the Vulkan profile again.");
        if (review.Blockers.FirstOrDefault() is { } blocker)
            throw new TransactionRefusedException(blocker);
        return Rdr2VulkanAssets.ApplyVerified(store, scope, reshadeZip, loaderZip, addon, review.AsiSourceRoot,
            review.AsiSourceRoot is null ? null : AsiFingerprint(review.PreservedAsiMods));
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
            CheckRuntime(scope, inventory);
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
        var published = RequireOwned(scope, store.PublishedInventory(scope));
        RequireReviewed(published, reviewedId);
        CheckRuntime(scope, published);
        return store.WithVerifiedInstallation(scope, (game, inventory) =>
        {
            RequireReviewed(RequireOwned(scope, inventory), published.Id);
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
        var published = RequireOwned(scope, store.PublishedInventory(scope));
        RequireReviewed(published, reviewedId);
        CheckRuntime(scope, published);
        if (SteamLaunchOptions.ProposeRdr2Vulkan(currentOptions, published.Profile!.PreservedAsiRoot is not null).Status
            != SteamOptionStatus.AlreadyConfigured)
            throw new TransactionRefusedException("Apply the reviewed Vulkan launch options in Steam first and pass the actual options.");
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

    private static Rdr2VulkanPreview Review(TransactionScope scope, string? currentOptions, string? asiRoot)
    {
        List<Rdr2PreservedMod> preserved = [];
        var blockers = RuntimeBlockers(scope, asiRoot, preserved);
        using var game = OpenChecked(scope);
        var names = game.Names().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = Rdr2VulkanAssets.DescribeTargets();
        foreach (var file in targets)
            if (names.Contains(file.Path))
                blockers.Add($"Target already exists: {file.Path}.");
        if (names.Any(ProfileConfiguration.IsReShadeConfig))
            blockers.Add("A ReShade INI already exists. Review it manually; this profile will not overwrite it.");
        var options = SteamLaunchOptions.ProposeRdr2Vulkan(currentOptions, asiRoot is not null);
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
            targets.Select(file => file with { Path = Path.Combine(scope.InstallationDirectory, file.Path) }).ToArray(), blockers, "",
            asiRoot, preserved);
        var token = FileImage.Hash(JsonSerializer.SerializeToUtf8Bytes(new { scope.ExpectedInstallationIdentity, scope.ExpectedPrefixIdentity, view }));
        return view with { ReviewToken = token };
    }

    private const int MaxSettingsBytes = 1024 * 1024;

    private static void CheckRuntime(TransactionScope scope, TransactionInventory inventory)
    {
        List<Rdr2PreservedMod> preserved = [];
        string? root = NormalizeAsiRoot(scope, inventory.Profile!.PreservedAsiRoot);
        if (RuntimeBlockers(scope, root, preserved).FirstOrDefault() is { } blocker)
            throw new TransactionRefusedException(blocker);
        if (root is not null && AsiFingerprint(preserved) != inventory.Profile.PreservedAsiSha256)
            throw new TransactionRefusedException("The preserved ASI files or links changed. Remove and review this profile again before launch.");
    }

    private static string AsiFingerprint(IReadOnlyList<Rdr2PreservedMod> preserved) =>
        FileImage.Hash(JsonSerializer.SerializeToUtf8Bytes(preserved));

    private static string? NormalizeAsiRoot(TransactionScope scope, string? root)
    {
        if (root is null)
            return null;
        if (!Path.IsPathFullyQualified(root))
            throw new TransactionRefusedException("Select an absolute directory for the preserved ASI sources.");
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (root == "/" || new[] { scope.InstallationDirectory, scope.PrefixDirectory! }.Any(path => root == path
            || path.StartsWith(root + "/", StringComparison.Ordinal) || root.StartsWith(path + "/", StringComparison.Ordinal)))
            throw new TransactionRefusedException("The ASI source directory must be separate from the game and prefix.");
        using var checkedRoot = LinuxTransactionDirectory.Open(root);
        return root;
    }

    private static List<string> RuntimeBlockers(TransactionScope scope, string? asiRoot, List<Rdr2PreservedMod> preserved)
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
            if (ProfileWorkflow.IsAntiCheatMarker(name) || name.Contains("BattlEye", StringComparison.OrdinalIgnoreCase))
                blockers.Add($"Unvalidated coexistence: {name}. RHI will not remove it.");
            else if (asiRoot is not null && (name.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".asi", StringComparison.OrdinalIgnoreCase)))
            {
                if (preserved.Count >= 32)
                    throw new TransactionRefusedException("Too many existing ASI files to review.");
                preserved.Add(InspectAsi(game, asiRoot, name));
            }
            else if (ConflictingProxies.Contains(name) || extension.Equals(".asi", StringComparison.OrdinalIgnoreCase)
                || extension.StartsWith(".addon", StringComparison.OrdinalIgnoreCase)
                    && !name.Equals("renodx-rdr2vk.addon64", StringComparison.OrdinalIgnoreCase))
                blockers.Add($"Unvalidated coexistence: {name}. RHI will not remove it.");
        }
        if (asiRoot is not null && (preserved.Count < 2 || !preserved.Any(mod => mod.Name.Equals("dinput8.dll", StringComparison.OrdinalIgnoreCase))))
            blockers.Add("Keeping ASI mods requires the existing dinput8.dll loader and at least one .asi file.");
        return blockers;
    }

    private static Rdr2PreservedMod InspectAsi(LinuxTransactionDirectory game, string approvedRoot, string name)
    {
        if (!ModPlanRules.IsSimpleFileName(name))
            throw new TransactionRefusedException("An ASI file name is unsafe to review.");
        string? target = game.ReadLinkIfPresent(name);
        const int maxAsiBytes = 32 * 1024 * 1024;
        FileImage? image;
        if (target is null)
            image = game.Read(name, maxAsiBytes, gameTarget: true);
        else
        {
            if (!Path.IsPathFullyQualified(target) || Path.GetFullPath(target) != target
                || !target.StartsWith(approvedRoot + "/", StringComparison.Ordinal) || Path.GetFileName(target) != name)
                throw new TransactionRefusedException($"'{name}' does not link directly to the approved ASI source directory.");
            using var source = LinuxTransactionDirectory.Open(Path.GetDirectoryName(target)!);
            image = source.Read(name, maxAsiBytes, gameTarget: true);
        }
        if (image is null)
            throw new TransactionRefusedException($"'{name}' disappeared during review.");
        using var stream = new MemoryStream(image.Bytes, writable: false);
        var machine = PeHeaderReader.ReadMachine(stream);
        stream.Position = 0;
        using var pe = new System.Reflection.PortableExecutable.PEReader(stream);
        if (machine != MachineType.x64 || pe.PEHeaders.PEHeader is null || !pe.PEHeaders.IsDll)
            throw new TransactionRefusedException($"'{name}' is not an ordinary x64 ASI module or DLL.");
        return new(name, target, image.Sha256, image.Bytes.Length);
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
