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
        ["Combat", "Queue", "Crafting", "Gathering", "Fishing", "Mounted", "Cutscenes", "World Visits"];
    private static readonly string[] PersonalTabs = ["Overview", "Calendar", "Counters", "History", "Mounts & Minions", "Details"];

    private static string PersonalTime(long ms)
    {
        var time = TimeSpan.FromMilliseconds(ms);
        return time.TotalHours >= 1 ? $"{(long)time.TotalHours:N0}h {time.Minutes}m" : FormatMilestoneDuration(time);
    }
    private string previewDetails = "";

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
            if (ImGui.Button("Open Privacy Settings"))
            {
                ClearSettingsSearch();
                settingsCategory = "Privacy";
                OpenSettings();
            }
            if (clock == null) return;
        }
        if (Personal == null) { ImGui.TextWrapped("Personal tracking is unavailable."); return; }
        if (Personal.Failed)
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
            static string Time(long ms) => FormatMilestoneDuration(TimeSpan.FromMilliseconds(ms));
            personalCards = [new("Playtime", PersonalTime(t.Play), "Excludes loading screens."),
                new("Active", PersonalTime(t.Play - t.Away)), new("AFK", PersonalTime(t.Away), "Estimated from inactivity and in-game AFK status."),
                new("Loading", PersonalTime(t.Loading), "Time spent on loading screens.")];
            personalHighlights = $"Top Location   {(zone == null ? "—" : PersonalDisplayName(zone))}     ·     Top Job   {job ?? "—"}";
            inDuties = $"In Duties   {PersonalTime(t.InDuty)}";
            outsideDuties = $"Outside Duties   {PersonalTime(t.Play - t.InDuty)}";
            personalValues = [PersonalTime(t.Combat), PersonalTime(t.Queue), PersonalTime(t.Craft), PersonalTime(t.Gather),
                PersonalTime(t.Fish), PersonalTime(t.Mounted), PersonalTime(t.Cutscene), PersonalTime(t.Visiting)];
            var idle = Personal.InactiveMs is long ms ? $"No input for {Time(ms)}" : "Using game AFK status only";
            previewDetails = (history == null ? $"{idle}  ·  AFK after 5 minutes or when marked AFK in game\n" :
                $"{history.Sessions.Count:N0} sessions  ·  {Time(t.Play)} played  ·  {Time(t.Play - t.Away)} active  ·  {Time(t.Away)} AFK\n") +
                $"In Duties {Time(t.InDuty)}  ·  Outside Duties {Time(t.Play - t.InDuty)}  ·  Visiting Other Worlds {Time(t.Visiting)}  ·  Job Changes {t.JobChanges}\n" +
                $"Inside Housing {Time(t.HousingInterior)}\n" +
                $"In Combat {Time(t.Combat)}  ·  Crafting {Time(t.Craft)}  ·  Gathering {Time(t.Gather)}  ·  Fishing {Time(t.Fish)}\n" +
                $"Queued {Time(t.Queue)}  ·  Loading {Time(t.Loading)}  ·  Cutscenes {Time(t.Cutscene)}  ·  Retainer Bell {Time(t.Bell)}\n" +
                $"While Queued  ·  Combat {Time(t.QueueCombat)}  ·  Crafting {Time(t.QueueCraft)}  ·  Gathering {Time(t.QueueGather)}  ·  Fishing {Time(t.QueueFish)}\n" +
                $"Mounted {Time(t.Mounted)}  ·  Flying {Time(t.Flying)}  ·  Outside Duty Deaths {t.Deaths}\n" +
                $"Experimental  ·  Jumps {t.Jumps}  ·  Mounts {t.Mounts}  ·  Sprints {t.Sprints}  ·  Commendations {history?.Commendations ?? clock.Commendations:N0}\n" +
                $"Estimated  ·  Teleports {t.Teleports}  ·  Returns {t.Returns}  ·  Meals {t.Meals}\n" +
                $"Approx. Distance  ·  On Foot {t.OnFootDistance:N0}y  ·  Mounted {t.MountedDistance:N0}y (flying {t.FlightDistance:N0}y)";
        }
        if (details)
        {
            ImGui.TextWrapped(previewDetails);
            if (history != null) return;
            if (config.TrackHousingWards && clock.CurrentPlace is { Ward: > 0 } place)
                ImGui.TextUnformatted($"Current Ward {place.Ward}  ·  {(place.Division == 2 ? "Subdivision" : "Main Division")}");
            if (Personal.Samples > 0)
                ImGui.TextWrapped($"Sampling Since Load ({Personal.Samples:N0})  ·  {Personal.TotalMs / Personal.Samples:F4} ms avg  ·  {Personal.PeakMs:F3} ms peak  ·  {Personal.Allocated / Personal.Samples:N0} bytes/sample");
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
        var pairs = ImGui.GetContentRegionAvail().X >= 27 * ImGui.GetFontSize() ? 2 : 1;
        if (ImGui.BeginTable("PersonalTimes", pairs * 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                for (var i = 0; i < PersonalLabels.Length; i++)
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(PersonalLabels[i]);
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
