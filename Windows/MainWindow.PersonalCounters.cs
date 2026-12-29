using System.Numerics;
using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using Noumenon.Storage;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record CounterSnapshot(PersonalHistory? History, long Elapsed, int Jumps, long Commendations,
        DashboardCard[] Highlights, string[] Actions, string[] Distances, bool HasDistance, float FootShare, string FootLabel, string MountedLabel);

    private CounterSnapshot? counterSnapshot;
    private static readonly string[] ActionLabels = ["Mounts", "Returns", "Meals", "Job Changes", "Deaths Outside Duties"];
    private static readonly string[] DistanceLabels = ["Total Distance", "On Foot", "Mounted", "Flying"];

    private static CounterSnapshot BuildCounters(PersonalHistory? history, in ActivityTotals t, long commendations)
    {
        var total = t.OnFootDistance + t.MountedDistance;
        var footShare = total > 0 ? (float)(t.OnFootDistance / total) : 0;
        var footLabel = $"On Foot  {TimeShareLabel(footShare)}";
        var mountedLabel = $"Mounted  {TimeShareLabel(1 - footShare)}";
        return new(history, t.Play + t.Loading, t.Jumps, commendations,
            [
                new("Jumps", $"{t.Jumps:N0}", "Jumps detected while tracking was on."),
                new("Sprints", $"{t.Sprints:N0}", "Counted when Sprint becomes active."),
                new("Teleports", $"{t.Teleports:N0}", "Estimated from Teleport casts followed by a zone change. Returns are separate."),
                new("Commendations", $"{commendations:N0}", "Commendations observed during or shortly after a duty.")
            ],
            [$"{t.Mounts:N0}", $"{t.Returns:N0}", $"{t.Meals:N0}", $"{t.JobChanges:N0}", $"{t.Deaths:N0}"],
            [$"{total:N0}y", $"{t.OnFootDistance:N0}y", $"{t.MountedDistance:N0}y", $"{t.FlightDistance:N0}y"],
            total > 0, footShare, footLabel, mountedLabel);
    }

    private void DrawPersonalCounters(ActivityClock clock)
    {
        if (!TryGetPersonalPeriod(clock, out var history)) return;
        var t = history?.Total ?? clock.Total;
        var commendations = history?.Commendations ?? clock.Commendations;
        if (counterSnapshot is not { } cached || cached.History != history || cached.Elapsed != t.Play + t.Loading ||
            cached.Jumps != t.Jumps || cached.Commendations != commendations)
            counterSnapshot = BuildCounters(history, t, commendations);

        var snapshot = counterSnapshot;
        var em = ImGui.GetFontSize();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.Spacing();
        DrawDashboardCards("CounterCards", snapshot.Highlights, width < 48 * em);
        ImGui.Spacing();
        if (width >= 43 * em && ImGui.BeginTable("CounterPanels", 3, ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("##Gap", ImGuiTableColumnFlags.WidthFixed, 1.3f * em);
                ImGui.TableSetupColumn("Travel", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                DrawCounterList("Activity Counts", ActionLabels, snapshot.Actions);
                ImGui.TableSetColumnIndex(2);
                DrawPersonalDistance(snapshot);
            }
            finally { ImGui.EndTable(); }
        }
        else
        {
            DrawCounterList("Activity Counts", ActionLabels, snapshot.Actions);
            ImGui.Spacing();
            DrawPersonalDistance(snapshot);
        }
        ImGui.Spacing();
        ImGui.PushTextWrapPos();
        try { ImGui.TextDisabled("Action counts and distances are estimates. Mounted distance includes flying."); }
        finally { ImGui.PopTextWrapPos(); }
    }

    private static void DrawCounterList(string title, string[] labels, string[] values)
    {
        DrawSectionHeading(title);
        if (!ImGui.BeginTable(title, 2, ImGuiTableFlags.RowBg)) return;
        try
        {
            ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Total", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 7);
            for (var i = 0; i < labels.Length; i++)
            {
                ImGui.TableNextColumn();
                ImGui.TextWrapped(labels[i]);
                ImGui.TableNextColumn();
                var padding = ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(values[i]).X;
                if (padding > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + padding);
                ImGui.TextColored(WindowAppearance.Accent, values[i]);
            }
        }
        finally { ImGui.EndTable(); }
    }

    private static void DrawPersonalDistance(CounterSnapshot snapshot)
    {
        DrawCounterList("Distance Traveled", DistanceLabels, snapshot.Distances);
        ImGui.Spacing();
        if (snapshot.HasDistance)
        {
            var start = ImGui.GetCursorScreenPos();
            var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * .65f);
            var split = start.X + size.X * snapshot.FootShare;
            var draw = ImGui.GetWindowDrawList();
            if (snapshot.FootShare > 0) draw.AddRectFilled(start, new(split, start.Y + size.Y), ChartSeriesColor(0));
            if (snapshot.FootShare < 1) draw.AddRectFilled(new(split, start.Y), start + size, ChartSeriesColor(1));
            ImGui.Dummy(size);
            ChartMarker(ChartSeriesColor(0));
            ImGui.TextUnformatted(snapshot.FootLabel);
            if (size.X > ImGui.CalcTextSize(snapshot.FootLabel).X + ImGui.CalcTextSize(snapshot.MountedLabel).X + 4 * ImGui.GetFontSize())
                ImGui.SameLine(0, ImGui.GetFontSize());
            ChartMarker(ChartSeriesColor(1));
            ImGui.TextUnformatted(snapshot.MountedLabel);
        }
        else ImGui.TextDisabled("No distance recorded yet.");
    }
}
