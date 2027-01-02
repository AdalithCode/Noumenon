using Dalamud.Bindings.ImGui;
using Noumenon.PvP;
using Noumenon.DutyTracking;
using System.Numerics;
using System.Diagnostics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private bool filtersExpanded;
        private int activeFilterCount;
        private const string AllQueues = "All queues";
        private const string AllTeammates = "All players";
        private const string OnlyPremades = "Only queued teammates";
        private const string ExcludePremades = "Exclude queued teammates";
        private string queueFilter = AllQueues;
        private string teammateFilter = AllTeammates;
        private bool uniquePlayers;
        private bool IncludeSelfInView;

        private static readonly string[] CountingPresets =
            ["Everyone", "Without me", "Unique players", "Without me or my premade"];

        private int CurrentCountingPreset()
        {
            if (excludeFrequentPlayers || teammateFilter == OnlyPremades) return -1;
            if (teammateFilter == ExcludePremades) return !IncludeSelfInView && !uniquePlayers ? 3 : -1;
            if (uniquePlayers) return IncludeSelfInView ? 2 : -1;
            return IncludeSelfInView ? 0 : 1;
        }

        private int SavedCountingPreset => config.PlayerCountingPreset is int saved &&
            saved >= 0 && saved < CountingPresets.Length ? saved : config.IncludeSelfInStatistics ? 0 : 1;

        private bool DefaultIncludeSelf => SavedCountingPreset is 0 or 2;
        private bool DefaultUnique => SavedCountingPreset == 2;
        private string DefaultTeammates => SavedCountingPreset == 3 ? ExcludePremades : AllTeammates;

        private void RestoreCountingPreset() => ApplyCountingPreset(SavedCountingPreset);

        private void SaveCountingPreset()
        {
            var preset = CurrentCountingPreset();
            if (preset < 0 || preset == config.PlayerCountingPreset) return;
            config.PlayerCountingPreset = preset;
            config.Save();
        }

        private void ApplyCountingPreset(int preset)
        {
            IncludeSelfInView = preset is 0 or 2;
            uniquePlayers = preset == 2;
            teammateFilter = preset == 3 ? ExcludePremades : AllTeammates;
            excludeFrequentPlayers = false;
            pendingExcludeAt = null;
        }

        private void DrawCountingPreset()
        {
            var selected = CurrentCountingPreset();
            ImGui.TextUnformatted("Count players");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##CountingPreset", selected < 0 ? "Custom" : CountingPresets[selected]))
            {
                try
                {
                    for (var i = 0; i < CountingPresets.Length; i++)
                        if (ImGui.Selectable(CountingPresets[i], selected == i))
                        {
                            ApplyCountingPreset(i);
                            SaveCountingPreset();
                        }
                }
                finally { ImGui.EndCombo(); }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Unique players gives everyone equal weight, including you.\nPremade excludes only confirmed queue partners and you.\nClear all keeps your last saved preset.");
        }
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
            includeNpcRuns = false;
            dateInputs.Clear();
            globalPlayerSearchText = string.Empty;
            playersWithNotesOnly = false;
            dutiesWithNotesOnly = false;
            searchChanged = 0;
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
            RestoreCountingPreset();
            queueFilter = AllQueues;
            partyFilter = null;
            excludeAt = 10;
            dutyHistoryFilter = null;
            dutyHistoryFullRunsOnly = false;
        }

        private static readonly string[] TimeRanges = ["All Time", "Last 7 Days", "Last 30 Days", "Last 90 Days", "Custom Range"];

        private bool DrawDataTab(string title, Action<MainWindow> draw, bool playerFilters = true, bool encounterFilter = false,
            bool counting = false, bool select = false)
        {
            if (!ImGui.BeginTabItem(title, select ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                return false;
            try
            {
                DrawFilteredView(draw, playerFilters, encounterFilter, counting, title == "People");
                return true;
            }
            finally { ImGui.EndTabItem(); }
        }

        private void DrawFilterToggle(float width)
        {
            var text = activeFilterCount == 0 ? "Filters" : $"Filters ({activeFilterCount})";
            if (ImGui.Button(text + "###FilterToggle", new Vector2(width, 0)))
                filtersExpanded = !filtersExpanded;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show or hide filters. Closing the panel keeps your selections.");
        }

        private int CountActiveFilters(bool players, bool encounters, bool counting)
        {
            static int Active(bool enabled) => enabled ? 1 : 0;
            var count = Active(includeNpcRuns) + Active(selectedTimeRange != 0) + Active(selectedOwnJobs.Count > 0) +
                Active(queueFilter != AllQueues) + Active(partyFilter != null) +
                Active(selectedDutyTypes.Count > 0 || selectedPvpModes.Count > 0) +
                Active(!string.IsNullOrWhiteSpace(globalDutySearchText)) + Active(favoritesOnly) +
                Active(dutiesWithNotesOnly && !config.AnonymousMode);
            if (!players) return count;
            return count + Active(IncludeSelfInView != DefaultIncludeSelf) + Active(teammateFilter != DefaultTeammates) + Active(selectedPlayerRaces.Count > 0) +
                Active(selectedPlayerGenders.Count > 0) + Active(selectedPlayerStatuses.Count > 0) +
                Active(selectedPlayerJobs.Count > 0) + Active(selectedPlayerWorlds.Count > 0) +
                Active(!string.IsNullOrWhiteSpace(globalPlayerSearchText)) +
                Active(playersWithNotesOnly && !config.AnonymousMode) + Active(encounters && minimumEncounters > 1) +
                Active(counting && uniquePlayers != DefaultUnique) + Active(counting && excludeFrequentPlayers);
        }

        // Only the visible results panel advances work. Never carry ImGui state across frames.
        private sealed record FrameWork(object Key, IEnumerator<int> Steps);
        private FrameWork? frameWork;
        private enum ResultMode { Synchronous, Drawing, Yielded }
        private ResultMode resultMode;
        private long resultsStart;
        private bool resultsVisible;

        internal Dalamud.Plugin.Services.IPlayerState? PlayerState { get; set; }
        private string? localPlayerLabel;
        private void RefreshLocalName() => localPlayerLabel = objectTable.LocalPlayer?.Name.TextValue ??
            (PlayerState is { IsLoaded: true } state ? state.CharacterName : null);

        private long searchChanged;
        private (string Duty, string Player)? appliedSearch;

        private void UpdateSearch()
        {
            if (searchChanged != 0 && Stopwatch.GetElapsedTime(searchChanged).TotalMilliseconds < 200) return;
            searchChanged = 0;
            appliedSearch = (globalDutySearchText, globalPlayerSearchText);
        }

        private string DutySearch => searchChanged == 0 ? globalDutySearchText : appliedSearch?.Duty ?? "";
        private string PlayerSearch => searchChanged == 0 ? globalPlayerSearchText : appliedSearch?.Player ?? "";

        // Only preview results within the same history, activity and privacy settings. A newly finished duty
        // doesn't make the previous results wrong, so they stay on screen while it is added.
        private object PreviewScope => (config.History.LastHistoryEdit, config.History.ReplacementVersion,
            config.PlayerTrackAliases, activity, activityDetail,
            config.AnonymousMode, config.AnonymousUseJobs, config.AnonymousHideWorlds, localPlayerLabel);

        private void DrawResults(Action<MainWindow> draw)
        {
            resultsVisible = true;
            UpdateSearch();
            RefreshLocalName();
            resultMode = ResultMode.Drawing;
            resultsStart = Stopwatch.GetTimestamp();
            try { draw(this); }
            finally
            {
                var yielded = resultMode == ResultMode.Yielded;
                resultMode = ResultMode.Synchronous;
                if (!yielded) CancelFrameWork();
            }
        }

        private void CancelFrameWork()
        {
            frameWork?.Steps.Dispose();
            frameWork = null;
        }

        // A zero checkpoint can continue within budget. A worker wait always yields to the game.
        private const int WaitForWorker = 1;

        private bool PrepareResults(object key, IEnumerable<int> steps, bool showStatus = true)
        {
            // Once a panel yields, later requests in the same frame must not drain its work.
            if (resultMode == ResultMode.Yielded) return false;
            if (resultMode == ResultMode.Synchronous)
            {
                foreach (var _ in steps) { }
                return true;
            }

            if (!Equals(frameWork?.Key, key))
            {
                CancelFrameWork();
                frameWork = new(key, steps.GetEnumerator());
            }
            while (frameWork!.Steps.MoveNext())
            {
                if (frameWork.Steps.Current != WaitForWorker && Stopwatch.GetElapsedTime(resultsStart).TotalMilliseconds < 3) continue;
                if (showStatus) ImGui.TextDisabled("Updating results...");
                resultMode = ResultMode.Yielded;
                return false;
            }
            CancelFrameWork();
            return true;
        }

        private void DrawFilteredView(Action<MainWindow> draw, bool players, bool encounters, bool counting, bool peopleTab)
        {
            activeFilterCount = CountActiveFilters(players, encounters, counting);
            var profile = peopleTab && showPeopleProfile && !filtersExpanded;
            if (!filtersExpanded && !peopleTab)
            {
                DrawResults(draw);
                return;
            }

            var start = ImGui.GetCursorPos();
            var space = ImGui.GetContentRegionAvail();
            var font = ImGui.GetFontSize();
            var width = Math.Min(space.X, Math.Clamp(space.X * .36f, font * 20, font * 25));
            var left = space.X - width - ImGui.GetStyle().ItemSpacing.X;
            var overlay = left < font * 24 || (!profile && !filtersExpanded);
            var scope = ImGui.GetID(string.Empty);
            try
            {
                if (ImGui.BeginChild("FilteredResults", new Vector2(overlay ? 0 : left, 0), false))
                {
                    ImGuiP.PushOverrideID(scope);
                    try { DrawResults(draw); }
                    finally { ImGui.PopID(); }
                }
            }
            finally { ImGui.EndChild(); }

            if (!profile && !filtersExpanded) return;
            ImGui.SetCursorPos(new Vector2(start.X + space.X - width, start.Y));
            var background = ImGui.ColorConvertU32ToFloat4(ImGui.GetColorU32(ImGuiCol.WindowBg));
            background.W = 1;
            ImGui.PushStyleColor(ImGuiCol.ChildBg, background);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 8));
            try
            {
                if (profile)
                {
                    if (ImGui.BeginChild("PlayerDrawer", new Vector2(width, 0), true, ImGuiWindowFlags.NoScrollbar)
                        && selectedPeopleRow != null)
                        DrawPeopleProfile(selectedPeopleRow);
                    return;
                }
                if (!ImGui.BeginChild("FiltersDrawer", new Vector2(width, 0), true, ImGuiWindowFlags.NoScrollbar)) return;
                DrawSectionHeading("Filters");
                ImGui.SameLine();
                if (ImGui.SmallButton("Clear all"))
                {
                    ClearFilters();
                    activeFilterCount = 0;
                }
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Clear filters across all tabs. Keep your activity and saved counting preset.");
                ImGui.SameLine();
                var closeWidth = ImGui.CalcTextSize("Close").X + ImGui.GetStyle().FramePadding.X * 2;
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - closeWidth));
                if (ImGui.SmallButton("Close")) filtersExpanded = false;
                ImGui.Separator();
                try
                {
                    if (!ImGui.BeginChild("FilterOptions", Vector2.Zero, false)) return;
                    DrawSavedFilters();
                    if (ImGui.CollapsingHeader($"Active filters ({activeFilterCount})###ActiveSelections"))
                    {
                        if (activeFilterCount == 0) ImGui.TextDisabled("No filters applied.");
                        else DrawActiveFilters(players, encounters, counting);
                    }
                    if (counting) DrawCountingPreset();
                    if (ImGui.CollapsingHeader("Duties", ImGuiTreeNodeFlags.DefaultOpen))
                        DrawDutyFilters();
                    if (players && ImGui.CollapsingHeader("Players", ImGuiTreeNodeFlags.DefaultOpen))
                        DrawPlayerFilters();
                    if ((encounters || counting) && ImGui.CollapsingHeader("Encounters", ImGuiTreeNodeFlags.DefaultOpen))
                        DrawEncounterOptions(encounters, counting);
                }
                finally { ImGui.EndChild(); }
            }
            finally
            {
                ImGui.EndChild();
                ImGui.PopStyleVar();
                ImGui.PopStyleColor();
            }
        }

        private void DrawActiveFilters(bool playerFilters, bool encounterFilter, bool canCountPlayers)
        {
            var first = true;
            var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            var compact = ImGui.GetContentRegionAvail().X < ImGui.GetFontSize() * 28;
            bool Remove(string text)
            {
                var label = text + "  x";
                var style = ImGui.GetStyle();
                var width = ImGui.CalcTextSize(label).X + 2 * style.FramePadding.X;
                if (!first && ImGui.GetItemRectMax().X + style.ItemSpacing.X + width <= right)
                    ImGui.SameLine();
                first = false;
                var clicked = ImGui.SmallButton(label);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Remove {text}");
                return clicked;
            }

            void Choices(string label, HashSet<string> values, bool privateValues = false)
            {
                if (values.Count == 0) return;
                if (values.Count > (compact ? 1 : 3) || privateValues)
                {
                    if (Remove($"{label} ({values.Count})")) values.Clear();
                    return;
                }
                string? remove = null;
                foreach (var value in values)
                    if (Remove($"{label}: {value}")) remove = value;
                if (remove != null) values.Remove(remove);
            }

            if (selectedTimeRange != 0 && Remove(selectedTimeRange == 4
                ? $"{customStartDate:MMM d, yyyy} - {customEndDate:MMM d, yyyy}" : TimeRanges[selectedTimeRange]))
            {
                selectedTimeRange = 0;
                dateInputs.Clear();
            }
            if (includeNpcRuns && Remove("Include NPC runs")) includeNpcRuns = false;
            Choices("Your job", selectedOwnJobs);
            if (queueFilter != AllQueues && Remove("Queue: " + queueFilter))
            {
                queueFilter = AllQueues;
                partyFilter = null;
            }
            if (partyFilter != null && Remove("Selected premade")) partyFilter = null;
            if (selectedDutyTypes.Count > (compact ? 1 : 3))
            {
                if (Remove($"Duty types ({selectedDutyTypes.Count})"))
                {
                    selectedDutyTypes.Clear();
                    selectedPvpModes.Clear();
                }
            }
            else
            {
                string? removed = null;
                foreach (var type in selectedDutyTypes)
                {
                    if (type == "PvP" && selectedPvpModes.Count != 0) continue;
                    if (Remove(type)) removed = type;
                }
                if (removed != null) selectedDutyTypes.Remove(removed);
            }
            foreach (var (mode, label) in PvpModeOptions)
                if (selectedPvpModes.Contains(mode) && Remove(label)) TogglePvpMode(mode);
            if (!string.IsNullOrWhiteSpace(globalDutySearchText) && Remove(SearchLabel("Duty", globalDutySearchText)))
                globalDutySearchText = "";
            if (favoritesOnly && Remove("Favorites")) favoritesOnly = false;
            if (!config.AnonymousMode && dutiesWithNotesOnly && Remove("Duty notes")) dutiesWithNotesOnly = false;
            if (!playerFilters) return;
            if (IncludeSelfInView != DefaultIncludeSelf && Remove(IncludeSelfInView ? "Include me" : "Without me")) IncludeSelfInView = DefaultIncludeSelf;
            if (teammateFilter != DefaultTeammates && Remove(teammateFilter)) teammateFilter = DefaultTeammates;
            if (!string.IsNullOrWhiteSpace(globalPlayerSearchText) && Remove(SearchLabel("Player", globalPlayerSearchText)))
                globalPlayerSearchText = "";
            if (!config.AnonymousMode && playersWithNotesOnly && Remove("Player notes")) playersWithNotesOnly = false;
            Choices("Race", selectedPlayerRaces);
            Choices("Gender", selectedPlayerGenders);
            Choices("Job", selectedPlayerJobs);
            Choices("Status", selectedPlayerStatuses);
            Choices("World", selectedPlayerWorlds, config.AnonymousMode && config.AnonymousHideWorlds);
            if (encounterFilter && minimumEncounters > 1 && Remove($"{minimumEncounters}+ encounters"))
            {
                minimumEncounters = 1;
                pendingMinimumEncounters = null;
            }
            if (!canCountPlayers) return;
            if (uniquePlayers != DefaultUnique && Remove(uniquePlayers ? "Unique players" : "Every encounter")) uniquePlayers = DefaultUnique;
            if (excludeFrequentPlayers && Remove($"Exclude {excludeAt}+ encounters"))
            {
                excludeFrequentPlayers = false;
                pendingExcludeAt = null;
            }
        }

        private string SearchLabel(string field, string text)
        {
            if (config.AnonymousMode) return field + " search";
            var value = text.Trim().Replace("##", "# ");
            return field + ": " + (value.Length > 20 ? value[..20] + "..." : value);
        }

        private IEnumerable<string> OwnJobOptions()
        {
            foreach (var record in config.History.Records)
                if (MatchesActivity(record)) yield return RecordedJob(record);
        }

        private void DrawOwnJobFilter(float width)
        {
            ImGui.SetNextItemWidth(width);
            ImGui.PushID("YourJob");
            try
            {
                DrawGroupedFilter("Jobs", "All Jobs", "Roles", selectedOwnJobs, JobCatalog.Roles,
                    OwnJobOptions());
            }
            finally { ImGui.PopID(); }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The job you played, not the other players' jobs.");
        }

        private void DrawQueueFilter(float width)
        {
            ImGui.SetNextItemWidth(width);
            EditChoice("##QueueType", queueFilter, [AllQueues, "Solo", "Premade", "Unknown"], value =>
            {
                queueFilter = value;
                partyFilter = null;
            });
        }

        private void DrawEncounterOptions(bool encounterFilter, bool canCountPlayers)
        {
            if (!encounterFilter && !canCountPlayers) return;
            if (encounterFilter)
            {
                ImGui.TextUnformatted("Minimum encounters");
                ImGui.SetNextItemWidth(-1);
                DrawEncounterSlider("##MinimumEncounters", ref minimumEncounters, ref pendingMinimumEncounters, 1, 100, "%d");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Minimum matching completed duties per player, including runs without death counts.");
            }
            if (!canCountPlayers) return;
            ImGui.Checkbox("Include me", ref IncludeSelfInView);
            ImGui.Checkbox("Unique players", ref uniquePlayers);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Count each player once per group or month. Average each player's stats first.\nDuty totals and personal stats stay the same.");
            ImGui.Checkbox("Exclude frequent players", ref excludeFrequentPlayers);
            if (excludeFrequentPlayers)
            {
                ImGui.SetNextItemWidth(-1);
                DrawEncounterSlider("##ExcludeAt", ref excludeAt, ref pendingExcludeAt, 2, 500, "%d+ encounters");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip("Counts all saved duties, even outside your date filters. Your own character is exempt.");
            }
        }

        private void DrawDutyFilters()
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.Combo("##GlobalTimeRange", ref selectedTimeRange, TimeRanges, TimeRanges.Length);
            if (selectedTimeRange == 4)
            {
                DrawFilterDate("Start date", ref customStartDate);
                DrawFilterDate("End date", ref customEndDate);
                if (customStartDate > customEndDate)
                    ImGui.TextWrapped("The start date can't be after the end date.");
            }
            ImGui.TextUnformatted("Your job");
            DrawOwnJobFilter(-1);
            ImGui.TextUnformatted("Queue type");
            DrawQueueFilter(-1);
            if (queueFilter == "Premade") DrawPremadeFilter();
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##GlobalDutySearch", "Search duties...", ref globalDutySearchText, 100))
                searchChanged = Stopwatch.GetTimestamp();
            ImGui.Spacing();

            if (activity == Activity.Standard) ImGui.Checkbox("Include NPC runs", ref includeNpcRuns);
            if (activity is Activity.Roulettes or Activity.Npc || activityDetail == null &&
                activity is Activity.All or Activity.Standard or Activity.HighEnd or Activity.Pvp)
                DrawDutyTypeFilter();
            ImGui.Checkbox("Favorites only", ref favoritesOnly);
            if (ImGui.GetContentRegionAvail().X > ImGui.CalcTextSize("Favorites only  Has duty note").X + ImGui.GetFrameHeight() * 3)
                ImGui.SameLine();
            ImGui.BeginDisabled(config.AnonymousMode);
            try { ImGui.Checkbox("Has duty note", ref dutiesWithNotesOnly); }
            finally { ImGui.EndDisabled(); }
            if (config.AnonymousMode && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Duty notes are hidden in anonymous mode.");
            ImGui.Spacing();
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

            var recorded = config.History.Records.Where(MatchesActivity).Select(ActivityDutyType)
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

        private void DrawPlayerFilters()
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextWithHint("##GlobalPlayerSearch", config.AnonymousMode ? "Search player labels..." : "Search players, worlds or notes...", ref globalPlayerSearchText, 100))
                searchChanged = Stopwatch.GetTimestamp();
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
