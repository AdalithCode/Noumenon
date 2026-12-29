using Dalamud.Bindings.ImGui;
using System.Numerics;
using Lumina.Excel.Sheets;
using Noumenon.DutyTracking;
using Noumenon.Storage;

namespace Noumenon;

public partial class MainWindow
{
    private static readonly string[] PetSort = ["Time", "Summons", "Last Used", "Distance", "Flight Time"];
    private bool pastSessions = true;
    private int companionKind, companionSort;
    private (ActivityClock Clock, long Time, int Kind, int Sort, bool History)? companionKey;
    private sealed record CompanionRow(string Name, uint Icon, string Rank, string[] Values, string Leader, string Tooltip);
    private (uint Id, CompanionUsage Usage)[] previousRanking = [];
    private DateTime rankingDay;
    private string companionSummary = "";
    private CompanionRow[] companionRows = [];

    private readonly Dictionary<(uint, bool), (string Name, uint Icon)> companionNames = [];

    private (string Name, uint Icon) CompanionName(uint id, bool mount)
    {
        if (companionNames.TryGetValue((id, mount), out var cached)) return cached;
        if (GameData != null)
        {
            if (mount && GameData.GetExcelSheet<Mount>().TryGetRow(id, out var ride))
                return companionNames[(id, mount)] = (PersonalDisplayName(ride.Singular.ExtractText()), ride.Icon);
            if (!mount && GameData.GetExcelSheet<Companion>().TryGetRow(id, out var pet))
                return companionNames[(id, mount)] = (PersonalDisplayName(pet.Singular.ExtractText()), pet.Icon);
        }
        return ($"#{id}", 0);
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

        var kind = mount ? "Mount" : "Minion";
        companionSummary = $"{all.Count:N0} {kind}{(all.Count == 1 ? "" : "s")}  ·  {PersonalTime(all.Values.Sum(u => u.Milliseconds))} total  ·  {all.Values.Sum(u => (long)u.Summons):N0} summons";
        if (mount) companionSummary += $"  ·  {all.Values.Sum(u => u.Distance):N0}y traveled";
        var today = DateTime.Today;
        if (previousRanking.Length != all.Count || rankingDay != today)
            previousRanking = new (uint, CompanionUsage)[all.Count];
        rankingDay = today;
        return all.OrderByDescending(pair => companionSort switch
        {
            1 => pair.Value.Summons,
            2 => pair.Value.LastSeenUtc,
            3 => pair.Value.Distance,
            4 => pair.Value.FlyingMs,
            _ => (double)pair.Value.Milliseconds
        }).ThenByDescending(pair => pair.Value.Milliseconds).ThenBy(pair => pair.Key).Select((pair, index) =>
        {
            var use = pair.Value;
            var previousRow = previousRanking[index];
            var old = previousRow.Usage;
            if (previousRow.Id == pair.Key && index < companionRows.Length &&
                old.Milliseconds == use.Milliseconds && old.Summons == use.Summons &&
                old.Distance == use.Distance && old.FlyingMs == use.FlyingMs && old.LastSeenUtc == use.LastSeenUtc)
                return companionRows[index];
            previousRanking[index] = (pair.Key, use);
            var seen = new DateTime(use.LastSeenUtc, DateTimeKind.Utc).ToLocalTime();
            var days = (today - seen.Date).Days;
            var last = use.LastSeenUtc == 0 ? "—" : days <= 0 ? "Today" : days == 1 ? "Yesterday" : seen.ToString("MMM d, yyyy");
            var (name, icon) = CompanionName(pair.Key, mount);
            var time = PersonalTime(use.Milliseconds);
            var summons = use.Summons.ToString("N0");
            var tooltip = $"{name}\nTime  {Played(use.Milliseconds)}\nSummons  {summons}\nLast Used  {(use.LastSeenUtc == 0 ? last : seen.ToString("g"))}";
            if (mount) tooltip += $"\nDistance  {use.Distance:N0}y\nFlight Time  {Played(use.FlyingMs)}";
            string[] values = mount ? [time, summons, last, $"{use.Distance:N0}y", PersonalTime(use.FlyingMs)] : [time, summons, last];
            var rank = $"#{index + 1}";
            return new CompanionRow(name, icon, rank, values, $"{rank}  ·  {values[companionSort]}", tooltip);
        }).ToArray();
    }

    private void DrawCompanions(ActivityClock clock)
    {
        var em = ImGui.GetFontSize();
        if (ImGui.RadioButton("Mounts", companionKind == 0)) companionKind = 0;
        ImGui.SameLine();
        if (ImGui.RadioButton("Minions", companionKind == 1)) companionKind = 1;
        var mount = companionKind == 0;
        if (!mount && companionSort > 2) companionSort = 0;
        if (!clock.ReadOnly)
        {
            if (ImGui.GetContentRegionAvail().X > 17 * em) ImGui.SameLine();
            ImGui.Checkbox("Include Previous Sessions", ref pastSessions);
        }
        var includePast = clock.ReadOnly || pastSessions;
        ImGui.SetNextItemWidth(10 * em);
        ImGui.Combo("Sort By", ref companionSort, PetSort, mount ? 5 : 3);
        CompanionHistory? history = null;
        if (includePast)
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
        var key = (clock, clock.Total.Play, companionKind, companionSort, includePast);
        var reset = companionKey is not { } old || old.Clock != clock || old.Kind != companionKind ||
                    old.Sort != companionSort || old.History != includePast;
        if (companionKey != key || rankingDay != DateTime.Today)
        {
            if (reset) previousRanking = [];
            companionRows = CompanionRows(mount ? history?.Mounts : history?.Minions,
                mount ? clock.Total.MountUsage : clock.Total.MinionUsage, mount);
            companionKey = key;
        }
        if (companionRows.Length == 0)
        {
            ImGui.TextWrapped(mount ? "No mounts recorded yet. Ride a mount to start tracking it." :
                "No minions recorded yet. Summon a minion to start tracking it.");
            return;
        }

        ImGui.TextWrapped(companionSummary);
        DrawCompanionLeaders(em);
        ImGui.PushTextWrapPos();
        try { ImGui.TextDisabled(mount ? "Summons and distances are estimates." : "Summons are estimates."); }
        finally { ImGui.PopTextWrapPos(); }
        DrawCompanionRankings(mount, em, reset);
    }

    private void CompanionIcon(CompanionRow row, float size)
    {
        var icon = row.Icon == 0 ? null : PartyTextures?.GetFromGameIcon(row.Icon).GetWrapOrDefault();
        if (icon != null) ImGui.Image(icon.Handle, new Vector2(size));
        else
        {
            var pos = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(pos, pos + new Vector2(size), ImGui.GetColorU32(ImGuiCol.FrameBg), 4);
            draw.AddCircle(pos + new Vector2(size / 2), size * .27f, ImGui.GetColorU32(ImGuiCol.TextDisabled));
            ImGui.Dummy(new Vector2(size));
        }
    }

    private void DrawCompanionLeaders(float em)
    {
        var available = ImGui.GetContentRegionAvail().X;
        var count = Math.Min(companionRows.Length, available >= 45 * em ? 3 : 1);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var width = MathF.Floor((available - (count - 1) * gap) / count);
        var draw = ImGui.GetWindowDrawList();
        var accent = ImGui.GetColorU32(WindowAppearance.Accent);
        var icon = MathF.Round(2.8f * em);
        for (var i = 0; i < count; i++)
        {
            var row = companionRows[i];
            if (i > 0) ImGui.SameLine();
            var start = ImGui.GetCursorScreenPos();
            var end = start + new Vector2(width, icon + em);
            draw.AddRectFilled(start, end, ImGui.GetColorU32(ImGuiCol.FrameBg), 5);
            draw.AddRect(start, end, i == 0 ? accent : ImGui.GetColorU32(ImGuiCol.Border), 5);
            ImGui.SetCursorScreenPos(start + new Vector2(em * .5f));
            CompanionIcon(row, icon);
            var text = start + new Vector2(icon + em, em * .65f);
            draw.PushClipRect(start, end - new Vector2(4, 0), true);
            var label = row.Name;
            var room = end.X - text.X - 5;
            if (ImGui.CalcTextSize(label).X > room)
            {
                var length = label.Length;
                var availableText = room - ImGui.CalcTextSize("...").X;
                while (length > 0 && ImGui.CalcTextSize(label.AsSpan(0, length)).X > availableText) length--;
                label = label[..length] + "...";
            }
            draw.AddText(text, ImGui.GetColorU32(ImGuiCol.Text), label);
            draw.AddText(text + new Vector2(0, em * 1.35f), accent, row.Leader);
            draw.PopClipRect();
            ImGui.SetCursorScreenPos(start);
            ImGui.Dummy(end - start);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Tooltip);
        }
    }

    private void DrawCompanionRankings(bool mount, float em, bool reset)
    {
        var available = ImGui.GetContentRegionAvail();
        var compact = available.X < (mount ? 53 : 37) * em;
        var fields = compact ? 1 : mount ? 5 : 3;
        var icon = MathF.Round(em * 1.35f);
        var height = (icon + 2 * ImGui.GetStyle().CellPadding.Y) * companionRows.Length + ImGui.GetFrameHeight();
        if (!ImGui.BeginTable("Companions" + companionKind + (compact ? "Small" : "Wide"), fields + 2,
            ImGuiTableFlags.ScrollY | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable,
            new Vector2(0, Math.Min(Math.Max(available.Y, 4 * em), height)))) return;
        try
        {
            ImGui.TableSetupColumn("#", ImGuiTableColumnFlags.WidthFixed, 2.8f * em);
            ImGui.TableSetupColumn(mount ? "Mount" : "Minion", ImGuiTableColumnFlags.WidthStretch);
            for (var j = 0; j < fields; j++)
            {
                var field = compact ? companionSort : j;
                var width = field switch { 1 => 5f, 2 => 7.5f, _ => 6.5f };
                ImGui.TableSetupColumn(PetSort[field], ImGuiTableColumnFlags.WidthFixed, width * em);
            }
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            if (reset) ImGui.SetScrollY(0);
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(companionRows.Length);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var row = companionRows[i];
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextDisabled(row.Rank);
                        ImGui.TableNextColumn();
                        CompanionIcon(row, icon);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Tooltip);
                        ImGui.SameLine(0, 5);
                        ImGui.TextUnformatted(row.Name);
                        if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.Tooltip);
                        for (var j = 0; j < fields; j++)
                        {
                            var field = compact ? companionSort : j;
                            ImGui.TableNextColumn();
                            if (field == companionSort) ImGui.TextColored(WindowAppearance.Accent, row.Values[field]);
                            else ImGui.TextUnformatted(row.Values[field]);
                        }
                    }
            }
            finally { clipper.Destroy(); }
        }
        finally { ImGui.EndTable(); }
    }
}
