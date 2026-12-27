using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    internal ITextureProvider? PartyTextures { get; set; }
    private readonly Dictionary<string, (int Column, bool Ascending)> previousPartySort = new();
    private readonly HashSet<string> previousPartySortTables = new();
    private bool showPreviousParty;
    private bool focusPreviousParty;
    private bool? previousPartyDetailedView;
    private bool ShowPartyPvpColumns => config.ShowPartyPvpOptionsInPve || tracker?.ActiveContentTypeId == 6;
    private bool PartyInfoIsDetailed => previousPartyDetailedView ?? config.PartyInfoDetailedView;
    private DutyRecord? previousPartyDuty;
    private IReadOnlyList<PreviousPartyPlayer> previousParty = Array.Empty<PreviousPartyPlayer>();

    internal void HandlePreviousPartyNotification(IReadOnlyList<PreviousPartyPlayer> players, bool clicked)
    {
        if (clicked && showPreviousParty && ReferenceEquals(previousParty, players))
        {
            showPreviousParty = false;
            focusPreviousParty = false;
            return;
        }
        OpenPreviousParty(players, focus: clicked);
    }
    internal void OpenPreviousParty(IReadOnlyList<PreviousPartyPlayer> players, bool focus = true)
    {
        if (!ReferenceEquals(previousParty, players))
        {
            previousPartySort.Clear();
            previousPartySortTables.Clear();
        }
        previousPartyDetailedView = config.PartyInfoDetailedView;
        previousParty = players;
        previousPartyDuty = tracker?.ActiveDuty;
        showPreviousParty = true;
        focusPreviousParty = focus;
    }

    private readonly Dictionary<(string Name, string World), PeopleTableRow?> familiarPlayerDetails = new();
    private (long Version, int Count, Dictionary<string, string> Aliases, bool RecentRace)? familiarDetailsKey;

    private PeopleTableRow? GetFamiliarPlayerDetails(PreviousPartyPlayer player)
    {
        var history = config.History;
        var key = (history.ChangeVersion, history.Records.Count, config.PlayerTrackAliases, config.UseMostRecentPlayerRace);
        if (familiarDetailsKey != key)
        {
            familiarPlayerDetails.Clear();
            familiarDetailsKey = key;
        }
        var identity = (player.Name, player.World);
        if (!familiarPlayerDetails.TryGetValue(identity, out var details))
        {
            details = BuildFullPlayerHistory(player.Name, player.World);
            familiarPlayerDetails[identity] = details;
        }
        return details;
    }

    private void DrawPreviousPartyWindow()
    {
        if (previousPartyDuty?.Completed == true)
        {
            showPreviousParty = false;
            focusPreviousParty = false;
            previousPartyDuty = null;
        }
        if (!showPreviousParty) return;
        var fontSize = ImGui.GetFontSize();
        var viewport = ImGui.GetMainViewport();
        var hasAlliance = previousParty.Any(player => player.IsAlliance);
        var initialRows = previousParty.Count(player => !player.IsAlliance &&
            (config.IncludeNewPartyPlayers || player.Duties > 0));
        var rowHeight = PartyInfoIsDetailed
            ? ImGui.GetTextLineHeight() + PartyInfoCellVerticalPadding * 2
            : ImGui.GetTextLineHeight() * 1.4f + 2 + ImGui.GetStyle().ItemSpacing.Y;
        var initialHeight = rowHeight * (Math.Clamp(initialRows, 1, PartyInfoIsDetailed ? 7 : 5) + 1) +
            ImGui.GetFrameHeightWithSpacing() * (hasAlliance ? 3 : 2) +
            ImGui.GetStyle().WindowPadding.Y * 2 + ImGui.GetStyle().ItemSpacing.Y;
        ImGui.SetNextWindowSize(new Vector2(fontSize * 30, initialHeight), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(Math.Min(fontSize * 22, viewport.WorkSize.X * 0.95f),
                ImGui.GetFrameHeightWithSpacing() * 3),
            viewport.WorkSize * 0.95f);
        if (focusPreviousParty)
        {
            ImGui.SetNextWindowCollapsed(false);
            ImGui.SetNextWindowFocus();
            focusPreviousParty = false;
        }
        try
        {
            if (!ImGui.Begin("Party Overview###NoumenonPreviousParty", ref showPreviousParty, ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoScrollbar))
                return;

            var visiblePlayers = previousParty.Where(player => config.IncludeNewPartyPlayers || player.Duties > 0).ToList();
            var count = visiblePlayers.Count;
            ImGui.TextUnformatted(count == previousParty.Count
                ? count == 1 ? "1 player" : $"{count} players"
                : $"{count} of {previousParty.Count} shown");
            if (count < previousParty.Count && ImGui.IsItemHovered())
                ImGui.SetTooltip("New players are hidden in Party Overview settings.");
            var detailed = PartyInfoIsDetailed;
            var toggleWidth = ImGui.CalcTextSize("Detailed view").X + ImGui.GetFrameHeight() +
                ImGui.GetStyle().ItemInnerSpacing.X;
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X < toggleWidth) ImGui.NewLine();
            if (ImGui.Checkbox("Detailed view", ref detailed))
            {
                previousPartyDetailedView = detailed;
            }
            if (detailed) DrawColumnsButton("Familiar Players", includePvp: ShowPartyPvpColumns);
            ImGui.Spacing();
            if (visiblePlayers.Count == 0)
            {
                ImGui.TextWrapped("You haven’t met anyone in this group before.");
                return;
            }

            if (hasAlliance)
            {
                var partyPlayers = visiblePlayers.Where(player => !player.IsAlliance).ToList();
                var alliancePlayers = visiblePlayers.Where(player => player.IsAlliance).ToList();
                if (ImGui.BeginTabBar("PartyInfoGroups"))
                {
                    try
                    {
                        if (ImGui.BeginTabItem($"Your Party ({partyPlayers.Count})###PartyInfoParty"))
                        {
                            try { DrawPreviousPartyContent(partyPlayers, "FamiliarPlayers"); }
                            finally { ImGui.EndTabItem(); }
                        }
                        if (ImGui.BeginTabItem($"Alliance ({alliancePlayers.Count})###PartyInfoAlliance"))
                        {
                            try { DrawPreviousPartyContent(alliancePlayers, "FamiliarPlayersAlliance"); }
                            finally { ImGui.EndTabItem(); }
                        }
                    }
                    finally { ImGui.EndTabBar(); }
                }
            }
            else
                DrawPreviousPartyContent(visiblePlayers, "FamiliarPlayers");
        }
        finally { ImGui.End(); }
    }

    private void DrawPreviousPartyContent(List<PreviousPartyPlayer> players, string id)
    {
        if (PartyInfoIsDetailed)
        {
            DrawPreviousPartyTable(players, id);
            return;
        }
        players = GetOrderedPreviousPartyPlayers(players, id);
        if (!ImGui.BeginChild(id + "Roster", Vector2.Zero, false))
        {
            ImGui.EndChild();
            return;
        }
        try
        {
            if (players.Count == 0)
            {
                ImGui.TextWrapped(config.IncludeNewPartyPlayers ? "No players found in this group."
                    : "No familiar players. Turn on Include new players in Party Overview to see everyone.");
                return;
            }
            static string PastDuties(PreviousPartyPlayer player) => player.Duties == 0 ? "New" :
                player.Duties == 1 ? "1 past duty" : $"{player.Duties} past duties";
            var width = Math.Max(1, ImGui.GetContentRegionAvail().X);
            var lineHeight = ImGui.GetTextLineHeight();
            var iconSize = lineHeight * 1.4f;
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var nameWidth = players.Max(player =>
                ImGui.CalcTextSize(DisplayPlayerName(player.Name, player.World, player.Job)).X);
            var worldWidth = players.Max(player => ImGui.CalcTextSize(DisplayPlayerWorld(player.World)).X);
            var labelWidth = players.Max(player => ImGui.CalcTextSize(PastDuties(player)).X);
            var inlineWorld = iconSize + nameWidth + worldWidth + labelWidth + spacing * 3 + 12 <= width;
            foreach (var player in players)
            {
                ImGui.PushID(player.Name + "@" + player.World);
                try
                {
                    var start = ImGui.GetCursorScreenPos();
                    var rowHeight = inlineWorld ? iconSize + 2 : lineHeight * 2 + 2;
                    var textY = inlineWorld ? MathF.Floor((rowHeight - lineHeight) / 2) : 1;
                    if (ImGui.Selectable("##Player", false, ImGuiSelectableFlags.None, new Vector2(width, rowHeight)))
                        OpenPlayerHistory(player.Name, player.World);
                    var next = ImGui.GetCursorScreenPos();
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Open duty history for " + DisplayPlayerIdentity(player.Name, player.World));
                    var iconY = inlineWorld ? MathF.Floor((rowHeight - iconSize) / 2) : 1;
                    ImGui.SetCursorScreenPos(start + new Vector2(2, iconY));
                    var icon = player.JobId == 0 ? null : PartyTextures?.GetFromGameIcon(62000 + player.JobId).GetWrapOrDefault();
                    if (icon != null)
                        ImGui.Image(icon.Handle, new Vector2(iconSize));
                    else
                        ImGui.TextDisabled(string.IsNullOrEmpty(player.Job) ? "?" : player.Job);
                    var label = PastDuties(player);
                    var labelX = start.X + width - ImGui.CalcTextSize(label).X - 4;
                    var nameX = start.X + iconSize + spacing + 4;
                    var worldX = inlineWorld ? nameX + nameWidth + spacing : nameX;
                    var nameEnd = inlineWorld ? worldX - spacing : labelX - spacing;
                    ImGui.PushClipRect(new Vector2(nameX, start.Y),
                        new Vector2(Math.Max(nameX, nameEnd), start.Y + rowHeight), true);
                    try
                    {
                        ImGui.SetCursorScreenPos(new Vector2(nameX, start.Y + textY));
                        ImGui.TextUnformatted(DisplayPlayerName(player.Name, player.World, player.Job));
                    }
                    finally { ImGui.PopClipRect(); }
                    ImGui.PushClipRect(new Vector2(worldX, start.Y),
                        new Vector2(Math.Max(worldX, labelX - spacing), start.Y + rowHeight), true);
                    try
                    {
                        ImGui.SetCursorScreenPos(new Vector2(worldX,
                            start.Y + (inlineWorld ? textY : lineHeight + 1)));
                        ImGui.TextDisabled(DisplayPlayerWorld(player.World));
                    }
                    finally { ImGui.PopClipRect(); }
                    ImGui.SetCursorScreenPos(new Vector2(labelX, start.Y + textY));
                    ImGui.TextDisabled(label);
                    ImGui.SetCursorScreenPos(next);
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.EndChild(); }
    }
    private bool PartySortVisible(int column) =>
        (column < 8 || ShowPartyPvpColumns) && IsTableColumnVisible("Familiar Players", column);

    private List<PreviousPartyPlayer> GetOrderedPreviousPartyPlayers(List<PreviousPartyPlayer> players, string id)
    {
        if (!previousPartySort.TryGetValue(id, out var sort))
            return players;
        if (!PartySortVisible(sort.Column))
        {
            previousPartySort.Remove(id);
            return players;
        }
        var column = sort.Column;
        var ascending = sort.Ascending;
        return SortTableRows(players, player => column switch
            {
                0 => DisplayPlayerName(player.Name, player.World),
                1 => DisplayPlayerWorld(player.World),
                2 => player.Duties,
                3 => GetFamiliarPlayerDetails(player)?.Encounters[0].Player.Job,
                4 => GetFamiliarPlayerDetails(player)?.Race,
                5 => GetFamiliarPlayerDetails(player)?.Gender,
                6 => GetFamiliarPlayerDetails(player)?.TotalDeaths,
                7 => GetFamiliarPlayerDetails(player)?.LastSeen,
                >= 8 and <= 25 => GetFamiliarPlayerDetails(player)?.Pvp is { } pvp
                    ? PvpTableStatisticValue(pvp, column - 8) : null,
                _ => DisplayPlayerName(player.Name, player.World)
            }, ascending, player => DisplayPlayerName(player.Name, player.World));
    }

    private void DrawPreviousPartyTable(List<PreviousPartyPlayer> visiblePlayers, string tableId)
    {
        if (visiblePlayers.Count == 0)
        {
            ImGui.PushTextWrapPos();
            try { ImGui.TextWrapped(config.IncludeNewPartyPlayers ? "No players found in this group."
                    : "No familiar players. Turn on Include new players in Party Overview to see everyone."); }
            finally { ImGui.PopTextWrapPos(); }
            return;
        }
        var includePvp = ShowPartyPvpColumns;
        if (!BeginConfiguredTable("Familiar Players", tableId, verticalScroll: true,
                height: Math.Max(1, ImGui.GetContentRegionAvail().Y),
                fitRows: visiblePlayers.Count, includePvp: includePvp))
            return;
        try
        {
            SetupConfiguredColumns("Familiar Players", scrollable: true, includePvp: includePvp);
            if (configuredTableId != null && previousPartySortTables.Add(configuredTableId))
            {
                if (previousPartySort.TryGetValue(tableId, out var savedSort) && PartySortVisible(savedSort.Column))
                    ImGuiP.TableSetColumnSortDirection(configuredColumnPositions![savedSort.Column],
                        savedSort.Ascending ? ImGuiSortDirection.Ascending : ImGuiSortDirection.Descending, false);
                else
                    ImGuiP.TableSetColumnSortDirection(0, ImGuiSortDirection.None, false);
            }
            var sortSpecs = ImGui.TableGetSortSpecs();
            if (sortSpecs.SpecsCount == 0)
                previousPartySort.Remove(tableId);
            else
                previousPartySort[tableId] = (ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex),
                    sortSpecs.Specs.SortDirection == ImGuiSortDirection.Ascending);
            var players = GetOrderedPreviousPartyPlayers(visiblePlayers, tableId);
            var showPvp = includePvp && Enumerable.Range(8, 18).Any(index => IsTableColumnVisible("Familiar Players", index));
            sortSpecs.SpecsDirty = false;
            foreach (var player in players)
            {
                ImGui.PushID(player.Name + "@" + player.World);
                try
                {
                    ImGui.TableNextRow();
                    SetConfiguredColumnIndex(0);
                    var name = DisplayPlayerName(player.Name, player.World);
                    if (ImGui.Selectable(name + "###PreviousPlayer", false,
                            ImGuiSelectableFlags.SpanAllColumns))
                        OpenPlayerHistory(player.Name, player.World);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Open duty history for " + DisplayPlayerIdentity(player.Name, player.World));
                    DrawTableCell(1, DisplayPlayerWorld(player.World));
                    DrawTableCell(2, player.Duties.ToString());
                    if (SetConfiguredColumnIndex(3))
                        ImGui.TextUnformatted(GetFamiliarPlayerDetails(player)?.Encounters[0].Player.Job ?? "-");
                    if (SetConfiguredColumnIndex(4))
                        ImGui.TextUnformatted(GetFamiliarPlayerDetails(player)?.Race ?? "-");
                    if (SetConfiguredColumnIndex(5))
                        ImGui.TextUnformatted(GetFamiliarPlayerDetails(player)?.Gender ?? "-");
                    if (SetConfiguredColumnIndex(6))
                        ImGui.TextUnformatted(GetFamiliarPlayerDetails(player)?.TotalDeaths?.ToString() ?? "-");
                    if (SetConfiguredColumnIndex(7))
                        ImGui.TextUnformatted(GetFamiliarPlayerDetails(player)?.LastSeen.ToString("yyyy-MM-dd HH:mm") ?? "-");
                    if (showPvp)
                        DrawPvpStatisticCells(8, GetFamiliarPlayerDetails(player)?.Pvp ?? new PvpStatistics());
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { EndStyledTable(); }
    }

}