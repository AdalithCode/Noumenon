using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;
using Noumenon.PvP;

namespace Noumenon;

public partial class MainWindow
{
    private bool showComparison;
    private bool splitRaceByGender;
    private enum Metric { Deaths, Kills, PvpDeaths, Assists, Damage, Taken, Healing, Wins }
    private Metric selectedComparisonMetric;
    private Metric ComparisonMetric => PveOnly ? Metric.Deaths :
        PvpOnly && selectedComparisonMetric == Metric.Deaths ? Metric.PvpDeaths : selectedComparisonMetric;
    private static readonly string[] MetricLabels =
    [
        "PvE deaths", "PvP kills/min", "PvP deaths/min", "PvP assists/min",
        "PvP damage dealt/min", "PvP damage taken/min", "PvP healing done/min", "PvP win rate"
    ];

    private sealed record ComparisonRow(string Label, int Seen, int Runs, double Actual, double Expected,
        double Ratio, double Low, double High, double Exposure);

    private bool ComparisonRun(DutyRecord run) =>
        run.Completed && (ComparisonMetric == Metric.Wins || run.TimeInDuty > TimeSpan.Zero) &&
        (ComparisonMetric == Metric.Deaths
            ? run.DutyType is not ("PvP" or "Alliance Raids" or "Chaotic Alliance Raid")
            : run.DutyType == "PvP");

    private double Exposure(DutyRecord run) => ComparisonMetric == Metric.Wins ? 1 : run.TimeInDuty.TotalMinutes;

    private double? Score(DutyRecord run, PartyMemberSnapshot player) => ComparisonMetric switch
    {
        Metric.Deaths => player.DeathCount,
        Metric.Kills => player.PvPKills,
        Metric.PvpDeaths => player.PvPScoreboardDeaths,
        Metric.Assists => player.PvPAssists,
        Metric.Damage => player.PvPDamageDealt,
        Metric.Taken => player.PvPDamageTaken,
        Metric.Healing => player.PvPHealingDone,
        Metric.Wins when PvpMatchResult.IsValidPlacement(DutyClassification.Mode(run), player.PvPPlacement)
            => player.PvPPlacement == 1 ? 1 : 0,
        _ => null
    };

    private IEnumerable<int> BuildComparisonRates(PlayerViewData data)
    {
        int scanned = 0;
        var totals = new Dictionary<(string, int), (double Total, double Exposure)>();
        var personal = uniquePlayers
            ? new Dictionary<((string Duty, int Role) Group, int Player), (double Total, double Exposure)>()
            : null;
        var local = localPlayerLabel;
        var seen = new HashSet<int>();
        foreach (var run in config.History.Records)
        {
            if (++scanned % 32 == 0) yield return 0;
            if (!MatchesActivity(run) || !ComparisonRun(run)) continue;
            seen.Clear();
            foreach (var player in run.Party)
            {
                var role = JobCatalog.RoleOrder(player.Job);
                if (Score(run, player) is not double score || score < 0 || role >= JobCatalog.Roles.Length ||
                    (!IncludeSelfInView && IsRecordingPlayer(run, player, local))) continue;
                var identity = config.History.Players.Resolve(config, player);
                if (!MatchesTeammateFilter(player) || !seen.Add(identity) || ExcludedFromStats(run, player)) continue;
                var key = (run.DutyName, role);
                if (personal != null)
                {
                    var previous = personal.GetValueOrDefault((key, identity));
                    personal[(key, identity)] = (previous.Total + score, previous.Exposure + Exposure(run));
                    continue;
                }
                var total = totals.GetValueOrDefault(key);
                totals[key] = (total.Total + score, total.Exposure + Exposure(run));
            }
        }
        if (personal != null)
        {
            foreach (var (key, value) in personal)
            {
                if (++scanned % 512 == 0) yield return 0;
                var total = totals.GetValueOrDefault(key.Group);
                totals[key.Group] = (total.Total + value.Total / value.Exposure, total.Exposure + 1);
            }
        }
        data.ComparisonRates[ComparisonMetric] = totals.ToDictionary(pair => pair.Key, pair => pair.Value.Total / pair.Value.Exposure);
    }

    private IEnumerable<int> CompareGroups(PlayerViewData data, PlayerStatistic statistic)
    {
        if (!data.ComparisonRates.ContainsKey(ComparisonMetric))
            foreach (var step in BuildComparisonRates(data)) yield return step;
        var rates = data.ComparisonRates[ComparisonMetric];
        var rows = new List<ComparisonRow>();
        int scanned = 0;
        var source = data.StatisticsEncounters ?? data.Encounters;
        if (data.StatisticsEncounters == null)
        {
            for (int i = 1; i < source.Count; i++)
            {
                if (i % 4096 == 0) yield return 0;
                if (source[i].Record.Timestamp >= source[i - 1].Record.Timestamp) continue;
                source = source.OrderBy(e => e.Record.Timestamp).ToList();
                break;
            }
            data.StatisticsEncounters = source;
        }
        var groups = new Dictionary<(string, string), List<int>>();
        for (int i = 0; i < source.Count; i++)
        {
            if (i % 512 == 0) yield return 0;
            var player = source[i].Player;
            if (!HasStatistic(player, statistic)) continue;
            var key = StatisticKey(player, statistic);
            if (!groups.TryGetValue(key, out var indices)) groups[key] = indices = new();
            indices.Add(i);
        }
        foreach (var group in groups)
        {
            var name = statistic == PlayerStatistic.RaceAndGender
                ? $"{group.Key.Item2} {group.Key.Item1}" : group.Key.Item1;
            double exposure = 0;
            var runs = new Dictionary<DutyRecord, (double Actual, double Expected)>();
            var personal = uniquePlayers
                ? new Dictionary<int, (double Actual, double Expected, double Weight)>()
                : null;
            var seen = 0;
            foreach (var index in group.Value)
            {
                if (++scanned % 512 == 0) yield return 0;
                var encounter = source[index];
                var run = encounter.Record;
                if (!ComparisonRun(run) || Score(run, encounter.Player) is not double score || score < 0 ||
                    !rates.TryGetValue(
                    (run.DutyName, JobCatalog.RoleOrder(encounter.Player.Job)), out var rate)) continue;
                if (personal != null)
                {
                    var identity = PlayerId(encounter);
                    var previous = personal.GetValueOrDefault(identity);
                    var weight = ComparisonMetric == Metric.Deaths ? 1 : Exposure(run);
                    personal[identity] = (previous.Actual + score, previous.Expected + rate * Exposure(run),
                        previous.Weight + weight);
                    runs.TryAdd(run, default);
                    continue;
                }
                var total = runs.GetValueOrDefault(run);
                runs[run] = (total.Actual + score,
                    total.Expected + rate * Exposure(run));
                exposure += Exposure(run);
                seen++;
            }
            if (personal != null)
            {
                if (personal.Count > 0)
                    rows.Add(ComparePlayerAverages(name, runs.Count, personal.Values));
                continue;
            }
            if (seen == 0) continue;
            var actual = runs.Values.Sum(r => r.Actual);
            var expected = runs.Values.Sum(r => r.Expected);
            if (expected <= 0)
            {
                rows.Add(new(name, seen, runs.Count, actual, 0, double.PositiveInfinity, 0, 0, exposure));
                continue;
            }

            // A wipe can contribute several deaths to one row. Estimate extra variation by run.
            // A score interval keeps a nonzero upper bound even when no deaths were recorded.
            var ratio = actual / expected;
            var variance = runs.Values.Sum(r => Math.Pow(r.Actual - ratio * r.Expected, 2))
                * runs.Count / Math.Max(1, runs.Count - 1);
            if (ComparisonMetric is Metric.Damage or Metric.Taken or Metric.Healing or Metric.Wins)
            {
                // Estimate the spread across matches instead of treating each damage point as an event.
                var margin = 1.96 * Math.Sqrt(variance) / expected;
                var upper = ComparisonMetric == Metric.Wins ? seen / expected : double.PositiveInfinity;
                rows.Add(new(name, seen, runs.Count, actual, expected, ratio,
                    Math.Max(0, ratio - margin), Math.Min(upper, ratio + margin), exposure));
                continue;
            }
            var dispersion = Math.Max(1, variance / Math.Max(1, actual));
            var z = 1.96 * Math.Sqrt(dispersion);
            var center = actual + z * z / 2;
            var half = z * Math.Sqrt(actual + z * z / 4);
            rows.Add(new(name, seen, runs.Count, actual, expected, ratio,
                Math.Max(0, center - half) / expected, (center + half) / expected, exposure));
        }
        data.Comparisons[(statistic, ComparisonMetric)] = rows.OrderBy(row => row.Ratio).ThenBy(row => row.Label).ToList();
    }

    private ComparisonRow ComparePlayerAverages(string name, int runs,
        ICollection<(double Actual, double Expected, double Weight)> players)
    {
        var count = players.Count;
        var actual = players.Average(p => p.Actual / p.Weight);
        var expected = players.Average(p => p.Expected / p.Weight);
        if (expected <= 0)
            return new(name, count, runs, actual, 0, double.PositiveInfinity, 0, 0, 1);

        // Each person contributes one rate. Estimate variation between people, not between runs.
        var ratio = actual / expected;
        var residuals = players.Sum(p => Math.Pow((p.Actual - ratio * p.Expected) / p.Weight, 2));
        var margin = count < 2 ? 0 : 1.96 * Math.Sqrt(residuals / count / (count - 1)) / expected;
        var upper = ComparisonMetric == Metric.Wins ? Math.Min(1 / expected, ratio + margin) : ratio + margin;
        return new(name, count, runs, actual, expected, ratio, Math.Max(0, ratio - margin), upper, 1);
    }

    private string FormatScore(double score, double exposure, bool recorded = false) => ComparisonMetric switch
    {
        Metric.Deaths => score.ToString(recorded && !uniquePlayers ? "N0" : "N2"),
        Metric.Wins => (score / exposure).ToString("P1"),
        _ => (score / exposure).ToString("N2") + "/min"
    };

    private void DrawComparison(PlayerViewData data, PlayerStatistic statistic, string label)
    {
        ImGui.Spacing();
        if (PveOnly)
        {
            ImGui.TextDisabled("PvE deaths");
        }
        else
        {
            ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, ImGui.CalcTextSize("PvP damage taken/min").X + ImGui.GetFrameHeight() * 2));
            EditChoice("##ComparisonStatistic", MetricLabels[(int)ComparisonMetric],
                PvpOnly ? MetricLabels.Skip(1) : MetricLabels,
                value => selectedComparisonMetric = (Metric)Array.IndexOf(MetricLabels, value));
        }
        if (statistic == PlayerStatistic.Race)
        {
            if (ImGui.GetContentRegionAvail().X > ImGui.GetItemRectSize().X + ImGui.CalcTextSize("Split by gender").X + ImGui.GetFrameHeight() * 2)
                ImGui.SameLine();
            ImGui.Checkbox("Split by gender", ref splitRaceByGender);
            if (splitRaceByGender)
            {
                statistic = PlayerStatistic.RaceAndGender;
                label = "Race & gender";
            }
        }
        var key = (statistic, ComparisonMetric);
        if (!data.Comparisons.TryGetValue(key, out var rows))
        {
            if (!PrepareResults((data, key), CompareGroups(data, statistic))) return;
            rows = data.Comparisons[key];
        }
        ImGui.TextWrapped(ComparisonMetric switch
        {
            Metric.Deaths => "1× is the expected death count for the duty, role and time played. Higher means more deaths. Alliance raids are excluded.",
            Metric.Wins => "1× is your recorded average win rate for the map and role. Only first place counts as a win.",
            _ => "1× is your recorded average per minute for the map and role. Missing scores are skipped."
        });
        if (rows.Count == 0)
        {
            DrawEmptyResults("No matching comparisons", ComparisonMetric switch
            {
                Metric.Deaths => "Use timed PvE runs with known roles and deaths. Alliance raids are excluded.",
                Metric.Wins => "Choose PvP matches with recorded results and known roles.",
                _ => "Choose timed PvP matches with known roles and a recorded score for this stat."
            });
            return;
        }
        var em = ImGui.GetTextLineHeight();
        var width = ImGui.GetContentRegionAvail().X;
        var names = Math.Min(width * .4f, Math.Max(ImGui.CalcTextSize(label).X, rows.Max(r => ImGui.CalcTextSize(r.Label).X)) + em);
        var countLabel = uniquePlayers ? "Players" : "Seen";
        var counts = Math.Max(ImGui.CalcTextSize(countLabel).X, rows.Max(r => ImGui.CalcTextSize(r.Seen.ToString("N0")).X));
        var end = width - counts - ImGui.CalcTextSize("  00.00×  ").X;
        var graph = end - names > em * 4;
        var draw = ImGui.GetWindowDrawList();
        var text = ImGui.GetColorU32(ImGuiCol.Text);
        var guide = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var max = Math.Clamp(Math.Ceiling(rows.Max(r => r.Expected > 0 ? r.Ratio : 0)), 2, 4);
        float X(double value) => names + (end - names) * (float)(Math.Min(value, max) / max);
        var origin = ImGui.GetCursorScreenPos();
        void Right(Vector2 at, float right, string value, uint color) =>
            draw.AddText(at + new Vector2(right - ImGui.CalcTextSize(value).X, 0), color, value);
        draw.AddText(origin, text, label);
        Right(origin, width, countLabel, text);
        Right(origin, width - counts - em, "Ratio", text);
        if (graph)
        {
            draw.AddText(origin + new Vector2(names, 0), guide, "0");
            draw.AddText(origin + new Vector2(X(1) - ImGui.CalcTextSize("1×").X / 2, 0), text, "1×");
            Right(origin, end, $"{max}×", guide);
        }
        ImGui.Dummy(new Vector2(width, em));
        ImGui.Separator();
        var minimum = config.ColorPerformance ? Math.Max(10, PerformanceMinimum) : 10;
        foreach (var row in rows)
        {
            var at = ImGui.GetCursorScreenPos();
            var height = em * 1.32f;
            ImGui.Dummy(new Vector2(width, height));
            if (!ImGui.IsItemVisible()) continue;
            var known = row.Expected > 0;
            var smallSample = row.Runs < minimum || (uniquePlayers && row.Seen < minimum);
            var neutral = !known || row.High <= row.Low || smallSample || (row.Low <= 1 && row.High >= 1);
            var favorable = ComparisonMetric is Metric.Deaths or Metric.PvpDeaths ? row.Ratio < 1 : row.Ratio > 1;
            var color = neutral ? guide : !config.ColorPerformance || ComparisonMetric == Metric.Taken
                ? ImGui.GetColorU32(WindowAppearance.Accent)
                : ImGui.ColorConvertFloat4ToU32(PerformanceColor(favorable ? 1 : -1));
            var line = at + new Vector2(0, (height - em) / 2);
            draw.PushClipRect(at, at + new Vector2(names - 2, height), true);
            draw.AddText(line, text, row.Label);
            draw.PopClipRect();
            Right(line, width, row.Seen.ToString("N0"), text);
            Right(line, width - counts - em, known ? $"{row.Ratio:0.00}×" : "N/A", neutral ? text : color);
            if (graph)
            {
                var axis = at + new Vector2(X(1), 0);
                draw.AddLine(axis, axis + new Vector2(0, height), guide);
                if (known)
                {
                    Vector2 Point(double value) => at + new Vector2(X(value), height / 2);
                    draw.AddLine(Point(row.Low), Point(row.High), color, 2);
                    draw.AddCircleFilled(Point(row.Ratio), em * .29f, color);
                    if (row.High > max)
                    {
                        var edge = Point(max);
                        draw.AddTriangleFilled(edge + new Vector2(4, 0), edge + new Vector2(-2, -4), edge + new Vector2(-2, 4), color);
                    }
                }
            }
            if (ImGui.IsItemHovered())
            {
                var reading = !known ? "No baseline" : smallSample ? "Below sample minimum" : neutral ? "Inconclusive"
                    : row.Ratio > 1 ? "Above expected" : "Below expected";
                var range = !known ? "No baseline to compare." : row.High <= row.Low ? "No measurable spread." : $"Estimated range: {row.Low:0.00}–{row.High:0.00}×";
                ImGui.SetTooltip($"{row.Label} · {row.Seen:N0} {(uniquePlayers ? "players" : "encounters")} in {row.Runs:N0} runs\n{MetricLabels[(int)ComparisonMetric]}: {FormatScore(row.Actual, row.Exposure, recorded: true)} recorded, {FormatScore(row.Expected, row.Exposure)} expected\n{reading} · {range}");
            }
        }
        ImGui.TextWrapped(uniquePlayers
            ? $"Each player counts equally. Gray means inconclusive or fewer than {minimum:N0} players or runs."
            : $"Gray means inconclusive or fewer than {minimum:N0} runs. Hover for details.");
    }
}
