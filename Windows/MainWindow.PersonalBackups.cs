using Dalamud.Bindings.ImGui;

namespace Noumenon;

public partial class MainWindow
{
    private string[] activityCopies = [];
    private string? selectedActivityCopy;

    private void DrawPersonalBackups()
    {
        if (config.AnonymousMode || Personal is not { } activity) return;
        DrawSettingsGroupHeading("Personal Activity Backups");
        ImGui.TextWrapped("Keeps three weekly copies for all characters. These include real names. Duty history is separate.");
        if (activity.WeeklyFailed) ImGui.TextWrapped("Weekly backup failed. Check available disk space and folder permissions.");
        if (activity.Busy)
        {
            ImGui.TextUnformatted("Working on personal activity…");
            return;
        }
        if (activity.BackupMessage is { } message) ImGui.TextWrapped(message);
        if (config.TrackPersonalActivity || !tracker.CanRestoreHistory || !config.StorageAvailable)
        {
            ImGui.TextWrapped("Leave your duty and turn off personal tracking in Privacy to back up or restore.");
            return;
        }
        if (ImGui.Button("Back up personal activity")) activity.StartBackup();
        if (ImGui.Button("Restore personal activity"))
        {
            activityCopies = activity.AvailableBackups();
            selectedActivityCopy = null;
            ImGui.OpenPopup("Restore personal activity?");
        }
        if (!ImGui.BeginPopupModal("Restore personal activity?", ImGuiWindowFlags.AlwaysAutoResize)) return;
        try
        {
            if (activityCopies.Length == 0) ImGui.TextUnformatted("No backups found in activity-backups.");
            else
            {
                ImGui.TextUnformatted("Replaces activity for all characters. Saves a safety copy first.");
                ImGui.TextUnformatted("Unload Noumenon on any other game clients first. Dates are UTC.");
                ImGui.SetNextItemWidth(ImGui.GetFontSize() * 30);
                if (ImGui.BeginCombo("##activityCopy", selectedActivityCopy ?? "Choose a backup"))
                {
                    foreach (var copy in activityCopies)
                        if (ImGui.Selectable(copy, copy == selectedActivityCopy)) selectedActivityCopy = copy;
                    ImGui.EndCombo();
                }
                if (selectedActivityCopy != null && ImGui.Button("Replace personal activity"))
                {
                    activity.StartBackup(selectedActivityCopy);
                    ImGui.CloseCurrentPopup();
                }
            }
            if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
        }
        finally { ImGui.EndPopup(); }
    }
}
