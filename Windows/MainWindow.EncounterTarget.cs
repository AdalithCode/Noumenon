using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private static readonly string[] EncounterRaces =
        ["", "Hyur", "Elezen", "Lalafell", "Miqo'te", "Roegadyn", "Au Ra", "Hrothgar", "Viera"];
    private static readonly string[] EncounterGenders = ["", "Male", "Female"];

    private string EncounterTargetRace => Array.IndexOf(EncounterRaces, config.EncounterTargetRace) >= 0
        ? config.EncounterTargetRace : "Lalafell";
    private string EncounterTargetGender => Array.IndexOf(EncounterGenders, config.EncounterTargetGender) >= 0
        ? config.EncounterTargetGender : string.Empty;
    private string EncounterTargetLabel => string.Join(" ", new[]
        { EncounterTargetGender, EncounterTargetRace.Length == 0 ? "players" : EncounterTargetRace }
        .Where(value => value.Length > 0));

    private readonly record struct EncounterTarget(string Race, string Gender)
    {
        public bool Matches(string race, string gender) =>
            (Race.Length == 0 || race == Race) && (Gender.Length == 0 || gender == Gender);
    }

    private EncounterTarget CurrentTarget => new(EncounterTargetRace, EncounterTargetGender);
    private bool MatchesEncounterTarget(string race, string gender) => CurrentTarget.Matches(race, gender);

    private bool MatchesEncounterTarget(PartyMemberSnapshot player) => MatchesEncounterTarget(player.Race, player.Gender);

    private string EncounterMilestoneLabel(string label) => label switch
    {
        "Longest streak without a Lalafell" => $"Longest streak without {EncounterTargetLabel}",
        "Longest streak with a Lalafell" => $"Longest streak with {EncounterTargetLabel}",
        _ => label.Replace("Lalafell", EncounterTargetLabel, StringComparison.Ordinal)
    };

    private string ColumnLabel(TableColumnOption column) => column.Id == "lalafell"
        ? column.Label.Replace("Lalafell", EncounterTargetLabel, StringComparison.Ordinal)
        : column.Label;

    private void DrawEncounterTargetSettings()
    {
        ImGui.TextWrapped("Choose a race and gender for the count columns, streaks, and droughts. This also changes the count beside Unique players.");
        var raceIndex = Array.IndexOf(EncounterRaces, EncounterTargetRace);
        var genderIndex = Array.IndexOf(EncounterGenders, EncounterTargetGender);
        var columns = ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 24 ? 2 : 1;
        if (ImGui.BeginTable("EncounterTargetChoices", columns, ImGuiTableFlags.SizingStretchSame))
        {
            try
            {
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("Race");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##EncounterTargetRace", ref raceIndex,
                        ["All races", ..EncounterRaces.Skip(1)], EncounterRaces.Length))
                {
                    config.EncounterTargetRace = EncounterRaces[raceIndex];
                    config.Save();
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("Gender");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##EncounterTargetGender", ref genderIndex, ["Either", "Male", "Female"], EncounterGenders.Length))
                {
                    config.EncounterTargetGender = EncounterGenders[genderIndex];
                    config.Save();
                }
            }
            finally { ImGui.EndTable(); }
        }
        ImGui.TextWrapped("Player filters and your choice to include yourself still apply. Unknown race or gender won't match a specific choice.");
    }
}
