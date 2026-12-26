using Noumenon.DutyTracking;
using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private PeopleTableRow? selectedPeopleRow;
    private string? selectedPeopleName;
    private string? selectedPeopleWorld;

    private void SelectPeopleRow(PeopleTableRow player)
    {
        selectedPeopleRow = player;
        selectedPeopleName = player.Name;
        selectedPeopleWorld = player.World;
    }

    private PeopleTableRow? ResolvePeopleSelection(PlayerViewData data)
    {
        var people = GetPeopleRows(data);
        if (people.Count == 0)
        {
            selectedPeopleRow = null;
            return null;
        }
        if (selectedPeopleRow == null)
            SelectPeopleRow(people.FirstOrDefault(player =>
                (player.Name, player.World) == PlayerIdentityLinks.Resolve(config,
                    selectedPeopleName ?? "", selectedPeopleWorld ?? "")) ?? people[0]);
        return selectedPeopleRow;
    }

    private bool PeopleDetailsHidden => filtersExpanded || config.PeopleDetailsCollapsed;

    private void SetPeopleDetailsCollapsed(bool collapsed)
    {
        if (!collapsed) filtersExpanded = false;
        if (config.PeopleDetailsCollapsed == collapsed) return;
        config.PeopleDetailsCollapsed = collapsed;
        config.Save();
    }

    private void DrawPeopleLayout(PlayerViewData data, uint tableScope)
    {
        var height = Math.Max(1, ImGui.GetContentRegionAvail().Y);
        if (PeopleDetailsHidden)
        {
            DrawPeopleList(data, height, tableScope);
            return;
        }
        height = Math.Max(1, height - ImGui.GetStyle().CellPadding.Y * 2);
        if (ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 40)
        {
            if (!ImGui.BeginTable("PeopleLayout", 2, ImGuiTableFlags.Resizable |
                    ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV)) return;
            try
            {
                ImGui.TableSetupColumn("Players", ImGuiTableColumnFlags.WidthStretch, 2);
                ImGui.TableSetupColumn("Details", ImGuiTableColumnFlags.WidthStretch, 1);
                ImGui.TableNextColumn();
                DrawPeopleList(data, height, tableScope);
                ImGui.TableNextColumn();
                DrawPeopleDetailsPane(data, height);
            }
            finally { ImGui.EndTable(); }
        }
        else
        {
            DrawPeopleList(data, height * 0.42f, tableScope);
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            DrawPeopleDetailsPane(data, Math.Max(1, ImGui.GetContentRegionAvail().Y));
        }
    }

    private bool historyUsesAllRecords;
    private (string? Name, string? World, long Version, int Count, bool RecentRace, Dictionary<string, string> Aliases)? fullHistoryKey;
    private PeopleTableRow? fullHistoryPlayer;

    public void OpenPlayerHistory(string name, string world)
    {
        historyPlayerName = name;
        historyPlayerWorld = world;
        historyUsesAllRecords = true;
        showPlayerHistory = true;
    }

    private PeopleTableRow? GetFullPlayerHistory()
    {
        var history = config.History;
        var key = (historyPlayerName, historyPlayerWorld, history.ChangeVersion,
            history.Records.Count, config.UseMostRecentPlayerRace, config.PlayerTrackAliases);
        if (fullHistoryKey == key)
            return fullHistoryPlayer;

        fullHistoryPlayer = BuildFullPlayerHistory(historyPlayerName ?? "", historyPlayerWorld ?? "");
        fullHistoryKey = key;
        return fullHistoryPlayer;
    }

    private PeopleTableRow? BuildFullPlayerHistory(string name, string world)
    {
        var history = config.History;
        var identity = PlayerIdentityLinks.Resolve(config, name, world);
        var encounters = history.Records.Select(record => new
            {
                Record = record,
                Player = record.Party.FirstOrDefault(player =>
                    PlayerIdentityLinks.Resolve(config, player.Name, player.World) == identity)
            })
            .Where(entry => entry.Player != null)
            .Select(entry => new PlayerEncounter { Record = entry.Record, Player = entry.Player! })
            .ToList();
        var data = new PlayerViewData
        {
            Records = encounters.Select(entry => entry.Record).ToList(),
            Encounters = encounters,
            Overview = new PlayerOverview(0, 0, 0, 0, 0)
        };
        return GetPeopleRows(data).FirstOrDefault();
    }

    private void OpenPeopleHistoryWindow(PeopleTableRow player)
    {
        historyUsesAllRecords = false;
        historyPlayerName = player.Name;
        historyPlayerWorld = player.World;
        showPlayerHistory = true;
    }

    private void DrawPeopleDetailsPane(PlayerViewData data, float height)
    {
        try
        {
            if (!ImGui.BeginChild("PeopleDetails", new Vector2(0, height), false)) return;
            var selected = ResolvePeopleSelection(data);
            if (selected == null)
            {
                ImGui.TextWrapped("Select a player to see their details.");
                return;
            }

            ImGui.PushStyleColor(ImGuiCol.Text, WindowAppearance.Accent);
            ImGui.PushTextWrapPos();
            try { ImGui.TextUnformatted(DisplayPlayerIdentity(selected.Name, selected.World)); }
            finally
            {
                ImGui.PopTextWrapPos();
                ImGui.PopStyleColor();
            }
            ImGui.Spacing();
            if (ImGui.SmallButton("Open history window")) OpenPeopleHistoryWindow(selected);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Open this player's recorded duties in a separate window.");
            ImGui.Spacing();
            DrawPlayerNotePreview(selected);

            if (ImGui.BeginTable("PlayerSummary", 2, ImGuiTableFlags.SizingStretchProp))
            {
                try
                {
                    ImGui.TableSetupColumn("Stat", ImGuiTableColumnFlags.WidthStretch, 1);
                    ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 1);
                    DrawPeopleDetailValue("Encounters", selected.TimesSeen.ToString());
                    DrawPeopleDetailValue("Queued together", selected.QueuedTogether?.ToString() ?? "Unknown");
                    DrawPeopleDetailValue("Known deaths", selected.TotalDeaths?.ToString() ?? "-");
                    DrawPeopleDetailValue("Deaths / encounter", selected.AverageDeaths?.ToString("F2") ?? "-");
                    DrawPeopleDetailValue("Different duties", selected.DifferentDuties.ToString());
                    DrawPeopleDetailValue("Race", selected.Race);
                    DrawPeopleDetailValue("Gender", selected.Gender);
                    DrawPeopleDetailValue("Last job", selected.Encounters[0].Player.Job);
                    DrawPeopleDetailValue("First seen", selected.FirstSeen.ToString("yyyy-MM-dd"));
                    DrawPeopleDetailValue("Last seen", selected.LastSeen.ToString("yyyy-MM-dd"));
                }
                finally { ImGui.EndTable(); }
            }

            if ((selected.Pvp.Damage.HasValue || selected.Pvp.Kills.HasValue ||
                selected.Pvp.Assists.HasValue || selected.Pvp.Deaths.HasValue ||
                selected.Pvp.DamageTaken.HasValue || selected.Pvp.HealingDone.HasValue || selected.Pvp.KnownResults > 0) && ImGui.CollapsingHeader("PvP stats"))
            {
                if (ImGui.BeginTable("PlayerPvpSummary", 2, ImGuiTableFlags.SizingStretchProp))
                {
                    try
                    {
                        foreach (var (label, column) in new[]
                        {
                            ("Kills / min", 1), ("Deaths / min", 17), ("Assists / min", 2),
                            ("Damage dealt / min", 0), ("Damage taken / min", 12), ("Healing / min", 13), ("Winrate", 5)
                        }) DrawPeopleDetailValue(label, PvpTableStatisticText(selected.Pvp, column));
                    }
                    finally { ImGui.EndTable(); }
                }
            }

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            DrawSectionHeading("Recorded Duties");
            ImGui.Spacing();
            DrawPeopleDutyList(selected, Math.Max(ImGui.GetTextLineHeightWithSpacing() * 6,
                ImGui.GetContentRegionAvail().Y));
        }
        finally { ImGui.EndChild(); }
    }

    private static void DrawPeopleDetailValue(string label, string value)
    {
        ImGui.TableNextColumn();
        ImGui.PushTextWrapPos();
        try { ImGui.TextDisabled(label); }
        finally { ImGui.PopTextWrapPos(); }
        ImGui.TableNextColumn();
        ImGui.PushTextWrapPos();
        try { ImGui.TextUnformatted(value); }
        finally { ImGui.PopTextWrapPos(); }
    }

    private void DrawPeopleDutyList(PeopleTableRow player, float height)
    {
        if (!BeginStyledTable("PeopleRecordedDuties", 2, ImGuiTableFlags.RowBg |
                ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerH |
                ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0, FittedTableHeight("PeopleRecordedDuties", player.Encounters.Count, maxHeight: height)))) return;
        try
        {
            ImGui.TableSetupColumn("Duty");
            ImGui.TableSetupColumn("Deaths", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 4);
            ImGui.TableHeadersRow();
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(player.Encounters.Count);
                while (clipper.Step())
                {
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var entry = player.Encounters[i];
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        if (ImGui.Selectable($"{entry.Record.DutyName}###peopleDuty{GetRecordUiId(entry.Record)}"))
                        {
                            selectedRecord = entry.Record;
                            showDetailWindow = true;
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"{entry.Record.DutyName}\n{DutyTracking.DutyClassification.DisplayType(entry.Record)}\n{entry.Record.Timestamp:yyyy-MM-dd HH:mm}\nJob: {entry.Player.Job}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(EffectiveDeaths(entry.Record, entry.Player)?.ToString() ?? "-");
                    }
                }
            }
            finally { clipper.Destroy(); }
        }
        finally { EndStyledTable(); }
    }
}
