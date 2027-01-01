
using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using Noumenon.PvP;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private DutyAnalysisData? dutyAnalysisData;
        private (PlayerFilterKey Filters, bool FirstClears, bool JobBests)? dutyAnalysisFilterKey;
        private long dutyAnalysisHistoryVersion = -1;
        private int dutyAnalysisRecordCount = -1;
        private int dutyAnalysisDateIndex;

        private sealed record DutyCount(string Key, int Count);
        private sealed record WipeDistribution(string Scope, int Runs, int[] Counts);
        private sealed record DutyHeatmapCell(DayOfWeek Day, string TimePeriod, int Count, double AverageDuration,
            int PvpMatches, int PvpWins);
        private sealed record DutyAnalysisData(
            int TotalRuns, int CompletedDuties, TimeSpan? AverageFullRunTime, int JoinedInProgress,
            DutyCount[] MostCommon, List<DutyHeatmapCell> Heatmap)
        {
            public List<DutyAnalysisRow>? Rows { get; set; }
            public (int Column, bool Ascending)? Sort { get; set; }
            public List<DutyAnalysisRow>? SortedRows { get; set; }
            public string? JoinSummary { get; init; }
            public bool PveRunsOnly { get; init; }
            public PvpStatistics? PvpBaseline { get; set; }
            public double? PveWipes { get; init; }
            public double? PveCompletion { get; init; }
            public QueueTimeReport? QueueTimes { get; set; }
            public SpawnReport[]? Spawns { get; set; }
            public RepeatReport? Repeats { get; set; }
            public TimeComparison? Comparison { get; set; }
            public RouletteReport? Roulette { get; set; }
            public List<NpcComparison>? NpcTimes { get; set; }
            public QueueBreakdown? Queues { get; set; }
            public int ExcludedPlayers { get; set; }
            public List<DutyRecord> AllRuns { get; init; } = [];
            public DutyPage? Page { get; set; }
            public List<DutyRecord> FullRuns { get; init; } = new();
            public List<ActivityYear> Calendar { get; init; } = new();
            public readonly Dictionary<bool, MonthlyChart> Monthly = new();
            public List<TimeSlice> TimeByType { get; init; } = new();
            public DutyPerformance? Performance { get; set; }
            public ClearTimeDistribution? ClearTimes { get; set; }
            public WipeDistribution? WipesBeforeClear { get; set; }
        }

        private DutyAnalysisData? GetDutyAnalysisData()
        {
            var showFirstClears = IsTableColumnVisible("Duty Analysis", 31) || IsTableColumnVisible("Duty Analysis", 32);
            var showJobBests = IsTableColumnVisible("Duty Analysis", 33);
            var filterKey = (GetPlayerViewFilterKey(), showFirstClears, showJobBests);
            var now = DateTime.Now;
            var dateIndex = GetRollingDateIndex(now);
            if (dutyAnalysisData != null &&
                dutyAnalysisHistoryVersion == config.History.ChangeVersion &&
                dutyAnalysisRecordCount == config.History.Records.Count &&
                dutyAnalysisFilterKey == filterKey &&
                dutyAnalysisDateIndex == dateIndex)
                return dutyAnalysisData;

            var key = (filterKey, dateIndex, config.History.ChangeVersion, config.History.Records.Count);
            if (!PrepareResults(key, BuildDutyAnalysis(now, showFirstClears, showJobBests))) return null;
            dutyAnalysisFilterKey = filterKey;
            dutyAnalysisHistoryVersion = config.History.ChangeVersion;
            dutyAnalysisRecordCount = config.History.Records.Count;
            dutyAnalysisDateIndex = dateIndex;
            return dutyAnalysisData;
        }

        private IEnumerable<int> BuildDutyAnalysis(DateTime now, bool showFirstClears, bool showJobBests)
        {
            var allRuns = new List<DutyRecord>();
            var records = new List<DutyRecord>();
            var times = new Dictionary<string, (long Ticks, int Runs)>();
            var delays = new List<TimeSpan>();
            int joined = 0, cleared = 0, pveRuns = 0, pveClears = 0, scanned = 0;
            var chronological = true;
            foreach (var run in config.History.Records)
            {
                if (++scanned % 128 == 0) yield return 0;
                if (!MatchesDutyFilters(run, now) || !MatchesDutyPlayerFilters(run)) continue;
                allRuns.Add(run);
                if (run.TimeInDuty > TimeSpan.Zero)
                {
                    var type = DutyClassification.DisplayType(run);
                    var time = times.GetValueOrDefault(type);
                    times[type] = (checked(time.Ticks + run.TimeInDuty.Ticks), time.Runs + 1);
                }
                if (run.JoinedInProgress)
                {
                    joined++;
                    if (run.Completed) cleared++;
                    if (run.TimeBeforeJoining() is { } delay) delays.Add(delay);
                }
                if (run.DutyType != "PvP") pveRuns++;
                if (!run.Completed) continue;
                if (records.Count > 0 && run.Timestamp < records[^1].Timestamp) chronological = false;
                records.Add(run);
            }
            yield return 0;

            // Preserve chronological order for the calendar, heatmap and recent-run comparisons.
            if (!chronological) records = records.OrderBy(run => run.Timestamp).ToList();
            var fullRuns = new List<DutyRecord>();
            var duties = new Dictionary<string, int>();
            var cells = new Dictionary<(DayOfWeek Day, string Period), (int Runs, double Minutes, int Matches, int Wins)>();
            var years = new Dictionary<int, Dictionary<DateTime, int>>();
            double fullSeconds = 0, wipes = 0;
            var pveOnly = true;
            foreach (var run in records)
            {
                if (++scanned % 128 == 0) yield return 0;
                if (run.DutyType != "PvP")
                {
                    pveClears++;
                    wipes += run.WipeCount;
                }
                if (!run.JoinedInProgress)
                {
                    fullRuns.Add(run);
                    fullSeconds += run.TimeInDuty.TotalSeconds;
                    if (run.DutyType == "PvP") pveOnly = false;
                }
                duties[run.DutyName] = duties.GetValueOrDefault(run.DutyName) + 1;
                var day = run.Timestamp.Date;
                if (!years.TryGetValue(day.Year, out var days)) years[day.Year] = days = [];
                days[day] = days.GetValueOrDefault(day) + 1;

                var slot = (day.DayOfWeek, GetTimePeriod(run.Timestamp));
                var cell = cells.GetValueOrDefault(slot);
                cell.Runs++;
                cell.Minutes += run.TimeInDuty.TotalMinutes;
                if (HasRecordedPvpResult(run))
                {
                    cell.Matches++;
                    if (run.PvPPlacement == 1) cell.Wins++;
                }
                cells[slot] = cell;
            }
            yield return 0;
            var mostCommon = duties.Select(pair => new DutyCount(pair.Key, pair.Value))
                .OrderByDescending(group => group.Count).ThenBy(group => group.Key).Take(5).ToArray();
            var heatmap = cells.Select(pair => new DutyHeatmapCell(pair.Key.Day, pair.Key.Period,
                pair.Value.Runs, pair.Value.Minutes / pair.Value.Runs, pair.Value.Matches, pair.Value.Wins)).ToList();
            string? joinSummary = null;
            if (joined > 0)
            {
                joinSummary = $"Completed {cleared:N0} of {joined:N0} runs joined in progress ({(double)cleared / joined:P1}).";
                if (delays.Count > 0)
                {
                    var average = TimeSpan.FromSeconds(delays.Average(d => d.TotalSeconds));
                    joinSummary += $"\nAverage time before you joined: {FormatDuration(average)} ({delays.Count:N0} runs with timing data).";
                }
            }
            foreach (var step in RefreshLifetimeEncounters()) yield return step;
            var timeByType = times.Select(pair => new TimeSlice(pair.Key, TimeSpan.FromTicks(pair.Value.Ticks), pair.Value.Runs))
                .OrderByDescending(row => row.Time).ThenBy(row => row.Type).ToList();
            yield return 0;
            var data = new DutyAnalysisData(
                allRuns.Count, records.Count,
                fullRuns.Count == 0 ? null : TimeSpan.FromSeconds(fullSeconds / fullRuns.Count),
                joined, mostCommon, heatmap)
            {
                JoinSummary = joinSummary,
                PveWipes = pveClears == 0 ? null : wipes / pveClears,
                PveCompletion = pveRuns == 0 ? null : 100d * pveClears / pveRuns,
                AllRuns = allRuns,
                FullRuns = fullRuns,
                PveRunsOnly = pveOnly,
                TimeByType = timeByType,
                Calendar = years.Select(pair => new ActivityYear(pair.Key, pair.Value.Values.Sum(), pair.Value)).ToList()
            };
            // Charts also display the exclusion count, so prepare the table in this case.
            if (excludeFrequentPlayers)
                foreach (var step in BuildDutyAnalysisRows(data, showFirstClears, showJobBests)) yield return step;
            dutyAnalysisData = data;
        }

        private string? dutyAnalysisCategory;
        private static readonly string[] HeatmapChoices = ["Duty Count", "Average Duration", "PvP Win Rate"];
        private static readonly string[] PveHeatmapChoices = HeatmapChoices[..2];
        private static readonly string[] DutyAnalysisCategories = ["Overview", "By duty", "Duty types", "Queue Groups", "Activity", "Calendar", "Time Investment", "Clear Times", "Clear Time Trends", "Wipes Before Clear"];

        private static readonly string[] PvpAnalysisCategories = DutyAnalysisCategories
            .Where(title => title is not ("Clear Times" or "Clear Time Trends" or "Wipes Before Clear")).ToArray();

        private static readonly string[] SingleTypeAnalysis = DutyAnalysisCategories.Where(page => page != "Time Investment").ToArray();
        private static readonly string[] SingleModeAnalysis = PvpAnalysisCategories.Where(page => page != "Time Investment").ToArray();

        private bool SingleDutyType => activity == Activity.Deep ||
            (activityDetail != null && activity is Activity.Pvp or Activity.Standard or Activity.HighEnd);

        private static readonly string[] NpcAnalysisPages = DutyAnalysisCategories
            .Select(page => page == "Queue Groups" ? "NPC vs. Players" : page).ToArray();

        private static readonly string[] RouletteAnalysisPages = ["Overview", "Roulette Results", "Queue Times", .. DutyAnalysisCategories[1..]];

        private static readonly string[] AllPvpPages = ["Overview", "Frontline Spawns", .. PvpAnalysisCategories[1..]];
        private static readonly string[] FrontlinePages = ["Overview", "Frontline Spawns", .. SingleModeAnalysis[1..]];

        private string[] AnalysisPages => activity == Activity.Roulettes ? RouletteAnalysisPages :
            activity == Activity.Npc ? NpcAnalysisPages : PvpOnly
            ? activityDetail == nameof(PvpMode.Frontline) ? FrontlinePages : SingleDutyType ? SingleModeAnalysis : AllPvpPages
            : SingleDutyType ? SingleTypeAnalysis : DutyAnalysisCategories;

        private string AnalysisLabel(string page) => page switch
        {
            "By duty" when PvpOnly => "By Map",
            "Duty types" when SingleDutyType => "Monthly Activity",
            "Duty types" when PvpOnly => "PvP Modes",
            _ => page
        };

        private DashboardCard CombatSummary(DutyAnalysisData data)
        {
            if (!PvpOnly)
                return new("Wipes / PvE duty", data.PveWipes?.ToString("F2") ?? "N/A", "Completed PvE duties only.");
            var matches = data.Heatmap.Sum(cell => cell.PvpMatches);
            var wins = data.Heatmap.Sum(cell => cell.PvpWins);
            return new($"Win rate ({wins}/{matches})", matches > 0 ? $"{100d * wins / matches:0.#}%" : "N/A",
                "Only matches with a known result count. First place counts as a Frontline win.");
        }

        private void DrawDutyAnalysisTab()
        {
            var data = GetDutyAnalysisData();
            if (data == null) return;
            try
            {
                if (!ImGui.BeginChild("DutyAnalysisContent", Vector2.Zero, false)) return;
                if (selectedDutyPage != null)
                {
                    DrawDutyPage(data, selectedDutyPage);
                    return;
                }
                if (dutyAnalysisCategory != "Queue Groups") DrawExcludedCount(data.ExcludedPlayers);
                if (data.TotalRuns == 0)
                {
                    DrawSectionHeading(PvpOnly ? "Stats by Map" : "Stats by Duty");
                    DrawColumnsButton("Duty Analysis");
                    DrawEmptyHistory(null);
                    return;
                }
                DrawDashboardCards("DutyAnalysis",
                [
                    new($"Completed ({data.CompletedDuties}/{data.TotalRuns})", $"{100.0 * data.CompletedDuties / data.TotalRuns:0.#}%",
                        PveOnly ? "Completed runs out of all recorded runs." :
                        "Completed runs out of all recorded runs. PvP losses count as completed matches."),
                    new("Average time", data.AverageFullRunTime.HasValue ? FormatDuration(data.AverageFullRunTime.Value) : "N/A", "Completed runs entered from the start."),
                    CombatSummary(data),
                    new("Joined in progress", data.JoinedInProgress.ToString("N0"), data.JoinSummary)
                ]);
                ImGui.Spacing();
                dutyAnalysisCategory = DrawCategoryPage("DutyAnalysis", AnalysisPages, dutyAnalysisCategory, title =>
                {
                    if (title == "Frontline Spawns")
                    {
                        DrawFrontlineSpawns(data);
                        return;
                    }
                    if (title == "Queue Times")
                    {
                        DrawQueueTimes(data);
                        return;
                    }
                    if (title == "Roulette Results")
                    {
                        DrawRouletteResults(data);
                        return;
                    }
                    if (title == "Queue Groups")
                    {
                        DrawQueueGroups(data);
                        return;
                    }
                    if (title == "Duty types")
                    {
                        DrawMonthlyDuties(data);
                        return;
                    }
                    if (title == "Time Investment")
                    {
                        DrawTimeInvestment(data.TimeByType);
                        return;
                    }
                    if (title == "By duty")
                    {
                        DrawDutySpecificDetails(data);
                        return;
                    }
                    if (data.CompletedDuties == 0)
                    {
                        DrawEmptyHistory(true);
                        return;
                    }
                    switch (title)
                    {
                        case "NPC vs. Players": DrawNpcTimes(data); break;
                        case "Overview": DrawCommonDuties(data); break;
                        case "Calendar": DrawActivityCalendar(data.Calendar); break;
                        case "Activity":
                            DrawDutiesHeatmap(data.Heatmap);
                            ImGui.Spacing();
                            ImGui.Separator();
                            ImGui.Spacing();
                            DrawRecentPerformance(data);
                            break;
                        case "Clear Times": DrawClearTimeDistribution(data); break;
                        case "Clear Time Trends": DrawClearTimeTrends(data); break;
                        case "Wipes Before Clear": DrawWipesBeforeClear(data); break;
                    }
                }, AnalysisLabel);
            }
            finally { ImGui.EndChild(); }
        }

        private sealed record TimeSlice(string Type, TimeSpan Time, int Runs = 0, string? Hint = null, bool Other = false);

        private void DrawTimeInvestment(List<TimeSlice> rows)
        {
            DrawSectionHeading("Time Investment");
            if (rows.Count == 0)
            {
                DrawEmptyResults("No recorded time", "This chart needs a run with a recorded duration.");
                return;
            }
            var total = TimeSpan.FromTicks(rows.Sum(row => row.Time.Ticks));
            var runs = rows.Sum(row => row.Runs);
            ImGui.TextWrapped($"{FormatMilestoneDuration(total)} across {runs} {(runs == 1 ? "run" : "runs")}  ·  Includes incomplete duties");
            ImGui.Spacing();

            DrawTimeDistribution(rows, total);
        }

        private static string TimeShareLabel(double share) =>
            share is > 0 and < .001 ? "<0.1%" : share is > .999 and < 1 ? ">99.9%" : $"{share:0.#%}";

        private bool DrawTimeDistribution(List<TimeSlice> rows, TimeSpan total, string? category = null)
        {
            uint Color(int i) => category == null ? DutyTypeColor(rows[i].Type) :
                rows[i].Other ? ImGui.GetColorU32(ImGuiCol.TextDisabled) : ChartSeriesColor(i);
            var line = ImGui.GetTextLineHeight();
            var available = ImGui.GetContentRegionAvail();
            var diameter = Math.Min(line * 15, Math.Min(available.X * 0.39f, available.Y - 6));
            var beside = available.X >= line * 42;
            if (!beside)
            {
                var rowHeight = line + 2 * ImGui.GetStyle().CellPadding.Y;
                var space = available.Y - rowHeight * (rows.Count + 1) - 2 * line;
                diameter = Math.Min(diameter, Math.Min(space, line * 10));
            }
            diameter = Math.Max(line * 5, diameter);
            var center = ImGui.GetCursorScreenPos() + new Vector2(diameter / 2);
            var draw = ImGui.GetWindowDrawList();
            var angle = -MathF.PI / 2;
            var thickness = diameter * 0.14f;
            var radius = (diameter - thickness) / 2;
            var mouse = ImGui.GetMousePos() - center;
            var onRing = ImGui.IsWindowHovered() && Math.Abs(mouse.Length() - radius) <= thickness / 2;
            var direction = MathF.Atan2(mouse.Y, mouse.X);
            if (direction < angle) direction += MathF.Tau;
            var expandOther = false;
            void ShowTime(TimeSlice row)
            {
                var hint = category == null ? "  ·  " + RunCount(row.Runs) : row.Hint;
                if (row.Other)
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) expandOther = true;
                    hint = "\nClick to see the full breakdown.";
                }
                ImGui.SetTooltip($"{row.Type}{hint}\n{FormatMilestoneDuration(row.Time)} of {FormatMilestoneDuration(total)}  ({TimeShareLabel(row.Time.TotalSeconds / total.TotalSeconds)})");
            }
            for (var i = 0; i < rows.Count; i++)
            {
                var arc = MathF.Tau * (float)(rows[i].Time.TotalSeconds / total.TotalSeconds);
                var gap = rows.Count == 1 ? 0 : Math.Min(arc * 0.12f, 1 / radius);
                draw.PathArcTo(center, radius, angle + gap, angle + arc - gap, Math.Max(2, (int)(arc * 24)));
                draw.PathStroke(Color(i), ImDrawFlags.None, thickness);
                if (onRing && direction >= angle && direction < angle + arc) ShowTime(rows[i]);
                angle += arc;
            }
            var duration = total.TotalDays >= 1 ? FormatMilestoneDuration(total) : FormatDuration(total);
            if (ImGui.CalcTextSize(duration).X > diameter * .65f)
                duration = total.TotalDays >= 1 ? $"{total.TotalDays:0.#}d" :
                    total.TotalHours >= 1 ? $"{total.TotalHours:0.#}h" :
                    total.TotalMinutes >= 1 ? $"{total.TotalMinutes:0.#}m" : $"{total.TotalSeconds:0.#}s";
            draw.AddText(center - ImGui.CalcTextSize(duration) / 2, ImGui.GetColorU32(ImGuiCol.Text), duration);
            ImGui.Dummy(new Vector2(diameter));
            if (beside) ImGui.SameLine(0, line);
            if (!BeginStyledTable(category == null ? "TimeInvestment" : "PersonalDistribution", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp)) return expandOther;
            try
            {
                ImGui.TableSetupColumn(category ?? "Duty type", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableSetupColumn("Share", ImGuiTableColumnFlags.WidthFixed);
                ImGui.TableHeadersRow();
                for (var i = 0; i < rows.Count; i++)
                {
                    var row = rows[i];
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ChartMarker(Color(i));
                    if (row.Other)
                    {
                        ImGui.PushStyleColor(ImGuiCol.Text, WindowAppearance.Accent);
                        if (ImGui.Selectable(row.Type + "  >", false, ImGuiSelectableFlags.SpanAllColumns))
                            expandOther = true;
                        ImGui.PopStyleColor();
                    }
                    else ImGui.TextWrapped(row.Type);
                    if (ImGui.IsItemHovered()) ShowTime(row);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(FormatMilestoneDuration(row.Time));
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(TimeShareLabel(row.Time.TotalSeconds / total.TotalSeconds));
                }
            }
            finally { EndStyledTable(); }
            return expandOther;
        }

        private sealed record ActivityYear(int Year, int Clears, Dictionary<DateTime, int> Days);
        private int? calendarYear;

        private void DrawActivityCalendar(List<ActivityYear> years)
        {
            DrawSectionHeading("Activity Calendar");
            var index = years.FindIndex(year => year.Year == calendarYear);
            if (index < 0) index = years.Count - 1;
            if (years.Count > 1)
            {
                ImGui.BeginDisabled(index == 0);
                if (ImGui.ArrowButton("PreviousYear", ImGuiDir.Left)) calendarYear = years[--index].Year;
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.BeginDisabled(index == years.Count - 1);
                if (ImGui.ArrowButton("NextYear", ImGuiDir.Right)) calendarYear = years[++index].Year;
                ImGui.EndDisabled();
                ImGui.SameLine();
            }
            var year = years[index];
            var peak = year.Days.MaxBy(day => day.Value);
            var dateFormat = System.Globalization.CultureInfo.InvariantCulture;
            var clears = year.Clears == 1 ? "clear" : "clears";
            var days = year.Days.Count == 1 ? "active day" : "active days";
            ImGui.TextWrapped($"{year.Year}  ·  {year.Clears} {clears}  ·  {year.Days.Count} {days}  ·  Busiest day {peak.Key.ToString("MMM d", dateFormat)} ({peak.Value})");
            ImGui.Spacing();

            var draw = ImGui.GetWindowDrawList();
            var text = ImGui.GetColorU32(ImGuiCol.Text);
            var line = ImGui.GetTextLineHeight();
            var available = ImGui.GetContentRegionAvail();
            var labelWidth = ImGui.CalcTextSize("Wed").X + 8;
            var countSize = ImGui.CalcTextSize(peak.Value.ToString());
            var months = available.X - labelWidth >= 54 * (Math.Max(countSize.X, line) + 2) ? 12 : 6;
            var sections = 12 / months;
            var width = (available.X - labelWidth) / (months == 12 ? 54 : 28);
            var height = (available.Y - line * 2 - sections * (line + 10)) / (7 * sections);
            var size = MathF.Floor(Math.Clamp(Math.Min(width, height), 5, line * 1.9f));
            var square = new Vector2(size - (size >= 10 ? 2 : 1));
            var empty = ChartTrackColor();
            var accent = WindowAppearance.Accent;
            uint Shade(int count) => ImGui.GetColorU32(Vector4.Lerp(empty, accent,
                count == 0 ? 0 : 0.25f + 0.75f * MathF.Sqrt((float)count / peak.Value)));

            var start = ImGui.GetCursorScreenPos();
            var today = DateTime.Today;
            var first = selectedTimeRange == 4 ? customStartDate.Date : RollingDateCutoff(DateTime.Now)?.Date ?? DateTime.MinValue;
            var last = selectedTimeRange == 4 && customEndDate.Date < today ? customEndDate.Date : today;
            for (var month = 1; month <= 12; month += months)
            {
                var from = new DateTime(year.Year, month, 1);
                var offset = ((int)from.DayOfWeek + 6) % 7;
                var origin = start + new Vector2(labelWidth, line + 4);
                for (var row = 0; row < 7; row += 2)
                    draw.AddText(new Vector2(start.X, origin.Y + row * size + (size - line) / 2),
                        text, dateFormat.DateTimeFormat.AbbreviatedDayNames[(row + 1) % 7]);

                var endMonth = month + months - 1;
                var end = new DateTime(year.Year, endMonth, DateTime.DaysInMonth(year.Year, endMonth));
                for (var day = 0; day <= (end - from).Days; day++)
                {
                    var date = from.AddDays(day);
                    var pos = origin + new Vector2((day + offset) / 7 * size, (day + offset) % 7 * size);
                    if (date.Day == 1)
                        draw.AddText(new Vector2(pos.X, start.Y), text, date.ToString("MMM", dateFormat));
                    if (date < first || date > last) continue;
                    var count = year.Days.GetValueOrDefault(date);
                    draw.AddRectFilled(pos, pos + square, Shade(count), 2);
                    if (size >= line + 2 && count > 0)
                    {
                        var label = count.ToString();
                        var labelSize = ImGui.CalcTextSize(label);
                        if (labelSize.X <= square.X)
                            draw.AddText(pos + (square - labelSize) / 2, text, label);
                    }
                    if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(pos, pos + square))
                        ImGui.SetTooltip($"{date.ToString("MMM d, yyyy", dateFormat)} · {count} {(count == 1 ? "clear" : "clears")}");
                }
                start.Y += line + 10 + 7 * size;
            }
            ImGui.Dummy(new Vector2(0, start.Y - ImGui.GetCursorScreenPos().Y));
            ImGui.TextUnformatted("0 clears");
            var steps = Math.Min(4, peak.Value);
            for (var i = 0; i <= steps; i++)
            {
                ImGui.SameLine();
                var pos = ImGui.GetCursorScreenPos();
                draw.AddRectFilled(pos, pos + new Vector2(line), Shade((int)Math.Ceiling((double)peak.Value * i / steps)), 2);
                ImGui.Dummy(new Vector2(line));
            }
            ImGui.SameLine();
            ImGui.TextUnformatted($"{peak.Value} {(peak.Value == 1 ? "clear" : "clears")}");
        }

        private static WipeDistribution BuildWipeDistribution(List<DutyRecord> fullRuns)
        {
            var counts = new int[5];
            var duties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var run in fullRuns)
            {
                if (run.DutyType == "PvP" || run.WipeCount < 0) continue;
                counts[Math.Min(run.WipeCount, counts.Length - 1)]++;
                duties.Add(run.DutyName);
            }
            var scope = duties.Count == 1 ? duties.First() : $"{duties.Count} different duties";
            return new(scope, counts.Sum(), counts);
        }

        private void DrawWipesBeforeClear(DutyAnalysisData data)
        {
            DrawSectionHeading("Wipes Before Clear");
            var chart = data.WipesBeforeClear ??= BuildWipeDistribution(data.FullRuns);
            if (chart.Runs == 0)
            {
                DrawEmptyResults("No full PvE clears", "Wipes before clear only includes PvE duties you started and finished.");
                return;
            }

            var clears = chart.Runs == 1 ? "clear" : "clears";
            ImGui.TextWrapped($"{chart.Scope}  ·  {chart.Runs} PvE {clears} from the start");
            ImGui.Spacing();
            DrawClearDistribution("WipesBeforeClearChart", "Wipes", chart.Counts, chart.Runs,
                i => i == chart.Counts.Length - 1 ? $"{i}+" : i.ToString());
        }

        private void DrawCommonDuties(DutyAnalysisData data)
        {
            DrawSectionHeading(PvpOnly ? "Most Played Maps" : "Most Completed Duties");
            ImGui.TextWrapped($"Share of {data.CompletedDuties:N0} completed runs. Select a duty for details.");
            ImGui.Spacing();
            foreach (var duty in data.MostCommon)
            {
                DrawDashboardText(duty.Key);
                if (ImGui.IsItemClicked()) selectedDutyPage = duty.Key;
                DrawShareBar(duty.Count, data.CompletedDuties, duty.Count.ToString("N0"), duty.Key);
                if (ImGui.IsItemClicked()) selectedDutyPage = duty.Key;
                ImGui.Spacing();
            }
        }

        private static readonly Vector4 LowOutcome = new(0.90f, 0.62f, 0.07f, 1);
        private static readonly Vector4 HighOutcome = new(0.19f, 0.62f, 0.94f, 1);

        private static Vector4 HeatmapTextColor(Vector4 background)
        {
            static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            var luminance = 0.2126f * Linear(background.X) + 0.7152f * Linear(background.Y) + 0.0722f * Linear(background.Z);
            return luminance > 0.179f ? new Vector4(0, 0, 0, 1) : Vector4.One;
        }

        private void DrawDutiesHeatmap(List<DutyHeatmapCell> dutiesByDayAndTime)
        {
            DrawSectionHeading("Duties by Day and Time");
            ImGui.Separator();

            var heatmapMetric = PveOnly && selectedHeatmapMetric == 2 ? 0 : selectedHeatmapMetric;
            ImGui.Spacing();
            var metric = DrawViewPicker("Heatmap", PveOnly ? PveHeatmapChoices : HeatmapChoices, heatmapMetric);
            if (metric != heatmapMetric) selectedHeatmapMetric = heatmapMetric = metric;
            ImGui.Spacing();

            if (heatmapMetric == 2)
            {
                ChartMarker(ImGui.GetColorU32(LowOutcome));
                ImGui.TextUnformatted("Below 50%");
                if (ImGui.GetContentRegionAvail().X > ImGui.GetFontSize() * 15) ImGui.SameLine();
                ChartMarker(ImGui.GetColorU32(HighOutcome));
                ImGui.TextUnformatted("Above 50%");
                ImGui.TextWrapped("Only known results count. Frontline wins mean 1st place.");
                ImGui.Spacing();
            }

            var track = ChartTrackColor();
            var accent = WindowAppearance.Accent;
            accent.W = 1;
            var timePeriods = new[]
            {
                "Late Night",
                "Early Morning",
                "Morning",
                "Afternoon",
                "Evening",
                "Night"
            };

            var days = new[]
            {
                DayOfWeek.Monday,
                DayOfWeek.Tuesday,
                DayOfWeek.Wednesday,
                DayOfWeek.Thursday,
                DayOfWeek.Friday,
                DayOfWeek.Saturday,
                DayOfWeek.Sunday
            };

            var available = ImGui.GetContentRegionAvail().X;
            var padding = ImGui.GetStyle().CellPadding.X * 2 + 2;
            var dayWidth = ImGui.CalcTextSize("Wednesday").X + padding;
            var fullWidth = ImGui.CalcTextSize("Early Morning (04:00–08:00)").X + padding;
            var compact = available < dayWidth + timePeriods.Length * fullWidth;
            var periodWidth = compact ? ImGui.CalcTextSize("(00:00–04:00)").X + padding : fullWidth;
            var capacity = (int)((available - dayWidth) / periodWidth);
            var columns = capacity >= 6 ? 6 : capacity >= 3 ? 3 : capacity >= 2 ? 2 : 1;
            for (var first = 0; first < timePeriods.Length; first += columns)
            {
                if (first > 0) ImGui.Spacing();
                if (!BeginStyledTable($"dutiesHeatmap{columns}_{first}", columns + 1,
                        ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame))
                    continue;
                try
                {
                    ImGui.TableSetupColumn("Day", ImGuiTableColumnFlags.WidthFixed, dayWidth - padding);
                    for (var i = first; i < first + columns; i++)
                    {
                        var range = $"({i * 4:00}:00–{(i + 1) * 4:00}:00)";
                        ImGui.TableSetupColumn(timePeriods[i] + (compact ? "\n" : " ") + range);
                    }
                    ImGui.TableHeadersRow();

                    var maxValue = heatmapMetric == 2 ? 100 : Math.Max(
                        1.0,
                        dutiesByDayAndTime.Max(x =>
                            heatmapMetric == 0
                                ? x.Count
                                : x.AverageDuration));

                    foreach (var day in days)
                    {
                        ImGui.TableNextRow();

                        ImGui.TableSetColumnIndex(0);
                        ImGui.TextUnformatted(day.ToString());

                        for (int i = first; i < first + columns; i++)
                        {
                            var period = timePeriods[i];

                            var group = dutiesByDayAndTime
                                .FirstOrDefault(x => x.Day == day && x.TimePeriod == period);

                            var count = heatmapMetric == 2 ? group?.PvpMatches ?? 0 : group?.Count ?? 0;

                            var value = heatmapMetric == 0
                                ? count
                                : heatmapMetric == 1 ? group?.AverageDuration ?? 0
                                : count > 0 ? group!.PvpWins * 100.0 / count : 0;

                            ImGui.TableSetColumnIndex(i - first + 1);

                            var textColor = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
                            if (count > 0)
                            {
                                var intensity = Math.Clamp((float)(value / maxValue), 0f, 1f);
                                var cellColor = heatmapMetric == 2
                                    ? Vector4.Lerp(track, intensity < 0.5f ? LowOutcome : HighOutcome, Math.Abs(2 * intensity - 1))
                                    : Vector4.Lerp(track, accent, intensity);
                                ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.ColorConvertFloat4ToU32(cellColor));
                                textColor = HeatmapTextColor(cellColor);
                            }

                            string cellText;
                            if (heatmapMetric == 0)
                                cellText = count.ToString();
                            else if (count == 0)
                                cellText = "—";
                            else if (heatmapMetric == 2)
                                cellText = $"{value:F1}% ({count} {(count == 1 ? "match" : "matches")})";
                            else
                                cellText = $"{value:F1}m ({count} {(count == 1 ? "duty" : "duties")})";
                            if (heatmapMetric != 0 && ImGui.CalcTextSize(cellText).X > ImGui.GetContentRegionAvail().X)
                                cellText = cellText.Replace(" (", "\n(");
                            ImGui.TextColored(textColor, cellText);

                            if (ImGui.IsItemHovered() && count > 0)
                            {
                                ImGui.BeginTooltip();

                                try
                                {
                                    ImGui.TextUnformatted($"{day} - {period} ({i * 4:00}:00–{(i + 1) * 4:00}:00)");
                                    ImGui.Separator();
                                    ImGui.TextUnformatted(heatmapMetric == 2
                                        ? $"{group!.PvpWins:N0} of {count:N0} won  ({value:0.#}%)"
                                        : $"Duties: {count}");

                                    if (heatmapMetric == 1)
                                    {
                                        ImGui.TextUnformatted(
                                            $"Average duration  ·  {FormatDuration(TimeSpan.FromMinutes(value))}");
                                    }
                                }
                                finally
                                {
                                    ImGui.EndTooltip();
                                }
                            }
                        }
                    }
                }
                finally
                {
                    EndStyledTable();
                }
            }
        }

        private double? KnownDeathsForRun(DutyRecord record)
        {
            var localPlayerName = objectTable.LocalPlayer?.Name.TextValue;
            var deaths = record.Party
                .Where(player => !string.IsNullOrWhiteSpace(player.Name) && MatchesPlayerFilters(player) &&
                    (IncludeSelfInView || !IsRecordingPlayer(record, player, localPlayerName)) &&
                    !ExcludedFromStats(record, player))
                .Select(player => EffectiveDeaths(record, player)).ToList();
            return deaths.Count > 0 && deaths.All(count => count.HasValue)
                ? (double?)deaths.Sum(count => count.GetValueOrDefault()) : null;
        }

        private sealed record DutyAnalysisRow(
            string Duty, int TotalRuns, int Runs, int? Deaths, double? AverageDeaths, int TotalWipes,
            TimeSpan AverageTime, int InProgress, int Sprouts, int Mentors, int Players, int TargetPlayers)
        {
            public bool IsPvp { get; init; }
            public JobBest[] JobBests { get; init; } = [];
            public DateTime? FirstClear { get; init; }
            public int? RunsToFirstClear { get; init; }
            public double CompletionRate => 100.0 * Runs / TotalRuns;
            public double WipesPerRun => Runs == 0 ? 0 : (double)TotalWipes / Runs;
            public PvpStatistics Pvp { get; init; } = new();
        }

        private sealed record JobBest(string Job, TimeSpan Time)
        {
            public string Label => Time.TotalHours >= 1
                ? $"{Job}  {(int)Time.TotalHours}:{Time.Minutes:00}:{Time.Seconds:00}"
                : $"{Job}  {Time.Minutes}:{Time.Seconds:00}";
        }

        private JobBest[] BestTimesByJob(IEnumerable<DutyRecord> clears) =>
            clears.Where(run => run.DutyType != "PvP" && !run.JoinedInProgress && run.TimeInDuty > TimeSpan.Zero)
                .GroupBy(RecordedJob, StringComparer.OrdinalIgnoreCase)
                .Where(group => !group.Key.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                .Select(group => new JobBest(group.Key, group.Min(run => run.TimeInDuty)))
                .OrderBy(best => best.Time).ThenBy(best => best.Job).ToArray();

        private IEnumerable<int> BuildDutyAnalysisRows(DutyAnalysisData data, bool showFirstClears, bool showJobBests)
        {
            var excluded = new HashSet<(string, string)>();
            var rows = new List<DutyAnalysisRow>();
            var history = showFirstClears
                ? config.History.Records.Where(record => record.DutyType != "PvP").ToLookup(record => record.DutyName)
                : null;

            foreach (var group in data.AllRuns.GroupBy(record => record.DutyName).OrderBy(group => group.Key))
            {
                var runs = group.Where(record => record.Completed).ToList();
                var distinct = uniquePlayers
                    ? new Dictionary<(string, string), (bool Sprout, bool Mentor, bool Target)>() : null;
                yield return 0;
                var counts = new List<DutyPlayerCounts>(runs.Count);
                foreach (var run in runs)
                {
                    if (counts.Count % 32 == 31) yield return 0;
                    counts.Add(GetDutyPlayerCounts(run, excluded, distinct));
                }
                var visits = history?[group.Key] ?? Enumerable.Empty<DutyRecord>();
                var first = visits.Where(run => run.Completed).MinBy(run => run.Timestamp);
                rows.Add(new DutyAnalysisRow(group.Key, group.Count(), runs.Count,
                    TotalKnownDeaths(counts.Select(count => count.Deaths)), counts.Where(count => count.CompleteDeaths).Average(count => count.Deaths),
                    runs.Sum(record => record.WipeCount), runs.Count == 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)runs.Average(record => record.TimeInDuty.Ticks)),
                    runs.Count(record => record.JoinedInProgress), distinct?.Values.Count(p => p.Sprout) ?? counts.Sum(count => count.Sprouts),
                    distinct?.Values.Count(p => p.Mentor) ?? counts.Sum(count => count.Mentors),
                    distinct?.Count ?? counts.Sum(count => count.Players),
                    distinct?.Values.Count(p => p.Target) ?? counts.Sum(count => count.TargetPlayers))
                {
                    IsPvp = group.First().DutyType == "PvP",
                    JobBests = showJobBests ? BestTimesByJob(runs) : [],
                    FirstClear = first?.Timestamp.Add(first.TimeInDuty),
                    RunsToFirstClear = first == null ? null : 1 + visits.Count(run => run.Timestamp < first.Timestamp),
                    Pvp = BuildPvpStatistics(runs.Where(record => record.DutyType == "PvP")
                        .Select(record => (Record: record, Player: RecorderPvpPlayer(record)))
                        .Where(entry => entry.Player != null)
                        .Select(entry => new PlayerEncounter { Record = entry.Record, Player = entry.Player! }), countSamples: true)
                });
            }
            data.Rows = rows;
            data.ExcludedPlayers = excluded.Count;
        }

        private IEnumerable<int> BuildDutyPvpBaseline(DutyAnalysisData data)
        {
            var scores = new List<MatchScore?>();
            var scanned = 0;
            foreach (var run in data.AllRuns)
            {
                if (++scanned % 256 == 0) yield return 0;
                if (run.Completed && RecorderPvpPlayer(run) is { } player)
                    scores.Add(CopyMatchScore(new PlayerEncounter { Record = run, Player = player }));
            }
            data.PvpBaseline = SummarizeScores(scores, countSamples: false);
        }

        private List<DutyAnalysisRow> GetSortedDutyAnalysisRows(DutyAnalysisData data, int column, bool ascending)
        {
            if (data.Sort == (column, ascending) && data.SortedRows != null)
                return data.SortedRows;

            var rows = SortTableRows(data.Rows!, row => column switch
            {
                0 => row.Duty,
                1 => row.Runs,
                30 => row.CompletionRate,
                31 => row.FirstClear,
                32 => row.RunsToFirstClear,
                33 => row.JobBests.FirstOrDefault()?.Time,
                _ when row.Runs == 0 => null,
                2 => row.Deaths,
                3 => row.AverageDeaths,
                4 => row.TotalWipes,
                5 => row.WipesPerRun,
                6 => row.AverageTime,
                7 => row.InProgress,
                8 => row.Sprouts,
                9 => row.Mentors,
                10 => row.Players,
                11 => row.TargetPlayers,
                >= 12 and <= 29 => PvpTableStatisticValue(row.Pvp, column - 12),
                _ => row.Duty
            }, ascending, row => row.Duty);
            data.Sort = (column, ascending);
            data.SortedRows = rows;
            return rows;
        }

        private void DrawDutySpecificDetails(DutyAnalysisData data)
        {
            if (data.Rows == null && dutyAnalysisFilterKey is { } filters &&
                !PrepareResults(data.AllRuns, BuildDutyAnalysisRows(data, filters.FirstClears, filters.JobBests))) return;
            var stats = data.Rows!;
            if (data.PvpBaseline == null && !PrepareResults(stats, BuildDutyPvpBaseline(data))) return;
            DrawSectionHeading(PvpOnly ? "Stats by Map" : "Stats by Duty");
            DrawColumnsButton("Duty Analysis");
            ImGui.PushTextWrapPos();
            try
            {
                ImGui.TextWrapped("Select a duty for details. First clears use your full history.");
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
            ImGui.Spacing();
            if (stats.Count == 0)
            {
                DrawEmptyHistory(null);
                return;
            }

            if (BeginConfiguredTable("Duty Analysis", "dutySpecificDetails",
                    verticalScroll: true, fitRows: Math.Min(stats.Count, 12)))
            {
                try
                {
                    SetupConfiguredColumns("Duty Analysis", scrollable: true);
                    var sortSpecs = ImGui.TableGetSortSpecs();
                    if (sortSpecs.SpecsCount > 0 && IsTableColumnVisible("Duty Analysis", ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex)))
                    {
                        var spec = sortSpecs.Specs;
                        stats = GetSortedDutyAnalysisRows(data, ConfiguredSortColumn(spec.ColumnIndex),
                            spec.SortDirection == ImGuiSortDirection.Ascending);
                        sortSpecs.SpecsDirty = false;
                    }
                    var clipper = ImGui.ImGuiListClipper();
                    try
                    {
                        clipper.Begin(stats.Count);
                        while (clipper.Step())
                        for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                        {
                            var row = stats[i];
                            ImGui.TableNextRow();
                            if (SetConfiguredColumnIndex(0))
                            {
                                if (ImGui.Selectable(row.Duty))
                                    selectedDutyPage = row.Duty;
                                if (ImGui.IsItemHovered())
                                    ImGui.SetTooltip($"View {row.Duty}");
                            }
                            DrawTableCell(1, row.Runs.ToString());
                            PerformanceCell(30, $"{row.CompletionRate:0.#}% ({row.Runs}/{row.TotalRuns})",
                                row.CompletionRate, row.IsPvp ? null : data.PveCompletion, row.TotalRuns, percent: true);
                            DrawTableCell(31, row.FirstClear?.ToString("yyyy-MM-dd") ?? "-");
                            DrawTableCell(32, row.RunsToFirstClear?.ToString() ?? "-");
                            if (SetConfiguredColumnIndex(33))
                            {
                                ImGui.TextUnformatted(row.JobBests.FirstOrDefault()?.Label ?? "-");
                                if (row.JobBests.Length > 0 && ImGui.IsItemHovered())
                                    ImGui.SetTooltip(string.Join(Environment.NewLine, row.JobBests.Select(best => best.Label)));
                            }
                            if (row.Runs == 0)
                            {
                                for (var column = 2; column < 30; column++)
                                    DrawTableCell(column, "-");
                                continue;
                            }
                            DrawTableCell(2, row.Deaths?.ToString() ?? "-");
                            DrawTableCell(3, row.AverageDeaths?.ToString("F2") ?? "-");
                            DrawTableCell(4, row.TotalWipes.ToString());
                            PerformanceCell(5, row.WipesPerRun.ToString("F2"), row.WipesPerRun,
                                row.IsPvp ? null : data.PveWipes, row.Runs, lower: true);
                            DrawTableCell(6, FormatDuration(row.AverageTime));
                            DrawTableCell(7, row.InProgress.ToString());
                            DrawTableCell(8, row.Sprouts.ToString());
                            DrawTableCell(9, row.Mentors.ToString());
                            DrawTableCell(10, row.Players.ToString());
                            DrawTableCell(11, row.TargetPlayers.ToString());
                            DrawPvpStatisticCells(12, row.Pvp, baseline: data.PvpBaseline);
                        }
                    }
                    finally { clipper.Destroy(); }
                }
                finally
                {
                    EndStyledTable();
                }
            }
        }

        private static bool HasRecordedPvpResult(DutyRecord record) => record.DutyType == "PvP" &&
            PvpMatchResult.IsValidPlacement(DutyClassification.Mode(record), record.PvPPlacement);

        private static string GetTimePeriod(DateTime timestamp)
        {
            return timestamp.Hour switch
            {
                < 4 => "Late Night",
                < 8 => "Early Morning",
                < 12 => "Morning",
                < 16 => "Afternoon",
                < 20 => "Evening",
                _ => "Night"
            };
        }
    }
}
