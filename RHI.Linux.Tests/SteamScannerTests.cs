using Xunit;

namespace RHI.Linux.Tests;

public sealed class SteamScannerTests : IDisposable
{
    private readonly string sandbox = Directory.CreateTempSubdirectory("rhi-scan-").FullName;
    private string Root => Path.Combine(sandbox, "Steam root");
    private string External => Path.Combine(sandbox, "External library");

    [Fact]
    public void ScansExternalLibraryAndFindsPrefixOnlyThere()
    {
        WriteLibraries();
        var gameDirectory = Directory.CreateDirectory(Path.Combine(External, "steamapps", "common", "Game With Spaces")).FullName;
        var prefix = Directory.CreateDirectory(Path.Combine(External, "steamapps", "compatdata", "42", "pfx")).FullName;
        Write(External, "appmanifest_42.acf", """
            // Only direct AppState properties count
            "AppState"
            {
                "metadata" { "installdir" "Ignored" }
                "appid" "42"
                "installdir" "Game With Spaces"
            }
            """);

        var result = SteamScanner.Scan(Root);
        var game = Assert.Single(result.Games);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(42u, game.AppId);
        Assert.Equal(External, game.Library);
        Assert.Equal(gameDirectory, game.GameDirectory);
        Assert.True(game.GameDirectoryExists);
        Assert.False(game.DuplicateAppId);
        Assert.Equal(SteamPrefixStatus.Found, game.Prefix.Status);
        Assert.Equal(new(prefix, SteamPrefixCandidateStatus.Present), Assert.Single(game.Prefix.Candidates));
    }

    [Theory]
    [InlineData("\"AppState\" { \"appid\" \"42\" }", "manifest-incomplete")]
    [InlineData("\"AppState\" { \"installdir\" \"Game\" }", "manifest-incomplete")]
    [InlineData("\"AppState\" { \"appid\" \"42\" \"installdir\" \"Game\"", "manifest-invalid")]
    [InlineData("\"AppState\" { \"appid\" \"43\" \"installdir\" \"Game\" }", "manifest-invalid")]
    [InlineData("\"AppState\" { \"appid\" \"42\" \"installdir\" \"../Game\" }", "manifest-invalid")]
    [InlineData("\"AppState\" { \"appid\" \"42\" \"appid\" \"42\" \"installdir\" \"Game\" }", "manifest-invalid")]
    public void SkipsBadManifestWithoutHidingOtherGames(string manifest, string diagnostic)
    {
        WriteLibraries();
        Write(Root, "appmanifest_42.acf", manifest);
        Game(Root, 9);

        var result = SteamScanner.Scan(Root);
        Assert.Equal(9u, Assert.Single(result.Games).AppId);
        Assert.Equal(diagnostic, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void RetainsDuplicateAppIdsAndReportsBothPrefixCandidates()
    {
        WriteLibraries();
        Game(Root, 70);
        Game(External, 70);
        Game(Root, 10);
        Directory.CreateDirectory(Path.Combine(Root, "steamapps", "compatdata", "70", "pfx"));
        Directory.CreateDirectory(Path.Combine(External, "steamapps", "compatdata", "70", "pfx"));

        var result = SteamScanner.Scan(Root);
        Assert.Equal(new uint[] { 10, 70, 70 }, result.Games.Select(g => g.AppId));
        Assert.False(result.Games[0].GameDirectoryExists);
        Assert.Equal(SteamPrefixStatus.Missing, result.Games[0].Prefix.Status);
        Assert.Empty(result.Games[0].Prefix.Candidates);
        Assert.Equal(new[] { External, Root }, result.Games.Skip(1).Select(g => g.Library));
        Assert.All(result.Games.Skip(1), game =>
        {
            Assert.True(game.DuplicateAppId);
            Assert.Equal(SteamPrefixStatus.Ambiguous, game.Prefix.Status);
            Assert.Equal(2, game.Prefix.Candidates.Count);
            Assert.All(game.Prefix.Candidates, candidate => Assert.Equal(SteamPrefixCandidateStatus.Present, candidate.Status));
        });
    }

    [Theory]
    [InlineData(false, false, SteamPrefixStatus.Uncertain)]
    [InlineData(true, false, SteamPrefixStatus.Found)]
    [InlineData(true, true, SteamPrefixStatus.Ambiguous)]
    public void DoesNotAssumeAPrefixBelongsToOneInstallation(bool hasPfx, bool duplicate, SteamPrefixStatus status)
    {
        WriteLibraries();
        Game(Root, 42);
        if (duplicate)
            Game(External, 42);
        var compat = Path.Combine(External, "steamapps", "compatdata", "42");
        Directory.CreateDirectory(hasPfx ? Path.Combine(compat, "pfx") : compat);

        Assert.All(SteamScanner.Scan(Root).Games, game =>
        {
            Assert.Equal(status, game.Prefix.Status);
            var candidate = Assert.Single(game.Prefix.Candidates);
            Assert.Equal(hasPfx ? SteamPrefixCandidateStatus.Present : SteamPrefixCandidateStatus.Incomplete, candidate.Status);
            Assert.Equal(Path.Combine(compat, "pfx"), candidate.Path);
        });
    }

    [Theory]
    [InlineData(null, "library-list-missing")]
    [InlineData("\"libraryfolders\" {", "library-list-invalid")]
    public void ReportsIncompleteDiscoveryButStillScansRoot(string? vdf, string diagnostic)
    {
        Game(Root, 42);
        if (vdf is not null)
            Write(Root, "libraryfolders.vdf", vdf);

        var result = SteamScanner.Scan(Root);
        Assert.Equal(SteamPrefixStatus.Uncertain, Assert.Single(result.Games).Prefix.Status);
        Assert.Equal(diagnostic, Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void UnavailableLibraryPreventsACertainPrefixResult()
    {
        WriteLibraries();
        Directory.Delete(External, recursive: true);
        Game(Root, 42);
        Directory.CreateDirectory(Path.Combine(Root, "steamapps", "compatdata", "42", "pfx"));

        var result = SteamScanner.Scan(Root);
        var game = Assert.Single(result.Games);
        Assert.Equal(SteamPrefixStatus.Uncertain, game.Prefix.Status);
        Assert.Equal(SteamPrefixCandidateStatus.Present, Assert.Single(game.Prefix.Candidates).Status);
        Assert.Equal(new("library-unavailable", External), Assert.Single(result.Diagnostics));
    }

    private void WriteLibraries()
    {
        Directory.CreateDirectory(Path.Combine(External, "steamapps"));
        Write(Root, "libraryfolders.vdf", $$"""
            "libraryfolders"
            {
                "0" { "path" "{{Root}}/" }
                "1" { "path" "{{External}}" "apps" { "42" "1" } }
                "2" "{{External}}/."
            }
            """);
    }

    private static void Game(string library, uint id) =>
        Write(library, $"appmanifest_{id}.acf", $$""" "AppState" { "appid" "{{id}}" "installdir" "Game {{id}}" } """);

    private static void Write(string library, string name, string content)
    {
        var steamapps = Directory.CreateDirectory(Path.Combine(library, "steamapps")).FullName;
        File.WriteAllText(Path.Combine(steamapps, name), content);
    }

    public void Dispose() => Directory.Delete(sandbox, recursive: true);
}
