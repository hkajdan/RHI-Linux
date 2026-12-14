using System.Diagnostics;
using System.Text;

namespace RHI.Linux.Profiles;

internal static class SevenZipMember
{
    internal static async Task<byte[]> ExtractAsync(byte[] installer, DllPin member, CancellationToken cancellation)
    {
        if (member.FileName is not ("ReShade32.dll" or "ReShade64.dll"))
            throw new InvalidDataException("Only a pinned ReShade DLL can be extracted.");
        var extracted = await ExtractRootMembersAsync(installer, [(member.FileName, member.Size)], cancellation);
        return extracted[member.FileName];
    }

    // Only use with archives whose bytes were already verified by the caller.
    internal static async Task<IReadOnlyDictionary<string, byte[]>> ExtractRootMembersAsync(byte[] archive,
        IReadOnlyList<(string Name, int Size)> members, CancellationToken cancellation)
    {
        if (members.Any(member => member.Size <= 0 || member.Name.Length == 0 || member.Name is "." or ".."
            || member.Name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))))
            throw new InvalidDataException("Invalid pinned 7-Zip member name or size.");

        var temp = Directory.CreateTempSubdirectory("rhi-7zip-");
        try
        {
            string path = Path.Combine(temp.FullName, "archive.bin");
            await File.WriteAllBytesAsync(path, archive, cancellation);
            var tool = Find7Zip();
            var listing = Encoding.UTF8.GetString(await Run(tool, ["l", "-slt", "-ba", "-sccUTF-8", "--", path],
                64 * 1024, cancellation));
            var paths = listing.Split('\n').Select(line => line.TrimEnd('\r'))
                .Where(line => line.StartsWith("Path = ", StringComparison.Ordinal))
                .Select(line => line["Path = ".Length..]).ToArray();
            foreach (var member in members)
            {
                var matches = paths.Where(name => Path.GetFileName(name.Replace('\\', '/'))
                    .Equals(member.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if (matches.Length != 1 || matches[0] != member.Name)
                    throw new InvalidDataException($"'{member.Name}' must be unique and at the archive root.");
            }

            var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var member in members)
            {
                var bytes = await Run(tool, ["e", "-so", "-spd", "-ssc", "-r-", "--", path, member.Name],
                    member.Size, cancellation);
                if (bytes.Length != member.Size)
                    throw new InvalidDataException($"Unexpected expanded size for '{member.Name}'.");
                result.Add(member.Name, bytes);
            }
            return result;
        }
        finally { temp.Delete(recursive: true); }
    }

    private static string Find7Zip()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var name in new[] { "7zz", "7z" })
            foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                if (Path.IsPathFullyQualified(directory) && File.Exists(Path.Combine(directory, name)))
                    return Path.Combine(directory, name);
        throw new FileNotFoundException("Linux 7-Zip (7zz or 7z) is required to read the pinned archive.");
    }

    private static async Task<byte[]> Run(string file, string[] arguments, int limit, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Could not start 7-Zip.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var stdout = ReadBounded(process.StandardOutput.BaseStream, limit, timeout.Token);
            var stderr = ReadBounded(process.StandardError.BaseStream, 8192, timeout.Token);
            var output = await stdout;
            var error = await stderr;
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
                throw new InvalidDataException($"7-Zip failed with exit code {process.ExitCode}: {Encoding.UTF8.GetString(error).Trim()}");
            return output;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }

    private static async Task<byte[]> ReadBounded(Stream stream, int limit, CancellationToken cancellation)
    {
        using var result = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellation)) != 0)
        {
            if (result.Length + read > limit)
                throw new InvalidDataException("7-Zip output exceeds the pinned limit.");
            result.Write(buffer.AsSpan(0, read));
        }
        return result.ToArray();
    }
}
