using System.Runtime.Versioning;
using Xunit;

namespace RHI.Linux.Tests;

[SupportedOSPlatform("linux")]
public sealed class SteamDiscoveryTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("rhi-discovery-").FullName;

    [Theory]
    [InlineData("")]
    [InlineData("/")]
    public async Task DiscoveryKeepsNativeAndFlatpakSeparateAndDiagnosesOneSidedVolumes(string aliasSuffix)
    {
        var native = Library(".local/share/Steam");
        var alias = Path.Combine(home, ".steam");
        Directory.CreateDirectory(alias);
        Directory.CreateSymbolicLink(Path.Combine(alias, "steam"), native + aliasSuffix);
        var flatpak = Library(".var/app/com.valvesoftware.Steam/.local/share/Steam");
        var hostOnly = Library("host only");
        var sandboxOnly = Path.Combine(home, "not mounted");
        var readOnly = Library("shared read only");
        var denied = Library("denied");
        File.SetUnixFileMode(Path.Combine(denied, "steamapps"), UnixFileMode.None);
        WriteLibraries(native, hostOnly);
        WriteLibraries(flatpak, hostOnly, sandboxOnly, readOnly, denied);
        File.WriteAllText(Path.Combine(hostOnly, "steamapps/appmanifest_42.acf"),
            """ "AppState" { "appid" "42" "name" "Fixture" "installdir" "Fixture" } """);

        var queried = new List<string>();
        var discovery = await SteamDiscovery.DiscoverAsync(home, null, null, (path, _) =>
        {
            queried.Add(path);
            return Task.FromResult(path == hostOnly ? SteamSandboxAccess.Hidden
                : path == readOnly ? SteamSandboxAccess.ReadOnly : SteamSandboxAccess.ReadWrite);
        });
        Assert.Equal(2, discovery.Sources.Count);
        var host = Assert.Single(discovery.Sources, source => source.Kind == SteamSourceKind.Native);
        var sandbox = Assert.Single(discovery.Sources, source => source.Kind == SteamSourceKind.Flatpak);
        Assert.Equal(native, host.Root);
        Assert.Equal(flatpak, sandbox.Root);
        Assert.Equal(42u, Assert.Single(host.Scan.Games).AppId);
        Assert.Equal(42u, Assert.Single(sandbox.Scan.Games).AppId);
        Assert.All(host.Libraries, access => Assert.Equal(SteamSandboxAccess.NotApplicable, access.Sandbox));
        Assert.DoesNotContain(native, queried);
        Assert.Contains(new SteamLibraryAccess(hostOnly, SteamHostAccess.Readable, SteamSandboxAccess.Hidden), sandbox.Libraries);
        Assert.Contains(new SteamLibraryAccess(sandboxOnly, SteamHostAccess.Missing, SteamSandboxAccess.ReadWrite), sandbox.Libraries);
        Assert.Contains(new SteamLibraryAccess(readOnly, SteamHostAccess.Readable, SteamSandboxAccess.ReadOnly), sandbox.Libraries);
        if (Environment.UserName != "root")
            Assert.Contains(new SteamLibraryAccess(denied, SteamHostAccess.PermissionDenied, SteamSandboxAccess.ReadWrite), sandbox.Libraries);
        Assert.Contains(sandbox.Scan.Diagnostics, diagnostic => diagnostic.Path == sandboxOnly);
        File.SetUnixFileMode(Path.Combine(denied, "steamapps"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Theory]
    [InlineData("hidden\n", SteamSandboxAccess.Hidden)]
    [InlineData("read-only\n", SteamSandboxAccess.ReadOnly)]
    [InlineData("read-write\n", SteamSandboxAccess.ReadWrite)]
    [InlineData("", SteamSandboxAccess.Unknown)]
    [InlineData("unexpected", SteamSandboxAccess.Unknown)]
    public void FlatpakAccessVocabularyIsNotGuessed(string response, SteamSandboxAccess expected) =>
        Assert.Equal(expected, SteamDiscovery.ParseSandboxAccess(response));

    private string Library(string relative)
    {
        var path = Path.Combine(home, relative);
        Directory.CreateDirectory(Path.Combine(path, "steamapps"));
        return path;
    }

    private static void WriteLibraries(string root, params string[] paths)
    {
        var slots = paths.Select((path, index) => $$""" "{{index + 1}}" { "path" "{{path}}" } """);
        File.WriteAllText(Path.Combine(root, "steamapps/libraryfolders.vdf"),
            $$""" "libraryfolders" { {{string.Join(" ", slots)}} } """);
    }

    public void Dispose()
    {
        var denied = Path.Combine(home, "denied/steamapps");
        if (Directory.Exists(denied))
            File.SetUnixFileMode(denied, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.Delete(home, recursive: true);
    }
}
