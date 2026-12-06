using Dalamud.Bindings.ImGui;
using MentorRouletteTracker.DutyTracking;
using System.Numerics;

namespace MentorRouletteTracker;

public partial class MainWindow
{
    private bool showPreviousParty;
    private bool focusPreviousParty;
    private DutyRecord? previousPartyDuty;
    private IReadOnlyList<PreviousPartyPlayer> previousParty = Array.Empty<PreviousPartyPlayer>();

    internal void OpenPreviousParty(IReadOnlyList<PreviousPartyPlayer> players)
    {
        previousParty = players;
        previousPartyDuty = tracker?.ActiveDuty;
        showPreviousParty = true;
        focusPreviousParty = true;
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
        ImGui.SetNextWindowSize(new Vector2(480, 0), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(ImGui.GetFontSize() * 26, 0),
            new Vector2(float.MaxValue, float.MaxValue));
        if (focusPreviousParty)
        {
            ImGui.SetNextWindowCollapsed(false);
            ImGui.SetNextWindowFocus();
            focusPreviousParty = false;
        }
        try
        {
            if (!ImGui.Begin((config.IncludeNewPartyPlayers ? "Party Players" : "Familiar Players") + "###NoumenonPreviousParty", ref showPreviousParty, ImGuiWindowFlags.AlwaysAutoResize))
                return;
            ImGui.TextDisabled("Select a player to view your past duties together.");
            ImGui.Spacing();
            var visiblePlayers = previousParty.Where(player => config.IncludeNewPartyPlayers || player.Duties > 0).ToList();
            if (visiblePlayers.Count == 0)
            {
                ImGui.TextUnformatted("No familiar players in this list.");
                return;
            }

            if (previousParty.Any(player => player.IsAlliance))
            {
                var partyPlayers = visiblePlayers.Where(player => !player.IsAlliance).ToList();
                var alliancePlayers = visiblePlayers.Where(player => player.IsAlliance).ToList();
                DrawSectionHeading($"Your Party ({partyPlayers.Count})");
                ImGui.Separator();
                DrawPreviousPartyTable(partyPlayers, "FamiliarPlayers");
                ImGui.Spacing();
                DrawSectionHeading($"Alliance ({alliancePlayers.Count})");
                ImGui.Separator();
                DrawPreviousPartyTable(alliancePlayers, "FamiliarPlayersAlliance");
            }
            else
                DrawPreviousPartyTable(visiblePlayers, "FamiliarPlayers");
        }
        finally { ImGui.End(); }
    }
    private void DrawPreviousPartyTable(List<PreviousPartyPlayer> visiblePlayers, string tableId)
    {
        if (visiblePlayers.Count == 0)
        {
            ImGui.TextDisabled("No familiar players in this group.");
            return;
        }
        var includePvp = config.ShowPartyPvpOptionsInPve || tracker?.ActiveContentTypeId == 6;
        if (!BeginConfiguredTable("Familiar Players", tableId, verticalScroll: true,
                height: ImGui.GetTextLineHeightWithSpacing() * 10, fitRows: visiblePlayers.Count, includePvp: includePvp))
            return;
        try
        {
            SetupConfiguredColumns("Familiar Players", scrollable: true, includePvp: includePvp);
            var sortSpecs = ImGui.TableGetSortSpecs();
            var column = sortSpecs.SpecsCount > 0 ? ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex) : 0;
            var ascending = sortSpecs.SpecsCount == 0 ||
                sortSpecs.Specs.SortDirection == ImGuiSortDirection.Ascending;
            var players = sortSpecs.SpecsCount == 0 ? visiblePlayers : SortTableRows(visiblePlayers, player => column switch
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