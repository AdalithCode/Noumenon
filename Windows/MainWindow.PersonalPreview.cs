using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Noumenon.DutyTracking;
using Noumenon.Storage;

namespace Noumenon;

public partial class MainWindow
{
    private ActivityClock? previewClock;
    private long previewTime = -1;
    private bool thisSessionOnly;
    private PersonalHistory? displayedHistory;
    private DashboardCard[] personalCards = [];
    private string personalHighlights = "";
    private string inDuties = "", outsideDuties = "";
    private string[] personalValues = [];
    private static readonly string[] PersonalLabels =
        ["Combat", "Queue", "Crafting", "Gathering", "Fishing", "Mounted", "Cutscenes", "GPose", "Visiting Other Worlds"];
    private static readonly string[] PersonalTabs = ["Overview", "Calendar", "Counters", "History", "Mounts & Minions", "Details"];

    private static string PersonalTime(long ms)
    {
        var time = TimeSpan.FromMilliseconds(ms);
        return time.TotalHours >= 1 ? $"{(long)time.TotalHours:N0}h {time.Minutes}m" : FormatMilestoneDuration(time);
    }
    private static readonly string[][] DetailLabels =
    [
        ["Playtime", "Active", "AFK", "In Duties", "Outside Duties", "Visiting Other Worlds", "Inside Housing", "Loading"],
        ["Combat", "Crafting", "Gathering", "Fishing", "Cutscenes", "GPose", "Retainer Bell", "Mounted", "Flying"],
        ["Queue Time", "Combat", "Crafting", "Gathering", "Fishing"],
        ["Jumps", "Sprints", "Mounts", "Job Changes", "Deaths Outside Duties", "Commendations", "Teleports", "Returns", "Meals"],
        ["On Foot", "Mounted", "Flying"]
    ];
    private string[][]? detailValues;
    private int detailJumps;
    private long detailCommendations;
    private string detailSummary = "";

    private void DrawActivityDetails(ActivityClock clock, PersonalHistory? history, in ActivityTotals t)
    {
        var commendations = history?.Commendations ?? clock.Commendations;
        if (detailValues == null || detailJumps != t.Jumps || detailCommendations != commendations)
        {
            detailJumps = t.Jumps;
            detailCommendations = commendations;
            detailSummary = history != null
                ? $"{history.Sessions.Count:N0} recorded {(history.Sessions.Count == 1 ? "session" : "sessions")}"
                : Personal?.InactiveMs is long ms ? $"Inactive for {Played(ms)}  ·  AFK after 10 minutes or when marked AFK in game" : "Using game AFK status only";
            detailValues =
            [
                [Played(t.Play), Played(t.Play - t.Away), Played(t.Away), Played(t.InDuty), Played(t.Play - t.InDuty),
                    Played(t.Visiting), Played(t.HousingInterior), Played(t.Loading)],
                [Played(t.Combat), Played(t.Craft), Played(t.Gather), Played(t.Fish), Played(t.Cutscene), Played(t.GPose),
                    Played(t.Bell), Played(t.Mounted), Played(t.Flying)],
                [Played(t.Queue), Played(t.QueueCombat), Played(t.QueueCraft), Played(t.QueueGather), Played(t.QueueFish)],
                [$"{t.Jumps:N0}", $"{t.Sprints:N0}", $"{t.Mounts:N0}", $"{t.JobChanges:N0}", $"{t.Deaths:N0}",
                    $"{commendations:N0}", $"{t.Teleports:N0}", $"{t.Returns:N0}", $"{t.Meals:N0}"],
                [$"{t.OnFootDistance:N0}y", $"{t.MountedDistance:N0}y", $"{t.FlightDistance:N0}y"]
            ];
        }
        ImGui.TextWrapped(detailSummary);
        ImGui.Spacing();
        var split = ImGui.GetContentRegionAvail().X >= 43 * ImGui.GetFontSize();
        if (!ImGui.BeginTable("PersonalDetails", split ? 3 : 1, ImGuiTableFlags.SizingStretchSame)) return;
        try
        {
            if (split)
            {
                ImGui.TableSetupColumn("Left", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("##Gap", ImGuiTableColumnFlags.WidthFixed, 1.3f * ImGui.GetFontSize());
                ImGui.TableSetupColumn("Right", ImGuiTableColumnFlags.WidthStretch);
            }
            ImGui.TableNextColumn();
            DrawCounterList("Time Breakdown", DetailLabels[0], detailValues[0]);
            if (split) ImGui.TableSetColumnIndex(2);
            else ImGui.TableNextColumn();
            DrawCounterList("Activities", DetailLabels[1], detailValues[1]);
            ImGui.TableNextColumn();
            DrawCounterList("While Queued", DetailLabels[2], detailValues[2]);
            ImGui.Spacing();
            DrawCounterList("Distance", DetailLabels[4], detailValues[4]);
            if (split) ImGui.TableSetColumnIndex(2);
            else ImGui.TableNextColumn();
            DrawCounterList("Counters", DetailLabels[3], detailValues[3]);
        }
        finally { ImGui.EndTable(); }
        ImGui.Spacing();
        ImGui.TextWrapped("Counts and distances are estimates. Mounted distance includes flying.");
    }

    private void DrawPersonalPreview()
    {
        var clock = config.AnonymousMode ? null : config.TrackPersonalActivity ? Personal?.Clock : Personal?.SavedClock();
        if (config.AnonymousMode || !config.TrackPersonalActivity)
        {
            ImGui.Spacing();
            DrawSectionHeading("Personal Statistics");
            if (config.AnonymousMode) ImGui.TextWrapped("Personal statistics are hidden in anonymous mode.");
            else if (Personal?.Busy == true || Personal?.Clock != null)
            {
                ImGui.TextWrapped("Updating personal activity…");
                return;
            }
            else if (clock == null) ImGui.TextWrapped(Personal?.CurrentCharacter == null
                ? "Tracking is off. Log in to view saved activity."
                : "Tracking is off. No saved activity yet.");
            else ImGui.TextWrapped("Tracking is off. Showing saved activity for this character.");
            if (!config.AnonymousMode && Personal?.Failed == true)
                ImGui.TextWrapped("The last save failed. Recent activity may be missing.");
            if (ImGui.Button("Open Privacy Settings"))
            {
                ClearSettingsSearch();
                settingsCategory = "Privacy";
                OpenSettings();
            }
            if (clock == null) return;
        }
        if (Personal == null) { ImGui.TextWrapped("Personal tracking is unavailable."); return; }
        if (config.TrackPersonalActivity && Personal.Failed)
        {
            ImGui.TextWrapped("Personal tracking stopped. Check /xllog and reload Noumenon. Duty recording is separate.");
            return;
        }
        if (clock == null)
        {
            ImGui.TextWrapped("Waiting for your character to load.");
            return;
        }
        if (!ImGui.BeginTabBar("PersonalPages", ImGuiTabBarFlags.FittingPolicyScroll)) return;
        try
        {
            for (var i = 0; i < PersonalTabs.Length; i++)
            {
                if (!ImGui.BeginTabItem(PersonalTabs[i])) continue;
                try
                {
                    if (previewClock != clock)
                    {
                        personalQuery = null;
                        calendarData = null;
                        playMonth = null;
                        displayedHistory = null;
                        counterSnapshot = null;
                        previewClock = clock;
                        previewTime = -1;
                    }
                    var visible = ImGui.BeginChild("PersonalPage", System.Numerics.Vector2.Zero, false);
                    try
                    {
                        if (!visible) continue;
                        switch (PersonalTabs[i])
                        {
                            case "Calendar": DrawPlaytimeCalendar(clock); break;
                            case "History": DrawPersonalHistory(clock); break;
                            case "Mounts & Minions": DrawCompanions(clock); break;
                            case "Counters": DrawPersonalCounters(clock); break;
                            default: DrawPersonalSession(clock, PersonalTabs[i] == "Details"); break;
                        }
                    }
                    finally { ImGui.EndChild(); }
                }
                finally { ImGui.EndTabItem(); }
            }
        }
        finally { ImGui.EndTabBar(); }
    }

    private bool TryGetPersonalPeriod(ActivityClock clock, out PersonalHistory? history)
    {
        if (clock.ReadOnly)
        {
            history = DrawLifetimeSnapshot(clock);
            return history != null;
        }
        if (ImGui.RadioButton("Lifetime", !thisSessionOnly)) thisSessionOnly = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("This Session", thisSessionOnly)) thisSessionOnly = true;
        history = thisSessionOnly ? null : DrawLifetimeSnapshot(clock);
        return thisSessionOnly || history != null;
    }

    private void DrawPersonalSession(ActivityClock clock, bool details)
    {
        if (Personal == null || !TryGetPersonalPeriod(clock, out var history)) return;
        var t = history?.Total ?? clock.Total;
        if (history != displayedHistory || previewTime != t.Play + t.Loading)
        {
            displayedHistory = history;
            var topZone = history == null ? clock.TopTerritory :
                history.Zones.Count == 0 ? 0 : history.Zones.MaxBy(pair => pair.Value).Key;
            var topJob = history == null ? clock.TopJob :
                history.Jobs.Count == 0 ? 0 : history.Jobs.MaxBy(pair => pair.Value).Key;
            previewTime = t.Play + t.Loading;
            var zone = topZone != 0 && GameData != null &&
                GameData.GetExcelSheet<TerritoryType>().TryGetRow(topZone, out var area)
                    ? area.PlaceName.ValueNullable?.Name.ExtractText() : null;
            var job = topJob != 0 && GameData != null &&
                GameData.GetExcelSheet<ClassJob>().TryGetRow(topJob, out var role)
                    ? role.Abbreviation.ExtractText() : null;
            detailValues = null;
            personalCards = [new("Playtime", PersonalTime(t.Play), "Excludes loading screens."),
                new("Active", PersonalTime(t.Play - t.Away)), new("AFK", PersonalTime(t.Away), "Estimated from inactivity and in-game AFK status."),
                new("Loading", PersonalTime(t.Loading), "Time spent on loading screens.")];
            personalHighlights = $"Top Location   {(zone == null ? "—" : PersonalDisplayName(zone))}     ·     Top Job   {job ?? "—"}";
            inDuties = $"In Duties   {PersonalTime(t.InDuty)}";
            outsideDuties = $"Outside Duties   {PersonalTime(t.Play - t.InDuty)}";
            personalValues = [PersonalTime(t.Combat), PersonalTime(t.Queue), PersonalTime(t.Craft), PersonalTime(t.Gather),
                PersonalTime(t.Fish), PersonalTime(t.Mounted), PersonalTime(t.Cutscene), PersonalTime(t.GPose), PersonalTime(t.Visiting)];
        }
        if (details)
        {
            DrawActivityDetails(clock, history, t);
            if (history != null) return;
            if (config.TrackHousingWards && clock.CurrentPlace is { Ward: > 0 } place)
                ImGui.TextUnformatted($"Current Ward {place.Ward}  ·  {(place.Division == 2 ? "Subdivision" : "Main Division")}");
            if (Personal.Samples > 0 && ImGui.TreeNode("Tracking Performance"))
            {
                ImGui.TextWrapped($"Sampling Since Load ({Personal.Samples:N0})  ·  {Personal.TotalMs / Personal.Samples:F4} ms avg  ·  {Personal.PeakMs:F3} ms peak  ·  {Personal.Allocated / Personal.Samples:N0} bytes/sample");
                ImGui.TreePop();
            }
            return;
        }

        ImGui.Spacing();
        DrawDashboardCards("PersonalTime", personalCards, ImGui.GetContentRegionAvail().X < 36 * ImGui.GetFontSize());
        ImGui.TextWrapped(personalHighlights);
        ImGui.Spacing();
        var available = ImGui.GetContentRegionAvail().X;
        ImGui.TextUnformatted(inDuties);
        var offset = available - ImGui.CalcTextSize(outsideDuties).X;
        if (offset > ImGui.CalcTextSize(inDuties).X + ImGui.GetStyle().ItemSpacing.X)
            ImGui.SameLine(ImGui.GetWindowContentRegionMin().X + offset);
        ImGui.TextUnformatted(outsideDuties);
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, WindowAppearance.Accent);
        ImGui.ProgressBar(t.Play > 0 ? (float)t.InDuty / t.Play : 0, new(-1, ImGui.GetFontSize() * .55f), "");
        ImGui.PopStyleColor();
        ImGui.Spacing();
        DrawSectionHeading("Time by Activity");
        var pairs = ImGui.GetContentRegionAvail().X >= 44 * ImGui.GetFontSize() ? 2 : 1;
        if (ImGui.BeginTable("PersonalTimes", pairs * 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                for (var i = 0; i < PersonalLabels.Length; i++)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(PersonalLabels[i]);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(WindowAppearance.Accent, personalValues[i]);
                }
            }
            finally { ImGui.EndTable(); }
        }
        ImGui.PushTextWrapPos();
        try { ImGui.TextDisabled("Activities can overlap. Playtime excludes loading screens."); }
        finally { ImGui.PopTextWrapPos(); }
    }
}
