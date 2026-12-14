using System.Security;

namespace RenoDXCommander.Services;

public class PeHeaderService : IPeHeaderService
{
    public MachineType DetectArchitecture(string exePath)
    {
        try
        {
            using var stream = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var machine = PeHeaderReader.ReadMachine(stream);
            CrashReporter.Log($"[PeHeaderService] Detected {machine} for '{exePath}'");
            return machine;
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[PeHeaderService] Error reading '{exePath}': {ex.Message}");
            return MachineType.Native;
        }
    }

    /// <summary>
    /// Helper exes RHI itself puts in game folders. They're never the game: counting them made a
    /// folder look like another API (GITC Uplift's DX12 helper turned OpenMW, an OpenGL game,
    /// into "DX12") or picked them as the game exe in small folders.
    /// </summary>
    private static readonly HashSet<string> RhiToolExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "gitc-uplift-helper64.exe",  // GITC Uplift (Neural Rendering)
        "dlss5-feed-host64.exe",     // DLSS5 Feeder's 64-bit host (host64\)
        "renodx-batmanac-dlaa-host64.exe", // Batman: Arkham City RenoDX mod's DLAA / FSR helper (BatmanAcSetup)
    };

    public static bool IsRhiToolExe(string fileName) => RhiToolExes.Contains(Path.GetFileName(fileName));

    /// <summary>
    /// Searches the given directory (non-recursive) for .exe files and returns
    /// the path of the largest one by file size. RHI's own helper exes and uninstallers / crash handlers /
    /// redists don't count: GOG's 32-bit unins000.exe (~3 MB) is bigger than a Unity game's exe (~650 KB),
    /// which flagged 64-bit Unity games such as Ghost Song as 32-bit. Returns null if none found or the
    /// directory is inaccessible.
    /// </summary>
    public string? FindGameExe(string installPath)
    {
        try
        {
            var dir = new DirectoryInfo(installPath);
            if (!dir.Exists)
            {
                CrashReporter.Log($"[PeHeaderService] Install directory does not exist: '{installPath}'");
                return null;
            }

            var exeFiles = dir.GetFiles("*.exe", SearchOption.TopDirectoryOnly)
                .Where(f => !IsRhiToolExe(f.Name) && !CustomGameExeScorer.IsExcludedExeName(f.Name)).ToArray();
            if (exeFiles.Length == 0)
            {
                CrashReporter.Log($"[PeHeaderService] No game .exe files found in '{installPath}'");
                return null;
            }

            var largest = exeFiles[0];
            for (int i = 1; i < exeFiles.Length; i++)
            {
                if (exeFiles[i].Length > largest.Length)
                    largest = exeFiles[i];
            }

            return largest.FullName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            CrashReporter.Log($"[PeHeaderService] Error accessing directory '{installPath}': {ex.Message}");
            return null;
        }
        catch (Exception ex)
        {
            CrashReporter.Log($"[PeHeaderService] Unexpected error scanning '{installPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Convenience: finds the game exe and detects its architecture.
    /// Returns MachineType.Native if no exe is found.
    /// </summary>
    public MachineType DetectGameArchitecture(string installPath)
    {
        string? exePath = FindGameExe(installPath);
        if (exePath is null)
        {
            CrashReporter.Log($"[PeHeaderService] No game executable found in '{installPath}', defaulting to Native");
            return MachineType.Native;
        }

        return DetectArchitecture(exePath);
    }
}
