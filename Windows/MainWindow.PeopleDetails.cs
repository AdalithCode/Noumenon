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

    private PeopleTableRow? ResolvePeopleSelection(PeopleViewData data)
    {
        if (selectedPeopleRow != null || selectedPeopleName == null) return selectedPeopleRow;
        var identity = config.History.Players.Resolve(config, selectedPeopleName, selectedPeopleWorld ?? "");
        selectedPeopleRow = GetPeopleRows(data).Find(identity);
        if (selectedPeopleRow == null)
        {
            showPeopleProfile = false;
            selectedPeopleName = selectedPeopleWorld = null;
        }
        return selectedPeopleRow;
    }

    private bool historyUsesAllRecords;
    private sealed class ProfileLookup
    {
        public object? Key;
        public IEnumerator<int>? Steps;
        public PeopleTableRow? Row;

        public void Reset()
        {
            Steps?.Dispose();
            Steps = null;
            Key = null;
            Row = null;
        }
    }

    private readonly ProfileLookup historyLookup = new();
    private readonly ProfileLookup detachedLookup = new();

    public void OpenPlayerHistory(string name, string world)
    {
        historyPlayerName = name;
        historyPlayerWorld = world;
        historyUsesAllRecords = true;
        showPlayerHistory = true;
    }

    private PeopleTableRow? BuildFullPlayerHistory(string name, string world)
    {
        var lookup = new ProfileLookup();
        foreach (var _ in ScanProfile(lookup, name, world, true, DateTime.Now)) { }
        return lookup.Row;
    }

    private void UpdateProfile(ProfileLookup lookup, string name, string world, bool all)
    {
        var history = config.History;
        var now = DateTime.Now;
        object scope = all ? (config.UseMostRecentPlayerRace, config.PlayerTrackAliases)
            : (GetPlayerViewFilterKey() with { Unique = false, Cutoff = 0 }, GetRollingDateIndex(now));
        var key = (name, world, all, scope, history.ChangeVersion, history.Records.Count, history.ReplacementVersion);
        if (!Equals(key, lookup.Key))
        {
            lookup.Reset();
            lookup.Key = key;
            lookup.Steps = ScanProfile(lookup, name, world, all, now).GetEnumerator();
        }
        if (lookup.Steps == null) return;
        try
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            while (lookup.Steps.MoveNext())
                if (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 1.5) return;
            lookup.Steps.Dispose();
            lookup.Steps = null;
        }
        catch
        {
            // A failed iterator cannot resume. Invalidate the key so the next frame retries.
            lookup.Reset();
            throw;
        }
    }

    private IEnumerable<int> ScanProfile(ProfileLookup lookup, string name, string world, bool all, DateTime now)
    {
        var players = config.History.Players;
        var identity = players.Resolve(config, name, world);
        var encounters = new List<PlayerEncounter>();
        var records = new List<DutyRecord>();
        int scanned = 0;
        foreach (var record in config.History.Records)
        {
            if (++scanned % 32 == 0) yield return 0;
            if (!all && (!record.Completed || !MatchesDutyFilters(record, now))) continue;
            foreach (var player in record.Party)
            {
                if (players.Resolve(config, player) != identity) continue;
                if (!all && ((!IncludeSelfInView && IsRecordingPlayer(record, player, localPlayerLabel)) ||
                    !MatchesPlayerFilters(player))) continue;
                records.Add(record);
                encounters.Add(new PlayerEncounter { Record = record, Player = player, Id = identity });
                break;
            }
        }
        if (encounters.Count == 0 || (!all && encounters.Count < minimumEncounters)) yield break;
        var data = new PeopleViewData(records, encounters);
        foreach (var step in BuildPeopleRows(data, single: true)) yield return step;
        lookup.Row = GetPeopleRows(data).FirstOrDefault();
    }

    private void OpenPeopleHistoryWindow(PeopleTableRow player)
    {
        historyUsesAllRecords = false;
        historyPlayerName = player.Name;
        historyPlayerWorld = player.World;
        showPlayerHistory = true;
    }

    private (string Name, string World)? detachedIdentity;

    private void DrawDetachedProfile()
    {
        if (detachedIdentity is not { } selected) return;
        UpdateProfile(detachedLookup, selected.Name, selected.World, false);
        var open = true;
        ImGui.SetNextWindowSize(new Vector2(480, 480), ImGuiCond.FirstUseEver);
        try
        {
            if (ImGui.Begin("Player Profile###NoumenonPlayerProfile", ref open))
            {
                if (detachedLookup.Steps != null) ImGui.TextDisabled("Updating results...");
                else if (detachedLookup.Row != null) DrawPeopleProfile(detachedLookup.Row, detached: true);
                else ImGui.TextWrapped("No runs with this player in the current view. Switch activities or adjust your filters.");
            }
        }
        finally { ImGui.End(); }
        if (!open)
        {
            detachedIdentity = null;
            detachedLookup.Reset();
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
                detachedLookup.Reset();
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
