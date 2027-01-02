using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    internal ActivityTracker? Personal { get; set; }
    private readonly PlayerAnonymizer playerAnonymizer = new();
    private long privacyHistoryVersion = -1;
    private long privacyReplacementVersion = -1;
    private bool privacyUseJobs;
    private int privacyRecordCount = -1;
    private DutyRecord? privacyPendingDuty;
    private int privacyPendingPlayers = -1;

    private long privacyEditVersion = -1;
    private int deferredLabelFrame = -1;

    // The main panel and detached windows share a single slice per frame.
    private bool LabelsReady()
    {
        if (!config.AnonymousMode) return true;
        var frame = ImGui.GetFrameCount();
        if (deferredLabelFrame == frame) return false;
        if (PrepareAnonymousLabels(System.Diagnostics.Stopwatch.GetTimestamp())) return true;
        deferredLabelFrame = frame;
        return false;
    }

    private PlayerAnonymizer GetPlayerAnonymizer()
    {
        // A standalone anonymous export also needs a complete, consistent snapshot.
        PrepareAnonymousLabels(null);
        return playerAnonymizer;
    }

    private bool PrepareAnonymousLabels(long? start)
    {
        if (!config.StorageAvailable) return true;
        var history = config.History;
        if (privacyReplacementVersion != history.ReplacementVersion)
        {
            playerAnonymizer.Use(history.Players);
            privacyHistoryVersion = -1;
            privacyReplacementVersion = history.ReplacementVersion;
        }
        if (privacyUseJobs != config.AnonymousUseJobs || privacyHistoryVersion != history.ChangeVersion || privacyRecordCount != history.Records.Count ||
            !ReferenceEquals(privacyPendingDuty, history.PendingDuty) || privacyPendingPlayers != (history.PendingDuty?.Party.Count ?? 0))
        {
            // Edits and appends can occur between successive requests for a label.
            var edited = history.LastHistoryEdit != privacyEditVersion;
            privacyEditVersion = history.LastHistoryEdit;
            privacyHistoryVersion = -1;
            if (!playerAnonymizer.Refresh(history.Records, history.PendingDuty, edited, config.AnonymousUseJobs, start))
                return false;
            privacyUseJobs = config.AnonymousUseJobs;
            privacyHistoryVersion = history.ChangeVersion;
            privacyRecordCount = history.Records.Count;
            privacyPendingDuty = history.PendingDuty;
            privacyPendingPlayers = history.PendingDuty?.Party.Count ?? 0;
        }
        return true;
    }

    private string DisplayPlayerName(string name, string world, string? job = null)
    {
        if (!config.AnonymousMode)
            return name;
        var identity = PlayerIdentityLinks.Resolve(config, name, world);
        return GetPlayerAnonymizer().Name(identity.Name, identity.World, config.AnonymousUseJobs, job);
    }
    private string DisplayPlayerName(PartyMemberSnapshot player) => DisplayPlayerName(player.Name, player.World, player.Job);
    private string DisplayPlayerWorld(string world) => config.AnonymousMode && config.AnonymousHideWorlds ? "-" : world;
    private string DisplayPlayerIdentity(string name, string world, string? job = null)
    {
        var label = DisplayPlayerName(name, world, job);
        return string.IsNullOrWhiteSpace(world) || config.AnonymousMode && config.AnonymousHideWorlds ? label : $"{label}@{world}";
    }

    private void DrawPrivacySettings()
    {
        var enabled = config.TrackPersonalActivity;
        ImGui.BeginDisabled(Personal?.Busy == true);
        if (ImGui.Checkbox("Track personal activity", ref enabled))
        {
            config.TrackPersonalActivity = enabled;
            config.Save();
        }
        ImGui.EndDisabled();
        ImGui.TextWrapped("Personal tracking runs even when duty recording is paused. Turn it off to stop recording. You can still view your saved stats.");
        ImGui.TextWrapped("Your local activity file and backups include your character name, worlds, zones, jobs, duty and roulette IDs, playtime, AFK time, movement, mounts, minions, meals, teleports and commendations.");
        if (enabled)
        {
            var wards = config.TrackHousingWards;
            if (ImGui.Checkbox("Remember residential wards and subdivisions", ref wards))
            {
                config.TrackHousingWards = wards;
                config.Save();
            }
            ImGui.TextWrapped("Outdoor wards only. No plots, addresses or room numbers. Turning this off hides saved wards and stops recording new ones.");
        }
        ImGui.Separator();
        var anonymous = config.AnonymousMode;
        if (ImGui.Checkbox("Anonymous mode", ref anonymous))
        {
            config.AnonymousMode = anonymous;
            searchChanged = 0;
            playersWithNotesOnly = false;
            dutiesWithNotesOnly = false;
            globalPlayerSearchText = string.Empty;
            globalDutySearchText = string.Empty;
            config.Save();
        }
        ImGui.TextWrapped("Hide character names for screenshots or streaming. Original names stay in your local history and backups. Notes and record editing are hidden while this is on.");
        var style = config.AnonymousUseJobs ? 1 : 0;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 18);
        if (ImGui.Combo("Player labels", ref style, ["Player 1, Player 2...", "Job labels (WHM 1, DRG 2...)"], 2))
        {
            config.AnonymousUseJobs = style == 1;
            config.Save();
        }
        var hideWorlds = config.AnonymousHideWorlds;
        if (ImGui.Checkbox("Hide home worlds beside players", ref hideWorlds))
        {
            config.AnonymousHideWorlds = hideWorlds;
            config.Save();
        }
        ImGui.TextWrapped("World and datacenter statistics still show their group names. Duty details use the job recorded for that run. Player summaries use the most observed job across your history; ties use the most recent.");
    }
}
