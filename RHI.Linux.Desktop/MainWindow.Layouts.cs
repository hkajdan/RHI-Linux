using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;

namespace RHI.Linux.Desktop;

public sealed partial class MainWindow
{
    private sealed record GameSection(string Title, string Summary, bool IsManagement = false);

    // Keep the upstream section names and ordering. These views share the same scope and profile actions.
    private static readonly GameSection[] Sections =
    [
        new("Neural Rendering", "Neural rendering controls are not yet available on Linux."),
        new("DLSS / Streamline", "DLSS and Streamline management is not yet available on Linux."),
        new("Driver Settings", "Upstream NVIDIA driver profiles are Windows-specific."),
        new("Experimental", "No experimental components are available in this Linux build."),
        new("Management", "Game folder and Proton prefix", IsManagement: true),
        new("Extras", "ASI Loader and other optional components are not yet available on Linux.")
    ];

    private MainLayout layout;
    private GameSection? currentTab;
    private bool switchingLayout;
    private bool switchingTab;
    private IDataTemplate? shelfTemplate;
    private StackPanel? editorHost;
    private SelectableTextBlock? classicManagementText;

    private void InitializeLayouts()
    {
        shelfTemplate = GamePicker.ItemTemplate;
        editorHost = DrawerProfileHost;
        ClassicLayout.IsCheckedChanged += (_, _) => { if (ClassicLayout.IsChecked == true) ChangeLayout(MainLayout.Classic); };
        TabsLayout.IsCheckedChanged += (_, _) => { if (TabsLayout.IsChecked == true) ChangeLayout(MainLayout.Tabs); };
        SpotlightLayout.IsCheckedChanged += (_, _) => { if (SpotlightLayout.IsChecked == true) ChangeLayout(MainLayout.Spotlight); };
        TabsReshadeTile.Click += (_, _) => ShowProfile("ReShade");
        TabsRenodxTile.Click += (_, _) => ShowProfile("RenoDX HDR");
        ClassicReshadeAction.Click += (_, _) => ShowProfile("ReShade");
        ClassicRenodxAction.Click += (_, _) => ShowProfile("RenoDX HDR");
        InlineProfileClose.Click += (_, _) => CloseProfile();
        FolderButton.Click += async (_, _) => await OpenGameFolderAsync();
        ClassicComponents.PropertyChanged += (_, e) =>
        {
            if (layout == MainLayout.Classic && e.Property == Expander.IsExpandedProperty && !ClassicComponents.IsExpanded)
                CloseProfile();
        };
        GamePicker.AddHandler(PointerWheelChangedEvent, ScrollShelf, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        BuildSectionNavigation();
        ApplyLayout(LayoutPreferences.Read());
    }

    private void BuildSectionNavigation()
    {
        var tabs = new[] { new GameSection("Overview", "") }.Concat(Sections);
        foreach (var section in tabs)
        {
            GameSection? tab = section.Title == "Overview" ? null : section;
            var button = new RadioButton { GroupName = "GameTabs", Content = section.Title, Tag = tab };
            button.Classes.Add("gameTab");
            button.IsCheckedChanged += (_, _) =>
            {
                if (!switchingTab && button.IsChecked == true)
                    SelectTab(tab);
            };
            GameTabs.Children.Add(button);
            if (tab is null)
                continue;

            var tile = new Button
            {
                Content = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = section.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock
                        {
                            Text = section.IsManagement ? section.Summary : "Not yet available on Linux",
                            FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#AEB7C7")
                        }
                    }
                }
            };
            tile.Classes.Add("tile");
            tile.Click += (_, _) => SelectTab(tab);
            AtAGlance.Children.Add(tile);

            var text = new SelectableTextBlock
            {
                Text = section.Summary, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#AEB7C7")
            };
            if (section.IsManagement)
                classicManagementText = text;
            var expander = new Expander { Header = section.Title, Content = text };
            expander.Classes.Add("classicSection");
            ClassicExtraSections.Children.Add(expander);
        }
        SelectTab(null);
    }

    private void ChangeLayout(MainLayout requested)
    {
        if (switchingLayout || busy || requested == layout)
            return;
        ApplyLayout(requested);
        try { LayoutPreferences.Save(requested); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Announce($"Layout changed, but the preference could not be saved: {ex.Message}", error: true);
        }
    }

    private void ApplyLayout(MainLayout requested)
    {
        layout = requested;
        switchingLayout = true;
        updatingSelection = true;
        try
        {
            CloseDrawer();
            var active = Selection;
            bool shelf = layout == MainLayout.Spotlight;
            ClassicLayout.IsChecked = layout == MainLayout.Classic;
            TabsLayout.IsChecked = layout == MainLayout.Tabs;
            SpotlightLayout.IsChecked = shelf;

            Grid.SetRow(LibraryRail, shelf ? 1 : 0);
            Grid.SetRowSpan(LibraryRail, shelf ? 1 : 2);
            Grid.SetColumnSpan(LibraryRail, shelf ? 2 : 1);
            Grid.SetRow(LibraryTools, shelf ? 1 : 0);
            Grid.SetRow(GamePicker, shelf ? 0 : 1);
            LibraryGrid.RowDefinitions[1].Height = shelf ? GridLength.Auto : GridLength.Star;
            LibraryRail.BorderThickness = shelf ? new Thickness(0, 1, 0, 0) : new Thickness(0, 0, 1, 0);
            LibraryRail.Padding = shelf ? new Thickness(14, 8, 14, 9) : new Thickness(9, 8);
            AllFilter.Content = shelf ? "All" : "All Games";
            GamePicker.ItemsPanel = (ITemplate<Panel?>)Resources[shelf ? "ShelfItems" : "SidebarItems"]!;
            GamePicker.ItemTemplate = shelf ? shelfTemplate : (IDataTemplate)Resources["SidebarGame"]!;
            ScrollViewer.SetHorizontalScrollBarVisibility(GamePicker, shelf ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(GamePicker, shelf ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
            GamePicker.SelectedItem = active;

            HeroFrame.Background = shelf ? Brush.Parse("#10161F") : Brushes.Transparent;
            HeroFrame.BorderThickness = shelf ? new Thickness(1) : new Thickness(0);
            HeroFade.IsVisible = shelf;
            DetailScroller.Offset = default;
            FitLayout();
            SyncLayoutContent();
            if (active is not null)
                GamePicker.ScrollIntoView(active);
        }
        finally
        {
            switchingLayout = false;
            updatingSelection = false;
        }
    }

    private void FitLayout()
    {
        bool shelf = layout == MainLayout.Spotlight;
        bool compact = Bounds.Height < 670 || Bounds.Width < 950;
        bool shortWindow = Bounds.Height < 560;
        Classes.Set("compact", compact);
        Classes.Set("shortWindow", shortWindow);
        HeaderTagline.IsVisible = Bounds.Width >= 790;
        ModsButton.Content = HeaderTagline.IsVisible ? "Available Mods" : "Mods";
        double sidebar = compact ? 218 : 300;
        Workspace.ColumnDefinitions[0].Width = new GridLength(shelf ? 0 : sidebar);
        LibrarySearch.Width = shelf ? 248 : sidebar - 20;
        OverviewCards.Columns = compact ? 2 : 3;
        AtAGlance.Columns = compact ? 2 : 3;
        Banner.Height = !shelf ? double.NaN : compact ? Math.Clamp(Bounds.Height * .35, 156, 218)
            : Math.Clamp((Bounds.Width - 40) / (3840.0 / 1240.0), 310, Math.Clamp(Bounds.Height * .37, 310, 465));
        HeroHeader.Margin = shelf ? new Thickness(shortWindow ? 14 : 24) : new Thickness(0, 4, 0, 0);
        Headline.FontSize = layout switch
        {
            MainLayout.Classic => 21,
            MainLayout.Tabs => compact ? 26 : 32,
            _ => shortWindow ? 25 : compact ? 30 : 44
        };
        Headline.FontWeight = shelf ? FontWeight.ExtraBold : FontWeight.Bold;
        DrawerSheet.Width = Math.Min(500, Math.Max(300, Bounds.Width - 14));
    }

    private void SyncLayoutContent()
    {
        bool game = Selection is not null;
        GameSections.IsVisible = game && layout == MainLayout.Spotlight;
        ClassicSections.IsVisible = game && layout == MainLayout.Classic;
        TabsSections.IsVisible = game && layout == MainLayout.Tabs;
        if (layout == MainLayout.Spotlight && Source is { } source && Selection is { } row)
            SetHeroArt(SteamArtwork.Find(source.Root, row.Game.AppId, hero: true));
        else
            SetHeroArt(null);
        FolderButton.IsVisible = Selection?.Game.GameDirectoryExists == true;
        if (classicManagementText is not null)
            classicManagementText.Text = ManagementSummary();
        RefreshTabContent();
    }

    private void RefreshTabContent()
    {
        OverviewPage.IsVisible = currentTab is null;
        TabSection.IsVisible = currentTab is not null;
        TabSectionTitle.Text = currentTab?.Title;
        TabSectionText.Text = currentTab?.IsManagement == true ? ManagementSummary() : currentTab?.Summary;
    }

    private void SelectTab(GameSection? section)
    {
        if (busy)
            return;
        CloseProfile();
        currentTab = section;
        switchingTab = true;
        try
        {
            foreach (var button in GameTabs.Children.OfType<RadioButton>())
                button.IsChecked = Equals(button.Tag, section);
        }
        finally { switchingTab = false; }
        RefreshTabContent();
    }

    private string ManagementSummary() => Selection is { } row
        ? $"Install folder\n{row.Game.GameDirectory}\n\nProton prefix: {row.Game.Prefix.Status}"
          + string.Concat(row.Game.Prefix.Candidates.Select(prefix => "\n" + prefix.Path))
        : "Select a game to see its installation and prefix.";

    private async Task OpenGameFolderAsync()
    {
        if (Selection is not { Game.GameDirectoryExists: true } row)
            return;
        try
        {
            if (!await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(row.Game.GameDirectory)))
                Announce("Could not open the game folder with the desktop file manager.", error: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Announce(ex.Message, error: true);
        }
    }

    private void ScrollShelf(object? sender, PointerWheelEventArgs e)
    {
        if (layout != MainLayout.Spotlight || e.Delta.X != 0 || e.Delta.Y == 0
            || GamePicker.FindDescendantOfType<ScrollViewer>() is not { } viewer)
            return;
        double max = Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
        double next = Math.Clamp(viewer.Offset.X - e.Delta.Y * 100, 0, max);
        if (next != viewer.Offset.X)
        {
            viewer.Offset = new Vector(next, viewer.Offset.Y);
            e.Handled = true;
        }
    }

    private void MoveEditor(StackPanel host)
    {
        if (ReferenceEquals(editorHost, host))
            return;
        editorHost?.Children.Remove(ProfileEditor);
        host.Children.Add(ProfileEditor);
        editorHost = host;
    }

    private void CloseProfile()
    {
        CloseReview();
        ProfileEditor.IsVisible = false;
    }
}
