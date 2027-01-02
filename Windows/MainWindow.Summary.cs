
using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private int milestoneDateIndex;
        private DateTime milestoneDay;
        private long milestoneHistoryVersion = -1;
        private Dictionary<string, string>? milestoneAliases;
        private int milestoneRecordCount = -1;
        private (bool Settings, DutyFilterKey Filters)? milestoneFilterKey;
        private string? milestonePlayerName;
        private bool milestonesIncludeSelf;
        private string? milestoneTeammates;

        private sealed record MilestoneResult(string Text, DutyRecord? Record = null)
        {
            public static implicit operator MilestoneResult(string text) => new(text);
        }

        private readonly List<(string Title, List<(string Label, MilestoneResult Value)> Rows)> milestoneSections = new();

        private bool RefreshMilestonesIfNeeded(string? localName, bool forSettings = false)
        {
            var dutyFilterKey = (forSettings, GetDutyFilterKey());

            var now = DateTime.Now;
            var dateIndex = GetRollingDateIndex(now);
            if (!ReferenceEquals(milestoneAliases, config.PlayerTrackAliases) ||
                milestoneHistoryVersion != config.History.ChangeVersion ||
                milestoneRecordCount != config.History.Records.Count ||
                milestoneDateIndex != dateIndex ||
                milestoneDay != now.Date ||
                dutyFilterKey != milestoneFilterKey ||
                localName != milestonePlayerName ||
                milestonesIncludeSelf != IncludeSelfInView || milestoneTeammates != teammateFilter)
            {
                milestoneOptions.Clear();
                var key = (dutyFilterKey, dateIndex, now.Date, localName, IncludeSelfInView, teammateFilter,
                    config.PlayerTrackAliases, config.History.ChangeVersion, config.History.Records.Count);
                if (!PrepareResults(key, PrepareMilestones(localName, now, forSettings))) return false;
                milestoneDateIndex = dateIndex;
                milestoneDay = now.Date;
                milestoneFilterKey = dutyFilterKey;
                milestonePlayerName = localName;
                milestonesIncludeSelf = IncludeSelfInView;
                milestoneTeammates = teammateFilter;
                milestoneAliases = config.PlayerTrackAliases;
                milestoneHistoryVersion = config.History.ChangeVersion;
                milestoneRecordCount = config.History.Records.Count;
            }
            return true;
        }

        private IEnumerable<int> PrepareMilestones(string? localName, DateTime now, bool forSettings)
        {
            var sections = new List<(string Title, List<(string Label, MilestoneResult Value)> Rows)>();
            foreach (var step in RebuildMilestones(localName, now, forSettings, sections)) yield return step;
            milestoneSections.Clear();
            milestoneSections.AddRange(sections);
        }

        private string? summaryCategory;
        private sealed record SummaryCategoryView(string Title, List<(string Label, MilestoneResult Value)> Rows);
        private static readonly (string Label, string Milestone)[] GeneralCards =
        [
            ("Completed", "Total completed duties"),
            ("Time in duties", "Total time spent in duties"),
            ("Deaths observed", "Total deaths observed"),
            ("Wipes", "Total wipes")
        ];

        private static readonly (string Label, string Milestone)[] RouletteCards =
        [
            ("Roulettes", "Total completed duties"),
            ("Time in duties", "Total time spent in duties"),
            ("Different duties", "Different duties completed"),
            ("Joined in progress", "Total duties joined in progress")
        ];

        private static readonly (string Label, string Milestone)[] MatchCards =
        [
            ("Matches", "Total completed duties"),
            ("Time in matches", "Total time spent in duties"),
            ("Players met", "Total unique players"),
            ("Win rate", "Win rate (PvP)")
        ];

        private static readonly (string Label, string Milestone)[] HighEndCards =
        [
            ("Clears", "Total completed duties"),
            ("Different duties", "Different duties completed"),
            ("Wipes in clears", "Total wipes"),
            ("Time in duties", "Total time spent in duties")
        ];

        private static readonly (string Label, string Milestone)[] StandardCards =
        [
            ("Completed", "Total completed duties"),
            ("Different duties", "Different duties completed"),
            ("Players met", "Total unique players"),
            ("Time in duties", "Total time spent in duties")
        ];

        private static readonly (string Label, string Milestone)[] DungeonCards =
        [
            ("Completed", "Total completed duties"),
            ("Time in duties", "Total time spent in duties"),
            ("Queued solo", "Queued solo"),
            ("Queued together", "Queued with others")
        ];

        private (string Label, string Milestone)[] SummaryCardMetrics => activity switch
        {
            Activity.Roulettes => RouletteCards,
            Activity.Pvp => MatchCards,
            Activity.HighEnd => HighEndCards,
            Activity.Standard or Activity.Npc => StandardCards,
            Activity.Deep or Activity.Variant => DungeonCards,
            _ => GeneralCards
        };

        private readonly List<(string Title, List<(string Label, MilestoneResult Value)> Rows)> milestoneOptions = new();
        private bool? milestoneExpansion;

        private void DrawOverviewOptions()
        {
            ImGui.TextWrapped("Shared across activities. Only options for this activity are shown.");
            if (!ImGui.BeginTabBar("OverviewOptions")) return;
            try
            {
                if (ImGui.BeginTabItem("Milestones"))
                {
                    try { DrawMilestoneCustomization(); }
                    finally { ImGui.EndTabItem(); }
                }
                if (ImGui.BeginTabItem("Table Columns"))
                {
                    try { DrawTableColumnSettings(contextual: true); }
                    finally { ImGui.EndTabItem(); }
                }
            }
            finally { ImGui.EndTabBar(); }
        }

        private IEnumerable<int> PrepareMilestoneOptions()
        {
            var options = new List<(string Title, List<(string Label, MilestoneResult Value)> Rows)>();
            foreach (var step in RebuildMilestones(localPlayerLabel, DateTime.Now, true, options)) yield return step;
            milestoneOptions.AddRange(options);
        }

        private void DrawMilestoneCustomization()
        {
            if (ImGui.SmallButton("Collapse groups")) milestoneExpansion = false;
            if (ImGui.GetContentRegionAvail().X > ImGui.GetItemRectSize().X + ImGui.CalcTextSize("Expand groups").X + ImGui.GetFrameHeight()) ImGui.SameLine();
            if (ImGui.SmallButton("Expand groups")) milestoneExpansion = true;
            ImGui.Spacing();
            config.HiddenMilestones ??= new();
            if (milestoneOptions.Count == 0 && !PrepareResults(milestoneOptions, PrepareMilestoneOptions())) return;

            var changed = false;
            if (ImGui.SmallButton("Show all milestones") && config.HiddenMilestones.Count > 0)
            {
                foreach (var section in milestoneOptions)
                    foreach (var row in section.Rows)
                        if (IsActivityMilestone(row.Label))
                            config.HiddenMilestones.Remove(MilestoneKey(section.Title, row.Label));
                if (activity == Activity.All) config.HiddenMilestones.Clear();
                changed = true;
            }
            ImGui.Separator();

            if (milestoneOptions.Count == 0)
                ImGui.TextWrapped("Complete a duty to see its milestone options.");
            foreach (var section in milestoneOptions)
            {
                if (!section.Rows.Any(row => IsActivityMilestone(row.Label))) continue;
                ImGui.PushID(section.Title);
                try
                {
                    if (milestoneExpansion.HasValue)
                        ImGui.SetNextItemOpen(milestoneExpansion.Value, ImGuiCond.Always);
                    if (ImGui.TreeNodeEx(MilestoneTitle(section.Title), ImGuiTreeNodeFlags.SpanAvailWidth))
                    {
                        BeginSettingsOutline();
                        try
                        {
                            foreach (var row in section.Rows)
                            {
                                if (!IsActivityMilestone(row.Label)) continue;
                                var key = MilestoneKey(section.Title, row.Label);
                                var visible = !config.HiddenMilestones.Contains(key);
                                var toggled = false;
                                var pvpDisabled = BeginPvpControl(section.Title is "PvP player stats" or "Your PvP results" || row.Label.Contains("(PvP)", StringComparison.Ordinal));
                                try
                                {
                                    toggled = ImGui.Checkbox($"{EncounterMilestoneLabel(row.Label)}##{row.Label}", ref visible);
                                }
                                finally
                                {
                                    EndPvpControl(pvpDisabled);
                                }
                                if (!toggled)
                                    continue;
                                if (visible)
                                    config.HiddenMilestones.Remove(key);
                                else
                                    config.HiddenMilestones.Add(key);
                                changed = true;
                            }
                        }
                        finally
                        {
                            EndSettingsOutline();
                            ImGui.TreePop();
                            ImGui.Spacing();
                        }
                    }
                }
                finally
                {
                    ImGui.PopID();
                }
            }
            milestoneExpansion = null;

            if (changed)
                config.Save();
        }

        private object? displayedSummaryScope;

        private void DrawSummaryTab()
        {
            config.HiddenMilestones ??= new();
            var ready = RefreshMilestonesIfNeeded(localPlayerLabel);
            if (ready) displayedSummaryScope = PreviewScope;
            else if (!Equals(displayedSummaryScope, PreviewScope)) return;
            ImGui.BeginDisabled(!ready);
            try { DrawSummaryContent(); }
            finally { ImGui.EndDisabled(); }
        }

        private void DrawSummaryContent()
        {
            if (resultMode != ResultMode.Yielded && BeginCustomizationPopup("OverviewEditor", besideHeading: false))
            {
                try
                {
                    DrawOverviewOptions();
                    ImGui.Separator();
                    if (ImGui.SmallButton("Done")) ImGui.CloseCurrentPopup();
                }
                finally { ImGui.EndPopup(); }
            }
            try
            {
                if (!ImGui.BeginChild("SummaryContent", Vector2.Zero, false)) return;
                if (config.History.Records.Count == 0)
                {
                    DrawEmptyHistory(null);
                    return;
                }
                var metrics = SummaryCardMetrics;
                var hasCards = DrawSummaryCards(metrics);
                var categories = milestoneSections.Select(section => new SummaryCategoryView(section.Title,
                    section.Rows.Where(row => IsActivityMilestone(row.Label) && !config.HiddenMilestones.Contains(MilestoneKey(section.Title, row.Label)) &&
                        (section.Title != "Overall stats" || !metrics.Any(card => card.Milestone == row.Label)))
                        .ToList())).Where(section => section.Rows.Count > 0).ToList();
                if (categories.Count == 0)
                {
                    if (!hasCards)
                        ImGui.TextWrapped(milestoneSections.Count == 0 ? "No completed duties with these filters." :
                            "Choose Customize to show milestones.");
                    return;
                }
                if (!categories.Any(section => section.Title == summaryCategory))
                    summaryCategory = categories[0].Title;
                ImGui.Spacing();
                summaryCategory = DrawCategoryPage("Summary", categories.Select(section => section.Title).ToArray(), summaryCategory,
                    title => DrawSummaryCategory(categories.First(section => section.Title == title)), SummaryCategoryLabel);
            }
            finally { ImGui.EndChild(); }
        }

        private bool DrawSummaryCards((string Label, string Milestone)[] metrics)
        {
            var cards = new List<DashboardCard>(metrics.Length);
            foreach (var (label, milestone) in metrics)
            {
                var section = milestone == "Win rate (PvP)" ? "Your PvP results" : "Overall stats";
                if (config.HiddenMilestones.Contains(MilestoneKey(section, milestone))) continue;
                var rows = milestoneSections.FirstOrDefault(group => group.Title == section).Rows;
                var value = rows?.FirstOrDefault(row => row.Label == milestone).Value;
                if (value != null) cards.Add(new(label, value.Text));
            }
            return DrawDashboardCards("Summary", cards);
        }

        private bool IsActivityMilestone(string label)
        {
            if (PveOnly) return !label.Contains("(PvP)", StringComparison.Ordinal) &&
                !label.Contains("Frontline", StringComparison.Ordinal);
            if (!PvpOnly) return true;
            if (label.Contains("wipe", StringComparison.OrdinalIgnoreCase) ||
                label is "Repeat clears" or "Longest streak of clears under 10 minutes") return false;
            return activityDetail == null || activityDetail == nameof(PvP.PvpMode.Frontline) ||
                !label.Contains("Frontline", StringComparison.Ordinal);
        }

        private static string SummaryCategoryLabel(string title) => title switch
        {
            "Overall stats" => "Totals",
            "PvP player stats" => "Lifetime PvP",
            "Your PvP results" => "PvP results",
            "Duty Records" => "Duty records",
            "Individual Player Records" => "Player records",
            "Streaks and Droughts" => "Streaks & droughts",
            "Activity Records" => "Activity records",
            _ => title
        };

        private void DrawSummaryCategory(SummaryCategoryView section)
        {
            if (section.Title == "PvP player stats")
                ImGui.TextDisabled("All dates. Duty filters still apply.");
            if (section.Title == "Today")
                ImGui.TextWrapped($"Runs started {DateTime.Today:MMM d} · Local time");
            if (section.Title == "Personal Bests")
                ImGui.TextWrapped("Full PvE clears. Only your own deaths count.");
            ImGui.Spacing();
            if (!BeginStyledTable("SummaryRecords##" + section.Title, 2,
                    ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable)) return;
            try
            {
                var recordWidth = section.Title switch { "Overall stats" => 0.7f, "Today" => 0.56f, _ => 0.42f };
                ImGui.TableSetupColumn(section.Title == "Today" ? "Today" : "Record", ImGuiTableColumnFlags.WidthStretch, recordWidth);
                ImGui.TableSetupColumn("Result", ImGuiTableColumnFlags.WidthStretch, 1f - recordWidth);
                ImGui.TableHeadersRow();
                foreach (var row in section.Rows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    DrawDashboardText(EncounterMilestoneLabel(row.Label));
                    ImGui.TableSetColumnIndex(1);
                    if (row.Value.Record is not DutyRecord record)
                    {
                        DrawDashboardText(row.Value.Text);
                        continue;
                    }
                    ImGui.PushID(row.Label);
                    try
                    {
                        var start = ImGui.GetCursorPos();
                        var height = ImGui.CalcTextSize(row.Value.Text, false, Math.Max(1, ImGui.GetContentRegionAvail().X)).Y;
                        if (ImGui.Selectable("##ViewDuty", false, ImGuiSelectableFlags.None, new Vector2(0, height)))
                        {
                            selectedRecord = record;
                            showDetailWindow = true;
                        }
                        var hovered = ImGui.IsItemHovered();
                        var end = ImGui.GetCursorPos();
                        ImGui.SetCursorPos(start);
                        DrawDashboardText(row.Value.Text);
                        ImGui.SetCursorPos(end);
                        if (hovered) ImGui.SetTooltip("View duty details");
                    }
                    finally { ImGui.PopID(); }
                }
            }
            finally { EndStyledTable(); }
        }

        private static string MilestoneTitle(string title) => title == "PvP player stats" ? "Your lifetime PvP stats" : title;

        private static string MilestoneKey(string category, string label) => $"{category}/{label}";

        private static IEnumerable<int> BuildPersonalBests(
            List<DutyRecord> runs, string? localName, List<(string Label, MilestoneResult Value)> rows)
        {
            var scanned = 0;
            var fastest = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
            var biggestGain = TimeSpan.Zero;
            MilestoneResult improvement = "N/A";
            MilestoneResult streak = "N/A";
            DutyRecord? longest = null;
            var current = 0;
            var best = 0;
            var start = DateTime.MinValue;
            foreach (var run in runs)
            {
                if (++scanned % 128 == 0) yield return 0;
                if (run.TimeInDuty > TimeSpan.Zero && !string.IsNullOrWhiteSpace(run.DutyName))
                {
                    if (!fastest.TryGetValue(run.DutyName, out var previous))
                        fastest[run.DutyName] = run.TimeInDuty;
                    else if (run.TimeInDuty < previous)
                    {
                        fastest[run.DutyName] = run.TimeInDuty;
                        var gain = previous - run.TimeInDuty;
                        if (gain > biggestGain)
                        {
                            biggestGain = gain;
                            var saved = gain.TotalSeconds < 1 ? "Under 1s" : FormatMilestoneDuration(gain);
                            improvement = new MilestoneResult($"{saved} faster — {run.DutyName} — {run.Timestamp:yyyy-MM-dd}", run);
                        }
                    }
                }

                PartyMemberSnapshot? recorder = null;
                foreach (var player in run.Party)
                    if (IsRecordingPlayer(run, player, localName)) { recorder = player; break; }
                if (recorder?.DeathCount != 0)
                {
                    current = 0;
                    continue;
                }
                if (current == 0) start = run.Timestamp;
                current++;
                if (current > best)
                {
                    best = current;
                    var dates = start.Date == run.Timestamp.Date ? $"{start:yyyy-MM-dd}" : $"{start:yyyy-MM-dd} to {run.Timestamp:yyyy-MM-dd}";
                    streak = new MilestoneResult($"{best} {(best == 1 ? "clear" : "clears")} — {dates}", run);
                }
                if (run.TimeInDuty > TimeSpan.Zero && (longest == null || run.TimeInDuty > longest.TimeInDuty))
                    longest = run;
            }
            MilestoneResult longestClear = longest == null ? new("N/A") :
                new($"{FormatMilestoneDuration(longest.TimeInDuty)} — {longest.DutyName} — {longest.Timestamp:yyyy-MM-dd}", longest);
            rows.AddRange(
            [
                ("Your longest deathless streak", streak),
                ("Longest clear without dying", longestClear),
                ("Most time shaved off a personal best", improvement)
            ]);
        }

        private static (int Unique, MilestoneResult Streak, MilestoneResult Gap) DutyVariety(List<DutyRecord> records)
        {
            var lastSeen = new Dictionary<string, int>();
            var start = 0;
            var bestStart = 0;
            var bestLength = 0;
            var longestGap = TimeSpan.Zero;
            MilestoneResult gap = "N/A";
            for (var i = 0; i < records.Count; i++)
            {
                var run = records[i];
                if (lastSeen.TryGetValue(run.DutyName, out var previous))
                {
                    start = Math.Max(start, previous + 1);
                    var before = records[previous].Timestamp;
                    var elapsed = run.Timestamp - before;
                    if (elapsed > longestGap)
                    {
                        longestGap = elapsed;
                        gap = new MilestoneResult(
                            $"{FormatMilestoneDuration(elapsed)} — {run.DutyName} — {before:yyyy-MM-dd HH:mm} to {run.Timestamp:yyyy-MM-dd HH:mm}", run);
                    }
                }
                lastSeen[run.DutyName] = i;
                if (i - start + 1 > bestLength)
                {
                    bestStart = start;
                    bestLength = i - start + 1;
                }
            }
            var end = records[bestStart + bestLength - 1];
            var first = records[bestStart].Timestamp;
            var dates = first.Date == end.Timestamp.Date ? $"{first:yyyy-MM-dd}" : $"{first:yyyy-MM-dd} to {end.Timestamp:yyyy-MM-dd}";
            var streak = new MilestoneResult($"{bestLength} {(bestLength == 1 ? "duty" : "duties")} — {dates}", end);
            return (lastSeen.Count, streak, gap);
        }

        private IEnumerable<int> RebuildMilestones(string? localName, DateTime now, bool forSettings,
            List<(string Title, List<(string Label, MilestoneResult Value)> Rows)> sections)
        {
            sections.Clear();

            var today = new List<DutyRecord>();
            var completedRuns = new List<DutyRecord>();
            var lifetimePvpRecords = new List<DutyRecord>();
            var scanned = 0;
            foreach (var record in config.History.Records)
            {
                if (++scanned % 256 == 0) yield return 0;
                if (record.Completed && record.DutyType == "PvP" && (forSettings || MatchesDutyCategoryFilters(record)))
                    lifetimePvpRecords.Add(record);
                if (!forSettings && !MatchesDutyFilters(record, now)) continue;
                if (record.Timestamp.Date == now.Date) today.Add(record);
                if (record.Completed) completedRuns.Add(record);
            }
            yield return 0;
            var recap = new List<(string Label, MilestoneResult Value)>();
            foreach (var step in BuildTodayRecap(today, localName, now, recap)) yield return step;
            sections.Add(("Today", recap));
            yield return 0;
            var records = Chronological(completedRuns);
            var personalPvp = lifetimePvpRecords
                .Select(record => (Record: record, Player: RecorderPvpPlayer(record)))
                .Where(entry => entry.Player != null)
                .Select(entry => new PlayerEncounter { Record = entry.Record, Player = entry.Player! }).ToList();
            yield return 0;
            var lifetimePvpTotals = BuildPvpStatistics(personalPvp);
            MilestoneResult PersonalBest(Func<PartyMemberSnapshot, long?> score, string unit)
            {
                var found = personalPvp.Where(entry => score(entry.Player).HasValue).Select(entry => (PlayerEncounter?)entry).MaxBy(entry => score(entry!.Value.Player));
                return found is not { } best ? new MilestoneResult("N/A") : new MilestoneResult(
                    $"{score(best.Player):N0} {unit} — {DisplayPlayerIdentity(best.Player.Name, best.Player.World, best.Player.Job)} — {best.Record.DutyName} — {best.Record.Timestamp:yyyy-MM-dd HH:mm}", best.Record);
            }
            MilestoneResult PersonalRateBest(Func<PartyMemberSnapshot, long?> score, string unit)
            {
                var found = personalPvp.Where(entry => PvpRatePerMinute(entry.Record, score(entry.Player)).HasValue)
                    .Select(entry => (PlayerEncounter?)entry).MaxBy(entry => PvpRatePerMinute(entry!.Value.Record, score(entry!.Value.Player)));
                return found is not { } best ? new MilestoneResult("N/A") : new MilestoneResult(
                    $"{PvpRatePerMinute(best.Record, score(best.Player)):N0} {unit} / min — {DisplayPlayerIdentity(best.Player.Name, best.Player.World, best.Player.Job)} — {best.Record.DutyName} — {best.Record.Timestamp:yyyy-MM-dd HH:mm}", best.Record);
            }
            yield return 0;
            IEnumerable<(string Label, MilestoneResult Value)> LifetimePvp()
            {
                yield return ("Kills (PvP)", PvpStatisticText(lifetimePvpTotals, 1));
                yield return ("Deaths (PvP)", lifetimePvpTotals.Deaths?.ToString("N0") ?? "-");
                yield return ("Assists (PvP)", PvpStatisticText(lifetimePvpTotals, 2));
                yield return ("Damage dealt (PvP)", PvpStatisticText(lifetimePvpTotals, 0));
                yield return ("Damage / min (PvP)", PvpStatisticText(lifetimePvpTotals, 14));
                yield return ("Damage taken (PvP)", PvpStatisticText(lifetimePvpTotals, 12));
                yield return ("Damage taken / min (PvP)", PvpStatisticText(lifetimePvpTotals, 15));
                yield return ("Healing done (PvP)", PvpStatisticText(lifetimePvpTotals, 13));
                yield return ("Healing / min (PvP)", PvpStatisticText(lifetimePvpTotals, 16));
                yield return ("Most kills in one match (PvP)", PersonalBest(player => player.PvPKills, "kills"));
                yield return ("Most assists in one match (PvP)", PersonalBest(player => player.PvPAssists, "assists"));
                yield return ("Highest damage dealt in one match (PvP)", PersonalBest(player => player.PvPDamageDealt, "damage"));
                yield return ("Highest damage / min in one match (PvP)", PersonalRateBest(player => player.PvPDamageDealt, "damage"));
                yield return ("Highest damage taken in one match (PvP)", PersonalBest(player => player.PvPDamageTaken, "damage taken"));
                yield return ("Highest damage taken / min in one match (PvP)", PersonalRateBest(player => player.PvPDamageTaken, "damage taken"));
                yield return ("Most healing in one match (PvP)", PersonalBest(player => player.PvPHealingDone, "healing"));
                yield return ("Highest healing / min in one match (PvP)", PersonalRateBest(player => player.PvPHealingDone, "healing"));
            }
            var lifetimePvpRows = new List<(string Label, MilestoneResult Value)>();
            foreach (var row in LifetimePvp())
            {
                lifetimePvpRows.Add(row);
                yield return 0;
            }
            if (records.Count == 0)
            {
                if (lifetimePvpRecords.Count > 0)
                    sections.Add(("PvP player stats", lifetimePvpRows));
                yield break;
            }

            var directory = config.History.Players;
            var players = new MilestonePlayers();
            var met = new List<int>();
            var playersWithKnownDeaths = new List<int>();
            var worlds = new HashSet<string>();
            var days = new List<MilestoneDay>();
            var encounterCount = 0;
            var target = CurrentTarget;
            int observedDeaths = 0, wipes = 0, joined = 0, solo = 0, grouped = 0;
            long ticks = 0;
            MilestoneEncounter? mostDeaths = null, highestRate = null;
            double bestRate = double.NegativeInfinity;
            var facts = new RunFacts[records.Count];
            var races = new HashSet<string>();
            yield return 0;

            // Runs are chronological, so each player only needs their last day to count unique visits per day.
            void CountRun(int index)
            {
                var run = records[index];
                var date = run.Timestamp.Date;
                if (days.Count == 0 || days[^1].Date != date) days.Add(new MilestoneDay { Date = date });
                var day = days[^1];
                day.Runs++;
                day.Ticks += run.TimeInDuty.Ticks;
                day.Wipes += run.WipeCount;
                ticks += run.TimeInDuty.Ticks;
                wipes += run.WipeCount;
                if (run.JoinedInProgress) joined++;
                if (run.PremadeCount == 0) solo++;
                if (run.PremadeCount > 0) grouped++;
                ref var fact = ref facts[index];
                for (var i = index - 1; i >= 0 && records[i].Timestamp == run.Timestamp; i--)
                    if (ReferenceEquals(records[i], run)) { fact = facts[i]; fact.Repeat = true; return; }
                fact.Duty = run.DutyName;
                fact.Time = run.TimeInDuty;
                fact.Wipes = run.WipeCount;
                fact.Completed = run.Completed;
                races.Clear();
                foreach (var player in run.Party)
                {
                    if (!MatchesTeammateFilter(player) || (!IncludeSelfInView && IsRecordingPlayer(run, player, localName))) continue;
                    var id = directory.Resolve(config, player);
                    ref var person = ref players[id];
                    if (person.LastRun == index + 1) continue;
                    if (person.Count == 0) met.Add(id);
                    if (person.LastDay != days.Count) day.UniquePlayers++;
                    person.LastRun = index + 1;
                    person.LastDay = days.Count;
                    person.Count++;
                    person.TrackDuty(run.DutyName);
                    fact.Players++;
                    encounterCount++;
                    if (!string.IsNullOrWhiteSpace(player.World) && player.World != "Unknown") worlds.Add(player.World);
                    if (EffectiveDeaths(run, player) is int count)
                    {
                        observedDeaths = checked(observedDeaths + count);
                        if (mostDeaths == null || count > mostDeaths.Deaths)
                            mostDeaths = new(run, player, count);
                        var minutes = run.TimeInDuty.TotalMinutes;
                        if (minutes > 0 && count / minutes > bestRate)
                        {
                            bestRate = count / minutes;
                            highestRate = new(run, player, count);
                        }
                        if (person.Known++ == 0) playersWithKnownDeaths.Add(id);
                        person.Deaths = checked(person.Deaths + count);
                        if (count == 0) person.Deathless++;
                        fact.Known++;
                        fact.Deaths = checked(fact.Deaths + count);
                    }
                    if (target.Matches(player.Race, player.Gender)) fact.Targets++;
                    if (MatchesStatus(player, "Sprout")) fact.Sprouts++;
                    if (MatchesStatus(player, "Mentor")) fact.Mentors++;
                    if (!string.IsNullOrWhiteSpace(player.Race) && player.Race != "Unknown") races.Add(player.Race);
                }
                fact.Races = races.Count;
                day.Targets += fact.Targets;
                day.Sprouts += fact.Sprouts;
                day.Mentors += fact.Mentors;
                if (fact.Known > 0) day.Deaths = checked(day.Deaths.GetValueOrDefault() + fact.Deaths);
            }
            for (var i = 0; i < records.Count; i++)
            {
                if (++scanned % 32 == 0) yield return 0;
                CountRun(i);
            }

            var completed = records;

            string Duty(DutyRecord r) => $"{r.DutyName} — {r.Timestamp:yyyy-MM-dd HH:mm}";
            string Player(MilestoneEncounter e) => DisplayPlayerIdentity(e.Player.Name, e.Player.World, e.Player.Job);
            bool MatchesStatus(PartyMemberSnapshot player, string status) =>
                status == "Mentor"
                    ? player.Status?.EndsWith("Mentor", StringComparison.OrdinalIgnoreCase) == true
                    : string.Equals(player.Status, status, StringComparison.OrdinalIgnoreCase);

            void Add(string title, List<(string Label, MilestoneResult Value)> rows) =>
                sections.Add((title, rows));

            string NoData = "N/A";

            MilestoneResult DutyBest(Func<RunFacts, double> metric, Func<RunFacts, string> text,
                bool maximum = true, Func<RunFacts, bool>? include = null)
            {
                int chosen = -1;
                double best = 0;
                for (var i = 0; i < facts.Length; i++)
                {
                    if (include != null && !include(facts[i])) continue;
                    var value = metric(facts[i]);
                    if (chosen >= 0 && (maximum ? value <= best : value >= best)) continue;
                    chosen = i;
                    best = value;
                }
                return chosen < 0 ? NoData : new MilestoneResult($"{text(facts[chosen])} — {Duty(records[chosen])}", records[chosen]);
            }

            MilestoneResult PlayerExt(MilestoneEncounter? chosen, Func<MilestoneEncounter, string> value) =>
                chosen == null ? NoData : new MilestoneResult(
                    $"{value(chosen)} — {Player(chosen)} — {Duty(chosen.Record)}", chosen.Record);

            string PlayerBest(List<int> group, Func<MilestonePlayer, double> metric, Func<MilestonePlayer, string> text,
                Func<MilestonePlayer, bool>? include = null)
            {
                int chosen = 0;
                double best = 0;
                foreach (var id in group)
                {
                    if (include != null && !include(players[id])) continue;
                    var value = metric(players[id]);
                    if (chosen != 0 && value <= best) continue;
                    chosen = id;
                    best = value;
                }
                if (chosen == 0) return NoData;
                var (name, world) = directory[chosen];
                return $"{DisplayPlayerIdentity(name, world)} — {text(players[chosen])}";
            }

            yield return 0;
            var totalDuration = TimeSpan.FromTicks(ticks);

            yield return 0;
            var variety = DutyVariety(records);
            var repeats = records.Count - variety.Unique;
            Add("Overall stats", new()
            {
                ("Total duties recorded", records.Count.ToString()),
                ("Total completed duties", completed.Count.ToString()),
                ("Queued solo", solo.ToString()),
                ("Queued with others", grouped.ToString()),
                ("Total time spent in duties", FormatMilestoneDuration(totalDuration)),
                ("Total player encounters", encounterCount.ToString()),
                ("Total unique players", met.Count.ToString()),
                ("Total unique worlds", worlds.Count.ToString()),
                ("Total deaths observed", mostDeaths == null ? "-" : observedDeaths.ToString()),
                ("Total wipes", wipes.ToString()),
                ("Total duties joined in progress", joined.ToString()),
                ("Different duties completed", variety.Unique.ToString()),
                ("Repeat clears", $"{repeats:N0} of {records.Count:N0} ({(double)repeats / records.Count:0.#%})")
            });

            yield return 0;
            if (lifetimePvpRecords.Count > 0)
                Add("PvP player stats", lifetimePvpRows);
            if (records.Any(record => record.DutyType == "PvP"))
            {
                var yourPvpResults = BuildPvpStatistics(records.Where(record => record.DutyType == "PvP")
                    .Select(record => (Record: record, Player: RecorderPvpPlayer(record)))
                    .Where(entry => entry.Player != null)
                    .Select(entry => new PlayerEncounter { Record = entry.Record, Player = entry.Player! }));
                Add("Your PvP results", new()
                {
                    ("Wins (PvP)", PvpStatisticText(yourPvpResults, 3)),
                    ("Losses (PvP)", PvpStatisticText(yourPvpResults, 4)),
                    ("Win rate (PvP)", PvpStatisticText(yourPvpResults, 5)),
                    ("1st (Frontline)", PvpStatisticText(yourPvpResults, 6)),
                    ("1st % (Frontline)", PvpStatisticText(yourPvpResults, 7)),
                    ("2nd (Frontline)", PvpStatisticText(yourPvpResults, 8)),
                    ("2nd % (Frontline)", PvpStatisticText(yourPvpResults, 9)),
                    ("3rd (Frontline)", PvpStatisticText(yourPvpResults, 10)),
                    ("3rd % (Frontline)", PvpStatisticText(yourPvpResults, 11))
                });
            }

            yield return 0;
            var fullPveRuns = completed.Where(run => !run.JoinedInProgress && run.DutyType != "PvP").ToList();
            if (fullPveRuns.Count > 0)
            {
                var bests = new List<(string Label, MilestoneResult Value)>();
                foreach (var step in BuildPersonalBests(fullPveRuns, localName, bests)) yield return step;
                Add("Personal Bests", bests);
            }

            yield return 0;
            IEnumerable<(string Label, MilestoneResult Value)> DutyRecords()
            {
                static bool Known(RunFacts run) => !run.Repeat && run.Known > 0 && run.Known == run.Players;
                yield return ("Fastest completed duty", DutyBest(r => r.Time.TotalSeconds, r => FormatMilestoneDuration(r.Time), maximum: false));
                yield return ("Longest completed duty", DutyBest(r => r.Time.TotalSeconds, r => FormatMilestoneDuration(r.Time)));
                yield return ("Most deaths in a single duty", DutyBest(r => r.Deaths, r => $"{r.Deaths} deaths", include: Known));
                yield return ("Highest deaths per minute in a duty", DutyBest(r => r.Deaths / r.Time.TotalMinutes,
                    r => $"{r.Deaths / r.Time.TotalMinutes:F2} deaths/min", include: r => Known(r) && r.Time.TotalMinutes > 0));
                yield return ("Most wipes in a single duty", DutyBest(r => r.Wipes, r => $"{r.Wipes} wipes"));
                yield return ("Most Lalafell in one duty", DutyBest(r => r.Targets, r => $"{r.Targets} {EncounterTargetLabel}"));
                yield return ("Most sprouts in one duty", DutyBest(r => r.Sprouts, r => $"{r.Sprouts} sprouts"));
                yield return ("Most mentors in one duty", DutyBest(r => r.Mentors, r => $"{r.Mentors} mentors"));
                yield return ("Most different races in one duty", DutyBest(r => r.Races, r => $"{r.Races} races"));
                yield return ("Most wipes in a completed duty", DutyBest(r => r.Wipes, r => $"{r.Wipes} wipes"));
            }
            var dutyRecords = new List<(string Label, MilestoneResult Value)>();
            foreach (var row in DutyRecords())
            {
                dutyRecords.Add(row);
                yield return 0;
            }
            Add("Duty Records", dutyRecords);

            yield return 0;
            IEnumerable<(string Label, MilestoneResult Value)> PlayerRecords()
            {
                yield return ("Player seen most often", PlayerBest(met, g => g.Count, g => $"{g.Count} encounters"));
                yield return ("Most deaths by one player in a duty", PlayerExt(mostDeaths, e => $"{e.Deaths} deaths"));
                yield return ("Highest deaths per minute by one player", PlayerExt(highestRate,
                    e => $"{e.Deaths / e.Record.TimeInDuty.TotalMinutes:F2} deaths/min ({e.Deaths} deaths)"));
                yield return ("Most total deaths by one player", PlayerBest(playersWithKnownDeaths, g => g.Deaths, g => $"{g.Deaths} deaths"));
                yield return ("Highest average deaths per player encounter", PlayerBest(playersWithKnownDeaths, g => g.Average,
                    g => $"{g.Average:F2} deaths/encounter ({g.Known} known encounters)"));
                yield return ("Most different duties with one player", PlayerBest(met, g => g.DutyCount, g => $"{g.DutyCount} duties"));
                yield return ("Most deathless encounters with one player", PlayerBest(met, g => g.Deathless,
                    g => $"{g.Deathless} deathless encounters", g => g.Deathless > 0));
            }
            var playerRecords = new List<(string Label, MilestoneResult Value)>();
            foreach (var row in PlayerRecords())
            {
                playerRecords.Add(row);
                yield return 0;
            }
            Add("Individual Player Records", playerRecords);

            string Streak(Func<RunFacts, bool> qualifies)
            {
                int best = 0, current = 0, end = 0;
                for (var i = 0; i < facts.Length; i++)
                {
                    current = qualifies(facts[i]) ? current + 1 : 0;
                    if (current <= best) continue;
                    best = current;
                    end = i;
                }
                return best == 0 ? NoData
                    : $"{best} duties — {records[end - best + 1].Timestamp:yyyy-MM-dd} to {records[end].Timestamp:yyyy-MM-dd}";
            }

            string RepeatedDutyStreak()
            {
                var best = 0;
                var current = 0;
                string? previous = null;
                string? winningDuty = null;
                DateTime winningStart = default;
                DateTime start = default;
                DateTime end = default;

                foreach (var r in records)
                {
                    if (r.DutyName == previous)
                        current++;
                    else
                    {
                        current = 1;
                        start = r.Timestamp;
                    }

                    if (current > best)
                    {
                        best = current;
                        winningDuty = r.DutyName;
                        winningStart = start;
                        end = r.Timestamp;
                    }

                    previous = r.DutyName;
                }

                return best == 0
                    ? NoData
                    : $"{best} duties — {winningDuty} — {winningStart:yyyy-MM-dd} to {end:yyyy-MM-dd}";
            }

            yield return 0;
            IEnumerable<(string Label, MilestoneResult Value)> Streaks()
            {
                yield return ("Longest streak without a wipe", Streak(r => r.Wipes == 0));
                yield return ("Longest streak with wipes", Streak(r => r.Wipes > 0));
                yield return ("Longest streak without a player death", Streak(r => r.Known > 0 && r.Known == r.Players && r.Deaths == 0));
                yield return ("Longest streak with deaths", Streak(r => r.Known > 0 && r.Deaths > 0));
                yield return ("Longest streak without a Lalafell", Streak(r => r.Targets == 0));
                yield return ("Longest streak with a Lalafell", Streak(r => r.Targets > 0));
                yield return ("Longest streak without a sprout", Streak(r => r.Sprouts == 0));
                yield return ("Longest streak without a mentor", Streak(r => r.Mentors == 0));
                yield return ("Longest streak of the same duty", RepeatedDutyStreak());
                yield return ("Longest streak without repeating a duty", variety.Streak);
                yield return ("Longest gap between runs of the same duty", variety.Gap);
                yield return ("Longest streak of clears under 10 minutes",
                    Streak(r => r.Completed && r.Time.TotalMinutes < 10));
                yield return ("Longest streak of runs over 30 minutes",
                    Streak(r => r.Time.TotalMinutes > 30));
            }
            var streaks = new List<(string Label, MilestoneResult Value)>();
            foreach (var row in Streaks())
            {
                streaks.Add(row);
                yield return 0;
            }
            Add("Streaks and Droughts", streaks);

            // Weeks and months are sums of days, so the runs are never grouped again.
            static List<MilestoneDay> Combine(List<MilestoneDay> days, Func<DateTime, DateTime> start)
            {
                var periods = new List<MilestoneDay>();
                foreach (var day in days)
                {
                    var date = start(day.Date);
                    if (periods.Count == 0 || periods[^1].Date != date) periods.Add(new MilestoneDay { Date = date });
                    periods[^1].Runs += day.Runs;
                }
                return periods;
            }
            string TopPeriod(IEnumerable<MilestoneDay> periods, Func<MilestoneDay, double> metric, Func<MilestoneDay, string> label)
            {
                var best = periods.MaxBy(metric);
                return best == null ? NoData : label(best);
            }

            string ConsecutiveDays()
            {
                                var best = 0;
                var current = 0;
                DateTime start = default;
                DateTime bestStart = default;
                DateTime bestEnd = default;
                DateTime previous = default;

                foreach (var day in days.Select(d => d.Date))
                {
                    if (current > 0 && day == previous.AddDays(1))
                        current++;
                    else
                    {
                        current = 1;
                        start = day;
                    }

                    if (current > best)
                    {
                        best = current;
                        bestStart = start;
                        bestEnd = day;
                    }

                    previous = day;
                }

                return best == 0
                    ? NoData
                    : $"{best} days — {bestStart:yyyy-MM-dd} to {bestEnd:yyyy-MM-dd}";
            }

            string LongestBreak()
            {
                if (records.Count < 2) return NoData;

                var max = TimeSpan.Zero;
                DutyRecord? before = null;
                DutyRecord? after = null;

                for (int i = 1; i < records.Count; i++)
                {
                    var gap = records[i].Timestamp - records[i - 1].Timestamp;
                    if (gap > max)
                    {
                        max = gap;
                        before = records[i - 1];
                        after = records[i];
                    }
                }

                return before == null || after == null
                    ? NoData
                    : $"{FormatMilestoneDuration(max)} — {before.Timestamp:yyyy-MM-dd HH:mm} to {after.Timestamp:yyyy-MM-dd HH:mm} (between duty starts)";
            }

            yield return 0;
            Add("Activity Records", new()
            {
                ("Most duties recorded in one day", TopPeriod(days, d => d.Runs, d => $"{d.Runs} duties — {d.Date:yyyy-MM-dd}")),
                ("Most duties recorded in one week", TopPeriod(Combine(days, StartOfWeek), d => d.Runs, d => $"{d.Runs} duties — week of {d.Date:yyyy-MM-dd}")),
                ("Most duties recorded in one month", TopPeriod(Combine(days, d => new DateTime(d.Year, d.Month, 1)),
                    d => d.Runs, d => $"{d.Runs} duties — {d.Date:yyyy-MM}")),
                ("Most time spent in duties in one day", TopPeriod(days, d => d.Ticks,
                    d => $"{FormatMilestoneDuration(TimeSpan.FromTicks(d.Ticks))} — {d.Date:yyyy-MM-dd}")),
                ("Most deaths observed in one day", TopPeriod(days.Where(d => d.Deaths.HasValue),
                    d => d.Deaths.GetValueOrDefault(), d => $"{d.Deaths} deaths — {d.Date:yyyy-MM-dd}")),
                ("Most wipes in one day", TopPeriod(days, d => d.Wipes, d => $"{d.Wipes} wipes — {d.Date:yyyy-MM-dd}")),
                ("Most unique players in one day", TopPeriod(days, d => d.UniquePlayers, d => $"{d.UniquePlayers} players — {d.Date:yyyy-MM-dd}")),
                ("Most Lalafell in one day", TopPeriod(days, d => d.Targets, d => $"{d.Targets} {EncounterTargetLabel} — {d.Date:yyyy-MM-dd}")),
                ("Most sprouts in one day", TopPeriod(days, d => d.Sprouts, d => $"{d.Sprouts} sprouts — {d.Date:yyyy-MM-dd}")),
                ("Most mentors in one day", TopPeriod(days, d => d.Mentors, d => $"{d.Mentors} mentors — {d.Date:yyyy-MM-dd}")),
                ("Most days in a row recording duties", ConsecutiveDays()),
                ("Longest break between recorded duties", LongestBreak())
            });
        }

        private sealed record MilestoneEncounter(DutyRecord Record, PartyMemberSnapshot Player, int Deaths);

        private struct RunFacts
        {
            public string Duty;
            public TimeSpan Time;
            public int Players, Known, Deaths, Targets, Sprouts, Mentors, Races, Wipes;
            public bool Completed, Repeat;
        }

        // Allocate only the blocks touched by this filter. A growing player directory
        // should never force a copy of all previously counted player totals.
        private sealed class MilestonePlayers
        {
            private const int BlockSize = 1024;
            private readonly List<MilestonePlayer[]?> blocks = new();

            public ref MilestonePlayer this[int id]
            {
                get
                {
                    var index = id / BlockSize;
                    while (blocks.Count <= index) blocks.Add(null);
                    var block = blocks[index] ??= new MilestonePlayer[BlockSize];
                    return ref block[id % BlockSize];
                }
            }
        }

        private struct MilestonePlayer
        {
            public int LastRun, LastDay, Count, Known, Deaths, Deathless;
            private string? firstDuty, secondDuty, thirdDuty;
            private HashSet<string>? otherDuties;
            public readonly int DutyCount => secondDuty == null ? 1 : thirdDuty == null ? 2 : 3 + (otherDuties?.Count ?? 0);
            public readonly double Average => (double)Deaths / Known;

            // Most players are seen in three or fewer duties, so the set is rarely needed.
            public void TrackDuty(string duty)
            {
                if (Count == 1) firstDuty = duty;
                else if (duty == firstDuty || duty == secondDuty || duty == thirdDuty) return;
                else if (secondDuty == null) secondDuty = duty;
                else if (thirdDuty == null) thirdDuty = duty;
                else (otherDuties ??= new()).Add(duty);
            }
        }

        private sealed class MilestoneDay
        {
            public DateTime Date;
            public long Ticks;
            public int? Deaths;
            public int Runs, Wipes, UniquePlayers, Targets, Mentors, Sprouts;
        }

        private static DateTime StartOfWeek(DateTime date)
        {
            int daysSinceMonday = ((int)date.DayOfWeek + 6) % 7;
            return date.Date.AddDays(-daysSinceMonday);
        }

        private static string FormatMilestoneDuration(TimeSpan duration)
        {
            if (duration.TotalDays >= 1)
                return $"{(int)duration.TotalDays}d {duration.Hours}h {duration.Minutes}m";

            if (duration.TotalHours >= 1)
                return $"{(int)duration.TotalHours}h {duration.Minutes}m {duration.Seconds}s";

            return $"{duration.Minutes}m {duration.Seconds}s";
        }

    }
}
