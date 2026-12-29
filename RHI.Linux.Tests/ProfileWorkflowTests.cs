using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using RHI.Linux.Profiles;
using RHI.Linux.Transactions;
using RHI.Shared.Tests;
using RenoDXCommander.Models;
using RenoDXCommander.Services;
using Xunit;
using static RHI.Linux.Tests.TransactionFixtureProcess;

namespace RHI.Linux.Tests;

public sealed class ProfileWorkflowTests : IDisposable
{
    private readonly string sandbox = Directory.CreateTempSubdirectory("rhi-profile-").FullName;
    private readonly List<Uri> opened = [];
    private readonly List<Uri> downloaded = [];
    private string Root => Path.Combine(sandbox, "Steam root");
    private string External => Path.Combine(sandbox, "External library");
    private string StateDirectory => Path.Combine(sandbox, "state");

    [Theory]
    [InlineData(220240u, false, GraphicsApiType.DirectX11)]
    [InlineData(1462040u, true, GraphicsApiType.DirectX12)]
    [InlineData(1771300u, true, GraphicsApiType.DirectX12)]
    [InlineData(2668510u, true, GraphicsApiType.DirectX12)]
    [InlineData(632360u, true, GraphicsApiType.DirectX11)]
    public async Task ExtractsPinnedBitnessAndAppliesAndRollsBackOnFixturesOnly(uint appId, bool x64, GraphicsApiType api)
    {
        var fixture = CreateProfile(appId, x64, api);
        using var http = CreateHttp(fixture);
        var workflow = Workflow(fixture, http);
        const string current = "MANGOHUD=1 %command% -fixtureflag";
        var preview = workflow.Preview(Root, appId, current);

        Assert.Equal(api, preview.Api);
        Assert.Equal(x64 ? "x64" : "x86", preview.Architecture);
        Assert.Equal(fixture.Executable, preview.Executable);
        Assert.Equal(current, preview.SteamOptions.Original);
        var expectedOptions = fixture.Profile.RequiredGameArgument is { } arg
            ? current.Replace("%command%", "%command% " + arg, StringComparison.Ordinal) : current;
        Assert.Equal("WINEDLLOVERRIDES=\"dxgi=n,b\" " + expectedOptions, preview.SteamOptions.Proposal);
        Assert.Equal(SteamOptionStatus.Proposed, preview.SteamOptions.Status);
        Assert.Empty(preview.OccupiedTargets);
        Assert.Empty(downloaded);
        Assert.False(Directory.Exists(StateDirectory));
        var before = File.ReadAllBytes(fixture.Executable);

        var result = await workflow.InstallAsync(Root, appId, current, confirmedOffline: true);
        Assert.Equal(TransactionPhase.Installed, result.Inventory.Phase);
        Assert.Equal(fixture.Reshade, File.ReadAllBytes(Path.Combine(fixture.Destination, "dxgi.dll")));
        Assert.Equal(fixture.Addon, File.ReadAllBytes(Path.Combine(fixture.Destination, fixture.Profile.RenoDx.FileName)));
        Assert.False((await workflow.InstallAsync(Root, appId, current, confirmedOffline: true)).Changed);
        Assert.Equal(2, downloaded.Count);

        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.LaunchAsync(Root, appId, current, true));
        Assert.Empty(opened);
        await Assert.ThrowsAsync<TransactionRefusedException>(() =>
            workflow.LaunchAsync(Root, appId, preview.SteamOptions.Proposal, true, reviewedTransactionId: "stale"));
        Assert.Empty(opened);
        var dispatch = await workflow.LaunchAsync(Root, appId, preview.SteamOptions.Proposal, true,
            reviewedTransactionId: result.Inventory.Id);
        Assert.Equal($"steam://rungameid/{appId}", dispatch.SteamUri.AbsoluteUri);
        Assert.Equal(SteamDispatchStatus.HandlerExited, dispatch.DispatchStatus);
        Assert.Equal(dispatch.SteamUri, Assert.Single(opened));
        Assert.Equal(TransactionPhase.Removed, workflow.Remove(Root, appId).Inventory.Phase);
        Assert.Equal(before, File.ReadAllBytes(fixture.Executable));
        Assert.Equal(fixture.Executable, Assert.Single(Directory.GetFiles(fixture.Destination)));
        Assert.Empty(Directory.GetFileSystemEntries(preview.Prefix));
        Assert.Equal(2, downloaded.Count);
    }

    [Fact]
    public void Rdr1ProfilePinsDx12AndTheReviewedSnapshot()
    {
        var profile = ProfileCatalog.Get(2668510);
        Assert.Equal("RDR.exe", profile.Executable);
        Assert.Equal(GraphicsApiType.DirectX12, profile.Api);
        Assert.Equal("dxgi.dll", profile.Proxy);
        Assert.Equal(35, profile.OverlayKey);
        Assert.Equal(35, ProfileConfiguration.GetPinnedOverlayKey(2668510));
        Assert.Equal(MachineType.x64, profile.ReShade.Machine);
        Assert.Equal("renodx-rdr1.addon64", profile.RenoDx.FileName);
        Assert.Equal(2060288, profile.RenoDx.Size);
        Assert.Equal("1a773b4379194016dd57366e7f02fc34307263a55459a17d92c1c301284ea081", profile.RenoDx.Sha256);
        Assert.Equal("https://mqhaji.github.io/renodx/renodx-rdr1.addon64", profile.Addon.Url.AbsoluteUri);
        Assert.Equal(profile.Addon.Size, profile.RenoDx.Size);
        Assert.Equal(profile.Addon.Sha256, profile.RenoDx.Sha256);
        Assert.Null(profile.RequiredGameArgument);
    }

    [Fact]
    public async Task ReviewedInstallMatchesCliAndPublishedInventoryDoesNotCreateState()
    {
        var fixture = CreateProfile(1462040, true, GraphicsApiType.DirectX12);
        using var http = CreateHttp(fixture);
        var workflow = Workflow(fixture, http);
        uint id = fixture.Profile.AppId;
        Assert.Null(workflow.GetManagedInventory(Root, id));
        Assert.False(Directory.Exists(StateDirectory));
        var review = workflow.Review(Root, id, "-fixture");
        var foreign = Path.Combine(fixture.Destination, "dxgi.dll");
        File.WriteAllText(foreign, "appeared after the review");
        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.InstallReviewedAsync(review, true));
        Assert.Empty(downloaded);
        Assert.False(Directory.Exists(StateDirectory));
        File.Delete(foreign);

        var cli = await workflow.InstallAsync(Root, id, "-fixture", true);
        Assert.Equal(cli.Inventory.Id, workflow.GetManagedInventory(Root, id)!.Id);
        Assert.Throws<TransactionRefusedException>(() => workflow.Remove(Root, id, "different-review"));
        workflow.Remove(Root, id);
        var gui = await workflow.InstallReviewedAsync(workflow.Review(Root, id, "-fixture"), true);
        Assert.Equal(cli.Inventory.Files, gui.Inventory.Files);
        Assert.Equal(TransactionPhase.Removed, workflow.Remove(Root, id, gui.Inventory.Id).Inventory.Phase);
        Assert.Equal(fixture.Executable, Assert.Single(Directory.GetFiles(fixture.Destination)));
    }

    [Fact]
    public async Task FailsClosedOnForeignProxyOptionsAntiCheatAndMissingConsent()
    {
        var fixture = CreateProfile(1462040, true, GraphicsApiType.DirectX12);
        using var http = CreateHttp(fixture);
        var workflow = Workflow(fixture, http);
        uint id = fixture.Profile.AppId;
        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.InstallAsync(Root, id, "", false));
        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.InstallAsync(Root, id, "WINEDLLOVERRIDES=\"other=n\" %command%", true));
        var proxy = Path.Combine(fixture.Destination, "d3d12.dll");
        File.WriteAllText(proxy, "user proxy");
        var preview = workflow.Preview(Root, id, "");
        Assert.Equal("d3d12.dll", Assert.Single(preview.OtherCollisions));
        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.InstallAsync(Root, id, "", true));
        Assert.Equal("user proxy", File.ReadAllText(proxy));
        File.Delete(proxy);
        var target = Path.Combine(fixture.Destination, "dxgi.dll");
        File.WriteAllText(target, "foreign target");
        Assert.Equal("dxgi.dll", Assert.Single(workflow.Preview(Root, id, "").OccupiedTargets));
        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.InstallAsync(Root, id, "", true));
        Assert.Equal("foreign target", File.ReadAllText(target));
        File.Delete(target);

        var ini = Path.Combine(fixture.Destination, "ReShade.ini");
        File.WriteAllText(ini, "[ADDON]\nAddonPath=custom");
        await Assert.ThrowsAsync<TransactionRefusedException>(() => workflow.InstallAsync(Root, id, "", true));
        Assert.Equal("[ADDON]\nAddonPath=custom", File.ReadAllText(ini));
        File.Delete(ini);
        Directory.CreateDirectory(Path.Combine(fixture.Destination, "EasyAntiCheat"));
        Assert.Throws<TransactionRefusedException>(() => workflow.Preview(Root, id, ""));
        Assert.Empty(downloaded);
        Assert.Empty(opened);
    }

    [Fact]
    public async Task RefusesWrongArchitectureAndWrongBytesBeforeWriting()
    {
        var fixture = CreateProfile(1462040, true, GraphicsApiType.DirectX12);
        using (var corrupted = CreateHttp(fixture, corrupt: true))
        {
            var workflow = Workflow(fixture, corrupted);
            await Assert.ThrowsAsync<InvalidDataException>(() => workflow.InstallAsync(Root, fixture.Profile.AppId, "", true));
            Assert.False(Directory.Exists(StateDirectory));
        }
        byte[] wrong = MakeDll(false, "d3d11.dll");
        var wrongPin = new DllPin("ReShade64.dll", wrong.Length, Hash(wrong), MachineType.x64);
        Assert.Throws<InvalidDataException>(() => ProfileArtifacts.ValidateDll(wrongPin, wrong));
        File.WriteAllBytes(fixture.Executable, SharedCoreTests.MakePe(false, "d3d11.dll"));
        using var http = CreateHttp(fixture);
        Assert.Throws<TransactionRefusedException>(() => Workflow(fixture, http).Preview(Root, fixture.Profile.AppId, ""));
        File.WriteAllBytes(fixture.Executable, MakeDll(true, "d3d12.dll"));
        Assert.Throws<TransactionRefusedException>(() => Workflow(fixture, http).Preview(Root, fixture.Profile.AppId, ""));
        Assert.Equal(fixture.Executable, Assert.Single(Directory.GetFiles(fixture.Destination)));
    }

    [Fact]
    public async Task RejectsAmbiguousAndNestedArchiveMembers()
    {
        byte[] dll = MakeDll(true, "d3d12.dll");
        var wanted = new DllPin("ReShade64.dll", dll.Length, Hash(dll), MachineType.x64);
        await Assert.ThrowsAsync<InvalidDataException>(() => SevenZipMember.ExtractAsync(
            Archive(("ReShade64.dll", dll), ("elsewhere/reshade64.dll", dll)), wanted, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => SevenZipMember.ExtractAsync(
            Archive(("elsewhere/ReShade64.dll", dll)), wanted, CancellationToken.None));
    }

    [Fact]
    public async Task SteamDispatchDoesNotKillOrFailForALongRunningHandler()
    {
        using var handler = Process.Start("/bin/sh", "-c \"exec sleep 20\"")!;
        try
        {
            Assert.Equal(SteamDispatchStatus.HandlerStillRunning,
                await ProfileWorkflow.ObserveHandlerAsync(handler, TimeSpan.FromMilliseconds(50), CancellationToken.None));
            Assert.False(handler.HasExited);
        }
        finally
        {
            if (!handler.HasExited)
                handler.Kill();
            await handler.WaitForExitAsync();
        }

        using var failed = Process.Start("/bin/sh", "-c \"exit 7\"")!;
        await Assert.ThrowsAsync<IOException>(() =>
            ProfileWorkflow.ObserveHandlerAsync(failed, TimeSpan.FromSeconds(3), CancellationToken.None));
    }

    [Fact]
    public async Task RefusesRedirectEvenToAWorkingLookingPayload()
    {
        var fixture = CreateProfile(220240, false, GraphicsApiType.DirectX11);
        using var http = CreateHttp(fixture, redirect: true);
        await Assert.ThrowsAsync<InvalidDataException>(() => Workflow(fixture, http).VerifyAssetsAsync(fixture.Profile.AppId));
        Assert.Single(downloaded);
    }

    [Theory]
    [InlineData(null, SteamOptionStatus.NeedsCurrentOptions, null)]
    [InlineData("", SteamOptionStatus.Proposed, "WINEDLLOVERRIDES=\"dxgi=n,b\" %command%")]
    [InlineData("-novid  -foo", SteamOptionStatus.Proposed, "WINEDLLOVERRIDES=\"dxgi=n,b\" %command% -novid  -foo")]
    [InlineData("WINEDLLOVERRIDES=\"dxgi=n,b\" %command% -foo", SteamOptionStatus.AlreadyConfigured,
        "WINEDLLOVERRIDES=\"dxgi=n,b\" %command% -foo")]
    [InlineData("gamemoderun %command%", SteamOptionStatus.ManualReview, null)]
    [InlineData("WINEDLLOVERRIDES=\"another=n\" %command%", SteamOptionStatus.ManualReview, null)]
    [InlineData("WINEDLLOVERRIDES=\"dxgi=n,b\" WINEDLLOVERRIDES=other=n %command%", SteamOptionStatus.ManualReview, null)]
    [InlineData("%command% -foo; echo not-a-game-argument", SteamOptionStatus.ManualReview, null)]
    public void DoesNotRewriteOrDropExistingSteamOptions(string? input, SteamOptionStatus status, string? proposal)
    {
        var change = SteamLaunchOptions.Propose("dxgi.dll", input);
        Assert.Equal(input, change.Original);
        Assert.Equal(status, change.Status);
        Assert.Equal(proposal, change.Proposal);
    }

    [Fact]
    public void AddsTheRequiredUnityRendererOnceAndRefusesContradictoryOptions()
    {
        const string required = "-force-d3d11";
        var proposed = SteamLaunchOptions.Propose("dxgi.dll", "-logFile output.log", required);
        Assert.Equal("WINEDLLOVERRIDES=\"dxgi=n,b\" %command% -force-d3d11 -logFile output.log", proposed.Proposal);
        Assert.Equal(SteamOptionStatus.AlreadyConfigured, SteamLaunchOptions.Propose("dxgi.dll", proposed.Proposal, required).Status);
        Assert.Equal(SteamOptionStatus.ManualReview, SteamLaunchOptions.Propose("dxgi.dll", "-force-d3d12", required).Status);
    }

    [Fact]
    public async Task CreatesReviewedPreferencesBesideTheExecutableWithoutTakingOwnership()
    {
        var fixture = CreateProfile(1771300, true, GraphicsApiType.DirectX12);
        uint id = fixture.Profile.AppId;
        using var http = CreateHttp(fixture);
        var workflow = Workflow(fixture, http);
        var settings = new ReShadeSettings("Local preset.ini", PerformanceMode: false, ShowFps: true);
        string ini = Path.Combine(fixture.Destination, "ReShade.ini");
        string preset = Path.Combine(fixture.Destination, settings.Preset!);
        File.WriteAllText(preset, "Techniques=Test@Test.fx\n");
        Assert.Throws<TransactionRefusedException>(() => workflow.PreviewConfiguration(Root, id, settings));
        Assert.False(Directory.Exists(StateDirectory));
        var installed = await workflow.InstallAsync(Root, id, "", true);
        var review = workflow.PreviewConfiguration(Root, id, settings);
        Assert.Equal(ini, review.Path);
        Assert.Equal("[GENERAL]\r\nPresetPath=.\\Local preset.ini\r\nPerformanceMode=0\r\n[OVERLAY]\r\nShowFPS=1\r\n", review.Ini);
        Assert.Equal(Hash(File.ReadAllBytes(preset)), review.PresetSha256);
        Assert.False(File.Exists(ini));

        Assert.Throws<TransactionRefusedException>(() => workflow.InitializeConfiguration(Root, id, settings, review.ReviewToken, false));
        File.AppendAllText(preset, "TechniqueSorting=Test@Test.fx\n");
        Assert.Throws<TransactionRefusedException>(() => workflow.InitializeConfiguration(Root, id, settings, review.ReviewToken, true));
        Assert.False(File.Exists(ini));
        review = workflow.PreviewConfiguration(Root, id, settings);
        Assert.Throws<TransactionRefusedException>(() =>
            workflow.InitializeConfiguration(Root, id, settings with { ShowFps = false }, review.ReviewToken, true));
        Assert.False(File.Exists(ini));
        var alias = Path.Combine(fixture.Destination, "reshade.ini");
        File.WriteAllText(alias, "foreign config");
        Assert.Throws<TransactionRefusedException>(() => workflow.InitializeConfiguration(Root, id, settings, review.ReviewToken, true));
        Assert.Equal("foreign config", File.ReadAllText(alias));
        Assert.False(File.Exists(ini));
        File.Delete(alias);

        Assert.Equal(review, workflow.InitializeConfiguration(Root, id, settings, review.ReviewToken, true));
        Assert.Equal(review.Sha256, Hash(File.ReadAllBytes(ini)));
        Assert.Equal(installed.Inventory.Id, workflow.GetManagedInventory(Root, id)!.Id);
        Assert.Throws<TransactionRefusedException>(() => workflow.InitializeConfiguration(Root, id, settings, review.ReviewToken, true));
        File.AppendAllText(ini, "; changed by user\r\n");
        Assert.Equal(TransactionPhase.Removed, workflow.WithoutManagedMods(Root, id, true).Restoration.Inventory.Phase);
        Assert.Equal(review.Ini + "; changed by user\r\n", File.ReadAllText(ini));
        Assert.Equal(review.PresetSha256, Hash(File.ReadAllBytes(preset)));
        Assert.False(File.Exists(Path.Combine(fixture.Destination, "dxgi.dll")));
    }

    [Fact]
    public async Task Rdr1ConfigurationDefaultsToEndWithoutOtherSettings()
    {
        var fixture = CreateProfile(2668510, true, GraphicsApiType.DirectX12);
        uint id = fixture.Profile.AppId;
        using var http = CreateHttp(fixture);
        var workflow = Workflow(fixture, http);
        await workflow.InstallAsync(Root, id, "", true);
        var settings = new ReShadeSettings();
        var review = workflow.PreviewConfiguration(Root, id, settings);
        Assert.Equal("[INPUT]\r\nKeyOverlay=35,0,0,0\r\n", review.Ini);
        Assert.False(File.Exists(review.Path));
        Assert.Throws<TransactionRefusedException>(() =>
            workflow.PreviewConfiguration(Root, id, settings with { OverlayKey = 0 }));
        Assert.Throws<TransactionRefusedException>(() =>
            workflow.PreviewConfiguration(Root, id, settings with { OverlayKey = 255 }));
        Assert.Equal(review, workflow.InitializeConfiguration(Root, id, settings, review.ReviewToken, true));
        Assert.Equal(review.Ini, File.ReadAllText(review.Path));
        Assert.Equal(TransactionPhase.Removed, workflow.Remove(Root, id).Inventory.Phase);
        Assert.True(File.Exists(review.Path));
    }

    [Fact]
    public async Task PresetMustBeAnAdjacentOrdinaryFileWithARecognizedFormat()
    {
        var fixture = CreateProfile(1462040, true, GraphicsApiType.DirectX12);
        using var http = CreateHttp(fixture);
        var workflow = Workflow(fixture, http);
        uint id = fixture.Profile.AppId;
        await workflow.InstallAsync(Root, id, "", true);
        string linked = Path.Combine(fixture.Destination, "linked.ini");
        string foreign = Path.Combine(sandbox, "foreign.ini");
        File.WriteAllText(foreign, "Techniques=Test@Test.fx");
        File.CreateSymbolicLink(linked, foreign);
        File.WriteAllText(Path.Combine(fixture.Destination, "not a preset.ini"), "[GENERAL]\nPerformanceMode=1");
        foreach (var name in new[] { "../foreign.ini", "x.ini, y.ini", "NUL.extra.ini", "linked.ini", "not a preset.ini" })
            Assert.Throws<TransactionRefusedException>(() => workflow.PreviewConfiguration(Root, id, new(Preset: name)));
        Assert.Equal("Techniques=Test@Test.fx", File.ReadAllText(foreign));
        Assert.False(File.Exists(Path.Combine(fixture.Destination, "ReShade.ini")));
    }

    [Fact]
    public async Task UpdateAllIsolatesGamesAndKeepsUserIniAndSharedPayload()
    {
        var first = CreateProfile(1462040, true, GraphicsApiType.DirectX12);
        var second = CreateProfile(1771300, true, GraphicsApiType.DirectX12);
        var uninstalled = CreateProfile(632360, true, GraphicsApiType.DirectX11);
        using var firstHttp = CreateHttp(first);
        using var secondHttp = CreateHttp(second);
        uint firstId = first.Profile.AppId, secondId = second.Profile.AppId;
        await Workflow(first, firstHttp).InstallAsync(Root, firstId, "", true);
        var secondInstall = await Workflow(second, secondHttp).InstallAsync(Root, secondId, "", true);
        Assert.Equal(first.Profile.ReShade.Sha256, second.Profile.ReShade.Sha256);

        string config = Path.Combine(first.Destination, "ReShade.ini");
        File.WriteAllText(config, "[GENERAL]\nPresetPath=user.ini\n");
        string secondProxy = Path.Combine(second.Destination, "dxgi.dll");
        var secondTime = File.GetLastWriteTimeUtc(secondProxy);
        var next = Upgrade(first);
        var secondNext = Upgrade(second);
        using var nextHttp = CreateHttp(next);
        using var corrupt = CreateHttp(secondNext, corrupt: true);
        var nextWorkflow = new ProfileWorkflow(new(StateDirectory),
            id => id == firstId ? next.Profile : id == secondId ? secondNext.Profile : uninstalled.Profile,
            (profile, ct) => new ProfileArtifacts(profile.AppId == firstId ? nextHttp : corrupt).FetchAsync(profile, ct),
            (_, _) => throw new InvalidOperationException("No Steam launch expected."));
        int requests = downloaded.Count;
        var retained = await nextWorkflow.InstallAsync(Root, firstId, "", true);
        Assert.False(retained.Changed);
        Assert.Equal(first.Profile.ReShadeVersion, retained.Inventory.Profile!.ReShadeVersion);
        Assert.Equal(requests, downloaded.Count);

        var results = await nextWorkflow.UpdateAllAsync(Root, true);
        Assert.Equal(new[] { firstId, secondId }, results.Select(item => item.AppId));
        Assert.Null(results[0].Error);
        Assert.True(results[0].Result!.Changed);
        Assert.Equal(next.Profile.ReShadeVersion, results[0].Result!.Inventory.Profile!.ReShadeVersion);
        Assert.Equal(next.Reshade, File.ReadAllBytes(Path.Combine(first.Destination, "dxgi.dll")));
        Assert.Equal(next.Addon, File.ReadAllBytes(Path.Combine(first.Destination, first.Profile.RenoDx.FileName)));
        Assert.NotNull(results[1].Error);
        Assert.Null(results[1].Result);
        Assert.Equal(secondInstall.Inventory.Id, nextWorkflow.GetManagedInventory(Root, secondId)!.Id);
        Assert.Equal(second.Reshade, File.ReadAllBytes(secondProxy));
        Assert.Equal(secondTime, File.GetLastWriteTimeUtc(secondProxy));
        Assert.Equal(uninstalled.Executable, Assert.Single(Directory.GetFiles(uninstalled.Destination)));

        var updatedProxy = Path.Combine(first.Destination, "dxgi.dll");
        var updatedTime = File.GetLastWriteTimeUtc(updatedProxy);
        requests = downloaded.Count;
        Assert.False((await nextWorkflow.UpdateAsync(Root, firstId, true)).Changed);
        Assert.Equal(requests, downloaded.Count);
        Assert.Equal(updatedTime, File.GetLastWriteTimeUtc(updatedProxy));
        var foreign = Path.Combine(first.Destination, "foreign.addon64");
        File.WriteAllText(foreign, "third-party");
        Assert.Equal(TransactionPhase.Removed, nextWorkflow.WithoutManagedMods(Root, firstId, true).Restoration.Inventory.Phase);
        Assert.False(File.Exists(updatedProxy));
        Assert.False(File.Exists(Path.Combine(first.Destination, first.Profile.RenoDx.FileName)));
        Assert.Equal("[GENERAL]\nPresetPath=user.ini\n", File.ReadAllText(config));
        Assert.Equal("third-party", File.ReadAllText(foreign));
        Assert.Equal(second.Reshade, File.ReadAllBytes(secondProxy));
        Assert.Equal(secondTime, File.GetLastWriteTimeUtc(secondProxy));
        Assert.Equal(TransactionPhase.Removed, nextWorkflow.Remove(Root, secondId).Inventory.Phase);
        Assert.Equal(second.Executable, Assert.Single(Directory.GetFiles(second.Destination)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InterruptedUpdateResumesAndRestoresOriginalScope(bool interruptJournalPublication)
    {
        var checkpoint = interruptJournalPublication ? TransactionCheckpoint.JournalStaged : TransactionCheckpoint.TargetChanged;
        var fixture = CreateProfile(1462040, true, GraphicsApiType.DirectX12);
        uint id = fixture.Profile.AppId;
        using var http = CreateHttp(fixture);
        var initial = await Workflow(fixture, http).InstallAsync(Root, id, "", true);
        var next = Upgrade(fixture);
        using var nextHttp = CreateHttp(next);
        var interrupted = new FileTransactionStore(StateDirectory, (step, phase) =>
        {
            if (phase == TransactionPhase.Updating && step == checkpoint)
                throw new IOException("simulated interruption");
        });
        var process = new ProfileWorkflow(interrupted, _ => next.Profile, new ProfileArtifacts(nextHttp).FetchAsync,
            (_, _) => throw new InvalidOperationException("No Steam launch expected."));
        await Assert.ThrowsAsync<IOException>(() => process.UpdateAsync(Root, id, true));

        var fresh = Workflow(next, nextHttp);
        Assert.Throws<TransactionRefusedException>(() => fresh.Remove(Root, id));
        Assert.Equal(TransactionPhase.Updating, fresh.GetManagedInventory(Root, id)!.Phase);
        var resumed = fresh.Resume(Root, id, true);
        Assert.NotEqual(initial.Inventory.Id, resumed.Inventory.Id);
        Assert.Equal(TransactionPhase.Installed, resumed.Inventory.Phase);
        Assert.Equal(next.Reshade, File.ReadAllBytes(Path.Combine(fixture.Destination, "dxgi.dll")));
        Assert.Equal(TransactionPhase.Removed, fresh.Remove(Root, id).Inventory.Phase);
        Assert.Equal(fixture.Executable, Assert.Single(Directory.GetFiles(fixture.Destination)));
    }

    private static Fixture Upgrade(Fixture fixture)
    {
        var proxy = fixture.Reshade.ToArray();
        var addon = fixture.Addon.ToArray();
        proxy[^1] ^= 0x55;
        addon[^1] ^= 0xaa;
        var installer = Archive((fixture.Profile.ReShade.FileName, proxy));
        var profile = fixture.Profile with
        {
            ReShadeVersion = "fixture-next",
            Installer = fixture.Profile.Installer with { Size = installer.Length, Sha256 = Hash(installer) },
            ReShade = fixture.Profile.ReShade with { Sha256 = Hash(proxy) },
            Addon = fixture.Profile.Addon with { Sha256 = Hash(addon) },
            RenoDx = fixture.Profile.RenoDx with { Sha256 = Hash(addon) }
        };
        return fixture with { Profile = profile, Reshade = proxy, Addon = addon, Installer = installer };
    }

    private sealed record Fixture(RenoDxProfile Profile, string Executable, string Destination, byte[] Installer,
        byte[] Reshade, byte[] Addon);

    private Fixture CreateProfile(uint id, bool x64, GraphicsApiType api)
    {
        var publishedProfile = ProfileCatalog.Get(id);
        string gameName = $"Fixture Game {id}";
        var game = Path.Combine(External, "steamapps", "common", gameName);
        var exe = Path.Combine(game, publishedProfile.Executable);
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(exe)!).FullName;
        string import = api == GraphicsApiType.DirectX12 ? "d3d12.dll" : "d3d11.dll";
        File.WriteAllBytes(exe, SharedCoreTests.MakePe(x64, import));
        Directory.CreateDirectory(Path.Combine(External, "steamapps", "compatdata", id.ToString(), "pfx"));
        File.WriteAllText(Path.Combine(External, "steamapps", $"appmanifest_{id}.acf"),
            $$""" "AppState" { "appid" "{{id}}" "installdir" "{{gameName}}" } """);
        var steamapps = Directory.CreateDirectory(Path.Combine(Root, "steamapps")).FullName;
        File.WriteAllText(Path.Combine(steamapps, "libraryfolders.vdf"),
            $$""" "libraryfolders" { "1" { "path" "{{External}}" } } """);
        var reshade32 = MakeDll(false, "d3d11.dll");
        var reshade64 = MakeDll(true, "d3d12.dll");
        var reshade = x64 ? reshade64 : reshade32;
        var addon = MakeDll(x64, import, tweak: true);
        var installer = Archive(("ReShade32.dll", reshade32), ("ReShade64.dll", reshade64));
        var profile = publishedProfile with
        {
            Installer = publishedProfile.Installer with { Size = installer.Length, Sha256 = Hash(installer) },
            ReShade = publishedProfile.ReShade with { Size = reshade.Length, Sha256 = Hash(reshade) },
            Addon = publishedProfile.Addon with { Size = addon.Length, Sha256 = Hash(addon) },
            RenoDx = publishedProfile.RenoDx with { Size = addon.Length, Sha256 = Hash(addon) }
        };
        return new(profile, exe, directory, installer, reshade, addon);
    }

    private HttpClient CreateHttp(Fixture fixture, bool corrupt = false, bool redirect = false) => new(new LocalHandler(request =>
    {
        var url = request.RequestUri!;
        downloaded.Add(url);
        if (url == fixture.Profile.Installer.Url)
            Assert.Equal(new Uri("https://reshade.me/"), request.Headers.Referrer);
        else
            Assert.Equal(fixture.Profile.Addon.Url, url);
        var bytes = (url == fixture.Profile.Installer.Url ? fixture.Installer : fixture.Addon).ToArray();
        if (corrupt)
            bytes[^1] ^= 0xff;
        var response = new HttpResponseMessage(redirect ? HttpStatusCode.Found : HttpStatusCode.OK)
            { Content = new ByteArrayContent(bytes), RequestMessage = request };
        if (redirect)
            response.Headers.Location = new Uri("https://example.invalid/elsewhere");
        return response;
    }));

    private ProfileWorkflow Workflow(Fixture fixture, HttpClient http) => new(new(StateDirectory),
        id => id == fixture.Profile.AppId ? fixture.Profile : throw new InvalidDataException("Unknown test AppID."),
        new ProfileArtifacts(http).FetchAsync, (uri, _) => { opened.Add(uri); return Task.FromResult(SteamDispatchStatus.HandlerExited); });

    private static byte[] MakeDll(bool x64, string import, bool tweak = false)
    {
        var bytes = SharedCoreTests.MakePe(x64, import);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x96), 0x2002); // executable image + DLL
        if (tweak)
            bytes[^1] = 0xff;
        return bytes;
    }

    private static byte[] Archive(params (string Name, byte[] Bytes)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, bytes) in entries)
            {
                using var member = zip.CreateEntry(name).Open();
                member.Write(bytes);
            }
        return stream.ToArray();
    }

    private sealed class LocalHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    public void Dispose() => Directory.Delete(sandbox, recursive: true);
}
