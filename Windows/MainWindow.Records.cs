
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Noumenon.DutyTracking;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Noumenon
{
    public partial class MainWindow
    {
        private readonly ConditionalWeakTable<DutyRecord, string> recordUiIds = new();

        private string GetRecordUiId(DutyRecord record) =>
            recordUiIds.GetValue(record, _ => Guid.NewGuid().ToString("N"));

        private string? recordsCategory;
        private bool recordsCategoryApplied;
        private static readonly string[] RecordsCategories = ["Completed Duties", "Incomplete Duties"];

        private static void PushRecordStyle()
        {
            var divider = ImGui.GetStyle().Colors[(int)ImGuiCol.TableBorderLight];
            divider.W *= 0.32f;
            ImGui.PushStyleColor(ImGuiCol.TableBorderLight, divider);
            ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 5f);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4f);
        }

        private static void PopRecordStyle()
        {
            ImGui.PopStyleVar(2);
            ImGui.PopStyleColor();
        }

        private void DrawRecordsTab()
        {
            PushRecordStyle();
            try { DrawRecordViews(); }
            finally { PopRecordStyle(); }
        }

        private void DrawRecordingToggle()
        {
            var start = ImGui.GetCursorScreenPos();
            var height = ImGui.GetTextLineHeight();
            var radius = ImGui.GetFontSize() * 0.25f;
            var offset = radius * 2 + 8;
            var width = offset + Math.Max(ImGui.CalcTextSize("Recording on").X, ImGui.CalcTextSize("Recording off").X);
            ImGui.InvisibleButton("##RecordingToggle", new Vector2(width, height));
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                if (config.StorageAvailable && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    tracker.Armed = !tracker.Armed;
                ImGui.SetTooltip(!config.StorageAvailable ? "Recording unavailable until history is loaded."
                    : tracker.Armed ? "Double-click to stop recording future duties."
                    : "Double-click to record future duties.");
            }

            var on = tracker.Armed;
            var draw = ImGui.GetWindowDrawList();
            draw.AddCircleFilled(start + new Vector2(radius + 2, height / 2), radius,
                on ? ImGui.GetColorU32(WindowAppearance.Accent) : ImGui.GetColorU32(ImGuiCol.TextDisabled, 0.55f));
            draw.AddText(start + new Vector2(offset, 0), ImGui.GetColorU32(on ? ImGuiCol.Text : ImGuiCol.TextDisabled),
                on ? "Recording on" : "Recording off");
        }

        private void DrawRecordViews()
        {
            // Keep the table IDs used by the old Completed/Incomplete tabs, including saved sorting.
            ImGuiP.PushOverrideID(ImGui.GetID("DutyRecordTabs"));
            var completedTableScope = ImGui.GetID("Completed Duties");
            var incompleteTableScope = ImGui.GetID("Incomplete Duties");
            ImGui.PopID();

            if (dutyHistoryFilter is { } historyFilter)
            {
                ImGui.TextWrapped($"Duty history: {historyFilter.Name}" + (dutyHistoryFullRunsOnly ? " (full runs only)" : ""));
                if (ImGui.Button("Show all duties"))
                {
                    dutyHistoryFilter = null;
                    dutyHistoryFullRunsOnly = false;
                }
                ImGui.Spacing();
            }

            var completed = GetRecordsViewData(true);
            var incomplete = GetRecordsViewData(false);
            DrawActiveDutySummary();

            if (!RecordsCategories.Contains(recordsCategory) || openDutyHistory)
                recordsCategory = RecordsCategories[0];
            var requested = recordsCategory;
            var applySelection = !recordsCategoryApplied || openDutyHistory;
            if (!ImGui.BeginTabBar("RecordsViews", ImGuiTabBarFlags.FittingPolicyScroll)) return;
            try
            {
                foreach (var title in RecordsCategories)
                {
                    var showCompleted = title == RecordsCategories[0];
                    var label = showCompleted
                        ? $"Completed ({completed.Records.Count})###Completed"
                        : $"Incomplete ({incomplete.Records.Count})###Incomplete";
                    var flags = applySelection && title == requested ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                    if (!ImGui.BeginTabItem(label, flags)) continue;
                    try
                    {
                        if (applySelection && title != requested) continue;
                        if (recordsCategory != title)
                        {
                            recordsCategory = title;
                            config.DashboardCategories["Records"] = title;
                            config.Save();
                        }
                        ImGui.Spacing();
                        DrawRecordingToggle();
                        DrawColumnsButton("Records");
                        ImGui.Spacing();
                        ImGuiP.PushOverrideID(showCompleted ? completedTableScope : incompleteTableScope);
                        try { DrawRecordsTable(showCompleted); }
                        finally { ImGui.PopID(); }
                    }
                    finally { ImGui.EndTabItem(); }
                }
                recordsCategoryApplied = true;
            }
            finally { ImGui.EndTabBar(); }
        }

        private void DrawActiveDutySummary()
        {
            var duty = tracker.ActiveDuty;
            if (duty == null || duty.Completed)
                return;
            var elapsed = DateTime.UtcNow - duty.Timestamp.ToUniversalTime();
            if (elapsed < TimeSpan.Zero)
                elapsed = TimeSpan.Zero;
            ImGui.BeginGroup();
            ImGui.PushTextWrapPos();
            try
            {
                DrawSectionHeading($"In progress: {duty.DutyName}");
                if (!MatchesActivity(duty)) ImGui.TextDisabled("Outside this activity");
                var players = duty.Party.Count == 1 ? "1 player recorded" : $"{duty.Party.Count} players recorded";
                ImGui.TextDisabled($"{FormatDuration(elapsed)} in duty · {players}");
                var job = string.IsNullOrWhiteSpace(duty.PlayerJob) ? "Unknown" : duty.PlayerJob;
                var deaths = TotalKnownDeaths(duty.Party.Select(player => EffectiveDeaths(duty, player)));
                var wipes = duty.DutyType == "PvP" ? "" : $" · Wipes: {duty.WipeCount}";
                ImGui.TextDisabled($"Your job: {job}{wipes} · Known deaths: {deaths?.ToString() ?? "-"}");
            }
            finally { ImGui.PopTextWrapPos(); }
            ImGui.EndGroup();
            if (ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                ImGui.SetTooltip("Click to view live duty details.");
            }
            if (ImGui.IsItemClicked())
            {
                selectedRecord = duty;
                showDetailWindow = true;
            }
            ImGui.Separator();
            ImGui.Spacing();
        }
        private readonly Dictionary<bool, RecordsViewData> recordsViews = new();
        private (PlayerFilterKey PlayerFilters, (string Name, uint? Id)? DutyHistory, bool FullRunsOnly)? recordsViewFilterKey;
        private long recordsViewHistoryVersion = -1;
        private int recordsViewRecordCount = -1;
        private int recordsViewDateIndex;

        private sealed class RecordsViewData
        {
            public required List<DutyRecord> Records { get; init; }
            public List<DutyRecord> SortedRecords { get; set; } = new();
            public (int Column, bool Ascending)? Sort { get; set; }
            public readonly Dictionary<DutyRecord, DutyPlayerCounts> PlayerCounts = new(ReferenceEqualityComparer.Instance);
        }

        private RecordsViewData GetRecordsViewData(bool completed)
        {
            var filterKey = (GetPlayerViewFilterKey(), dutyHistoryFilter, dutyHistoryFullRunsOnly);
            var now = DateTime.Now;
            var dateIndex = GetRollingDateIndex(now);
            if (recordsViewHistoryVersion != config.History.ChangeVersion ||
                recordsViewRecordCount != config.History.Records.Count || recordsViewFilterKey != filterKey ||
                recordsViewDateIndex != dateIndex)
            {
                recordsViews.Clear();
                recordsViewHistoryVersion = config.History.ChangeVersion;
                recordsViewRecordCount = config.History.Records.Count;
                recordsViewFilterKey = filterKey;
                recordsViewDateIndex = dateIndex;
            }

            if (!recordsViews.TryGetValue(completed, out var data))
            {
                var records = config.History.Records
                    .Where(record => record.Completed == completed && MatchesDutyHistory(record) &&
                        MatchesDutyFilters(record, now) && MatchesDutyPlayerFilters(record)).ToList();
                data = new RecordsViewData
                {
                    Records = records
                };
                recordsViews.Add(completed, data);
            }
            return data;
        }

        private DutyPlayerCounts GetRecordPlayerCounts(RecordsViewData data, DutyRecord record)
        {
            if (!data.PlayerCounts.TryGetValue(record, out var counts))
            {
                counts = GetDutyPlayerCounts(record);
                data.PlayerCounts.Add(record, counts);
            }
            return counts;
        }

        private List<DutyRecord> GetSortedRecords(RecordsViewData data, int column, bool ascending)
        {
            if (data.Sort == (column, ascending))
                return data.SortedRecords;

            DutyPlayerCounts Counts(DutyRecord record) => GetRecordPlayerCounts(data, record);
            data.SortedRecords = column < 0
                ? data.Records.OrderByDescending(record => record.Timestamp).ToList()
                : SortTableRows(data.Records, record => column switch
                {
                    0 => record.DutyName,
                    1 => DutyClassification.DisplayType(record),
                    2 => record.PlayerJob,
                    3 => record.Timestamp,
                    4 => record.TimeInDuty,
                    5 => record.JoinedInProgress,
                    6 => record.WipeCount,
                    7 => Counts(record).TargetPlayers,
                    8 => record.Completed,
                    9 => Counts(record).Sprouts,
                    10 => Counts(record).Mentors,
                    11 => Counts(record).Players,
                    12 => Counts(record).Deaths,
                    13 => record.PvPPlacement,
                    14 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPDamageDealt),
                    15 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPKills),
                    16 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPAssists),
                    17 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPDamageTaken),
                    18 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPHealingDone),
                    19 => PvpDamagePerMinute(record, RecorderPvpPlayer(record)),
                    20 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPDamageTaken),
                    21 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPHealingDone),
                    22 => PvpRatePerMinute(record, RecorderPvpPlayer(record)?.PvPScoreboardDeaths),
                    23 => record.PremadeCount,
                    _ => record.DutyName
                }, ascending, record => record.DutyName);
            data.Sort = (column, ascending);
            return data.SortedRecords;
        }

        private void DrawRecordsTable(bool completed)
        {
            var data = GetRecordsViewData(completed);
            var records = data.Records;

            if (records.Count == 0)
            {
                DrawEmptyHistory(completed);
                return;
            }

            DutyPlayerCounts Counts(DutyRecord record) => GetRecordPlayerCounts(data, record);

            if (BeginConfiguredTable("Records", completed ? "completedRecords" : "incompleteRecords",
                    verticalScroll: true, height: Math.Max(1, ImGui.GetContentRegionAvail().Y), fitRows: records.Count))
            {
                try
                {
                    SetupConfiguredColumns("Records", scrollable: true);

                    var sortSpecs = ImGui.TableGetSortSpecs();

                    if (sortSpecs.SpecsCount > 0 && IsTableColumnVisible("Records", ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex)))
                    {
                        var spec = sortSpecs.Specs;
                        records = GetSortedRecords(data, ConfiguredSortColumn(spec.ColumnIndex),
                            spec.SortDirection == ImGuiSortDirection.Ascending);
                        sortSpecs.SpecsDirty = false;
                    }
                    else
                    {
                        records = GetSortedRecords(data, -1, false);
                    }

                    var clipper = ImGui.ImGuiListClipper();
                    try
                    {
                        clipper.Begin(records.Count);
                        while (clipper.Step())
                        {
                            for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++)
                            {
                                var r = records[index];
                                var id = GetRecordUiId(r);

                                ImGui.TableNextRow();

                                SetConfiguredColumnIndex(0);

                                if (r.IsFavorite)
                                {
                                    ImGui.PushFont(UiBuilder.IconFont);
                                    try { ImGui.TextColored(new Vector4(1f, 0.8f, 0.25f, 1f), FontAwesomeIcon.Star.ToIconString()); }
                                    finally { ImGui.PopFont(); }
                                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Favorite");
                                    ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
                                }

                                var noteHovered = false;
                                if (!config.AnonymousMode && !string.IsNullOrWhiteSpace(r.Note))
                                {
                                    ImGui.PushFont(UiBuilder.IconFont);
                                    try { ImGui.TextUnformatted(FontAwesomeIcon.StickyNote.ToIconString()); }
                                    finally { ImGui.PopFont(); }
                                    noteHovered = ImGui.IsItemHovered();
                                    ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
                                }
                                var warnings = GetRecordDataWarnings(r);
                                var partial = IsPartialPvpScoreboard(r);
                                if (warnings.Length > 0)
                                    ImGui.PushStyleColor(ImGuiCol.Text, RecordWarningColor);
                                try
                                {
                                    if (ImGui.Selectable(
                                            $"{(warnings.Length > 0 ? "[!] " : "")}{r.DutyName}{(partial ? " (Partial)" : "")}###record{id}",
                                            false,
                                            ImGuiSelectableFlags.SpanAllColumns))
                                    {
                                        selectedRecord = r;
                                        showDetailWindow = true;
                                    }
                                }
                                finally
                                {
                                    if (warnings.Length > 0)
                                        ImGui.PopStyleColor();
                                }
                                var rowHovered = ImGui.IsItemHovered();

                                if (ImGui.BeginPopupContextItem($"RecordContext{id}"))
                                {
                                    try
                                    {
                                        ImGui.TextUnformatted(r.DutyName);

                                        ImGui.Separator();

                                        ImGui.BeginDisabled(config.AnonymousMode);
                                        try
                                        {
                                            if ((warnings.Length > 0 || partial) && ImGui.MenuItem("Fix missing data"))
                                                StartRecordRepair(r);

                                            var noteAction = config.AnonymousMode ? "Notes"
                                                : string.IsNullOrWhiteSpace(r.Note) ? "Add note" : "Edit note";
                                            if (ImGui.MenuItem(noteAction))
                                            {
                                                noteRecord = r;
                                                noteDraft = r.Note ?? string.Empty;
                                                showNoteWindow = true;
                                            }
                                            if (ImGui.MenuItem("Edit record"))
                                            {
                                                StartEditingRecord(r);
                                            }
                                        }
                                        finally { ImGui.EndDisabled(); }

                                        if (ImGui.MenuItem(r.IsFavorite ? "Remove from favorites" : "Add to favorites"))
                                        {
                                            r.IsFavorite = !r.IsFavorite;
                                            config.History.SaveChange(r);
                                        }

                                        if (ImGui.MenuItem("Delete record"))
                                        {
                                            recordPendingDeletion = r;
                                            openDeleteConfirmation = true;
                                        }
                                    }
                                    finally
                                    {
                                        ImGui.EndPopup();
                                    }
                                }

                                if (noteHovered)
                                {
                                    ImGui.BeginTooltip();
                                    try
                                    {
                                        ImGui.TextUnformatted("Note");
                                        ImGui.Separator();
                                        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
                                        try { ImGui.TextUnformatted(r.Note); }
                                        finally { ImGui.PopTextWrapPos(); }
                                    }
                                    finally { ImGui.EndTooltip(); }
                                }
                                else if (rowHovered && (warnings.Length > 0 || partial))
                                    ImGui.SetTooltip(warnings.Length > 0
                                        ? "Missing recording data\n" + string.Join("\n", warnings)
                                        : "Partial PvP scoreboard\nAvailable stats are saved. Automatic lookups have finished.");
                                else if (rowHovered)
                                    ImGui.SetTooltip($"{r.DutyName}\nClick for details. Right-click for more options.");

                                DrawTableCell(1, DutyClassification.DisplayType(r));
                                DrawTableCell(2, r.PlayerJob);
                                if (SetConfiguredColumnIndex(3))
                                {
                                    var width = ImGui.GetContentRegionAvail().X;
                                    var format = width >= ImGui.CalcTextSize("0000-00-00 00:00").X
                                        ? "yyyy-MM-dd HH:mm" : "MMM d HH:mm";
                                    ImGui.TextUnformatted(r.Timestamp.ToString(format));
                                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(r.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"));
                                }
                                DrawTableCell(4, FormatDuration(r.TimeInDuty));
                                DrawTableCell(5, r.JoinedInProgress ? "Yes" : "No");
                                DrawTableCell(6, r.WipeCount.ToString());
                                if (SetConfiguredColumnIndex(7))
                                    ImGui.TextUnformatted(Counts(r).TargetPlayers.ToString());
                                DrawTableCell(8, r.Completed ? "Yes" : "No");
                                if (SetConfiguredColumnIndex(9))
                                    ImGui.TextUnformatted(Counts(r).Sprouts.ToString());
                                if (SetConfiguredColumnIndex(10))
                                    ImGui.TextUnformatted(Counts(r).Mentors.ToString());
                                if (SetConfiguredColumnIndex(11))
                                    ImGui.TextUnformatted(Counts(r).Players.ToString());
                                if (SetConfiguredColumnIndex(12))
                                    ImGui.TextUnformatted(Counts(r).Deaths?.ToString() ?? "-");
                                DrawTableCell(13, r.DutyType == "PvP" ? PvpResultLabel(r, r.PvPPlacement) : "-");
                                DrawTableCell(14, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPDamageDealt)?.ToString("N0") ?? "-");
                                DrawTableCell(15, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPKills)?.ToString("N2") ?? "-");
                                DrawTableCell(16, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPAssists)?.ToString("N2") ?? "-");
                                DrawTableCell(17, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPDamageTaken)?.ToString("N0") ?? "-");
                                DrawTableCell(18, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPHealingDone)?.ToString("N0") ?? "-");
                                DrawTableCell(19, PvpDamagePerMinute(r, RecorderPvpPlayer(r))?.ToString("N0") ?? "-");
                                DrawTableCell(20, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPDamageTaken)?.ToString("N0") ?? "-");
                                DrawTableCell(21, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPHealingDone)?.ToString("N0") ?? "-");
                                DrawTableCell(22, PvpRatePerMinute(r, RecorderPvpPlayer(r)?.PvPScoreboardDeaths)?.ToString("N2") ?? "-");
                                DrawTableCell(23, QueueDescription(r));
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

        private void StartEditingRecord(DutyRecord record)
        {
            if (config.AnonymousMode) return;
            showIntroduction = false;
            recordToEdit = record;
            PrepareRecordEdit(record);
            editError = string.Empty;
            openEditRecord = true;
        }

        private void DrawEditRecordWindow()
        {
            if (!ImGui.BeginPopupModal(
                    "EditDutyRecord",
                    ImGuiWindowFlags.AlwaysAutoResize))
            {
                return;
            }

            try
            {
                if (config.AnonymousMode)
                {
                    ImGui.TextWrapped("Turn off Anonymous mode in Settings to edit player data.");
                    if (ImGui.Button("Close")) ImGui.CloseCurrentPopup();
                    return;
                }

                if (recordToEdit == null)
                {
                    ImGui.CloseCurrentPopup();
                    return;
                }

                ImGui.Text(editRepairMode ? "Fix missing recording data" : "Edit duty record");
                ImGui.Separator();

                var height = Math.Min(ImGui.GetIO().DisplaySize.Y * 0.6f, ImGui.GetFontSize() * (editRepairMode ? 32 : editColumns.Count * 2 + 6));
                try
                {
                    if (ImGui.BeginChild("RecordEditFields", new Vector2(Math.Min(ImGui.GetFontSize() * 34,
                        ImGui.GetIO().DisplaySize.X * 0.85f), height), false))
                        DrawRecordEditFields();
                }
                finally { ImGui.EndChild(); }

                if (!string.IsNullOrEmpty(editError))
                {
                    ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + Math.Min(ImGui.GetFontSize() * 34,
                        ImGui.GetIO().DisplaySize.X * 0.85f));
                    try
                    {
                        ImGui.TextColored(new Vector4(1f, 0.3f, 0.3f, 1f), editError);
                    }
                    finally { ImGui.PopTextWrapPos(); }
                }

                ImGui.Separator();

                if (ImGui.Button("Save"))
                {
                    if (TrySaveEditedRecord())
                    {
                        recordToEdit = null;
                        editDraft = null;
                        ImGui.CloseCurrentPopup();
                    }
                }

                ImGui.SameLine();

                if (ImGui.Button("Cancel"))
                {
                    recordToEdit = null;
                    editDraft = null;
                    editError = string.Empty;
                    ImGui.CloseCurrentPopup();
                }
            }
            finally
            {
                ImGui.EndPopup();
            }
        }

        private void DrawDeleteConfirmation()
        {
            if (!ImGui.BeginPopupModal(
                    "ConfirmDeleteRecord",
                    ImGuiWindowFlags.AlwaysAutoResize))
            {
                return;
            }

            try
            {
                if (recordPendingDeletion != null)
                {
                    ImGui.Text("Delete this record?");

                    ImGui.Spacing();

                    ImGui.TextUnformatted(
                        recordPendingDeletion.DutyName);

                    ImGui.TextDisabled(
                        recordPendingDeletion.Timestamp.ToString(
                            "yyyy-MM-dd HH:mm:ss"));

                    ImGui.Spacing();

                    ImGui.TextDisabled(
                        "This deletes the run and the party details saved with it.");

                    ImGui.Spacing();

                    if (ImGui.Button("Delete"))
                    {
                        var record = recordPendingDeletion;

                        config.History.Records.Remove(record);

                        config.History.SaveChange();

                        if (selectedRecord == record)
                        {
                            selectedRecord = null;
                            showDetailWindow = false;
                        }

                        recordPendingDeletion = null;

                        ImGui.CloseCurrentPopup();
                    }

                    ImGui.SameLine();

                    if (ImGui.Button("Cancel"))
                    {
                        recordPendingDeletion = null;

                        ImGui.CloseCurrentPopup();
                    }
                }
            }
            finally
            {
                ImGui.EndPopup();
            }
        }

        private static List<PartyMemberSnapshot> SortPartyMembers(DutyRecord record, int column, bool ascending)
        {
            var party = record.Party.OrderBy(member => JobCatalog.RoleOrder(member.Job)).ThenBy(member => member.Name);
            if (column == 6)
            {
                var knownFirst = party.OrderBy(member => !EffectiveDeaths(record, member).HasValue);
                return (ascending
                    ? knownFirst.ThenBy(member => EffectiveDeaths(record, member))
                    : knownFirst.ThenByDescending(member => EffectiveDeaths(record, member))).ToList();
            }

            Func<PartyMemberSnapshot, string>? value = column switch
            {
                0 => member => member.Name,
                1 => member => member.World,
                2 => member => member.Job,
                3 => member => member.Race,
                4 => member => member.Gender,
                5 => GetPlayerStatus,
                _ => null
            };
            return value == null ? party.ToList()
                : (ascending ? party.OrderBy(value) : party.OrderByDescending(value)).ToList();
        }

        private void DrawDutyFacts(DutyRecord run, bool inProgress, TimeSpan duration)
        {
            var state = inProgress ? "In progress" : run.Completed ? "Completed" : "Incomplete";
            ImGui.PushTextWrapPos();
            try { DrawSectionHeading(run.DutyName); }
            finally { ImGui.PopTextWrapPos(); }
            DrawDashboardText($"{DutyClassification.DisplayType(run)}  ·  {run.PlayerJob}  ·  {run.Timestamp:yyyy-MM-dd HH:mm:ss}");
            ImGui.Spacing();
            DrawDashboardCards("RunSummary",
            [
                new("Status", state),
                new("Duration", FormatDuration(duration)),
                run.DutyType == "PvP"
                    ? new("Result", PvpResultLabel(run, run.PvPPlacement))
                    : new("Wipes", run.WipeCount.ToString()),
                new(EncounterTargetLabel, GetDutyPlayerCounts(run).TargetPlayers.ToString())
            ], compact: true);
            ImGui.Spacing();
        }

        private void DrawRunInfo(DutyRecord r, bool inProgress, TimeSpan duration)
        {
            DrawSectionHeading("Queue");
            ImGui.TextWrapped(QueueDescription(r));
            DrawQueueDetails(r);
            if (DutySettingsLabel(r) is { } settings) ImGui.TextWrapped(settings);
            if (r.PremadeCount is > 0)
            {
                var matched = r.Party.Where(p => p.QueuedTogether).Select(p => DisplayPlayerName(p)).ToArray();
                if (matched.Length > 0) ImGui.TextWrapped($"Queued with: {string.Join(", ", matched)}");
                if (matched.Length < r.PremadeCount)
                    ImGui.TextDisabled($"Identified {matched.Length} of {r.PremadeCount} queued teammates.");
            }

            ImGui.Spacing();
            DrawSectionHeading("Entry");
            ImGui.TextWrapped(r.JoinedInProgress ? "Joined in progress" : "From the start");
            if (FrontlineMap.Find(r) is { } map)
            {
                var side = map.StartingSide(r);
                ImGui.TextUnformatted($"Starting spawn: {side ?? "Unknown"}");
                if (side != null && ImGui.IsItemHovered())
                    ImGui.SetTooltip(r.Spawn == null ? "Based on your recorded team." : "Based on your starting position.");
            }
            if (config.TrackPersonalActivity && !config.AnonymousMode && Personal?.Received(r) is int received)
            {
                ImGui.TextUnformatted($"Commendations observed: {received}");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Experimental. Based on increases during the duty and up to two minutes after completion.");
            }
            if (r.TimeBeforeJoining() is { } before)
            {
                ImGui.TextUnformatted($"Before you joined: {FormatDuration(before)}");
                if (r.Completed || inProgress)
                    ImGui.TextUnformatted($"Total duty time: {FormatDuration(before + duration)}");
            }
        }

        private void DrawDutyRoster(DutyRecord r, TimeSpan duration)
        {
            if (r.PvPRosterComplete == true)
            {
                ImGui.PushTextWrapPos();
                try
                {
                    ImGui.TextDisabled(r.TrackPvpEnemies
                        ? "PvP Tracker roster imported. Some character details may be unknown."
                        : "PvP Tracker teammate roster imported. Opposing members weren't tracked for this duty.");
                }
                finally
                {
                    ImGui.PopTextWrapPos();
                }
            }
            ImGui.Spacing();

            if (r.DutyType == "PvP")
            {
                DrawPvpRecords(r);
            }
            else if (r.Party.Count > 0)
            {
                var localPlayerName =
                    objectTable.LocalPlayer?.Name.TextValue;

                var partyWidth = ImGui.GetFontSize() * 44;
                var scroll = ImGui.GetContentRegionAvail().X < partyWidth;
                if (BeginStyledTable(
                        "partyDetail",
                        7,
                        ImGuiTableFlags.Borders |
                        ImGuiTableFlags.RowBg |
                        ImGuiTableFlags.Resizable |
                        ImGuiTableFlags.SizingStretchProp |
                        ImGuiTableFlags.Sortable | (scroll ? ImGuiTableFlags.ScrollX : ImGuiTableFlags.None),
                        scroll ? new Vector2(0, FittedTableHeight("partyDetail", r.Party.Count, true)) : default,
                        scroll ? partyWidth : 0))
                {
                    try
                    {
                        if (scroll) ImGui.TableSetupScrollFreeze(1, 0);
                        ImGui.TableSetupColumn("Name");
                        ImGui.TableSetupColumn("World");
                        ImGui.TableSetupColumn("Job");
                        ImGui.TableSetupColumn("Race");
                        ImGui.TableSetupColumn("Gender");
                        ImGui.TableSetupColumn("Status");
                        ImGui.TableSetupColumn("Deaths");

                        ImGui.TableHeadersRow();

                        var sortSpecs = ImGui.TableGetSortSpecs();
                        var sortedParty = SortPartyMembers(r,
                            sortSpecs.SpecsCount > 0 ? ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex) : -1,
                            sortSpecs.SpecsCount == 0 || sortSpecs.Specs.SortDirection == ImGuiSortDirection.Ascending);
                        if (config.AnonymousMode && sortSpecs.SpecsCount > 0 &&
                            ConfiguredSortColumn(sortSpecs.Specs.ColumnIndex) == 0)
                            sortedParty = SortTableRows(sortedParty, member => DisplayPlayerName(member),
                                sortSpecs.Specs.SortDirection == ImGuiSortDirection.Ascending, member => DisplayPlayerName(member));
                        if (sortSpecs.SpecsCount > 0)
                            sortSpecs.SpecsDirty = false;

                        foreach (var member in sortedParty)
                        {
                            ImGui.TableNextRow();

                            ImGui.TableSetColumnIndex(0);

                            if (IsRecordingPlayer(r, member, localPlayerName))
                            {
                                ImGui.TextUnformatted(
                                    $"{DisplayPlayerName(member)} (You)");
                            }
                            else
                            {
                                ImGui.TextUnformatted(DisplayPlayerName(member) + (member.QueuedTogether ? " (Premade)" : ""));
                            }
                            if (member.RosterMilliseconds is long ms && ImGui.IsItemHovered())
                            {
                                var time = TimeSpan.FromMilliseconds(Math.Min(ms, duration.TotalMilliseconds));
                                var share = duration > TimeSpan.Zero
                                    ? $" ({Math.Min(1, ms / duration.TotalMilliseconds):P0} of your run)" : "";
                                ImGui.SetTooltip($"Time on roster: {FormatDuration(time)}{share}");
                            }

                            ImGui.TableSetColumnIndex(1);
                            ImGui.TextUnformatted(DisplayPlayerWorld(member.World));

                            ImGui.TableSetColumnIndex(2);
                            ImGui.TextUnformatted(member.Job);

                            ImGui.TableSetColumnIndex(3);
                            ImGui.TextUnformatted(member.Race);

                            ImGui.TableSetColumnIndex(4);
                            ImGui.TextUnformatted(member.Gender);

                            ImGui.TableSetColumnIndex(5);
                            ImGui.TextUnformatted(GetPlayerStatus(member));

                            ImGui.TableSetColumnIndex(6);

                            ImGui.TextUnformatted(EffectiveDeaths(r, member)?.ToString() ?? "-");
                        }
                    }
                    finally
                    {
                        EndStyledTable();
                    }
                }
            }
            else
            {
                ImGui.TextDisabled(
                    "No party details were recorded for this run.");
            }
        }

        private DutyRecord? lastDetailsDuty;

        private void DrawDetailWindow()
        {
            if (!showDetailWindow || selectedRecord == null)
                return;

            var r = selectedRecord;
            var inProgress = ReferenceEquals(r, tracker.ActiveDuty);
            var duration = inProgress ? DateTime.UtcNow - r.Timestamp.ToUniversalTime() : r.TimeInDuty;
            if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;

            ImGui.SetNextWindowSize(
                new Vector2(720, 460),
                ImGuiCond.FirstUseEver);

            var isOpen = showDetailWindow;
            PushRecordStyle();

            try
            {
                if (ImGui.Begin(
                        "Duty Details###DutyDetails",
                        ref isOpen))
                {
                    DrawDutyFacts(r, inProgress, duration);
                    if (!inProgress) DrawRecordDataWarnings(r);
                    if (!ImGui.BeginTabBar("DutySections")) return;
                    try
                    {
                        var pvp = r.DutyType == "PvP";
                        var roster = pvp ? "Scoreboard" : "Party";
                        var reset = lastDetailsDuty != r || ImGui.IsWindowAppearing();
                        lastDetailsDuty = r;
                        if (ImGui.BeginTabItem($"{roster} ({r.Party.Count})###DutyRoster", reset ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                        {
                            try { DrawDutyRoster(r, duration); }
                            finally { ImGui.EndTabItem(); }
                        }
                        if (!pvp && ImGui.BeginTabItem("Deaths"))
                        {
                            try { DrawDeathTimeline(r); }
                            finally { ImGui.EndTabItem(); }
                        }
                        if (ImGui.BeginTabItem("Run Info"))
                        {
                            try { DrawRunInfo(r, inProgress, duration); }
                            finally { ImGui.EndTabItem(); }
                        }
                        if (!config.AnonymousMode && ImGui.BeginTabItem(string.IsNullOrWhiteSpace(r.Note) ? "Notes###DutyMemo" : "Notes *###DutyMemo"))
                        {
                            try
                            {
                                if (inProgress) ImGui.TextWrapped("You can add notes after the duty ends.");
                                else if (ImGui.SmallButton(string.IsNullOrWhiteSpace(r.Note) ? "Add note" : "Edit note"))
                                {
                                    noteRecord = r;
                                    noteDraft = r.Note ?? string.Empty;
                                    showNoteWindow = true;
                                }
                                if (!string.IsNullOrWhiteSpace(r.Note)) ImGui.TextWrapped(r.Note);
                            }
                            finally { ImGui.EndTabItem(); }
                        }
                    }
                    finally { ImGui.EndTabBar(); }
                }
            }
            finally
            {
                ImGui.End();
                PopRecordStyle();
            }

            showDetailWindow = isOpen;

            if (!showDetailWindow)
            {
                selectedRecord = null;
            }
        }

        private void DrawNoteWindow()
        {
            if (config.AnonymousMode || !showNoteWindow || noteRecord == null)
                return;

            ImGui.SetNextWindowSize(
                new Vector2(450, 300),
                ImGuiCond.FirstUseEver);

            var isOpen = showNoteWindow;

            try
            {
                if (ImGui.Begin(
                        $"Duty Notes - {noteRecord.DutyName}###DutyNotes",
                        ref isOpen))
                {
                    ImGui.Separator();
                    ImGui.Spacing();

                    ImGui.InputTextMultiline(
                        "##NoteText",
                        ref noteDraft,
                        4096,
                        new Vector2(-1, 180));

                    ImGui.Spacing();

                    if (ImGui.Button("Save"))
                    {
                        noteRecord.Note = noteDraft;
                        config.History.SaveChange(noteRecord);
                        isOpen = false;
                    }

                    ImGui.SameLine();

                    if (ImGui.Button("Cancel"))
                    {
                        isOpen = false;
                    }
                }
            }
            finally
            {
                ImGui.End();
            }

            showNoteWindow = isOpen;

            if (!showNoteWindow)
            {
                noteRecord = null;
                noteDraft = string.Empty;
            }
        }

        private static string? DutySettingsLabel(DutyRecord run)
        {
            if (run.HasNpcHelpers == true)
                return run.IsTrust switch
                {
                    true => "Party: Trust",
                    false => "Party: Duty Support",
                    null => "Party: NPC helpers"
                };
            if (run.DutyType == "PvP" || run.QueueOptions is not { } options) return null;
            var labels = new List<string>();
            if (options.HasFlag(DutyOptions.Unrestricted))
                labels.Add(options.HasFlag(DutyOptions.LevelSync) ? "Unrestricted with level sync" : "Unrestricted (unsynced)");
            else if (options.HasFlag(DutyOptions.LevelSync)) labels.Add("Level sync");
            if (options.HasFlag(DutyOptions.MinimumItemLevel)) labels.Add("Minimum item level");
            if (options.HasFlag(DutyOptions.SilenceEcho)) labels.Add("Silence Echo");
            if (options.HasFlag(DutyOptions.LimitedLeveling)) labels.Add("Limited leveling");
            if (labels.Count == 0 && run.QueueLootRule == 0) return null;
            if (labels.Count == 0) labels.Add("Standard");
            var loot = run.QueueLootRule switch
            {
                0 => "Normal", 1 => "Greed only", 2 => "Lootmaster", _ => "Unknown"
            };
            return $"Duty settings: {string.Join(", ", labels)}  ·  Loot: {loot}";
        }

        private void DrawQueueDetails(DutyRecord run)
        {
            if (run.QueueRouletteId == null && run.QueuedJobId == null && run.QueueWaitSeconds == null) return;
            var source = "Unknown";
            if (run.QueueRouletteId is byte id)
            {
                source = QueueSource(id);
            }
            ImGui.TextWrapped($"Queued for: {source}");
            if (run.QueuedJobId is uint jobId && GameData != null &&
                GameData.GetExcelSheet<Lumina.Excel.Sheets.ClassJob>().TryGetRow(jobId, out var job))
                ImGui.TextUnformatted($"Queued as: {job.Abbreviation.ExtractText()}");
            if (run.QueueWaitSeconds is int seconds)
                ImGui.TextUnformatted($"Queue wait: {FormatDuration(TimeSpan.FromSeconds(seconds))}");
        }

        private static string FormatDuration(TimeSpan span)
        {
            return span.TotalHours >= 1
                ? $"{(int)span.TotalHours}h {span.Minutes}m"
                : $"{span.Minutes}m {span.Seconds}s";
        }
    }
}
