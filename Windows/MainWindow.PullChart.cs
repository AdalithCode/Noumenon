using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record TimedPull(DateTime Visit, int Number, TimeSpan Duration, DutyPullOutcome Outcome);

    private sealed class PullChart
    {
        public readonly List<TimedPull> Pulls = new();
        public TimeSpan Longest { get; private set; }
        public int Skipped { get; private set; }
        public int Page;
        public bool ShowPulls;

        public PullChart(List<DutyRecord> visits, bool noClears)
        {
            ShowPulls = noClears || DutyClassification.DutyType(visits[0]) is "Savage Raids" or "Ultimate Raids";
            foreach (var visit in visits)
            foreach (var pull in visit.Pulls)
            {
                if (pull.Started is not { } start || pull.Ended is not { } end || end <= start ||
                    pull.Outcome == DutyPullOutcome.InProgress)
                {
                    Skipped++;
                    continue;
                }

                var duration = end - start;
                Pulls.Add(new(visit.Timestamp, pull.Number, duration, pull.Outcome));
                if (duration > Longest) Longest = duration;
            }
        }
    }

    private static void DrawPullMarker(Vector2 center, float radius, DutyPullOutcome outcome, uint color)
    {
        var draw = ImGui.GetWindowDrawList();
        var corner = new Vector2(radius);
        if (outcome == DutyPullOutcome.Wipe)
        {
            draw.AddLine(center - corner, center + corner, color, 1.5f);
            corner.Y = -radius;
            draw.AddLine(center - corner, center + corner, color, 1.5f);
        }
        else if (outcome == DutyPullOutcome.DutyCompleted)
            draw.AddCircleFilled(center, radius, color);
        else
            draw.AddRectFilled(center - corner, center + corner, color);
    }

    private static void DrawPullChart(PullChart chart)
    {
        const int pageSize = 100;
        var pulls = chart.Pulls;
        var end = pulls.Count - chart.Page * pageSize;
        var first = Math.Max(0, end - pageSize);
        if (pulls.Count > pageSize)
        {
            ImGui.BeginDisabled(first == 0);
            if (ImGui.SmallButton("Earlier")) chart.Page++;
            ImGui.EndDisabled();
            ImGui.SameLine();
            ImGui.BeginDisabled(chart.Page == 0);
            if (ImGui.SmallButton("Later")) chart.Page--;
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        ImGui.TextWrapped($"Pulls {first + 1}–{end} of {pulls.Count}  ·  Longest {DeathTime(chart.Longest)}" +
            (chart.Skipped == 0 ? "" : $"  ·  {chart.Skipped} untimed"));
        var other = ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
        void Legend(string label, Vector4 color, DutyPullOutcome outcome)
        {
            var size = ImGui.GetTextLineHeight();
            var center = ImGui.GetCursorScreenPos() + new Vector2(size / 2);
            DrawPullMarker(center, size * 0.32f, outcome, ImGui.GetColorU32(color));
            ImGui.Dummy(new(size));
            ImGui.SameLine(0, 3);
            ImGui.TextUnformatted(label);
        }
        Legend("Wipe", LowOutcome, DutyPullOutcome.Wipe);
        ImGui.SameLine();
        Legend("Clear", HighOutcome, DutyPullOutcome.DutyCompleted);
        ImGui.SameLine();
        Legend("Other", other, DutyPullOutcome.Interrupted);
        var line = ImGui.GetTextLineHeight();
        var pos = ImGui.GetCursorScreenPos();
        var avail = ImGui.GetContentRegionAvail();
        var height = Math.Clamp(avail.Y - line * 2, line * 5, line * 16);
        var left = pos.X + ImGui.CalcTextSize(DeathTime(chart.Longest)).X + 10;
        var right = pos.X + avail.X - 4;
        if (right <= left) return;
        var draw = ImGui.GetWindowDrawList();
        var text = ImGui.GetColorU32(ImGuiCol.Text);
        var bottom = pos.Y + height + line;
        DrawChartAxis(left, right, bottom, height, tick => DeathTime(chart.Longest * (tick / 4.0)));
        var step = (right - left) / (end - first);
        var width = Math.Min(32, step * 0.82f);
        for (var i = first; i < end; i++)
        {
            var pull = pulls[i];
            var x = left + (i - first) * step;
            var center = x + step / 2;
            var color = pull.Outcome switch
            {
                DutyPullOutcome.Wipe => LowOutcome,
                DutyPullOutcome.DutyCompleted => HighOutcome,
                _ => other
            };
            var bar = Math.Max(1, height * (float)(pull.Duration / chart.Longest));
            draw.AddRectFilled(new(center - width / 2, bottom - bar), new(center + width / 2, bottom), ImGui.GetColorU32(color));
            var radius = Math.Min(line * 0.23f, step * 0.31f);
            DrawPullMarker(new(center, bottom - bar - line * 0.48f), radius, pull.Outcome, text);
            if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(new(x, pos.Y), new(x + step, bottom)))
                ImGui.SetTooltip($"Recorded #{i + 1}  ·  {pull.Visit:yyyy-MM-dd HH:mm}  ·  Pull {pull.Number}\n{DeathTime(pull.Duration)}  ·  {PullOutcomeLabel(pull.Outcome)}");
        }
        var stride = Math.Max(1, (int)Math.Ceiling((ImGui.CalcTextSize($"#{end}").X + 16) / step));
        for (var i = first; i < end; i += stride)
        {
            var label = $"#{i + 1}";
            var x = left + (i - first + 0.5f) * step - ImGui.CalcTextSize(label).X / 2;
            draw.AddText(new(x, bottom + 3), text, label);
        }
        ImGui.Dummy(new(avail.X, height + line * 2 + 3));
    }
}
