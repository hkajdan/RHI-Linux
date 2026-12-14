using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using RHI.Linux.Profiles;
using RHI.Linux.Transactions;

namespace RHI.Linux.Desktop;

public sealed partial class MainWindow : Window
{
    private sealed record SourceRow(SteamSource Source)
    {
        public string Label => $"Steam {(Source.Kind == SteamSourceKind.Flatpak ? "Flatpak" : "native")}  ·  {Source.Root}";
    }

    private sealed record GameRow(SteamGame Game, string? CoverPath)
    {
        public string Title => Game.Name ?? Path.GetFileName(Game.GameDirectory);
        public string? Api => DesktopTarget(Game.AppId)?.Api.ToString().Replace("DirectX", "DX", StringComparison.Ordinal);
    }

    private sealed record LibrarySnapshot(SteamDiscoveryResult Discovery,
        Dictionary<(string Root, uint AppId, string Library), TransactionInventory> Transactions);
    private Dictionary<(string Root, uint AppId, string Library), TransactionInventory> transactions = new();
    private GameRow[] games = [];
    private bool updatingSelection;
    private bool installedOnly;

    private readonly string? explicitRoot;
    private readonly ProfileWorkflow profiles = new();
    private ProfileWorkflow.ReviewedPlan? plan;
    private TransactionInventory? inventory;
    private bool restoring;
    private bool launching;
    private bool busy;

    private SteamSource? Source => (SourcePicker.SelectedItem as SourceRow)?.Source;
    private GameRow? Selection => GamePicker.SelectedItem as GameRow;

    public MainWindow() : this(null) { }

    public MainWindow(string? root)
    {
        explicitRoot = root;
        InitializeComponent();
        InitializeLayouts();
        InitializeProfileSettings();
        InitializeVulkanProfile();
        Opened += async (_, _) => await RefreshAsync();
        SizeChanged += (_, _) => FitLayout();
        Closing += (_, e) => { if (busy) e.Cancel = true; };
        Closed += (_, _) => SetHeroArt(null);
        RefreshButton.Click += async (_, _) => await RefreshAsync();
        SourcePicker.SelectionChanged += (_, _) =>
        {
            if (!busy)
            {
                PopulateGames();
                ShowGame();
                ShowAccess();
            }
        };
        GamePicker.SelectionChanged += (_, _) =>
        {
            if (!busy && !updatingSelection)
            {
                CloseDrawer();
                ShowGame();
            }
        };
        SearchBox.TextChanged += (_, _) => { if (!busy && ApplyFilter()) ShowGame(); };
        SortButton.IsCheckedChanged += (_, _) =>
        {
            SortButton.Content = SortButton.IsChecked == true ? "Z–A" : "A–Z";
            if (!busy && ApplyFilter()) ShowGame();
        };
        AllFilter.IsCheckedChanged += (_, _) => { if (AllFilter.IsChecked == true) ChangeFilter(false); };
        InstalledFilter.IsCheckedChanged += (_, _) => { if (InstalledFilter.IsChecked == true) ChangeFilter(true); };
        AccessButton.Click += (_, _) => ShowAccess();
        ModsButton.Click += (_, _) => ShowAvailableMods();
        HelpButton.Click += (_, _) => OpenDrawer("Help", "Select a game in the library. Choose Classic+, Tabs or Spotlight in the top bar. Open ReShade or RenoDX HDR to review a supported profile. Steam launch options remain manual.\n\nDimmed controls are unavailable in this Linux build.");
        ReshadeTile.Click += (_, _) => ShowProfile("ReShade");
        RenodxTile.Click += (_, _) => ShowProfile("RenoDX HDR");
        ManageTile.Click += (_, _) => ShowManagement();
        DrawerClose.Click += (_, _) => CloseDrawer();
        Scrim.PointerPressed += (_, _) => { if (!busy) CloseDrawer(); };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || busy || (!Drawer.IsVisible && !ProfileEditor.IsVisible))
                return;
            if (ReviewPanel.IsVisible && !libraryReview) CloseReview();
            else CloseDrawer();
            e.Handled = true;
        };
        CurrentOptions.TextChanged += (_, _) => { if (!restoring && !launching) CloseReview(); };
        LaunchButton.Click += (_, _) => ReviewLaunch();
        PlanButton.Click += async (_, _) => await ReviewInstallAsync();
        RestoreButton.Click += (_, _) => ReviewRestore();
        CancelButton.Click += (_, _) =>
        {
            if (libraryReview) CloseDrawer();
            else CloseReview();
        };
        ConfirmCheck.IsCheckedChanged += (_, _) => UpdateApplyButton();
        ApplyButton.Click += async (_, _) => await ApplyAsync();
    }

    private async Task RefreshAsync()
    {
        CloseDrawer();
        string? previous = Source?.Root;
        var preferred = Selection?.Game.GameDirectory;
        if (!await RunAsync("Reading Steam libraries…", async () =>
        {
            var snapshot = await Task.Run(async () =>
            {
                var discovery = await SteamDiscovery.DiscoverAsync(explicitRoot);
                var managed = new Dictionary<(string, uint, string), TransactionInventory>();
                foreach (var source in discovery.Sources)
                foreach (var game in source.Scan.Games)
                {
                    if (game.DuplicateAppId || DesktopTarget(game.AppId) is null
                        || game.Prefix.Status != SteamPrefixStatus.Found)
                        continue;
                    try
                    {
                        if ((IsRdr2(game.AppId) ? rdr2.Inventory(source.Root) : profiles.GetManagedInventory(source.Root, game.AppId)) is { } entry)
                            managed[(source.Root, game.AppId, game.Library)] = entry;
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or BadImageFormatException) { }
                }
                return new LibrarySnapshot(discovery, managed);
            });
            transactions = snapshot.Transactions;
            var sources = snapshot.Discovery.Sources.Select(item => new SourceRow(item)).ToArray();
            SourcePicker.ItemsSource = sources;
            SourcePicker.SelectedItem = sources.FirstOrDefault(row => row.Source.Root == previous) ?? sources.FirstOrDefault();
            PopulateGames(preferred);
        }))
            return;
        ShowGame();
    }

    private void PopulateGames(string? preferred = null)
    {
        games = Source is { } source
            ? source.Scan.Games.Select(game => new GameRow(game, SteamArtwork.Find(source.Root, game.AppId, hero: false))).ToArray()
            : [];
        ApplyFilter(preferred);
    }

    private void ChangeFilter(bool onlyInstalled)
    {
        installedOnly = onlyInstalled;
        if (!busy && ApplyFilter()) ShowGame();
    }

    private bool ApplyFilter(string? preferred = null)
    {
        var before = Selection;
        preferred ??= before?.Game.GameDirectory;
        var search = SearchBox.Text?.Trim() ?? "";
        bool IsInstalled(GameRow item) => Source is { } source
            && transactions.TryGetValue((source.Root, item.Game.AppId, item.Game.Library), out var entry)
            && entry.Phase == TransactionPhase.Installed;
        var filtered = games.Where(item => (!installedOnly || IsInstalled(item))
            && (item.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                || item.Game.AppId.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(search, StringComparison.Ordinal)));
        var sorted = SortButton.IsChecked == true ? filtered.OrderByDescending(row => row.Title, StringComparer.CurrentCultureIgnoreCase)
            : filtered.OrderBy(row => row.Title, StringComparer.CurrentCultureIgnoreCase);
        var visible = sorted.ToArray();
        updatingSelection = true;
        try
        {
            GamePicker.ItemsSource = visible;
            GamePicker.SelectedItem = visible.FirstOrDefault(item => item.Game.GameDirectory == preferred) ?? visible.FirstOrDefault();
        }
        finally { updatingSelection = false; }
        GameCountText.Text = $"{visible.Length} shown  ·  {games.Count(IsInstalled)} ReShade";
        return !Equals(before, Selection);
    }

    private void ShowAccess()
    {
        if (Source is not { } source)
        {
            OpenDrawer("Settings", "No Steam library found. Open Steam once, then refresh. For a custom location, launch RHI with --steam-root.", sources: true);
            return;
        }
        var diagnostics = source.Scan.Diagnostics.Where(item => item.Code != "library-unavailable")
            .Select(item => $"{DiagnosticLabel(item.Code)}: {item.Path}");
        OpenDrawer("Library access", string.Join("\n\n", source.Libraries.Select(Describe).Concat(diagnostics)), sources: true);
    }

    private void ShowAvailableMods()
    {
        string[] titles = games.Where(row => DesktopTarget(row.Game.AppId) is not null)
            .Select(row => row.Title).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        OpenDrawer("Available Mods", titles.Length == 0 ? "No pinned ReShade + RenoDX profiles for the selected Steam library."
            : "Pinned ReShade + RenoDX profiles in this library:\n\n" + string.Join("\n", titles));
    }

    private void ShowManagement()
    {
        if (Selection is not null)
            OpenDrawer("Management", ManagementSummary());
    }

    private void ShowProfile(string title)
    {
        if (Selection is not { } row || DesktopTarget(row.Game.AppId) is null)
            return;
        string description = IsRdr2(row.Game.AppId)
            ? "Experimental Vulkan profile for Story Mode only. Uses a layer scoped to this Proton prefix."
            : "This Linux profile installs ReShade and RenoDX together.";
        if (layout == MainLayout.Tabs && currentTab is not null)
            SelectTab(null);
        if (layout == MainLayout.Classic)
            ClassicComponents.IsExpanded = true;
        if (layout == MainLayout.Spotlight)
        {
            OpenDrawer(title, description);
            MoveEditor(DrawerProfileHost);
            InlineProfileHeader.IsVisible = false;
        }
        else
        {
            CloseDrawer();
            MoveEditor(layout == MainLayout.Classic ? ClassicProfileHost : TabsProfileHost);
            InlineProfileTitle.Text = title + " — ReShade + RenoDX profile";
            InlineProfileHeader.IsVisible = true;
        }
        ProfileEditor.IsVisible = true;
        if (layout != MainLayout.Spotlight)
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (!ProfileEditor.IsVisible || Drawer.IsVisible)
                    return;
                CurrentOptions.Focus();
                InlineProfileHeader.BringIntoView();
            }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OpenDrawer(string title, string copy, bool sources = false)
    {
        CloseProfile();
        DrawerTitle.Text = title;
        DrawerText.Text = copy;
        SourcePicker.IsVisible = sources;
        Drawer.IsVisible = true;
        DrawerScroller.Offset = default;
        DrawerClose.Focus();
    }

    private void CloseDrawer()
    {
        CloseProfile();
        Drawer.IsVisible = false;
    }

    private void SetHeroArt(string? path)
    {
        var previous = HeroArt.Source as Bitmap;
        HeroArt.Source = SteamArtwork.Open(path, 1600);
        HeroArt.IsVisible = HeroArt.Source is not null;
        previous?.Dispose();
    }

    private void ShowGame()
    {
        CloseDrawer();
        inventory = null;
        if (Source is not { } source || Selection is not { } row)
        {
            SyncProfileActions();
            Badges.IsVisible = LaunchButton.IsVisible = Diagnostics.IsVisible = false;
            SyncLayoutContent();
            Headline.Text = Source is null ? "No Steam library found" : "No games match this view";
            Details.Text = Source is null ? "Open Steam once, then select Refresh. For a custom location, launch RHI with --steam-root."
                : "Try another search or choose All below the cover shelf.";
            Announce(Source is null ? "Waiting for a Steam library." : "No games shown.");
            return;
        }
        CurrentOptions.Text = "";
        var game = row.Game;
        Headline.Text = row.Title;
        Details.Text = game.GameDirectory;
        Badges.IsVisible = LaunchButton.IsVisible = true;
        SyncLayoutContent();
        SourceBadge.Text = source.Kind == SteamSourceKind.Flatpak ? "Steam Flatpak" : "Steam";
        var target = DesktopTarget(game.AppId);
        ArchitectureText.Text = target?.Architecture;
        ApiText.Text = target?.Api.ToString().Replace("DirectX", "DX", StringComparison.Ordinal);
        ApiBadge.IsVisible = ArchitectureBadge.IsVisible = target is not null;
        ReshadeTile.IsEnabled = RenodxTile.IsEnabled = TabsReshadeTile.IsEnabled = TabsRenodxTile.IsEnabled =
            ClassicReshadeAction.IsEnabled = ClassicRenodxAction.IsEnabled = target is not null;
        Diagnostics.IsVisible = false;
        var access = RelevantLibraries(source, game);
        var issue = access.FirstOrDefault(library => library.Host != SteamHostAccess.Readable
            || library.Sandbox is SteamSandboxAccess.Hidden or SteamSandboxAccess.Unknown or SteamSandboxAccess.ReadOnly);
        if (issue is not null)
        {
            Diagnostics.Text = Describe(issue);
            Diagnostics.IsVisible = true;
        }

        if (target is null)
        {
            UpdateInventory();
            Announce("No pinned ReShade + RenoDX profile for this game.");
            return;
        }
        PlanButton.IsEnabled = !game.DuplicateAppId && game.GameDirectoryExists && game.Prefix.Status == SteamPrefixStatus.Found;
        transactions.TryGetValue((source.Root, game.AppId, game.Library), out inventory);
        UpdateInventory();
        Announce("Review the plan before changing any files.");
    }

    private void UpdateInventory()
    {
        RestoreButton.IsVisible = inventory?.Phase is TransactionPhase.Installed or TransactionPhase.Restoring;
        LaunchButton.IsEnabled = inventory?.Phase == TransactionPhase.Installed;
        string state = inventory?.Phase switch
        {
            TransactionPhase.Installed => "Installed by RHI",
            TransactionPhase.Applying => "Installation interrupted",
            TransactionPhase.Updating => "Update interrupted",
            TransactionPhase.Restoring => "Restoration interrupted",
            _ => ReshadeTile.IsEnabled ? "Not installed by RHI" : "No pinned profile"
        };
        ReShadeState.Text = RenoDxState.Text = TabsReShadeState.Text = TabsRenoDxState.Text =
            ClassicReShadeState.Text = ClassicRenoDxState.Text = state;
        var stateColor = inventory?.Phase == TransactionPhase.Installed ? "#7FE0A0" : "#AEB7C7";
        ReShadeState.Foreground = RenoDxState.Foreground = TabsReShadeState.Foreground = TabsRenoDxState.Foreground =
            ClassicReShadeState.Foreground = ClassicRenoDxState.Foreground = Brush.Parse(stateColor);
        if (Source is { } source && Selection is { } row && inventory is { } current)
        {
            transactions[(source.Root, row.Game.AppId, row.Game.Library)] = current;
            GameCountText.Text = $"{(GamePicker.ItemsSource as GameRow[])?.Length ?? 0} shown  ·  "
                + $"{games.Count(item => transactions.TryGetValue((source.Root, item.Game.AppId, item.Game.Library), out var entry) && entry.Phase == TransactionPhase.Installed)} ReShade";
        }
        SyncProfileActions();
        ManagedState.Text = inventory?.Phase switch
        {
            TransactionPhase.Installed => (inventory.Profile is { } pin ? $"ReShade {pin.ReShadeVersion} · " : "")
                + $"{inventory.Files.Count} files managed by RHI.",
            TransactionPhase.Applying or TransactionPhase.Updating => "An installation or update was interrupted. Resume the profile before launching.",
            TransactionPhase.Restoring => "Restoration was interrupted. Review it to continue.",
            TransactionPhase.Removed => "Restored. No files are currently managed by this transaction.",
            _ => "This action is limited to the pinned offline profile. A unique installation and an initialized Proton prefix are required."
        };
    }

    private async Task ReviewInstallAsync()
    {
        if (Source is not { } source || Selection is not { } row)
            return;
        if (IsRdr2(row.Game.AppId))
        {
            await ReviewVulkanInstallationAsync(source, row.Game);
            return;
        }
        CloseReview();
        string options = CurrentOptions.Text ?? "";
        await RunAsync("Checking executable and profile targets…", async () =>
        {
            plan = await Task.Run(() => profiles.Review(source.Root, row.Game.AppId, options));
            var preview = plan.Preview;
            var blockers = preview.InstallBlockers.ToList();
            if (preview.OccupiedTargets.Count != 0)
                blockers.Add("Targets already exist: " + string.Join(", ", preview.OccupiedTargets) + ".");
            if (source.Kind == SteamSourceKind.Flatpak && !FlatpakCanUse(source, row.Game))
                blockers.Add("Steam Flatpak needs verified read/write access to the game and prefix libraries. Review Library access and rescan.");
            ReviewHeading.Text = "Installation plan";
            ReviewText.Text = $"{preview.Api} · {preview.Architecture}\n" +
                string.Join("\n", preview.Files.Select(file => file.Path)) + "\n\n" +
                "This checks file compatibility, not Proton loading or HDR." +
                (blockers.Count == 0 ? "" : "\n\nInstallation blocked:\n" + string.Join("\n", blockers));
            ProposedOptions.Text = preview.SteamOptions.Proposal;
            ProposedOptions.IsVisible = !string.IsNullOrEmpty(ProposedOptions.Text);
            ConfirmLabel.Text = "Steam and the game are closed. I will use this profile offline, in single-player, without active anti-cheat.";
            ApplyButton.Content = "Install verified files";
            ApplyButton.IsVisible = ConfirmCheck.IsVisible = blockers.Count == 0;
            ReviewPanel.IsVisible = true;
            Announce(blockers.Count == 0 ? "Plan ready. Review the files and confirm before installing." : "No files changed.");
            FocusReview();
        });
    }

    private void ReviewRestore()
    {
        if (inventory is null)
            return;
        CloseReview();
        restoring = true;
        ReviewHeading.Text = "Remove managed mods";
        ReviewText.Text = "Restore only the files recorded in this RHI transaction:\n"
            + string.Join("\n", inventory.Files.Select(file => file.Name))
            + (inventory.WineVulkanRegistryValue is null ? "" : "\nThe Vulkan registry value in the Proton prefix will also be removed.")
            + "\n\nRHI stops if a managed file changed. Before launching without mods, restore the original Steam launch options and check for third-party mods. ReShade settings stay in place.";
        ConfirmLabel.Text = "Steam and the game are closed.";
        ApplyButton.Content = "Restore original files";
        ApplyButton.IsVisible = ConfirmCheck.IsVisible = true;
        ReviewPanel.IsVisible = true;
        Announce("Review restoration before changing any files.");
        FocusReview();
    }

    private void ReviewLaunch()
    {
        if (inventory?.Phase != TransactionPhase.Installed)
            return;
        ShowProfile("Launch");
        launching = true;
        ProfileActions.IsVisible = false;
        ReviewHeading.Text = "Launch through Steam";
        ReviewText.Text = "Paste the options currently configured in Steam above. This uses the desktop’s default Steam client; check that it matches the selected source. RHI does not change the options.";
        ConfirmLabel.Text = "Use this profile offline, in single-player, without active anti-cheat.";
        ApplyButton.Content = "Launch";
        ApplyButton.IsVisible = ConfirmCheck.IsVisible = ReviewPanel.IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (launching)
                CurrentOptions.Focus();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private async Task ApplyAsync()
    {
        if (ConfirmCheck.IsChecked != true)
            return;
        if (reviewedProfileAction is { } action)
        {
            await action();
            return;
        }
        if (Source is not { } source || Selection is not { } row)
            return;
        if (launching)
        {
            if (inventory?.Phase != TransactionPhase.Installed)
                return;
            string transactionId = inventory.Id;
            string options = CurrentOptions.Text ?? "";
            await RunAsync("Checking and handing off to Steam…", async () =>
            {
                var result = await Task.Run(async () =>
                {
                    await RequireFlatpakAccessAsync(source, row.Game.AppId);
                    return IsRdr2(row.Game.AppId)
                        ? await rdr2.LaunchAsync(source.Root, options, confirmedOffline: true, reviewedId: transactionId)
                        : await profiles.LaunchAsync(source.Root, row.Game.AppId, options,
                            confirmedOffline: true, reviewedTransactionId: transactionId);
                });
                CloseDrawer();
                Announce($"Handed {result.SteamUri} to the desktop Steam handler. Game loading is not verified.");
            });
            return;
        }
        bool remove = restoring;
        var reviewed = plan;
        string? id = inventory?.Id;
        if (remove ? id is null : reviewed is null)
            return;
        if (!await RunAsync(remove ? "Restoring the recorded files…" : "Downloading, verifying and installing pinned files…", async () =>
        {
            var result = await Task.Run(async () =>
            {
                if (remove)
                    return IsRdr2(row.Game.AppId) ? rdr2.Remove(source.Root, true, id)
                        : profiles.WithoutManagedMods(source.Root, row.Game.AppId, true, id).Restoration;
                await RequireFlatpakAccessAsync(source, row.Game.AppId);
                return await profiles.InstallReviewedAsync(reviewed!, confirmedOffline: true);
            });
            inventory = result.Inventory;
            UpdateInventory();
            CloseReview();
            if (remove && installedOnly)
            {
                CloseDrawer();
                ApplyFilter();
                ShowGame();
            }
            Announce(remove ? "Managed mods removed. ReShade settings and Steam launch options were not changed."
                : "Verified files installed. Review the proposed launch options before starting Steam.");
            if (!remove && reviewed!.Preview.SteamOptions.Proposal is { } proposal)
            {
                ReviewHeading.Text = "Installation complete";
                ReviewText.Text = "Set these launch options manually in Steam if needed. No launch options were changed by RHI.";
                ProposedOptions.Text = proposal;
                ProposedOptions.IsVisible = ReviewPanel.IsVisible = true;
                FocusReview();
            }
        }))
            CloseReview();
    }

    private static async Task RequireFlatpakAccessAsync(SteamSource source, uint appId)
    {
        if (source.Kind != SteamSourceKind.Flatpak)
            return;
        var refreshed = (await SteamDiscovery.DiscoverAsync(source.Root)).Sources.Single();
        var games = refreshed.Scan.Games.Where(item => item.AppId == appId).Take(2).ToArray();
        if (games.Length != 1 || !FlatpakCanUse(refreshed, games[0]))
            throw new IOException("Steam Flatpak access or installation changed. Check Library access and review again.");
    }

    private void FocusReview()
    {
        // The confirmation may be below the scroll viewport at small window sizes.
        var button = ConfirmCheck.IsVisible ? (Control)ConfirmCheck : CancelButton;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!ReviewPanel.IsVisible || !button.IsVisible)
                return;
            button.Focus();
            button.BringIntoView();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void CloseReview()
    {
        plan = null;
        reviewedProfileAction = null;
        libraryReview = false;
        ProfilePanel.IsVisible = true;
        ConfigInputs.IsVisible = ConfigPreviewText.IsVisible = VulkanAssetsPanel.IsVisible = false;
        restoring = launching = false;
        ProfileActions.IsVisible = true;
        ReviewPanel.IsVisible = ProposedOptions.IsVisible = ConfirmCheck.IsVisible = ApplyButton.IsVisible = false;
        ConfirmCheck.IsChecked = false;
    }

    private void UpdateApplyButton() => ApplyButton.IsEnabled = ConfirmCheck.IsChecked == true
        && (!VulkanAssetsPanel.IsVisible || HasVulkanAssetPaths());

    private async Task<bool> RunAsync(string pending, Func<Task> action)
    {
        if (busy)
            return false;
        busy = BusyBar.IsVisible = true;
        Workspace.IsEnabled = HeaderActions.IsEnabled = ModsButton.IsEnabled = false;
        Announce(pending);
        try
        {
            await action();
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or BadImageFormatException or HttpRequestException or TimeoutException
            or OperationCanceledException or Win32Exception or PlatformNotSupportedException)
        {
            Announce(ex.Message, error: true);
            return false;
        }
        finally
        {
            busy = BusyBar.IsVisible = false;
            Workspace.IsEnabled = HeaderActions.IsEnabled = ModsButton.IsEnabled = true;
        }
    }

    private void Announce(string message, bool error = false)
    {
        Status.Text = message;
        Status.Foreground = error ? Brush.Parse("#FFE07070") : Brush.Parse("#FFE8ECF2");
    }

    private static SteamLibraryAccess[] RelevantLibraries(SteamSource source, SteamGame game) =>
        source.Libraries.Where(library => library.Path == game.Library ||
            game.Prefix.Candidates.Any(candidate => candidate.Path.StartsWith(library.Path.TrimEnd('/') + "/steamapps/", StringComparison.Ordinal)))
            .ToArray();

    private static bool FlatpakCanUse(SteamSource source, SteamGame game)
    {
        var libraries = RelevantLibraries(source, game);
        return libraries.Any(library => library.Path == game.Library)
            && game.Prefix.Status == SteamPrefixStatus.Found
            && libraries.Any(library => game.Prefix.Candidates.Single().Path.StartsWith(
                library.Path.TrimEnd('/') + "/steamapps/", StringComparison.Ordinal))
            && libraries.All(library => library is { Host: SteamHostAccess.Readable, Sandbox: SteamSandboxAccess.ReadWrite });
    }

    private static string Describe(SteamLibraryAccess library)
    {
        string host = library.Host switch
        {
            SteamHostAccess.Readable => "readable",
            SteamHostAccess.Missing => "not mounted or no steamapps directory",
            SteamHostAccess.PermissionDenied => "permission denied",
            _ => "unavailable"
        };
        string sandbox = library.Sandbox switch
        {
            SteamSandboxAccess.NotApplicable => "",
            SteamSandboxAccess.ReadWrite => " · Steam Flatpak: read/write",
            SteamSandboxAccess.ReadOnly => " · Steam Flatpak: read-only. Check access to this library folder.",
            SteamSandboxAccess.Hidden => " · Steam Flatpak: hidden. Grant access only to this library folder if needed.",
            _ => " · Steam Flatpak: access could not be verified. Check the Flatpak installation and rescan."
        };
        return $"{library.Path}\nHost: {host}{sandbox}";
    }

    private static string DiagnosticLabel(string code) => code switch
    {
        "library-list-missing" => "Steam's library list is missing; open Steam once and rescan",
        "library-list-unreadable" => "Steam's library list cannot be read; check permissions",
        "library-list-invalid" or "library-entry-invalid" => "Incomplete or invalid library information",
        "manifest-unreadable" => "Game manifest inaccessible; check permissions",
        _ => "Game manifest incomplete or invalid"
    };
}
