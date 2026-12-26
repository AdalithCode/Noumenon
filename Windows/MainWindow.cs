
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Plugin.Services;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow : Window, IDisposable
    {
        private readonly Configuration config;
        private readonly DutyTrackerService tracker;
        private readonly string exportDirectory;
        private readonly IObjectTable objectTable;
        private readonly IFontHandle? dashboardFont;
        private readonly Dictionary<string, string> worldDatacenters = WorldCatalog.KnownWorlds();
        internal IPluginLog? WorldLog { get; set; }
        private DateTime nextWorldLookup;

        private readonly HashSet<string> selectedPlayerRaces = new();
        private readonly HashSet<string> selectedPlayerGenders = new();
        private readonly HashSet<string> selectedPlayerStatuses = new();
        private readonly HashSet<string> selectedPlayerJobs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> selectedPlayerWorlds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> selectedOwnJobs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> selectedDutyTypes = new();
        private readonly HashSet<PvP.PvpMode> selectedPvpModes = new();

        private string globalPlayerSearchText = string.Empty;
        private string globalDutySearchText = string.Empty;
        private int selectedTimeRange = 0;
        private int minimumEncounters = 1;
        private DateTime customStartDate = DateTime.Today.AddDays(-30);
        private DateTime customEndDate = DateTime.Today;

        private DutyRecord? selectedRecord;
        private bool showDetailWindow;

        private (string Name, uint? Id)? dutyHistoryFilter;
        private bool dutyHistoryFullRunsOnly;
        private bool openDutyHistory;
        private bool openSettings;

        private DutyRecord? recordPendingDeletion;
        private bool openDeleteConfirmation;

        private DutyRecord? recordToEdit;
        private bool openEditRecord;
        private string editError = string.Empty;

        private DutyRecord? noteRecord = null;
        private bool showNoteWindow = false;
        private string noteDraft = string.Empty;

        private int selectedHeatmapMetric = 0;
        private int appearanceColorCount;

        public MainWindow(
            Configuration config,
            DutyTrackerService tracker,
            string exportDirectory,
            IObjectTable objectTable,
            IFontAtlas? fontAtlas = null)
            : base("Noumenon###NoumenonMain")
        {
            this.config = config;
            this.tracker = tracker;
            this.exportDirectory = exportDirectory;
            this.objectTable = objectTable;
            recordsCategory = config.DashboardCategories.GetValueOrDefault("Records");
            summaryCategory = config.DashboardCategories.GetValueOrDefault("Summary");
            statisticsCategory = config.DashboardCategories.GetValueOrDefault("Statistics");
            dutyAnalysisCategory = config.DashboardCategories.GetValueOrDefault("DutyAnalysis");
            settingsCategory = config.DashboardCategories.GetValueOrDefault("Settings");
            showIntroduction = !config.HasSeenIntroduction;
            RestoreActivity();
            IsOpen = showIntroduction;

            Size = new Vector2(800, 520);
            SizeCondition = ImGuiCond.FirstUseEver;
            dashboardFont = fontAtlas?.NewDelegateFontHandle(e =>
                e.OnPreBuild(tk => tk.Font = tk.AddDalamudAssetFont(
                    Dalamud.DalamudAsset.NotoSansCjkRegular,
                    new SafeFontConfig
                    {
                        SizePx = MathF.Round(Dalamud.Interface.UiBuilder.DefaultFontSizePx * 1.8f),
                        GlyphRanges = [0x20, 0xFF, 0x2010, 0x2026, 0]
                    })));
        }

        private static void DrawSectionHeading(string title) =>
            ImGui.TextColored(WindowAppearance.Accent, title);

        public override void PreDraw()
        {
            UpdateActivityTitle();
            appearanceColorCount = WindowAppearance.Push(config);
        }

        public override void PostDraw()
        {
            if (appearanceColorCount > 0)
                ImGui.PopStyleColor(appearanceColorCount);
            appearanceColorCount = 0;
        }

        public void Dispose()
        {
            dashboardFont?.Dispose();
            showDetailWindow = false;
            showNoteWindow = false;
            ClosePlayerNote();
            showPreviousParty = false;
            showPlayerHistory = false;
            selectedRecord = null;
            noteRecord = null;
            SaveAppearanceChanges();
        }

        public override void OnClose()
        {
            if (showIntroduction && config.StorageAvailable) FinishIntroduction();
            SaveAppearanceChanges();
        }

        public void OpenSettings()
        {
            showIntroduction = false;
            showActivityHome = false;
            openSettings = true;
            openDutyHistory = false;
            IsOpen = true;
        }

        public void OpenLastDuty()
        {
            showIntroduction = false;
            if (!config.StorageAvailable)
            {
                IsOpen = true;
                return;
            }

            selectedRecord = config.History.Records.MaxBy(record => record.Timestamp);
            showDetailWindow = selectedRecord != null;
            if (selectedRecord == null)
            {
                openSettings = false;
                dutyHistoryFilter = null;
                dutyHistoryFullRunsOnly = false;
                openDutyHistory = true;
                IsOpen = true;
            }
        }

        public void OpenDutyHistory(DutyRecord duty, bool fullRunsOnly = false)
        {
            showIntroduction = false;
            openSettings = false;
            if (string.IsNullOrWhiteSpace(duty.DutyName))
                return;

            SelectActivity(Activity.All, remember: false);
            dutyHistoryFilter = (duty.DutyName, duty.ContentFinderConditionId);
            dutyHistoryFullRunsOnly = fullRunsOnly;
            openDutyHistory = true;

            // Opening a duty from the timer resets unrelated filters.
            playersWithNotesOnly = false;
            dutiesWithNotesOnly = false;
            favoritesOnly = false;
            globalPlayerSearchText = string.Empty;
            globalDutySearchText = string.Empty;
            selectedDutyTypes.Clear();
            selectedOwnJobs.Clear();
            selectedPvpModes.Clear();
            selectedPlayerRaces.Clear();
            selectedPlayerGenders.Clear();
            selectedPlayerStatuses.Clear();
            selectedPlayerJobs.Clear();
            selectedPlayerWorlds.Clear();
            selectedTimeRange = 0;
            minimumEncounters = 1;
            uniquePlayers = false;
            queueFilter = AllQueues;
            partyFilter = null;
            teammateFilter = AllTeammates;
            excludeFrequentPlayers = false;
            excludeAt = 10;

            IsOpen = true;
        }

        public void DrawIndependentWindows()
        {
            if (!config.StorageAvailable)
                return;
            if (selectedRecord != null && !ReferenceEquals(selectedRecord, tracker.ActiveDuty) &&
                !config.History.Records.Contains(selectedRecord))
            {
                selectedRecord = null;
                showDetailWindow = false;
            }
            if (noteRecord != null && !config.History.Records.Contains(noteRecord))
            {
                noteRecord = null;
                showNoteWindow = false;
            }
            if (!showPreviousParty && !showPlayerHistory && !showDetailWindow && !showNoteWindow && notePlayer == null)
                return;
            var colorCount = WindowAppearance.Push(config);
            try
            {
                if (showPlayerHistory)
                {
                    var selected = historyUsesAllRecords ? GetFullPlayerHistory() : GetPeopleRows(GetPlayerViewData()).FirstOrDefault(player =>
                        player.Name == historyPlayerName && player.World == historyPlayerWorld);
                    DrawPlayerHistory(selected);
                }
                DrawPreviousPartyWindow();
                DrawDetailWindow();
                DrawNoteWindow();
                DrawPlayerNoteWindow();
            }
            finally
            {
                if (colorCount > 0)
                    ImGui.PopStyleColor(colorCount);
            }
        }

        private void LoadWorlds()
        {
            if (GameData == null || DateTime.UtcNow < nextWorldLookup || objectTable.LocalPlayer == null) return;
            nextWorldLookup = DateTime.MaxValue;
            try
            {
                if (!WorldCatalog.TryLoad(GameData, worldDatacenters))
                {
                    nextWorldLookup = DateTime.UtcNow.AddSeconds(10);
                    return;
                }
                worldFilterGroups = null;
                playerViewData = null;
            }
            catch (Exception ex)
            {
                WorldLog?.Warning(ex, "Could not load datacenters. Using the built-in world list.");
            }
        }

        public override void Draw()
        {
            LoadWorlds();
            if (!config.StorageAvailable)
            {
                DrawFailedLoadRestore();
                return;
            }

            if (showIntroduction)
            {
                DrawIntroduction();
                return;
            }

            if (openDutyHistory || openSettings) showActivityHome = false;
            DrawActivityBar();
            if (showActivityHome)
            {
                DrawActivityHome();
                return;
            }

            var mainTabsScope = ImGui.GetID("MainTabs");
            if (ImGui.BeginTabBar("MainTabs##RecordsPeople"))
            {
                // Refresh the cached tab order without changing saved child control IDs.
                ImGuiP.PushOverrideID(mainTabsScope);
                try
                {
                    var recordsTabFlags = openDutyHistory
                        ? ImGuiTabItemFlags.SetSelected
                        : ImGuiTabItemFlags.None;

                    if (ImGui.BeginTabItem("Records", recordsTabFlags))
                    {
                        try
                        {
                            DrawFilterPanel("Records");
                            DrawRecordsTab();
                        }
                        finally
                        {
                            ImGui.EndTabItem();
                        }
                    }

                    openDutyHistory = false;

                    if (ImGui.BeginTabItem("People"))
                    {
                        try
                        {
                            DrawFilterPanel("People", encounterFilter: true);
                            DrawPeopleTab();
                        }
                        finally
                        {
                            ImGui.EndTabItem();
                        }
                    }

                    if (ImGui.BeginTabItem("Statistics"))
                    {
                        try
                        {
                            DrawFilterPanel("Statistics", encounterFilter: true);
                            DrawStatisticsTab();
                        }
                        finally
                        {
                            ImGui.EndTabItem();
                        }
                    }

                    if (ImGui.BeginTabItem("Duty Analysis"))
                    {
                        try
                        {
                            DrawFilterPanel("Duty Analysis");
                            DrawDutyAnalysisTab();
                        }
                        finally
                        {
                            ImGui.EndTabItem();
                        }
                    }

                    if (ImGui.BeginTabItem("Summary"))
                    {
                        try
                        {
                            DrawFilterPanel("Summary", playerFilters: false);
                            DrawSummaryTab();
                        }
                        finally
                        {
                            ImGui.EndTabItem();
                        }
                    }

                    var settingsTabFlags = openSettings ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                    if (ImGui.BeginTabItem("Settings", settingsTabFlags))
                    {
                        try
                        {
                            openSettings = false;
                            DrawSettingsTab();
                        }
                        finally
                        {
                            ImGui.EndTabItem();
                        }
                    }
                }
                finally
                {
                    ImGui.PopID();
                    ImGui.EndTabBar();
                }
            }

            DrawResetSettingsConfirmation();
            if (openEditRecord)
            {
                ImGui.OpenPopup("EditDutyRecord");
                openEditRecord = false;
            }
            DrawEditRecordWindow();
            if (openDeleteConfirmation)
            {
                ImGui.OpenPopup("ConfirmDeleteRecord");
                openDeleteConfirmation = false;
            }
            DrawDeleteConfirmation();
            if (appearanceSettingsDirty && !ImGui.IsAnyItemActive())
                SaveAppearanceChanges();
        }
    }
}
