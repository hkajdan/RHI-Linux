using System.Security.Cryptography;
using RHI.Linux.Profiles;
using RHI.Linux.Transactions;

namespace RHI.Linux.Tests;

// Fault injection entry point of the test assembly only.
internal static class TransactionFixtureProcess
{
    internal static TransactionScope Scope(string fixture) =>
        new(Path.Combine(fixture, "Game"), Path.Combine(fixture, "Prefix"));
    internal static string StateHome(string fixture) => Path.Combine(fixture, "xdg state");
    internal static string State(string fixture) => Path.Combine(StateHome(fixture), "rhi", "transactions-v1");
    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    internal static readonly byte[] Original = [0x00, 0x7f, 0x80, 0xff];
    internal static readonly byte[] Payload = Enumerable.Repeat((byte)0xab, 128 * 1024).ToArray();
    internal static FileTransactionPlan Plan(string fixture) =>
        new(Scope(fixture), [new("original.dll", Payload, Hash(Original)), new("proxy.dll", [1, 2, 3])]);
    internal static PreparedTransactionFile[] VulkanFiles() =>
        new[] { (WineVulkanRegistration.ManifestName, new byte[] { 1, 2, 3 }), ("vulkan-1.dll", new byte[] { 4, 5, 6 }) }
            .Select(file => new PreparedTransactionFile(file.Item1, file.Item2.Length, Hash(file.Item2),
                () => new MemoryStream(file.Item2, writable: false))).ToArray();

    internal static byte[] LargePayload()
    {
        var bytes = new byte[12 * 1024 * 1024];
        Array.Fill(bytes, (byte)0xab);
        return bytes;
    }

    public static int Main(string[] args)
    {
        if (args is not ["transaction-fixture", var supplied, var command, var pause]
            || command is not ("apply" or "apply-large" or "apply-vulkan" or "apply-vulkan-pinned" or "resume" or "remove")
            || !OperatingSystem.IsLinux())
            return 2;
        var fixture = Path.TrimEndingDirectorySeparator(Path.GetFullPath(supplied));
        if (Path.GetDirectoryName(fixture) != Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
            || !Path.GetFileName(fixture).StartsWith("rhi-tx-", StringComparison.Ordinal)
            || !File.Exists(Path.Combine(fixture, ".transaction-test-fixture"))
            || Environment.GetEnvironmentVariable("XDG_STATE_HOME") != StateHome(fixture))
            return 2;

        try
        {
            var store = new FileTransactionStore(null, (step, _) =>
            {
                if (step.ToString() == pause)
                {
                    File.WriteAllText(Path.Combine(fixture, "pause-" + pause), Environment.ProcessId.ToString());
                    Thread.Sleep(Timeout.Infinite);
                }
            });
            var result = command switch
            {
                "apply" => store.Apply(Plan(fixture)),
                "apply-large" => store.Apply(new(Scope(fixture), [new("original.dll", LargePayload(), Hash(Original))])),
                "apply-vulkan" => store.ApplyPrepared(Scope(fixture), VulkanFiles(), registerWineVulkanLayer: true),
                "apply-vulkan-pinned" => Rdr2VulkanAssets.ApplyVerified(store, Scope(fixture),
                    Path.Combine(fixture, "reshade.zip"), Path.Combine(fixture, "loader.zip"), Path.Combine(fixture, "addon.bin")),
                "resume" => store.Resume(Scope(fixture)),
                _ => store.Remove(Scope(fixture))
            };
            Console.WriteLine(result.Inventory.Phase);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
