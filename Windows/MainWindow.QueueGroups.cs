using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private static string QueueDescription(DutyRecord run) =>
        run.PremadeCount is > 0 ? $"Premade ({run.PremadeCount + 1})" : QueueLabel(run);

    private sealed record QueueGroup(string Label, int Runs, int Clears, int PveRuns,
        double? Wipes, int Wins, int Matches);
    private sealed record QueueBreakdown(QueueGroup[] Groups, QueueGroup[] Sizes, QueueGroup[] Teammates, QueueGroup[] Exact, int Unknown, int Partial);

    private static QueueGroup QueueStats(string label, IEnumerable<DutyRecord> source)
    {
        var runs = source.ToList();
        var pve = runs.Where(r => r.DutyType != "PvP").ToList();
        var results = runs.Where(HasRecordedPvpResult).ToList();
        return new(label, runs.Count, pve.Count(r => r.Completed), pve.Count,
            pve.Average(r => (double?)r.WipeCount), results.Count(r => r.PvPPlacement == 1), results.Count);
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
            .Select(g => QueueStats(g.First().Group!.Label, g.Select(p => p.Run))).ToArray();
        var teammates = premade.SelectMany(run => run.Party
                .Where(p => p.QueuedTogether && !string.IsNullOrWhiteSpace(p.Name) &&
                    !string.IsNullOrWhiteSpace(p.World) && MatchesPlayerFilters(p) && !ExcludedFromStats(run, p))
                .Select(p => (Run: run, Identity: PlayerIdentityLinks.Resolve(config, p.Name, p.World))))
            .Distinct().GroupBy(e => e.Identity).OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.Name).ThenBy(g => g.Key.World)
            .Select(g => QueueStats(DisplayPlayerIdentity(g.Key.Name, g.Key.World), g.Select(e => e.Run))).ToArray();
        return new([QueueStats("Solo", known.Where(r => r.PremadeCount == 0)), QueueStats("Premade", premade)],
            sizes, teammates, exact, records.Count - known.Count, parties.Count(p => p.Group == null));
    }

    private void DrawQueueGroups(DutyAnalysisData data)
    {
        var stats = data.Queues ??= BuildQueueBreakdown(data.AllRuns);
        DrawSectionHeading("Solo vs. Premade");
        var known = data.TotalRuns - stats.Unknown;
        if (known == 0)
        {
            ImGui.TextWrapped("No queue data for these duties. Older runs and missed queue pops stay unknown.");
            return;
        }
        ImGui.TextWrapped($"{known:N0} known queues · {stats.Unknown:N0} unknown · Group size includes you.");
        DrawQueueTable("Queue", stats.Groups);
        if (stats.Sizes.Length > 0) DrawQueueTable("Group size", stats.Sizes);
        if (stats.Exact.Length > 0) DrawQueueTable("Exact group", stats.Exact);
        if (stats.Partial > 0) ImGui.TextWrapped($"{stats.Partial:N0} runs skipped for exact groups because a teammate is missing.");
        if (stats.Teammates.Length > 0)
        {
            ImGui.Spacing();
            DrawSectionHeading("Teammates");
            DrawQueueTable("Queued with", stats.Teammates);
        }
        ImGui.TextWrapped("PvE includes incomplete runs. PvP only counts known results. First place counts as a win.");
    }

    private void DrawQueueTable(string label, QueueGroup[] rows)
    {
        static string Rate(int value, int total) => total == 0 ? "—" : $"{(double)value / total:P0} ({value}/{total})";
        ImGui.Spacing();
        if (!BeginStyledTable("QueueGroups" + label, 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return;
        try
        {
            ImGui.TableSetupColumn(label, ImGuiTableColumnFlags.WidthStretch, 2.2f);
            ImGui.TableSetupColumn("Runs", ImGuiTableColumnFlags.WidthStretch, .7f);
            ImGui.TableSetupColumn("PvE clears", ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn("Wipes/run", ImGuiTableColumnFlags.WidthStretch, 1.1f);
            ImGui.TableSetupColumn("PvP wins", ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableHeadersRow();
            foreach (var row in rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Label);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Label);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Runs.ToString("N0"));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Rate(row.Clears, row.PveRuns));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(row.Wipes?.ToString("F2") ?? "—");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Rate(row.Wins, row.Matches));
            }
        }
        finally { EndStyledTable(); }
    }
}
