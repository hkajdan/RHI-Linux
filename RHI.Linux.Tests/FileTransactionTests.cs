using System.Diagnostics;
using System.Runtime.Versioning;
using RHI.Linux.Transactions;
using Xunit;
using static RHI.Linux.Tests.TransactionFixtureProcess;

namespace RHI.Linux.Tests;

[SupportedOSPlatform("linux")]
public sealed class FileTransactionTests : IDisposable
{
    private readonly string fixture = Directory.CreateTempSubdirectory("rhi-tx-").FullName;

    public FileTransactionTests()
    {
        Directory.CreateDirectory(Scope(fixture).InstallationDirectory);
        Directory.CreateDirectory(Scope(fixture).PrefixDirectory!);
        File.WriteAllText(Path.Combine(fixture, ".transaction-test-fixture"), "");
        File.WriteAllBytes(Target("original.dll"), Original);
    }

    private FileTransactionStore Store => new(State(fixture));
    private string Target(string file) => Path.Combine(Scope(fixture).InstallationDirectory, file);

    [Fact]
    public void RestoresOriginalBytesAndModeAndDoesNotRewriteAnIdenticalPlan()
    {
        var path = Target("original.dll");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(path, mode);
        var plan = Plan(fixture);
        var installed = Store.Apply(plan);
        Assert.True(installed.Changed);
        Assert.Equal(TransactionPhase.Installed, installed.Inventory.Phase);
        Assert.Equal(Hash(Original), installed.Inventory.Files[0].OriginalSha256);
        Assert.Equal(Payload, File.ReadAllBytes(path));
        var journal = Assert.Single(Directory.GetFiles(State(fixture), "journal-*.json"));
        var oldTime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        foreach (var file in new[] { journal, path, Target("proxy.dll") })
            File.SetLastWriteTimeUtc(file, oldTime);

        Assert.False(Store.Apply(plan).Changed);
        Assert.Equal(installed.Inventory.Id, Store.Inventory(plan.Scope)!.Id);
        foreach (var file in new[] { journal, path, Target("proxy.dll") })
            Assert.Equal(oldTime, File.GetLastWriteTimeUtc(file));

        Assert.Equal(TransactionPhase.Removed, Store.Remove(plan.Scope).Inventory.Phase);
        Assert.Equal(Original, File.ReadAllBytes(path));
        Assert.Equal(mode, File.GetUnixFileMode(path));
        Assert.False(File.Exists(Target("proxy.dll")));
        Assert.False(Store.Remove(plan.Scope).Changed);
        Assert.True(Store.Apply(plan).Changed); // a new transaction after successful removal
    }

    [Fact]
    public void UpgradeKeepsOriginalBackupAndRefusesExternallyChangedTargets()
    {
        var path = Target("original.dll");
        const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(path, mode);
        var plan = Plan(fixture);
        var installed = Store.Apply(plan);
        byte[] replacement = [4, 5, 6, 7];
        PreparedTransactionFile[] files =
        [
            new("original.dll", replacement.Length, Hash(replacement), () => new MemoryStream(replacement)),
            new("proxy.dll", 3, Hash([1, 2, 3]), () => new MemoryStream([1, 2, 3]))
        ];
        TransactionProfile pin = new(123, "fixture", Hash([1]));
        File.WriteAllBytes(path, replacement);
        Assert.Throws<TransactionRefusedException>(() => Store.UpdatePrepared(plan.Scope, installed.Inventory.Id, files, pin));
        Assert.Equal(installed.Inventory.Id, Store.PublishedInventory(plan.Scope)!.Id);
        File.WriteAllBytes(path, Payload);

        var upgraded = Store.UpdatePrepared(plan.Scope, installed.Inventory.Id, files, pin);
        Assert.True(upgraded.Changed);
        Assert.Equal(replacement, File.ReadAllBytes(path));
        Assert.Equal(mode, File.GetUnixFileMode(path));
        Assert.False(Store.UpdatePrepared(plan.Scope, upgraded.Inventory.Id, files, pin).Changed);
        Assert.Equal(TransactionPhase.Removed, Store.Remove(plan.Scope).Inventory.Phase);
        Assert.Equal(Original, File.ReadAllBytes(path));
        Assert.Equal(mode, File.GetUnixFileMode(path));
        Assert.False(File.Exists(Target("proxy.dll")));
    }

    [Fact]
    public async Task ResumesLargePayloadFromBinaryStoreAfterInterruption()
    {
        await KillAt("apply-large", "CopyUnderway");
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));
        var payload = LargePayload();
        var digest = Hash(payload);
        var journal = Assert.Single(Directory.GetFiles(State(fixture), "journal-*.json"));
        Assert.InRange(new FileInfo(journal).Length, 1, 2048);
        Assert.Equal(payload.Length, new FileInfo(Path.Combine(State(fixture), "blob-" + digest)).Length);
        await FinishInChild("resume", TransactionPhase.Installed);
        Assert.Equal(digest, Hash(File.ReadAllBytes(Target("original.dll"))));
        Assert.False(Store.Apply(new(Scope(fixture), [new("original.dll", payload, Hash(Original))])).Changed);
        await FinishInChild("remove", TransactionPhase.Removed);
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));
    }

    [Fact]
    public void RefusesARollbackWithACorruptBackupBeforeTouchingInstalledFiles()
    {
        var plan = Plan(fixture);
        Store.Apply(plan);
        string backup = Path.Combine(State(fixture), "blob-" + Hash(Original));
        File.SetUnixFileMode(backup, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.WriteAllBytes(backup, [4, 5, 6, 7]);
        File.SetUnixFileMode(backup, UnixFileMode.UserRead);

        Assert.Throws<TransactionRefusedException>(() => Store.Remove(plan.Scope));
        Assert.Equal(TransactionPhase.Installed, Store.Inventory(plan.Scope)!.Phase);
        Assert.Equal(Payload, File.ReadAllBytes(Target("original.dll")));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Target("proxy.dll")));
        Assert.Equal(new byte[] { 4, 5, 6, 7 }, File.ReadAllBytes(backup));
    }

    [Fact]
    public void RestoresLegacyInlineJournalWithoutDependingOnBlobFiles()
    {
        var plan = Plan(fixture);
        Store.Apply(plan);
        string path = Assert.Single(Directory.GetFiles(State(fixture), "journal-*.json"));
        var old = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        old["Format"] = 1;
        foreach (var entry in old["Files"]!.AsArray())
            foreach (var name in new[] { "Before", "After" })
                if (entry![name] is { } image)
                {
                    var digest = image["Sha256"]!.GetValue<string>();
                    image["Bytes"] = Convert.ToBase64String(File.ReadAllBytes(Path.Combine(State(fixture), "blob-" + digest)));
                    image.AsObject().Remove("Length");
                }
        File.WriteAllText(path, old.ToJsonString());
        foreach (var blob in Directory.GetFiles(State(fixture), "blob-*"))
            File.Delete(blob);

        Assert.Equal(TransactionPhase.Removed, Store.Remove(plan.Scope).Inventory.Phase);
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));
        Assert.False(File.Exists(Target("proxy.dll")));
        Assert.Equal(1, System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!["Format"]!.GetValue<int>());
    }

    [Fact]
    public void RefusesForeignBytesEvenWhenTheyMatchPayloadOrAnExplicitHashIsOutdated()
    {
        File.WriteAllBytes(Target("proxy.dll"), [1, 2, 3]);
        Assert.Throws<TransactionRefusedException>(() => Store.Apply(Plan(fixture)));
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));
        Assert.Null(Store.Inventory(Scope(fixture)));

        File.Delete(Target("proxy.dll"));
        File.WriteAllBytes(Target("original.dll"), [9]);
        Assert.Throws<TransactionRefusedException>(() => Store.Apply(Plan(fixture)));
        Assert.False(File.Exists(Target("proxy.dll")));
    }

    [Fact]
    public void RefusesRestorationAfterExternalChangesAndRetainsBackups()
    {
        Store.Apply(Plan(fixture));
        string journal = Assert.Single(Directory.GetFiles(State(fixture), "journal-*.json"));
        byte[] before = File.ReadAllBytes(journal);
        File.WriteAllBytes(Target("proxy.dll"), [4, 5, 6]);

        Assert.Throws<TransactionRefusedException>(() => Store.Remove(Scope(fixture)));
        Assert.Equal(before, File.ReadAllBytes(journal));
        Assert.Equal(Payload, File.ReadAllBytes(Target("original.dll")));
        Assert.Equal(new byte[] { 4, 5, 6 }, File.ReadAllBytes(Target("proxy.dll")));

        File.WriteAllBytes(Target("proxy.dll"), [1, 2, 3]);
        Assert.Equal(TransactionPhase.Removed, Store.Remove(Scope(fixture)).Inventory.Phase);
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));
    }

    [Fact]
    public void RefusesAnIncompleteJournalWithoutTouchingGameOrBackup()
    {
        Store.Apply(Plan(fixture));
        string journal = Assert.Single(Directory.GetFiles(State(fixture), "journal-*.json"));
        var damaged = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(journal))!.AsObject();
        Assert.True(damaged.Remove("Progress"));
        string incomplete = damaged.ToJsonString();
        File.WriteAllText(journal, incomplete);

        Assert.Throws<TransactionRefusedException>(() => Store.Remove(Scope(fixture)));
        Assert.Equal(Payload, File.ReadAllBytes(Target("original.dll")));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Target("proxy.dll")));
        Assert.Equal(incomplete, File.ReadAllText(journal));
    }

    [Fact]
    public void RechecksTargetBeforePublishingAndRetainsForeignChange()
    {
        var store = new FileTransactionStore(State(fixture), (step, _) =>
        {
            if (step == TransactionCheckpoint.CopyUnderway)
                File.WriteAllBytes(Target("original.dll"), [9, 8, 7]);
        });
        Assert.Throws<TransactionRefusedException>(() => store.Apply(Plan(fixture)));
        Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(Target("original.dll")));
        Assert.False(File.Exists(Target("proxy.dll")));
        Assert.Throws<TransactionRefusedException>(() => Store.Resume(Scope(fixture)));

        File.WriteAllBytes(Target("original.dll"), Original);
        Assert.Equal(TransactionPhase.Installed, Store.Resume(Scope(fixture)).Inventory.Phase);
    }

    [Fact]
    public void DoesNotMarkTheTransactionInstalledIfAnEarlierFileWasModified()
    {
        int changed = 0;
        var store = new FileTransactionStore(State(fixture), (step, _) =>
        {
            if (step == TransactionCheckpoint.TargetChanged && ++changed == 2)
                File.WriteAllBytes(Target("original.dll"), [9, 8, 7]);
        });
        Assert.Throws<TransactionRefusedException>(() => store.Apply(Plan(fixture)));
        var inventory = Store.Inventory(Scope(fixture))!;
        Assert.Equal(TransactionPhase.Applying, inventory.Phase);
        Assert.Equal(2, inventory.CompletedSteps);
        Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(Target("original.dll")));

        File.WriteAllBytes(Target("original.dll"), Payload);
        Assert.Equal(TransactionPhase.Installed, Store.Resume(Scope(fixture)).Inventory.Phase);
    }

    [Theory]
    [InlineData("../outside.dll")]
    [InlineData("/tmp/outside.dll")]
    [InlineData("sub/file.dll")]
    [InlineData("sub\\file.dll")]
    [InlineData(".rhi-s03-journal-test")]
    [InlineData("name.dll.")]
    public void RefusesOutOfScopeOrReservedNames(string name)
    {
        Assert.Throws<TransactionRefusedException>(() => Store.Apply(new(Scope(fixture), [new(name, [0])])));
        Assert.False(Directory.Exists(State(fixture)));
    }

    [Fact]
    public void RefusesCaseCollisionsAndSymlinksOutOfScope()
    {
        Assert.Throws<TransactionRefusedException>(() => Store.Apply(
            new(Scope(fixture), [new("same.dll", [1]), new("SAME.dll", [2])])));
        File.WriteAllText(Target("PROXY.dll"), "other casing");
        Assert.Throws<TransactionRefusedException>(() => Store.Apply(Plan(fixture)));
        File.Delete(Target("PROXY.dll"));

        var outside = Path.Combine(fixture, "outside.dll");
        File.WriteAllText(outside, "unrelated");
        File.CreateSymbolicLink(Target("proxy.dll"), outside);
        Assert.Throws<TransactionRefusedException>(() => Store.Apply(Plan(fixture)));
        Assert.Equal("unrelated", File.ReadAllText(outside));
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));

        string link = Path.Combine(fixture, "LinkedGame");
        Directory.CreateSymbolicLink(link, Scope(fixture).InstallationDirectory);
        Assert.Throws<IOException>(() => Store.Apply(new(new(link), [new("new.dll", [1])])));
        Assert.False(File.Exists(Target("new.dll")));
    }

    [Fact]
    public void RefusesPrefixChangesAndStateInsideTheGame()
    {
        var game = Scope(fixture);
        Assert.Throws<TransactionRefusedException>(() => new FileTransactionStore(Target("state")).Apply(Plan(fixture)));
        Assert.False(Directory.Exists(Target("state")));
        Store.Apply(Plan(fixture));
        Assert.Throws<TransactionRefusedException>(() => Store.Remove(game with { PrefixDirectory = null }));
        Assert.Equal(TransactionPhase.Installed, Store.Inventory(game)!.Phase);
    }

    [Fact]
    public async Task ResumesAfterInterruptionBetweenStagingAndPublishingTheJournal()
    {
        await KillAt("apply", "JournalStaged");
        Assert.Single(Directory.GetFiles(State(fixture), ".rhi-s03-journal-*"));
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));
        await FinishInChild("resume", TransactionPhase.Installed);
        Assert.Empty(Directory.GetFiles(State(fixture), ".rhi-s03-journal-*"));
        Assert.Equal(Payload, File.ReadAllBytes(Target("original.dll")));
    }

    [Theory]
    [InlineData("CopyUnderway", false)]
    [InlineData("Staged", false)]
    [InlineData("TargetChanged", true)]
    public async Task ResumesApplicationInANewProcessAfterForcedTermination(string point, bool alreadyPublished)
    {
        await KillAt("apply", point);
        Assert.Equal(alreadyPublished ? Payload : Original, File.ReadAllBytes(Target("original.dll")));
        Assert.False(File.Exists(Target("proxy.dll")));
        Assert.Equal(TransactionPhase.Applying, Store.Inventory(Scope(fixture))!.Phase);
        await FinishInChild("resume", TransactionPhase.Installed);
        Assert.Equal(Payload, File.ReadAllBytes(Target("original.dll")));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Target("proxy.dll")));
        Assert.Empty(Directory.GetFiles(Scope(fixture).InstallationDirectory, ".rhi-s03-*"));
    }

    [Theory]
    [InlineData("CopyUnderway")]
    [InlineData("Staged")]
    public async Task ResumesRestorationInANewProcessWithoutKnowingTheMod(string point)
    {
        Store.Apply(Plan(fixture));
        await KillAt("remove", point);
        Assert.False(File.Exists(Target("proxy.dll")));
        Assert.Equal(Payload, File.ReadAllBytes(Target("original.dll")));
        Assert.Equal(TransactionPhase.Restoring, Store.Inventory(Scope(fixture))!.Phase);
        await FinishInChild("resume", TransactionPhase.Removed);
        Assert.Equal(Original, File.ReadAllBytes(Target("original.dll")));
        Assert.Empty(Directory.GetFiles(Scope(fixture).InstallationDirectory, ".rhi-s03-*"));
    }

    [Fact]
    public async Task LocksSameGameAndDifferentGameWithSamePrefixAcrossProcesses()
    {
        using var holder = Start("apply", "Locked");
        try
        {
            await WaitForPause(holder, "Locked");
            var sameGame = Scope(fixture) with { PrefixDirectory = null };
            Assert.Throws<TransactionBusyException>(() => Store.Apply(new(sameGame, [new("proxy.dll", [0])])));
            var otherGame = Directory.CreateDirectory(Path.Combine(fixture, "Other game")).FullName;
            var otherScope = Scope(fixture) with { InstallationDirectory = otherGame };
            Assert.Throws<TransactionBusyException>(() => Store.Apply(new(otherScope, [new("proxy.dll", [0])])));
            Assert.False(File.Exists(Path.Combine(otherGame, "proxy.dll")));
        }
        finally { await Kill(holder); }

        await FinishInChild("apply", TransactionPhase.Installed);
    }

    private const string BaseHive = "WINE REGISTRY Version 2\n\n#arch=win64\n\n"
        + "[Software\\\\Wine] 7\n#time=0000000000000001\n\"Fixture\"=\"before\"\n\n";

    private const string VulkanKey = "[Software\\\\Khronos\\\\Vulkan\\\\ImplicitLayers]";
    private const string ForeignVulkanValue = "\"C:\\\\Foreign\\\\Layer.json\"=dword:00000000\n";

    private string Hive => Path.Combine(Scope(fixture).PrefixDirectory!, WineVulkanRegistration.Hive);
    private string RegistryLine => $"\"{WineVulkanRegistration.NameFor(Scope(fixture).InstallationDirectory)
        .Replace(@"\", @"\\", StringComparison.Ordinal)}\"=dword:00000000\n";

    private void SeedHive(string content = BaseHive, string z = "/")
    {
        string drives = Directory.CreateDirectory(Path.Combine(Scope(fixture).PrefixDirectory!, "dosdevices")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(drives, "z:"), z);
        File.WriteAllText(Hive, content);
    }

    [Fact]
    public void ReapplyDoesNotWriteAndRemovesAnUntouchedCreatedVulkanKeyByteForByte()
    {
        SeedHive();
        var installed = Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true);
        Assert.Equal(3, installed.Inventory.CompletedSteps);
        Assert.NotNull(installed.Inventory.WineVulkanRegistryValue);
        Assert.Contains(RegistryLine, File.ReadAllText(Hive));
        var mode = File.GetUnixFileMode(Hive);
        var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Hive, time);
        Assert.False(Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true).Changed);
        Assert.Equal(time, File.GetLastWriteTimeUtc(Hive));

        Assert.Equal(TransactionPhase.Removed, Store.Remove(Scope(fixture)).Inventory.Phase);
        Assert.Equal(BaseHive, File.ReadAllText(Hive));
        Assert.Equal(mode, File.GetUnixFileMode(Hive));
        Assert.False(File.Exists(Target(WineVulkanRegistration.ManifestName)));
        Assert.False(File.Exists(Target("vulkan-1.dll")));
    }

    [Fact]
    public void RestorationPreservesOtherWineValuesAndForeignGameFiles()
    {
        SeedHive(BaseHive + VulkanKey + " 42\n#time=0000000000000002\n" + ForeignVulkanValue);
        File.WriteAllBytes(Target("dinput8.dll"), Original);
        Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true);
        var edited = File.ReadAllText(Hive).Replace("\"before\"", "\"run by Wine\"")
            .Replace(" 42\n", " 1800000000\n").Replace("#time=0000000000000002", "#time=0000000000000003");
        File.WriteAllText(Hive, edited);

        Assert.Equal(TransactionPhase.Removed, Store.Remove(Scope(fixture)).Inventory.Phase);
        Assert.Equal(edited.Replace(RegistryLine, "", StringComparison.Ordinal), File.ReadAllText(Hive));
        Assert.Contains(ForeignVulkanValue, File.ReadAllText(Hive));
        Assert.Equal(Original, File.ReadAllBytes(Target("dinput8.dll")));
    }

    [Fact]
    public void RegistryCollisionOrDuplicateSectionRefusesBeforePublishingAnyFiles()
    {
        SeedHive(BaseHive + VulkanKey + "\n" + RegistryLine.ToUpperInvariant());
        Assert.Throws<TransactionRefusedException>(() => Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true));
        Assert.False(File.Exists(Target(WineVulkanRegistration.ManifestName)));
        Assert.Null(Store.PublishedInventory(Scope(fixture)));
        File.WriteAllText(Hive, BaseHive + VulkanKey + "\n" + VulkanKey + "\n");
        Assert.Throws<TransactionRefusedException>(() => Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true));
        Assert.False(File.Exists(Target(WineVulkanRegistration.ManifestName)));
        Assert.Null(Store.PublishedInventory(Scope(fixture)));
    }

    [Fact]
    public void RefusesWrongArchitectureAndAnEscapedAliasBeforeInstallation()
    {
        SeedHive(BaseHive.Replace("#arch=win64", "#arch=win32", StringComparison.Ordinal));
        Assert.Throws<TransactionRefusedException>(() => Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true));
        Assert.Null(Store.PublishedInventory(Scope(fixture)));
        string escaped = RegistryLine.Replace("\"Z:", "\"\\x005a:", StringComparison.Ordinal);
        File.WriteAllText(Hive, BaseHive + VulkanKey + "\n" + escaped);
        Assert.Throws<TransactionRefusedException>(() => Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true));
        Assert.Null(Store.PublishedInventory(Scope(fixture)));
    }

    [Fact]
    public void ChangedDwordAndSharedPrefixFailClosed()
    {
        SeedHive();
        var game = Scope(fixture);
        Store.ApplyPrepared(game, VulkanFiles(), registerWineVulkanLayer: true);
        var other = game with { InstallationDirectory = Directory.CreateDirectory(Path.Combine(fixture, "Other game")).FullName };
        Assert.Throws<TransactionRefusedException>(() => Store.ApplyPrepared(other, VulkanFiles(), registerWineVulkanLayer: true));
        Assert.Empty(Directory.GetFiles(other.InstallationDirectory));

        string foreignEdit = File.ReadAllText(Hive).Replace("dword:00000000", "dword:00000001", StringComparison.Ordinal);
        File.WriteAllText(Hive, foreignEdit);
        Assert.Throws<TransactionRefusedException>(() => Store.Remove(game));
        Assert.Equal(TransactionPhase.Installed, Store.PublishedInventory(game)!.Phase);
        Assert.Equal(foreignEdit, File.ReadAllText(Hive));
        Assert.True(File.Exists(Target("vulkan-1.dll")));
    }

    [Fact]
    public void RegistryTargetAndDriveMappingMustBeSafe()
    {
        SeedHive(z: "/tmp");
        Assert.Throws<TransactionRefusedException>(() => Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true));
        string mapping = Path.Combine(Scope(fixture).PrefixDirectory!, "dosdevices/z:");
        File.Delete(mapping);
        File.CreateSymbolicLink(mapping, "/");
        string outside = Path.Combine(fixture, "foreign-reg");
        File.Move(Hive, outside);
        File.CreateSymbolicLink(Hive, outside);
        Assert.ThrowsAny<IOException>(() => Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true));
        Assert.Equal(BaseHive, File.ReadAllText(outside));
        Assert.False(File.Exists(Target("vulkan-1.dll")));
    }

    [Theory]
    [InlineData("RegistryStaged", false)]
    [InlineData("RegistryChanged", true)]
    public async Task ResumesVulkanRegistrationAfterForcedTermination(string point, bool registered)
    {
        SeedHive();
        await KillAt("apply-vulkan", point);
        Assert.True(File.Exists(Target(WineVulkanRegistration.ManifestName)));
        Assert.Equal(registered, File.ReadAllText(Hive).Contains(RegistryLine, StringComparison.Ordinal));
        var pending = Store.PublishedInventory(Scope(fixture))!;
        Assert.Equal(TransactionPhase.Applying, pending.Phase);
        Assert.True(pending.StepPending);

        await FinishInChild("resume", TransactionPhase.Installed);
        Assert.Contains(RegistryLine, File.ReadAllText(Hive));
        await FinishInChild("remove", TransactionPhase.Removed);
        Assert.Equal(BaseHive, File.ReadAllText(Hive));
    }

    [Theory]
    [InlineData("RegistryStaged", false)]
    [InlineData("RegistryChanged", true)]
    public async Task ResumesVulkanRemovalWithoutLeavingARegistrationToAbsentBinaries(string point, bool unregistered)
    {
        SeedHive();
        Store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true);
        await KillAt("remove", point);
        Assert.True(File.Exists(Target(WineVulkanRegistration.ManifestName)));
        Assert.Equal(!unregistered, File.ReadAllText(Hive).Contains(RegistryLine, StringComparison.Ordinal));
        var pending = Store.PublishedInventory(Scope(fixture))!;
        Assert.Equal(TransactionPhase.Restoring, pending.Phase);
        Assert.True(pending.StepPending);

        await FinishInChild("resume", TransactionPhase.Removed);
        Assert.Equal(BaseHive, File.ReadAllText(Hive));
        Assert.False(File.Exists(Target("vulkan-1.dll")));
        Assert.Empty(Directory.GetFiles(Scope(fixture).PrefixDirectory!, ".rhi-s03-*"));
    }

    private async Task KillAt(string command, string point)
    {
        using var child = Start(command, point);
        try { await WaitForPause(child, point); }
        finally { await Kill(child); }
    }

    private async Task FinishInChild(string command, TransactionPhase phase)
    {
        using var child = Start(command, "-");
        try
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(child.ExitCode == 0, await child.StandardError.ReadToEndAsync());
            Assert.Equal(phase.ToString(), (await child.StandardOutput.ReadToEndAsync()).Trim());
        }
        finally { await Kill(child); }
    }

    private Process Start(string command, string point)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        foreach (string arg in new[] { typeof(FileTransactionTests).Assembly.Location, "transaction-fixture", fixture, command, point })
            info.ArgumentList.Add(arg);
        info.Environment["XDG_STATE_HOME"] = StateHome(fixture);
        return Process.Start(info)!;
    }

    private async Task WaitForPause(Process child, string point)
    {
        var watch = Stopwatch.StartNew();
        var marker = Path.Combine(fixture, "pause-" + point);
        while (!File.Exists(marker) && !child.HasExited && watch.Elapsed < TimeSpan.FromSeconds(15))
            await Task.Delay(20);
        Assert.False(child.HasExited, child.HasExited ? await child.StandardError.ReadToEndAsync() : "");
        Assert.True(File.Exists(marker), $"Child did not reach checkpoint {point}.");
    }

    private static async Task Kill(Process child)
    {
        if (!child.HasExited)
            child.Kill();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    public void Dispose() => Directory.Delete(fixture, recursive: true);
}
