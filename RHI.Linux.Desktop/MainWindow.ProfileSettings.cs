using Avalonia.Controls;
using RHI.Linux.Profiles;
using RHI.Linux.Transactions;

namespace RHI.Linux.Desktop;

public sealed partial class MainWindow
{
    private Func<Task>? reviewedProfileAction;
    private bool libraryReview;

    private const string OfflineConfirmation =
        "Steam and the game are closed. I will use this profile offline, in single-player, without active anti-cheat.";

    private void InitializeProfileSettings()
    {
        ConfigureButton.Click += (_, _) =>
        {
            if (Selection is { } row && IsRdr2(row.Game.AppId)) ReviewVulkanSettings();
            else OpenConfiguration();
        };
        ConfigPreviewButton.Click += async (_, _) => await ReviewConfigurationAsync();
        ConfigPreset.TextChanged += (_, _) => InvalidateConfigurationReview();
        ConfigFps.SelectionChanged += (_, _) => InvalidateConfigurationReview();
        ConfigPerformance.SelectionChanged += (_, _) => InvalidateConfigurationReview();
        ConfigOverlay.SelectionChanged += (_, _) => InvalidateConfigurationReview();
        UpdateProfileButton.Click += (_, _) => ReviewProfileMaintenance(resume: false);
        ResumeProfileButton.Click += (_, _) => ReviewProfileMaintenance(resume: true);
        UpdateAllButton.Click += (_, _) => ReviewUpdateAll();
    }

    private void SyncProfileActions()
    {
        bool installed = inventory?.Phase == TransactionPhase.Installed;
        ConfigureButton.IsVisible = installed;
        UpdateProfileButton.IsVisible = installed && Selection is { } row && !IsRdr2(row.Game.AppId);
        ResumeProfileButton.IsVisible = inventory?.Phase is TransactionPhase.Applying or TransactionPhase.Updating;
        PlanButton.IsVisible = inventory is null || inventory.Phase == TransactionPhase.Removed;
        UpdateAllButton.IsEnabled = Source is { } source && transactions.Any(item =>
            item.Key.Root == source.Root && !IsRdr2(item.Key.AppId) && item.Value.Phase != TransactionPhase.Removed);
    }

    private void OpenConfiguration()
    {
        CloseReview();
        ReviewHeading.Text = "Initialize ReShade settings";
        ReviewText.Text = "Create a new ReShade.ini before launching. Existing settings are never overwritten.";
        ConfigPreset.Text = "";
        ConfigFps.SelectedIndex = ConfigPerformance.SelectedIndex = 0;
        ConfigOverlay.SelectedIndex = Selection is { } selected
            ? ProfileConfiguration.GetPinnedOverlayKey(selected.Game.AppId) switch { 35 => 1, 36 => 2, _ => 0 }
            : 0;
        ConfigInputs.IsVisible = ReviewPanel.IsVisible = true;
        InvalidateConfigurationReview();
        ConfigPreset.Focus();
        ConfigPreset.BringIntoView();
    }

    private void InvalidateConfigurationReview()
    {
        if (!ConfigInputs.IsVisible)
            return;
        reviewedProfileAction = null;
        ConfigPreviewText.IsVisible = ApplyButton.IsVisible = ConfirmCheck.IsVisible = false;
        ConfirmCheck.IsChecked = false;
        bool hasPinnedOverlay = Selection is { } selected
            && ProfileConfiguration.GetPinnedOverlayKey(selected.Game.AppId) is not null;
        ConfigPreviewButton.IsEnabled = !string.IsNullOrWhiteSpace(ConfigPreset.Text)
            || ConfigFps.SelectedIndex > 0 || ConfigPerformance.SelectedIndex > 0 || ConfigOverlay.SelectedIndex > 0
            || hasPinnedOverlay;
    }

    private async Task ReviewConfigurationAsync()
    {
        if (Source is not { } source || Selection is not { } row)
            return;
        InvalidateConfigurationReview();
        string? preset = ConfigPreset.Text?.Trim();
        var settings = new ReShadeSettings(string.IsNullOrEmpty(preset) ? null : preset,
            ReadToggle(ConfigPerformance.SelectedIndex), ReadToggle(ConfigFps.SelectedIndex),
            ReadOverlayKey(ConfigOverlay.SelectedIndex));
        await RunAsync("Checking the selected ReShade settings…", async () =>
        {
            var review = await Task.Run(() => profiles.PreviewConfiguration(source.Root, row.Game.AppId, settings));
            ConfigPreviewText.Text = review.Path + "\n\n" + review.Ini
                + "\nReShade may edit this file later. Removing the managed mods leaves it in place.";
            ConfigPreviewText.IsVisible = true;
            SetReviewedAction("Create ReShade.ini", async () =>
            {
                if (await RunAsync("Creating ReShade.ini…", async () =>
                {
                    await Task.Run(async () =>
                    {
                        await RequireFlatpakAccessAsync(source, row.Game.AppId);
                        profiles.InitializeConfiguration(source.Root, row.Game.AppId, settings, review.ReviewToken, confirmedOffline: true);
                    });
                    CloseReview();
                    Announce("ReShade.ini created. Set the reviewed Steam launch options and launch the game to test it.");
                }))
                    return;
                InvalidateConfigurationReview();
            });
            Announce("Settings ready. No files changed.");
        });
    }

    private static bool? ReadToggle(int index) => index switch { 1 => true, 2 => false, _ => null };
    private static int? ReadOverlayKey(int index) => index switch { 1 => 35, 2 => 36, _ => null };

    private void ReviewProfileMaintenance(bool resume)
    {
        if (Source is not { } source || Selection is not { } row || inventory is not { } current)
            return;
        CloseReview();
        ReviewHeading.Text = resume ? "Resume the profile transaction" : "Check the installed profile";
        string version = current.Profile?.ReShadeVersion ?? "not recorded";
        ReviewText.Text = resume
            ? "Continue writing the already verified files for this game. No new download is needed."
            : $"Installed ReShade version: {version}. RHI only updates to the files approved in this build. "
                + "User settings and Steam launch options are left unchanged.";
        SetReviewedAction(resume ? "Resume" : "Check and update", async () =>
        {
            if (!await RunAsync(resume ? "Resuming the profile…" : "Checking the installed files…", async () =>
            {
                var result = await Task.Run(async () =>
                {
                    await RequireFlatpakAccessAsync(source, row.Game.AppId);
                    return resume
                        ? IsRdr2(row.Game.AppId) ? rdr2.Resume(source.Root, confirmedOffline: true, reviewedId: current.Id)
                            : profiles.Resume(source.Root, row.Game.AppId, confirmedOffline: true, reviewedTransactionId: current.Id)
                        : await profiles.UpdateAsync(source.Root, row.Game.AppId, confirmedOffline: true, reviewedTransactionId: current.Id);
                });
                inventory = result.Inventory;
                UpdateInventory();
                CloseReview();
                Announce(result.Changed
                    ? "The verified profile is now installed."
                    : "The installed files already match this build. Nothing changed.");
            }))
                CloseReview();
        });
    }

    private void ReviewUpdateAll()
    {
        if (Source is not { } source)
            return;
        OpenDrawer("Update All", $"Steam source: {source.Root}");
        MoveEditor(DrawerProfileHost);
        InlineProfileHeader.IsVisible = false;
        ProfilePanel.IsVisible = false;
        ProfileEditor.IsVisible = libraryReview = true;
        ReviewHeading.Text = "Check all managed profiles";
        ReviewText.Text = "Check each managed game in this Steam source. Absent or removed profiles stay untouched. "
            + "A failure for one game does not undo another game's update.";
        SetReviewedAction("Check and update all", async () =>
        {
            ConfirmCheck.IsChecked = false;
            await RunAsync("Checking managed profiles…", async () =>
            {
                var outcomes = await Task.Run(() => profiles.UpdateAllAsync(source.Root, confirmedOffline: true,
                    verifyGameAccess: appId => RequireFlatpakAccessAsync(source, appId)));
                foreach (var outcome in outcomes)
                {
                    if (outcome.Result is not { } result || games.SingleOrDefault(g => g.Game.AppId == outcome.AppId) is not { } game)
                        continue;
                    transactions[(source.Root, outcome.AppId, game.Game.Library)] = result.Inventory;
                    if (Selection?.Game.AppId == outcome.AppId)
                        inventory = result.Inventory;
                }
                UpdateInventory();
                reviewedProfileAction = null;
                ApplyButton.IsVisible = ConfirmCheck.IsVisible = false;
                ReviewHeading.Text = "Update results";
                ReviewText.Text = outcomes.Count == 0 ? "No managed profiles to update." : string.Join("\n\n", outcomes.Select(outcome =>
                {
                    string title = games.FirstOrDefault(g => g.Game.AppId == outcome.AppId)?.Title ?? $"AppID {outcome.AppId}";
                    string result = outcome.Error is { } error ? $"Not updated — {error}"
                        : outcome.Result?.Changed == true ? "Updated" : "Already current";
                    return $"{title} ({outcome.AppId})\n{result}";
                }));
                Announce(outcomes.Any(item => item.Error is not null)
                    ? "Update All finished with errors. See the result for each game."
                    : "Update All finished.");
                FocusReview();
            });
        });
    }

    private void SetReviewedAction(string label, Func<Task> action)
    {
        reviewedProfileAction = action;
        ConfirmLabel.Text = OfflineConfirmation;
        ConfirmCheck.IsChecked = false;
        ApplyButton.Content = label;
        ReviewPanel.IsVisible = ConfirmCheck.IsVisible = ApplyButton.IsVisible = true;
        FocusReview();
    }
}
