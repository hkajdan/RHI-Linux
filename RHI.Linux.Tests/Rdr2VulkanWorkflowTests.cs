using System.Buffers.Binary;
using RHI.Linux.Profiles;
using RHI.Linux.Transactions;
using RHI.Shared.Tests;
using Xunit;

namespace RHI.Linux.Tests;

public sealed class Rdr2VulkanWorkflowTests : IDisposable
{
    private readonly string fixture = Directory.CreateTempSubdirectory("rhi-rdr2-").FullName;
    private string Steam => Path.Combine(fixture, "Steam");
    private string Apps => Path.Combine(Steam, "steamapps");
    private string Game => Path.Combine(Apps, "common", "Fixture RDR2");
    private string Prefix => Path.Combine(Apps, "compatdata", "1174180", "pfx");
    private string State => Path.Combine(fixture, "state");
    private string Settings => Path.Combine(Prefix, "drive_c/users/steamuser/Documents/Rockstar Games/Red Dead Redemption 2/Settings/system.xml");

    public Rdr2VulkanWorkflowTests()
    {
        Directory.CreateDirectory(Game);
        Directory.CreateDirectory(Path.GetDirectoryName(Settings)!);
        Directory.CreateDirectory(Path.Combine(Prefix, "dosdevices"));
        Directory.CreateSymbolicLink(Path.Combine(Prefix, "dosdevices/z:"), "/");
        File.WriteAllText(Path.Combine(Apps, "libraryfolders.vdf"), "\"libraryfolders\" { }");
        File.WriteAllText(Path.Combine(Apps, "appmanifest_1174180.acf"),
            "\"AppState\" { \"appid\" \"1174180\" \"installdir\" \"Fixture RDR2\" }");
        File.WriteAllBytes(Path.Combine(Game, "RDR2.exe"), SharedCoreTests.MakePe(true, "vulkan-1.dll"));
        File.WriteAllText(Path.Combine(Prefix, "system.reg"), "WINE REGISTRY Version 2\n\n#arch=win64\n\n");
        SetApi("Vulkan");
    }

    private void SetApi(string api) => File.WriteAllText(Settings,
        $"<Settings><advancedGraphics><API>kSettingAPI_{api}</API></advancedGraphics></Settings>");

    private Rdr2VulkanWorkflow Workflow() => new(new FileTransactionStore(State),
        (_, _) => throw new InvalidOperationException("No Steam dispatch should be attempted."));

    [Fact]
    public void CleanPreviewIsReadOnlyAndRevalidatesTheRendererAndCollisions()
    {
        var workflow = Workflow();
        const string options = "MANGOHUD=1 %command%";
        var review = workflow.Preview(Steam, options);
        Assert.Empty(review.Blockers);
        Assert.Contains("MANGOHUD=1 %command%", review.SteamOptions.Proposal!);
        Assert.Equal(4, review.Files.Count);
        Assert.Null(workflow.Inventory(Steam));
        Assert.Throws<TransactionRefusedException>(() => workflow.Install(Steam, options, review.ReviewToken,
            "missing", "missing", "missing", confirmedOffline: false));
        SetApi("DX12");
        Assert.Contains(workflow.Preview(Steam, options).Blockers, blocker => blocker.Contains("system.xml", StringComparison.Ordinal));
        Assert.Throws<TransactionRefusedException>(() => workflow.Install(Steam, options, review.ReviewToken,
            "missing", "missing", "missing", confirmedOffline: true));
        SetApi("Vulkan");
        string foreign = Path.Combine(Game, "dinput8.dll");
        File.WriteAllText(foreign, "foreign ASI loader");
        Assert.Contains(workflow.Preview(Steam, options).Blockers, blocker => blocker.Contains("dinput8.dll", StringComparison.Ordinal));
        Assert.Throws<TransactionRefusedException>(() => workflow.Install(Steam, options, review.ReviewToken,
            "missing", "missing", "missing", confirmedOffline: true));
        Assert.Equal("foreign ASI loader", File.ReadAllText(foreign));
        Assert.False(Directory.Exists(State));
        Assert.False(File.Exists(Path.Combine(Game, "vulkan-1.dll")));
    }

    [Fact]
    public void PreservesReviewedAsiLinksAndCombinesTheExistingDinputOverride()
    {
        string sources = Directory.CreateDirectory(Path.Combine(fixture, "ASI sources")).FullName;
        var dll = SharedCoreTests.MakePe(true, "kernel32.dll");
        BinaryPrimitives.WriteUInt16LittleEndian(dll.AsSpan(0x96), 0x2002);
        foreach (var name in new[] { "dinput8.dll", "Storyboard.asi" })
        {
            string target = Path.Combine(sources, name);
            File.WriteAllBytes(target, dll);
            File.CreateSymbolicLink(Path.Combine(Game, name), target);
        }

        const string options = "WINEDLLOVERRIDES=\"dinput8=n,b\" %command% -fixture";
        var workflow = Workflow();
        var review = workflow.Preview(Steam, options, sources);
        Assert.Empty(review.Blockers);
        Assert.Equal(2, review.PreservedAsiMods.Count);
        Assert.All(review.PreservedAsiMods, mod => Assert.StartsWith(sources + "/", mod.LinkTarget));
        Assert.Contains("WINEDLLOVERRIDES=\"dinput8=n,b;vulkan-1=n\" %command% -fixture", review.SteamOptions.Proposal);
        Assert.Equal(SteamOptionStatus.AlreadyConfigured,
            SteamLaunchOptions.ProposeRdr2Vulkan(review.SteamOptions.Proposal, keepAsi: true).Status);
        Assert.Equal(SteamOptionStatus.ManualReview, workflow.Preview(Steam, "", sources).SteamOptions.Status);
        Assert.NotEmpty(workflow.Preview(Steam, options).Blockers);
        dll[^1] ^= 0x55;
        File.WriteAllBytes(Path.Combine(sources, "Storyboard.asi"), dll);
        Assert.Throws<TransactionRefusedException>(() => workflow.Install(Steam, options, review.ReviewToken,
            "missing", "missing", "missing", confirmedOffline: true, asiSourceRoot: sources));
        Assert.False(Directory.Exists(State));
        Assert.False(File.Exists(Path.Combine(Game, "vulkan-1.dll")));
    }

    [Fact]
    public void RefusesAnAsiLinkOutsideTheExplicitlyApprovedSources()
    {
        string sources = Directory.CreateDirectory(Path.Combine(fixture, "ASI sources")).FullName;
        string outside = Path.Combine(fixture, "dinput8.dll");
        File.WriteAllBytes(outside, [1]);
        File.CreateSymbolicLink(Path.Combine(Game, "dinput8.dll"), outside);
        Assert.Throws<TransactionRefusedException>(() => Workflow().Preview(Steam,
            "WINEDLLOVERRIDES=\"dinput8=n,b\" %command%", sources));
        Assert.False(Directory.Exists(State));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(outside));
    }

    [Theory]
    [InlineData("WINEDLLOVERRIDES=\"dinput8=n,b\" %command%")]
    [InlineData("VK_LOADER_LAYERS_ENABLE=all %command%")]
    [InlineData("%command% -dx12")]
    [InlineData("%command% -reddeadonline")]
    [InlineData("gamemoderun %command%")]
    public void RejectsLaunchOverridesItCannotPreserve(string options)
    {
        var review = Workflow().Preview(Steam, options);
        Assert.Equal(SteamOptionStatus.ManualReview, review.SteamOptions.Status);
        Assert.Null(review.SteamOptions.Proposal);
        Assert.NotEmpty(review.Blockers);
    }

    [Fact]
    public async Task ValidLaunchOptionStringIsIdempotentButCannotDispatchAnUnmanagedGame()
    {
        var workflow = Workflow();
        var proposed = workflow.Preview(Steam, "").SteamOptions.Proposal!;
        Assert.Equal(SteamOptionStatus.AlreadyConfigured, workflow.Preview(Steam, proposed).SteamOptions.Status);
        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.LaunchAsync(Steam, proposed, true));
        Assert.False(Directory.Exists(State));
    }

    public void Dispose() => Directory.Delete(fixture, recursive: true);
}
