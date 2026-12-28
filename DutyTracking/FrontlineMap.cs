namespace Noumenon.DutyTracking;

internal sealed record FrontlineMap(uint Id, string Name, FrontlineBase[] Bases)
{
    // Rounded X/Z centers from each territory's planmap PC ranges. Exclude Secure's inner pads.
    internal static readonly FrontlineMap[] All =
    [
        new(127, "The Borderland Ruins (Secure)", [new("North", 0, -294), new("Southwest", -259, 148), new("Southeast", 252, 146)]),
        new(130, "Seal Rock (Seize)", [new("North", 49, -249), new("West", -305, 120), new("Southeast", 175, 240)]),
        new(180, "The Fields of Glory (Shatter)", [new("Northwest", -233, -129), new("Northeast", 223, -133), new("South", 0, 261)]),
        new(701, "Onsal Hakair (Danshig Naadam)", [new("West", -260, -70), new("Northeast", 191, -191), new("South", 70, 261)]),
        new(1080, "Worqor Chirteh (Triumph)", [new("Northwest", -250, -145), new("Northeast", 250, -145), new("South", 0, 286)])
    ];

    internal static FrontlineMap? Find(DutyRecord run)
    {
        if (run.DutyType != "PvP") return null;
        if (run.ContentFinderConditionId is > 0)
            foreach (var map in All)
                if (map.Id == run.ContentFinderConditionId) return map;
        var name = run.DutyName.Trim();
        foreach (var map in All)
            if (string.Equals(map.Name, name, StringComparison.OrdinalIgnoreCase)) return map;
        return null;
    }

    internal string? StartingSide(DutyRecord run)
    {
        if (run.Spawn is not { } point)
            return Id == 1080 ? run.WorqorSpawn() : null;

        double closest = 50 * 50;
        string? side = null;
        foreach (var spot in Bases)
        {
            var dx = (double)point.X - spot.X;
            var dz = (double)point.Z - spot.Z;
            var distance = dx * dx + dz * dz;
            if (distance > closest) continue;
            closest = distance;
            side = spot.Name;
        }
        return side;
    }
}

internal readonly record struct FrontlineBase(string Name, int X, int Z);
