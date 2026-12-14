using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RenoDXCommander.Services;
using RHI.Shared.Tests;
using Xunit;

namespace RHI.Linux.Tests;

public sealed class SteamPlannerTests : IDisposable
{
    private readonly string sandbox = Directory.CreateTempSubdirectory("rhi-plan-").FullName;
    private string Root => Path.Combine(sandbox, "Steam root");
    private string External => Path.Combine(sandbox, "External library");

    [Fact]
    public void ProposesPinnedCatalogProxyAndRefusesCaseInsensitiveCollision()
    {
        var directory = CreateFixture();
        var request = new SteamPlanRequest(Root, 42, SharedCoreTests.CatalogPath, Exe: "Game.EXE");

        var first = SteamPlanner.Plan(request);
        Assert.Empty(first.Refusals);
        Assert.Equal("Guild Wars 2", first.Game!.Name);
        Assert.Equal(External, first.Game.Library);
        Assert.Equal(Path.Combine(directory, "Game.EXE"), first.Executable);
        Assert.Equal("x64", first.Architecture);
        Assert.Equal(new PlanFile(Path.Combine(directory, "d3d11.dll"), false), Assert.Single(first.Files));
        Assert.Equal(new[] { "Game.EXE" }, Directory.GetFiles(directory).Select(Path.GetFileName));

        File.WriteAllText(Path.Combine(directory, "D3D11.DLL"), "foreign");
        var second = SteamPlanner.Plan(request);
        Assert.Contains("proxy-target-occupied", second.Refusals);
        Assert.True(Assert.Single(second.Files).Occupied);
        Assert.Equal("foreign", File.ReadAllText(Path.Combine(directory, "D3D11.DLL")));
    }

    [Fact]
    public void OptiScalerDoesNotAdoptOrMoveAnyExistingProxy()
    {
        var directory = CreateFixture();
        var exe = Path.Combine(directory, "Game.EXE");
        File.WriteAllBytes(exe, SharedCoreTests.MakePe(true, "d3d12.dll"));
        var request = new SteamPlanRequest(Root, 42, Exe: "Game.EXE", Mod: PlanMod.OptiScaler);

        var clean = SteamPlanner.Plan(request);
        Assert.Empty(clean.Refusals);
        Assert.Equal("OptiScaler", clean.Mod);
        Assert.Equal(new PlanFile(Path.Combine(directory, "dxgi.dll"), false), Assert.Single(clean.Files));

        var proxy = Path.Combine(directory, "DXGI.DLL");
        var target = Path.Combine(sandbox, "missing");
        File.CreateSymbolicLink(proxy, target);
        var occupied = SteamPlanner.Plan(request);
        Assert.Contains("proxy-target-occupied", occupied.Refusals);
        Assert.True(Assert.Single(occupied.Files).Occupied);
        Assert.Equal(target, new FileInfo(proxy).LinkTarget);
        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData("D3D12.DLL", "optiscaler-coexistence-not-reviewed")]
    [InlineData("ReShade64.dll", "optiscaler-coexistence-not-reviewed")]
    [InlineData("Existing.ASI", "optiscaler-coexistence-not-reviewed")]
    [InlineData("OptiScaler.ini", "optiscaler-coexistence-not-reviewed")]
    [InlineData("EasyAntiCheat", "anti-cheat-marker")]
    public void OptiScalerChecksKnownMarkersWithoutChangingFiles(string marker, string refusal)
    {
        var directory = CreateFixture();
        var bin = Directory.CreateDirectory(Path.Combine(directory, "bin")).FullName;
        File.WriteAllBytes(Path.Combine(bin, "Game.exe"), SharedCoreTests.MakePe(true, "d3d12.dll"));
        string path = Path.Combine(marker == "EasyAntiCheat" ? directory : bin, marker);
        File.WriteAllText(path, "unowned");
        var plan = SteamPlanner.Plan(new(Root, 42, Exe: "bin/Game.exe", Mod: PlanMod.OptiScaler));
        Assert.Contains(refusal, plan.Refusals);
        Assert.False(Assert.Single(plan.Files).Occupied);
        Assert.Equal("unowned", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(true, "d3d11.dll", "api-out-of-scope")]
    [InlineData(false, "d3d12.dll", "optiscaler-requires-x64")]
    [InlineData(true, "vulkan-1.dll", "api-out-of-scope")]
    public void OptiScalerOnlyProposesProxyForDx12X64(bool x64, string import, string refusal)
    {
        var directory = CreateFixture();
        File.WriteAllBytes(Path.Combine(directory, "Game.EXE"), SharedCoreTests.MakePe(x64, import));
        var plan = SteamPlanner.Plan(new(Root, 42, Exe: "Game.EXE", Mod: PlanMod.OptiScaler));
        Assert.Contains(refusal, plan.Refusals);
        Assert.Empty(plan.Files);
    }

    [Fact]
    public void ListsChoicesAndRejectsAnExeOutsideTheGameOrBehindALink()
    {
        var directory = CreateFixture();
        var outside = Path.Combine(sandbox, "Outside.exe");
        File.WriteAllBytes(outside, SharedCoreTests.MakePe(true, "d3d11.dll"));
        File.CreateSymbolicLink(Path.Combine(directory, "Linked.exe"), outside);
        var request = new SteamPlanRequest(Root, 42, SharedCoreTests.CatalogPath);

        var plan = SteamPlanner.Plan(request);
        Assert.Equal(new[] { "choose-executable" }, plan.Refusals);
        Assert.Equal(2, plan.Executables.Count);
        Assert.Contains("executable-not-a-file-inside-game", SteamPlanner.Plan(request with { Exe = outside }).Refusals);
        Assert.Contains("executable-not-a-file-inside-game", SteamPlanner.Plan(request with { Exe = "Linked.exe" }).Refusals);
    }

    [Fact]
    public void DuplicateAppIdRequiresSelectingALibrary()
    {
        CreateFixture();
        File.Copy(Path.Combine(External, "steamapps", "appmanifest_42.acf"), Path.Combine(Root, "steamapps", "appmanifest_42.acf"));
        var request = new SteamPlanRequest(Root, 42, SharedCoreTests.CatalogPath, Exe: "Game.EXE");

        var plan = SteamPlanner.Plan(request);
        Assert.Equal(new[] { "choose-library" }, plan.Refusals);
        Assert.Equal(2, plan.Installations.Count);
        Assert.Empty(SteamPlanner.Plan(request with { Library = External }).Refusals);
    }

    [Theory]
    [InlineData(null, false, typeof(HttpRequestException))]
    [InlineData("{", false, typeof(JsonException))]
    [InlineData("""{"version":2,"requiredFields":["futureRequired"],"futureRequired":true}""", false, typeof(FormatException))]
    [InlineData("""{"version":2}""", true, typeof(InvalidDataException))]
    public async Task FailedCandidateVerificationLeavesBundledPlanAndGameUntouched(
        string? body, bool badDigest, Type failure)
    {
        var directory = CreateFixture();
        var exe = Path.Combine(directory, "Game.EXE");
        var before = File.ReadAllBytes(exe);
        var request = new SteamPlanRequest(Root, 42, Exe: "Game.EXE");
        var baseline = SteamPlanner.Plan(request);
        Assert.Empty(baseline.Refusals);
        string digest = badDigest ? new string('0', 64) :
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body ?? "")));
        const string candidateCommit = "1111111111111111111111111111111111111111";
        using var candidateLock = new MemoryStream(Encoding.UTF8.GetBytes(
            $$"""{"commit":"{{candidateCommit}}","sha256":"{{digest}}"}"""));
        using var http = new HttpClient(new CandidateHandler(candidateCommit, body));

        var error = await Record.ExceptionAsync(() => PlanningCatalog.VerifyRemoteAsync(http, candidateLock));
        Assert.NotNull(error);
        Assert.IsAssignableFrom(failure, error);

        var after = SteamPlanner.Plan(request);
        Assert.Equal(JsonSerializer.Serialize(baseline), JsonSerializer.Serialize(after));
        Assert.Equal(new[] { exe }, Directory.GetFileSystemEntries(directory));
        Assert.Equal(before, File.ReadAllBytes(exe));
    }

    private sealed class CandidateHandler(string commit, string? body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"https://raw.githubusercontent.com/RankFTW/RHI/{commit}/manifest.json", request.RequestUri!.AbsoluteUri);
            return body is null
                ? Task.FromException<HttpResponseMessage>(new HttpRequestException("Fixture network unavailable"))
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private string CreateFixture()
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(Root, "steamapps")).FullName;
        File.WriteAllText(Path.Combine(steamapps, "libraryfolders.vdf"),
            $$""" "libraryfolders" { "1" { "path" "{{External}}" } } """);
        var directory = Directory.CreateDirectory(Path.Combine(External, "steamapps", "common", "Game Directory")).FullName;
        File.WriteAllText(Path.Combine(External, "steamapps", "appmanifest_42.acf"),
            """ "AppState" { "appid" "42" "name" "Guild Wars 2" "installdir" "Game Directory" } """);
        File.WriteAllBytes(Path.Combine(directory, "Game.EXE"), SharedCoreTests.MakePe(true, "d3d11.dll"));
        return directory;
    }

    public void Dispose() => Directory.Delete(sandbox, recursive: true);
}
