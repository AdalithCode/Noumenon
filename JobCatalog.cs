namespace Noumenon;

internal static class JobCatalog
{
    // These numbers are PvP Tracker job IDs, independent of the order in our menus.
    private static readonly (string Role, (string Job, int? PvpId)[] Members)[] Groups =
    [
        ("Tank", [("PLD", 0), ("WAR", 1), ("DRK", 2), ("GNB", 3), ("GLA", null), ("MRD", null)]),
        ("Healer", [("WHM", 4), ("SCH", 5), ("AST", 6), ("SGE", 7), ("CNJ", null)]),
        ("Melee", [("MNK", 8), ("DRG", 9), ("NIN", 10), ("SAM", 11), ("RPR", 12), ("VPR", 13),
            ("PGL", null), ("LNC", null), ("ROG", null)]),
        ("Ranged", [("BRD", 14), ("MCH", 15), ("DNC", 16), ("ARC", null)]),
        ("Caster", [("BLM", 17), ("SMN", 18), ("RDM", 19), ("PCT", 20), ("BLU", null), ("THM", null), ("ACN", null)])
    ];

    internal static readonly (string Name, string[] Options)[] Roles = Groups
        .Select(group => (group.Role, group.Members.Select(member => member.Job).ToArray())).ToArray();

    private static readonly Dictionary<string, int> RoleRanks = Groups
        .SelectMany((group, rank) => group.Members.Select(member => (member.Job, rank)))
        .ToDictionary(entry => entry.Job, entry => entry.rank, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<long, string> PvpJobs = Groups.SelectMany(group => group.Members)
        .Where(member => member.PvpId.HasValue).ToDictionary(member => (long)member.PvpId!.Value, member => member.Job);

    internal static int RoleOrder(string job) =>
        job != null && RoleRanks.TryGetValue(job, out var rank) ? rank : Groups.Length;

    internal static string PvpJob(long id) => PvpJobs.GetValueOrDefault(id, "Unknown");

    internal static string PvpJob(string name) =>
        PvpJobs.Values.FirstOrDefault(job => job.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? "Unknown";
}