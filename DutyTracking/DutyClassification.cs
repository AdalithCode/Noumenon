using Noumenon.PvP;

namespace Noumenon.DutyTracking;

internal static class DutyClassification
{
    internal static readonly (uint Id, string Name)[] SupportedTypes =
    {
        (2, "Dungeons"),
        (3, "Guildhests"),
        (4, "Trials"),
        (5, "Raids"),
        (6, "PvP"),
        (21, "Deep Dungeons"),
        (28, "Ultimate Raids"),
        (30, "V&C Dungeon"),
        (37, "Chaotic Alliance Raid")
    };

    private static readonly HashSet<string> FrontlineMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "The Borderland Ruins (Secure)", "Seal Rock (Seize)", "The Fields of Glory (Shatter)",
        "Onsal Hakair (Danshig Naadam)", "Worqor Chirteh (Triumph)"
    };
    private static readonly HashSet<string> RivalWingsMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Astragalos", "Hidden Gorge"
    };
    internal static string NormalizeType(string dutyType) =>
        string.Equals(dutyType, "V&C Dungeon Finder", StringComparison.OrdinalIgnoreCase) ? "V&C Dungeon" : dutyType;
    internal static string DutyType(DutyRecord record) =>
        NamedType(record.DutyName) ?? NormalizeType(record.DutyType);

    internal static string? NamedType(string name)
    {
        if (name.Contains("(Unreal)", StringComparison.OrdinalIgnoreCase)) return "Unreal Trials";
        if (name.Contains("(Ultimate)", StringComparison.OrdinalIgnoreCase)) return "Ultimate Raids";
        return null;
    }

    internal static string DisplayType(DutyRecord record) => record.DutyType == "PvP" ? Mode(record) switch
    {
        PvpMode.Frontline => "PvP (Frontlines)",
        PvpMode.CrystallineConflict => "PvP (Crystalline Conflict)",
        PvpMode.RivalWings => "PvP (Rival Wings)",
        _ => "PvP"
    } : DutyType(record);
    internal static PvpMode Mode(DutyRecord record)
    {
        if (record.DutyType != "PvP")
            return PvpMode.Unknown;
        var name = record.DutyName.Trim();
        if (FrontlineMaps.Contains(name))
            return PvpMode.Frontline;
        if (RivalWingsMaps.Contains(name))
            return PvpMode.RivalWings;
        if (record.PvPMode != PvpMode.Unknown)
            return record.PvPMode;
        return name.Length > 0 ? PvpMode.CrystallineConflict : PvpMode.Unknown;
    }
}
