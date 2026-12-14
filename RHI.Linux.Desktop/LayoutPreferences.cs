namespace RHI.Linux.Desktop;

internal enum MainLayout { Classic, Tabs, Spotlight }

internal static class LayoutPreferences
{
    internal static MainLayout Read()
    {
        try
        {
            return File.ReadAllText(SettingsPath()).Trim() switch
            {
                "Classic" => MainLayout.Classic,
                "Spotlight" => MainLayout.Spotlight,
                _ => MainLayout.Tabs
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return MainLayout.Tabs;
        }
    }

    internal static void Save(MainLayout layout)
    {
        var path = SettingsPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
                writer.WriteLine(layout);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static string SettingsPath()
    {
        string? config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config) || !Path.IsPathFullyQualified(config))
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Path.IsPathFullyQualified(home))
                throw new IOException("Cannot locate an absolute user configuration directory.");
            config = Path.Combine(home, ".config");
        }
        return Path.Combine(config, "rhi", "desktop-layout");
    }
}
