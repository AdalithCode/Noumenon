using Dalamud.Bindings.ImGui;
using Noumenon.PvP;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private bool filtersExpanded;
        private const string AllQueues = "All queues";
        private const string AllTeammates = "All players";
        private const string OnlyPremades = "Only queued teammates";
        private const string ExcludePremades = "Exclude queued teammates";
        private string queueFilter = AllQueues;
        private string teammateFilter = AllTeammates;
        private bool uniquePlayers;
        private bool excludeFrequentPlayers;
        private int excludeAt = 10;
        private int? pendingExcludeAt;
        private int? pendingMinimumEncounters;

        private static void DrawEncounterSlider(string id, ref int applied, ref int? pending, int min, int max, string format)
        {
            var value = pending ?? applied;
            var changed = ImGui.SliderInt(id, ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp);
            if (ImGui.IsItemActive())
            {
                pending = value;
                return;
            }

            if (changed || ImGui.IsItemDeactivatedAfterEdit())
                applied = value;
            pending = null;
        }
        private bool favoritesOnly;
        private bool playersWithNotesOnly;
        private bool dutiesWithNotesOnly;
        private readonly Dictionary<string, DateFields> dateInputs = new();

        private sealed class DateFields
        {
            public int Year;
            public int Month;
            public int Day;
            public DateTime AppliedDate;

            public DateFields(DateTime date)
            {
                Year = date.Year;
                Month = date.Month;
                Day = date.Day;
                AppliedDate = date.Date;
            }
        }

        private void ClearFilters()
        {
            dateInputs.Clear();
            globalPlayerSearchText = string.Empty;
            playersWithNotesOnly = false;
            dutiesWithNotesOnly = false;
            globalDutySearchText = string.Empty;
            selectedDutyTypes.Clear();
            selectedPvpModes.Clear();
            selectedPlayerRaces.Clear();
            selectedPlayerGenders.Clear();
            selectedPlayerStatuses.Clear();
            selectedPlayerJobs.Clear();
            selectedOwnJobs.Clear();
            selectedPlayerWorlds.Clear();
            selectedTimeRange = 0;
            favoritesOnly = false;
            pendingMinimumEncounters = pendingExcludeAt = null;
            minimumEncounters = 1;
            uniquePlayers = false;
            queueFilter = AllQueues;
            partyFilter = null;
            teammateFilter = AllTeammates;
            excludeFrequentPlayers = false;
            excludeAt = 10;
            dutyHistoryFilter = null;
            dutyHistoryFullRunsOnly = false;
        }

        private void DrawFilterPanel(string tab, bool playerFilters = true, bool encounterFilter = false)
        {
            static int Active(HashSet<string> selection) => selection.Count > 0 ? 1 : 0;
            var activeCount = (queueFilter != AllQueues ? 1 : 0) + (PvpOnly ? 0 : Active(selectedDutyTypes)) + Active(selectedOwnJobs) +
                (selectedPvpModes.Count > 0 ? 1 : 0) +
                (string.IsNullOrWhiteSpace(globalDutySearchText) ? 0 : 1) +
                (selectedTimeRange == 0 ? 0 : 1) + (favoritesOnly ? 1 : 0) +
                (dutiesWithNotesOnly && !config.AnonymousMode ? 1 : 0);
            if (playerFilters)
            {
                activeCount += (teammateFilter != AllTeammates ? 1 : 0) + Active(selectedPlayerRaces) + Active(selectedPlayerGenders) +
                    Active(selectedPlayerStatuses) + Active(selectedPlayerJobs) + Active(selectedPlayerWorlds) +
                    (string.IsNullOrWhiteSpace(globalPlayerSearchText) ? 0 : 1) +
                    (playersWithNotesOnly && !config.AnonymousMode ? 1 : 0) +
                    (encounterFilter && minimumEncounters > 1 ? 1 : 0);
            }

            var canCountPlayers = tab is "Statistics" or "Duty Analysis";
            if (canCountPlayers && uniquePlayers) activeCount++;
            if (canCountPlayers && excludeFrequentPlayers) activeCount++;
            var countText = activeCount == 0 ? "No filters" : $"{activeCount} active";
            ImGui.SetNextItemOpen(filtersExpanded, ImGuiCond.Always);
            filtersExpanded = ImGui.CollapsingHeader($"Filters — {tab} ({countText})###GlobalFilters");
            if (!filtersExpanded)
                return;

            var height = Math.Min(ImGui.GetFontSize() * 16f,
                Math.Max(ImGui.GetFrameHeight() * 4f, ImGui.GetContentRegionAvail().Y * 0.5f));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10));
            try
            {
                try
                {
                    if (ImGui.BeginChild("FilterPanel", new Vector2(0, height), true))
                    {
                        if (ImGui.Button("Clear filters"))
                            ClearFilters();
                        ImGui.PushTextWrapPos();
                        try
                        {
                            ImGui.TextDisabled(playerFilters
                                ? "Filters apply across data tabs. Select multiple options in a dropdown to include any of them."
                                : "Summary uses duty, queue, job and date filters.");
                        }
                        finally
                        {
                            ImGui.PopTextWrapPos();
                        }
                        ImGui.Spacing();

                        var columns = playerFilters && ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 38f ? 2 : 1;
                        if (ImGui.BeginTable("FilterGroups", columns, ImGuiTableFlags.SizingStretchSame))
                        {
                            try
                            {
                                ImGui.TableNextColumn();
                                DrawDutyFilters();
                                if (playerFilters)
                                {
                                    ImGui.TableNextColumn();
                                    if (canCountPlayers)
                                    {
                                        ImGui.Checkbox("Unique players", ref uniquePlayers);
                                        if (ImGui.IsItemHovered())
                                            ImGui.SetTooltip("Count each player once per group or month. Average each player's stats first.\nDuty totals and personal stats stay the same.");
                                    }
                                    DrawPlayerFilters(encounterFilter);
                                    if (canCountPlayers)
                                    {
                                        ImGui.Spacing();
                                        ImGui.Checkbox("Exclude frequent players", ref excludeFrequentPlayers);
                                        if (excludeFrequentPlayers)
                                        {
                                            ImGui.SetNextItemWidth(-1);
                                            DrawEncounterSlider("##ExcludeAt", ref excludeAt, ref pendingExcludeAt, 2, 500, "%d+ encounters");
                                            ImGui.TextWrapped("Counts all saved duties, even outside your date filters. Your own character is exempt.");
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                ImGui.EndTable();
                            }
                        }
                    }
                }
                finally
                {
                    ImGui.EndChild();
                }
            }
            finally
            {
                ImGui.PopStyleVar();
            }
            ImGui.Spacing();
            ImGui.PushStyleColor(ImGuiCol.ChildBg, WindowAppearance.FilterBackground);
            try
            {
                ImGui.PushStyleColor(ImGuiCol.Border, WindowAppearance.Accent);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 4));
                try
                {
                    try
                    {
                        if (ImGui.BeginChild("FilterBoundary", new Vector2(0, ImGui.GetTextLineHeight() + 10), true,
                            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                            ImGui.TextUnformatted($"End of filters — {tab} below");
                    }
                    finally
                    {
                        ImGui.EndChild();
                    }
                }
                finally
                {
                    ImGui.PopStyleVar();
                }
            }
            finally
            {
                ImGui.PopStyleColor(2);
            }
            ImGui.Spacing();
        }

        private void DrawDutyFilters()
        {
            DrawSectionHeading("Duties & dates");
            ImGui.Separator();
            ImGui.TextUnformatted("Duty name");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##GlobalDutySearch", "Search duties...", ref globalDutySearchText, 100);
            ImGui.Spacing();

            if (activity == Activity.Roulettes || activityDetail == null &&
                activity is Activity.All or Activity.Standard or Activity.HighEnd or Activity.Pvp)
                DrawDutyTypeFilter();
            ImGui.TextUnformatted("Queue type");
            ImGui.SetNextItemWidth(-1);
            EditChoice("##QueueType", queueFilter, [AllQueues, "Solo", "Premade", "Unknown"], value =>
            {
                queueFilter = value;
                partyFilter = null;
            });
            if (queueFilter == "Premade") DrawPremadeFilter();
            ImGui.TextUnformatted("Your Job");
            ImGui.SetNextItemWidth(-1);
            ImGui.PushID("YourJob");
            try
            {
                DrawGroupedFilter("Jobs", "All Jobs", "Roles", selectedOwnJobs, JobCatalog.Roles,
                    config.History.Records.Where(MatchesActivity).Select(RecordedJob));
            }
            finally { ImGui.PopID(); }

            ImGui.Checkbox("Favorites only", ref favoritesOnly);
            ImGui.BeginDisabled(config.AnonymousMode);
            try { ImGui.Checkbox("Has duty note", ref dutiesWithNotesOnly); }
            finally { ImGui.EndDisabled(); }
            if (config.AnonymousMode && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Duty notes are hidden in anonymous mode.");
            ImGui.Spacing();

            ImGui.TextUnformatted("Date range");
            ImGui.SetNextItemWidth(-1);
            string[] timeRanges = ["All Time", "Last 7 Days", "Last 30 Days", "Last 90 Days", "Custom Range"];
            ImGui.Combo("##GlobalTimeRange", ref selectedTimeRange, timeRanges, timeRanges.Length);
            if (selectedTimeRange == 4)
            {
                DrawFilterDate("Start date", ref customStartDate);
                DrawFilterDate("End date", ref customEndDate);
                if (customStartDate > customEndDate)
                    ImGui.TextWrapped("The start date can't be after the end date.");
            }
        }

        private static readonly (PvpMode Mode, string Label)[] PvpModeOptions =
        [
            (PvpMode.Frontline, "Frontline"),
            (PvpMode.CrystallineConflict, "Crystalline Conflict"),
            (PvpMode.RivalWings, "Rival Wings")
        ];

        private static readonly string[] OrderedDutyTypes =
        [
            "Dungeons", "Trials", "Extreme Trials", "Unreal Trials", "Raids", "Savage Raids", "Ultimate Raids",
            "Alliance Raids", "PvP", "Guildhests", "Deep Dungeons", "V&C Dungeon", "Chaotic Alliance Raid"
        ];

        private void TogglePvpMode(PvpMode mode)
        {
            if (selectedDutyTypes.Contains("PvP") && selectedPvpModes.Count == 0)
                selectedPvpModes.UnionWith(PvpModeOptions.Select(option => option.Mode));
            if (!selectedPvpModes.Remove(mode))
                selectedPvpModes.Add(mode);
            if (selectedPvpModes.Count == 0)
                selectedDutyTypes.Remove("PvP");
            else
                selectedDutyTypes.Add("PvP");
        }

        private IEnumerable<string> ActivityDutyTypes()
        {
            if (activity == Activity.Standard) return StandardTypes;
            if (activity == Activity.HighEnd) return HighEndTypes;
            if (activity == Activity.Pvp) return ["PvP"];

            var recorded = config.History.Records.Where(MatchesActivity).Select(DutyClassification.DutyType)
                .Where(type => !string.IsNullOrWhiteSpace(type)).Concat(selectedDutyTypes).ToHashSet();
            var ordered = activity == Activity.All ? OrderedDutyTypes : OrderedDutyTypes.Where(recorded.Contains);
            return ordered.Concat(recorded.Except(OrderedDutyTypes).Order(StringComparer.OrdinalIgnoreCase));
        }

        private void DrawDutyTypeFilter()
        {
            var allLabel = PvpOnly ? "All modes" : "All duty types";
            ImGui.TextUnformatted(PvpOnly ? "PvP modes" : "Duty types");
            ImGui.SetNextItemWidth(-1);
            var preview = selectedDutyTypes.Count switch
            {
                0 => allLabel,
                1 when selectedDutyTypes.Contains("PvP") && selectedPvpModes.Count == 1 =>
                    PvpModeOptions.First(option => selectedPvpModes.Contains(option.Mode)).Label,
                1 when selectedDutyTypes.Contains("PvP") && selectedPvpModes.Count > 1 => $"PvP ({selectedPvpModes.Count} modes)",
                1 => selectedDutyTypes.Single(),
                _ => $"{selectedDutyTypes.Count} selected"
            };
            if (!ImGui.BeginCombo("##DutyTypesFilter", preview, ImGuiComboFlags.HeightLarge))
            {
                ImGui.Spacing();
                return;
            }
            try
            {
                var allTypes = selectedDutyTypes.Count == 0;
                if (ImGui.Checkbox(allLabel, ref allTypes))
                {
                    selectedDutyTypes.Clear();
                    selectedPvpModes.Clear();
                }
                ImGui.Separator();
                if (PvpOnly)
                {
                    foreach (var (mode, label) in PvpModeOptions)
                    {
                        var selected = selectedPvpModes.Contains(mode);
                        if (ImGui.Checkbox(label, ref selected)) TogglePvpMode(mode);
                    }
                    return;
                }
                ImGui.TextDisabled("Duty types");
                foreach (var dutyType in ActivityDutyTypes())
                {
                    if (dutyType != "PvP")
                    {
                        DrawFilterOption(dutyType, selectedDutyTypes);
                        continue;
                    }
                    var pvpDisabled = BeginPvpControl();
                    try
                    {
                        var pvpSelected = selectedDutyTypes.Contains("PvP");
                        if (ImGui.Checkbox("PvP", ref pvpSelected))
                        {
                            if (!selectedDutyTypes.Remove("PvP"))
                                selectedDutyTypes.Add("PvP");
                            selectedPvpModes.Clear();
                        }
                        ImGui.Indent();
                        try
                        {
                            ImGui.TextDisabled("PvP modes");
                            foreach (var (mode, label) in PvpModeOptions)
                            {
                                var selected = selectedDutyTypes.Contains("PvP") &&
                                    (selectedPvpModes.Count == 0 || selectedPvpModes.Contains(mode));
                                if (ImGui.Checkbox(label, ref selected))
                                    TogglePvpMode(mode);
                            }
                        }
                        finally
                        {
                            ImGui.Unindent();
                        }
                    }
                    finally
                    {
                        EndPvpControl(pvpDisabled);
                    }
                }
            }
            finally
            {
                ImGui.EndCombo();
            }
            ImGui.Spacing();
        }

        private void DrawPlayerFilters(bool encounterFilter)
        {
            DrawSectionHeading("Players");
            ImGui.Separator();
            ImGui.TextUnformatted(config.AnonymousMode ? "Player label" : "Player name, home world, or note");
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##GlobalPlayerSearch", config.AnonymousMode ? "Search player labels..." : "Search players or notes...", ref globalPlayerSearchText, 100);
            ImGui.BeginDisabled(config.AnonymousMode);
            try { ImGui.Checkbox("Has player note", ref playersWithNotesOnly); }
            finally { ImGui.EndDisabled(); }
            if (config.AnonymousMode && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Player notes are hidden in anonymous mode.");
            ImGui.Spacing();

            ImGui.TextUnformatted("Queued with you");
            ImGui.SetNextItemWidth(-1);
            EditChoice("##QueuedTogether", teammateFilter, [AllTeammates, OnlyPremades, ExcludePremades], value => teammateFilter = value);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Only confirmed teammates count. Excluding them keeps players from unknown queues.");
            DrawPlayerAttributeFilters();

            if (encounterFilter)
            {
                ImGui.TextUnformatted("Minimum encounters");
                ImGui.SetNextItemWidth(-1);
                DrawEncounterSlider("##MinimumEncounters", ref minimumEncounters, ref pendingMinimumEncounters, 1, 100, "%d");
                ImGui.PushTextWrapPos();
                try
                {
                    ImGui.TextDisabled("Set how many matching completed duties a player needs to appear in. Missing death counts still count toward encounters.");
                }
                finally
                {
                    ImGui.PopTextWrapPos();
                }
            }
        }

        private static void DrawSimpleFilter(
            string label, string allLabel, IEnumerable<string> options, HashSet<string> selected)
        {
            ImGui.TextUnformatted(label);
            ImGui.SetNextItemWidth(-1);
            var preview = selected.Count switch
            {
                0 => allLabel,
                1 => selected.Single(),
                _ => $"{selected.Count} selected"
            };
            if (ImGui.BeginCombo($"##{label}Filter", preview, ImGuiComboFlags.HeightLarge))
            {
                try
                {
                    ImGui.PushID(label);
                    try
                    {
                        if (ImGui.Selectable(allLabel, selected.Count == 0, ImGuiSelectableFlags.DontClosePopups))
                            selected.Clear();
                        ImGui.Separator();
                        foreach (var option in options.Concat(selected.Order(StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).ToList())
                            DrawFilterOption(option, selected);
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }
            ImGui.Spacing();
        }

        private void DrawFilterDate(string label, ref DateTime date)
        {
            if (!dateInputs.TryGetValue(label, out var input) || input.AppliedDate != date.Date)
                dateInputs[label] = input = new DateFields(date);
            ImGui.PushID(label);
            try
            {
                ImGui.TextUnformatted(label);
                if (ImGui.BeginTable("DateFields", 3, ImGuiTableFlags.SizingStretchSame))
                {
                    try
                    {
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled("Year");
                        ImGui.SetNextItemWidth(-1);
                        ImGui.InputInt("##Year", ref input.Year, 0, 0);
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled("Month");
                        ImGui.SetNextItemWidth(-1);
                        ImGui.InputInt("##Month", ref input.Month, 0, 0);
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled("Day");
                        ImGui.SetNextItemWidth(-1);
                        ImGui.InputInt("##Day", ref input.Day, 0, 0);
                    }
                    finally
                    {
                        ImGui.EndTable();
                    }
                }
            }
            finally
            {
                ImGui.PopID();
            }
            if (IsValidDate(input.Year, input.Month, input.Day))
            {
                date = new DateTime(input.Year, input.Month, input.Day);
                input.AppliedDate = date;
            }
            else
                ImGui.TextDisabled("Enter a valid date to apply this filter.");
        }
    }
}
