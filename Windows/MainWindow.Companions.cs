using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Noumenon.DutyTracking;
using Noumenon.Storage;

namespace Noumenon;

public partial class MainWindow
{
    private static readonly string[] PetSort = ["Time", "Summons", "Last used", "Distance", "Flight time"];
    private bool pastSessions = true;
    private int companionKind, companionSort;
    private static readonly string[] CompanionKinds = ["Mounts", "Minions"];
    private (ActivityClock Clock, long Time, int Kind, int Sort, bool History)? companionKey;
    private sealed record CompanionRow(string Name, string Time, string Summons, string LastUsed, string Distance, string Flight);
    private CompanionRow[] companionRows = [];

    private readonly Dictionary<(uint, bool), string> companionNames = [];

    private string CompanionName(uint id, bool mount)
    {
        if (companionNames.TryGetValue((id, mount), out var cached)) return cached;
        if (GameData != null)
        {
            if (mount && GameData.GetExcelSheet<Mount>().TryGetRow(id, out var ride))
                return companionNames[(id, mount)] = ride.Singular.ExtractText();
            if (!mount && GameData.GetExcelSheet<Companion>().TryGetRow(id, out var pet))
                return companionNames[(id, mount)] = pet.Singular.ExtractText();
        }
        return $"#{id}";
    }

    private CompanionRow[] CompanionRows(Dictionary<uint, CompanionUsage>? previous,
        Dictionary<uint, CompanionUsage>? current, bool mount)
    {
        var all = previous == null ? new Dictionary<uint, CompanionUsage>() : new(previous);
        if (current != null)
            foreach (var (id, entry) in current)
            {
                var sum = all.GetValueOrDefault(id);
                sum.Milliseconds += entry.Milliseconds;
                sum.Summons += entry.Summons;
                sum.Distance += entry.Distance;
                sum.FlyingMs += entry.FlyingMs;
                sum.LastSeenUtc = Math.Max(sum.LastSeenUtc, entry.LastSeenUtc);
                all[id] = sum;
            }

        var today = DateTime.Today;
        return all.OrderByDescending(pair => companionSort switch
        {
            1 => pair.Value.Summons,
            2 => pair.Value.LastSeenUtc,
            3 => pair.Value.Distance,
            4 => pair.Value.FlyingMs,
            _ => (double)pair.Value.Milliseconds
        }).ThenBy(pair => pair.Key).Select(pair =>
        {
            var use = pair.Value;
            var days = (today - new DateTime(use.LastSeenUtc, DateTimeKind.Utc).ToLocalTime().Date).Days;
            return new CompanionRow(CompanionName(pair.Key, mount),
                FormatMilestoneDuration(TimeSpan.FromMilliseconds(use.Milliseconds)), use.Summons.ToString("N0"),
                days <= 0 ? "Today" : days == 1 ? "Yesterday" : $"{days} days ago", $"{use.Distance:N0}y",
                FormatMilestoneDuration(TimeSpan.FromMilliseconds(use.FlyingMs)));
        }).ToArray();
    }

    private void DrawCompanions(ActivityClock clock)
    {
        if (!ImGui.TreeNode("Mounts & Minions")) return;
        try
        {
            var em = ImGui.GetFontSize();
            ImGui.SetNextItemWidth(9 * em);
            if (ImGui.Combo("##CompanionKind", ref companionKind, CompanionKinds, CompanionKinds.Length))
                companionSort = 0;
            var mount = companionKind == 0;
            if (ImGui.GetContentRegionAvail().X > 25 * em) ImGui.SameLine();
            ImGui.SetNextItemWidth(9 * em);
            ImGui.Combo("Sort by", ref companionSort, PetSort, mount ? 5 : 3);
            ImGui.Checkbox("Include previous sessions", ref pastSessions);
            CompanionHistory? history = null;
            if (pastSessions)
            {
                var task = clock.CompanionTotals();
                if (!task.IsCompleted) { ImGui.TextDisabled("Loading previous sessions..."); return; }
                if (!task.IsCompletedSuccessfully)
                {
                    ImGui.TextWrapped("Couldn't load earlier sessions.");
                    if (ImGui.SmallButton("Retry")) clock.RetryHistory();
                    return;
                }
                history = task.Result;
            }
            var key = (clock, clock.Total.Play, companionKind, companionSort, pastSessions);
            if (companionKey != key)
            {
                companionRows = CompanionRows(mount ? history?.Mounts : history?.Minions,
                    mount ? clock.Total.MountUsage : clock.Total.MinionUsage, mount);
                companionKey = key;
            }
            ImGui.TextWrapped($"{companionRows.Length:N0} unique {CompanionKinds[companionKind].ToLowerInvariant()} on this character. Summons are estimated.");
            if (companionRows.Length == 0) return;
            if (!ImGui.BeginTable("Companions" + companionKind, mount ? 6 : 4,
                ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable,
                new System.Numerics.Vector2(0, Math.Min(11, companionRows.Length + 1) * ImGui.GetFrameHeight() + 20))) return;
            try
            {
                ImGui.TableSetupColumn(mount ? "Mount" : "Minion", ImGuiTableColumnFlags.WidthFixed, em * 13);
                ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, em * 8);
                ImGui.TableSetupColumn("Summons", ImGuiTableColumnFlags.WidthFixed, em * 5);
                ImGui.TableSetupColumn("Last used", ImGuiTableColumnFlags.WidthFixed, em * 7);
                if (mount)
                {
                    ImGui.TableSetupColumn("Distance", ImGuiTableColumnFlags.WidthFixed, em * 7);
                    ImGui.TableSetupColumn("Flight time", ImGuiTableColumnFlags.WidthFixed, em * 8);
                }
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableHeadersRow();
                var clipper = ImGui.ImGuiListClipper();
                try
                {
                    clipper.Begin(companionRows.Length);
                    while (clipper.Step())
                        for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                            DrawRow(companionRows[i]);
                }
                finally { clipper.Destroy(); }

                void DrawRow(CompanionRow row)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Name);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Name);
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Time);
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Summons);
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(row.LastUsed);
                    if (!mount) return;
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Distance);
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(row.Flight);
                }
            }
            finally { ImGui.EndTable(); }
        }
        finally { ImGui.TreePop(); }
    }
}
