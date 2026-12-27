using Noumenon.DutyTracking;
using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private PeopleTableRow? selectedPeopleRow;
    private string? selectedPeopleName;
    private string? selectedPeopleWorld;

    private bool showPeopleProfile;

    private void SelectPeopleRow(PeopleTableRow player, bool open)
    {
        selectedPeopleRow = player;
        selectedPeopleName = player.Name;
        selectedPeopleWorld = player.World;
        if (!open) return;
        showPeopleProfile = true;
        filtersExpanded = false;
    }

    private PeopleTableRow? ResolvePeopleSelection(PlayerViewData data)
    {
        if (selectedPeopleRow != null || selectedPeopleName == null) return selectedPeopleRow;
        var identity = PlayerIdentityLinks.Resolve(config, selectedPeopleName, selectedPeopleWorld ?? "");
        selectedPeopleRow = GetPeopleRows(data).FirstOrDefault(player => (player.Name, player.World) == identity);
        if (selectedPeopleRow == null)
        {
            showPeopleProfile = false;
            selectedPeopleName = selectedPeopleWorld = null;
        }
        return selectedPeopleRow;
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

    private (string Name, string World)? detachedIdentity;
    private PeopleTableRow? detachedProfile;
    private PlayerViewData? detachedData;

    private void DrawDetachedProfile()
    {
        if (detachedIdentity is not { } selected) return;
        var data = GetPlayerViewData();
        if (data != detachedData)
        {
            var identity = PlayerIdentityLinks.Resolve(config, selected.Name, selected.World);
            detachedProfile = GetPeopleRows(data).FirstOrDefault(player => (player.Name, player.World) == identity);
            detachedData = data;
        }
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(480, 480), ImGuiCond.FirstUseEver);
        try
        {
            if (ImGui.Begin("Player Profile###NoumenonPlayerProfile", ref open))
            {
                if (detachedProfile != null) DrawPeopleProfile(detachedProfile, detached: true);
                else ImGui.TextWrapped("No runs with this player in the current view. Switch activities or adjust your filters.");
            }
        }
        finally { ImGui.End(); }
        if (!open)
        {
            detachedIdentity = null;
            detachedProfile = null;
            detachedData = null;
        }
    }

    private void DrawPeopleProfile(PeopleTableRow selected, bool detached = false)
    {
        static void NextAction(string label)
        {
            ImGui.SameLine();
            if (ImGui.GetContentRegionAvail().X < ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2)
                ImGui.NewLine();
        }

        if (!detached)
        {
            if (ImGui.SmallButton("Close")) showPeopleProfile = false;
            NextAction("Pop out");
            if (ImGui.SmallButton("Pop out"))
            {
                detachedIdentity = (selected.Name, selected.World);
                detachedProfile = selected;
                detachedData = GetPlayerViewData();
                showPeopleProfile = false;
            }
            NextAction("History");
        }
        if (ImGui.SmallButton("History")) OpenPeopleHistoryWindow(selected);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Open shared duties in a separate window.");
        if (!config.AnonymousMode && string.IsNullOrWhiteSpace(GetPlayerNote(selected.Name, selected.World)))
        {
            NextAction("Add note");
            if (ImGui.SmallButton("Add note")) OpenPlayerNote(selected.Name, selected.World);
        }
        ImGui.Spacing();
        ImGui.PushID(selected.Name + "@" + selected.World);
        try
        {
            if (!ImGui.BeginChild("PeopleProfile", Vector2.Zero, false)) return;
            ImGui.PushStyleColor(ImGuiCol.Text, WindowAppearance.Accent);
            try { ImGui.TextWrapped(DisplayPlayerIdentity(selected.Name, selected.World)); }
            finally { ImGui.PopStyleColor(); }
            ImGui.TextWrapped($"{selected.Race}  ·  {selected.Gender}  ·  Last job: {selected.Encounters[0].Player.Job}");
            ImGui.Spacing();
            if (ImGui.BeginTable("ProfileFacts", 2, ImGuiTableFlags.SizingStretchSame))
            {
                try
                {
                    ImGui.TableSetupColumn("Metric", ImGuiTableColumnFlags.WidthStretch, 3);
                    ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 2);
                    DrawPeopleDetailValue("First seen", selected.FirstSeen.ToString("yyyy-MM-dd"));
                    DrawPeopleDetailValue("Last seen", selected.LastSeen.ToString("yyyy-MM-dd"));
                    DrawPeopleDetailValue("Encounters", selected.TimesSeen.ToString("N0"));
                    DrawPeopleDetailValue("Different duties", selected.DifferentDuties.ToString("N0"));
                    DrawPeopleDetailValue("Queued together", selected.QueuedTogether?.ToString("N0") ?? "-");
                    DrawPeopleDetailValue("Known deaths", selected.TotalDeaths?.ToString("N0") ?? "-");
                    DrawPeopleDetailValue("Deaths / encounter", selected.AverageDeaths?.ToString("F2") ?? "-");
                }
                finally { ImGui.EndTable(); }
            }
            if (!config.AnonymousMode) DrawPlayerNotePreview(selected);

            if ((selected.Pvp.Damage.HasValue || selected.Pvp.Kills.HasValue ||
                selected.Pvp.Assists.HasValue || selected.Pvp.Deaths.HasValue ||
                selected.Pvp.DamageTaken.HasValue || selected.Pvp.HealingDone.HasValue || selected.Pvp.KnownResults > 0) && ImGui.CollapsingHeader("PvP stats"))
            {
                if (ImGui.BeginTable("PlayerPvpSummary", 2, ImGuiTableFlags.SizingStretchSame))
                {
                    try
                    {
                        ImGui.TableSetupColumn("Metric", ImGuiTableColumnFlags.WidthStretch, 3);
                        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 2);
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
            DrawSectionHeading("Shared Duties");
            ImGui.Spacing();
            DrawPeopleDutyList(selected, Math.Max(ImGui.GetTextLineHeightWithSpacing() * 6,
                ImGui.GetContentRegionAvail().Y));
        }
        finally { ImGui.EndChild(); ImGui.PopID(); }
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
        var wide = ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 34;
        if (!BeginStyledTable("PeopleRecordedDuties", wide ? 5 : 3, ImGuiTableFlags.RowBg |
                ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerH |
                ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                new Vector2(0, FittedTableHeight("PeopleRecordedDuties", player.Encounters.Count, maxHeight: height)))) return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            if (wide) ImGui.TableSetupColumn("Date", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 6);
            ImGui.TableSetupColumn("Duty", ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 3);
            ImGui.TableSetupColumn("Deaths", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 4);
            if (wide) ImGui.TableSetupColumn("Result", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFontSize() * 6);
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
                        if (wide)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(entry.Record.Timestamp.ToString("yyyy-MM-dd"));
                        }
                        ImGui.TableNextColumn();
                        if (ImGui.Selectable($"{entry.Record.DutyName}###peopleDuty{GetRecordUiId(entry.Record)}", false, ImGuiSelectableFlags.SpanAllColumns))
                        {
                            selectedRecord = entry.Record;
                            showDetailWindow = true;
                        }
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"{entry.Record.DutyName}\n{DutyTracking.DutyClassification.DisplayType(entry.Record)}\n{entry.Record.Timestamp:yyyy-MM-dd HH:mm}\nJob: {entry.Player.Job}\n{(entry.Record.Completed ? "Completed" : "Incomplete")}");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(entry.Player.Job);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(EffectiveDeaths(entry.Record, entry.Player)?.ToString() ?? "-");
                        if (wide)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(entry.Record.Completed ? "Completed" : "Incomplete");
                        }
                    }
                }
            }
            finally { clipper.Destroy(); }
        }
        finally { EndStyledTable(); }
    }
}
