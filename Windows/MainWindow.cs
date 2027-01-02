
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
        internal string? DiskWarning { get; set; }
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
        private bool showSettings;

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
            RestoreCountingPreset();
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
            if (!resultsVisible) CancelFrameWork();
            resultsVisible = false;
            if (appearanceColorCount > 0)
                ImGui.PopStyleColor(appearanceColorCount);
            appearanceColorCount = 0;
        }

        public void Dispose()
        {
            CancelFrameWork();
            dashboardFont?.Dispose();
            showDetailWindow = false;
            showNoteWindow = false;
            ClosePlayerNote();
            showPreviousParty = false;
            showPlayerHistory = false;
            detachedIdentity = null;
            detachedLookup.Reset();
            historyLookup.Reset();
            selectedRecord = null;
            noteRecord = null;
            SaveAppearanceChanges();
        }

        public override void OnClose()
        {
            searchChanged = 0;
            CancelFrameWork();
            if (showIntroduction && config.StorageAvailable) FinishIntroduction();
            SaveAppearanceChanges();
        }

        public void OpenSettings()
        {
            showIntroduction = false;
            showSettings = true;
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
                showSettings = false;
                dutyHistoryFilter = null;
                dutyHistoryFullRunsOnly = false;
                openDutyHistory = true;
                IsOpen = true;
            }
        }

        public void OpenDutyHistory(DutyRecord duty, bool fullRunsOnly = false)
        {
            showIntroduction = false;
            showSettings = false;
            if (string.IsNullOrWhiteSpace(duty.DutyName))
                return;

            SelectActivity(Activity.All, remember: false);
            ClearFilters();
            dutyHistoryFilter = (duty.DutyName, duty.ContentFinderConditionId);
            dutyHistoryFullRunsOnly = fullRunsOnly;
            openDutyHistory = true;

            IsOpen = true;
        }

        public void DrawIndependentWindows()
        {
            if (!config.StorageAvailable)
                return;
            if (searchChanged != 0) UpdateSearch();
            RefreshLocalName();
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
            if (detachedIdentity == null && !showPreviousParty && !showPlayerHistory && !showDetailWindow && !showNoteWindow && notePlayer == null && !showDailyRecap)
                return;
            if (!LabelsReady()) return;
            var colorCount = WindowAppearance.Push(config);
            try
            {
                DrawDetachedProfile();
                if (showPlayerHistory)
                {
                    UpdateProfile(historyLookup, historyPlayerName ?? "", historyPlayerWorld ?? "", historyUsesAllRecords);
                    DrawPlayerHistory(historyLookup.Row);
                    if (!showPlayerHistory) historyLookup.Reset();
                }
                DrawDailyRecap();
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
                peopleViewData = null;
                playerViewData = null;
            }
            catch (Exception ex)
            {
                WorldLog?.Warning(ex, "Could not load datacenters. Using the built-in world list.");
            }
        }

        private void DrawActivityTabs()
        {
            var mainTabsScope = ImGui.GetID("MainTabs");
            if (ImGui.BeginTabBar("MainTabs##OverviewFirst", ImGuiTabBarFlags.FittingPolicyScroll))
            {
                // Refresh the cached tab order without changing saved child control IDs.
                ImGuiP.PushOverrideID(mainTabsScope);
                try
                {
                    DrawDataTab("Overview###Summary", static window => window.DrawSummaryTab(), playerFilters: false);
                    if (DrawDataTab("Records", static window => window.DrawRecordsTab(), select: openDutyHistory))
                        openDutyHistory = false;
                    DrawDataTab("People", static window => window.DrawPeopleTab(), encounterFilter: true);
                    DrawDataTab("Statistics", static window => window.DrawStatisticsTab(), encounterFilter: true, counting: true);
                    DrawDataTab("Duty Analysis", static window => window.DrawDutyAnalysisTab(), counting: true);
                }
                finally
                {
                    ImGui.PopID();
                    ImGui.EndTabBar();
                }
            }
        }

        internal Storage.HistorySession? ActiveHistory => config.StorageAvailable ? config.History : null;
        internal string? PersonalWarning => Personal?.Failed == true
            ? "Personal tracking stopped. Check free space and /xllog, then reload Noumenon outside a duty."
            : null;

        private static void DrawStorageWarning(string message)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, RecordWarningColor);
            try { ImGui.TextWrapped(message); }
            finally { ImGui.PopStyleColor(); }
            ImGui.Separator();
        }

        public override void Draw()
        {
            LoadWorlds();
            if (DiskWarning != null) DrawStorageWarning(DiskWarning);
            if (ActiveHistory is { SaveWarning: { } warning } history)
            {
                DrawStorageWarning(warning);
                if (ImGui.SmallButton("Retry save")) history.RetrySave();
            }
            if (PersonalWarning is { } personalWarning) DrawStorageWarning(personalWarning);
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

            // Prepare in Settings too, so the user can change styles or turn privacy off while waiting.
            if (!LabelsReady() && !showSettings)
            {
                ImGui.TextDisabled("Preparing anonymous labels...");
                return;
            }

            if (openDutyHistory)
            {
                showActivityHome = false;
                if (activity == Activity.Personal) SelectActivity(Activity.All, remember: false);
            }
            if (showSettings)
                DrawSettingsTab();
            else
            {
                DrawActivityBar();
                if (showActivityHome)
                    DrawActivityHome();
                else if (activity == Activity.Personal)
                    DrawPersonalPreview();
                else
                    DrawActivityTabs();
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
