using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private bool? milestoneExpansion;
        private bool openResetSettingsConfirmation;
        private bool appearanceSettingsDirty;
        private readonly Stack<Vector4> settingsSectionBounds = new();

        private void SaveAppearanceChanges()
        {
            if (!appearanceSettingsDirty)
                return;
            config.Save();
            appearanceSettingsDirty = false;
        }

        private string? settingsCategory;
        private string settingsSearch = "";
        private static readonly (string Group, string Title, string Keywords)[] SettingsPages =
        [
            ("Tracking", "Duty recording", "record duties track opposing members trust duty support npc types pvp tracker opponents enemies alliance raids dungeons trials guildhests"),
            ("Tracking", "Player tracking", "track alliance members include yourself self statistics race people most observed recently seen encounter target gender drought"),
            ("Tracking", "Party player info", "party player information include new familiar players chat notification auto open roster detailed default view new players pvp columns duty types"),
            ("Tracking", "Duty timer", "show timer display visibility show duty types dungeons trials raids pvp"),
            ("Display", "Activities", "home cards favorite favourite hide hidden pin roulettes high end pvp standard pve deep variant criterion"),
            ("Display", "Table columns", "tables columns order rearrange reset records people statistics jobs duty analysis pvp damage taken dealt kills assists winrate deaths healing done"),
            ("Display", "Milestones", "overview summary today records streaks personal bests show hide"),
            ("Display", "Appearance", "theme colors colours colorblind friendly custom background opacity transparency performance statistics sample size colorblind accessible orange pink dark white"),
            ("Manage", "Privacy", "anonymous mode anonymize hide home worlds names screenshots"),
            ("Manage", "Integrations", "plugins pvp tracker pvpstats playertrack player track import name changes home world links repository"),
            ("Manage", "History & exports", "data database create restore backup folder export csv anonymize clear delete all records"),
            ("Manage", "Help", "introduction tutorial repository github issues bugs reset all settings defaults restore defaults")
        ];

        private static readonly (string Group, string[] Pages)[] AllSettingsGroups = FindSettings("");
        private (string Group, string[] Pages)[] settingsGroups = AllSettingsGroups;

        private static (string Group, string[] Pages)[] FindSettings(string query)
        {
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return SettingsPages.Where(page =>
            {
                var text = $"{page.Group} {page.Title} {page.Keywords}";
                return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
            }).GroupBy(page => page.Group)
              .Select(group => (group.Key, group.Select(page => page.Title).ToArray())).ToArray();
        }

        private void ClearSettingsSearch()
        {
            settingsSearch = "";
            settingsGroups = AllSettingsGroups;
        }

        private void DrawSettingsTab()
        {
            if (ImGui.Button("Back"))
            {
                showSettings = false;
                ClearSettingsSearch();
                return;
            }
            ImGui.SameLine();
            var clearWidth = ImGui.CalcTextSize("Clear").X + 2 * ImGui.GetStyle().FramePadding.X + ImGui.GetStyle().ItemSpacing.X;
            ImGui.SetNextItemWidth(settingsSearch.Length == 0 ? -1 : -clearWidth);
            if (ImGui.InputTextWithHint("##SettingsSearch", "Search settings...", ref settingsSearch, 100))
                settingsGroups = settingsSearch.Length == 0 ? AllSettingsGroups : FindSettings(settingsSearch);
            if (settingsSearch.Length != 0)
            {
                ImGui.SameLine();
                if (ImGui.Button("Clear")) ClearSettingsSearch();
            }
            if (settingsGroups.Length == 0)
            {
                ImGui.TextWrapped("No matching settings. Try a different search.");
                return;
            }

            var current = settingsGroups[0].Pages[0];
            foreach (var group in settingsGroups)
                if (group.Pages.Contains(settingsCategory)) current = settingsCategory!;
            var selected = current;
            var sidebar = ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 45;
            if (sidebar)
            {
                try
                {
                    if (ImGui.BeginChild("SettingsNavigation", new Vector2(ImGui.GetFontSize() * 13, 0), true))
                    {
                        foreach (var group in settingsGroups)
                        {
                            ImGui.TextDisabled(group.Group);
                            selected = DrawCategoryChoices(group.Pages, selected, compact: false);
                            ImGui.Spacing();
                        }
                    }
                }
                finally { ImGui.EndChild(); }
                ImGui.SameLine(0, ImGui.GetStyle().ItemSpacing.X * 2);
            }
            else
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##SettingsPage", CategoryDisplayLabel(current)))
                {
                    try
                    {
                        foreach (var group in settingsGroups)
                        {
                            ImGui.TextDisabled(group.Group);
                            foreach (var page in group.Pages)
                                if (ImGui.Selectable(CategoryDisplayLabel(page), page == current)) selected = page;
                        }
                    }
                    finally { ImGui.EndCombo(); }
                }
            }
            if (current != selected)
            {
                settingsCategory = selected;
                config.DashboardCategories["Settings"] = selected;
                config.Save();
            }
            ImGui.PushID(selected);
            try
            {
                if (ImGui.BeginChild("SettingsContent", Vector2.Zero, false))
                {
                    if (sidebar)
                    {
                        DrawSectionHeading(CategoryDisplayLabel(selected));
                        ImGui.Spacing();
                    }
                    DrawSettingsContent(selected);
                }
            }
            finally
            {
                ImGui.EndChild();
                ImGui.PopID();
            }
        }

        private static readonly (uint Id, string Name)[] SettingsContentTypes = new (uint Id, string Name)[]
        {
            (2, "Dungeons"),
            (3, "Guildhests"),
            (4, "Trials"),
            (5, "Raids"),
            (6, "PvP"),
            (21, "Deep Dungeons"),
            (28, "Ultimate Raids"),
            (30, "V&C Dungeon"),
            (37, "Chaotic Alliance Raid")
        };

        private void DrawSettingsContent(string title)
        {
            switch (title)
            {
                case "Duty recording": DrawDutyRecordingSettings(); break;
                case "Player tracking": DrawPlayerTrackingSettings(); break;
                case "Party player info": DrawPartyPlayerInfoSettings(); break;
                case "Duty timer": DrawDutyTimerSettings(); break;
                case "Activities": DrawHomeCardOptions(); break;
                case "Integrations": DrawIntegrations(); break;
                case "Privacy": DrawPrivacySettings(); break;
                case "Appearance": DrawAppearanceSettings(); break;
                case "Table columns": DrawTableColumnSettings(); break;
                case "Milestones": DrawMilestoneCustomization(); break;
                case "History & exports": DrawHistorySettings(); break;
                case "Help": DrawHelpSettings(); break;
            }
        }

        private void DrawDutyRecordingSettings()
        {
            var armed = tracker.Armed;

            if (ImGui.Checkbox("Record duties", ref armed))
            {
                tracker.Armed = armed;
            }

            ImGui.PushTextWrapPos();
            try
            {
                ImGui.TextDisabled(
                    "On by default and stays on until you turn it off. Your choice is saved when you reload or restart.");
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }

            ImGui.Spacing();
            var recordNpcDuties = config.RecordNpcDuties;
            if (DrawSettingsCheckbox("Record Trust and Duty Support runs", ref recordNpcDuties))
            {
                config.RecordNpcDuties = recordNpcDuties;
                config.Save();
            }
            ImGui.Spacing();
            DrawSettingsGroupHeading("Duty types");
            ImGui.Spacing();
            DrawDutyTypeOptions(SettingsContentTypes, timer: false);
            ImGui.Spacing();
            DrawSettingsGroupHeading("PvP");
            DrawIntegrationStatus("PvpStatsStatus", "PvP Tracker", tracker.PvpTrackingAvailable);
            ImGui.TextWrapped(tracker.PvpTrackingAvailable
                ? "PvP Tracker supplies match results and player scores."
                : "To record PvP, enable PvP Tracker. See Integrations for the install link.");
            var enemyTrackingDisabled = BeginPvpControl();
            try
            {
                var trackEnemies = config.TrackPvpEnemies;
                if (DrawSettingsCheckbox("Track opposing members in PvP matches", ref trackEnemies))
                {
                    config.TrackPvpEnemies = trackEnemies;
                    config.Save();
                }
            }
            finally
            {
                EndPvpControl(enemyTrackingDisabled);
            }
            ImGui.TextDisabled("New matches only.");

        }

        internal DutyTracking.PlayerTrackLinkImport? PlayerTrackImporter { get; set; }
        private string? playerTrackImportMessage;

        private void DrawPlayerTrackingSettings()
        {
            bool includeSelf = config.IncludeSelfInStatistics;

            if (DrawSettingsCheckbox(
                "Include yourself in statistics",
                ref includeSelf))
            {
                config.IncludeSelfInStatistics = includeSelf;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Your data is still recorded when this is off. It just won't be included in statistics.");

            bool trackAlliance = config.TrackAllianceMembers;

            if (ImGui.Checkbox(
                "Track alliance members",
                ref trackAlliance))
            {
                config.TrackAllianceMembers = trackAlliance;
                config.Save();
            }

            ImGui.Spacing();
            var raceDisplay = config.UseMostRecentPlayerRace ? 1 : 0;
            ImGui.TextUnformatted("Race shown in People");
            ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 18));
            if (ImGui.Combo("##PeopleRaceDisplay", ref raceDisplay,
                    ["Most observed", "Most recently seen"], 2))
            {
                config.UseMostRecentPlayerRace = raceDisplay == 1;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Uses the encounters matching your filters. Unknown races are skipped. Ties for most observed use the most recent race.");
            ImGui.Spacing();
            DrawSettingsGroupHeading("Encounter target");
            DrawEncounterTargetSettings();

        }

        private void DrawPartyPlayerInfoSettings()
        {
            DrawSettingsGroupHeading("Display");
            var partyDisplay = (config.NotifyPreviousPlayers ? 1 : 0) +
                (config.AutoOpenPartyPlayers ? 2 : 0);
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            if (ImGui.Combo("##PartyPlayerDisplay", ref partyDisplay,
                    ["Off", "Chat message", "Automatically open window", "Chat message + open window"], 4))
            {
                config.NotifyPreviousPlayers = (partyDisplay & 1) != 0;
                config.AutoOpenPartyPlayers = (partyDisplay & 2) != 0;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show party info once per duty, after players have had time to load. Includes your alliance when Track alliance members is on.");
            ImGui.Spacing();
            ImGui.TextUnformatted("Default view");
            var defaultView = config.PartyInfoDetailedView ? 1 : 0;
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
            if (ImGui.Combo("##PartyPlayerDefaultView", ref defaultView, ["Roster", "Detailed"], 2))
            {
                config.PartyInfoDetailedView = defaultView == 1;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Used whenever Party Player Info opens.");
            ImGui.Spacing();
            var includeNew = config.IncludeNewPartyPlayers;
            if (DrawSettingsCheckbox("Include new players", ref includeNew))
            {
                config.IncludeNewPartyPlayers = includeNew;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Include party and alliance members you haven't recorded duties with yet.");
            var showPvpInPve = config.ShowPartyPvpOptionsInPve;
            if (DrawSettingsCheckbox("Show PvP options in PvE instances", ref showPvpInPve))
            {
                config.ShowPartyPvpOptionsInPve = showPvpInPve;
                config.Save();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show your selected PvP columns in Party Player Info during PvE duties too.");

            ImGui.Spacing();
            DrawSettingsGroupHeading("Duty types");
            ImGui.TextDisabled("Choose which duties show party player info.");
            ImGui.Spacing();
            DrawDutyTypeOptions(SettingsContentTypes, config.PartyInfoContentTypeIds,
                "PartyInfoDutyTypes", "PartyInfo");
            ImGui.Spacing();
            DrawSettingsGroupHeading("Detailed View Columns");
            DrawTableColumnSettings("Familiar Players");
        }

        private void DrawDutyTimerSettings()
        {
            ImGui.TextDisabled("Choose which duties show the timer.");
            ImGui.Spacing();
            DrawDutyTypeOptions(SettingsContentTypes, timer: true);

        }

        private void DrawIntegrations()
        {
            DrawPvpStatsStatus();
            ImGui.Separator();
            ImGui.Spacing();
            var playerTrackAvailable = PlayerTrackImporter?.Available == true;
            DrawPlayerTrackStatus();
            ImGui.BeginDisabled(!playerTrackAvailable);
            try
            {
                if (ImGui.Button("Import PlayerTrack name changes"))
                    playerTrackImportMessage = PlayerTrackImporter!.Import();
            }
            finally { ImGui.EndDisabled(); }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Import known name and home world changes for recorded players. Requires PlayerTrack to be enabled.");
            if (playerTrackImportMessage != null)
                ImGui.TextWrapped(playerTrackImportMessage);
            ImGui.Spacing();
        }

        private void DrawHelpSettings()
        {
            if (ImGui.Button("Show introduction"))
                showIntroduction = true;
            if (ImGui.Button("Open Noumenon repository"))
                Dalamud.Utility.Util.OpenLink("https://github.com/AdalithCode/Noumenon");
            if (ImGui.Button("Report an issue"))
                Dalamud.Utility.Util.OpenLink("https://github.com/AdalithCode/Noumenon/issues");
            ImGui.TextWrapped("Found a bug or have an idea? Post it in the repository's Issues tab. For bugs, include what happened and how to reproduce it if you can.");
            ImGui.Spacing();
            DrawSettingsGroupHeading("Defaults");
            if (ImGui.Button("Reset all settings")) openResetSettingsConfirmation = true;

        }

        private bool BeginPvpControl(bool isPvp = true)
        {
            var disabled = isPvp && !tracker.PvpTrackingAvailable;
            if (disabled)
                ImGui.PushStyleColor(ImGuiCol.CheckMark, new Vector4(0.6f, 0.6f, 0.6f, 1f));
            ImGui.BeginDisabled(disabled);
            return disabled;
        }

        private static void EndPvpControl(bool disabled)
        {
            ImGui.EndDisabled();
            if (disabled)
                ImGui.PopStyleColor();
        }

        private void DrawPlayerTrackStatus()
        {
            var playerTrackAvailable = PlayerTrackImporter?.Available == true;
            DrawIntegrationStatus("PlayerTrackStatus", "PlayerTrack", playerTrackAvailable);
            ImGui.TextWrapped("Optional. Update a player to their new name or home world by importing PlayerTrack's known changes.");
            if (!playerTrackAvailable && config.PlayerTrackAliases.Count > 0)
                ImGui.TextWrapped("Your saved player links are still active.");
            if (ImGui.Button("Open PlayerTrack repository", new Vector2(
                    Math.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 24), ImGui.GetFrameHeight() * 1.4f)))
                Dalamud.Utility.Util.OpenLink("https://github.com/Infiziert90/PlayerTrack");
            ImGui.Spacing();
        }

        private static void DrawIntegrationStatus(string id, string name, bool enabled)
        {
            ImGui.PushStyleColor(ImGuiCol.ChildBg, enabled ? new Vector4(0.06f, 0.20f, 0.09f, 1f) : new Vector4(0.24f, 0.06f, 0.05f, 1f));
            try
            {
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 4));
                try
                {
                    try
                    {
                        if (ImGui.BeginChild(id, new Vector2(0, ImGui.GetTextLineHeight() + 10), true,
                            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                            ImGui.TextColored(enabled ? new Vector4(0.45f, 1f, 0.55f, 1f) : new Vector4(1f, 0.45f, 0.40f, 1f),
                                enabled ? $"{name} enabled" : $"{name} unavailable");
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
                ImGui.PopStyleColor();
            }
        }

        private void DrawPvpStatsStatus()
        {
            var enabled = tracker.PvpTrackingAvailable;
            DrawIntegrationStatus("PvpStatsStatus", "PvP Tracker", enabled);
            ImGui.TextWrapped(enabled
                ? "PvP Tracker supplies each match's player list, scores, and results to Noumenon."
                : "Enable PvP Tracker in /xlplugins to record PvP matches. Its repository has installation instructions.");
            if (ImGui.Button("Open PvP Tracker repository", new Vector2(
                    Math.Min(ImGui.GetContentRegionAvail().X, ImGui.GetFontSize() * 24), ImGui.GetFrameHeight() * 1.4f)))
                Dalamud.Utility.Util.OpenLink("https://github.com/wrath16/PvpStats");
            ImGui.Spacing();
        }

        private void DrawResetSettingsConfirmation()
        {
            const string title = "Reset all settings##ResetAllSettings";
            if (openResetSettingsConfirmation)
            {
                ImGui.OpenPopup(title);
                openResetSettingsConfirmation = false;
            }
            if (!ImGui.IsPopupOpen(title))
                return;
            const string message = "Reset settings, colors, columns, and filters to their defaults? Duty records and notes stay saved.";
            var style = ImGui.GetStyle();
            var width = ImGui.GetFontSize() * 28;
            var textHeight = ImGui.CalcTextSize(message, false, width - style.WindowPadding.X * 2).Y;
            var height = textHeight + style.WindowPadding.Y * 2 + style.ItemSpacing.Y * 3 +
                ImGui.GetFrameHeight() + ImGui.GetFrameHeightWithSpacing();
            ImGui.SetNextWindowSize(new Vector2(width, height), ImGuiCond.Always);
            ImGui.SetNextWindowPos(ImGui.GetWindowPos() + ImGui.GetWindowSize() * 0.5f,
                ImGuiCond.Always, new Vector2(0.5f));
            if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings))
                return;
            try
            {
                ImGui.TextWrapped(message);
                ImGui.Spacing();
                if (ImGui.Button("Reset settings"))
                {
                    ResetAllSettings();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel##ResetSettings"))
                    ImGui.CloseCurrentPopup();
            }
            finally
            {
                ImGui.EndPopup();
            }
        }

        private void ResetAllSettings()
        {
            config.ResetPreferences();
            SelectActivity(Activity.All, remember: false);
            ClearFilters();
            filtersExpanded = false;
            selectedHeatmapMetric = 0;
            queueMinimum = 1;
            queueView = queueMetric = 0;
            recordsCategory = null;
            recordsCategoryApplied = false;
            summaryCategory = null;
            statisticsCategory = null;
            dutyAnalysisCategory = null;
            settingsCategory = null;
            ClearSettingsSearch();
            milestoneExpansion = false;
        }

        private void DrawHistorySettings()
        {
            UpdateCsvExport();
            UpdateHistoryBackup();
            DrawSettingsGroupHeading("Backups");
            ImGui.TextWrapped("Noumenon backs up your history on the first save each day and keeps the last 7 daily backups.");
            ImGui.TextWrapped("Backups and exports include your full history, regardless of filters.");
            ImGui.Spacing();
            ImGui.BeginDisabled(historyBackupTask != null);
            try
            {
                if (ImGui.Button("Create backup"))
                    StartHistoryBackup();
            }
            finally
            {
                ImGui.EndDisabled();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Saves duty history, player details, notes, and your current duty. Settings and CSV files aren't included.");
            if (ImGui.GetContentRegionAvail().X >= ImGui.CalcTextSize("Create backup Open backups folder").X +
                4 * ImGui.GetStyle().FramePadding.X + ImGui.GetStyle().ItemSpacing.X)
                ImGui.SameLine();
            if (ImGui.Button("Open backups folder"))
                OpenHistoryBackupsFolder();
            ImGui.Spacing();
            ImGui.BeginDisabled(historyBackupTask != null || !tracker.CanRestoreHistory);
            try
            {
                if (ImGui.Button("Restore backup..."))
                    OpenHistoryRestore();
            }
            finally { ImGui.EndDisabled(); }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Restore outside a duty. Your current history is backed up first. Settings stay as they are.");
            DrawHistoryRestore();
            if (!string.IsNullOrEmpty(lastBackupMessage))
            {
                ImGui.PushTextWrapPos();
                try
                {
                    ImGui.TextColored(backupFailed ? new Vector4(1f, 0.4f, 0.4f, 1f) : new Vector4(0.4f, 1f, 0.4f, 1f),
                        lastBackupMessage);
                }
                finally
                {
                    ImGui.PopTextWrapPos();
                }
            }
            ImGui.Spacing();
            DrawSettingsGroupHeading("CSV Export");
            var anonymousCsv = config.AnonymousMode || config.AnonymizeCsvExports;
            ImGui.BeginDisabled(config.AnonymousMode);
            try
            {
                if (ImGui.Checkbox("Anonymize CSV exports", ref anonymousCsv))
                {
                    config.AnonymizeCsvExports = anonymousCsv;
                    config.Save();
                }
            }
            finally { ImGui.EndDisabled(); }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Replaces player names in new CSV files. Anonymous mode always anonymizes exports. Existing files and backups keep their original data.");
            ImGui.BeginDisabled(csvExportTask != null);
            try
            {
                if (ImGui.Button("Export CSV"))
                    StartCsvExport();
            }
            finally
            {
                ImGui.EndDisabled();
            }

            ImGui.Spacing();
            DrawSettingsGroupHeading("Delete History");
            if (ImGui.Button("Clear all records"))
            {
                ImGui.OpenPopup("ConfirmClear");
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Clears saved history, even records hidden by filters. Your current duty, settings, exports, and backups stay.");

            if (ImGui.BeginPopup("ConfirmClear"))
            {
                try
                {
                    ImGui.PushTextWrapPos(ImGui.GetFontSize() * 26);
                    try
                    {
                        ImGui.TextUnformatted("Clear all saved duty records?");
                        ImGui.TextWrapped("This removes saved duties, player details, duty notes, and player notes from your history. You can't undo it here.");
                        ImGui.Spacing();
                        ImGui.TextWrapped("Your current duty and settings stay. CSV exports, backups, and older recovery copies aren't deleted.");
                    }
                    finally
                    {
                        ImGui.PopTextWrapPos();
                    }

                    ImGui.Spacing();

                    if (ImGui.Button("Yes, clear"))
                    {
                        config.History.Records.Clear();
                        config.History.PlayerNotes.Clear();
                        ClosePlayerNote();
                        config.History.Save();

                        selectedRecord = null;
                        showDetailWindow = false;

                        ImGui.CloseCurrentPopup();
                    }

                    ImGui.SameLine();

                    if (ImGui.Button("Cancel"))
                    {
                        ImGui.CloseCurrentPopup();
                    }
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }

            if (!string.IsNullOrEmpty(lastExportMessage))
            {
                ImGui.Spacing();

                ImGui.TextColored(
                    exportFailed ? new Vector4(1f, 0.4f, 0.4f, 1f) : new Vector4(0.4f, 1f, 0.4f, 1f),
                    lastExportMessage);
            }

            ImGui.Spacing();
        }

        private void BeginSettingsOutline()
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            settingsSectionBounds.Push(new Vector4(min.X, min.Y, max.X, max.Y));
            ImGui.BeginGroup();
        }

        private void EndSettingsOutline()
        {
            ImGui.Dummy(new Vector2(0, 4));
            ImGui.EndGroup();
            var bounds = settingsSectionBounds.Pop();
            ImGui.GetWindowDrawList().AddRect(new Vector2(bounds.X, bounds.Y),
                new Vector2(bounds.Z, ImGui.GetItemRectMax().Y), ImGui.GetColorU32(ImGuiCol.Separator), 4f);
        }

        private static void DrawSettingsGroupHeading(string title)
        {
            DrawSectionHeading(CategoryDisplayLabel(title));
            ImGui.Separator();
            ImGui.Spacing();
        }

        private static int SettingsChoiceColumns(IEnumerable<string> labels)
        {
            var minimumWidth = labels.Max(label => ImGui.CalcTextSize(label).X) +
                ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + 16;
            return Math.Clamp((int)(ImGui.GetContentRegionAvail().X / Math.Max(1, minimumWidth)), 1, 3);
        }

        private static bool DrawSettingsCheckbox(string label, ref bool value)
        {
            var style = ImGui.GetStyle();
            if (ImGui.CalcTextSize(label).X + ImGui.GetFrameHeight() + style.ItemInnerSpacing.X <= ImGui.GetContentRegionAvail().X)
                return ImGui.Checkbox(label, ref value);
            ImGui.BeginGroup();
            try
            {
                var changed = ImGui.Checkbox("##" + label, ref value);
                ImGui.SameLine(0, style.ItemInnerSpacing.X);
                ImGui.PushTextWrapPos();
                try { ImGui.TextUnformatted(label); }
                finally { ImGui.PopTextWrapPos(); }
                if (ImGui.IsItemClicked())
                {
                    value = !value;
                    changed = true;
                }
                return changed;
            }
            finally { ImGui.EndGroup(); }
        }

        private void DrawDutyTypeOptions((uint Id, string Name)[] contentTypes, bool timer)
        {
            DrawDutyTypeOptions(contentTypes,
                timer ? config.TimerVisibleContentTypeIds : config.TrackedContentTypeIds,
                timer ? "TimerDutyTypes" : "RecordingDutyTypes",
                timer ? "TimerVisibility" : "DutyTracking");
        }

        private void DrawDutyTypeOptions((uint Id, string Name)[] contentTypes, List<uint> selected,
            string tableId, string checkboxId)
        {
            var minimumWidth = contentTypes.Max(type => ImGui.CalcTextSize(type.Name).X) +
                ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + 16;
            var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / Math.Max(1, minimumWidth)), 1, 3);
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(6, 4));
            try
            {
                if (!ImGui.BeginTable(tableId, columns, ImGuiTableFlags.SizingStretchSame)) return;
                try
                {
                    foreach (var contentType in contentTypes.OrderBy(type => Array.IndexOf(OrderedDutyTypes, type.Name)))
                    {
                        ImGui.TableNextColumn();
                        var disabled = BeginPvpControl(contentType.Id == 6);
                        try
                        {
                            var enabled = selected.Contains(contentType.Id);
                            if (ImGui.Checkbox($"{contentType.Name}##{checkboxId}", ref enabled))
                            {
                                if (enabled) selected.Add(contentType.Id);
                                else selected.Remove(contentType.Id);
                                config.Save();
                            }
                        }
                        finally { EndPvpControl(disabled); }
                    }
                }
                finally { ImGui.EndTable(); }
            }
            finally { ImGui.PopStyleVar(); }
        }

        private void DrawAppearanceSettings()
        {
            DrawThemeSettings();
            DrawPerformanceSettings();
            if (!ImGui.TreeNodeEx("Custom colors", ImGuiTreeNodeFlags.SpanAvailWidth)) return;
            BeginSettingsOutline();
            try { DrawCustomColorSettings(); }
            finally
            {
                EndSettingsOutline();
                ImGui.TreePop();
                ImGui.Spacing();
            }
        }

        private void DrawCustomColorSettings()
        {
            ImGui.PushTextWrapPos();
            try
            {
                ImGui.TextDisabled("Your theme and colors are saved just for you. Use Opacity to control transparency. Reset colors returns to your Dalamud theme.");
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
            ImGui.Spacing();

            ImGui.BeginDisabled(WindowAppearance.SelectedTheme(config) != "Custom");
            try
            {
                DrawBackgroundColor("Window background", config.WindowBackgroundColor,
                    ImGui.ColorConvertU32ToFloat4(ImGui.GetColorU32(ImGuiCol.WindowBg)), value => config.WindowBackgroundColor = value);
                DrawBackgroundColor("Panel background", config.PanelBackgroundColor,
                    ImGui.ColorConvertU32ToFloat4(ImGui.GetColorU32(ImGuiCol.ChildBg)), value => config.PanelBackgroundColor = value);
                DrawBackgroundColor("Table headers", config.TableHeaderBackgroundColor,
                    WindowAppearance.DefaultTableHeader, value => config.TableHeaderBackgroundColor = value);
                DrawBackgroundColor("Table rows", config.TableRowBackgroundColor,
                    ImGui.ColorConvertU32ToFloat4(ImGui.GetColorU32(ImGuiCol.TableRowBg)), value => config.TableRowBackgroundColor = value);
                DrawBackgroundColor("Alternate table rows", config.AlternateRowBackgroundColor,
                    WindowAppearance.DefaultAlternateRow, value => config.AlternateRowBackgroundColor = value);

            }
            finally { ImGui.EndDisabled(); }

            if (ImGui.Button("Reset colors"))
            {
                config.AppearanceTheme = "Dalamud";
                config.WindowBackgroundColor = null;
                config.PanelBackgroundColor = null;
                config.TableHeaderBackgroundColor = null;
                config.TableRowBackgroundColor = null;
                config.AlternateRowBackgroundColor = null;
                config.TabColor = null;
                config.SelectedTabColor = null;
                config.HoveredTabColor = null;
                config.ButtonColor = null;
                config.HoveredButtonColor = null;
                config.PressedButtonColor = null;
                config.ControlBackgroundColor = null;
                config.HoveredControlColor = null;
                config.ActiveControlColor = null;
                config.AccentColor = null;
                appearanceSettingsDirty = true;
                SaveAppearanceChanges();
            }
            ImGui.Spacing();
            ImGui.TextDisabled("Table preview");
            if (BeginStyledTable("AppearancePreview", 2,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                try
                {
                    ImGui.TableSetupColumn("Row");
                    ImGui.TableSetupColumn("Example");
                    ImGui.TableHeadersRow();
                    for (var i = 0; i < 3; i++)
                    {
                        ImGui.TableNextRow();
                        DrawTableCell(0, $"Row {i + 1}");
                        DrawTableCell(1, i % 2 == 0 ? "Table row color" : "Alternate row color");
                    }
                }
                finally
                {
                    EndStyledTable();
                }
            }
            ImGui.Spacing();
            var wrap = config.WrapTableHeaders;
            if (ImGui.Checkbox("Wrap headers in very narrow columns", ref wrap))
            {
                config.WrapTableHeaders = wrap;
                config.Save();
            }
        }

        private void DrawBackgroundColor(string label, uint? saved, Vector4 fallback, Action<uint?> update)
        {
            ImGui.PushID(label);
            try
            {
                ImGui.TextUnformatted(label);
                var color = saved.HasValue ? ImGui.ColorConvertU32ToFloat4(saved.Value) : fallback;
                var customized = saved.HasValue;
                var resetWidth = ImGui.CalcTextSize("Default").X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;
                ImGui.SetNextItemWidth(Math.Max(1, Math.Min(280, ImGui.GetContentRegionAvail().X - resetWidth)));
                if (ImGui.ColorEdit4("##Color", ref color, ImGuiColorEditFlags.NoAlpha))
                {
                    if (!customized)
                        color.W = 1f;
                    update(ImGui.ColorConvertFloat4ToU32(color));
                    appearanceSettingsDirty = true;
                    customized = true;
                }
                if (ImGui.IsItemDeactivatedAfterEdit())
                    SaveAppearanceChanges();
                ImGui.SameLine();
                if (customized)
                {
                    if (ImGui.SmallButton("Reset"))
                    {
                        update(null);
                        appearanceSettingsDirty = true;
                        SaveAppearanceChanges();
                    }
                }
                else
                {
                    ImGui.TextDisabled("Default");
                }
                var opacity = color.W * 100f;
                var opacityLabelWidth = ImGui.CalcTextSize("Opacity").X + ImGui.GetStyle().ItemSpacing.X;
                ImGui.SetNextItemWidth(Math.Max(1, Math.Min(280, ImGui.GetContentRegionAvail().X - opacityLabelWidth)));
                if (ImGui.SliderFloat("Opacity", ref opacity, 0, 100, "%.0f%%"))
                {
                    color.W = opacity / 100f;
                    update(ImGui.ColorConvertFloat4ToU32(color));
                    appearanceSettingsDirty = true;
                }
                if (ImGui.IsItemDeactivatedAfterEdit())
                    SaveAppearanceChanges();
            }
            finally
            {
                ImGui.PopID();
            }
            ImGui.Spacing();
        }

        private void DrawMilestoneCustomization()
        {
            if (ImGui.SmallButton("Collapse groups")) milestoneExpansion = false;
            ImGui.SameLine();
            if (ImGui.SmallButton("Expand groups")) milestoneExpansion = true;
            ImGui.Spacing();
            config.HiddenMilestones ??= new();
            RefreshMilestonesIfNeeded(objectTable.LocalPlayer?.Name.TextValue, forSettings: true);

            var changed = false;
            if (ImGui.Button("Show all milestones") && config.HiddenMilestones.Count > 0)
            {
                config.HiddenMilestones.Clear();
                changed = true;
            }
            ImGui.Separator();

            if (milestoneSections.Count == 0)
                ImGui.TextWrapped("Complete a duty to see its milestone options.");
            foreach (var section in milestoneSections)
            {
                ImGui.PushID(section.Title);
                try
                {
                    if (milestoneExpansion.HasValue)
                        ImGui.SetNextItemOpen(milestoneExpansion.Value, ImGuiCond.Always);
                    if (ImGui.TreeNodeEx(MilestoneTitle(section.Title), ImGuiTreeNodeFlags.SpanAvailWidth))
                    {
                        BeginSettingsOutline();
                        try
                        {
                            foreach (var row in section.Rows)
                            {
                                var key = MilestoneKey(section.Title, row.Label);
                                var visible = !config.HiddenMilestones.Contains(key);
                                var toggled = false;
                                var pvpDisabled = BeginPvpControl(section.Title is "PvP player stats" or "Your PvP results" || row.Label.Contains("(PvP)", StringComparison.Ordinal));
                                try
                                {
                                    toggled = ImGui.Checkbox($"{EncounterMilestoneLabel(row.Label)}##{row.Label}", ref visible);
                                }
                                finally
                                {
                                    EndPvpControl(pvpDisabled);
                                }
                                if (!toggled)
                                    continue;
                                if (visible)
                                    config.HiddenMilestones.Remove(key);
                                else
                                    config.HiddenMilestones.Add(key);
                                changed = true;
                            }
                        }
                        finally
                        {
                            EndSettingsOutline();
                            ImGui.TreePop();
                            ImGui.Spacing();
                        }
                    }
                }
                finally
                {
                    ImGui.PopID();
                }
            }
            milestoneExpansion = null;

            if (changed)
                config.Save();
        }

    }
}
