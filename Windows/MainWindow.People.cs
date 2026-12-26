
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
        }

        private sealed class PeopleTableRow
        {
            public required string Name { get; init; }
            public required string World { get; init; }
            public required string Race { get; init; }
            public required string Gender { get; init; }
            public required List<PlayerEncounter> Encounters { get; init; }
            public int? QueuedTogether { get; init; }
            public int TimesSeen => Encounters.Count;
            public required int? TotalDeaths { get; init; }
            public required int KnownDeathEncounters { get; init; }
            public DateTime FirstSeen => Encounters[^1].Record.Timestamp;
            public DateTime LastSeen => Encounters[0].Record.Timestamp;
            public required int DifferentDuties { get; init; }
            public required int DeathlessEncounters { get; init; }
            public required int SproutEncounters { get; init; }
            public required int MentorEncounters { get; init; }
            public long? PvpDamage { get; init; }
            public long? PvpKills { get; init; }
            public long? PvpAssists { get; init; }
            public int TeammateEncounters { get; init; }
            public int EnemyEncounters { get; init; }
            public PvpStatistics Pvp { get; init; } = new();
            public double? AverageDeaths => KnownDeathEncounters == 0 ? null : (double?)TotalDeaths / KnownDeathEncounters;
        }

        private List<PlayerEncounter> GetMatchingPlayerEncounters(IEnumerable<DutyRecord> records)
        {
            var localPlayerName = objectTable.LocalPlayer?.Name.TextValue;
            var encounters = new List<PlayerEncounter>();
            var seenByRecord = new Dictionary<DutyRecord, HashSet<(string Name, string World)>>();
            foreach (var record in records)
            {
                if (!seenByRecord.TryGetValue(record, out var seen))
                {
                    seen = new HashSet<(string Name, string World)>(record.Party.Count);
                    seenByRecord.Add(record, seen);
                }
                foreach (var player in record.Party)
                {
                    if ((!config.IncludeSelfInStatistics && IsRecordingPlayer(record, player, localPlayerName)) ||
                        !MatchesPlayerFilters(player))
                        continue;
                    var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
                    if (seen.Add(identity))
                        encounters.Add(new PlayerEncounter { Record = record, Player = player });
                }
            }
            if (minimumEncounters <= 1)
                return encounters;

            var qualifiedPlayers = encounters
                .GroupBy(encounter => PlayerIdentityLinks.Resolve(config, encounter.Player.Name, encounter.Player.World))
                .Where(group => group.Select(encounter => encounter.Record)
                    .Distinct(ReferenceEqualityComparer.Instance).Count() >= minimumEncounters)
                .Select(group => group.Key).ToHashSet();
            return encounters.Where(encounter =>
                qualifiedPlayers.Contains(PlayerIdentityLinks.Resolve(config, encounter.Player.Name, encounter.Player.World))).ToList();
        }

        private string GetPlayerRace(IEnumerable<PlayerEncounter> encounters)
        {
            var known = encounters.Where(entry => !string.IsNullOrWhiteSpace(entry.Player.Race) && entry.Player.Race != "Unknown");
            if (config.UseMostRecentPlayerRace)
                return known.OrderByDescending(entry => entry.Record.Timestamp)
                    .Select(entry => entry.Player.Race).FirstOrDefault() ?? "Unknown";

            return known.GroupBy(entry => entry.Player.Race)
                .OrderByDescending(race => race.Count())
                .ThenByDescending(race => race.Max(entry => entry.Record.Timestamp))
                .Select(race => race.Key).FirstOrDefault() ?? "Unknown";
        }

        private List<PeopleTableRow> GetPeopleRows(PlayerViewData data)
        {
            if (data.People != null)
                return data.People;

            var people = data.Encounters
                .GroupBy(x => PlayerIdentityLinks.Resolve(config, x.Player.Name, x.Player.World))
                .Select(group =>
                {
                    int knownDeaths = 0, totalDeaths = 0, deathless = 0;
                    int sprouts = 0, mentors = 0, teammates = 0, enemies = 0;
                    bool hasPvp = false;
                    var duties = new HashSet<string>();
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
                    var pvp = hasPvp ? BuildPvpStatistics(group) : new PvpStatistics();
                    return new PeopleTableRow
                    {
                        Name = group.Key.Name,
                        World = group.Key.World,
                        Race = GetPlayerRace(group),
                        Gender = gender ?? "Unknown",
                        Encounters = group.OrderByDescending(entry => entry.Record.Timestamp).ToList(),
                        QueuedTogether = group.Any(e => e.Record.PremadeCount.HasValue)
                            ? group.Count(e => e.Player.QueuedTogether) : null,
                        KnownDeathEncounters = knownDeaths,
                        TotalDeaths = knownDeaths == 0 ? null : totalDeaths,
                        DifferentDuties = duties.Count,
                        DeathlessEncounters = deathless,
                        SproutEncounters = sprouts,
                        MentorEncounters = mentors,
                        Pvp = pvp,
                        PvpDamage = pvp.Damage,
                        PvpKills = pvp.Kills,
                        PvpAssists = pvp.Assists,
                        TeammateEncounters = teammates,
                        EnemyEncounters = enemies
                    };
                })
                .ToList();

            data.People = people;
            data.RepeatPlayers = people.Count(player => player.TimesSeen > 1);
            data.MatchingPeople = people.Count(player => MatchesEncounterTarget(player.Race, player.Gender));
            return people;
        }

        private void DrawPeopleTab()
        {
            var data = GetPlayerViewData();
            var people = GetPeopleRows(data);
            DrawSectionHeading("Players You've Met");
            DrawColumnsButton("People", alignRight: false);
            if (people.Count > 0)
            {
                var toggle = PeopleDetailsHidden ? "Show details" : "Hide details";
                ImGui.SameLine();
                var buttonWidth = ImGui.CalcTextSize(toggle).X + ImGui.GetStyle().FramePadding.X * 2;
                if (ImGui.GetContentRegionAvail().X < buttonWidth)
                    ImGui.NewLine();
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - buttonWidth));
                if (ImGui.SmallButton(toggle)) SetPeopleDetailsCollapsed(!PeopleDetailsHidden);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(filtersExpanded ? "Close filters and show the selected player." : "You can also double-click a player's name to hide or show details.");
            }
            ImGui.Spacing();
            if (people.Count == 0)
            {
                ResolvePeopleSelection(data);
                ImGui.TextWrapped("No players match these filters. Clear filters or lower minimum encounters to see more players.");
                return;
            }
            var repeatShare = (double)data.RepeatPlayers / people.Count;
            ImGui.TextWrapped($"{people.Count:N0} unique players  ·  {people.Count - data.RepeatPlayers:N0} seen once  ·  {data.RepeatPlayers:N0} seen again ({repeatShare:0.#%})");
            ImGui.PushTextWrapPos();
            try { ImGui.TextDisabled($"{data.MatchingPeople} {EncounterTargetLabel}. Click a name for details. Right-click for more options."); }
            finally { ImGui.PopTextWrapPos(); }
            ImGui.Spacing();
            DrawPeopleLayout(data, ImGui.GetID(string.Empty));
        }

        private void DrawPeopleList(PlayerViewData data, float height, uint tableScope)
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
                        if (sortSpecs.SpecsDirty || data.PeopleSort != (sortColumn, (int)direction))
                        {
                            people = SortTableRows(people, player => sortColumn switch
                            {
                                0 => DisplayPlayerName(player.Name, player.World),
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
                                >= 19 and <= 33 => PvpTableStatisticValue(player.Pvp, sortColumn - 16),
                                _ => DisplayPlayerName(player.Name, player.World)
                            }, direction == ImGuiSortDirection.Ascending, player => DisplayPlayerName(player.Name, player.World));
                            data.People = people;
                            data.PeopleSort = (sortColumn, (int)direction);
                            sortSpecs.SpecsDirty = false;
                        }

                        var selected = ResolvePeopleSelection(data);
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
                                        var samePlayer = selectedPeopleName == player.Name && selectedPeopleWorld == player.World;
                                        SelectPeopleRow(player);
                                        if (samePlayer && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                                            SetPeopleDetailsCollapsed(!PeopleDetailsHidden);
                                        else if (!samePlayer)
                                            SetPeopleDetailsCollapsed(false);
                                    }
                                    if (ImGui.BeginPopupContextItem($"PeopleContext{player.Name}@{player.World}"))
                                    {
                                        try
                                        {
                                            if (ImGui.MenuItem("Show details"))
                                            {
                                                SelectPeopleRow(player);
                                                SetPeopleDetailsCollapsed(false);
                                            }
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
                    ImGui.TextUnformatted(DisplayPlayerIdentity(historyPlayerName ?? string.Empty, historyPlayerWorld ?? string.Empty));
                    ImGui.TextDisabled(historyUsesAllRecords
                        ? "All duties recorded with this player."
                        : "Duties recorded with this player. Filters still apply.");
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

                    if (selected == null || selected.Encounters.Count == 0)
                    {
                        ImGui.TextDisabled(historyUsesAllRecords ? "No recorded duties with this player."
                            : "No duties with this player match these filters.");
                    }
                    else
                    {
                        ImGui.Text($"Encounters: {selected.TimesSeen}    Known death counts: {selected.KnownDeathEncounters}    Total deaths: {selected.TotalDeaths?.ToString() ?? "-"}    Average: {selected.AverageDeaths?.ToString("F2") ?? "-"}");
                        ImGui.Spacing();
                        DrawPlayerNotePreview(selected);

                        var history = GetHistorySearchResults(selected.Encounters);
                        if (!string.IsNullOrWhiteSpace(historyDutySearch))
                        {
                            ImGui.TextDisabled($"Showing {history.Count} of {selected.Encounters.Count} duties");
                            ImGui.Spacing();
                        }
                        if (history.Count == 0)
                        {
                            ImGui.TextUnformatted("No duties match your search.");
                        }
                        else if (BeginStyledTable(
                            "playerHistoryTable", 5,
                            ImGuiTableFlags.Borders |
                            ImGuiTableFlags.RowBg |
                            ImGuiTableFlags.ScrollY |
                            ImGuiTableFlags.Resizable |
                            ImGuiTableFlags.Sortable |
                            ImGuiTableFlags.SizingStretchProp,
                            new Vector2(0, FittedTableHeight("playerHistoryTable", history.Count,
                                maxHeight: Math.Max(1, ImGui.GetContentRegionAvail().Y)))))
                        {
                            try
                            {
                                ImGui.TableSetupColumn("Duty");
                                ImGui.TableSetupColumn("Type");
                                ImGui.TableSetupColumn("Job");
                                ImGui.TableSetupColumn("Started",
                                    ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending);
                                ImGui.TableSetupColumn("Deaths");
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
