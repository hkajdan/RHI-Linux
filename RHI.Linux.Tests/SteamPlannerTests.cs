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
