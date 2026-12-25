using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private enum Activity { All, Roulettes, HighEnd, Standard, Pvp, Deep, Variant }
    private static readonly string[] ActivityNames =
        ["All Activities", "Roulettes", "High-End Content", "Standard PvE", "PvP", "Deep Dungeons", "V&C Dungeons"];
    private static readonly string[] HighEndTypes =
        ["Extreme Trials", "Unreal Trials", "Savage Raids", "Ultimate Raids", "Chaotic Alliance Raid"];
    private static readonly string[] StandardTypes =
        ["Dungeons", "Trials", "Raids", "Alliance Raids", "Guildhests"];
    private Activity activity;
    private string? activityDetail;
    private bool showActivityHome;
    private (long Version, int Count)? activityIndexKey;
    private readonly int[] activityCounts = new int[ActivityNames.Length];
    private readonly TimeSpan[] activityTime = new TimeSpan[ActivityNames.Length];
    private readonly Dictionary<string, string> rouletteNames = new();

    private static Activity ActivityFor(string type) => type switch
    {
        "PvP" => Activity.Pvp,
        "Deep Dungeons" => Activity.Deep,
        "V&C Dungeon" => Activity.Variant,
        _ when Array.IndexOf(HighEndTypes, type) >= 0 => Activity.HighEnd,
        _ when Array.IndexOf(StandardTypes, type) >= 0 => Activity.Standard,
        _ => Activity.All
    };

    private static bool IsRouletteRun(DutyRecord run) => run.QueueRouletteId is > 0 && run.DutyType != "PvP";

    private bool MatchesActivity(DutyRecord run)
    {
        if (activity == Activity.All) return true;
        if (activity == Activity.Roulettes)
            return IsRouletteRun(run) && (activityDetail == null || activityDetail == run.QueueRouletteId.ToString());
        var type = DutyClassification.DutyType(run);
        if (ActivityFor(type) != activity) return false;
        if (activityDetail == null) return true;
        return activity == Activity.Pvp ? DutyClassification.Mode(run).ToString() == activityDetail : type == activityDetail;
    }

    private void SelectActivity(Activity next, string? detail = null)
    {
        showActivityHome = false;
        if (activity == next && activityDetail == detail) return;
        activity = next;
        activityDetail = detail;
        selectedDutyTypes.Clear();
        selectedPvpModes.Clear();
        globalDutySearchText = string.Empty;
        dutyHistoryFilter = null;
        dutyHistoryFullRunsOnly = false;
        selectedDutyPage = null;
        selectedPeopleRow = null;
    }

    private string QueueSource(byte id)
    {
        if (id == 0) return "Direct registration";
        if (GameData != null && GameData.GetExcelSheet<Lumina.Excel.Sheets.ContentRoulette>().TryGetRow(id, out var row))
        {
            var name = row.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        return $"Queue #{id}";
    }

    private void RefreshActivityIndex()
    {
        var history = config.History;
        var key = (history.ChangeVersion, history.Records.Count);
        if (activityIndexKey == key) return;
        Array.Clear(activityCounts);
        rouletteNames.Clear();
        Array.Clear(activityTime);
        void Count(Activity group, DutyRecord run)
        {
            activityCounts[(int)group]++;
            if (run.TimeInDuty > TimeSpan.Zero) activityTime[(int)group] += run.TimeInDuty;
        }
        foreach (var run in history.Records)
        {
            var group = ActivityFor(DutyClassification.DutyType(run));
            Count(Activity.All, run);
            if (group != Activity.All) Count(group, run);
            if (!IsRouletteRun(run) || run.QueueRouletteId is not byte id) continue;
            Count(Activity.Roulettes, run);
            var code = id.ToString();
            if (!rouletteNames.ContainsKey(code)) rouletteNames.Add(code, QueueSource(id));
        }
        activityIndexKey = key;
    }

    private void DrawActivityBar()
    {
        if (ImGui.Button(showActivityHome ? "Back" : "Home")) showActivityHome = !showActivityHome;
        ImGui.SameLine();
        if (showActivityHome)
        {
            DrawSectionHeading("Your Activities");
            return;
        }
        var selected = (int)activity;
        var hasDetail = activity is Activity.HighEnd or Activity.Standard or Activity.Pvp or Activity.Roulettes;
        var width = ImGui.GetContentRegionAvail().X;
        var inline = width > ImGui.GetFontSize() * 24;
        ImGui.SetNextItemWidth(hasDetail && inline ? width * .44f : -1);
        if (ImGui.Combo("##Activity", ref selected, ActivityNames, ActivityNames.Length))
            SelectActivity((Activity)selected);
        if (activity is not (Activity.HighEnd or Activity.Standard or Activity.Pvp or Activity.Roulettes)) return;
        if (inline) ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (activity == Activity.Roulettes) RefreshActivityIndex();
        var preview = activityDetail == null ? "All " + ActivityNames[(int)activity] : activity switch
        {
            Activity.Roulettes => rouletteNames.GetValueOrDefault(activityDetail, "Unavailable roulette"),
            Activity.Pvp => PvpModeOptions.First(p => p.Mode.ToString() == activityDetail).Label,
            _ => activityDetail
        };
        if (!ImGui.BeginCombo("##ActivityDetail", preview)) return;
        try
        {
            void Option(string? key, string label)
            {
                if (ImGui.Selectable(label + "###choice" + key, activityDetail == key)) SelectActivity(activity, key);
            }
            Option(null, "All " + ActivityNames[(int)activity]);
            if (activity == Activity.Roulettes)
            {
                foreach (var (key, name) in rouletteNames.OrderBy(p => p.Value)) Option(key, name);
                if (rouletteNames.Count == 0) ImGui.TextDisabled("No recorded roulette sources yet.");
            }
            else if (activity == Activity.Pvp)
                foreach (var (mode, label) in PvpModeOptions) Option(mode.ToString(), label);
            else
                foreach (var type in activity == Activity.HighEnd ? HighEndTypes : StandardTypes) Option(type, type);
        }
        finally { ImGui.EndCombo(); }
    }

    private void DrawActivityHome()
    {
        RefreshActivityIndex();
        if (!ImGui.BeginChild("ActivityHome", Vector2.Zero, false)) { ImGui.EndChild(); return; }
        try
        {
            ImGui.Spacing();
            var em = ImGui.GetFontSize();
            var columns = ImGui.GetContentRegionAvail().X >= 48 * em ? 3 : ImGui.GetContentRegionAvail().X >= 30 * em ? 2 : 1;
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var width = (ImGui.GetContentRegionAvail().X - gap * (columns - 1)) / columns;
            for (var i = 0; i < ActivityNames.Length; i++)
            {
                if (i > 1 && (i - 1) % columns != 0) ImGui.SameLine();
                var size = new Vector2(i == 0 ? ImGui.GetContentRegionAvail().X : width, em * (columns == 1 ? 4f : 5.2f));
                if (ImGui.InvisibleButton("Activity" + i, size)) SelectActivity((Activity)i);
                var min = ImGui.GetItemRectMin();
                var max = ImGui.GetItemRectMax();
                var draw = ImGui.GetWindowDrawList();
                var active = i == (int)activity;
                var accent = ImGui.ColorConvertFloat4ToU32(WindowAppearance.Accent);
                draw.AddRectFilled(min, max, ImGui.GetColorU32(ImGui.IsItemHovered() ? ImGuiCol.ButtonHovered : ImGuiCol.FrameBg), 5);
                draw.AddRect(min, max, active ? accent : ImGui.GetColorU32(ImGuiCol.Border), 5);
                draw.AddText(min + new Vector2(em, em), ImGui.GetColorU32(ImGuiCol.Text), ActivityNames[i]);
                var count = activityCounts[i];
                var runs = $"{count:N0} {(count == 1 ? "run" : "runs")}";
                var full = activityTime[i] == TimeSpan.Zero ? runs : $"{runs}  ·  {FormatDuration(activityTime[i])}";
                var fits = ImGui.CalcTextSize(full).X <= size.X - em * 2;
                draw.AddText(min + new Vector2(em, 2.5f * em), accent, fits ? full : runs);
                if (!fits && ImGui.IsItemHovered()) ImGui.SetTooltip(full);
            }
            ImGui.Spacing();
            ImGui.TextWrapped("Counts include all saved runs. A roulette also counts toward the duty you got.");
            if (activityCounts[(int)Activity.Roulettes] == 0)
                ImGui.TextWrapped("Roulettes appear here once you record a run with a known roulette source.");
        }
        finally { ImGui.EndChild(); }
    }
}
