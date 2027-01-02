using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Noumenon.DutyTracking;
using Noumenon.Storage;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private (string Name, string World)? notePlayer;
    private string playerNoteDraft = string.Empty;
    private Dictionary<string, string>? playerNoteAliases;
    private long playerNoteReplacementVersion;
    private long playerNotesHistoryVersion = -1;
    private int playerNotesCount = -1;
    private Dictionary<string, string>? playerNotesAliases;
    private Dictionary<(string Name, string World), string> playerNotesByIdentity = new();

    private string GetPlayerNote(string name, string world)
    {
        if (config.AnonymousMode || config.History.PlayerNotes.Count == 0) return string.Empty;
        var history = config.History;
        if (playerNotesHistoryVersion != history.ChangeVersion || playerNotesCount != history.PlayerNotes.Count ||
            !ReferenceEquals(playerNotesAliases, config.PlayerTrackAliases))
        {
            playerNotesByIdentity = history.PlayerNotes
                .GroupBy(note => PlayerIdentityLinks.Resolve(config, note.Name, note.World))
                .ToDictionary(group => group.Key, group => string.Join("\n\n", group.Select(note => note.Text).Distinct()));
            playerNotesHistoryVersion = history.ChangeVersion;
            playerNotesCount = history.PlayerNotes.Count;
            playerNotesAliases = config.PlayerTrackAliases;
        }
        var identity = PlayerIdentityLinks.Resolve(config, name, world);
        return playerNotesByIdentity.GetValueOrDefault(identity, string.Empty);
    }

    private static void DrawPlayerNoteIcon(string note)
    {
        if (string.IsNullOrWhiteSpace(note)) return;
        ImGui.PushFont(UiBuilder.IconFont);
        try { ImGui.TextUnformatted(FontAwesomeIcon.StickyNote.ToIconString()); }
        finally { ImGui.PopFont(); }
        if (ImGui.IsItemHovered())
        {
            ImGui.BeginTooltip();
            try
            {
                ImGui.PushTextWrapPos(ImGui.GetFontSize() * 28);
                try { ImGui.TextUnformatted(note); }
                finally { ImGui.PopTextWrapPos(); }
            }
            finally { ImGui.EndTooltip(); }
        }
        ImGui.SameLine(0, ImGui.GetStyle().ItemInnerSpacing.X);
    }

    private void DrawPlayerNotePreview(PeopleTableRow player)
    {
        var note = GetPlayerNote(player.Name, player.World);
        if (string.IsNullOrWhiteSpace(note)) return;
        DrawSectionHeading("Note");
        ImGui.SameLine();
        if (ImGui.SmallButton("Edit note")) OpenPlayerNote(player.Name, player.World);
        var height = Math.Min(ImGui.CalcTextSize(note, false, Math.Max(1, ImGui.GetContentRegionAvail().X)).Y,
            ImGui.GetTextLineHeightWithSpacing() * 4);
        try
        {
            if (ImGui.BeginChild("PlayerNotePreview", new Vector2(0, Math.Max(ImGui.GetTextLineHeight(), height)), false))
                ImGui.TextWrapped(note);
        }
        finally { ImGui.EndChild(); }
        ImGui.Spacing();
    }

    private void SetPlayerNote(string name, string world, string text)
    {
        if (config.AnonymousMode) return;
        var identity = PlayerIdentityLinks.Resolve(config, name, world);
        config.History.PlayerNotes.RemoveAll(note =>
            PlayerIdentityLinks.Resolve(config, note.Name, note.World) == identity);
        if (!string.IsNullOrWhiteSpace(text))
            config.History.PlayerNotes.Add(new PlayerNote(identity.Name, identity.World, text));
        config.History.SaveChange();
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
