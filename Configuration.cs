global using Configuration = MentorRouletteTracker.Configuration;

using Dalamud.Configuration;
using Dalamud.Plugin;
using Noumenon.Storage;

// Dalamud saves this type name in existing settings.
namespace MentorRouletteTracker
{
    [Serializable]
    public class Configuration : IPluginConfiguration
    {
        public int Version { get; set; } = 1;
        public bool HasSeenIntroduction { get; set; }
        public List<Noumenon.SavedFilter> SavedFilters { get; set; } = [];
        public string? LastActivity { get; set; }
        public string? LastActivityDetail { get; set; }
        public HashSet<string> FavoriteActivities { get; set; } = new();
        public HashSet<string> HiddenActivities { get; set; } = new();
        public bool TrackHousingWards { get; set; }
        public bool TrackPersonalActivity { get; set; }
        public bool RecordDuties { get; set; } = true;
        [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
        public List<uint> TimerVisibleContentTypeIds { get; set; } = [2, 3, 4, 5, 6];
        public bool NotifyPreviousPlayers { get; set; }
        public bool AutoOpenPartyPlayers { get; set; }
        public bool IncludeNewPartyPlayers { get; set; }
        public bool ShowPartyPvpOptionsInPve { get; set; }
        public bool PartyInfoDetailedView { get; set; }
        [Newtonsoft.Json.JsonProperty(ObjectCreationHandling = Newtonsoft.Json.ObjectCreationHandling.Replace)]
        public List<uint> PartyInfoContentTypeIds { get; set; } = [2, 3, 4, 5, 6, 21, 28, 30, 37];
        public Dictionary<string, string> PlayerTrackAliases { get; set; } = new();
        public bool TrackPvpEnemies { get; set; } = true;
        public bool AnonymousMode { get; set; }
        public bool AnonymousUseJobs { get; set; }
        public bool AnonymousHideWorlds { get; set; } = true;
        public bool AnonymizeCsvExports { get; set; }
        public bool UseMostRecentPlayerRace { get; set; }
        public bool PeopleDetailsCollapsed { get; set; }
        public int RecentPerformanceRuns { get; set; } = 10;
        public bool IncludeSelfInStatistics { get; set; } // Fallback for settings saved before counting presets.
        public int? PlayerCountingPreset { get; set; }
        public string EncounterTargetRace { get; set; } = "Lalafell";
        public string EncounterTargetGender { get; set; } = string.Empty;
        public HashSet<string> HiddenMilestones { get; set; } = new();
        public Dictionary<string, string> DashboardCategories { get; set; } = new();
        public Dictionary<string, HashSet<string>> TableColumns { get; set; } = new();
        public Dictionary<string, List<string>> TableColumnOrder { get; set; } = new();
        public uint? WindowBackgroundColor { get; set; }
        public bool ColorPerformance { get; set; } = true;
        public bool AccessiblePerformanceColors { get; set; }
        public int PerformanceMinimum { get; set; } = 20;
        public string? AppearanceTheme { get; set; }
        public uint? PanelBackgroundColor { get; set; }
        public uint? TableHeaderBackgroundColor { get; set; }
        public uint? TableRowBackgroundColor { get; set; }
        public uint? AlternateRowBackgroundColor { get; set; }
        public uint? TabColor { get; set; }
        public uint? SelectedTabColor { get; set; }
        public uint? HoveredTabColor { get; set; }
        public uint? ButtonColor { get; set; }
        public uint? HoveredButtonColor { get; set; }
        public uint? PressedButtonColor { get; set; }
        public uint? ControlBackgroundColor { get; set; }
        public uint? HoveredControlColor { get; set; }
        public uint? ActiveControlColor { get; set; }
        public uint? AccentColor { get; set; }
        public bool WrapTableHeaders { get; set; } = true;

        [NonSerialized]
        private HistorySession? history;
        [NonSerialized]
        private IDalamudPluginInterface? pluginInterface;
        [NonSerialized]
        private string? storageError;

        internal HistorySession History => history ?? throw new InvalidOperationException("History is not initialized.");
        internal bool StorageAvailable => history != null;
        internal string? StorageError => storageError;

        public void Initialize(IDalamudPluginInterface pi, Action<Exception>? reportStorageError = null, bool createDatabase = false)
        {
            if (history != null)
                throw new InvalidOperationException("History has already been initialized.");
            pluginInterface = pi;
            var path = Path.Combine(pi.GetPluginConfigDirectory(), "history.sqlite");
            storageError = null;
            try
            {
                var store = new SqliteHistoryStore(path);
                if (createDatabase && !File.Exists(path))
                    store.Initialize();
                history = new HistorySession(store, reportStorageError);
            }
            catch (Exception ex)
            {
                storageError = ex is FileNotFoundException
                    ? "Couldn't find history.sqlite."
                    : $"Couldn't load duty history: {ex.Message}";
                reportStorageError?.Invoke(ex);
            }
        }

        public void Save()
        {
            pluginInterface?.SavePluginConfig(this);
        }

        internal void ResetPreferences()
        {
            var hasSeenIntroduction = HasSeenIntroduction;
            var playerTrackAliases = PlayerTrackAliases;
            var filters = SavedFilters;
            var defaults = new Configuration();
            foreach (var property in typeof(Configuration).GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                if (property.CanRead && property.CanWrite)
                    property.SetValue(this, property.GetValue(defaults));
            HasSeenIntroduction = hasSeenIntroduction;
            PlayerTrackAliases = playerTrackAliases;
            SavedFilters = filters;
            Save();
        }

        internal bool UpgradePvpColumnSettings()
        {
            var changed = false;
            if (TableColumns != null && TableColumns.Remove("PvP players", out var visibility))
            {
                TableColumns.TryAdd("PvP records", visibility);
                changed = true;
            }
            if (TableColumnOrder != null && TableColumnOrder.Remove("PvP players", out var order))
            {
                TableColumnOrder.TryAdd("PvP records", order);
                changed = true;
            }
            return changed;
        }

        public void DisposeHistory() => history?.Dispose();
    }
}
