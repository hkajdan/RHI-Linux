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

    private sealed record Fixture(RenoDxProfile Profile, string Executable, string Destination, byte[] Installer,
        byte[] Reshade, byte[] Addon);

    private Fixture CreateProfile(uint id, bool x64, GraphicsApiType api)
    {
        var publishedProfile = ProfileCatalog.Get(id);
        var game = Path.Combine(External, "steamapps", "common", "Fixture Game");
        var exe = Path.Combine(game, publishedProfile.Executable);
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(exe)!).FullName;
        string import = api == GraphicsApiType.DirectX12 ? "d3d12.dll" : "d3d11.dll";
        File.WriteAllBytes(exe, SharedCoreTests.MakePe(x64, import));
        Directory.CreateDirectory(Path.Combine(External, "steamapps", "compatdata", id.ToString(), "pfx"));
        File.WriteAllText(Path.Combine(External, "steamapps", $"appmanifest_{id}.acf"),
            $$""" "AppState" { "appid" "{{id}}" "installdir" "Fixture Game" } """);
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
