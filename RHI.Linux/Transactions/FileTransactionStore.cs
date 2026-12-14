using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
using RenoDXCommander.Services;

namespace RHI.Linux.Transactions;

public sealed record TransactionScope(string InstallationDirectory, string? PrefixDirectory = null)
{
    internal string? ExpectedInstallationIdentity { get; init; }
    internal string? ExpectedPrefixIdentity { get; init; }
}
// Null means the target must not exist, even if it already contains the intended payload.
public sealed record TransactionFile(string Name, byte[] Payload, string? ExpectedSha256 = null);
public sealed record FileTransactionPlan(TransactionScope Scope, IReadOnlyList<TransactionFile> Files);
internal sealed record PreparedTransactionFile(string Name, int Length, string Sha256, Func<Stream> Open, string? ExpectedSha256 = null);
public enum TransactionPhase { Applying, Installed, Restoring, Removed, Updating }
public sealed record TransactionProfile(uint AppId, string ReShadeVersion, string InstallerSha256)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreservedAsiRoot { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreservedAsiSha256 { get; init; }
}
public sealed record TransactionOwnership(string Name, string? OriginalSha256, string InstalledSha256);
public sealed record TransactionInventory(string Id, TransactionPhase Phase, int CompletedSteps, bool StepPending,
    IReadOnlyList<TransactionOwnership> Files)
{
    public TransactionProfile? Profile { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WineVulkanRegistryValue { get; init; }
}
public sealed record TransactionResult(bool Changed, TransactionInventory Inventory);
public class TransactionRefusedException(string message) : IOException(message);
public sealed class TransactionBusyException(string message) : TransactionRefusedException(message);

internal enum TransactionCheckpoint { Locked, JournalStaged, CopyUnderway, Staged, TargetChanged, RegistryStaged, RegistryChanged }

/// <summary>Journaled transactions over verified local content. Does not resolve Steam paths or choose mods.</summary>
public sealed class FileTransactionStore
{
    private const int LegacyVersion = 1, Version = 2;
    private const int MaxFiles = 32;
    private const int LegacyMaxFileBytes = 8 * 1024 * 1024;
    private const int LegacyMaxImageBytes = 16 * 1024 * 1024;
    internal const int MaxFileBytes = 192 * 1024 * 1024;
    private const int MaxImageBytes = 384 * 1024 * 1024;
    private const int MaxJournalBytes = 24 * 1024 * 1024; // includes old inline v1 journals
    private const int PrivateFileMode = 0x180;
    private const int BlobMode = 0x100; // 0400
    private const string StagePrefix = ".rhi-s03-";
    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private readonly string stateDirectory;
    private readonly Action<TransactionCheckpoint, TransactionPhase>? checkpoint;

    private sealed record StoredImage(string Sha256, int Mode,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Length = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] byte[]? Bytes = null)
    {
        [JsonIgnore] public FileFingerprint Fingerprint => new(Sha256, Mode, Length ?? Bytes!.Length);
        public static StoredImage From(FileFingerprint file) => new(file.Sha256, file.Mode, file.Length);
    }

    private sealed record Entry(string Name, StoredImage? Before, StoredImage After,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StoredImage? UpdateFrom = null);
    private sealed record Journal(int Format, string Id, string Installation, string? Prefix, TransactionPhase Phase,
        int Progress, bool Pending, Entry[] Files,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TransactionProfile? Profile = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WineVulkanRegistration? Registration = null)
    {
        [JsonIgnore] public int StepCount => Files.Length + (Registration is null ? 0 : 1);
    }

    public FileTransactionStore(string? stateDirectory = null) : this(stateDirectory, null) { }

    internal FileTransactionStore(string? stateDirectory, Action<TransactionCheckpoint, TransactionPhase>? checkpoint)
    {
        this.stateDirectory = FullPath(stateDirectory ?? DefaultStateDirectory());
        this.checkpoint = checkpoint;
    }

    public TransactionResult Apply(FileTransactionPlan plan)
    {
        if (plan.Files.Count is < 1 or > MaxFiles || plan.Files.Any(file => file.Payload.Length > MaxFileBytes)
            || plan.Files.Sum(file => (long)file.Payload.Length) > MaxImageBytes)
            throw new TransactionRefusedException("Invalid file count or payload budget.");
        var files = plan.Files.Select(file =>
        {
            byte[] copy = file.Payload.ToArray();
            return new PreparedTransactionFile(file.Name, copy.Length, FileImage.Hash(copy),
                () => new MemoryStream(copy, writable: false), file.ExpectedSha256);
        }).ToArray();
        return ApplyPrepared(plan.Scope, files);
    }

    internal TransactionResult ApplyPrepared(TransactionScope scope, IReadOnlyList<PreparedTransactionFile> files,
        TransactionProfile? profile = null, bool registerWineVulkanLayer = false)
    {
        var requested = NormalizePlan(files);
        string? valueName = null;
        if (registerWineVulkanLayer)
        {
            var gamePath = FullPath(scope.InstallationDirectory);
            if (scope.PrefixDirectory is null || Overlaps(gamePath, FullPath(scope.PrefixDirectory))
                || !requested.Any(file => file.Name == WineVulkanRegistration.ManifestName && file.ExpectedSha256 is null))
                throw new TransactionRefusedException("A Vulkan registration requires a separate prefix and a new RHI layer manifest.");
            valueName = WineVulkanRegistration.NameFor(gamePath);
        }
        return Locked(scope, (game, proton, state, key, prefix) =>
        {
            var current = Load(state, key, prefix);
            if (current is { Phase: not TransactionPhase.Removed })
            {
                if (current.Phase is TransactionPhase.Restoring or TransactionPhase.Updating || current.Profile != profile
                    || current.Registration?.ValueName != valueName || !SamePlan(current.Files, requested))
                    throw new TransactionRefusedException("Another plan already owns this installation; resume or remove it first.");
                return Advance(game, proton, state, key, current);
            }

            WineVulkanRegistration? registration = null;
            if (valueName is not null)
            {
                if (prefix == key)
                    throw new TransactionRefusedException("The selected prefix and installation refer to the same directory.");
                proton!.RequireDefaultWineZDrive();
                proton.RequireFileOwnershipCompatible();
                var hive = WineVulkanRegistration.Inspect(WineVulkanRegistration.ReadHive(proton), valueName);
                if (hive.IsRegistered)
                    throw new TransactionRefusedException("The selected Vulkan registry value already exists and is not owned by RHI.");
                registration = new(valueName, CreatedSection: hive.Section < 0);
            }

            var entries = new List<Entry>();
            long imageBytes = 0;
            foreach (var file in requested)
            {
                var before = game.Fingerprint(file.Name, MaxFileBytes, gameTarget: true);
                if (before?.Sha256 != file.ExpectedSha256)
                    throw new TransactionRefusedException($"'{file.Name}' is foreign or does not match the approved fingerprint.");
                imageBytes += file.Length + (before?.Length ?? 0);
                if (imageBytes > MaxImageBytes)
                    throw new TransactionRefusedException("The plan exceeds the transaction backup and payload budget.");
                entries.Add(new(file.Name, before is null ? null : StoredImage.From(before),
                    new(file.Sha256, before?.Mode ?? PrivateFileMode, file.Length)));
            }

            // Save and sync all payloads and backups before publishing ownership or touching a target.
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry.Before is { } backup)
                    PersistBlob(state, backup, () => game.OpenReadable(entry.Name, MaxFileBytes, true,
                        out _, out _) ?? throw Conflict(entry.Name));
                PersistBlob(state, entry.After, requested[i].Open);
            }
            var journal = new Journal(Version, Guid.NewGuid().ToString("N"), key, prefix,
                TransactionPhase.Applying, 0, false, entries.ToArray(), profile, registration);
            Save(state, key, journal);
            return Advance(game, proton, state, key, journal);
        });
    }

    internal TransactionResult UpdatePrepared(TransactionScope scope, string expectedId,
        IReadOnlyList<PreparedTransactionFile> files, TransactionProfile profile)
    {
        var requested = NormalizePlan(files);
        return Locked(scope, (game, proton, state, key, prefix) =>
        {
            var current = RequiredJournal(state, key, prefix);
            if (current.Registration is not null)
                throw new TransactionRefusedException("Updating a Vulkan registration in place is not supported; restore it first.");
            if (current.Id != expectedId || current.Phase != TransactionPhase.Installed || current.Format != Version
                || current.Profile is { } owner && owner.AppId != profile.AppId
                || !current.Files.Select(file => file.Name).SequenceEqual(requested.Select(file => file.Name))
                || requested.Any(file => file.ExpectedSha256 is not null))
                throw new TransactionRefusedException("An update requires the same installed transaction and exact target names.");
            CheckAll(game, proton, current);
            RequireBlobs(state, current, restoring: true);
            if (current.Profile == profile && current.Files.Zip(requested).All(pair =>
                pair.First.After.Sha256 == pair.Second.Sha256 && pair.First.After.Fingerprint.Length == pair.Second.Length))
                return new(false, ToInventory(current));
            var entries = current.Files.Zip(requested, (old, file) => old with
            {
                UpdateFrom = old.After,
                After = new(file.Sha256, old.After.Mode, file.Length)
            }).ToArray();
            if (ImageBudget(entries) > 2L * MaxImageBytes || ImageBudget(entries, includeUpdateFrom: false) > MaxImageBytes)
                throw new TransactionRefusedException("The update exceeds the transaction backup and payload budget.");
            for (int i = 0; i < entries.Length; i++)
                PersistBlob(state, entries[i].After, requested[i].Open);
            var next = current with { Id = Guid.NewGuid().ToString("N"), Profile = profile,
                Phase = TransactionPhase.Updating, Progress = 0, Pending = false, Files = entries };
            Save(state, key, next);
            return Advance(game, proton, state, key, next);
        });
    }

    public TransactionResult Resume(TransactionScope scope, string? expectedId = null) => Locked(scope, (game, proton, state, key, prefix) =>
    {
        var journal = RequiredJournal(state, key, prefix);
        if (expectedId is not null && expectedId != journal.Id)
            throw new TransactionRefusedException("The selected transaction changed before resume.");
        return Advance(game, proton, state, key, journal);
    });

    public TransactionResult Remove(TransactionScope scope, string? expectedId = null) => Locked(scope, (game, proton, state, key, prefix) =>
    {
        var journal = RequiredJournal(state, key, prefix);
        if (expectedId is not null && expectedId != journal.Id)
            throw new TransactionRefusedException("The selected transaction changed before removal.");
        if (journal.Phase is TransactionPhase.Applying or TransactionPhase.Updating)
            throw new TransactionRefusedException("Application or update is interrupted; resume it before removal.");
        if (journal.Phase != TransactionPhase.Installed)
            return Advance(game, proton, state, key, journal);

        CheckAll(game, proton, journal);
        RequireBlobs(state, journal, restoring: true);
        journal = journal with { Phase = TransactionPhase.Restoring, Progress = 0 };
        Save(state, key, journal);
        return Advance(game, proton, state, key, journal);
    });

    public TransactionInventory VerifyInstalled(TransactionScope scope) =>
        WithVerifiedInstallation(scope, (_, inventory) => inventory);

    internal T WithVerifiedInstallation<T>(TransactionScope scope, Func<LinuxTransactionDirectory, TransactionInventory, T> action) =>
        Locked(scope, (game, proton, state, key, prefix) =>
        {
            var journal = RequiredJournal(state, key, prefix);
            if (journal.Phase != TransactionPhase.Installed)
                throw new TransactionRefusedException("This installation has no completed transaction.");
            CheckAll(game, proton, journal);
            if (journal.Registration is not null)
                proton!.RequireDefaultWineZDrive();
            return action(game, ToInventory(journal));
        });

    public TransactionInventory? Inventory(TransactionScope scope) => Locked(scope, (_, _, state, key, prefix) =>
        Load(state, key, prefix) is { } journal ? ToInventory(journal) : null);

    // Inspect an atomically published journal only. Real actions revalidate under the existing locks.
    public TransactionInventory? PublishedInventory(TransactionScope scope) =>
        WithScope<TransactionInventory?>(scope, (_, _, key, prefix, roots) =>
        {
            LinuxTransactionDirectory state;
            try { state = LinuxTransactionDirectory.Open(stateDirectory, forbidden: roots); }
            catch (DirectoryNotFoundException) { return null; }
            using (state)
            {
                state.RequirePrivateState();
                return state.Read(JournalName(key), MaxJournalBytes) is { } image
                    ? ToInventory(Decode(image, key, prefix))
                    : null;
            }
        });

    private TransactionResult Advance(LinuxTransactionDirectory game, LinuxTransactionDirectory? proton,
        LinuxTransactionDirectory state, string key, Journal journal)
    {
        CheckAll(game, proton, journal);
        if (journal.Registration is not null && journal.Phase is TransactionPhase.Applying or TransactionPhase.Installed)
            proton!.RequireDefaultWineZDrive();
        if (journal.Phase is TransactionPhase.Installed or TransactionPhase.Removed)
            return new(false, ToInventory(journal));

        bool restoring = journal.Phase == TransactionPhase.Restoring;
        RequireBlobs(state, journal, restoring);
        while (journal.Progress < journal.StepCount)
        {
            int position = restoring ? journal.StepCount - 1 - journal.Progress : journal.Progress;
            if (position == journal.Files.Length)
            {
                journal = AdvanceRegistration(proton!, state, key, journal, !restoring);
                continue;
            }
            var file = journal.Files[position];
            var from = restoring ? file.After : file.UpdateFrom ?? file.Before;
            var to = restoring ? file.Before : file.After;
            string stage = $"{StagePrefix}{journal.Id}-{position}-{(restoring ? "restore" : "apply")}";
            var observed = game.Fingerprint(file.Name, MaxFileBytes, gameTarget: true);
            if (observed != from?.Fingerprint && !(journal.Pending && (observed == to?.Fingerprint)))
                throw Conflict(file.Name);
            if (!journal.Pending)
            {
                if (game.Fingerprint(stage, MaxFileBytes) is not null)
                    throw new TransactionRefusedException($"Unexpected staging file '{stage}'.");
                journal = journal with { Pending = true };
                Save(state, key, journal);
            }
            if (observed != to?.Fingerprint)
            {
                game.Set(file.Name, from?.Fingerprint, to?.Fingerprint, to is null ? null : () => OpenImage(state, to),
                    stage, MaxFileBytes, gameTarget: true,
                    midCopy: () => checkpoint?.Invoke(TransactionCheckpoint.CopyUnderway, journal.Phase),
                    afterStaging: () => checkpoint?.Invoke(TransactionCheckpoint.Staged, journal.Phase));
                checkpoint?.Invoke(TransactionCheckpoint.TargetChanged, journal.Phase);
            }
            else
            {
                if (game.Fingerprint(stage, MaxFileBytes) is not null)
                    throw new TransactionRefusedException($"Unexpected staging file '{stage}'.");
                // A restart may observe a rename/unlink performed before its directory was synced.
                if (from?.Fingerprint != to?.Fingerprint)
                    game.SyncChanges();
            }

            journal = journal with { Pending = false, Progress = journal.Progress + 1 };
            Save(state, key, journal);
        }
        CheckAll(game, proton, journal);
        journal = journal with { Phase = restoring ? TransactionPhase.Removed : TransactionPhase.Installed,
            Files = journal.Phase == TransactionPhase.Updating
                ? journal.Files.Select(file => file with { UpdateFrom = null }).ToArray() : journal.Files };
        Save(state, key, journal);
        return new(true, ToInventory(journal));
    }

    private Journal AdvanceRegistration(LinuxTransactionDirectory prefix, LinuxTransactionDirectory state, string key,
        Journal journal, bool register)
    {
        var registration = journal.Registration!;
        prefix.RequireFileOwnershipCompatible();
        var current = WineVulkanRegistration.ReadHive(prefix);
        var observed = WineVulkanRegistration.Inspect(current, registration.ValueName);
        string stage = $"{StagePrefix}{journal.Id}-vulkan-{(register ? "apply" : "restore")}";
        if (!journal.Pending)
        {
            if (observed.IsRegistered == register || prefix.Fingerprint(stage, WineVulkanRegistration.MaxHiveBytes) is not null)
                throw Conflict(WineVulkanRegistration.Hive);
            journal = journal with { Pending = true };
            Save(state, key, journal);
        }
        if (observed.IsRegistered != register)
        {
            var changed = registration.Change(current, observed, register);
            prefix.Set(WineVulkanRegistration.Hive, current.Fingerprint, changed.Fingerprint,
                () => new MemoryStream(changed.Bytes, writable: false), stage, WineVulkanRegistration.MaxHiveBytes,
                gameTarget: true, afterStaging: () => checkpoint?.Invoke(TransactionCheckpoint.RegistryStaged, journal.Phase));
            checkpoint?.Invoke(TransactionCheckpoint.RegistryChanged, journal.Phase);
        }
        else
        {
            if (prefix.Fingerprint(stage, WineVulkanRegistration.MaxHiveBytes) is not null)
                throw Conflict(WineVulkanRegistration.Hive);
            prefix.SyncChanges();
        }
        journal = journal with { Pending = false, Progress = journal.Progress + 1 };
        Save(state, key, journal);
        return journal;
    }

    private static void CheckAll(LinuxTransactionDirectory game, LinuxTransactionDirectory? prefix, Journal journal)
    {
        bool restoring = journal.Phase is TransactionPhase.Restoring or TransactionPhase.Removed;
        if (journal.Registration is { } registration)
        {
            int step = restoring ? 0 : journal.Files.Length;
            bool expected = (step < journal.Progress) != restoring;
            var hive = WineVulkanRegistration.Inspect(WineVulkanRegistration.ReadHive(prefix!), registration.ValueName);
            if (hive.IsRegistered != expected && !(step == journal.Progress && journal.Pending)
                || !restoring && !hive.IsRegistered && (hive.Section < 0) != registration.CreatedSection)
                throw Conflict(WineVulkanRegistration.Hive);
        }
        for (int position = 0; position < journal.Files.Length; position++)
        {
            var file = journal.Files[position];
            int step = restoring ? journal.StepCount - 1 - position : position;
            var from = restoring ? file.After : file.UpdateFrom ?? file.Before;
            var to = restoring ? file.Before : file.After;
            var observed = game.Fingerprint(file.Name, MaxFileBytes, gameTarget: true);
            if (observed != (step < journal.Progress ? to : from)?.Fingerprint
                && !(step == journal.Progress && journal.Pending && (observed == to?.Fingerprint)))
                throw Conflict(file.Name);
        }
    }

    private static TransactionRefusedException Conflict(string name) =>
        new($"'{name}' was modified outside the transaction; the journal and backups have been retained.");

    private T WithScope<T>(TransactionScope scope,
        Func<LinuxTransactionDirectory, LinuxTransactionDirectory?, string, string?, IReadOnlySet<string>, T> action)
    {
        string gamePath = FullPath(scope.InstallationDirectory);
        string? prefixPath = scope.PrefixDirectory is null ? null : FullPath(scope.PrefixDirectory);
        if (Overlaps(gamePath, stateDirectory) || prefixPath is not null && Overlaps(prefixPath, stateDirectory))
            throw new TransactionRefusedException("The state directory must be separate from the installation and prefix.");
        using var game = LinuxTransactionDirectory.Open(gamePath);
        using var prefix = prefixPath is null ? null : LinuxTransactionDirectory.Open(prefixPath);
        string key = game.Identity;
        string? prefixKey = prefix?.Identity;
        if (scope.ExpectedInstallationIdentity is { } expectedGame && expectedGame != key
            || scope.ExpectedPrefixIdentity is { } expectedPrefix && expectedPrefix != prefixKey)
            throw new TransactionRefusedException("The selected installation or prefix was replaced after validation.");
        var roots = new HashSet<string>(StringComparer.Ordinal) { key };
        if (prefixKey is not null)
            roots.Add(prefixKey);
        return action(game, prefix, key, prefixKey, roots);
    }

    private T Locked<T>(TransactionScope scope,
        Func<LinuxTransactionDirectory, LinuxTransactionDirectory?, LinuxTransactionDirectory, string, string?, T> action) =>
        WithScope(scope, (game, proton, key, prefixKey, roots) =>
    {
        using var state = LinuxTransactionDirectory.Open(stateDirectory, create: true, forbidden: roots);
        state.RequirePrivateState();
        game.RequireFileOwnershipCompatible();
        var locks = new List<SafeFileHandle>();
        try
        {
            foreach (string root in roots.Order(StringComparer.Ordinal))
                locks.Add(state.Lock($"lock-{HashKey(root)}"));
            checkpoint?.Invoke(TransactionCheckpoint.Locked, TransactionPhase.Applying);
            return action(game, proton, state, key, prefixKey);
        }
        finally
        {
            foreach (var opened in locks)
                opened.Dispose();
        }
    });

    private static string JournalName(string key) => $"journal-{HashKey(key)}.json";
    private static string JournalStage(string key) => $"{StagePrefix}journal-{HashKey(key)}";
    private static string HashKey(string key) => FileImage.Hash(Encoding.UTF8.GetBytes(key));

    private void Save(LinuxTransactionDirectory state, string key, Journal journal)
    {
        var image = FileImage.Create(JsonSerializer.SerializeToUtf8Bytes(journal, Json), PrivateFileMode);
        if (image.Bytes.Length > MaxJournalBytes)
            throw new TransactionRefusedException("The journal exceeds the S03 size limit.");
        state.Set(JournalName(key), state.Read(JournalName(key), MaxJournalBytes), image, JournalStage(key), MaxJournalBytes,
            afterStaging: () => checkpoint?.Invoke(TransactionCheckpoint.JournalStaged, journal.Phase));
    }

    private static Journal? Load(LinuxTransactionDirectory state, string key, string? prefix)
    {
        var old = state.Read(JournalName(key), MaxJournalBytes);
        var current = old is null ? null : Decode(old, key, prefix);
        if (state.Read(JournalStage(key), MaxJournalBytes) is not { } staged)
            return current;
        if (current is null)
            throw new TransactionRefusedException("A staged journal has no published predecessor.");
        var next = Decode(staged, key, prefix);
        if (!IsSuccessor(current, next))
            throw new TransactionRefusedException("The staged journal is not a valid successor; nothing was applied.");
        state.Set(JournalName(key), old, staged, JournalStage(key), MaxJournalBytes);
        return next;
    }

    private static Journal RequiredJournal(LinuxTransactionDirectory state, string key, string? prefix) =>
        Load(state, key, prefix) ?? throw new TransactionRefusedException("No transaction journal for this installation.");

    private static bool IsSuccessor(Journal old, Journal next)
    {
        if (old.Phase == TransactionPhase.Removed)
            return next.Phase == TransactionPhase.Applying && next.Progress == 0 && !next.Pending && old.Id != next.Id;
        if (old.Format != next.Format || old.Registration != next.Registration
            || old.Files.Length != next.Files.Length || old.Files.Zip(next.Files).Any(e =>
            e.First.Name != e.Second.Name || e.First.Before?.Fingerprint != e.Second.Before?.Fingerprint))
            return false;
        if (old.Phase == TransactionPhase.Installed && next.Phase == TransactionPhase.Updating)
            return old.Id != next.Id && next.Progress == 0 && !next.Pending && next.Profile is not null
                && (old.Profile is null || old.Profile.AppId == next.Profile.AppId)
                && old.Files.Zip(next.Files).All(e => e.First.After.Fingerprint == e.Second.UpdateFrom?.Fingerprint
                    && e.First.After.Mode == e.Second.After.Mode);
        bool completingUpdate = old.Phase == TransactionPhase.Updating && next.Phase == TransactionPhase.Installed;
        if (old.Id != next.Id || old.Profile != next.Profile || old.Files.Zip(next.Files).Any(e =>
            e.First.After.Fingerprint != e.Second.After.Fingerprint
            || !completingUpdate && e.First.UpdateFrom?.Fingerprint != e.Second.UpdateFrom?.Fingerprint))
            return false;
        return (old.Phase, next.Phase) switch
        {
            (TransactionPhase.Installed, TransactionPhase.Restoring) => next.Progress == 0 && !next.Pending,
            (TransactionPhase.Applying or TransactionPhase.Updating, TransactionPhase.Installed) or
            (TransactionPhase.Restoring, TransactionPhase.Removed) => old.Progress == old.StepCount,
            _ when old.Phase == next.Phase && old.Phase is TransactionPhase.Applying or TransactionPhase.Restoring or TransactionPhase.Updating =>
                old.Pending != next.Pending && next.Progress == old.Progress + (old.Pending ? 1 : 0),
            _ => false
        };
    }

    private static Journal Decode(FileImage image, string key, string? prefix)
    {
        Journal? journal;
        try { journal = JsonSerializer.Deserialize<Journal>(image.Bytes, Json); }
        catch (JsonException) { throw new TransactionRefusedException("The transaction journal is invalid; backups have been retained."); }
        if (journal is null || journal.Format is not (LegacyVersion or Version) || !Guid.TryParseExact(journal.Id, "N", out _)
            || journal.Installation != key || journal.Prefix != prefix || !Enum.IsDefined(journal.Phase)
            || journal.Files is not { Length: > 0 and <= MaxFiles } || journal.Progress < 0 || journal.Progress > journal.StepCount
            || journal.Pending && journal.Progress == journal.StepCount
            || journal.Phase is TransactionPhase.Installed or TransactionPhase.Removed && journal.Progress != journal.StepCount
            || journal.Registration is { } registration && (journal.Format != Version || journal.Prefix is null
                || journal.Prefix == journal.Installation || journal.Phase == TransactionPhase.Updating
                || !WineVulkanRegistration.IsValidName(registration.ValueName)
                || !journal.Files.Any(file => file is { Name: WineVulkanRegistration.ManifestName, Before: null }))
            || journal.Phase == TransactionPhase.Updating && (journal.Format != Version || journal.Profile is null)
            || journal.Profile is { } profile && (journal.Format != Version || profile.AppId == 0
                || profile.ReShadeVersion is not { Length: > 0 and <= 80 } || !IsSha(profile.InstallerSha256)
                || (profile.PreservedAsiRoot is null ? profile.PreservedAsiSha256 is not null
                    : !Path.IsPathFullyQualified(profile.PreservedAsiRoot) || !IsSha(profile.PreservedAsiSha256))))
            throw new TransactionRefusedException("The journal is invalid or describes a different scope.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in journal.Files)
        {
            if (file is null || !ValidName(file.Name) || !names.Add(file.Name) || !ValidImage(file.After, journal.Format)
                || file.Before is not null && !ValidImage(file.Before, journal.Format)
                || (journal.Phase == TransactionPhase.Updating ? !ValidImage(file.UpdateFrom, journal.Format) : file.UpdateFrom is not null))
                throw new TransactionRefusedException("A journal entry or backup is invalid; backups have been retained.");
        }
        if (ImageBudget(journal.Files, includeUpdateFrom: false) > (journal.Format == LegacyVersion ? LegacyMaxImageBytes : MaxImageBytes)
            || ImageBudget(journal.Files) > 2L * MaxImageBytes)
            throw new TransactionRefusedException("The journal exceeds the transaction backup and payload budget.");
        return journal;
    }

    private static long ImageBudget(Entry[] files, bool includeUpdateFrom = true) => files.Sum(file =>
        (long)file.After.Fingerprint.Length + (file.Before?.Fingerprint.Length ?? 0)
        + (includeUpdateFrom ? file.UpdateFrom?.Fingerprint.Length ?? 0 : 0));

    private static bool ValidImage(StoredImage? image, int format)
    {
        if (image is null || image.Mode is < 0 or > 0x1ff || !IsSha(image.Sha256))
            return false;
        return format == LegacyVersion
            ? image.Length is null && image.Bytes is { Length: <= LegacyMaxFileBytes } bytes && FileImage.Hash(bytes) == image.Sha256
            : image.Bytes is null && image.Length is >= 0 and <= MaxFileBytes;
    }

    private static string BlobName(string hash) => $"blob-{hash}";
    private static FileFingerprint BlobFingerprint(StoredImage image) => image.Fingerprint with { Mode = BlobMode };

    private static void PersistBlob(LinuxTransactionDirectory state, StoredImage image, Func<Stream> open)
    {
        string name = BlobName(image.Sha256);
        using var locked = state.Lock("lock-" + name);
        var expected = BlobFingerprint(image);
        if (state.Fingerprint(name, MaxFileBytes) is { } existing)
        {
            if (existing != expected)
                throw new TransactionRefusedException($"Stored image '{name}' is corrupt; it has been retained.");
            return;
        }
        state.Set(name, null, expected, open, StagePrefix + name, MaxFileBytes);
    }

    private static void RequireBlobs(LinuxTransactionDirectory state, Journal journal, bool restoring)
    {
        if (journal.Format == LegacyVersion)
            return;
        var required = journal.Files.SelectMany(entry => restoring ? new[] { entry.Before } : [entry.Before, entry.After])
            .OfType<StoredImage>().DistinctBy(image => (image.Sha256, image.Length));
        foreach (var image in required)
            if (state.Fingerprint(BlobName(image.Sha256), MaxFileBytes) != BlobFingerprint(image))
                throw new TransactionRefusedException($"Required stored image '{image.Sha256}' is missing or corrupt; the journal has been retained.");
    }

    private static Stream OpenImage(LinuxTransactionDirectory state, StoredImage image)
    {
        if (image.Bytes is { } bytes)
            return new MemoryStream(bytes, writable: false);
        return state.OpenReadable(BlobName(image.Sha256), MaxFileBytes, false, out _, out _)
            ?? throw new TransactionRefusedException($"Required stored image '{image.Sha256}' is missing.");
    }

    private static PreparedTransactionFile[] NormalizePlan(IReadOnlyList<PreparedTransactionFile> files)
    {
        if (files.Count is < 1 or > MaxFiles)
            throw new TransactionRefusedException($"A plan must contain 1 to {MaxFiles} files.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var copy = new List<PreparedTransactionFile>();
        long length = 0;
        foreach (var file in files)
        {
            var expected = file.ExpectedSha256?.ToLowerInvariant();
            if (!ValidName(file.Name) || !names.Add(file.Name) || file.Length is < 0 or > MaxFileBytes
                || !IsSha(file.Sha256) || expected is not null && !IsSha(expected))
                throw new TransactionRefusedException("Invalid file name, collision, file size or SHA-256 in the plan.");
            length += file.Length;
            if (length > MaxImageBytes)
                throw new TransactionRefusedException("The plan exceeds the transaction payload budget.");
            copy.Add(file with { ExpectedSha256 = expected });
        }
        return copy.OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
    }

    private static bool IsSha(string? value) => value is { Length: 64 }
        && value.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool ValidName(string? name) => name is not null && ModPlanRules.IsSimpleFileName(name)
        && Encoding.UTF8.GetByteCount(name) <= 200 && name.IndexOfAny(['*', '?', '"', '<', '>', '|']) < 0
        && !name.EndsWith(' ') && !name.EndsWith('.') && !name.StartsWith(StagePrefix, StringComparison.OrdinalIgnoreCase);

    private static bool SamePlan(Entry[] entries, PreparedTransactionFile[] requested) => entries.Length == requested.Length
        && entries.Zip(requested).All(pair => pair.First.Name == pair.Second.Name
            && pair.First.Before?.Sha256 == pair.Second.ExpectedSha256
            && pair.First.After.Fingerprint.Length == pair.Second.Length
            && pair.First.After.Sha256 == pair.Second.Sha256);

    private static TransactionInventory ToInventory(Journal journal) => new(journal.Id, journal.Phase, journal.Progress,
        journal.Pending, journal.Files.Select(file => new TransactionOwnership(file.Name, file.Before?.Sha256, file.After.Sha256)).ToArray())
        { Profile = journal.Profile, WineVulkanRegistryValue = journal.Registration?.ValueName };

    private static string FullPath(string path) => Path.IsPathFullyQualified(path)
        ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
        : throw new TransactionRefusedException("Installation, prefix and state paths must be absolute.");

    private static bool Overlaps(string a, string b) => a == b || a == "/" || b == "/"
        || a.StartsWith(b + "/", StringComparison.Ordinal) || b.StartsWith(a + "/", StringComparison.Ordinal);

    private static string DefaultStateDirectory()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        var state = !string.IsNullOrEmpty(xdg) && Path.IsPathFullyQualified(xdg) ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        return Path.Combine(state, "rhi", "transactions-v1");
    }
}
