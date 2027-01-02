using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using Noumenon.PvP;

namespace Noumenon;

public partial class MainWindow
{
    private readonly record struct PvpSampleCounts(int Damage, int Kills, int Assists, int Results, int Healing, int Deaths)
    {
        public int ForColumn(int index) => index switch
        {
            0 => Damage, 1 => Kills, 2 => Assists, 5 => Results, 13 => Healing, 17 => Deaths, _ => 0
        };
    }

    private sealed class PvpStatistics
    {
        public PvpSampleCounts Samples { get; init; }
        public long? Damage { get; init; }
        public double? DamagePerMinute { get; init; }
        public double? DamageTakenPerMinute { get; init; }
        public double? HealingPerMinute { get; init; }
        public double? KillsPerMinute { get; init; }
        public double? AssistsPerMinute { get; init; }
        public double? DeathsPerMinute { get; init; }
        public long? DamageTaken { get; init; }
        public long? HealingDone { get; init; }
        public long? Deaths { get; init; }
        public long? Kills { get; init; }
        public long? Assists { get; init; }
        public double? AverageDamage { get; init; }
        public double? AverageDamageTaken { get; init; }
        public double? AverageHealingDone { get; init; }
        public double? AverageKills { get; init; }
        public double? AverageAssists { get; init; }
        public int KnownResults { get; init; }
        public int Wins { get; init; }
        public int Losses { get; init; }
        public int FrontlineResults { get; init; }
        public int First { get; init; }
        public int Second { get; init; }
        public int Third { get; init; }
        public double? PlayerWinRate { get; init; }
        public double? WinRate => PlayerWinRate ?? Percentage(Wins, KnownResults);
        public double? FirstRate => Percentage(First, FrontlineResults);
        public double? SecondRate => Percentage(Second, FrontlineResults);
        public double? ThirdRate => Percentage(Third, FrontlineResults);
        private static double? Percentage(int count, int total) => total == 0 ? null : 100d * count / total;
    }

    private struct ScoreTotal
    {
        private long total;
        private int count;
        private double timedScore;
        private double minutes;
        public int Samples { get; private set; }
        public readonly long? Total => count > 0 ? total : null;
        public readonly double? Average => count > 0 ? (double)total / count : null;
        public readonly double? Rate => minutes > 0 ? timedScore / minutes : null;

        public void Add(long? score, double duration)
        {
            if (score is not long value) return;
            total = checked(total + value);
            count++;
            if (duration <= 0 || value < 0) return;
            timedScore += value;
            minutes += duration;
            Samples++;
        }
    }

    private readonly record struct MatchScore(double Minutes, PvpMode Mode, int? PvPPlacement,
        long? PvPDamageDealt, long? PvPDamageTaken, long? PvPHealingDone,
        int? PvPKills, int? PvPScoreboardDeaths, int? PvPAssists);

    private static MatchScore? CopyMatchScore(PlayerEncounter entry)
    {
        if (entry.Record.DutyType != "PvP") return null;
        var p = entry.Player;
        return new MatchScore(entry.Record.TimeInDuty.TotalMinutes, DutyClassification.Mode(entry.Record),
            p.PvPPlacement, p.PvPDamageDealt, p.PvPDamageTaken, p.PvPHealingDone,
            p.PvPKills, p.PvPScoreboardDeaths, p.PvPAssists);
    }

    private static PvpStatistics BuildPvpStatistics(IEnumerable<PlayerEncounter> encounters, bool countSamples = false) =>
        SummarizeScores(encounters.Select(CopyMatchScore), countSamples);

    private static PvpStatistics SummarizeScores(IEnumerable<MatchScore?> scores, bool countSamples)
    {
        ScoreTotal damage = default, taken = default, healing = default;
        ScoreTotal kills = default, deaths = default, assists = default;
        int results = 0, wins = 0, frontline = 0, first = 0, second = 0, third = 0;
        foreach (var score in scores)
        {
            if (score is not { } player) continue;
            var minutes = player.Minutes;
            damage.Add(player.PvPDamageDealt, minutes);
            taken.Add(player.PvPDamageTaken, minutes);
            healing.Add(player.PvPHealingDone, minutes);
            kills.Add(player.PvPKills, minutes);
            deaths.Add(player.PvPScoreboardDeaths, minutes);
            assists.Add(player.PvPAssists, minutes);

            var mode = player.Mode;
            if (!PvpMatchResult.IsValidPlacement(mode, player.PvPPlacement)) continue;
            results++;
            if (player.PvPPlacement == 1) wins++;
            if (mode != PvpMode.Frontline) continue;
            frontline++;
            switch (player.PvPPlacement)
            {
                case 1: first++; break;
                case 2: second++; break;
                case 3: third++; break;
            }
        }
        return new PvpStatistics
        {
            Samples = countSamples ? new(damage.Samples, kills.Samples, assists.Samples, results, healing.Samples, deaths.Samples) : default,
            Damage = damage.Total, DamagePerMinute = damage.Rate, AverageDamage = damage.Average,
            DamageTaken = taken.Total, DamageTakenPerMinute = taken.Rate, AverageDamageTaken = taken.Average,
            HealingDone = healing.Total, HealingPerMinute = healing.Rate, AverageHealingDone = healing.Average,
            Kills = kills.Total, KillsPerMinute = kills.Rate, AverageKills = kills.Average,
            Assists = assists.Total, AssistsPerMinute = assists.Rate, AverageAssists = assists.Average,
            Deaths = deaths.Total, DeathsPerMinute = deaths.Rate,
            KnownResults = results, Wins = wins, Losses = results - wins,
            FrontlineResults = frontline, First = first, Second = second, Third = third
        };
    }

    private static double? CombinedPvpRatePerMinute(IEnumerable<PlayerEncounter> encounters, Func<PartyMemberSnapshot, long?> score)
    {
        double total = 0;
        double minutes = 0;
        foreach (var encounter in encounters)
        {
            var value = score(encounter.Player);
            if (!PvpRatePerMinute(encounter.Record, value).HasValue)
                continue;
            total += value!.Value;
            minutes += encounter.Record.TimeInDuty.TotalMinutes;
        }
        return minutes > 0 ? total / minutes : null;
    }

    private static TableColumnOption[] PvpResultColumns() =>
    [
        new("pvpWins", "Wins (PvP)", false), new("pvpLosses", "Losses (PvP)", false),
        new("pvpWinRate", "Win rate (PvP)", false),
        new("pvpFirst", "1st (Frontline)", false), new("pvpFirstRate", "1st % (Frontline)", false),
        new("pvpSecond", "2nd (Frontline)", false), new("pvpSecondRate", "2nd % (Frontline)", false),
        new("pvpThird", "3rd (Frontline)", false), new("pvpThirdRate", "3rd % (Frontline)", false)
    ];

    private static TableColumnOption[] PvpStatisticColumns(bool averages = false) =>
    [
        new("pvpDamage", averages ? "Average damage (PvP)" : "Damage dealt (PvP)", false),
        new("pvpKills", averages ? "Average kills (PvP)" : "Kills (PvP)", false),
        new("pvpAssists", averages ? "Average assists (PvP)" : "Assists (PvP)", false), ..PvpResultColumns(), ..PvpSupportColumns(averages),
        PvpDamagePerMinuteColumn(), ..PvpSupportRateColumns(), PvpDeathsPerMinuteColumn()
    ];

    private static TableColumnOption PvpDeathsPerMinuteColumn() =>
        new("pvpDeathsPerMinute", "Deaths / min (PvP)", false);

    private static TableColumnOption PvpDamagePerMinuteColumn(string label = "Damage / min (PvP)") =>
        new("pvpDamagePerMinute", label, false);

    private static TableColumnOption[] PvpSupportRateColumns(
        string takenLabel = "Damage taken / min (PvP)", string healingLabel = "Healing / min (PvP)") =>
    [
        new("pvpDamageTakenPerMinute", takenLabel, false),
        new("pvpHealingPerMinute", healingLabel, false)
    ];

    private static TableColumnOption[] PvpSupportColumns(bool averages = false) =>
    [
        new("pvpDamageTaken", averages ? "Average damage taken (PvP)" : "Damage taken (PvP)", false),
        new("pvpHealingDone", averages ? "Average healing (PvP)" : "Healing done (PvP)", false)
    ];

    private static IComparable? PvpStatisticValue(PvpStatistics stats, int column, bool averages = false)
    {
        if (averages && column is >= 0 and <= 2)
            return column switch { 0 => stats.AverageDamage, 1 => stats.AverageKills, _ => stats.AverageAssists };
        if (averages && column is 12 or 13)
            return column == 12 ? stats.AverageDamageTaken : stats.AverageHealingDone;
        return column switch
        {
            0 => (IComparable?)stats.Damage, 1 => stats.Kills, 2 => stats.Assists,
            3 => stats.KnownResults == 0 ? null : stats.Wins,
            4 => stats.KnownResults == 0 ? null : stats.Losses,
            5 => stats.WinRate,
            6 => stats.FrontlineResults == 0 ? null : stats.First,
            7 => stats.FirstRate,
            8 => stats.FrontlineResults == 0 ? null : stats.Second,
            9 => stats.SecondRate,
            10 => stats.FrontlineResults == 0 ? null : stats.Third,
            11 => stats.ThirdRate,
            12 => stats.DamageTaken,
            13 => stats.HealingDone,
            14 => stats.DamagePerMinute,
            15 => stats.DamageTakenPerMinute,
            16 => stats.HealingPerMinute,
            _ => null
        };
    }

    private static string PvpStatisticText(PvpStatistics stats, int column, bool averages = false) => PvpStatisticValue(stats, column, averages) switch
    {
        double rate when column is 5 or 7 or 9 or 11 => $"{rate:F1}%",
        double average => average.ToString(column is 0 or >= 12 and <= 16 ? "N0" : "N2"),
        long total => total.ToString("N0"),
        int count => count.ToString(),
        _ => "-"
    };

    private static IComparable? PvpTableStatisticValue(PvpStatistics stats, int column) => column switch
    {
        0 => stats.DamagePerMinute,
        1 => stats.KillsPerMinute,
        2 => stats.AssistsPerMinute,
        12 => stats.DamageTakenPerMinute,
        13 => stats.HealingPerMinute,
        17 => stats.DeathsPerMinute,
        _ => PvpStatisticValue(stats, column)
    };

    private static string PvpTableStatisticText(PvpStatistics stats, int column) => PvpTableStatisticValue(stats, column) switch
    {
        double rate when column == 5 => $"{rate:F1}%",
        double rate => rate.ToString(column is 1 or 2 or 17 ? "N2" : "N0"),
        _ => "-"
    };

    private void DrawPvpStatisticCells(int start, PvpStatistics stats, bool includeScores = true, PvpStatistics? baseline = null, string unit = "runs")
    {
        var first = includeScores ? 0 : 3;
        for (var index = first; index < 18; index++)
        {
            var column = start + index - first;
            if (!SetConfiguredColumnIndex(column)) continue;
            var text = PvpTableStatisticText(stats, index);
            if (baseline != null && stats.Samples.ForColumn(index) is > 0 and var samples)
                PerformanceText(text, PvpTableStatisticValue(stats, index) as double?,
                    PvpTableStatisticValue(baseline, index) as double?, samples, index == 17, unit, index == 5);
            else ImGui.TextUnformatted(text);
        }
    }

    private static string PvpPlayerResultLabel(DutyRecord record, PartyMemberSnapshot player) =>
        PvpResultLabel(record, player.PvPPlacement);

    private static string PvpResultLabel(DutyRecord record, int? placement) =>
        DutyClassification.Mode(record) == PvpMode.Frontline ? PvpPlacementLabel(placement) : placement switch
        {
            1 => "Win", 2 => "Loss", _ => "Unknown"
        };
}
