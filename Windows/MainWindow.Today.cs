using Noumenon.DutyTracking;
using Noumenon.PvP;

namespace Noumenon;

public partial class MainWindow
{
    private IEnumerable<int> BuildTodayRecap(
        List<DutyRecord> today, string? localName, DateTime now, List<(string Label, MilestoneResult Value)> rows)
    {
        var directory = config.History.Players;
        var playersMet = new HashSet<int>();
        foreach (var record in today)
            foreach (var player in record.Party)
                if (Counts(record, player)) playersMet.Add(directory.Resolve(config, player));
        var newPlayers = new HashSet<int>(playersMet);
        var scanned = 0;
        foreach (var record in config.History.Records)
        {
            if (newPlayers.Count == 0) break;
            if (++scanned % 128 == 0) yield return 0;
            if (record.Timestamp >= now.Date) continue;
            foreach (var player in record.Party)
            {
                var id = directory.Resolve(config, player);
                if (newPlayers.Contains(id) && Counts(record, player)) newPlayers.Remove(id);
            }
        }
        bool Counts(DutyRecord record, PartyMemberSnapshot player) =>
            !string.IsNullOrWhiteSpace(player.Name) && !string.IsNullOrWhiteSpace(player.World) && !IsRecordingPlayer(record, player, localName);

        var deaths = today.Select(record =>
        {
            var player = record.Party.FirstOrDefault(player => IsRecordingPlayer(record, player, localName));
            return player == null ? (int?)null : EffectiveDeaths(record, player);
        }).ToList();
        var knownDeaths = deaths.Count(count => count.HasValue);
        var deathTotal = TotalKnownDeaths(deaths)?.ToString() ?? "Unknown";
        rows.AddRange([
            ("Duties completed", today.Count(record => record.Completed).ToString()),
            ("Incomplete duties", today.Count(record => !record.Completed).ToString()),
            ("Time in duties", FormatMilestoneDuration(TimeSpan.FromTicks(today.Sum(record => record.TimeInDuty.Ticks)))),
            ("Players met", playersMet.Count.ToString()),
            ("New players", newPlayers.Count.ToString()),
            ("Met before", (playersMet.Count - newPlayers.Count).ToString()),
            ("Your deaths", today.Count == 0 ? "0" : knownDeaths == today.Count
                ? deathTotal : $"{deathTotal} ({knownDeaths}/{today.Count} duties known)")
        ]);

        var pvp = today.Where(record => record.Completed && record.DutyType == "PvP").ToList();
        if (pvp.Count == 0) yield break;

        var results = pvp.Where(HasRecordedPvpResult).ToList();
        var wins = results.Count(record => record.PvPPlacement == 1);
        rows.Add(("Results recorded (PvP)", $"{results.Count}/{pvp.Count} completed matches"));
        rows.Add(("Wins (PvP)", results.Count == 0 ? "Unknown" : wins.ToString()));
        rows.Add(("Losses (PvP)", results.Count == 0 ? "Unknown" : (results.Count - wins).ToString()));
        rows.Add(("Win rate (PvP)", results.Count == 0 ? "Unknown" : $"{100d * wins / results.Count:F1}%"));

        var frontline = pvp.Where(record => DutyClassification.Mode(record) == PvpMode.Frontline).ToList();
        if (frontline.Count > 0)
        {
            var placements = frontline.Where(HasRecordedPvpResult).ToList();
            rows.Add(("Frontline results recorded (PvP)", $"{placements.Count}/{frontline.Count} completed matches"));
            rows.Add(("1st (Frontline)", placements.Count == 0 ? "Unknown" : placements.Count(record => record.PvPPlacement == 1).ToString()));
            rows.Add(("2nd (Frontline)", placements.Count == 0 ? "Unknown" : placements.Count(record => record.PvPPlacement == 2).ToString()));
            rows.Add(("3rd (Frontline)", placements.Count == 0 ? "Unknown" : placements.Count(record => record.PvPPlacement == 3).ToString()));
        }
    }
}
