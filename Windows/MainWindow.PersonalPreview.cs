using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;
using Noumenon.DutyTracking;

namespace Noumenon;

public partial class MainWindow
{
    private ActivityClock? previewClock;
    private long previewTime = -1;
    private string previewSummary = "";
    private string previewDetails = "";

    private void DrawPersonalPreview()
    {
        if (!config.TrackPersonalActivity || config.AnonymousMode || Personal == null) return;
        if (Personal.Failed)
        {
            ImGui.TextWrapped("Personal tracking stopped. Check /xllog and reload Noumenon. Duty recording is separate.");
            return;
        }
        if (Personal.Clock is not { } clock || !ImGui.CollapsingHeader("Personal Statistics")) return;
        var t = clock.Total;
        if (previewClock != clock || previewTime != t.Play + t.Loading)
        {
            if (previewClock != clock) personalQuery = null;
            previewClock = clock;
            previewTime = t.Play + t.Loading;
            var zone = clock.TopTerritory != 0 && GameData != null &&
                GameData.GetExcelSheet<TerritoryType>().TryGetRow(clock.TopTerritory, out var area)
                    ? area.PlaceName.ValueNullable?.Name.ExtractText() : null;
            var job = clock.TopJob != 0 && GameData != null &&
                GameData.GetExcelSheet<ClassJob>().TryGetRow(clock.TopJob, out var role)
                    ? role.Abbreviation.ExtractText() : null;
            static string Time(long ms) => FormatMilestoneDuration(TimeSpan.FromMilliseconds(ms));
            previewSummary = $"This session  ·  {Time(t.Play)} played  ·  {Time(t.Play - t.Away)} active  ·  {Time(t.Away)} AFK\n" +
                $"Most time spent  ·  {zone ?? "—"}  ·  {job ?? "—"}";
            var idle = Personal.InactiveMs is long ms ? $"No input for {Time(ms)}" : "Using game AFK status only";
            previewDetails = $"{idle}  ·  AFK after 5 minutes or when marked AFK in game\n" +
                $"In duties {Time(t.InDuty)}  ·  Outside duties {Time(t.Play - t.InDuty)}  ·  Visiting other worlds {Time(t.Visiting)}  ·  Job changes {t.JobChanges}\n" +
                $"Inside housing {Time(t.HousingInterior)}\n" +
                $"In combat {Time(t.Combat)}  ·  Crafting {Time(t.Craft)}  ·  Gathering {Time(t.Gather)}  ·  Fishing {Time(t.Fish)}\n" +
                $"Queued {Time(t.Queue)}  ·  Loading {Time(t.Loading)}  ·  Cutscenes {Time(t.Cutscene)}  ·  Retainer bell {Time(t.Bell)}\n" +
                $"While queued  ·  Combat {Time(t.QueueCombat)}  ·  Crafting {Time(t.QueueCraft)}  ·  Gathering {Time(t.QueueGather)}  ·  Fishing {Time(t.QueueFish)}\n" +
                $"Mounted {Time(t.Mounted)}  ·  Flying {Time(t.Flying)}  ·  Outside duty deaths {t.Deaths}\n" +
                $"Experimental  ·  Jumps {t.Jumps}  ·  Mounts {t.Mounts}  ·  Sprints {t.Sprints}  ·  Commendations {clock.Commendations}\n" +
                $"Estimated  ·  Teleports {t.Teleports}  ·  Returns {t.Returns}  ·  Meals {t.Meals}\n" +
                $"Approx. distance  ·  On foot {t.OnFootDistance:N0}y  ·  Mounted {t.MountedDistance:N0}y (flying {t.FlightDistance:N0}y)";
        }
        ImGui.TextWrapped(previewSummary);
        if (ImGui.TreeNode("Session details"))
        {
            try
            {
                ImGui.TextWrapped(previewDetails);
                if (config.TrackHousingWards && clock.CurrentPlace is { Ward: > 0 } place)
                    ImGui.TextUnformatted($"Current ward {place.Ward}  ·  {(place.Division == 2 ? "Subdivision" : "Main division")}");
                if (Personal.Samples > 0)
                    ImGui.TextWrapped($"Sampling since load ({Personal.Samples:N0})  ·  {Personal.TotalMs / Personal.Samples:F4} ms avg  ·  {Personal.PeakMs:F3} ms peak  ·  {Personal.Allocated / Personal.Samples:N0} bytes/sample");
            }
            finally { ImGui.TreePop(); }
        }
        DrawPersonalHistory(clock);
        DrawCompanions(clock);
        ImGui.Spacing();
    }
}
