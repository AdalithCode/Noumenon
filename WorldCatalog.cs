using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace Noumenon;

internal static class WorldCatalog
{
    // The World sheet can report one datacenter for an entire region.
    // Fallback assignments from https://na.finalfantasyxiv.com/lodestone/worldstatus/
    private static readonly (string Name, string[] Worlds)[] Fallback =
    [
        ("Aether", ["Adamantoise", "Cactuar", "Faerie", "Gilgamesh", "Jenova", "Midgardsormr", "Sargatanas", "Siren"]),
        ("Primal", ["Behemoth", "Excalibur", "Exodus", "Famfrit", "Hyperion", "Lamia", "Leviathan", "Ultros"]),
        ("Dynamis", ["Cuchulainn", "Golem", "Halicarnassus", "Kraken", "Maduin", "Marilith", "Rafflesia", "Seraph"]),
        ("Crystal", ["Balmung", "Brynhildr", "Coeurl", "Diabolos", "Goblin", "Malboro", "Mateus", "Zalera"]),
        ("Chaos", ["Cerberus", "Louisoix", "Moogle", "Omega", "Phantom", "Ragnarok", "Sagittarius", "Spriggan"]),
        ("Light", ["Alpha", "Lich", "Odin", "Phoenix", "Raiden", "Shiva", "Twintania", "Zodiark"]),
        ("Materia", ["Bismarck", "Ravana", "Sephirot", "Sophia", "Zurvan"]),
        ("Elemental", ["Aegis", "Atomos", "Carbuncle", "Garuda", "Gungnir", "Kujata", "Tonberry", "Typhon"]),
        ("Gaia", ["Alexander", "Bahamut", "Durandal", "Fenrir", "Ifrit", "Ridill", "Tiamat", "Ultima"]),
        ("Mana", ["Anima", "Asura", "Chocobo", "Hades", "Ixion", "Masamune", "Pandaemonium", "Titan"]),
        ("Meteor", ["Belias", "Mandragora", "Ramuh", "Shinryu", "Unicorn", "Valefor", "Yojimbo", "Zeromus"])
    ];

    internal static Dictionary<string, string> KnownWorlds() => Fallback
        .SelectMany(group => group.Worlds.Select(world => (world, group.Name)))
        .ToDictionary(entry => entry.world, entry => entry.Name, StringComparer.OrdinalIgnoreCase);

    internal static unsafe bool TryLoad(Dalamud.Plugin.Services.IDataManager data, Dictionary<string, string> worlds)
    {
        var helper = WorldHelper.Instance();
        if (helper == null || !helper->IsLoaded) return false;

        var centers = data.GetExcelSheet<WorldDCGroupType>();
        var live = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in data.GetExcelSheet<World>())
        {
            if (!row.IsPublic || row.RowId > ushort.MaxValue ||
                !helper->AllWorlds.TryGetValue((ushort)row.RowId, out var world, copyCtor: false) ||
                world.DataCenter == 0 || !centers.TryGetRow(world.DataCenter, out var center))
                continue;

            var name = row.Name.ExtractText();
            var dc = center.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(dc) &&
                !dc.Contains("Beta", StringComparison.OrdinalIgnoreCase))
                live[name] = dc;
        }
        if (live.Count == 0) return false;
        Merge(worlds, live);
        return true;
    }

    internal static void Merge(Dictionary<string, string> worlds, Dictionary<string, string> live)
    {
        foreach (var group in live.GroupBy(pair => pair.Value))
        {
            // Reject regional placeholders without discarding other valid datacenters.
            if (group.Where(pair => worlds.ContainsKey(pair.Key)).Select(pair => worlds[pair.Key]).Distinct().Skip(1).Any())
                continue;
            foreach (var pair in group)
                worlds[pair.Key] = group.Key;
        }
    }
}
