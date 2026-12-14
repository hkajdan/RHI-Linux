using Avalonia.Controls;
using Avalonia.Platform.Storage;
using RenoDXCommander.Models;
using RHI.Linux.Profiles;
using RHI.Linux.Transactions;

namespace RHI.Linux.Desktop;

public sealed partial class MainWindow
{
    private readonly Rdr2VulkanWorkflow rdr2 = new();

    private static bool IsRdr2(uint appId) => appId == Rdr2VulkanWorkflow.AppId;

    private static ProfileTarget? DesktopTarget(uint appId) => IsRdr2(appId)
        ? new(GraphicsApiType.Vulkan, "64-bit") : ProfileWorkflow.GetPinnedTarget(appId);

    private void InitializeVulkanProfile()
    {
        foreach (var field in new[] { VulkanReShadeZip, VulkanLoaderZip, VulkanRenoDx })
            field.TextChanged += (_, _) =>
            {
                if (VulkanAssetsPanel.IsVisible)
                {
                    ConfirmCheck.IsChecked = false;
                    UpdateApplyButton();
                }
            };
        PickVulkanReShade.Click += async (_, _) => await PickVulkanAssetAsync(VulkanReShadeZip, "ReShade nightly ZIP");
        PickVulkanLoader.Click += async (_, _) => await PickVulkanAssetAsync(VulkanLoaderZip, "LunarG runtime ZIP");
        PickVulkanRenoDx.Click += async (_, _) => await PickVulkanAssetAsync(VulkanRenoDx, "RenoDX add-on");
    }

    private bool HasVulkanAssetPaths() => new[] { VulkanReShadeZip, VulkanLoaderZip, VulkanRenoDx }
        .All(field => Path.IsPathFullyQualified(field.Text?.Trim() ?? ""));

    private async Task PickVulkanAssetAsync(TextBox field, string label)
    {
        if (!StorageProvider.CanOpen)
        {
            Announce("The file picker is unavailable. Paste an absolute path instead.", error: true);
            return;
        }
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Choose " + label, AllowMultiple = false });
            if (VulkanAssetsPanel.IsVisible && files.FirstOrDefault()?.TryGetLocalPath() is { } path)
                field.Text = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Announce("Could not open the file picker. Paste an absolute path instead.", error: true);
        }
    }

    private async Task ReviewVulkanInstallationAsync(SteamSource source, SteamGame game)
    {
        CloseReview();
        string options = CurrentOptions.Text ?? "";
        await RunAsync("Reviewing the RDR2 Vulkan installation…", async () =>
        {
            var review = await Task.Run(() => rdr2.Preview(source.Root, options));
            var blockers = review.Blockers.ToList();
            if (source.Kind == SteamSourceKind.Flatpak && !FlatpakCanUse(source, game))
                blockers.Add("Steam Flatpak needs verified access to this game and prefix. Check Library access and refresh.");
            ReviewHeading.Text = "RDR2 Vulkan · experimental";
            ReviewText.Text = $"Game: {review.GameDirectory}\nProton prefix: {review.Prefix}\n\n"
                + "Registers the scoped layer in this prefix only. Story Mode only; RHI does not change HDR or Steam options."
                + (blockers.Count == 0 ? "" : "\n\nInstallation blocked:\n" + string.Join("\n", blockers));
            ProposedOptions.Text = review.SteamOptions.Proposal;
            ProposedOptions.IsVisible = blockers.Count == 0 && !string.IsNullOrEmpty(ProposedOptions.Text);
            ReviewPanel.IsVisible = true;
            if (blockers.Count > 0)
            {
                Announce("Vulkan installation blocked. No files or registry values were changed.", error: true);
                FocusReview();
                return;
            }

            VulkanAssetsPanel.IsVisible = true;
            SetReviewedAction("Install Vulkan profile", async () =>
            {
                var reshade = VulkanReShadeZip.Text!.Trim();
                var loader = VulkanLoaderZip.Text!.Trim();
                var addon = VulkanRenoDx.Text!.Trim();
                if (!await RunAsync("Verifying the Vulkan assets and creating the transaction…", async () =>
                {
                    inventory = (await Task.Run(async () =>
                    {
                        await RequireFlatpakAccessAsync(source, game.AppId);
                        return rdr2.Install(source.Root, options, review.ReviewToken, reshade, loader, addon, confirmedOffline: true);
                    })).Inventory;
                    UpdateInventory();
                    CloseReview();
                    ReviewHeading.Text = "Vulkan profile installed";
                    ReviewText.Text = "Initialize ReShade settings before the first launch, then set the reviewed options in Steam. RHI has not launched the game.";
                    ProposedOptions.Text = review.SteamOptions.Proposal;
                    ProposedOptions.IsVisible = ReviewPanel.IsVisible = true;
                    Announce("Managed files and the scoped registry value are installed.");
                    FocusReview();
                }))
                    ConfirmCheck.IsChecked = false;
            });
            Announce("Vulkan review ready. Select the three pinned local files.");
            if (!HasVulkanAssetPaths())
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (VulkanAssetsPanel.IsVisible) VulkanReShadeZip.Focus();
                }, Avalonia.Threading.DispatcherPriority.Background);
        });
    }

    private void ReviewVulkanSettings()
    {
        if (Source is not { } source || inventory is not { Phase: TransactionPhase.Installed } current)
            return;
        CloseReview();
        ReviewHeading.Text = "Initialize the RDR2 overlay";
        ReviewText.Text = "Create a new ReShade.ini with End as the overlay key. Home is used by Rockstar. Existing settings are never overwritten.";
        SetReviewedAction("Create ReShade.ini", async () =>
        {
            if (!await RunAsync("Creating RDR2 ReShade settings…", async () =>
            {
                await Task.Run(async () =>
                {
                    await RequireFlatpakAccessAsync(source, Rdr2VulkanWorkflow.AppId);
                    return rdr2.InitializeSettings(source.Root, confirmedOffline: true, reviewedId: current.Id);
                });
                CloseReview();
                Announce("ReShade.ini created. Use End to open the overlay after launching.");
            }))
                CloseReview();
        });
    }
}
