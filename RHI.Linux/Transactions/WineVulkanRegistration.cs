using System.Globalization;
using System.Text;

namespace RHI.Linux.Transactions;

// A deliberately narrow adapter for Wine's on-disk, offline HKLM system hive.
// It owns one DWORD, never the hive. In particular Wine may change other values between runs.
internal sealed record WineVulkanRegistration(string ValueName, bool CreatedSection)
{
    internal const string ManifestName = "RHI-ReShade64.json";
    internal const string Hive = "system.reg";
    internal const int MaxHiveBytes = 32 * 1024 * 1024;
    private const string Key = @"Software\Khronos\Vulkan\ImplicitLayers";
    private const string Header = @"[Software\\Khronos\\Vulkan\\ImplicitLayers]";
    private const string Enabled = "dword:00000000";

    internal static string NameFor(string gameDirectory)
    {
        var name = "Z:" + Path.Combine(gameDirectory, ManifestName).Replace('/', '\\');
        if (!IsValidName(name))
            throw new TransactionRefusedException("The installation path cannot be represented unambiguously on Wine's Z: drive.");
        return name;
    }

    internal static bool IsValidName(string? name) => name is { Length: > 4 and <= 240 }
        && name.StartsWith(@"Z:\", StringComparison.Ordinal) && name.EndsWith("\\" + ManifestName, StringComparison.Ordinal)
        && name[3..].Split('\\').All(segment => segment.Length > 0 && segment[^1] is not (' ' or '.')
            && segment.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')' or '+'));

    internal static FileImage ReadHive(LinuxTransactionDirectory prefix) =>
        prefix.Read(Hive, MaxHiveBytes, gameTarget: true)
        ?? throw new TransactionRefusedException("The initialized Wine prefix has no system.reg hive.");

    internal sealed record Snapshot(string[] Lines, int Section, int Value)
    {
        internal bool IsRegistered => Value >= 0;
    }

    internal static Snapshot Inspect(FileImage image, string valueName)
    {
        // Latin1 is a byte-for-byte mapping. Only ASCII is emitted; other values are never re-encoded as UTF-8.
        const int maxLines = 300_000;
        string[] lines = Encoding.Latin1.GetString(image.Bytes).Split('\n', maxLines + 1);
        if (lines.Length > maxLines || lines is not ["WINE REGISTRY Version 2", .., ""]
            || lines.Any(line => line.Contains('\0') || line.Contains('\r'))
            || !lines.TakeWhile(line => !line.AsSpan().TrimStart().StartsWith("[", StringComparison.Ordinal))
                .Where(line => line.StartsWith("#arch=", StringComparison.Ordinal)).SequenceEqual(["#arch=win64"]))
            throw new TransactionRefusedException("Unsupported Wine system.reg format (expected a complete LF win64 version 2 hive).");
        int section = -1, value = -1;
        bool inSection = false, inContinuation = false;
        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i].AsSpan().TrimStart();
            if (inContinuation)
            {
                // Wine writes hex continuations indented. A section/value is not a continuation.
                if (line.Length == lines[i].Length || line.IsEmpty || !char.IsAsciiHexDigit(line[0]))
                    throw new TransactionRefusedException("Ambiguous continuation in Wine system.reg.");
                inContinuation = line.EndsWith("\\", StringComparison.Ordinal);
                continue;
            }
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                var key = DecodeToken(line[1..], ']', out int end);
                inSection = key.Equals(Key, StringComparison.OrdinalIgnoreCase);
                if (!inSection)
                    continue;
                if (section >= 0 || !ValidSectionSuffix(line[(end + 1)..]))
                    throw new TransactionRefusedException("The Wine Vulkan registry key is duplicated or malformed.");
                section = i;
                continue;
            }
            if (line.IsEmpty || line[0] is '#' or ';')
                continue;
            inContinuation = line.EndsWith("\\", StringComparison.Ordinal);
            if (!inSection)
                continue;
            if (line[0] == '@')
                continue;
            if (line[0] != '"')
                throw new TransactionRefusedException("An unexpected entry exists in the Wine Vulkan registry key.");
            string name = DecodeToken(line[1..], '"', out int valueOffset);
            var assignment = line[(valueOffset + 1)..].TrimStart();
            if (assignment.IsEmpty || assignment[0] != '=')
                throw new TransactionRefusedException("Malformed Wine Vulkan registry value.");
            if (!name.Equals(valueName, StringComparison.OrdinalIgnoreCase))
            {
                if (name.EndsWith("\\" + ManifestName, StringComparison.OrdinalIgnoreCase))
                    throw new TransactionRefusedException("Another RHI Vulkan registration already uses this prefix.");
                continue;
            }
            if (value >= 0 || !assignment[1..].Trim().Equals(Enabled, StringComparison.OrdinalIgnoreCase))
                throw new TransactionRefusedException("The Wine Vulkan registration was changed or is ambiguous; no value was overwritten.");
            value = i;
        }
        if (inContinuation)
            throw new TransactionRefusedException("Truncated Wine system.reg.");
        return new(lines, section, value);
    }

    private static bool ValidSectionSuffix(ReadOnlySpan<char> suffix)
    {
        suffix = suffix.Trim();
        return suffix.IsEmpty || ulong.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    private static string DecodeToken(ReadOnlySpan<char> token, char delimiter, out int end)
    {
        var value = new StringBuilder();
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (c == delimiter)
            {
                end = i + 1; // index of delimiter in the original line, including the opening character
                return value.ToString();
            }
            if (c == '\\' && ++i < token.Length)
            {
                c = token[i];
                if (c == 'x')
                {
                    if (i + 4 >= token.Length || !ushort.TryParse(token.Slice(i + 1, 4), NumberStyles.AllowHexSpecifier,
                            CultureInfo.InvariantCulture, out var hex))
                        break;
                    c = (char)hex;
                    i += 4;
                }
                else
                {
                    switch (c)
                    {
                        case 'a': c = '\a'; break;
                        case 'b': c = '\b'; break;
                        case 'e': c = '\u001b'; break;
                        case 'f': c = '\f'; break;
                        case 'n': c = '\n'; break;
                        case 'r': c = '\r'; break;
                        case 't': c = '\t'; break;
                        case 'v': c = '\v'; break;
                        case '\\': case '"': case '[': case ']': break;
                        default: throw new TransactionRefusedException("Unsupported escape in a Wine registry name.");
                    }
                }
            }
            if (c == '\0')
                throw new TransactionRefusedException("A Wine registry name contains an encoded NUL.");
            value.Append(c);
        }
        throw new TransactionRefusedException("Unterminated name in Wine system.reg.");
    }

    internal FileImage Change(FileImage current, Snapshot before, bool register)
    {
        if (before.IsRegistered == register)
            throw new TransactionRefusedException("Unexpected Wine Vulkan registration state.");
        var lines = before.Lines.ToList();
        if (register)
        {
            if ((before.Section < 0) != CreatedSection)
                throw new TransactionRefusedException("The Wine Vulkan registry key changed before registration.");
            string value = $"\"{ValueName.Replace(@"\", @"\\", StringComparison.Ordinal)}\"={Enabled}";
            int position = before.Section + 1;
            if (before.Section < 0)
            {
                position = lines.Count - 1;
                lines.Insert(position++, Header);
            }
            else if (position < lines.Count && lines[position].StartsWith("#time=", StringComparison.Ordinal))
                position++;
            lines.Insert(position, value);
        }
        else
        {
            lines.RemoveAt(before.Value);
            // Return byte-for-byte to the original when we created a section which Wine never touched.
            if (CreatedSection && before.Value == before.Section + 1 && lines[before.Section] == Header
                && (before.Section + 1 == lines.Count - 1 || lines[before.Section + 1].StartsWith('[')))
                lines.RemoveAt(before.Section);
        }
        var changed = Encoding.Latin1.GetBytes(string.Join('\n', lines));
        if (changed.Length > MaxHiveBytes)
            throw new TransactionRefusedException("The edited Wine system.reg exceeds the size limit.");
        return FileImage.Create(changed, current.Mode);
    }
}
