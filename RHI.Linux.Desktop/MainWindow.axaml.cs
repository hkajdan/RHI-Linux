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
    private bool busy;

    private SteamSource? Source => (SourcePicker.SelectedItem as SourceRow)?.Source;
    private GameRow? Selection => GamePicker.SelectedItem as GameRow;

    public MainWindow() : this(null) { }

    public MainWindow(string? root)
    {
        explicitRoot = root;
        InitializeComponent();
        Opened += async (_, _) => await RefreshAsync();
        SizeChanged += (_, _) => FitSpotlight();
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
        HelpButton.Click += (_, _) => OpenDrawer("Help", "Select a cover to open its game page. Open ReShade or RenoDX HDR to review a supported profile. Steam launch options remain manual.\n\nClassic+, Tabs and the dimmed Windows features have not been ported.");
        ReshadeTile.Click += (_, _) => ShowProfile("ReShade");
        RenodxTile.Click += (_, _) => ShowProfile("RenoDX HDR");
        ManageTile.Click += (_, _) => ShowManagement();
        DrawerClose.Click += (_, _) => CloseDrawer();
        Scrim.PointerPressed += (_, _) => { if (!busy) CloseDrawer(); };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || busy || !Drawer.IsVisible)
                return;
            if (ReviewPanel.IsVisible) CloseReview();
            else CloseDrawer();
            e.Handled = true;
        };
        CurrentOptions.TextChanged += (_, _) => { if (!restoring) CloseReview(); };
        PlanButton.Click += async (_, _) => await ReviewInstallAsync();
        RestoreButton.Click += (_, _) => ReviewRestore();
        CancelButton.Click += (_, _) => CloseReview();
        ConfirmCheck.IsCheckedChanged += (_, _) => UpdateApplyButton();
        ApplyButton.Click += async (_, _) => await ApplyAsync();
    }

    private void FitSpotlight()
    {
        bool compact = Bounds.Height < 670 || Bounds.Width < 950;
        bool shortWindow = Bounds.Height < 560;
        Classes.Set("compact", compact);
        Classes.Set("shortWindow", shortWindow);
        Banner.Height = compact ? Math.Clamp(Bounds.Height * .35, 156, 218)
            : Math.Clamp((Bounds.Width - 40) / (3840.0 / 1240.0), 310, Math.Clamp(Bounds.Height * .37, 310, 465));
        HeroHeader.Margin = new Avalonia.Thickness(shortWindow ? 14 : 24);
        Headline.FontSize = shortWindow ? 25 : compact ? 30 : 44;
        DrawerSheet.Width = Math.Min(500, Bounds.Width - 14);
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
                    if (game.DuplicateAppId || !ProfileWorkflow.HasPinnedProfile(game.AppId)
                        || game.Prefix.Status != SteamPrefixStatus.Found)
                        continue;
                    try
                    {
                        if (profiles.GetManagedInventory(source.Root, game.AppId) is { } entry)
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
        string[] titles = games.Where(row => ProfileWorkflow.HasPinnedProfile(row.Game.AppId))
            .Select(row => row.Title).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        OpenDrawer("Available Mods", titles.Length == 0 ? "No pinned ReShade + RenoDX profiles for the selected Steam library."
            : "Pinned ReShade + RenoDX profiles in this library:\n\n" + string.Join("\n", titles));
    }

    private void ShowManagement()
    {
        if (Selection is not { } row)
            return;
        var game = row.Game;
        OpenDrawer("Management", $"Install folder\n{game.GameDirectory}\n\nProton prefix: {game.Prefix.Status}"
            + string.Concat(game.Prefix.Candidates.Select(prefix => "\n" + prefix.Path)));
    }

    private void ShowProfile(string title)
    {
        if (Selection is not { } row || !ProfileWorkflow.HasPinnedProfile(row.Game.AppId))
            return;
        OpenDrawer(title, "This Linux profile installs ReShade and RenoDX together.");
        ProfilePanel.IsVisible = true;
    }

    private void OpenDrawer(string title, string copy, bool sources = false)
    {
        CloseReview();
        ProfilePanel.IsVisible = false;
        DrawerTitle.Text = title;
        DrawerText.Text = copy;
        SourcePicker.IsVisible = sources;
        Drawer.IsVisible = true;
        DrawerScroller.Offset = default;
        DrawerClose.Focus();
    }

    private void CloseDrawer()
    {
        CloseReview();
        Drawer.IsVisible = false;
        ProfilePanel.IsVisible = false;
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
        CloseReview();
        if (Source is not { } source || Selection is not { } row)
        {
            SetHeroArt(null);
            GameSections.IsVisible = Badges.IsVisible = LaunchButton.IsVisible = Diagnostics.IsVisible = false;
            Headline.Text = Source is null ? "No Steam library found" : "No games match this view";
            Details.Text = Source is null ? "Open Steam once, then select Refresh. For a custom location, launch RHI with --steam-root."
                : "Try another search or choose All below the cover shelf.";
            Announce(Source is null ? "Waiting for a Steam library." : "No games shown.");
            return;
        }
        inventory = null;
        CurrentOptions.Text = "";
        var game = row.Game;
        Headline.Text = row.Title;
        Details.Text = game.GameDirectory;
        SetHeroArt(SteamArtwork.Find(source.Root, game.AppId, hero: true));
        GameSections.IsVisible = Badges.IsVisible = LaunchButton.IsVisible = true;
        SourceBadge.Text = source.Kind == SteamSourceKind.Flatpak ? "Steam Flatpak" : "Steam";
        var target = ProfileWorkflow.GetPinnedTarget(game.AppId);
        ArchitectureText.Text = target?.Architecture;
        ApiText.Text = target?.Api.ToString().Replace("DirectX", "DX", StringComparison.Ordinal);
        ApiBadge.IsVisible = ArchitectureBadge.IsVisible = target is not null;
        ReshadeTile.IsEnabled = RenodxTile.IsEnabled = target is not null;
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
        string state = inventory?.Phase switch
        {
            TransactionPhase.Installed => "Installed by RHI",
            TransactionPhase.Applying => "Installation interrupted",
            TransactionPhase.Restoring => "Restoration interrupted",
            _ => ReshadeTile.IsEnabled ? "Not installed by RHI" : "No pinned profile"
        };
        ReShadeState.Text = RenoDxState.Text = state;
        var stateColor = inventory?.Phase == TransactionPhase.Installed ? "#5ECB7D" : "#A0AABB";
        ReShadeState.Foreground = RenoDxState.Foreground = Brush.Parse(stateColor);
        if (Source is { } source && Selection is { } row && inventory is { } current)
        {
            transactions[(source.Root, row.Game.AppId, row.Game.Library)] = current;
            GameCountText.Text = $"{(GamePicker.ItemsSource as GameRow[])?.Length ?? 0} shown  ·  "
                + $"{games.Count(item => transactions.TryGetValue((source.Root, item.Game.AppId, item.Game.Library), out var entry) && entry.Phase == TransactionPhase.Installed)} ReShade";
        }
        ManagedState.Text = inventory?.Phase switch
        {
            TransactionPhase.Installed => "Installed by RHI. Restoration only touches files in this transaction.",
            TransactionPhase.Applying => "An installation was interrupted. Use `profile resume` in the CLI before reviewing it again.",
            TransactionPhase.Restoring => "Restoration was interrupted. Review it to continue.",
            TransactionPhase.Removed => "Restored. No files are currently managed by this transaction.",
            _ => "This action is limited to the pinned offline profile. A unique installation and an initialized Proton prefix are required."
        };
    }

    private async Task ReviewInstallAsync()
    {
        if (Source is not { } source || Selection is not { } row)
            return;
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
        ReviewHeading.Text = "Restoration plan";
        ReviewText.Text = "Remove the files recorded in the RHI transaction:\n"
            + string.Join("\n", inventory.Files.Select(file => file.Name))
            + "\n\nIf a file was changed externally, RHI will stop. Restore the original launch options in Steam separately.";
        ConfirmLabel.Text = "Steam and the game are closed.";
        ApplyButton.Content = "Restore original files";
        ApplyButton.IsVisible = ConfirmCheck.IsVisible = true;
        ReviewPanel.IsVisible = true;
        Announce("Review restoration before changing any files.");
        FocusReview();
    }

    private async Task ApplyAsync()
    {
        if (Source is not { } source || Selection is not { } row || ConfirmCheck.IsChecked != true)
            return;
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
                    return profiles.Remove(source.Root, row.Game.AppId, id);
                if (source.Kind == SteamSourceKind.Flatpak)
                {
                    var refreshed = (await SteamDiscovery.DiscoverAsync(source.Root)).Sources.Single();
                    var current = refreshed.Scan.Games.SingleOrDefault(item => item.AppId == row.Game.AppId);
                    if (current is null || !FlatpakCanUse(refreshed, current))
                        throw new IOException("Steam Flatpak access changed. Check Library access and review a new plan.");
                }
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
            Announce(remove ? "Restoration complete. Check the original launch options in Steam."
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
        restoring = false;
        ReviewPanel.IsVisible = ProposedOptions.IsVisible = ConfirmCheck.IsVisible = ApplyButton.IsVisible = false;
        ConfirmCheck.IsChecked = false;
    }

    private void UpdateApplyButton() => ApplyButton.IsEnabled = ConfirmCheck.IsChecked == true;

    private async Task<bool> RunAsync(string pending, Func<Task> action)
    {
        if (busy)
            return false;
        busy = BusyBar.IsVisible = true;
        Workspace.IsEnabled = RefreshButton.IsEnabled = AccessButton.IsEnabled = ModsButton.IsEnabled = HelpButton.IsEnabled = false;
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
            Workspace.IsEnabled = RefreshButton.IsEnabled = AccessButton.IsEnabled = ModsButton.IsEnabled = HelpButton.IsEnabled = true;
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
