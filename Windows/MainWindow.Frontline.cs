using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private sealed class SideStats
    {
        public int Matches, First, Second, Solo, SoloWins, Premade, PremadeWins;
        public void Add(DutyRecord run)
        {
            Matches++;
            if (run.PvPPlacement == 1) First++;
            if (run.PvPPlacement == 2) Second++;
            if (run.PremadeCount == 0) { Solo++; if (run.PvPPlacement == 1) SoloWins++; }
            if (run.PremadeCount > 0) { Premade++; if (run.PvPPlacement == 1) PremadeWins++; }
        }
    }

    private sealed class SpawnReport(FrontlineMap map)
    {
        public readonly FrontlineMap Map = map;
        public readonly SideStats[] Sides = [new(), new(), new()];
        public int Entries, MissingSide, MissingResult, FromTeam;

        public void Add(DutyRecord run)
        {
            if (run.JoinedInProgress) return;
            Entries++;
            if (!run.Completed || run.PvPPlacement is not (1 or 2 or 3)) { MissingResult++; return; }
            var side = Map.StartingSide(run);
            for (var i = 0; i < Sides.Length; i++)
            {
                if (Map.Bases[i].Name != side) continue;
                Sides[i].Add(run);
                if (run.Spawn == null) FromTeam++;
                return;
            }
            MissingSide++;
        }
    }

    private static SpawnReport[] BuildSpawnReports(List<DutyRecord> runs)
    {
        var reports = FrontlineMap.All.Select(map => new SpawnReport(map)).ToArray();
        foreach (var run in runs)
            if (FrontlineMap.Find(run) is { } map)
                reports[Array.IndexOf(FrontlineMap.All, map)].Add(run);
        return reports.OrderByDescending(r => r.Entries).ToArray();
    }

    private uint selectedFrontlineMap;
    private static string SpawnRate(int first, int n) => n == 0 ? "-" : $"{100d * first / n:0.#}% ({n:N0})";

    private void DrawFrontlineSpawns(DutyAnalysisData data)
    {
        var reports = data.Spawns ??= BuildSpawnReports(data.AllRuns);
        var report = reports[0];
        foreach (var candidate in reports)
            if (candidate.Map.Id == selectedFrontlineMap && candidate.Entries > 0) report = candidate;
        if (report.Entries == 0) { ImGui.TextWrapped("No Frontline matches from the start in this selection."); return; }
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##FrontlineMap", report.Map.Name))
        {
            try
            {
                foreach (var option in reports)
                    if (option.Entries > 0 && ImGui.Selectable(option.Map.Name, option == report))
                    {
                        selectedFrontlineMap = option.Map.Id;
                        report = option;
                    }
            }
            finally { ImGui.EndCombo(); }
        }
        var n = report.Entries - report.MissingResult - report.MissingSide;
        ImGui.TextWrapped($"{n:N0} matches with a spawn and result  ·  {report.MissingSide:N0} missing spawn  ·  {report.MissingResult:N0} unfinished or missing result");
        if (report.FromTeam > 0) ImGui.TextWrapped($"{report.FromTeam:N0} starting sides inferred from your recorded team.");
        if (n == 0) ImGui.TextWrapped("Play a full match from the start to record a spawn and placement.");
        DrawSpawnDiagram(report);
        ImGui.TextWrapped("First place counts as a win. Late joins are excluded. Colors compare against 33.3% after 10 matches. Solo and premade rates skip unknown parties.");
        var em = ImGui.GetFontSize();
        if (!ImGui.BeginTable("SpawnRates", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX |
            ImGuiTableFlags.Resizable, new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 5 + 25))) return;
        try
        {
            foreach (var title in new[] { "Spawn", "All", "Solo", "Premade", "1st / 2nd / 3rd" })
                ImGui.TableSetupColumn(title, ImGuiTableColumnFlags.WidthFixed, 8.7f * em);
            ImGui.TableHeadersRow();
            for (var i = 0; i < 3; i++)
            {
                var s = report.Sides[i];
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(report.Map.Bases[i].Name);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(SpawnRate(s.First, s.Matches));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(SpawnRate(s.SoloWins, s.Solo));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(SpawnRate(s.PremadeWins, s.Premade));
                ImGui.TableNextColumn(); ImGui.TextUnformatted($"{s.First} / {s.Second} / {s.Matches - s.First - s.Second}");
            }
        }
        finally { ImGui.EndTable(); }
    }

    private void DrawSpawnDiagram(SpawnReport report)
    {
        var em = ImGui.GetFontSize();
        var width = ImGui.GetContentRegionAvail().X;
        if (width < 27 * em) return;
        var size = new Vector2(width, Math.Clamp(ImGui.GetContentRegionAvail().Y - 12 * em, 15 * em, 20 * em));
        var center = ImGui.GetCursorScreenPos() + size / 2;
        var draw = ImGui.GetWindowDrawList();
        var border = ImGui.GetColorU32(ImGuiCol.Border);
        var muted = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var scale = Math.Min((width / 2 - 4.2f * em) / 310, (size.Y / 2 - 1.6f * em) / 300);
        draw.AddCircle(center, 275 * scale, border, 64);
        draw.AddCircle(center, 130 * scale, border, 48);
        draw.AddCircleFilled(center, 3, muted);
        var extent = new Vector2(3.75f * em, 1.32f * em);
        foreach (var zone in report.Map.Bases)
            draw.AddLine(center, center + new Vector2(zone.X, zone.Z) * scale, border);
        for (var i = 0; i < 3; i++)
        {
            var spot = report.Map.Bases[i];
            var s = report.Sides[i];
            var point = center + new Vector2(spot.X, spot.Z) * scale;
            var rate = SpawnRate(s.First, s.Matches);
            var color = muted;
            if (s.Matches >= 10)
            {
                var delta = 3f * s.First / s.Matches - 1f;
                var neutral = ImGui.ColorConvertU32ToFloat4(muted);
                color = ImGui.ColorConvertFloat4ToU32(delta < 0
                    ? Vector4.Lerp(neutral, LowOutcome, -delta)
                    : Vector4.Lerp(neutral, HighOutcome, delta / 2f));
            }
            draw.AddRectFilled(point - extent, point + extent, ImGui.GetColorU32(ImGuiCol.FrameBg) | 0xff000000u, 5);
            draw.AddRect(point - extent, point + extent, color, 5);
            draw.AddText(point - new Vector2(ImGui.CalcTextSize(spot.Name).X / 2, em), ImGui.GetColorU32(ImGuiCol.Text), spot.Name);
            draw.AddText(point - new Vector2(ImGui.CalcTextSize(rate).X / 2, 0), ImGui.GetColorU32(ImGuiCol.Text), rate);
        }
        ImGui.Dummy(size);
    }
}
