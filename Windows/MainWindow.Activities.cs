using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private enum Activity { All, Roulettes, HighEnd, Standard, Npc, Pvp, Deep, Variant, Personal }
    private static readonly string[] ActivityNames =
        ["All Activities", "Roulettes", "High-End Content", "Standard PvE", "Trust & Duty Support", "PvP", "Deep Dungeons", "V&C Dungeons", "Personal Statistics"];
    private static readonly string[] HighEndTypes =
        ["Extreme Trials", "Unreal Trials", "Savage Raids", "Ultimate Raids", "Chaotic Alliance Raid", "Criterion Savage"];
    private static readonly string[] StandardTypes =
        ["Dungeons", "Trials", "Raids", "Alliance Raids", "Guildhests"];
    private bool includeNpcRuns;
    private bool PvpOnly => activity == Activity.Pvp;
    private bool PveOnly => activity is not (Activity.All or Activity.Pvp);
    private Activity activity;
    private string? activityDetail;
    private bool showActivityHome;
    private (long Version, int Count)? activityIndexKey;
    private readonly int[] activityCounts = new int[ActivityNames.Length];
    private readonly TimeSpan[] activityTime = new TimeSpan[ActivityNames.Length];
    private readonly DateTime[] lastPlayed = new DateTime[ActivityNames.Length];
    private static readonly Activity[] HomeActivities = Enum.GetValues<Activity>();
    private readonly Dictionary<string, string> rouletteNames = new();

    private static string ActivityDutyType(DutyRecord run)
    {
        var type = DutyClassification.DutyType(run);
        // Older Criterion runs were saved as Savage Raids.
        if ((type == "V&C Dungeon" || run.DutyName.StartsWith("Another ", StringComparison.OrdinalIgnoreCase)) &&
            run.DutyName.EndsWith("(Savage)", StringComparison.OrdinalIgnoreCase))
            return "Criterion Savage";
        return type;
    }

    private static Activity ActivityFor(string type) => type switch
    {
        "PvP" => Activity.Pvp,
        "Deep Dungeons" => Activity.Deep,
        "V&C Dungeon" => Activity.Variant,
        _ when Array.IndexOf(HighEndTypes, type) >= 0 => Activity.HighEnd,
        _ when Array.IndexOf(StandardTypes, type) >= 0 => Activity.Standard,
        _ => Activity.All
    };

    private static bool IsRouletteRun(DutyRecord run) => run.HasNpcHelpers != true && run.QueueRouletteId is > 0 && run.DutyType != "PvP";

    private bool MatchesActivity(DutyRecord run)
    {
        // Detached player windows still need duty history on the personal dashboard.
        if (activity is Activity.All or Activity.Personal) return true;
        if (activity == Activity.Npc)
            return run.HasNpcHelpers == true && (activityDetail == null || run.IsTrust == (activityDetail == "Trust"));
        if (activity == Activity.Standard && !includeNpcRuns && run.HasNpcHelpers == true) return false;
        if (activity == Activity.Roulettes)
            return IsRouletteRun(run) && (activityDetail == null || activityDetail == run.QueueRouletteId.ToString());
        var type = ActivityDutyType(run);
        if (activity == Activity.Variant && type == "Criterion Savage") return true;
        if (ActivityFor(type) != activity) return false;
        if (activityDetail == null) return true;
        return activity == Activity.Pvp ? DutyClassification.Mode(run).ToString() == activityDetail : type == activityDetail;
    }

    private void RestoreActivity()
    {
        config.FavoriteActivities ??= new();
        config.HiddenActivities ??= new();
        config.HiddenActivities.Remove(nameof(Activity.All));
        config.FavoriteActivities.ExceptWith(config.HiddenActivities);
        if (!Enum.TryParse(config.LastActivity, out Activity saved) || !Enum.IsDefined(saved))
        {
            showActivityHome = true;
            return;
        }

        activity = saved;
        activityDetail = null;
        var detail = config.LastActivityDetail;
        if (detail == null) return;
        if (ValidDetail(saved, detail)) activityDetail = detail;
    }

    private static bool ValidDetail(Activity saved, string detail) => saved switch
    {
        Activity.Roulettes => byte.TryParse(detail, out var id) && id > 0 && id.ToString() == detail,
        Activity.Pvp => PvpModeOptions.Any(option => option.Mode.ToString() == detail),
        Activity.HighEnd => HighEndTypes.Contains(detail),
        Activity.Npc => detail is "Trust" or "Duty Support",
        Activity.Standard => StandardTypes.Contains(detail),
        _ => false
    };

    private string AllDetailLabel => activity switch
    {
        Activity.Npc => "All NPC Runs",
        Activity.Pvp => "All PvP Modes",
        Activity.Roulettes => "All Roulettes",
        _ => "All Duty Types"
    };

    private string DetailLabel() => activityDetail == null ? AllDetailLabel : activity switch
    {
        Activity.Roulettes => rouletteNames.GetValueOrDefault(activityDetail) ?? $"Queue #{activityDetail}",
        Activity.Pvp => PvpModeOptions.First(p => p.Mode.ToString() == activityDetail).Label,
        _ => activityDetail
    };

    private string? titleScope;

    private void UpdateActivityTitle()
    {
        var scope = showIntroduction || !config.StorageAvailable ? "" : showSettings ? "Settings" : showActivityHome ? "Home" :
            activityDetail != null ? DetailLabel() : ActivityNames[(int)activity];
        if (scope == titleScope) return;
        titleScope = scope;
        WindowName = scope.Length == 0 ? "Noumenon###NoumenonMain" : $"Noumenon - {scope}###NoumenonMain";
    }

    private void SelectActivity(Activity next, string? detail = null, bool remember = true)
    {
        showActivityHome = false;
        if (remember && (config.LastActivity != next.ToString() || config.LastActivityDetail != detail))
        {
            config.LastActivity = next.ToString();
            config.LastActivityDetail = detail;
            config.Save();
        }
        if (activity == next && activityDetail == detail) return;
        // A temporary fallback (e.g. no Party Composition in PvP) shouldn't replace the last choice.
        statisticsCategory = config.DashboardCategories.GetValueOrDefault("Statistics") ?? statisticsCategory;
        dutyAnalysisCategory = config.DashboardCategories.GetValueOrDefault("DutyAnalysis") ?? dutyAnalysisCategory;
        summaryCategory = config.DashboardCategories.GetValueOrDefault("Summary") ?? summaryCategory;
        if (activity != next) includeNpcRuns = false;
        activity = next;
        activityDetail = detail;
        partyFilter = null;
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
        Array.Clear(lastPlayed);
        rouletteNames.Clear();
        Array.Clear(activityTime);
        void Count(Activity group, DutyRecord run)
        {
            activityCounts[(int)group]++;
            if (run.Timestamp > lastPlayed[(int)group]) lastPlayed[(int)group] = run.Timestamp;
            if (run.TimeInDuty > TimeSpan.Zero) activityTime[(int)group] += run.TimeInDuty;
        }
        foreach (var run in history.Records)
        {
            var type = ActivityDutyType(run);
            var group = run.HasNpcHelpers == true ? Activity.Npc : ActivityFor(type);
            if (type == "Criterion Savage") Count(Activity.Variant, run);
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
        var style = ImGui.GetStyle();
        var gap = style.ItemSpacing.X;
        var right = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X;
        var wrapDetail = false;
        var settingsX = right - ImGui.CalcTextSize("Settings").X - 2 * style.FramePadding.X;
        if (showActivityHome)
        {
            if (ImGui.Button(config.LastActivity == null ? "View All" : "Back"))
                SelectActivity(activity, activityDetail);
            var editX = settingsX - gap - ImGui.CalcTextSize("Edit Home").X - 2 * style.FramePadding.X;
            if (editX > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + ImGui.CalcTextSize("Your Activities").X + 2 * gap)
            {
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                DrawSectionHeading("Your Activities");
            }
            ImGui.SameLine(editX);
            if (ImGui.Button("Edit Home")) ImGui.OpenPopup("EditHome");
            var anchor = ImGui.GetItemRectMax() + new Vector2(0, style.ItemSpacing.Y);
            ImGui.SetNextWindowPos(anchor, ImGuiCond.Appearing, new Vector2(1, 0));
            DrawHomePreferences();
        }
        else
        {
            if (ImGui.Button("Home")) showActivityHome = true;
            ImGui.SameLine();
            var filterWidth = ImGui.CalcTextSize("Filters (00)").X + 2 * style.FramePadding.X;
            var personal = activity == Activity.Personal;
            var filtersX = personal ? settingsX : settingsX - gap - filterWidth;
            var width = filtersX - gap - ImGui.GetCursorPosX();
            var inline = HasActivityDetail && width > ImGui.GetFontSize() * 24;
            var selected = (int)activity;
            ImGui.SetNextItemWidth(inline ? (width - gap) * .44f : width);
            if (ImGui.Combo("##Activity", ref selected, ActivityNames, ActivityNames.Length))
                SelectActivity((Activity)selected);
            wrapDetail = HasActivityDetail && !inline;
            if (HasActivityDetail && inline)
            {
                ImGui.SameLine();
                ImGui.SetNextItemWidth(filtersX - gap - ImGui.GetCursorPosX());
                DrawActivityDetail();
            }
            if (!personal)
            {
                ImGui.SameLine(filtersX);
                DrawFilterToggle(filterWidth);
            }
        }
        ImGui.SameLine(settingsX);
        if (ImGui.Button("Settings")) OpenSettings();
        if (wrapDetail)
        {
            ImGui.SetNextItemWidth(-1);
            DrawActivityDetail();
        }
    }

    private bool HasActivityDetail => activity is Activity.HighEnd or Activity.Standard or Activity.Pvp or Activity.Roulettes or Activity.Npc;

    private void DrawActivityDetail()
    {
        if (activity == Activity.Roulettes)
        {
            RefreshActivityIndex();
            if (activityDetail != null && !rouletteNames.ContainsKey(activityDetail))
                SelectActivity(Activity.Roulettes);
        }
        if (!ImGui.BeginCombo("##ActivityDetail", DetailLabel())) return;
        try
        {
            void Option(string? key, string label)
            {
                if (ImGui.Selectable(label + "###choice" + key, activityDetail == key)) SelectActivity(activity, key);
            }
            Option(null, AllDetailLabel);
            if (activity == Activity.Roulettes)
            {
                foreach (var (key, name) in rouletteNames.OrderBy(p => p.Value)) Option(key, name);
                if (rouletteNames.Count == 0) ImGui.TextDisabled("No recorded roulette sources yet.");
            }
            else if (activity == Activity.Npc)
            {
                Option("Trust", "Trust");
                Option("Duty Support", "Duty Support");
            }
            else if (activity == Activity.Pvp)
                foreach (var (mode, label) in PvpModeOptions) Option(mode.ToString(), label);
            else
                foreach (var type in activity == Activity.HighEnd ? HighEndTypes : StandardTypes) Option(type, type);
        }
        finally { ImGui.EndCombo(); }
    }

    private void SetHomePreference(Activity group, bool favorite, bool hidden)
    {
        if (group == Activity.All) return;
        var key = group.ToString();
        if (favorite && !hidden) config.FavoriteActivities.Add(key);
        else config.FavoriteActivities.Remove(key);
        if (hidden) config.HiddenActivities.Add(key);
        else config.HiddenActivities.Remove(key);
        config.Save();
    }

    private void DrawHomePreferences()
    {
        if (!ImGui.BeginPopup("EditHome")) return;
        try
        {
            DrawHomeCardOptions();
            if (ImGui.Button("Done")) ImGui.CloseCurrentPopup();
        }
        finally { ImGui.EndPopup(); }
    }

    private void DrawHomeCardOptions()
    {
        ImGui.TextDisabled("Favorites come first.");
        ImGui.TextDisabled("Hidden cards stay in the menu.");
        if (!ImGui.BeginTable("Preferences", 3, ImGuiTableFlags.SizingFixedFit)) return;
        try
        {
            ImGui.TableSetupColumn("Activity");
            ImGui.TableSetupColumn("Favorite");
            ImGui.TableSetupColumn("Hide");
            ImGui.TableHeadersRow();
            foreach (var group in HomeActivities)
            {
                if (group == Activity.All) continue;
                var key = group.ToString();
                var favorite = config.FavoriteActivities.Contains(key);
                var hidden = config.HiddenActivities.Contains(key);
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(ActivityNames[(int)group]);
                ImGui.TableNextColumn();
                if (ImGui.Checkbox("##Favorite" + key, ref favorite))
                    SetHomePreference(group, favorite, false);
                ImGui.TableNextColumn();
                if (ImGui.Checkbox("##Hidden" + key, ref hidden))
                    SetHomePreference(group, false, hidden);
            }
        }
        finally { ImGui.EndTable(); }
    }

    private void DrawActivityHome()
    {
        RefreshActivityIndex();
        if (!ImGui.BeginChild("ActivityHome", Vector2.Zero, false)) { ImGui.EndChild(); return; }
        try
        {
            ImGui.Spacing();
            var em = ImGui.GetFontSize();
            var available = Math.Max(1, ImGui.GetContentRegionAvail().X);
            var columns = Math.Clamp((int)(available / (16 * em)), 1, 3);
            var gap = ImGui.GetStyle().ItemSpacing.X;
            var width = MathF.Floor((available - gap * (columns - 1)) / columns);
            DrawActivityCard(Activity.All, available, false);
            var index = 0;
            for (var pass = 0; pass < 2; pass++)
            {
                foreach (var group in HomeActivities)
                {
                    if (group == Activity.All || config.HiddenActivities.Contains(group.ToString())) continue;
                    var favorite = config.FavoriteActivities.Contains(group.ToString());
                    if (favorite != (pass == 0)) continue;
                    if (index++ % columns != 0) ImGui.SameLine();
                    DrawActivityCard(group, width, favorite);
                }
            }

            ImGui.Spacing();
            ImGui.PushTextWrapPos();
            try
            {
                if (activityCounts[0] == 0)
                    ImGui.TextDisabled("Your first recorded duty will show up here. Pick any card to explore the tabs or open Settings.");
                else
                {
                    ImGui.TextDisabled("Counts include all saved runs, before filters.");
                    if (!config.HiddenActivities.Contains(nameof(Activity.Roulettes)))
                        ImGui.TextDisabled("Roulettes also count under the duty you got. Older runs without a queue source only show up by duty type.");
                }
            }
            finally { ImGui.PopTextWrapPos(); }
        }
        finally { ImGui.EndChild(); }
    }

    private void DrawActivityCard(Activity group, float width, bool favorite)
    {
        var index = (int)group;
        var title = ActivityNames[index];
        var count = activityCounts[index];
        var em = ImGui.GetFontSize();
        var all = group == Activity.All;
        var size = new Vector2(width, em * (all ? 5.4f : 4.8f));
        if (ImGui.InvisibleButton("Activity" + index, size)) SelectActivity(group);
        var hovered = ImGui.IsItemHovered();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        var accent = ImGui.ColorConvertFloat4ToU32(WindowAppearance.Accent);
        var muted = ImGui.GetColorU32(ImGuiCol.TextDisabled);
        var primary = ImGui.GetColorU32(ImGuiCol.Text);
        var active = group == activity;
        draw.AddRectFilled(min, max, ImGui.GetColorU32(hovered ? ImGuiCol.ButtonHovered : ImGuiCol.FrameBg), 5);
        draw.AddRect(min, max, active || hovered ? accent : ImGui.GetColorU32(ImGuiCol.Border), 5);
        if (active) draw.AddRectFilled(min + new Vector2(0, 5), new Vector2(min.X + 3, max.Y - 5), accent);
        var runs = count == 0 ? "No runs yet" : $"{count:N0} {(count == 1 ? "run" : "runs")}";
        var time = activityTime[index];
        var duration = time.TotalHours >= 1 ? $"{(long)time.TotalHours:N0}h {time.Minutes}m" : FormatDuration(time);
        var full = time <= TimeSpan.Zero ? runs : $"{runs}  ·  {duration}";
        var personal = group == Activity.Personal;
        if (personal)
        {
            runs = config.AnonymousMode ? "Hidden in anonymous mode" :
                !config.TrackPersonalActivity ? "Tracking off" :
                Personal?.Failed == true ? "Tracking stopped" :
                Personal?.Clock is { } clock ? $"{PersonalTime(clock.Total.Play)} this session" : "Waiting for character";
            full = runs;
        }
        var left = min.X + em;
        var room = width - 2 * em;
        var top = min.Y + (size.Y - em * 2.5f) / 2;
        draw.PushClipRect(min, max, true);
        try
        {
            draw.AddText(new Vector2(left, top), count == 0 && !personal && !hovered ? muted : primary, title);
            if (favorite && room > ImGui.CalcTextSize(title).X + em * 1.5f)
                draw.AddCircleFilled(new Vector2(max.X - em, top + .5f * em), .22f * em, accent);
            draw.AddText(new Vector2(left, top + 1.5f * em), count == 0 && !personal ? muted : accent,
                ImGui.CalcTextSize(full).X <= room ? full : runs);
            if (all && count > 0 && room > 29 * em)
            {
                var last = $"Last played {lastPlayed[index]:MMM d, yyyy}";
                draw.AddText(new Vector2(max.X - em - ImGui.CalcTextSize(last).X, top), muted, last);
            }
        }
        finally { draw.PopClipRect(); }
        if (hovered)
        {
            var info = personal ? full : count == 0 ? "No runs yet" : $"{full}\nLast played {lastPlayed[index]:MMM d, yyyy · h:mm tt}";
            ImGui.SetTooltip($"{title}{(favorite ? " (Favorite)" : "")}\n{info}");
        }
    }
}
