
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

        private readonly struct PlayerEncounter
        {
            public required DutyRecord Record { get; init; }
            public required PartyMemberSnapshot Player { get; init; }
            public int Id { get; init; }
        }

        private sealed record PeopleViewData(List<DutyRecord> Records, List<PlayerEncounter> Encounters)
        {
            public PeopleList? People { get; set; }
            public (int Column, int Direction)? PeopleSort { get; set; }
            public int MatchingPeople { get; set; }
            public int RepeatPlayers { get; set; }
        }

        private struct PersonTotals
        {
            public int Id, First, Last, Seen, Deaths, Known, Duties, Deathless, Sprouts, Mentors, Teammates, Enemies, Queued;
            public bool HasPvp, QueueKnown, Ordered;
            public string Race, Gender;
            public DateTime FirstSeen, LastSeen;
        }

        // One array of totals for everyone. Row objects are made only for players that are drawn or opened.
        private sealed class PeopleList(PlayerDirectory directory, List<PlayerEncounter> encounters, int[] next, int[] people, PersonTotals[] totals, int count)
            : IReadOnlyList<PeopleTableRow>
        {
            public int[]? Order;
            private readonly Dictionary<int, PeopleTableRow> rows = new();
            public int Count => count;
            public ref PersonTotals Totals(int person) => ref totals[person];
            public (string Name, string World) Identity(int person) => directory[totals[person].Id];
            public PeopleTableRow Row(int person) =>
                rows.TryGetValue(person, out var row) ? row : rows[person] = new PeopleTableRow(this, person);
            public PeopleTableRow this[int index] => Row(Order == null ? index : Order[index]);
            public PeopleTableRow? Find(int id) => id < people.Length && people[id] > 0 ? Row(people[id] - 1) : null;
            public List<PlayerEncounter> Entries(int person)
            {
                var result = new List<PlayerEncounter>(totals[person].Seen);
                for (var i = totals[person].First; i >= 0; i = next[i]) result.Add(encounters[i]);
                return result;
            }
            public IEnumerator<PeopleTableRow> GetEnumerator() { for (var i = 0; i < count; i++) yield return this[i]; }
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private sealed class PeopleTableRow(PeopleList list, int person)
        {
            private ref PersonTotals Totals => ref list.Totals(person);
            public string Name => list.Identity(person).Name;
            public string World => list.Identity(person).World;
            public string Race => Totals.Race;
            public string Gender => Totals.Gender;
            private List<PlayerEncounter>? newestFirst;
            public List<PlayerEncounter> Encounters => newestFirst ??= Totals.Ordered
                ? list.Entries(person) : list.Entries(person).OrderByDescending(e => e.Record.Timestamp).ToList();
            public int? QueuedTogether => Totals.QueueKnown ? Totals.Queued : null;
            public int TimesSeen => Totals.Seen;
            public int? TotalDeaths => Totals.Known == 0 ? null : Totals.Deaths;
            public int KnownDeathEncounters => Totals.Known;
            public DateTime FirstSeen => Totals.FirstSeen;
            public DateTime LastSeen => Totals.LastSeen;
            public int DifferentDuties => Totals.Duties;
            public int DeathlessEncounters => Totals.Deathless;
            public int SproutEncounters => Totals.Sprouts;
            public int MentorEncounters => Totals.Mentors;
            public long? PvpDamage => Pvp.Damage;
            public long? PvpKills => Pvp.Kills;
            public long? PvpAssists => Pvp.Assists;
            public int TeammateEncounters => Totals.Teammates;
            public int EnemyEncounters => Totals.Enemies;
            private static readonly PvpStatistics NoScores = new();
            private PvpStatistics? pvp;
            public PvpStatistics Pvp => Totals.HasPvp ? (pvp ??= BuildPvpStatistics(list.Entries(person))) : NoScores;
            public double? AverageDeaths => KnownDeathEncounters == 0 ? null : (double?)TotalDeaths / KnownDeathEncounters;
        }

        private int PlayerId(PlayerEncounter entry) => entry.Id != 0 ? entry.Id : config.History.Players.Resolve(config, entry.Player);

        private static void Fit(ref int[] values, int id)
        {
            if (id >= values.Length) Array.Resize(ref values, Math.Max(id + 1, values.Length * 2));
        }

        private IEnumerable<int> BuildPeopleView(DateTime now)
        {
            var localPlayerName = localPlayerLabel;
            var directory = config.History.Players;
            int scanned = 0, size = 0;
            foreach (var record in config.History.Records)
            {
                if (++scanned % 1024 == 0) yield return 0;
                size += record.Party.Count;
            }
            var records = new List<DutyRecord>(config.History.Records.Count);
            var encounters = new List<PlayerEncounter>(size);
            var lastDuty = new int[directory.Capacity + 64];
            var visited = new HashSet<DutyRecord>(config.History.Records.Count, ReferenceEqualityComparer.Instance);
            foreach (var record in config.History.Records)
            {
                if (++scanned % 32 == 0) yield return 0;
                if (!record.Completed || !MatchesDutyFilters(record, now)) continue;
                records.Add(record);
                if (!visited.Add(record)) continue;
                foreach (var player in record.Party)
                {
                    if ((!IncludeSelfInView && IsRecordingPlayer(record, player, localPlayerName)) ||
                        !MatchesPlayerFilters(player))
                        continue;
                    var id = directory.Resolve(config, player);
                    Fit(ref lastDuty, id);
                    if (lastDuty[id] == records.Count) continue;
                    lastDuty[id] = records.Count;
                    encounters.Add(new PlayerEncounter { Record = record, Player = player, Id = id });
                }
            }
            if (minimumEncounters > 1)
            {
                var counts = new int[directory.Capacity];
                foreach (var encounter in encounters)
                {
                    if (++scanned % 4096 == 0) yield return 0;
                    counts[encounter.Id]++;
                }
                var kept = 0;
                for (var i = 0; i < encounters.Count; i++)
                {
                    if (i % 4096 == 4095) yield return 0;
                    var entry = encounters[i];
                    if (counts[entry.Id] >= minimumEncounters) encounters[kept++] = entry;
                }
                encounters.RemoveRange(kept, encounters.Count - kept);
            }
            peopleViewData = new PeopleViewData(records, encounters);
        }

        private PeopleList GetPeopleRows(PeopleViewData data)
        {
            if (data.People == null)
                foreach (var _ in BuildPeopleRows(data)) { }
            return data.People!;
        }

        private IEnumerable<int> BuildPeopleRows(PeopleViewData data, bool single = false)
        {
            int scanned = 0, repeats = 0, matching = 0, count = 0;
            var directory = config.History.Players;
            var entries = data.Encounters;
            // Link each player's encounters in place instead of giving every player a list.
            var next = new int[entries.Count];
            var person = single ? Array.Empty<int>() : new int[directory.Capacity];
            yield return 0;
            foreach (var entry in entries)
            {
                if (++scanned % 4096 == 0) yield return 0;
                if (single) { count = 1; break; }
                if (person[entry.Id] == 0) person[entry.Id] = ++count;
            }
            var totals = new PersonTotals[count];
            yield return 0;
            for (var i = 0; i < entries.Count; i++)
            {
                if (++scanned % 2048 == 0) yield return 0;
                ref var row = ref totals[single ? 0 : person[entries[i].Id] - 1];
                if (row.Seen++ == 0) { row.Id = entries[i].Id; row.First = i; }
                else next[row.Last] = i;
                row.Last = i;
                next[i] = -1;
            }

            var duties = new HashSet<string>();
            var races = new Dictionary<string, (int Count, DateTime Last)>();
            var target = CurrentTarget;
            for (var i = 0; i < count; i++)
            {
                if (++scanned % 128 == 0) yield return 0;
                CountPerson(ref totals[i], entries, next, duties, races);
                if (totals[i].Seen > 1) repeats++;
                if (target.Matches(totals[i].Race, totals[i].Gender)) matching++;
            }
            data.MatchingPeople = matching;
            data.RepeatPlayers = repeats;
            data.People = new PeopleList(directory, entries, next, person, totals, count);
        }

        private void CountPerson(ref PersonTotals row, List<PlayerEncounter> entries, int[] next,
            HashSet<string> duties, Dictionary<string, (int Count, DateTime Last)> races)
        {
            duties.Clear();
            races.Clear();
            row.Ordered = true;
            row.FirstSeen = DateTime.MaxValue;
            row.LastSeen = DateTime.MinValue;
            string? gender = null;
            for (var i = row.First; i >= 0; i = next[i])
            {
                var entry = entries[i];
                if (EffectiveDeaths(entry.Record, entry.Player) is int deaths)
                {
                    row.Known++;
                    row.Deaths = checked(row.Deaths + deaths);
                    if (deaths == 0) row.Deathless++;
                }
                if (row.Seen > 1) duties.Add(entry.Record.DutyName);
                row.QueueKnown |= entry.Record.PremadeCount.HasValue;
                if (entry.Player.QueuedTogether) row.Queued++;
                var timestamp = entry.Record.Timestamp;
                if (timestamp > row.FirstSeen) row.Ordered = false;
                if (timestamp < row.FirstSeen) row.FirstSeen = timestamp;
                if (timestamp > row.LastSeen) row.LastSeen = timestamp;
                var race = entry.Player.Race;
                if (!string.IsNullOrWhiteSpace(race) && race != "Unknown")
                {
                    var stats = races.GetValueOrDefault(race);
                    races[race] = (stats.Count + 1, timestamp > stats.Last ? timestamp : stats.Last);
                }
                if (gender == null && !string.IsNullOrWhiteSpace(entry.Player.Gender) && entry.Player.Gender != "Unknown")
                    gender = entry.Player.Gender;
                if (GetPlayerStatus(entry.Player) == "Sprout") row.Sprouts++;
                if (IsMentor(entry.Player)) row.Mentors++;
                if (entry.Record.DutyType == "PvP")
                {
                    row.HasPvp = true;
                    if (entry.Player.PvPIsEnemy == false) row.Teammates++;
                    if (entry.Player.PvPIsEnemy == true) row.Enemies++;
                }
            }
            row.Duties = row.Seen > 1 ? duties.Count : 1;
            row.Race = "Unknown";
            row.Gender = gender ?? "Unknown";
            (int Count, DateTime Last) best = default;
            foreach (var (name, stats) in races)
            {
                if (best.Count > 0 && (config.UseMostRecentPlayerRace
                    ? stats.Last <= best.Last : stats.CompareTo(best) <= 0)) continue;
                row.Race = name;
                best = stats;
            }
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
            var people = data.People!;
            ResolvePeopleSelection(data);
            DrawSectionHeading("Players You've Met");
            DrawColumnsButton("People");
            ImGui.Spacing();
            if (people.Count == 0)
            {
                displayedPeople = null;
                displayedPeopleScope = null;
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

        private IComparable? PeopleSortValue(PeopleList people, int person, int column)
        {
            ref var player = ref people.Totals(person);
            return column switch
            {
                1 => DisplayPlayerWorld(people.Identity(person).World),
                2 => player.Race,
                3 => player.Gender,
                4 => player.Seen,
                5 => player.Known == 0 ? null : player.Deaths,
                6 => player.Known == 0 ? null : (double)player.Deaths / player.Known,
                7 => player.FirstSeen,
                8 => player.LastSeen,
                9 => player.Duties,
                10 => player.Known,
                11 => player.Deathless,
                12 => player.Sprouts,
                13 => player.Mentors,
                17 => player.Teammates,
                18 => player.Enemies,
                34 => player.QueueKnown ? player.Queued : null,
                >= 14 and <= 33 => PvpTableStatisticValue(player.HasPvp ? people.Row(person).Pvp : NoPvpScores, column <= 16 ? column - 14 : column - 16),
                _ => DisplayPlayerName(people.Identity(person).Name, people.Identity(person).World)
            };
        }

        private static readonly PvpStatistics NoPvpScores = new();

        private Task<int[]>? peopleSortWork;

        private IEnumerable<int> SortPeople(PeopleViewData data, PeopleList people, int column, bool ascending)
        {
            var keys = new (string Name, IComparable? Value)[people.Count];
            for (var i = 0; i < people.Count; i++)
            {
                if (i % 256 == 255) yield return 0;
                var person = people.Order == null ? i : people.Order[i];
                var (name, world) = people.Identity(person);
                keys[i] = (DisplayPlayerName(name, world), column == 0 ? null : PeopleSortValue(people, person, column));
            }

            int[] order;
            if (people.Count < 1000 || resultMode == ResultMode.Synchronous)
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

            // Keep the same rows and change only their order.
            if (people.Order is { } shown)
                for (var i = 0; i < order.Length; i++) order[i] = shown[order[i]];
            people.Order = order;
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
                            if (PrepareResults((people, sortColumn, direction),
                                SortPeople(data, people, sortColumn, direction == ImGuiSortDirection.Ascending), showStatus: false))
                            {
                                data.PeopleSort = (sortColumn, (int)direction);
                                sortSpecs.SpecsDirty = false;
                            }
                            else if (data.PeopleSort == null)
                            {
                                // New results have no order yet, so keep the previous list on screen.
                                if (displayedPeople == null || !Equals(displayedPeopleScope, PreviewScope))
                                {
                                    ImGui.TableNextRow();
                                    ImGui.TableSetColumnIndex(0);
                                    ImGui.TextDisabled("Sorting...");
                                    return;
                                }
                                people = displayedPeople.People!;
                                preview = true;
                            }
                        }
                        if (!preview)
                        {
                            displayedPeople = data;
                            displayedPeopleScope = PreviewScope;
                        }

                        var selected = preview ? null : ResolvePeopleSelection(data);
                        var clipper = ImGui.ImGuiListClipper();
                        ImGui.BeginDisabled(preview);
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
                            ImGui.EndDisabled();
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
