using Dalamud.Bindings.ImGui;
using Noumenon.PvP;

namespace Noumenon;

public sealed record SavedFilter(
    string Name, string Activity, string? Detail, bool IncludeNpcRuns,
    int TimeRange, DateTime Start, DateTime End, string DutySearch, string PlayerSearch,
    string[] Types, PvpMode[] Modes, string[] OwnJobs, string[] Jobs, string[] Worlds,
    string[] Races, string[] Genders, string[] Statuses, string Queue, string? Party,
    bool Favorites, bool DutyNotes, bool PlayerNotes, int Minimum, int? ExcludeAt,
    string? TeammateOverride);

public partial class MainWindow
{
    private SavedFilter CaptureFilters(string name) => new(
        name, activity.ToString(), activityDetail, includeNpcRuns,
        selectedTimeRange, customStartDate.Date, customEndDate.Date, globalDutySearchText, globalPlayerSearchText,
        [.. selectedDutyTypes], [.. selectedPvpModes], [.. selectedOwnJobs], [.. selectedPlayerJobs],
        [.. selectedPlayerWorlds], [.. selectedPlayerRaces], [.. selectedPlayerGenders], [.. selectedPlayerStatuses],
        queueFilter, partyFilter, favoritesOnly, dutiesWithNotesOnly, playersWithNotesOnly,
        minimumEncounters, excludeFrequentPlayers ? excludeAt : null,
        teammateFilter == DefaultTeammates ? null : teammateFilter);

    private void LoadFilters(SavedFilter saved)
    {
        if (!Enum.TryParse<Activity>(saved.Activity, out var scope) || !Enum.IsDefined(scope)) return;
        var detail = saved.Detail != null && ValidDetail(scope, saved.Detail) ? saved.Detail : null;
        SelectActivity(scope, detail);
        ClearFilters();
        includeNpcRuns = scope == Activity.Standard && saved.IncludeNpcRuns;
        selectedTimeRange = Math.Clamp(saved.TimeRange, 0, TimeRanges.Length - 1);
        customStartDate = saved.Start;
        customEndDate = saved.End;
        globalDutySearchText = saved.DutySearch ?? "";
        searchChanged = 0;
        globalPlayerSearchText = saved.PlayerSearch ?? "";
        selectedDutyTypes.UnionWith(saved.Types ?? []);
        selectedPvpModes.UnionWith(saved.Modes ?? []);
        selectedOwnJobs.UnionWith(saved.OwnJobs ?? []);
        selectedPlayerJobs.UnionWith(saved.Jobs ?? []);
        selectedPlayerWorlds.UnionWith(saved.Worlds ?? []);
        selectedPlayerRaces.UnionWith(saved.Races ?? []);
        selectedPlayerGenders.UnionWith(saved.Genders ?? []);
        selectedPlayerStatuses.UnionWith(saved.Statuses ?? []);
        queueFilter = saved.Queue ?? AllQueues;
        partyFilter = saved.Party;
        favoritesOnly = saved.Favorites;
        dutiesWithNotesOnly = saved.DutyNotes;
        playersWithNotesOnly = saved.PlayerNotes;
        minimumEncounters = Math.Clamp(saved.Minimum, 1, 100);
        if (saved.ExcludeAt is int threshold)
        {
            excludeFrequentPlayers = true;
            excludeAt = Math.Clamp(threshold, 2, 500);
        }
        teammateFilter = saved.TeammateOverride ?? DefaultTeammates;
    }

    private SavedFilter? editingFilter;
    private string filterName = "";
    private string? confirmFilterAction;

    private void DrawSavedFilters()
    {
        if (config.AnonymousMode)
        {
            ImGui.TextDisabled("Saved filters hidden in anonymous mode");
            return;
        }

        var filters = config.SavedFilters ??= [];
        var open = false;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##SavedFilters", "Saved filters"))
        {
            try
            {
                if (ImGui.Selectable("Save current filters..."))
                {
                    editingFilter = null;
                    open = true;
                }
                if (filters.Count > 0) ImGui.Separator();
                for (var i = 0; i < filters.Count; i++)
                {
                    var item = filters[i];
                    ImGui.PushID(i);
                    if (ImGui.SmallButton("Edit"))
                    {
                        editingFilter = item;
                        open = true;
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.SameLine();
                    if (ImGui.Selectable(item.Name)) LoadFilters(item);
                    ImGui.PopID();
                }
            }
            finally { ImGui.EndCombo(); }
        }
        if (open)
        {
            filterName = editingFilter?.Name ?? "";
            confirmFilterAction = null;
            ImGui.OpenPopup("FilterEditor");
        }
        if (!ImGui.BeginPopup("FilterEditor")) return;
        try
        {
            var index = editingFilter == null ? -1 : filters.IndexOf(editingFilter);
            if (confirmFilterAction != null && index >= 0)
            {
                ImGui.TextUnformatted($"{confirmFilterAction} {editingFilter!.Name}?");
                if (ImGui.Button(confirmFilterAction))
                {
                    if (confirmFilterAction == "Delete") filters.RemoveAt(index);
                    else filters[index] = CaptureFilters(editingFilter.Name);
                    config.Save();
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) confirmFilterAction = null;
                return;
            }

            ImGui.TextUnformatted(index < 0 ? "Save current filters" : "Edit saved filter");
            ImGui.SetNextItemWidth(18 * ImGui.GetFontSize());
            ImGui.InputTextWithHint("##FilterName", "Filter name", ref filterName, 48);
            var name = filterName.Trim();
            var duplicate = filters.Any(item => item != editingFilter &&
                string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (duplicate) ImGui.TextDisabled("That name is already in use.");
            ImGui.BeginDisabled(duplicate || name.Length == 0 || name.Contains("##") || name == editingFilter?.Name);
            if (ImGui.Button(index < 0 ? "Save" : "Rename"))
            {
                if (index < 0) filters.Add(CaptureFilters(name));
                else filters[index] = filters[index] with { Name = name };
                config.Save();
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            if (index < 0)
            {
                ImGui.TextDisabled("Saved locally, including player searches.");
                return;
            }
            ImGui.SameLine();
            if (ImGui.Button("Overwrite")) confirmFilterAction = "Overwrite";
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Replace this preset with your current activity and filters.");
            ImGui.SameLine();
            if (ImGui.Button("Delete")) confirmFilterAction = "Delete";
        }
        finally { ImGui.EndPopup(); }
    }
}
