using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private static string QueueDescription(DutyRecord run) =>
        run.PremadeCount is > 0 ? $"Premade ({run.PremadeCount + 1})" : QueueLabel(run);

    private enum QueueMetric { Runs, Completion, Wipes, Deaths, AverageTime, BestTime, WinRate, Kills, PvpDeaths, Assists, Damage, Taken, Healing, Hours }
    private static readonly string[] QueueMetrics =
    [
        "Runs", "PvE completion", "PvE wipes/run", "Your PvE deaths/run", "Average clear time", "Fastest clear",
        "PvP win rate", "Your kills/min", "Your PvP deaths/min", "Your assists/min", "Your damage/min",
        "Your damage taken/min", "Your healing/min", "Time together"
    ];
    private static readonly string[] QueueViews = ["Overview", "Exact groups", "Teammates", "Party size"];
    private int queueView;
    private int queueMetric;
    private int queueMinimum = 1;

    private readonly record struct QueueValue(double? Value, int Samples);
    private sealed record QueueGroup(string Label, int Runs, DateTime First, DateTime Last, QueueValue[] Values)
    {
        public string? ShortLabel { get; init; }
        public QueueValue Get(QueueMetric metric) => Values[(int)metric];
    }

    private sealed record QueueBreakdown(QueueGroup[] Groups, QueueGroup[] Sizes, QueueGroup[] Teammates,
        QueueGroup[] Exact, QueueGroup Overall, int Unknown, int Partial)
    {
        private (int View, QueueMetric Metric, int Minimum)? sortKey;
        private QueueGroup[] sorted = [];

        public int LargestSample { get; private set; }

        public QueueGroup[] Ranked(int view, QueueMetric metric, int minimum)
        {
            if (sortKey == (view, metric, minimum)) return sorted;
            var rows = view switch { 1 => Exact, 2 => Teammates, _ => Sizes };
            LargestSample = rows.Length == 0 ? 0 : rows.Max(row => row.Get(metric).Samples);
            sorted = rows.Where(r => r.Get(metric).Samples >= minimum && r.Get(metric).Value.HasValue)
                .OrderBy(r => r.Get(metric).Value * (LowerQueueMetric(metric) ? 1 : -1))
                .ThenByDescending(r => r.Runs).ThenBy(r => r.Label).ToArray();
            sortKey = (view, metric, minimum);
            return sorted;
        }
    }

    private static bool LowerQueueMetric(QueueMetric m) => m is QueueMetric.Wipes or QueueMetric.Deaths or
        QueueMetric.AverageTime or QueueMetric.BestTime or QueueMetric.PvpDeaths;

    private static QueueGroup QueueStats(string label, IEnumerable<DutyRecord> source)
    {
        var runs = source.ToList();
        var pve = runs.Where(r => r.DutyType != "PvP").ToList();
        var clears = pve.Where(r => r.Completed && !r.JoinedInProgress && r.TimeInDuty > TimeSpan.Zero)
            .Select(r => (double?)r.TimeInDuty.TotalSeconds).ToList();
        var deaths = pve.Select(r => r.Party.FirstOrDefault(p => p.Name == r.RecorderName &&
            p.World == r.RecorderWorld && !string.IsNullOrWhiteSpace(p.Name))?.DeathCount).OfType<int>().ToList();
        var results = runs.Where(HasRecordedPvpResult).ToList();
        var scores = runs.Where(r => r.DutyType == "PvP" && r.TimeInDuty > TimeSpan.Zero)
            .Select(r => (Run: r, Player: RecorderPvpPlayer(r))).Where(x => x.Player != null)
            .Select(x => new PlayerEncounter { Record = x.Run, Player = x.Player! }).ToList();
        QueueValue Rate(Func<PartyMemberSnapshot, long?> score) =>
            new(CombinedPvpRatePerMinute(scores, score), scores.Count(e => score(e.Player) is >= 0));
        static QueueValue Percent(int count, int total) => new(total > 0 ? count * 100d / total : null, total);
        var timed = runs.Where(r => r.TimeInDuty > TimeSpan.Zero).ToList();
        return new(label, runs.Count, runs.Min(r => (DateTime?)r.Timestamp) ?? default,
            runs.Max(r => (DateTime?)r.Timestamp) ?? default,
        [
            new(runs.Count, runs.Count), Percent(pve.Count(r => r.Completed), pve.Count),
            new(pve.Average(r => (double?)r.WipeCount), pve.Count),
            new(deaths.Average(n => (double?)n), deaths.Count),
            new(clears.Average(), clears.Count), new(clears.Min(), clears.Count),
            Percent(results.Count(r => r.PvPPlacement == 1), results.Count),
            Rate(p => p.PvPKills), Rate(p => p.PvPScoreboardDeaths), Rate(p => p.PvPAssists),
            Rate(p => p.PvPDamageDealt), Rate(p => p.PvPDamageTaken), Rate(p => p.PvPHealingDone),
            new(timed.Count == 0 ? null : timed.Sum(r => r.TimeInDuty.TotalSeconds), timed.Count)
        ]);
    }

    private QueueBreakdown BuildQueueBreakdown(List<DutyRecord> records)
    {
        var known = records.Where(r => r.PremadeCount.HasValue).ToList();
        var premade = known.Where(r => r.PremadeCount > 0).ToList();
        var sizes = premade.GroupBy(r => r.PremadeCount!.Value + 1).OrderBy(g => g.Key)
            .Select(g => QueueStats($"{g.Key} players", g)).ToArray();
        var parties = premade.Select(run => (Run: run, Group: ExactParty(run))).ToList();
        var exact = parties.Where(p => p.Group != null).GroupBy(p => p.Group!.Key)
            .OrderByDescending(g => g.Count())
            .Select(g => QueueStats(g.First().Group!.Label, g.Select(p => p.Run)) with { ShortLabel = g.First().Group!.ShortLabel }).ToArray();
        foreach (var duplicate in exact.Select((row, index) => (row.ShortLabel, index))
                     .Where(x => x.ShortLabel != null).GroupBy(x => x.ShortLabel).Where(g => g.Count() > 1))
            foreach (var entry in duplicate)
                exact[entry.index] = exact[entry.index] with { ShortLabel = null };
        var teammates = premade.SelectMany(run => QueuedPlayers(run)
                .Select(identity => (Run: run, Identity: identity)))
            .GroupBy(e => e.Identity).OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.Name).ThenBy(g => g.Key.World)
            .Select(g => QueueStats(DisplayPlayerIdentity(g.Key.Name, g.Key.World), g.Select(e => e.Run))).ToArray();
        return new([QueueStats("Solo", known.Where(r => r.PremadeCount == 0)), QueueStats("Premade", premade)],
            sizes, teammates, exact, QueueStats("All known", known), records.Count - known.Count, parties.Count(p => p.Group == null));
    }

    private bool ShowQueueMetric(QueueMetric metric) => metric switch
    {
        QueueMetric.Runs or QueueMetric.Hours => true,
        QueueMetric.Completion or QueueMetric.Wipes or QueueMetric.Deaths or
            QueueMetric.AverageTime or QueueMetric.BestTime => !PvpOnly,
        _ => !PveOnly
    };

    private void DrawQueueGroups(DutyAnalysisData data)
    {
        var stats = data.Queues ??= BuildQueueBreakdown(data.AllRuns);
        DrawSectionHeading("Queue Groups");
        var known = data.TotalRuns - stats.Unknown;
        if (known == 0)
        {
            DrawEmptyResults("No recorded queue groups", "Keep Noumenon loaded when the queue pops. Older runs may have no party snapshot.");
            return;
        }
        ImGui.TextWrapped($"{known:N0} known {(known == 1 ? "queue" : "queues")} · {stats.Unknown:N0} unknown · Group size includes you.");
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(width < 360 ? -1 : width * .39f);
        ImGui.Combo("##queueView", ref queueView, QueueViews, QueueViews.Length);
        if (width >= 360) ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        var metric = ShowQueueMetric((QueueMetric)queueMetric) ? (QueueMetric)queueMetric : QueueMetric.Runs;
        EditChoice("##queueMetric", QueueMetrics[(int)metric],
            QueueMetrics.Where((_, index) => ShowQueueMetric((QueueMetric)index)),
            value =>
            {
                queueMetric = Array.IndexOf(QueueMetrics, value);
                metric = (QueueMetric)queueMetric;
            });
        var solo = stats.Groups[0].Get(metric);
        if (queueView == 0)
        {
            DrawQueueTable("Queue", stats.Groups, metric, solo, stats.Overall.Get(metric));
            DrawQueueOverview(stats.Groups, stats.Overall);
        }
        else
        {
            ImGui.SetNextItemWidth(120);
            ImGui.InputInt("Min. runs with data", ref queueMinimum);
            queueMinimum = Math.Clamp(queueMinimum, 1, 99999);
            var rows = stats.Ranked(queueView, metric, queueMinimum);
            if (rows.Length == 0)
            {
                var hint = stats.Sizes.Length == 0 ? "This view needs a run you queued for with someone else."
                    : queueView == 1 && stats.Exact.Length == 0 ? "Exact groups need every queued teammate identified. Try Party size."
                    : queueView == 2 && stats.Teammates.Length == 0 ? "No queued teammates were identified. Try Party size."
                    : stats.LargestSample == 0 ? "No recorded values for this stat. Try another one."
                    : $"Set the minimum to {stats.LargestSample:N0} to see results.";
                DrawEmptyResults("No matching groups", hint);
                return;
            }
            DrawQueueTable(QueueViews[queueView], rows, metric, solo, stats.Overall.Get(metric));
            if (metric is not (QueueMetric.Runs or QueueMetric.Hours) && solo.Samples < queueMinimum)
                ImGui.TextWrapped($"Solo comparison needs {RunCount(queueMinimum)} with data. You have {solo.Samples:N0}.");
            if (queueView == 1 && stats.Partial > 0)
                ImGui.TextWrapped($"{stats.Partial:N0} runs left out because a teammate is missing.");
            if (queueView == 2) ImGui.TextWrapped("Includes every run with that teammate, even in larger groups.");
        }
        ImGui.TextWrapped(metric switch
        {
            QueueMetric.WinRate => "Only known results count. First place is a win.",
            QueueMetric.AverageTime or QueueMetric.BestTime => "Full PvE clears only. Filter to one duty for a fair comparison.",
            QueueMetric.Completion or QueueMetric.Wipes or QueueMetric.Deaths => "Includes incomplete PvE runs.",
            QueueMetric.Runs or QueueMetric.Hours => "Hover over a group for dates and time together.",
            _ => "Your scores per minute across matches with that stat recorded."
        });
    }

    private void DrawQueueOverview(QueueGroup[] rows, QueueGroup overall)
    {
        if (ImGui.GetContentRegionAvail().X < ImGui.GetFontSize() * 28) return;
        ImGui.Spacing();
        var metrics = new[] { QueueMetric.Completion, QueueMetric.Wipes, QueueMetric.WinRate }
            .Where(ShowQueueMetric).ToArray();
        if (!BeginStyledTable("QueueSummary##" + metrics.Length, 1 + metrics.Length, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame,
            cellPadding: new(4, 3))) return;
        try
        {
            ImGui.TableSetupColumn("Queue");
            foreach (var metric in metrics)
                ImGui.TableSetupColumn(metric switch
                {
                    QueueMetric.Completion => "PvE clear rate",
                    QueueMetric.Wipes => "Wipes/run",
                    _ => "PvP win rate"
                });
            ImGui.TableHeadersRow();
            foreach (var row in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Label);
                foreach (var metric in metrics)
                {
                    ImGui.TableNextColumn();
                    var sample = row.Get(metric);
                    PerformanceText(QueueText(metric, sample.Value), sample.Value, overall.Get(metric).Value,
                        sample.Samples, LowerQueueMetric(metric), "runs", metric != QueueMetric.Wipes);
                }
            }
        }
        finally { EndStyledTable(); }
    }

    private static string QueueText(QueueMetric metric, double? value, bool difference = false)
    {
        if (value is not double v) return "—";
        var sign = !difference || v == 0 ? "" : v > 0 ? "+" : "-";
        return sign + (metric switch
        {
            QueueMetric.WinRate or QueueMetric.Completion => Math.Abs(v).ToString("F1") + (difference ? " pp" : "%"),
            QueueMetric.AverageTime or QueueMetric.BestTime or QueueMetric.Hours => FormatDuration(TimeSpan.FromSeconds(Math.Abs(v))),
            QueueMetric.Runs or QueueMetric.Damage or QueueMetric.Healing or QueueMetric.Taken => Math.Abs(v).ToString("N0"),
            _ => Math.Abs(v).ToString("N2")
        });
    }

    private void DrawQueueTable(string label, QueueGroup[] rows, QueueMetric metric, QueueValue solo, QueueValue overall)
    {
        var compare = metric is not (QueueMetric.Runs or QueueMetric.Hours) &&
            solo.Samples >= (queueView == 0 ? 1 : queueMinimum);
        ImGui.Spacing();
        if (!BeginStyledTable($"QueueGroups{label}{compare}", compare ? 4 : 3,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp, cellPadding: new(4, 3))) return;
        try
        {
            ImGui.TableSetupColumn(label, ImGuiTableColumnFlags.WidthStretch, 2.5f);
            ImGui.TableSetupColumn(metric == QueueMetric.Runs ? "Last seen" : "Runs", ImGuiTableColumnFlags.WidthStretch, metric == QueueMetric.Runs ? 1.4f : .7f);
            ImGui.TableSetupColumn(metric == QueueMetric.Runs ? "Runs" : "Value", ImGuiTableColumnFlags.WidthStretch, 1.1f);
            if (compare) ImGui.TableSetupColumn("vs. solo", ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableHeadersRow();
            foreach (var row in rows)
            {
                var sample = row.Get(metric);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var name = row.ShortLabel ?? row.Label;
                var width = ImGui.GetContentRegionAvail().X;
                if (ImGui.CalcTextSize(name).X > width && queueView is 1 or 2)
                {
                    ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
                    try { ImGui.TextUnformatted(name); }
                    finally { ImGui.PopTextWrapPos(); }
                }
                else ImGui.TextUnformatted(name);
                if (ImGui.IsItemHovered() && row.Runs > 0)
                    ImGui.SetTooltip($"{row.Label}\n{row.First:yyyy-MM-dd} to {row.Last:yyyy-MM-dd}\n{row.Runs:N0} runs · {QueueText(QueueMetric.Hours, row.Get(QueueMetric.Hours).Value)}");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(metric == QueueMetric.Runs ? row.Runs > 0 ? row.Last.ToString("yyyy-MM-dd") : "—" : sample.Samples.ToString("N0"));
                ImGui.TableNextColumn();
                var average = metric is QueueMetric.Runs or QueueMetric.Hours or QueueMetric.Taken or QueueMetric.BestTime
                    ? null : overall.Value;
                PerformanceText(QueueText(metric, sample.Value), sample.Value, average, sample.Samples,
                    LowerQueueMetric(metric), "runs", metric is QueueMetric.WinRate or QueueMetric.Completion,
                    QueueText(metric, average));
                if (!compare) continue;
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Label == "Solo" ? "—" : QueueText(metric, sample.Value - solo.Value, true));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Solo with these filters: {QueueText(metric, solo.Value)} ({solo.Samples:N0} runs)\nRates differ by percentage points (pp).");
            }
        }
        finally { EndStyledTable(); }
    }
}
