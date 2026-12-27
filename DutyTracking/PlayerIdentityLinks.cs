namespace Noumenon.DutyTracking;

internal static class PlayerIdentityLinks
{
    internal static (string Name, string World) Resolve(Configuration config, string name, string world)
    {
        var original = (Name: name, World: world);
        if (config.PlayerTrackAliases.Count == 0) return original;
        var key = PlayerTrackLinkImport.Key(name, world);
        if (!config.PlayerTrackAliases.ContainsKey(key))
            return original;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (config.PlayerTrackAliases.TryGetValue(key, out var next))
        {
            if (!visited.Add(key) || string.IsNullOrWhiteSpace(next))
                return original;
            key = next;
        }

        var separator = key.LastIndexOf('@');
        if (separator <= 0 || separator == key.Length - 1)
            return original;
        return (key[..separator], key[(separator + 1)..]);
    }
}

