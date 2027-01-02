namespace Noumenon.DutyTracking;

// Gives each player a small number, so views can count with arrays instead of hashing names for every encounter.
// UI thread only. Kept in memory and never saved.
internal sealed class PlayerDirectory
{
    private readonly Dictionary<(string Name, string World), int> ids = new();
    private readonly List<(string Name, string World)> players = [default];
    private int[] linked = [];
    private Dictionary<string, string>? aliases;

    internal int Capacity => players.Count;
    internal (string Name, string World) this[int id] => players[id];

    // Looking up an unfamiliar target should not keep their name for the session.
    internal int Find(Configuration config, string name, string world) =>
        ids.GetValueOrDefault(PlayerIdentityLinks.Resolve(config, name, world));

    private int Add((string Name, string World) player)
    {
        if (ids.TryGetValue(player, out var id)) return id;
        id = players.Count;
        players.Add(player);
        ids.Add(player, id);
        return id;
    }

    // The player exactly as recorded, before any Player Track links.
    internal int Recorded(string name, string world) => Add((name, world));
    internal int Recorded(PartyMemberSnapshot player)
    {
        if (player.DirectoryId == 0 || player.DirectoryId >= players.Count ||
            players[player.DirectoryId] != (player.Name, player.World)) player.DirectoryId = Add((player.Name, player.World));
        return player.DirectoryId;
    }

    internal int Resolve(Configuration config, PartyMemberSnapshot player) => Linked(config, Recorded(player));

    internal int Resolve(Configuration config, string name, string world) => Linked(config, Add((name, world)));

    // Player Track links are followed once per player, not once per encounter.
    private int Linked(Configuration config, int id)
    {
        if (!ReferenceEquals(aliases, config.PlayerTrackAliases))
        {
            aliases = config.PlayerTrackAliases;
            Array.Clear(linked);
        }
        if (id >= linked.Length) Array.Resize(ref linked, Math.Max(players.Count, linked.Length * 2));
        if (linked[id] is var known and not 0) return known;
        var (name, world) = players[id];
        return linked[id] = Add(PlayerIdentityLinks.Resolve(config, name, world));
    }
}
