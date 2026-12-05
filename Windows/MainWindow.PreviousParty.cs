using Dalamud.Bindings.ImGui;
using MentorRouletteTracker.DutyTracking;
using System.Numerics;

namespace MentorRouletteTracker;

public partial class MainWindow
{
    private bool showPreviousParty;
    private bool focusPreviousParty;
    private IReadOnlyList<PreviousPartyPlayer> previousParty = Array.Empty<PreviousPartyPlayer>();

    internal void OpenPreviousParty(IReadOnlyList<PreviousPartyPlayer> players)
    {
        previousParty = players;
        showPreviousParty = true;
        focusPreviousParty = true;
    }

    private void DrawPreviousPartyWindow()
    {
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
            if (!ImGui.Begin("Familiar Players###NoumenonPreviousParty", ref showPreviousParty, ImGuiWindowFlags.AlwaysAutoResize))
                return;
            ImGui.TextDisabled("Select a player to view your past duties together.");
            ImGui.Spacing();
            if (previousParty.Count == 0)
            {
                ImGui.TextUnformatted("No familiar players in this list.");
                return;
            }

            if (!BeginStyledTable("FamiliarPlayers", 3,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersOuter |
                    ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Sortable |
                    ImGuiTableFlags.SizingStretchProp,
                    new Vector2(0, FittedTableHeight("FamiliarPlayers", previousParty.Count,
                        maxHeight: ImGui.GetTextLineHeightWithSpacing() * 10))))
                return;
            try
            {
                ImGui.TableSetupColumn("Player", ImGuiTableColumnFlags.DefaultSort);
                ImGui.TableSetupColumn("Home World", ImGuiTableColumnFlags.WidthFixed,
                    ImGui.GetFontSize() * 8);
                ImGui.TableSetupColumn("Duties Together", ImGuiTableColumnFlags.WidthFixed |
                    ImGuiTableColumnFlags.PreferSortDescending,
                    ImGui.CalcTextSize("Duties Together").X + ImGui.GetFontSize());
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableHeadersRow();
                var sortSpecs = ImGui.TableGetSortSpecs();
                var column = sortSpecs.SpecsCount > 0 ? sortSpecs.Specs.ColumnIndex : 0;
                var ascending = sortSpecs.SpecsCount == 0 ||
                    sortSpecs.Specs.SortDirection == ImGuiSortDirection.Ascending;
                var players = SortTableRows(previousParty, player => column switch
                {
                    0 => DisplayPlayerName(player.Name, player.World),
                    1 => DisplayPlayerWorld(player.World),
                    2 => player.Duties,
                    _ => DisplayPlayerName(player.Name, player.World)
                }, ascending, player => DisplayPlayerName(player.Name, player.World));
                sortSpecs.SpecsDirty = false;
                foreach (var player in players)
                {
                    ImGui.PushID(player.Name + "@" + player.World);
                    try
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        var name = DisplayPlayerName(player.Name, player.World);
                        if (ImGui.Selectable(name + "###PreviousPlayer", false,
                                ImGuiSelectableFlags.SpanAllColumns))
                            OpenPlayerHistory(player.Name, player.World);
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Open duty history for " + DisplayPlayerIdentity(player.Name, player.World));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(DisplayPlayerWorld(player.World));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(player.Duties.ToString());
                    }
                    finally { ImGui.PopID(); }
                }
            }
            finally { EndStyledTable(); }
        }
        finally { ImGui.End(); }
    }
}