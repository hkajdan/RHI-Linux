namespace RHI.Linux;

// The text KeyValues subset used by libraryfolders.vdf and appmanifest_*.acf.
internal sealed class SteamKeyValues(string source)
{
    internal sealed record Entry(string Key, string? Value, IReadOnlyList<Entry>? Children)
    {
        public Entry? Find(string key)
        {
            Entry? result = null;
            foreach (var child in Children ?? [])
            {
                if (!child.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (result is not null)
                    throw new FormatException($"Duplicate KeyValues key: {key}.");
                result = child;
            }
            return result;
        }
    }

    private int position;

    public static Entry Read(string source, string rootKey)
    {
        var reader = new SteamKeyValues(source);
        var key = reader.ReadToken();
        if (!key.Equals(rootKey, StringComparison.OrdinalIgnoreCase) || !reader.Take('{'))
            throw new FormatException($"Expected KeyValues object: {rootKey}.");

        var root = new Entry(key, null, reader.ReadEntries(0));
        reader.SkipTrivia();
        if (reader.position != source.Length)
            throw new FormatException("Unexpected data after KeyValues object.");
        return root;
    }

    private List<Entry> ReadEntries(int depth)
    {
        if (depth >= 64)
            throw new FormatException("KeyValues nesting limit exceeded.");

        var entries = new List<Entry>();
        while (!Take('}'))
        {
            var key = ReadToken();
            entries.Add(Take('{')
                ? new(key, null, ReadEntries(depth + 1))
                : new(key, ReadToken(), null));
        }
        return entries;
    }

    private string ReadToken()
    {
        SkipTrivia();
        if (position == source.Length || source[position] is '{' or '}')
            throw new FormatException("Expected KeyValues token.");

        if (source[position] != '"')
        {
            int start = position++;
            while (position < source.Length && !char.IsWhiteSpace(source[position])
                && source[position] is not ('{' or '}' or '"'))
                position++;
            return source[start..position];
        }

        position++;
        var token = new System.Text.StringBuilder();
        while (position < source.Length)
        {
            char next = source[position++];
            if (next == '"')
                return token.ToString();
            if (next == '\\' && position < source.Length && source[position] is '\\' or '"')
                next = source[position++];
            token.Append(next);
        }
        throw new FormatException("Unterminated KeyValues string.");
    }

    private bool Take(char expected)
    {
        SkipTrivia();
        if (position == source.Length || source[position] != expected)
            return false;
        position++;
        return true;
    }

    private void SkipTrivia()
    {
        while (position < source.Length)
        {
            if (char.IsWhiteSpace(source[position]))
                position++;
            else if (source.AsSpan(position).StartsWith("//", StringComparison.Ordinal))
            {
                while (position < source.Length && source[position] is not ('\n' or '\r'))
                    position++;
            }
            else
                break;
        }
    }
}
