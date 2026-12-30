using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using Noumenon.Storage;
using Lumina.Excel.Sheets;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record PlayDay(string Number, string Duration, string Compact, string Tooltip, string CalendarTip, long Time, long? Week);
    private sealed record PlayMonth(DateOnly Start, string Title, string Summary, PlayDay[] Days, long Peak, long WeekPeak);
    private PersonalHistory? calendarData;
    private DateOnly firstPlayDay, lastPlayMonth;
    private PlayMonth? playMonth;

    private static DateOnly MonthStart(DateOnly date) => new(date.Year, date.Month, 1);

    private static PlayMonth BuildPlayMonth(PersonalHistory history, DateOnly month, DateOnly first, DateOnly today)
    {
        var format = CultureInfo.InvariantCulture;
        var days = new PlayDay[DateTime.DaysInMonth(month.Year, month.Month)];
        long sum = 0, peak = 0, weekPeak = 0;
        var played = 0;
        var busiest = month;
        for (var i = 0; i < days.Length; i++)
        {
            var date = month.AddDays(i);
            var ms = history.Days.GetValueOrDefault(date);
            if (ms > 0) played++;
            sum += ms;
            if (ms > peak) { peak = ms; busiest = date; }

            long? week = null;
            if (date <= today && date.DayNumber - first.DayNumber >= 6)
            {
                long total = 0;
                for (var j = 0; j < 7; j++) total += history.Days.GetValueOrDefault(date.AddDays(-j));
                week = total;
                weekPeak = Math.Max(weekPeak, total);
            }

            var time = TimeSpan.FromMilliseconds(ms);
            var duration = ms == 0 ? "" : ms < 60000 ? "<1m" : ms < 3600000 ? $"{time.Minutes}m" :
                $"{(int)time.TotalHours}h {time.Minutes}m";
            var compact = ms < 60000 ? duration : $"{(int)time.TotalHours}:{time.Minutes:00}";
            var tip = date.ToString("ddd, MMM d, yyyy", format) + "\n" +
                (ms > 0 ? Played(ms) : "No recorded time");
            if (week.HasValue)
                tip += $"\n{date.AddDays(-6).ToString("MMM d", format)} – {date.ToString("MMM d", format)}   {Played(week.Value)}";
            days[i] = new((i + 1).ToString(format), duration, compact, tip,
                ms > 0 ? tip + "\nClick for Daily Recap" : tip, ms, week);
        }
        var summary = played == 0 ? "No playtime recorded this month." :
            $"{PersonalTime(sum)} played  ·  {played} {(played == 1 ? "day" : "days")}  ·  {PersonalTime(sum / played)} per day played  ·  Busiest  {busiest.ToString("MMM d", format)} ({PersonalTime(peak)})";
        return new(month, month.ToString("MMMM yyyy", format), summary, days, peak, weekPeak);
    }

    private void DrawPlaytimeCalendar(ActivityClock clock)
    {
        if (DrawLifetimeSnapshot(clock) is not { } history) return;
        if (history.Days.Count == 0)
        {
            ImGui.TextWrapped("No playtime recorded yet. Refresh after playing for a bit.");
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        if (calendarData != history)
        {
            var followLatest = playMonth == null || playMonth.Start == lastPlayMonth;
            calendarData = history;
            firstPlayDay = history.Days.Keys.Min();
            lastPlayMonth = MonthStart(history.Days.Keys.Max());
            var selected = followLatest ? lastPlayMonth : playMonth!.Start;
            if (selected < MonthStart(firstPlayDay) || selected > lastPlayMonth) selected = lastPlayMonth;
            playMonth = BuildPlayMonth(history, selected, firstPlayDay, today);
        }

        var month = playMonth!.Start;
        ImGui.BeginDisabled(month <= MonthStart(firstPlayDay));
        if (ImGui.ArrowButton("PreviousMonth", ImGuiDir.Left)) month = month.AddMonths(-1);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(month >= lastPlayMonth);
        if (ImGui.ArrowButton("NextMonth", ImGuiDir.Right)) month = month.AddMonths(1);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (month != lastPlayMonth)
        {
            if (ImGui.SmallButton("Latest")) month = lastPlayMonth;
            ImGui.SameLine();
        }
        if (month != playMonth.Start) playMonth = BuildPlayMonth(history, month, firstPlayDay, today);
        ImGui.AlignTextToFramePadding();
        DrawSectionHeading(playMonth.Title);
        ImGui.TextWrapped(playMonth.Summary);
        ImGui.Spacing();
        DrawPlayDays(playMonth, today, clock);
        DrawPlayTrend(playMonth);
    }

    private void DrawPlayDays(PlayMonth month, DateOnly today, ActivityClock clock)
    {
        var line = ImGui.GetTextLineHeight();
        var offset = ((int)month.Start.DayOfWeek + 6) % 7;
        var rows = (offset + month.Days.Length + 6) / 7;
        var available = ImGui.GetContentRegionAvail();
        var step = available.X / 7;
        var compact = step - 7 < ImGui.CalcTextSize("23h 59m").X;
        var height = Math.Clamp((available.Y - line * 8) / rows, 2.45f * line, 4.2f * line);
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var muted = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var track = ChartTrackColor();
        var accent = WindowAppearance.Accent;
        for (var i = 0; i < 7; i++)
        {
            var label = CultureInfo.InvariantCulture.DateTimeFormat.AbbreviatedDayNames[(i + 1) % 7];
            draw.AddText(origin + new Vector2(step * (i + .5f) - ImGui.CalcTextSize(label).X / 2, 0), muted, label);
        }
        for (var i = 0; i < month.Days.Length; i++)
        {
            var day = month.Days[i];
            var date = month.Start.AddDays(i);
            var min = origin + new Vector2((i + offset) % 7 * step, line + 3 + (i + offset) / 7 * height);
            var max = min + new Vector2(step - 3, height - 3);
            var shade = day.Time == 0 ? 0 : .18f + .82f * MathF.Sqrt((float)day.Time / month.Peak);
            var bg = Vector4.Lerp(track, accent, shade);
            var ink = ImGui.GetColorU32(ImGuiCol.Text);
            if (day.Time > 0)
                ink = ImGui.GetColorU32(bg.X * .299f + bg.Y * .587f + bg.Z * .114f > .46f
                    ? new Vector4(.05f, .05f, .05f, 1) : Vector4.One);
            draw.AddRectFilled(min, max, ImGui.GetColorU32(bg), 4);
            var hover = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max);
            if (hover || date == today) draw.AddRect(min, max, ink, 4, ImDrawFlags.None, 2);
            draw.AddText(min + new Vector2(4, 1), day.Time > 0 ? ink : muted, day.Number);
            var label = compact ? day.Compact : day.Duration;
            var width = ImGui.CalcTextSize(label).X;
            if (width > 0 && width <= step - 5)
                draw.AddText(new(max.X - width - 2, max.Y - line - 1), ink, label);
            if (hover && date <= today)
            {
                ImGui.SetTooltip(day.CalendarTip);
                if (day.Time == 0) continue;
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) OpenDailyRecap(clock, date);
            }
        }
        ImGui.Dummy(new(available.X, line + 3 + rows * height));
    }

    private bool showDailyRecap, focusDailyRecap;
    private ActivityClock? recapClock;
    private DateOnly recapDate;
    private Task<ActivityDay>? recapQuery;
    private RecapPeriod[] recapPeriods = [];
    private string[] recapLabels = [];
    private int recapIndex;
    private bool recapHasWorld;
    private DashboardCard[] recapCards = [];
    private string[] recapPlaces = [], recapDurations = [], recapCounts = [];
    private static readonly string[] RecapActions = ["AFK", "Combat", "Queued", "GPose", "Jumps", "Sprints", "Teleports", "Commendations"];

    private void OpenDailyRecap(ActivityClock clock, DateOnly date)
    {
        recapClock = clock;
        recapDate = date;
        recapQuery = clock.ReadDay(date);
        recapPeriods = [];
        showDailyRecap = focusDailyRecap = true;
    }

    private void PrepareDailyRecap(ActivityDay day, ActivityClock clock)
    {
        var world = GameData != null && GameData.GetExcelSheet<World>().TryGetRow(clock.HomeWorld, out var home)
            ? home.Name.ExtractText() : null;
        recapHasWorld = !string.IsNullOrWhiteSpace(world);
        if (recapHasWorld)
            foreach (var duty in config.History.Records)
                if (duty.Completed && duty.RecorderName == clock.CharacterName && duty.RecorderWorld == world)
                    day.AddDuty(duty.Timestamp.ToUniversalTime().Ticks, 1, 0);

        recapPeriods = [day.Total, .. day.Sessions.Values.Where(s => s.Play > 0).OrderBy(s => s.Start)];
        var count = recapPeriods.Length - 1;
        recapLabels = new string[count + 1];
        recapLabels[0] = $"Full Day  ·  {count} {(count == 1 ? "session" : "sessions")}";
        for (var i = 1; i <= count; i++)
        {
            var session = recapPeriods[i];
            var start = new DateTime(session.Start, DateTimeKind.Utc).ToLocalTime();
            var end = new DateTime(session.End, DateTimeKind.Utc).ToLocalTime();
            var until = session.End == day.End ? "Midnight" : end.ToString("h:mm tt");
            recapLabels[i] = $"{i}.  {start:h:mm tt} - {until}  ·  {PersonalTime(session.Play)}";
        }
        SelectRecapPeriod(0);
    }

    private void SelectRecapPeriod(int index)
    {
        recapIndex = index;
        var period = recapPeriods[index];
        recapCards = [
            new("Playtime", PersonalTime(period.Play), "Excludes loading screens."),
            new("Active", PersonalTime(period.Play - period.Away)),
            new("In Duties", PersonalTime(period.InDuty)),
            new("Completed", recapHasWorld ? $"{period.Clears:N0}" : "N/A", "Completed duties, including PvP losses, by duty start time.")
        ];
        recapCounts = [Played(period.Away), Played(period.Combat), Played(period.Queue), Played(period.GPose), $"{period.Jumps:N0}",
            $"{period.Sprints:N0}", $"{period.Teleports:N0}", $"{period.Commendations:N0}"];
        var places = period.Zones.OrderByDescending(p => p.Value).Take(7).ToArray();
        recapPlaces = places.Select(p =>
        {
            var name = GameData != null && GameData.GetExcelSheet<TerritoryType>().TryGetRow(p.Key, out var area)
                ? area.PlaceName.ValueNullable?.Name.ExtractText() : null;
            return string.IsNullOrWhiteSpace(name) ? $"Zone {p.Key}" : PersonalDisplayName(name);
        }).ToArray();
        recapDurations = places.Select(p => Played(p.Value)).ToArray();
    }

    private void DrawDailyRecap()
    {
        if (!showDailyRecap) return;
        if (config.AnonymousMode || recapClock == null || recapQuery == null ||
            recapClock != (config.TrackPersonalActivity ? Personal?.Clock : Personal?.SavedClock()))
        {
            showDailyRecap = false;
            return;
        }
        var em = ImGui.GetFontSize();
        ImGui.SetNextWindowSize(Vector2.Min(new(52 * em, 28 * em), ImGui.GetMainViewport().WorkSize * .95f), ImGuiCond.FirstUseEver);
        if (focusDailyRecap)
        {
            ImGui.SetNextWindowFocus();
            focusDailyRecap = false;
        }
        var visible = ImGui.Begin("Daily Recap###NoumenonDailyRecap", ref showDailyRecap, ImGuiWindowFlags.NoCollapse);
        try
        {
            if (!visible) return;
            DrawSectionHeading(recapDate.ToString("dddd, MMMM d, yyyy", CultureInfo.InvariantCulture));
            if (!recapQuery.IsCompleted) { ImGui.TextDisabled("Reading activity…"); return; }
            if (!recapQuery.IsCompletedSuccessfully)
            {
                ImGui.TextWrapped("Couldn't load this day.");
                if (ImGui.Button("Retry")) OpenDailyRecap(recapClock, recapDate);
                return;
            }
            if (recapPeriods.Length == 0) PrepareDailyRecap(recapQuery.Result, recapClock);
            if (recapPeriods.Length == 1) { ImGui.TextWrapped("No saved playtime for this day."); return; }
            var selected = recapIndex;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.Combo("##RecapSession", ref selected, recapLabels, recapLabels.Length)) SelectRecapPeriod(selected);
            var narrow = ImGui.GetContentRegionAvail().X < 43 * em;
            ImGui.Spacing();
            DrawDashboardCards("RecapStats", recapCards, ImGui.GetContentRegionAvail().X < 48 * em);
            ImGui.Spacing();
            if (!narrow && ImGui.BeginTable("RecapPanels", 3, ImGuiTableFlags.SizingStretchSame))
            {
                try
                {
                    ImGui.TableSetupColumn("Activity", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableSetupColumn("##Gap", ImGuiTableColumnFlags.WidthFixed, 1.3f * em);
                    ImGui.TableSetupColumn("Locations", ImGuiTableColumnFlags.WidthStretch);
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    DrawCounterList("Activity", RecapActions, recapCounts);
                    ImGui.TableSetColumnIndex(2);
                    DrawCounterList("Top Locations", recapPlaces, recapDurations);
                }
                finally { ImGui.EndTable(); }
            }
            else
            {
                DrawCounterList("Activity", RecapActions, recapCounts);
                DrawCounterList("Top Locations", recapPlaces, recapDurations);
            }
            ImGui.Spacing();
            ImGui.TextWrapped("Completed duties and commendations use duty start times.");
            if (recapPeriods[recapIndex].Estimated) ImGui.TextWrapped("Some activity is estimated because a stay crossed midnight.");
        }
        finally { ImGui.End(); }
    }

    private static void DrawPlayTrend(PlayMonth month)
    {
        DrawSectionHeading("7-Day Playtime");
        if (month.WeekPeak == 0)
        {
            ImGui.TextWrapped(month.Peak == 0 ? "No recorded time in these weeks." : "The trend starts seven days after your first recorded day.");
            return;
        }
        var line = ImGui.GetTextLineHeight();
        var available = ImGui.GetContentRegionAvail();
        var height = Math.Clamp(available.Y - line * 1.7f, line * 2.5f, line * 6);
        var origin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var text = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var accent = ImGui.GetColorU32(WindowAppearance.Accent);
        var peak = PersonalTime(month.WeekPeak);
        var left = origin.X + ImGui.CalcTextSize(peak).X + 10;
        var step = Math.Max(1, available.X + origin.X - left - line) / (month.Days.Length - 1);
        var baseline = origin.Y + height;
        draw.AddText(origin, text, peak);
        draw.AddText(new(origin.X, baseline - line), text, "0h");
        draw.AddLine(new(left, baseline), new(left + step * (month.Days.Length - 1), baseline), text);
        Vector2? previous = null;
        for (var i = 0; i < month.Days.Length; i++)
        {
            var day = month.Days[i];
            var x = left + i * step;
            if ((i % 7 == 0 && i < 28) || i == month.Days.Length - 1)
                draw.AddText(new(x - ImGui.CalcTextSize(day.Number).X / 2, baseline + 2), text, day.Number);
            if (day.Week is not long week) continue;
            var point = new Vector2(x, baseline - (height - 3) * week / month.WeekPeak);
            if (previous.HasValue) draw.AddLine(previous.Value, point, accent, 2);
            var hover = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(new(x - step / 2, origin.Y), new(x + step / 2, baseline));
            draw.AddCircleFilled(point, hover ? 4 : 2, accent);
            if (hover) ImGui.SetTooltip(day.Tooltip);
            previous = point;
        }
        ImGui.Dummy(new(available.X, height + line + 3));
    }
}
