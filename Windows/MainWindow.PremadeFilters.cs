using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record PartyChoice(string Key, string Label, string? ShortLabel = null);
    private string? partyFilter;
    private (long Version, int Count, Dictionary<string, string> Aliases, bool Anonymous, bool Jobs, bool Worlds, Activity Activity, string? Detail, bool IncludeNpcRuns)? partyChoiceKey;
    private List<PartyChoice>? partyChoices;

    private IEnumerable<(string Name, string World)> QueuedPlayers(DutyRecord run) =>
        run.Party.Where(p => p.QueuedTogether && !string.IsNullOrWhiteSpace(p.Name) &&
                !string.IsNullOrWhiteSpace(p.World) && (p.Name != run.RecorderName || p.World != run.RecorderWorld))
            .Select(p => PlayerIdentityLinks.Resolve(config, p.Name, p.World)).Distinct();

    private static string PartyMemberKey((string Name, string World) p) => $"{p.Name.Length}:{p.Name}{p.World.Length}:{p.World}";

    private PartyChoice? ExactParty(DutyRecord run)
    {
        if (run.PremadeCount is not > 0) return null;
        var members = QueuedPlayers(run).OrderBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.World, StringComparer.Ordinal).ToArray();
        if (members.Length != run.PremadeCount) return null;
        return new("group:" + string.Concat(members.Select(PartyMemberKey)),
            string.Join(" + ", members.Select(p => DisplayPlayerIdentity(p.Name, p.World))),
            !config.AnonymousMode && members.Select(p => p.Name).Distinct().Count() == members.Length
                ? string.Join(" + ", members.Select(p => p.Name)) : null);
    }

    private bool MatchesPartyChoice(DutyRecord run)
    {
        if (partyFilter == null) return true;
        if (run.PremadeCount is not > 0) return false;
        if (partyFilter.StartsWith("size:", StringComparison.Ordinal)) return partyFilter == $"size:{run.PremadeCount + 1}";
        if (partyFilter.StartsWith("player:", StringComparison.Ordinal))
            return QueuedPlayers(run).Any(p => partyFilter == "player:" + PartyMemberKey(p));
        return ExactParty(run)?.Key == partyFilter;
    }

    private void DrawPremadeFilter()
    {
        var history = config.History;
        var key = (history.ChangeVersion, history.Records.Count, config.PlayerTrackAliases,
            config.AnonymousMode, config.AnonymousUseJobs, config.AnonymousHideWorlds, activity, activityDetail, includeNpcRuns);
        if (partyChoices == null || partyChoiceKey != key)
        {
            var runs = history.Records.Where(r => r.PremadeCount > 0 && MatchesActivity(r)).ToList();
            var sizes = runs.Select(r => r.PremadeCount!.Value + 1).Distinct().Order()
                .Select(n => new PartyChoice($"size:{n}", $"{n} players including you"));
            var players = runs.SelectMany(QueuedPlayers).Distinct()
                .Select(p => new PartyChoice("player:" + PartyMemberKey(p), DisplayPlayerIdentity(p.Name, p.World)));
            var groups = runs.Select(ExactParty).OfType<PartyChoice>().DistinctBy(g => g.Key);
            partyChoices = [..sizes, ..players.OrderBy(p => p.Label), ..groups.OrderBy(g => g.Label)];
            partyChoiceKey = key;
        }

        ImGui.SetNextItemWidth(-1);
        var selected = partyFilter == null ? null : partyChoices.Find(p => p.Key == partyFilter);
        var current = partyFilter == null ? "All premades" : selected == null ? "Unavailable group" :
            (selected.Key[0] switch { 'p' => "With ", 'g' => "Only ", _ => "" }) + selected.Label;
        if (!ImGui.BeginCombo("##PremadeSelection", current)) return;
        try
        {
            if (ImGui.Selectable("All premades", partyFilter == null)) partyFilter = null;
            string? previous = null;
            int id = 0;
            foreach (var choice in partyChoices)
            {
                var section = choice.Key[0] switch { 's' => "Size", 'p' => "Teammate", _ => "Exact group" };
                if (section != previous) ImGui.TextDisabled(section);
                previous = section;
                if (ImGui.Selectable($"{choice.Label}##choice{id++}", partyFilter == choice.Key)) partyFilter = choice.Key;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(choice.Label);
            }
        }
        finally { ImGui.EndCombo(); }
    }
}
