using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Noumenon.DutyTracking;
using Noumenon.Storage;

namespace Noumenon;

public partial class MainWindow
{
    private static readonly string[] PersonalViews =
        ["Locations", "Worlds", "Datacenters", "Jobs", "By day", "By weekday", "By hour", "Activities", "Counters", "Area types", "Sessions", "Residential wards"];
    private int personalView, renderedPersonalView = -1;
    private Task<PersonalHistory>? personalQuery;
    private string personalSummary = "";
    private string personalAsOf = "";
    private long snapshotStarted, lastSnapshotDraw;
    private sealed record PersonalRow(string Label, string Value, string Visits = "", string Longest = "", long Milliseconds = 0);
    private PersonalRow[] personalRows = [];
    private bool showPlaceTable;
    private readonly List<TimeSlice> placeShares = [];
    private TimeSpan placeTotal;
    private string placeSummary = "";
    private bool IsPlaceView => personalView is 0 or 1 or 2 or 9 or 11;

    private static string Played(long ms) => FormatMilestoneDuration(TimeSpan.FromMilliseconds(ms));

    private void BuildPersonalRows(PersonalHistory history)
    {
        string Zone(uint id) => GameData != null && GameData.GetExcelSheet<TerritoryType>().TryGetRow(id, out var area)
            ? area.PlaceName.ValueNullable?.Name.ExtractText() ?? $"Zone {id}" : $"Zone {id}";
        string WorldName(uint id) => GameData != null && GameData.GetExcelSheet<World>().TryGetRow(id, out var world)
            ? world.Name.ExtractText() : $"World {id}";
        string Job(uint id) => GameData != null && GameData.GetExcelSheet<ClassJob>().TryGetRow(id, out var job)
            ? job.Abbreviation.ExtractText() : $"Job {id}";
        string AreaType(uint id)
        {
            if (GameData == null || !GameData.GetExcelSheet<TerritoryType>().TryGetRow(id, out var zone)) return "Unknown";
            return zone.TerritoryIntendedUse.RowId switch
            {
                0 => "Cities",
                1 => "Field areas",
                13 => "Residential districts",
                14 => "Housing interiors",
                _ => "Other areas"
            };
        }
        var t = history.Total;
        var sessions = history.Sessions.Count;
        personalSummary = $"{Played(t.Play)} played  ·  {sessions:N0} {(sessions == 1 ? "session" : "sessions")}  ·  {Played(t.Play / Math.Max(1, sessions))} average  ·  {Played(history.Sessions.Values.DefaultIfEmpty().Max())} longest";
        personalRows = personalView switch
        {
            0 => history.Zones.OrderByDescending(p => p.Value).Select(p => new PersonalRow(Zone(p.Key),
                Played(p.Value), history.Visits[p.Key].ToString("N0"), Played(history.LongestStay[p.Key]), p.Value)).ToArray(),
            1 => history.Worlds.OrderByDescending(p => p.Value).Select(p => new PersonalRow(WorldName(p.Key), Played(p.Value),
                history.WorldVisits[p.Key].ToString("N0"), Played(history.LongestWorldStay[p.Key]), p.Value)).ToArray(),
            2 => history.Worlds.GroupBy(p => worldDatacenters.GetValueOrDefault(WorldName(p.Key), "Unknown"))
                .Select(g => (g.Key, Time: g.Sum(p => p.Value))).OrderByDescending(p => p.Time)
                .Select(p => new PersonalRow(p.Key, Played(p.Time), Milliseconds: p.Time)).ToArray(),
            3 => history.Jobs.OrderByDescending(p => p.Value).Select(p => new PersonalRow(Job(p.Key), Played(p.Value))).ToArray(),
            4 => history.Days.OrderByDescending(p => p.Key).Select(p => new PersonalRow($"{p.Key:MMM d, yyyy}", Played(p.Value))).ToArray(),
            5 => Enumerable.Range(1, 7).Select(i => (DayOfWeek)(i % 7)).Select(day =>
                new PersonalRow(day.ToString(), Played(history.Weekdays.GetValueOrDefault(day)))).ToArray(),
            6 => Enumerable.Range(0, 24).Select(hour => new PersonalRow($"{hour:00}:00 – {hour:00}:59",
                Played(history.Hours.GetValueOrDefault(hour)))).ToArray(),
            7 => new (string Label, long Ms)[] {
                ("Active", t.Play - t.Away), ("AFK", t.Away), ("In duties", t.InDuty), ("Outside duties", t.Play - t.InDuty),
                ("Home world", t.Play - t.Visiting), ("Visiting", t.Visiting), ("Housing interiors", t.HousingInterior),
                ("Combat", t.Combat), ("Crafting", t.Craft), ("Gathering", t.Gather), ("Fishing", t.Fish),
                ("Queued", t.Queue), ("Combat while queued", t.QueueCombat), ("Crafting while queued", t.QueueCraft),
                ("Gathering while queued", t.QueueGather), ("Fishing while queued", t.QueueFish),
                ("Mounted", t.Mounted), ("Flying", t.Flying), ("Retainer bell", t.Bell), ("Cutscenes", t.Cutscene),
                ("Loading (outside playtime)", t.Loading)
            }.Select(p => new PersonalRow(p.Label, Played(p.Ms))).ToArray(),
            8 => [
                new("Commendations", $"{history.Commendations:N0}"), new("Job changes", $"{t.JobChanges:N0}"), new("Teleports", $"{t.Teleports:N0}"), new("Returns", $"{t.Returns:N0}"),
                new("Meals", $"{t.Meals:N0}"), new("Deaths outside duties", $"{t.Deaths:N0}"), new("Jumps", $"{t.Jumps:N0}"),
                new("Sprints", $"{t.Sprints:N0}"), new("Mounts", $"{t.Mounts:N0}"), new("On foot", $"{t.OnFootDistance:N0}y"),
                new("Mounted distance", $"{t.MountedDistance:N0}y"), new("Flying distance", $"{t.FlightDistance:N0}y")
            ],
            9 => history.Zones.GroupBy(p => AreaType(p.Key))
                .Select(g => (g.Key, Time: g.Sum(p => p.Value))).OrderByDescending(p => p.Time)
                .Select(p => new PersonalRow(p.Key, Played(p.Time), Milliseconds: p.Time)).ToArray(),
            10 => history.Sessions.OrderByDescending(p => history.SessionStarts[p.Key])
                .Select(p => new PersonalRow(new DateTime(history.SessionStarts[p.Key], DateTimeKind.Utc).ToLocalTime().ToString("MMM d, yyyy · h:mm tt"),
                    Played(p.Value))).ToArray(),
            _ => history.Wards.OrderByDescending(p => p.Value).Select(p =>
                new PersonalRow($"{WorldName(p.Key.World)} · {Zone(p.Key.Territory)} · Ward {p.Key.Number} {(p.Key.Division == 2 ? "(subdivision)" : "")}",
                    Played(p.Value), Milliseconds: p.Value)).ToArray()
        };
        if (IsPlaceView) BuildPlaceShares(history, personalView == 1 ? WorldName : Zone);
        renderedPersonalView = personalView;
    }

    private void BuildPlaceShares(PersonalHistory history, Func<uint, string> name)
    {
        placeShares.Clear();
        placeTotal = TimeSpan.FromMilliseconds(personalRows.Sum(row => row.Milliseconds));
        var visible = personalRows.Length > 6 ? 5 : personalRows.Length;
        for (var i = 0; i < visible; i++)
        {
            var row = personalRows[i];
            var hint = row.Visits.Length == 0 ? null : $"\nVisits  {row.Visits}  ·  Longest stay  {row.Longest}";
            placeShares.Add(new(row.Label, TimeSpan.FromMilliseconds(row.Milliseconds), Hint: hint));
        }
        if (personalRows.Length > visible)
        {
            var other = personalRows.Skip(visible).Sum(row => row.Milliseconds);
            placeShares.Add(new($"Other ({personalRows.Length - visible:N0})", TimeSpan.FromMilliseconds(other), Other: true));
        }
        placeSummary = personalView switch
        {
            0 or 1 when personalRows.Length > 0 => VisitSummary(),
            2 => $"{personalRows.Length:N0} datacenters  ·  {Played(history.Total.Visiting)} away from your home world",
            11 => $"{Played((long)placeTotal.TotalMilliseconds)} in recorded outdoor wards",
            _ => "Share of recorded playtime"
        };

        string VisitSummary()
        {
            var visits = personalView == 0 ? history.Visits : history.WorldVisits;
            var stays = personalView == 0 ? history.LongestStay : history.LongestWorldStay;
            var most = visits.MaxBy(p => p.Value);
            var longest = stays.MaxBy(p => p.Value);
            var tied = visits.Count(p => p.Value == most.Value);
            var leader = tied == 1 ? $"{name(most.Key)} ({most.Value:N0})" : $"{tied:N0} tied at {most.Value:N0}";
            return $"Most visits  {leader}  ·  Longest stay  {name(longest.Key)} ({Played(longest.Value)})";
        }
    }

    private void DrawPersonalHistory(ActivityClock clock)
    {
        if (!config.TrackHousingWards && personalView == PersonalViews.Length - 1) personalView = 0;
        ImGui.SetNextItemWidth(-1);
        ImGui.Combo("##PersonalHistoryView", ref personalView, PersonalViews, PersonalViews.Length - (config.TrackHousingWards ? 0 : 1));
        if (DrawLifetimeSnapshot(clock) is not { } history) return;
        if (personalView != renderedPersonalView) BuildPersonalRows(history);
        if (IsPlaceView && placeShares.Count > 0)
        {
            if (ImGui.RadioButton("Time share", !showPlaceTable)) showPlaceTable = false;
            ImGui.SameLine();
            if (ImGui.RadioButton("Full table", showPlaceTable)) showPlaceTable = true;
            if (!showPlaceTable)
            {
                ImGui.TextWrapped(placeSummary);
                ImGui.Spacing();
                DrawTimeDistribution(placeShares, placeTotal, PersonalViews[personalView]);
                return;
            }
        }
        DrawHistoryTable();
    }

    private PersonalHistory? DrawLifetimeSnapshot(ActivityClock clock)
    {
        var refresh = ImGui.SmallButton("Refresh");
        var now = Environment.TickCount64;
        var returning = now - lastSnapshotDraw > 2000 && now - snapshotStarted > 60_000;
        lastSnapshotDraw = now;
        if (personalQuery == null || personalQuery.IsCompleted && (refresh || returning))
        {
            snapshotStarted = now;
            personalAsOf = $"This character · As of {DateTime.Now:g}";
            personalQuery = clock.ReadHistory();
            renderedPersonalView = -1;
        }
        if (!personalQuery.IsCompleted) { ImGui.TextDisabled("Reading activity history..."); return null; }
        if (!personalQuery.IsCompletedSuccessfully) { ImGui.TextWrapped("Couldn't read activity history. Try Refresh."); return null; }
        if (ImGui.GetContentRegionAvail().X > 23 * ImGui.GetFontSize()) ImGui.SameLine();
        ImGui.TextWrapped(personalAsOf);
        return personalQuery.Result;
    }

    private void DrawHistoryTable()
    {
        ImGui.TextWrapped(personalSummary);
        if (personalView == 7) ImGui.TextWrapped("Activities can overlap.");
        if (personalView == 8) ImGui.TextWrapped("Action counts and distances are estimates.");
        if (personalRows.Length == 0) { ImGui.TextDisabled("No time recorded yet."); return; }
        var showVisits = personalView is 0 or 1;
        var id = "PersonalHistory" + personalView;
        if (!ImGui.BeginTable(id, showVisits ? 4 : 2,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
            new System.Numerics.Vector2(0, FittedTableHeight(id, Math.Min(12, personalRows.Length),
                maxHeight: ImGui.GetContentRegionAvail().Y, verticalPadding: ImGui.GetStyle().CellPadding.Y)))) return;
        try
        {
            ImGui.TableSetupColumn(PersonalViews[personalView]);
            ImGui.TableSetupColumn(personalView == 8 ? "Total" : "Time");
            if (showVisits) { ImGui.TableSetupColumn("Visits"); ImGui.TableSetupColumn("Longest stay"); }
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(personalRows.Length);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var row = personalRows[i];
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Label);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Label);
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Value);
                        if (!showVisits) continue;
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Visits);
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Longest);
                    }
            }
            finally { clipper.Destroy(); }
        }
        finally { ImGui.EndTable(); }
    }
}
