using Dalamud.Bindings.ImGui;
using MentorRouletteTracker.DutyTracking;
using System.Numerics;

namespace MentorRouletteTracker;

public partial class MainWindow
{
    private bool showPreviousParty;
    private bool focusPreviousParty;
    private IReadOnlyList<PreviousPartyPlayer> previousParty = Array.Empty<PreviousPartyPlayer>();

    internal void OpenPreviousParty(IReadOnlyList<PreviousPartyPlayer> players)
    {
        previousParty = players;
        showPreviousParty = true;
        focusPreviousParty = true;
    }

    private void DrawPreviousPartyWindow()
    {
        if (!showPreviousParty) return;
        ImGui.SetNextWindowSize(new Vector2(420, 300), ImGuiCond.FirstUseEver);
        if (focusPreviousParty)
        {
            ImGui.SetNextWindowCollapsed(false);
            ImGui.SetNextWindowFocus();
            focusPreviousParty = false;
        }
        try
        {
            if (!ImGui.Begin("Familiar Players###NoumenonPreviousParty", ref showPreviousParty))
                return;
            foreach (var player in previousParty)
            {
                ImGui.PushID(player.Name + "@" + player.World);
                try
                {
                    var identity = DisplayPlayerIdentity(player.Name, player.World);
                    var duties = player.Duties == 1 ? "duty" : "duties";
                    if (ImGui.Selectable($"{identity} — {player.Duties} previous {duties}"))
                        OpenPlayerHistory(player.Name, player.World);
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.End(); }
    }
}