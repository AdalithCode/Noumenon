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
    private Metric comparisonMetric;
    private static readonly string[] MetricLabels =
    [
        "PvE deaths", "PvP kills/min", "PvP deaths/min", "PvP assists/min",
        "PvP damage dealt/min", "PvP damage taken/min", "PvP healing done/min", "PvP win rate"
    ];

    private sealed record ComparisonRow(string Label, int Seen, int Runs, double Actual, double Expected,
        double Ratio, double Low, double High, double Exposure);

    private bool ComparisonRun(DutyRecord run) =>
        run.Completed && (comparisonMetric == Metric.Wins || run.TimeInDuty > TimeSpan.Zero) &&
        (comparisonMetric == Metric.Deaths
            ? run.DutyType is not ("PvP" or "Alliance Raids" or "Chaotic Alliance Raid")
            : run.DutyType == "PvP");

    private double Exposure(DutyRecord run) => comparisonMetric == Metric.Wins ? 1 : run.TimeInDuty.TotalMinutes;

    private double? Score(DutyRecord run, PartyMemberSnapshot player) => comparisonMetric switch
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

    private Dictionary<(string Duty, int Role), double> BuildComparisonRates()
    {
        var totals = new Dictionary<(string, int), (double Total, double Exposure)>();
        var local = objectTable.LocalPlayer?.Name.TextValue;
        var seen = new HashSet<(string, string)>();
        foreach (var run in config.History.Records.Where(ComparisonRun))
        {
            seen.Clear();
            foreach (var player in run.Party)
            {
                var role = JobCatalog.RoleOrder(player.Job);
                if (Score(run, player) is not double score || score < 0 || role >= JobCatalog.Roles.Length ||
                    (!config.IncludeSelfInStatistics && IsRecordingPlayer(run, player, local)) ||
                    !seen.Add(PlayerIdentityLinks.Resolve(config, player.Name, player.World))) continue;
                var key = (run.DutyName, role);
                var total = totals.GetValueOrDefault(key);
                totals[key] = (total.Total + score, total.Exposure + Exposure(run));
            }
        }
        return totals.ToDictionary(pair => pair.Key, pair => pair.Value.Total / pair.Value.Exposure);
    }

    private List<ComparisonRow> CompareGroups(PlayerViewData data, PlayerStatistic statistic)
    {
        if (!data.ComparisonRates.TryGetValue(comparisonMetric, out var rates))
            data.ComparisonRates[comparisonMetric] = rates = BuildComparisonRates();
        var rows = new List<ComparisonRow>();
        foreach (var group in GroupStatistics(data, statistic))
        {
            var name = statistic == PlayerStatistic.RaceAndGender
                ? $"{group.Key.Item2} {group.Key.Item1}" : group.Key.Item1;
            double exposure = 0;
            var runs = new Dictionary<DutyRecord, (double Actual, double Expected)>();
            var seen = 0;
            foreach (var encounter in group)
            {
                var run = encounter.Record;
                if (!ComparisonRun(run) || Score(run, encounter.Player) is not double score || score < 0 ||
                    !rates.TryGetValue(
                    (run.DutyName, JobCatalog.RoleOrder(encounter.Player.Job)), out var rate)) continue;
                var total = runs.GetValueOrDefault(run);
                runs[run] = (total.Actual + score,
                    total.Expected + rate * Exposure(run));
                exposure += Exposure(run);
                seen++;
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
            if (comparisonMetric is Metric.Damage or Metric.Taken or Metric.Healing or Metric.Wins)
            {
                // Estimate the spread across matches instead of treating each damage point as an event.
                var margin = 1.96 * Math.Sqrt(variance) / expected;
                var upper = comparisonMetric == Metric.Wins ? seen / expected : double.PositiveInfinity;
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
        return rows.OrderBy(row => row.Ratio).ThenBy(row => row.Label).ToList();
    }

    private string FormatScore(double score, double exposure) => comparisonMetric switch
    {
        Metric.Deaths => score.ToString("N2"),
        Metric.Wins => (score / exposure).ToString("P1"),
        _ => (score / exposure).ToString("N2") + "/min"
    };

    private void DrawComparison(PlayerViewData data, PlayerStatistic statistic, string label)
    {
        ImGui.Spacing();
        ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, ImGui.CalcTextSize("PvP damage taken/min").X + ImGui.GetFrameHeight() * 2));
        EditChoice("##ComparisonStatistic", MetricLabels[(int)comparisonMetric], MetricLabels,
            value => comparisonMetric = (Metric)Array.IndexOf(MetricLabels, value));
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
        var key = (statistic, comparisonMetric);
        if (!data.Comparisons.TryGetValue(key, out var rows))
            data.Comparisons[key] = rows = CompareGroups(data, statistic);
        ImGui.TextWrapped(comparisonMetric switch
        {
            Metric.Deaths => "1× = expected deaths for the duty, role and time played. Excludes alliance raids.",
            Metric.Wins => "1× = expected win rate for the map and role. Only first place counts as a win.",
            _ => "1× = expected per minute for the map and role. Missing scores are skipped."
        });
        if (rows.Count == 0)
        {
            ImGui.TextWrapped(comparisonMetric == Metric.Deaths ? "No matching PvE runs with known roles and duration." : "No matching PvP results for this stat. Check your filters and recorded scores.");
            return;
        }
        var em = ImGui.GetTextLineHeight();
        var width = ImGui.GetContentRegionAvail().X;
        var names = Math.Min(width * .4f, Math.Max(ImGui.CalcTextSize(label).X, rows.Max(r => ImGui.CalcTextSize(r.Label).X)) + em);
        var counts = Math.Max(ImGui.CalcTextSize("Seen").X, rows.Max(r => ImGui.CalcTextSize(r.Seen.ToString("N0")).X));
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
        Right(origin, width, "Seen", text);
        Right(origin, width - counts - em, "Ratio", text);
        if (graph)
        {
            draw.AddText(origin + new Vector2(names, 0), guide, "0");
            draw.AddText(origin + new Vector2(X(1) - ImGui.CalcTextSize("1×").X / 2, 0), text, "1×");
            Right(origin, end, $"{max}×", guide);
        }
        ImGui.Dummy(new Vector2(width, em));
        ImGui.Separator();
        foreach (var row in rows)
        {
            var at = ImGui.GetCursorScreenPos();
            var height = em * 1.32f;
            ImGui.Dummy(new Vector2(width, height));
            if (!ImGui.IsItemVisible()) continue;
            var known = row.Expected > 0;
            var neutral = !known || row.High <= row.Low || row.Runs < 10 || (row.Low <= 1 && row.High >= 1);
            var favorable = comparisonMetric is Metric.Deaths or Metric.PvpDeaths ? row.Ratio < 1 : row.Ratio > 1;
            var color = neutral ? guide : comparisonMetric == Metric.Taken ? ImGui.GetColorU32(WindowAppearance.Accent)
                : ImGui.ColorConvertFloat4ToU32(favorable
                ? new Vector4(.26f, .8f, .49f, 1) : new Vector4(.98f, .39f, .32f, 1));
            var line = at + new Vector2(0, (height - em) / 2);
            draw.PushClipRect(at, at + new Vector2(names - 2, height), true);
            draw.AddText(line, text, row.Label);
            draw.PopClipRect();
            Right(line, width, row.Seen.ToString("N0"), text);
            Right(line, width - counts - em, known ? $"{row.Ratio:0.00}×" : "—", neutral ? text : color);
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
                var range = !known ? "No baseline to compare." : row.High <= row.Low ? "No measurable spread." : $"Estimated range: {row.Low:0.00}–{row.High:0.00}×";
                ImGui.SetTooltip($"{row.Label} · {row.Seen:N0} encounters in {row.Runs:N0} runs\n{MetricLabels[(int)comparisonMetric]}: {FormatScore(row.Actual, row.Exposure)} recorded, {FormatScore(row.Expected, row.Exposure)} expected\n{range}");
            }
        }
        ImGui.TextWrapped("Gray means inconclusive or fewer than 10 runs. Hover for details.");
    }
}
