using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace MentorRouletteTracker.DutyTracking;

internal sealed class PlayerTrackLinkImport
{
    private readonly Configuration config;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<((string Name, uint WorldId) CurrentAlias,
        (string Name, uint WorldId)[] PrevAliases)[]> getAliases;

    internal PlayerTrackLinkImport(IDalamudPluginInterface pluginInterface, IDataManager dataManager,
        Configuration config, IPluginLog log)
    {
        this.config = config;
        this.dataManager = dataManager;
        this.log = log;
        getAliases = pluginInterface.GetIpcSubscriber<((string, uint), (string, uint)[])[]>(
            "PlayerTrack.GetAllPlayerNameWorldHistories");
    }

    internal bool Available => getAliases.HasFunction;

    internal string Import()
    {
        if (!Available)
            return "Enable PlayerTrack to import its known name and home world changes.";
        if (!config.StorageAvailable)
            return "Duty history must be available before importing player links.";

        try
        {
            var worlds = dataManager.GetExcelSheet<World>();
            var knownPlayers = config.History.Records.SelectMany(record => record.Party)
                .Select(player => Key(player.Name, player.World)).ToHashSet(StringComparer.Ordinal);
            var candidates = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var entry in getAliases.InvokeFunc())
            {
                if (string.IsNullOrWhiteSpace(entry.CurrentAlias.Name) ||
                    entry.CurrentAlias.WorldId == 0 ||
                    !worlds.TryGetRow(entry.CurrentAlias.WorldId, out var currentWorld))
                    continue;
                var current = Key(entry.CurrentAlias.Name, currentWorld.Name.ExtractText());
                foreach (var previous in entry.PrevAliases)
                {
                    if (string.IsNullOrWhiteSpace(previous.Name) || previous.WorldId == 0 ||
                        !worlds.TryGetRow(previous.WorldId, out var previousWorld))
                        continue;
                    var old = Key(previous.Name, previousWorld.Name.ExtractText());
                    if (old == current)
                        continue;
                    if (!candidates.TryGetValue(old, out var targets))
                        candidates[old] = targets = new(StringComparer.Ordinal);
                    targets.Add(current);
                }
            }

            var imported = candidates.Where(pair => pair.Value.Count == 1 &&
                    (knownPlayers.Contains(pair.Key) || knownPlayers.Contains(pair.Value.Single())))
                .ToDictionary(pair => pair.Key, pair => pair.Value.Single(), StringComparer.Ordinal);
            if (imported.Count == 0)
                return "No matching player links found. Your previous import was kept.";

            // Keep the previous import if saving fails.
            var previousLinks = config.PlayerTrackAliases;
            config.PlayerTrackAliases = imported;
            try { config.Save(); }
            catch
            {
                config.PlayerTrackAliases = previousLinks;
                throw;
            }
            return $"Imported {imported.Count} name and home world links for recorded players.";
        }
        catch (Exception ex)
        {
            log.Error(ex, "Could not import PlayerTrack player links.");
            return "Import failed. Check the Dalamud log for details.";
        }
    }

    internal static string Key(string name, string world) => name + "@" + world;
}
