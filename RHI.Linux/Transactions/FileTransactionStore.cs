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
public enum TransactionPhase { Applying, Installed, Restoring, Removed }
public sealed record TransactionOwnership(string Name, string? OriginalSha256, string InstalledSha256);
public sealed record TransactionInventory(string Id, TransactionPhase Phase, int CompletedSteps, bool StepPending,
    IReadOnlyList<TransactionOwnership> Files);
public sealed record TransactionResult(bool Changed, TransactionInventory Inventory);
public class TransactionRefusedException(string message) : IOException(message);
public sealed class TransactionBusyException(string message) : TransactionRefusedException(message);

internal enum TransactionCheckpoint { Locked, JournalStaged, CopyUnderway, Staged, TargetChanged }

/// <summary>Fixture-sized S03 transaction engine. Does not resolve Steam paths or choose mods.</summary>
public sealed class FileTransactionStore
{
    private const int Version = 1;
    private const int MaxFiles = 32;
    private const int MaxFileBytes = 8 * 1024 * 1024;
    private const int MaxImageBytes = 16 * 1024 * 1024;
    private const int MaxJournalBytes = 24 * 1024 * 1024;
    private const int PrivateFileMode = 0x180;
    private const string StagePrefix = ".rhi-s03-";
    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
    private readonly string stateDirectory;
    private readonly Action<TransactionCheckpoint, TransactionPhase>? checkpoint;

    private sealed record Entry(string Name, FileImage? Before, FileImage After);
    private sealed record Journal(int Format, string Id, string Installation, string? Prefix, TransactionPhase Phase,
        int Progress, bool Pending, Entry[] Files);

    public FileTransactionStore(string? stateDirectory = null) : this(stateDirectory, null) { }

    internal FileTransactionStore(string? stateDirectory, Action<TransactionCheckpoint, TransactionPhase>? checkpoint)
    {
        this.stateDirectory = FullPath(stateDirectory ?? DefaultStateDirectory());
        this.checkpoint = checkpoint;
    }

    public TransactionResult Apply(FileTransactionPlan plan)
    {
        var requested = SnapshotPlan(plan.Files);
        return Locked(plan.Scope, (game, state, key, prefix) =>
        {
            var current = Load(state, key, prefix);
            if (current is { Phase: not TransactionPhase.Removed })
            {
                if (current.Phase == TransactionPhase.Restoring || !SamePlan(current.Files, requested))
                    throw new TransactionRefusedException("Another plan already owns this installation; resume or remove it first.");
                return Advance(game, state, key, current);
            }

            var entries = new List<Entry>();
            long imageBytes = 0;
            foreach (var file in requested)
            {
                var before = game.Read(file.Name, MaxFileBytes, gameTarget: true);
                if (before?.Sha256 != file.ExpectedSha256)
                    throw new TransactionRefusedException($"'{file.Name}' is foreign or does not match the approved fingerprint.");
                imageBytes += file.Payload.Length + (before?.Bytes.Length ?? 0);
                if (imageBytes > MaxImageBytes)
                    throw new TransactionRefusedException("The plan exceeds the S03 backup and payload budget.");
                entries.Add(new(file.Name, before, FileImage.Create(file.Payload, before?.Mode ?? PrivateFileMode)));
            }
            var journal = new Journal(Version, Guid.NewGuid().ToString("N"), key, prefix,
                TransactionPhase.Applying, 0, false, entries.ToArray());
            Save(state, key, journal);
            return Advance(game, state, key, journal);
        });
    }

    public TransactionResult Resume(TransactionScope scope, string? expectedId = null) => Locked(scope, (game, state, key, prefix) =>
    {
        var journal = RequiredJournal(state, key, prefix);
        if (expectedId is not null && expectedId != journal.Id)
            throw new TransactionRefusedException("The selected transaction changed before resume.");
        return Advance(game, state, key, journal);
    });

    public TransactionResult Remove(TransactionScope scope, string? expectedId = null) => Locked(scope, (game, state, key, prefix) =>
    {
        var journal = RequiredJournal(state, key, prefix);
        if (expectedId is not null && expectedId != journal.Id)
            throw new TransactionRefusedException("The selected transaction changed before removal.");
        if (journal.Phase == TransactionPhase.Applying)
            throw new TransactionRefusedException("Application is interrupted; resume it before removal.");
        if (journal.Phase != TransactionPhase.Installed)
            return Advance(game, state, key, journal);

        CheckAll(game, journal);
        journal = journal with { Phase = TransactionPhase.Restoring, Progress = 0 };
        Save(state, key, journal);
        return Advance(game, state, key, journal);
    });

    public TransactionInventory VerifyInstalled(TransactionScope scope) => Locked(scope, (game, state, key, prefix) =>
    {
        var journal = RequiredJournal(state, key, prefix);
        if (journal.Phase != TransactionPhase.Installed)
            throw new TransactionRefusedException("This installation has no completed transaction.");
        CheckAll(game, journal);
        return ToInventory(journal);
    });

    public TransactionInventory? Inventory(TransactionScope scope) => Locked(scope, (_, state, key, prefix) =>
        Load(state, key, prefix) is { } journal ? ToInventory(journal) : null);

    private TransactionResult Advance(LinuxTransactionDirectory game, LinuxTransactionDirectory state, string key, Journal journal)
    {
        CheckAll(game, journal);
        if (journal.Phase is TransactionPhase.Installed or TransactionPhase.Removed)
            return new(false, ToInventory(journal));

        bool restoring = journal.Phase == TransactionPhase.Restoring;
        while (journal.Progress < journal.Files.Length)
        {
            int position = restoring ? journal.Files.Length - 1 - journal.Progress : journal.Progress;
            var file = journal.Files[position];
            var from = restoring ? file.After : file.Before;
            var to = restoring ? file.Before : file.After;
            string stage = $"{StagePrefix}{journal.Id}-{position}-{(restoring ? "restore" : "apply")}";
            var observed = game.Read(file.Name, MaxFileBytes, gameTarget: true);
            if (!FileImage.Same(observed, from) && !(journal.Pending && FileImage.Same(observed, to)))
                throw Conflict(file.Name);
            if (!journal.Pending)
            {
                if (game.Read(stage, MaxFileBytes) is not null)
                    throw new TransactionRefusedException($"Unexpected staging file '{stage}'.");
                journal = journal with { Pending = true };
                Save(state, key, journal);
            }
            if (!FileImage.Same(observed, to))
            {
                game.Set(file.Name, from, to, stage, MaxFileBytes, gameTarget: true,
                    midCopy: () => checkpoint?.Invoke(TransactionCheckpoint.CopyUnderway, journal.Phase),
                    afterStaging: () => checkpoint?.Invoke(TransactionCheckpoint.Staged, journal.Phase));
                checkpoint?.Invoke(TransactionCheckpoint.TargetChanged, journal.Phase);
            }
            else
            {
                if (game.Read(stage, MaxFileBytes) is not null)
                    throw new TransactionRefusedException($"Unexpected staging file '{stage}'.");
                // A restart may observe a rename/unlink performed before its directory was synced.
                if (!FileImage.Same(from, to))
                    game.SyncChanges();
            }

            journal = journal with { Pending = false, Progress = journal.Progress + 1 };
            Save(state, key, journal);
        }
        CheckAll(game, journal);
        journal = journal with { Phase = restoring ? TransactionPhase.Removed : TransactionPhase.Installed };
        Save(state, key, journal);
        return new(true, ToInventory(journal));
    }

    private static void CheckAll(LinuxTransactionDirectory game, Journal journal)
    {
        bool restoring = journal.Phase is TransactionPhase.Restoring or TransactionPhase.Removed;
        for (int position = 0; position < journal.Files.Length; position++)
        {
            var file = journal.Files[position];
            int step = restoring ? journal.Files.Length - 1 - position : position;
            var from = restoring ? file.After : file.Before;
            var to = restoring ? file.Before : file.After;
            var observed = game.Read(file.Name, MaxFileBytes, gameTarget: true);
            if (!FileImage.Same(observed, step < journal.Progress ? to : from)
                && !(step == journal.Progress && journal.Pending && FileImage.Same(observed, to)))
                throw Conflict(file.Name);
        }
    }

    private static TransactionRefusedException Conflict(string name) =>
        new($"'{name}' was modified outside the transaction; the journal and backups have been retained.");

    private T Locked<T>(TransactionScope scope, Func<LinuxTransactionDirectory, LinuxTransactionDirectory, string, string?, T> action)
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
        using var state = LinuxTransactionDirectory.Open(stateDirectory, create: true, forbidden: roots);
        state.RequirePrivateState();
        game.RequireFileOwnershipCompatible();
        var locks = new List<SafeFileHandle>();
        try
        {
            foreach (string root in roots.Order(StringComparer.Ordinal))
                locks.Add(state.Lock($"lock-{HashKey(root)}"));
            checkpoint?.Invoke(TransactionCheckpoint.Locked, TransactionPhase.Applying);
            return action(game, state, key, prefixKey);
        }
        finally
        {
            foreach (var opened in locks)
                opened.Dispose();
        }
    }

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
        if (old.Id != next.Id || old.Files.Length != next.Files.Length || old.Files.Zip(next.Files).Any(e =>
            e.First.Name != e.Second.Name || !FileImage.Same(e.First.Before, e.Second.Before) || !FileImage.Same(e.First.After, e.Second.After)))
            return false;
        return (old.Phase, next.Phase) switch
        {
            (TransactionPhase.Installed, TransactionPhase.Restoring) => next.Progress == 0 && !next.Pending,
            (TransactionPhase.Applying, TransactionPhase.Installed) or
            (TransactionPhase.Restoring, TransactionPhase.Removed) => old.Progress == old.Files.Length,
            _ when old.Phase == next.Phase && old.Phase is TransactionPhase.Applying or TransactionPhase.Restoring =>
                old.Pending != next.Pending && next.Progress == old.Progress + (old.Pending ? 1 : 0),
            _ => false
        };
    }

    private static Journal Decode(FileImage image, string key, string? prefix)
    {
        Journal? journal;
        try { journal = JsonSerializer.Deserialize<Journal>(image.Bytes, Json); }
        catch (JsonException) { throw new TransactionRefusedException("The transaction journal is invalid; backups have been retained."); }
        if (journal is null || journal.Format != Version || !Guid.TryParseExact(journal.Id, "N", out _)
            || journal.Installation != key || journal.Prefix != prefix || !Enum.IsDefined(journal.Phase)
            || journal.Files is not { Length: > 0 and <= MaxFiles } || journal.Progress < 0 || journal.Progress > journal.Files.Length
            || journal.Pending && journal.Progress == journal.Files.Length
            || journal.Phase is TransactionPhase.Installed or TransactionPhase.Removed && journal.Progress != journal.Files.Length)
            throw new TransactionRefusedException("The journal is invalid or describes a different scope.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long length = 0;
        foreach (var file in journal.Files)
        {
            if (file is null || !ValidName(file.Name) || !names.Add(file.Name) || !ValidImage(file.After)
                || file.Before is not null && !ValidImage(file.Before))
                throw new TransactionRefusedException("A journal entry or backup is invalid; backups have been retained.");
            length += file.After.Bytes.Length + (file.Before?.Bytes.Length ?? 0);
        }
        if (length > MaxImageBytes)
            throw new TransactionRefusedException("The journal exceeds the S03 backup and payload budget.");
        return journal;
    }

    private static bool ValidImage(FileImage? image) => image?.Bytes is { Length: <= MaxFileBytes } bytes
        && image.Mode is >= 0 and <= 0x1ff && FileImage.Hash(bytes) == image.Sha256;

    private static TransactionFile[] SnapshotPlan(IReadOnlyList<TransactionFile> files)
    {
        if (files.Count is < 1 or > MaxFiles)
            throw new TransactionRefusedException($"A plan must contain 1 to {MaxFiles} files.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long length = 0;
        var copy = new List<TransactionFile>();
        foreach (var file in files)
        {
            if (!ValidName(file.Name) || !names.Add(file.Name) || file.Payload.Length > MaxFileBytes
                || file.ExpectedSha256 is { } hash && (hash.Length != 64 || !hash.All(Uri.IsHexDigit)))
                throw new TransactionRefusedException("Invalid file name, collision, file size or SHA-256 in the plan.");
            length += file.Payload.Length;
            if (length > MaxImageBytes)
                throw new TransactionRefusedException("The plan exceeds the S03 payload budget.");
            copy.Add(new(file.Name, file.Payload.ToArray(), file.ExpectedSha256?.ToLowerInvariant()));
        }
        return copy.OrderBy(file => file.Name, StringComparer.Ordinal).ToArray();
    }

    private static bool ValidName(string? name) => name is not null && ModPlanRules.IsSimpleFileName(name)
        && Encoding.UTF8.GetByteCount(name) <= 200 && name.IndexOfAny(['*', '?', '"', '<', '>', '|']) < 0
        && !name.EndsWith(' ') && !name.EndsWith('.') && !name.StartsWith(StagePrefix, StringComparison.OrdinalIgnoreCase);

    private static bool SamePlan(Entry[] entries, TransactionFile[] requested) => entries.Length == requested.Length
        && entries.Zip(requested).All(pair => pair.First.Name == pair.Second.Name
            && pair.First.Before?.Sha256 == pair.Second.ExpectedSha256
            && pair.First.After.Sha256 == FileImage.Hash(pair.Second.Payload));

    private static TransactionInventory ToInventory(Journal journal) => new(journal.Id, journal.Phase, journal.Progress,
        journal.Pending, journal.Files.Select(file => new TransactionOwnership(file.Name, file.Before?.Sha256, file.After.Sha256)).ToArray());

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
