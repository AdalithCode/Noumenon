using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Noumenon;

public partial class MainWindow
{
    private sealed record DashboardCard(string Label, string Value, string? Tooltip = null);

    private string DrawCategoryPage(string id, string[] categories, string? selected, Action<string> draw,
        Func<string, string>? label = null, float bottomSpace = 0)
    {
        if (categories.Length == 0) return string.Empty;
        if (!categories.Contains(selected)) selected = categories[0];
        var previous = selected;
        ImGui.PushID(id);
        try
        {
            if (ImGui.GetContentRegionAvail().X >= ImGui.GetFontSize() * 45)
            {
                var height = Math.Max(1, ImGui.GetContentRegionAvail().Y - bottomSpace);
                ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 10));
                ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4f);
                try
                {
                    if (ImGui.BeginChild("Categories", new Vector2(ImGui.GetFontSize() * 12, height), true))
                    {
                        DrawSectionHeading(id switch { "Summary" => "Overview", "DutyAnalysis" => "Duty Analysis", _ => id });
                        ImGui.Spacing();
                        selected = DrawCategoryChoices(categories, selected!, label);
                    }
                }
                finally
                {
                    ImGui.EndChild();
                    ImGui.PopStyleVar(2);
                }
                ImGui.SameLine(0, ImGui.GetStyle().ItemSpacing.X * 2);
                try
                {
                    if (ImGui.BeginChild("CategoryContent", new Vector2(0, height), false)) draw(selected!);
                }
                finally { ImGui.EndChild(); }
            }
            else
            {
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo("##Page", CategoryDisplayLabel(label?.Invoke(selected!) ?? selected!)))
                {
                    try
                    {
                        foreach (var category in categories)
                        {
                            if (ImGui.Selectable(CategoryDisplayLabel(label?.Invoke(category) ?? category), selected == category))
                                selected = category;
                            if (selected == category) ImGui.SetItemDefaultFocus();
                        }
                    }
                    finally { ImGui.EndCombo(); }
                }
                ImGui.Spacing();
                draw(selected!);
            }
        }
        finally { ImGui.PopID(); }
        if (selected != previous)
        {
            config.DashboardCategories[id] = selected!;
            config.Save();
        }
        return selected!;
    }

    private (long Version, int Count, Activity Group, string? Detail, bool IncludeNpcRuns)? emptyScopeKey;
    private bool hasCompletedInScope;
    private bool hasIncompleteInScope;

    private void DrawEmptyHistory(bool? completed)
    {
        var history = config.History;
        var key = (history.ChangeVersion, history.Records.Count, activity, activityDetail, includeNpcRuns);
        if (emptyScopeKey != key)
        {
            hasCompletedInScope = hasIncompleteInScope = false;
            foreach (var run in history.Records)
            {
                if (!MatchesActivity(run)) continue;
                if (run.Completed) hasCompletedInScope = true;
                else hasIncompleteInScope = true;
                if (hasCompletedInScope && hasIncompleteInScope) break;
            }
            emptyScopeKey = key;
        }

        if (!hasCompletedInScope && !hasIncompleteInScope)
        {
            var title = history.Records.Count == 0 ? "No duties recorded yet" :
                $"No runs yet in {(activityDetail == null ? ActivityNames[(int)activity] : DetailLabel())}";
            var hint = !tracker.Armed ? "Turn on Record duties in Settings > Duty Recording." :
                PvpOnly && !tracker.PvpTrackingAvailable ? "Enable PvP Tracker to record matches. See Settings > Integrations." :
                activity == Activity.Roulettes ? "Queue through a roulette. Only runs with a recorded roulette source appear here." :
                "Your first run will appear here after you leave the duty.";
            DrawEmptyResults(title, hint, review: false);
        }
        else if (completed == false && !hasIncompleteInScope)
            DrawEmptyResults("No incomplete duties", "All recorded runs in this activity were completed.", review: false);
        else if (completed == true && !hasCompletedInScope)
            DrawEmptyResults("No completed duties yet", "You can still see unfinished runs in Records > Incomplete Duties.", review: false);
        else
            DrawEmptyResults("No duties match your filters", "Try a wider date range or remove a filter.");
    }

    private void DrawEmptyResults(string message, string? hint = null, bool review = true)
    {
        ImGui.Spacing();
        ImGui.TextWrapped(message);
        if (hint != null)
        {
            ImGui.PushTextWrapPos();
            try { ImGui.TextDisabled(hint); }
            finally { ImGui.PopTextWrapPos(); }
        }
        if (!review || activeFilterCount == 0 || filtersExpanded) return;
        ImGui.PushID(message);
        try
        {
            if (ImGui.SmallButton("Review filters")) filtersExpanded = true;
        }
        finally { ImGui.PopID(); }
    }

    private static int DrawViewPicker(string id, string[] choices, int selected)
    {
        var style = ImGui.GetStyle();
        var width = style.ItemSpacing.X * (choices.Length - 1);
        foreach (var choice in choices)
            width += ImGui.CalcTextSize(choice).X + ImGui.GetFrameHeight() + style.ItemInnerSpacing.X;
        if (width > ImGui.GetContentRegionAvail().X)
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.Combo("##" + id, ref selected, choices, choices.Length);
            return selected;
        }

        ImGui.PushID(id);
        for (var i = 0; i < choices.Length; i++)
        {
            if (i > 0) ImGui.SameLine();
            if (ImGui.RadioButton(choices[i], selected == i)) selected = i;
        }
        ImGui.PopID();
        return selected;
    }

    private static string CategoryDisplayLabel(string text) => text switch
    {
        "Home world" => "Home World",
        "Duty types" => "Duty Types",
        "By duty" => "By Duty",
        "Player tracking" => "Player Tracking",
        "Party player info" => "Party Overview",
        "Duty recording" => "Duty Recording",
        "Duty timer" => "Duty Timer",
        "History & exports" => "History & Exports",
        "PvP results" => "PvP Results",
        "Duty records" => "Duty Records",
        "Player records" => "Player Records",
        "Streaks & droughts" => "Streaks & Droughts",
        "Activity records" => "Activity Records",
        _ => text
    };

    private static string DrawCategoryChoices(string[] categories, string selected,
        Func<string, string>? label = null)
    {
        var fontSize = ImGui.GetFontSize();
        var labelInset = Math.Max(8f, fontSize * 0.5f);
        var rowHeight = ImGui.GetFrameHeight() + 4;
        foreach (var category in categories)
        {
            var text = CategoryDisplayLabel(label?.Invoke(category) ?? category);
            var pos = ImGui.GetCursorScreenPos();
            var width = ImGui.GetContentRegionAvail().X;
            if (ImGui.Selectable($"###Category{category}", selected == category,
                    ImGuiSelectableFlags.None, new Vector2(0, rowHeight)))
                selected = category;

            var drawList = ImGui.GetWindowDrawList();
            if (width > labelInset)
            {
                drawList.PushClipRect(pos, pos + new Vector2(width, rowHeight), true);
                drawList.AddText(pos + new Vector2(labelInset, (rowHeight - fontSize) * 0.5f),
                    ImGui.GetColorU32(ImGuiCol.Text), text);
                drawList.PopClipRect();
            }

            if (selected == category)
            {
                var start = ImGui.GetItemRectMin();
                var end = ImGui.GetItemRectMax();
                drawList.AddRectFilled(
                    new Vector2(start.X, start.Y + 4), new Vector2(start.X + 3, end.Y - 4),
                    ImGui.ColorConvertFloat4ToU32(WindowAppearance.Accent), 1f);
            }
            if (ImGui.IsItemHovered() && ImGui.CalcTextSize(text).X > width - labelInset)
                ImGui.SetTooltip(text);
        }
        return selected;
    }

    private bool DrawDashboardCards(string id, IReadOnlyList<DashboardCard> cards, bool compact = false)
    {
        if (cards.Count == 0) return false;
        var columns = Math.Clamp((int)(ImGui.GetContentRegionAvail().X / (ImGui.GetFontSize() * (compact ? 9 : 12))), 1, cards.Count);
        if (cards.Count == 4 && columns == 3) columns = 2;
        if (columns == 1 && cards.Count >= 2)
        {
            var half = ImGui.GetContentRegionAvail().X / 2 - 30;
            if (half >= ImGui.GetFontSize() * 8 &&
                cards.All(card => ImGui.CalcTextSize(card.Label, false, half).Y <= ImGui.GetTextLineHeight() * 2))
                columns = 2;
        }
        var innerWidth = Math.Max(1, ImGui.GetContentRegionAvail().X / columns - 30);
        var labelHeight = cards.Max(card => ImGui.CalcTextSize(card.Label, false, innerWidth).Y);
        float valueHeight;
        using (compact ? null : dashboardFont?.Push())
            valueHeight = cards.Max(card => ImGui.CalcTextSize(card.Value, false, innerWidth).Y);
        var height = labelHeight + 4 + valueHeight + (compact ? 14 : 20);
        ImGui.PushID(id);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(4, 4));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, compact ? 5 : 8));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 4f);
        var border = ImGui.GetStyle().Colors[(int)ImGuiCol.Border];
        border.W *= 0.55f;
        ImGui.PushStyleColor(ImGuiCol.Border, border);
        try
        {
            if (!ImGui.BeginTable("OverviewCards", columns, ImGuiTableFlags.SizingStretchSame)) return false;
            try
            {
                foreach (var card in cards)
                {
                    ImGui.TableNextColumn();
                    try
                    {
                        if (ImGui.BeginChild("Card##" + card.Label, new Vector2(0, height), true,
                                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
                        {
                            var labelTop = ImGui.GetCursorPosY();
                            ImGui.PushTextWrapPos();
                            try { ImGui.TextColored(WindowAppearance.Accent, card.Label); }
                            finally { ImGui.PopTextWrapPos(); }
                            ImGui.SetCursorPosY(labelTop + labelHeight + 4);
                            using (compact ? null : dashboardFont?.Push())
                                DrawDashboardText(card.Value);
                        }
                    }
                    finally { ImGui.EndChild(); }
                    if (card.Tooltip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(card.Tooltip);
                }
            }
            finally { ImGui.EndTable(); }
        }
        finally
        {
            ImGui.PopStyleColor();
            ImGui.PopStyleVar(3);
            ImGui.PopID();
        }
        return true;
    }

    private static void DrawDashboardText(string text)
    {
        ImGui.PushTextWrapPos();
        try { ImGui.TextUnformatted(text); }
        finally { ImGui.PopTextWrapPos(); }
    }
}
