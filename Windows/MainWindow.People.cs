
using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private bool showPlayerHistory;
        private string? historyPlayerName;
        private string? historyPlayerWorld;

        private sealed class PlayerEncounter
        {
            public required DutyRecord Record { get; init; }
            public required PartyMemberSnapshot Player { get; init; }
            public (string Name, string World)? Identity { get; init; }
        }

        private sealed record PeopleViewData(List<DutyRecord> Records, List<PlayerEncounter> Encounters)
        {
            public List<PeopleTableRow>? People { get; set; }
            public (int Column, int Direction)? PeopleSort { get; set; }
            public int MatchingPeople { get; set; }
            public int RepeatPlayers { get; set; }
        }

        private sealed class PeopleTableRow(List<PlayerEncounter> entries, bool ordered, bool hasPvp)
        {
            public required string Name { get; init; }
            public required string World { get; init; }
            public required string Race { get; init; }
            public required string Gender { get; init; }
            private List<PlayerEncounter>? newestFirst;
            public List<PlayerEncounter> Encounters => newestFirst ??= ordered
                ? entries : entries.OrderByDescending(e => e.Record.Timestamp).ToList();
            public int? QueuedTogether { get; init; }
            public int TimesSeen => entries.Count;
            public required int? TotalDeaths { get; init; }
            public required int KnownDeathEncounters { get; init; }
            public required DateTime FirstSeen { get; init; }
            public required DateTime LastSeen { get; init; }
            public required int DifferentDuties { get; init; }
            public required int DeathlessEncounters { get; init; }
            public required int SproutEncounters { get; init; }
            public required int MentorEncounters { get; init; }
            public long? PvpDamage => Pvp.Damage;
            public long? PvpKills => Pvp.Kills;
            public long? PvpAssists => Pvp.Assists;
            public int TeammateEncounters { get; init; }
            public int EnemyEncounters { get; init; }
            private static readonly PvpStatistics NoScores = new();
            private PvpStatistics? pvp;
            public PvpStatistics Pvp => hasPvp ? (pvp ??= BuildPvpStatistics(entries)) : NoScores;
            public double? AverageDeaths => KnownDeathEncounters == 0 ? null : (double?)TotalDeaths / KnownDeathEncounters;
        }

        private IEnumerable<int> BuildPeopleView(DateTime now)
        {
            var localPlayerName = localPlayerLabel;
            var records = new List<DutyRecord>();
            var encounters = new List<PlayerEncounter>();
            int scanned = 0;
            var seen = new HashSet<(string Name, string World)>();
            var visited = new HashSet<DutyRecord>(ReferenceEqualityComparer.Instance);
            foreach (var record in config.History.Records)
            {
                if (++scanned % 32 == 0) yield return 0;
                if (!record.Completed || !MatchesDutyFilters(record, now)) continue;
                records.Add(record);
                if (!visited.Add(record)) continue;
                seen.Clear();
                foreach (var player in record.Party)
                {
                    if ((!IncludeSelfInView && IsRecordingPlayer(record, player, localPlayerName)) ||
                        !MatchesPlayerFilters(player))
                        continue;
                    var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
                    if (seen.Add(identity))
                        encounters.Add(new PlayerEncounter { Record = record, Player = player, Identity = identity });
                }
            }
            if (minimumEncounters > 1)
            {
                var counts = new Dictionary<(string, string), int>();
                foreach (var encounter in encounters)
                {
                    if (++scanned % 512 == 0) yield return 0;
                    var identity = StatisticsIdentity(encounter);
                    counts[identity] = counts.GetValueOrDefault(identity) + 1;
                }
                var kept = 0;
                for (var i = 0; i < encounters.Count; i++)
                {
                    if (i % 512 == 511) yield return 0;
                    var entry = encounters[i];
                    if (counts[StatisticsIdentity(entry)] >= minimumEncounters) encounters[kept++] = entry;
                }
                encounters.RemoveRange(kept, encounters.Count - kept);
            }
            peopleViewData = new PeopleViewData(records, encounters);
        }

        private List<PeopleTableRow> GetPeopleRows(PeopleViewData data)
        {
            if (data.People == null)
                foreach (var _ in BuildPeopleRows(data)) { }
            return data.People!;
        }

        private IEnumerable<int> BuildPeopleRows(PeopleViewData data)
        {
            int scanned = 0, repeats = 0, matching = 0;
            var duties = new HashSet<string>();
            var races = new Dictionary<string, (int Count, DateTime Last)>();
            var groups = new Dictionary<(string Name, string World), List<PlayerEncounter>>();
            foreach (var entry in data.Encounters)
            {
                if (++scanned % 512 == 0) yield return 0;
                var identity = StatisticsIdentity(entry);
                if (!groups.TryGetValue(identity, out var entries))
                    groups.Add(identity, entries = new List<PlayerEncounter>(1));
                entries.Add(entry);
            }

            var people = new List<PeopleTableRow>(groups.Count);
            var target = CurrentTarget;
            foreach (var (identity, group) in groups)
            {
                if (++scanned % 128 == 0) yield return 0;
                int knownDeaths = 0, totalDeaths = 0, deathless = 0;
                int sprouts = 0, mentors = 0, teammates = 0, enemies = 0;
                bool hasPvp = false;
                duties.Clear();
                races.Clear();
                var queueKnown = false;
                var queued = 0;
                var ordered = true;
                var firstSeen = DateTime.MaxValue;
                var lastSeen = DateTime.MinValue;
                string? gender = null;
                foreach (var entry in group)
                {
                    var deaths = EffectiveDeaths(entry.Record, entry.Player);
                    if (deaths.HasValue)
                    {
                        knownDeaths++;
                        totalDeaths = checked(totalDeaths + deaths.Value);
                        if (deaths.Value == 0) deathless++;
                    }
                    duties.Add(entry.Record.DutyName);
                    queueKnown |= entry.Record.PremadeCount.HasValue;
                    if (entry.Player.QueuedTogether) queued++;
                    var timestamp = entry.Record.Timestamp;
                    if (timestamp > firstSeen) ordered = false;
                    if (timestamp < firstSeen) firstSeen = timestamp;
                    if (timestamp > lastSeen) lastSeen = timestamp;
                    var race = entry.Player.Race;
                    if (!string.IsNullOrWhiteSpace(race) && race != "Unknown")
                    {
                        var stats = races.GetValueOrDefault(race);
                        races[race] = (stats.Count + 1, timestamp > stats.Last ? timestamp : stats.Last);
                    }
                    if (gender == null && !string.IsNullOrWhiteSpace(entry.Player.Gender) && entry.Player.Gender != "Unknown")
                        gender = entry.Player.Gender;
                    if (GetPlayerStatus(entry.Player) == "Sprout") sprouts++;
                    if (IsMentor(entry.Player)) mentors++;
                    if (entry.Record.DutyType == "PvP")
                    {
                        hasPvp = true;
                        if (entry.Player.PvPIsEnemy == false) teammates++;
                        if (entry.Player.PvPIsEnemy == true) enemies++;
                    }
                }
                var raceName = "Unknown";
                (int Count, DateTime Last) best = default;
                foreach (var (name, stats) in races)
                {
                    if (best.Count > 0 && (config.UseMostRecentPlayerRace
                        ? stats.Last <= best.Last : stats.CompareTo(best) <= 0)) continue;
                    raceName = name;
                    best = stats;
                }
                var row = new PeopleTableRow(group, ordered, hasPvp)
                {
                    Name = identity.Name,
                    World = identity.World,
                    Race = raceName,
                    Gender = gender ?? "Unknown",
                    FirstSeen = firstSeen,
                    LastSeen = lastSeen,
                    QueuedTogether = queueKnown ? queued : null,
                    KnownDeathEncounters = knownDeaths,
                    TotalDeaths = knownDeaths == 0 ? null : totalDeaths,
                    DifferentDuties = duties.Count,
                    DeathlessEncounters = deathless,
                    SproutEncounters = sprouts,
                    MentorEncounters = mentors,
                    TeammateEncounters = teammates,
                    EnemyEncounters = enemies
                };
                people.Add(row);
                if (row.TimesSeen > 1) repeats++;
                if (target.Matches(row.Race, row.Gender)) matching++;
            }
            data.MatchingPeople = matching;
            data.RepeatPlayers = repeats;
            data.People = people;
        }

        private PeopleViewData? displayedPeople;
        private object? displayedPeopleScope;

        private void DrawPeopleTab()
        {
            var data = PreparePeopleView(true);
            if (data == null || (data.People == null && !PrepareResults(data.Encounters, BuildPeopleRows(data))))
            {
                if (displayedPeople != null && Equals(displayedPeopleScope, PreviewScope))
                {
                    ImGui.BeginDisabled();
                    try { DrawPeopleList(displayedPeople, ImGui.GetContentRegionAvail().Y, ImGui.GetID(string.Empty), preview: true); }
                    finally { ImGui.EndDisabled(); }
                }
                return;
            }
            displayedPeople = data;
            displayedPeopleScope = PreviewScope;
            var people = data.People!;
            ResolvePeopleSelection(data);
            DrawSectionHeading("Players You've Met");
            DrawColumnsButton("People");
            ImGui.Spacing();
            if (people.Count == 0)
            {
                if (data.Records.Count == 0) DrawEmptyHistory(true);
                else DrawEmptyResults("No matching players", minimumEncounters > 1
                    ? $"Try lowering the minimum of {minimumEncounters:N0} encounters."
                    : "Check the player filters and who you’re counting.");
                return;
            }
            var repeatShare = (double)data.RepeatPlayers / people.Count;
            ImGui.TextWrapped($"{people.Count:N0} unique players  ·  {people.Count - data.RepeatPlayers:N0} seen once  ·  {data.RepeatPlayers:N0} seen again ({repeatShare:0.#%})");
            ImGui.PushTextWrapPos();
            try { ImGui.TextDisabled($"{data.MatchingPeople} {EncounterTargetLabel}. Double-click for details."); }
            finally { ImGui.PopTextWrapPos(); }
            ImGui.Spacing();
            DrawPeopleList(data, ImGui.GetContentRegionAvail().Y, ImGui.GetID(string.Empty));
        }

        private IComparable? PeopleSortValue(PeopleTableRow player, int column) => column switch
        {
            1 => DisplayPlayerWorld(player.World),
            2 => player.Race,
            3 => player.Gender,
            4 => player.TimesSeen,
            5 => player.TotalDeaths,
            6 => player.AverageDeaths,
            7 => player.FirstSeen,
            8 => player.LastSeen,
            9 => player.DifferentDuties,
            10 => player.KnownDeathEncounters,
            11 => player.DeathlessEncounters,
            12 => player.SproutEncounters,
            13 => player.MentorEncounters,
            14 => PvpTableStatisticValue(player.Pvp, 0),
            15 => PvpTableStatisticValue(player.Pvp, 1),
            16 => PvpTableStatisticValue(player.Pvp, 2),
            17 => player.TeammateEncounters,
            18 => player.EnemyEncounters,
            34 => player.QueuedTogether,
            >= 19 and <= 33 => PvpTableStatisticValue(player.Pvp, column - 16),
            _ => DisplayPlayerName(player.Name, player.World)
        };

        private Task<int[]>? peopleSortWork;

        private IEnumerable<int> SortPeople(PeopleViewData data, List<PeopleTableRow> people, int column, bool ascending)
        {
            var keys = new (string Name, IComparable? Value)[people.Count];
            for (var i = 0; i < people.Count; i++)
            {
                if (i % 256 == 255) yield return 0;
                var player = people[i];
                keys[i] = (DisplayPlayerName(player.Name, player.World), column == 0 ? null : PeopleSortValue(player, column));
            }

            int[] order;
            if (people.Count < 1000 || resultsStart == 0)
                order = OrderPeople(keys, column, ascending);
            else
            {
                // A previous sort may still be finishing after the filter or column changed.
                while (peopleSortWork is { IsCompleted: false }) yield return WaitForWorker;
                peopleSortWork = StartPeopleSort(keys, column, ascending);
                while (!peopleSortWork.IsCompleted) yield return WaitForWorker;
                var finished = peopleSortWork;
                peopleSortWork = null;
                if (!finished.IsCompletedSuccessfully)
                {
                    WorldLog?.Warning(finished.Exception, "Could not sort the People table.");
                    yield break;
                }
                order = finished.Result;
            }

            var sorted = new List<PeopleTableRow>(order.Length);
            foreach (var index in order)
            {
                if (sorted.Count % 2048 == 2047) yield return 0;
                sorted.Add(people[index]);
            }
            data.People = sorted;
        }

        // Pass only copied strings and scalar values to the worker, never rows or history.
        private static Task<int[]> StartPeopleSort((string Name, IComparable? Value)[] keys, int column, bool ascending) =>
            Task.Run(() => OrderPeople(keys, column, ascending));

        private static int[] OrderPeople((string Name, IComparable? Value)[] keys, int column, bool ascending)
        {
            var indices = Enumerable.Range(0, keys.Length);
            if (column == 0)
                return (ascending ? indices.OrderBy(i => keys[i].Name) : indices.OrderByDescending(i => keys[i].Name)).ToArray();
            return SortTableRows(indices, i => keys[i].Value, ascending, i => keys[i].Name).ToArray();
        }

        private void DrawPeopleList(PeopleViewData data, float height, uint tableScope, bool preview = false)
        {
            var people = GetPeopleRows(data);
            ImGuiP.PushOverrideID(tableScope);
            try
            {
                if (people.Count > 0 && BeginConfiguredTable("People", "peopleTable", verticalScroll: true,
                        height: Math.Max(1, height), fitRows: people.Count))
                {
                    try
                    {
                        SetupConfiguredColumns("People", scrollable: true);

                        var sortSpecs = ImGui.TableGetSortSpecs();
                        var sortColumn = sortSpecs.SpecsCount > 0 && IsTableColumnVisible("People", ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex))
                            ? ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex) : 0;
                        var direction = sortSpecs.SpecsCount > 0 && sortColumn == ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex)
                            ? sortSpecs.Specs.SortDirection : ImGuiSortDirection.Ascending;
                        if (!preview && (sortSpecs.SpecsDirty || data.PeopleSort != (sortColumn, (int)direction)))
                        {
                            if (!PrepareResults((people, sortColumn, direction),
                                SortPeople(data, people, sortColumn, direction == ImGuiSortDirection.Ascending), showStatus: false))
                            {
                                ImGui.TableNextRow();
                                ImGui.TableSetColumnIndex(0);
                                ImGui.TextDisabled("Sorting...");
                                return;
                            }
                            people = data.People!;
                            data.PeopleSort = (sortColumn, (int)direction);
                            sortSpecs.SpecsDirty = false;
                        }

                        var selected = preview ? null : ResolvePeopleSelection(data);
                        var clipper = ImGui.ImGuiListClipper();
                        try
                        {
                            clipper.Begin(people.Count);
                            while (clipper.Step())
                            {
                                for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                                {
                                    var player = people[i];
                                    ImGui.TableNextRow();
                                    SetConfiguredColumnIndex(0);
                                    DrawPlayerNoteIcon(GetPlayerNote(player.Name, player.World));
                                    if (ImGui.Selectable($"{DisplayPlayerName(player.Name, player.World)}###person{player.Name}@{player.World}", ReferenceEquals(player, selected), ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick))
                                    {
                                        SelectPeopleRow(player, ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left));
                                    }
                                    if (ImGui.BeginPopupContextItem($"PeopleContext{player.Name}@{player.World}"))
                                    {
                                        try
                                        {
                                            if (ImGui.MenuItem("View profile")) SelectPeopleRow(player, true);
                                            if (ImGui.MenuItem("Open history window"))
                                                OpenPeopleHistoryWindow(player);
                                            ImGui.BeginDisabled(config.AnonymousMode);
                                            try
                                            {
                                                var noteAction = config.AnonymousMode ? "Player note"
                                                    : string.IsNullOrEmpty(GetPlayerNote(player.Name, player.World)) ? "Add note" : "Edit note";
                                                if (ImGui.MenuItem(noteAction))
                                                    OpenPlayerNote(player.Name, player.World);
                                            }
                                            finally { ImGui.EndDisabled(); }
                                        }
                                        finally { ImGui.EndPopup(); }
                                    }
                                    DrawTableCell(1, DisplayPlayerWorld(player.World));
                                    DrawTableCell(2, player.Race);
                                    DrawTableCell(3, player.Gender);
                                    DrawTableCell(4, player.TimesSeen.ToString());
                                    DrawTableCell(5, player.TotalDeaths?.ToString() ?? "-");
                                    DrawTableCell(6, player.AverageDeaths?.ToString("F2") ?? "-");
                                    DrawTableCell(7, player.FirstSeen.ToString("yyyy-MM-dd HH:mm"));
                                    DrawTableCell(8, player.LastSeen.ToString("yyyy-MM-dd HH:mm"));
                                    DrawTableCell(9, player.DifferentDuties.ToString());
                                    DrawTableCell(10, player.KnownDeathEncounters.ToString());
                                    DrawTableCell(11, player.DeathlessEncounters.ToString());
                                    DrawTableCell(12, player.SproutEncounters.ToString());
                                    DrawTableCell(13, player.MentorEncounters.ToString());
                                    DrawTableCell(14, PvpTableStatisticText(player.Pvp, 0));
                                    DrawTableCell(15, PvpTableStatisticText(player.Pvp, 1));
                                    DrawTableCell(16, PvpTableStatisticText(player.Pvp, 2));
                                    DrawTableCell(17, player.TeammateEncounters.ToString());
                                    DrawTableCell(18, player.EnemyEncounters.ToString());
                                    DrawPvpStatisticCells(19, player.Pvp, includeScores: false);
                                    DrawTableCell(34, player.QueuedTogether?.ToString() ?? "-");
                                }
                            }
                        }
                        finally
                        {
                            clipper.Destroy();
                        }
                    }
                    finally
                    {
                        EndStyledTable();
                    }
                }
            }
            finally { ImGui.PopID(); }
        }

        private string historyDutySearch = string.Empty;
        private (string? Name, string? World)? historySearchPlayer;
        private List<PlayerEncounter>? historySearchSource;
        private string? historySearchQuery;
        private List<PlayerEncounter> historySearchResults = new();

        private List<PlayerEncounter> GetHistorySearchResults(List<PlayerEncounter> encounters)
        {
            var query = historyDutySearch.Trim();
            if (ReferenceEquals(historySearchSource, encounters) && historySearchQuery == query)
                return historySearchResults;

            historySearchResults = query.Length == 0 ? encounters : encounters
                .Where(entry => entry.Record.DutyName.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToList();
            historySearchSource = encounters;
            historySearchQuery = query;
            return historySearchResults;
        }

        private List<PlayerEncounter>? historySortSource;
        private (int Column, bool Ascending)? historySort;
        private List<PlayerEncounter> sortedHistory = new();

        private List<PlayerEncounter> GetSortedPlayerHistory(List<PlayerEncounter> encounters, int column, bool ascending)
        {
            if (ReferenceEquals(historySortSource, encounters) && historySort == (column, ascending))
                return sortedHistory;

            sortedHistory = SortTableRows(encounters, entry => column switch
            {
                0 => entry.Record.DutyName,
                1 => DutyClassification.DisplayType(entry.Record),
                2 => entry.Player.Job,
                3 => entry.Record.Timestamp,
                4 => EffectiveDeaths(entry.Record, entry.Player),
                _ => entry.Record.Timestamp
            }, ascending, entry => entry.Record.DutyName);
            historySortSource = encounters;
            historySort = (column, ascending);
            return sortedHistory;
        }

        private void DrawPlayerHistory(PeopleTableRow? selected)
        {
            ImGui.SetNextWindowSize(new Vector2(760, 440), ImGuiCond.FirstUseEver);
            bool isOpen = showPlayerHistory;
            try
            {
                if (ImGui.Begin("Player Duty History###DutyTrackerPlayerHistory", ref isOpen))
                {
                    ImGui.TextWrapped(DisplayPlayerIdentity(historyPlayerName ?? string.Empty, historyPlayerWorld ?? string.Empty));
                    ImGui.TextWrapped(historyUsesAllRecords
                        ? "All duties recorded with this player."
                        : "Shared duties matching your filters.");
                    ImGui.Separator();
                    ImGui.Spacing();

                    var playerKey = (historyPlayerName, historyPlayerWorld);
                    var resetScroll = historySearchPlayer != playerKey;
                    if (resetScroll)
                    {
                        historySearchPlayer = playerKey;
                        historyDutySearch = string.Empty;
                    }
                    var clearWidth = ImGui.CalcTextSize("Clear").X + ImGui.GetStyle().FramePadding.X * 2;
                    ImGui.SetNextItemWidth(Math.Max(1, ImGui.GetContentRegionAvail().X -
                        clearWidth - ImGui.GetStyle().ItemSpacing.X));
                    resetScroll |= ImGui.InputTextWithHint("##HistoryDutySearch", "Search duties...",
                        ref historyDutySearch, 256);
                    ImGui.SameLine();
                    ImGui.BeginDisabled(historyDutySearch.Length == 0);
                    try
                    {
                        if (ImGui.Button("Clear"))
                        {
                            historyDutySearch = string.Empty;
                            resetScroll = true;
                        }
                    }
                    finally { ImGui.EndDisabled(); }
                    ImGui.Spacing();

                    if (historyLookup.Steps != null) ImGui.TextDisabled("Updating results...");
                    else if (selected == null || selected.Encounters.Count == 0)
                    {
                        ImGui.TextWrapped(historyUsesAllRecords ? "No recorded duties with this player."
                            : "No matching duties with this player. Try widening the date range.");
                    }
                    else
                    {
                        ImGui.TextWrapped($"{selected.TimesSeen:N0} encounters  ·  Deaths recorded in {selected.KnownDeathEncounters:N0}  ·  Total deaths: {selected.TotalDeaths?.ToString() ?? "-"}  ·  Average: {selected.AverageDeaths?.ToString("F2") ?? "-"}");
                        ImGui.Spacing();
                        DrawPlayerNotePreview(selected);

                        var history = GetHistorySearchResults(selected.Encounters);
                        if (!string.IsNullOrWhiteSpace(historyDutySearch))
                        {
                            ImGui.TextDisabled($"Showing {history.Count} of {selected.Encounters.Count} duties");
                            ImGui.Spacing();
                        }
                        var scrollHistory = ImGui.GetContentRegionAvail().X < ImGui.GetFontSize() * 36;
                        if (history.Count == 0)
                        {
                            ImGui.TextUnformatted("No duties match your search. Try part of the duty name.");
                        }
                        else if (BeginStyledTable(
                            "playerHistoryTable", 5,
                            (scrollHistory ? ImGuiTableFlags.ScrollX : ImGuiTableFlags.None) |
                            ImGuiTableFlags.Borders |
                            ImGuiTableFlags.RowBg |
                            ImGuiTableFlags.ScrollY |
                            ImGuiTableFlags.Resizable |
                            ImGuiTableFlags.Sortable |
                            ImGuiTableFlags.SizingStretchProp,
                            new Vector2(0, FittedTableHeight("playerHistoryTable", history.Count, scrollHistory,
                                maxHeight: Math.Max(1, ImGui.GetContentRegionAvail().Y)))))
                        {
                            try
                            {
                                ImGui.TableSetupScrollFreeze(0, 1);
                                var flexible = scrollHistory ? ImGuiTableColumnFlags.WidthFixed : ImGuiTableColumnFlags.WidthStretch;
                                var unit = scrollHistory ? ImGui.GetFontSize() * 5 : 1f;
                                ImGui.TableSetupColumn("Duty", flexible, 3 * unit);
                                ImGui.TableSetupColumn("Type", flexible, 2 * unit);
                                ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 3.5f);
                                ImGui.TableSetupColumn("Started",
                                    ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending | flexible, 2 * unit);
                                ImGui.TableSetupColumn("Deaths", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 5);
                                ImGui.TableHeadersRow();

                                var sortSpecs = ImGui.TableGetSortSpecs();
                                var column = sortSpecs.SpecsCount > 0 ? sortSpecs.Specs.ColumnIndex : 3;
                                var ascending = sortSpecs.SpecsCount > 0 &&
                                    sortSpecs.Specs.SortDirection == ImGuiSortDirection.Ascending;
                                resetScroll |= sortSpecs.SpecsDirty;
                                history = GetSortedPlayerHistory(history, column, ascending);
                                sortSpecs.SpecsDirty = false;
                                if (resetScroll) ImGui.SetScrollY(0);

                                var clipper = ImGui.ImGuiListClipper();
                                try
                                {
                                    clipper.Begin(history.Count);
                                    while (clipper.Step())
                                    {
                                        for (int i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                                        {
                                            var entry = history[i];
                                            ImGui.TableNextRow();
                                            ImGui.TableSetColumnIndex(0);
                                            if (ImGui.Selectable($"{entry.Record.DutyName}###history{GetRecordUiId(entry.Record)}"))
                                            {
                                                selectedRecord = entry.Record;
                                                showDetailWindow = true;
                                            }
                                            if (ImGui.IsItemHovered())
                                                ImGui.SetTooltip($"{entry.Record.DutyName}\n{DutyClassification.DisplayType(entry.Record)} · {entry.Record.Timestamp:yyyy-MM-dd HH:mm}");
                                            ImGui.TableSetColumnIndex(1);
                                            ImGui.TextUnformatted(DutyClassification.DisplayType(entry.Record));
                                            ImGui.TableSetColumnIndex(2);
                                            ImGui.TextUnformatted(entry.Player.Job);
                                            ImGui.TableSetColumnIndex(3);
                                            ImGui.TextUnformatted(entry.Record.Timestamp.ToString("yyyy-MM-dd HH:mm"));
                                            ImGui.TableSetColumnIndex(4);
                                            ImGui.TextUnformatted(EffectiveDeaths(entry.Record, entry.Player)?.ToString() ?? "-");

                                        }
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
                }
            }
            finally
            {
                ImGui.End();
            }
            showPlayerHistory = isOpen;
        }
    }
}
