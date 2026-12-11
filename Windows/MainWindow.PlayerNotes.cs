using Dalamud.Bindings.ImGui;
using MentorRouletteTracker.DutyTracking;
using MentorRouletteTracker.Storage;
using System.Numerics;

namespace MentorRouletteTracker;

public partial class MainWindow
{
    private (string Name, string World)? notePlayer;
    private string playerNoteDraft = string.Empty;
    private Dictionary<string, string>? playerNoteAliases;
    private long playerNoteReplacementVersion;

    private string GetPlayerNote(string name, string world)
    {
        if (config.AnonymousMode) return string.Empty;
        var identity = PlayerIdentityLinks.Resolve(config, name, world);
        return string.Join("\n\n", config.History.PlayerNotes
            .Where(note => PlayerIdentityLinks.Resolve(config, note.Name, note.World) == identity)
            .Select(note => note.Text).Distinct());
    }

    private void SetPlayerNote(string name, string world, string text)
    {
        if (config.AnonymousMode) return;
        var identity = PlayerIdentityLinks.Resolve(config, name, world);
        config.History.PlayerNotes.RemoveAll(note =>
            PlayerIdentityLinks.Resolve(config, note.Name, note.World) == identity);
        if (!string.IsNullOrWhiteSpace(text))
            config.History.PlayerNotes.Add(new PlayerNote(identity.Name, identity.World, text));
        config.History.Save();
    }

    private void OpenPlayerNote(string name, string world)
    {
        if (config.AnonymousMode) return;
        notePlayer = PlayerIdentityLinks.Resolve(config, name, world);
        playerNoteDraft = GetPlayerNote(name, world);
        playerNoteAliases = config.PlayerTrackAliases;
        playerNoteReplacementVersion = config.History.ReplacementVersion;
    }

    private void ClosePlayerNote()
    {
        notePlayer = null;
        playerNoteDraft = string.Empty;
        playerNoteAliases = null;
    }

    private void DrawPlayerNoteWindow()
    {
        if (notePlayer == null) return;
        if (config.AnonymousMode || playerNoteReplacementVersion != config.History.ReplacementVersion)
        {
            ClosePlayerNote();
            return;
        }
        var player = notePlayer.Value;
        var isOpen = true;
        ImGui.SetNextWindowSize(new Vector2(450, 300), ImGuiCond.FirstUseEver);
        try
        {
            if (ImGui.Begin($"Player Note — {player.Name}@{player.World}###PlayerNote", ref isOpen))
            {
                ImGui.InputTextMultiline("##PlayerNoteText", ref playerNoteDraft,
                    Math.Max(65536, System.Text.Encoding.UTF8.GetByteCount(playerNoteDraft) + 1),
                    new Vector2(-1, Math.Max(60, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing() * 2)));
                var linksChanged = !ReferenceEquals(playerNoteAliases, config.PlayerTrackAliases);
                if (linksChanged) ImGui.TextWrapped("Player name links changed. Close and reopen this note before saving.");
                ImGui.BeginDisabled(linksChanged);
                try
                {
                    if (ImGui.Button("Save"))
                    {
                        SetPlayerNote(player.Name, player.World, playerNoteDraft);
                        isOpen = false;
                    }
                }
                finally { ImGui.EndDisabled(); }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) isOpen = false;
            }
        }
        finally { ImGui.End(); }
        if (!isOpen) ClosePlayerNote();
    }
}
