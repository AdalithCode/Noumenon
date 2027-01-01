namespace Noumenon.DutyTracking;

internal static class PlayerIdentityLinks
{
    internal static (string Name, string World) Resolve(Configuration config, string name, string world)
    {
        var original = (Name: name, World: world);
        var aliases = config.PlayerTrackAliases;
        if (aliases.Count == 0) return original;

        // Most encounters have no alias. Look up the composite key without allocating on misses.
        string? key;
        if (aliases.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup))
        {
            Span<char> buffer = stackalloc char[128];
            if (buffer.TryWrite($"{name}@{world}", out var length))
            {
                if (!lookup.TryGetValue(buffer[..length], out key, out _)) return original;
            }
            else key = PlayerTrackLinkImport.Key(name, world);
        }
        else key = PlayerTrackLinkImport.Key(name, world);

        HashSet<string>? visited = null;
        while (aliases.TryGetValue(key, out var next))
        {
            visited ??= new HashSet<string>(StringComparer.Ordinal);
            if (!visited.Add(key) || string.IsNullOrWhiteSpace(next))
                return original;
            key = next;
        }

        if (visited == null) return original;
        var separator = key.LastIndexOf('@');
        if (separator <= 0 || separator == key.Length - 1)
            return original;
        return (key[..separator], key[(separator + 1)..]);
    }
}

