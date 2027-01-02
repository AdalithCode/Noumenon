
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

        private void DrawMilestoneCustomization()
        {
            if (ImGui.SmallButton("Collapse groups")) milestoneExpansion = false;
            if (ImGui.GetContentRegionAvail().X > ImGui.GetItemRectSize().X + ImGui.CalcTextSize("Expand groups").X + ImGui.GetFrameHeight()) ImGui.SameLine();
            if (ImGui.SmallButton("Expand groups")) milestoneExpansion = true;
            ImGui.Spacing();
            config.HiddenMilestones ??= new();
            if (milestoneOptions.Count == 0)
                foreach (var _ in RebuildMilestones(localPlayerLabel, DateTime.Now, true, milestoneOptions)) { }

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
            if (BeginCustomizationPopup("OverviewEditor", besideHeading: false))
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

        private static List<(string Label, MilestoneResult Value)> BuildPersonalBests(
            List<DutyRecord> runs, string? localName)
        {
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

                var recorder = run.Party.FirstOrDefault(player => IsRecordingPlayer(run, player, localName));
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
            return
            [
                ("Your longest deathless streak", streak),
                ("Longest clear without dying", longestClear),
                ("Most time shaved off a personal best", improvement)
            ];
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
            var records = completedRuns.OrderBy(r => r.Timestamp).ToList();
            var personalPvp = lifetimePvpRecords
                .Select(record => (Record: record, Player: RecorderPvpPlayer(record)))
                .Where(entry => entry.Player != null)
                .Select(entry => new PlayerEncounter { Record = entry.Record, Player = entry.Player! }).ToList();
            yield return 0;
            var lifetimePvpTotals = BuildPvpStatistics(personalPvp);
            MilestoneResult PersonalBest(Func<PartyMemberSnapshot, long?> score, string unit)
            {
                var best = personalPvp.Where(entry => score(entry.Player).HasValue).MaxBy(entry => score(entry.Player));
                return best == null ? new MilestoneResult("N/A") : new MilestoneResult(
                    $"{score(best.Player):N0} {unit} — {DisplayPlayerIdentity(best.Player.Name, best.Player.World, best.Player.Job)} — {best.Record.DutyName} — {best.Record.Timestamp:yyyy-MM-dd HH:mm}", best.Record);
            }
            MilestoneResult PersonalRateBest(Func<PartyMemberSnapshot, long?> score, string unit)
            {
                var best = personalPvp.Where(entry => PvpRatePerMinute(entry.Record, score(entry.Player)).HasValue)
                    .MaxBy(entry => PvpRatePerMinute(entry.Record, score(entry.Player)));
                return best == null ? new MilestoneResult("N/A") : new MilestoneResult(
                    $"{PvpRatePerMinute(best.Record, score(best.Player)):N0} {unit} / min — {DisplayPlayerIdentity(best.Player.Name, best.Player.World, best.Player.Job)} — {best.Record.DutyName} — {best.Record.Timestamp:yyyy-MM-dd HH:mm}", best.Record);
            }
            yield return 0;
            var lifetimePvpRows = new List<(string Label, MilestoneResult Value)>
            {
                ("Kills (PvP)", PvpStatisticText(lifetimePvpTotals, 1)),
                ("Deaths (PvP)", lifetimePvpTotals.Deaths?.ToString("N0") ?? "-"),
                ("Assists (PvP)", PvpStatisticText(lifetimePvpTotals, 2)),
                ("Damage dealt (PvP)", PvpStatisticText(lifetimePvpTotals, 0)),
                ("Damage / min (PvP)", PvpStatisticText(lifetimePvpTotals, 14)),
                ("Damage taken (PvP)", PvpStatisticText(lifetimePvpTotals, 12)),
                ("Damage taken / min (PvP)", PvpStatisticText(lifetimePvpTotals, 15)),
                ("Healing done (PvP)", PvpStatisticText(lifetimePvpTotals, 13)),
                ("Healing / min (PvP)", PvpStatisticText(lifetimePvpTotals, 16)),
                ("Most kills in one match (PvP)", PersonalBest(player => player.PvPKills, "kills")),
                ("Most assists in one match (PvP)", PersonalBest(player => player.PvPAssists, "assists")),
                ("Highest damage dealt in one match (PvP)", PersonalBest(player => player.PvPDamageDealt, "damage")),
                ("Highest damage / min in one match (PvP)", PersonalRateBest(player => player.PvPDamageDealt, "damage")),
                ("Highest damage taken in one match (PvP)", PersonalBest(player => player.PvPDamageTaken, "damage taken")),
                ("Highest damage taken / min in one match (PvP)", PersonalRateBest(player => player.PvPDamageTaken, "damage taken")),
                ("Most healing in one match (PvP)", PersonalBest(player => player.PvPHealingDone, "healing")),
                ("Highest healing / min in one match (PvP)", PersonalRateBest(player => player.PvPHealingDone, "healing"))
            };
            if (records.Count == 0)
            {
                if (lifetimePvpRecords.Count > 0)
                    sections.Add(("PvP player stats", lifetimePvpRows));
                yield break;
            }

            var players = new Dictionary<(string, string), MilestonePlayer>();
            var playersWithKnownDeaths = new List<MilestonePlayer>();
            var worlds = new HashSet<string>();
            var days = new Dictionary<DateTime, MilestoneDay>();
            var encounterCount = 0;
            var target = CurrentTarget;
            int observedDeaths = 0;
            MilestoneEncounter? mostDeaths = null, highestRate = null;
            double bestRate = double.NegativeInfinity;
            var byRecord = new Dictionary<DutyRecord, (int Players, int Known, int Deaths, int Targets, int Sprouts, int Mentors, int Races)>(ReferenceEqualityComparer.Instance);
            var races = new HashSet<string>();
            var dutiesWithKnownDeaths = new List<DutyRecord>();
            // Runs are chronological, so each player only needs their last run to count unique visits per day.
            foreach (var run in records)
            {
                if (++scanned % 32 == 0) yield return 0;
                if (byRecord.ContainsKey(run)) continue;
                var date = run.Timestamp.Date;
                if (!days.TryGetValue(date, out var day)) days.Add(date, day = new MilestoneDay());
                int participants = 0;
                races.Clear();
                int known = 0, deaths = 0, targets = 0, sprouts = 0, mentors = 0;
                foreach (var player in run.Party)
                {
                    if (!MatchesTeammateFilter(player) || (!IncludeSelfInView && IsRecordingPlayer(run, player, localName))) continue;
                    var identity = PlayerIdentityLinks.Resolve(config, player.Name, player.World);
                    if (!players.TryGetValue(identity, out var person))
                        players.Add(identity, person = new MilestonePlayer(identity));
                    if (person.LastRun == run) continue;
                    if (person.LastRun?.Timestamp.Date != date) day.UniquePlayers++;
                    person.LastRun = run;
                    person.Count++;
                    person.TrackDuty(run.DutyName);
                    participants++;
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
                        if (person.Known++ == 0) playersWithKnownDeaths.Add(person);
                        person.Deaths = checked(person.Deaths + count);
                        if (count == 0) person.Deathless++;
                        known++;
                        deaths = checked(deaths + count);
                    }
                    if (target.Matches(player.Race, player.Gender)) targets++;
                    if (MatchesStatus(player, "Sprout")) sprouts++;
                    if (MatchesStatus(player, "Mentor")) mentors++;
                    if (!string.IsNullOrWhiteSpace(player.Race) && player.Race != "Unknown") races.Add(player.Race);
                }
                day.Targets += targets;
                day.Sprouts += sprouts;
                day.Mentors += mentors;
                if (known > 0) day.Deaths = checked(day.Deaths.GetValueOrDefault() + deaths);
                byRecord.Add(run, (participants, known, deaths, targets, sprouts, mentors, races.Count));
                if (known > 0 && known == participants) dutiesWithKnownDeaths.Add(run);
            }

            int? TotalDeaths(DutyRecord r) => byRecord[r].Known == 0 ? null : byRecord[r].Deaths;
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

            MilestoneResult DutyExt(
                IEnumerable<DutyRecord> candidates,
                Func<DutyRecord, double> metric,
                bool maximum,
                Func<DutyRecord, string> metricText)
            {
                var chosen = maximum ? candidates.MaxBy(metric) : candidates.MinBy(metric);

                return chosen == null
                    ? NoData
                    : new MilestoneResult($"{metricText(chosen)} — {Duty(chosen)}", chosen);
            }

            MilestoneResult PlayerExt(MilestoneEncounter? chosen, Func<MilestoneEncounter, string> value) =>
                chosen == null ? NoData : new MilestoneResult(
                    $"{value(chosen)} — {Player(chosen)} — {Duty(chosen.Record)}", chosen.Record);

            string PlayerBest(
                IEnumerable<MilestonePlayer> groups,
                Func<MilestonePlayer, double> metric,
                Func<MilestonePlayer, string> value)
            {
                var chosen = groups.MaxBy(metric);
                return chosen == null ? NoData : value(chosen);
            }

            yield return 0;
            var totalDuration = TimeSpan.FromTicks(records.Sum(r => r.TimeInDuty.Ticks));

            yield return 0;
            var variety = DutyVariety(records);
            var repeats = records.Count - variety.Unique;
            Add("Overall stats", new()
            {
                ("Total duties recorded", records.Count.ToString()),
                ("Total completed duties", completed.Count.ToString()),
                ("Queued solo", records.Count(r => r.PremadeCount == 0).ToString()),
                ("Queued with others", records.Count(r => r.PremadeCount > 0).ToString()),
                ("Total time spent in duties", FormatMilestoneDuration(totalDuration)),
                ("Total player encounters", encounterCount.ToString()),
                ("Total unique players", players.Count.ToString()),
                ("Total unique worlds", worlds.Count.ToString()),
                ("Total deaths observed", mostDeaths == null ? "-" : observedDeaths.ToString()),
                ("Total wipes", records.Sum(r => r.WipeCount).ToString()),
                ("Total duties joined in progress", records.Count(r => r.JoinedInProgress).ToString()),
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
                Add("Personal Bests", BuildPersonalBests(fullPveRuns, localName));

            yield return 0;
            IEnumerable<(string Label, MilestoneResult Value)> DutyRecords()
            {
                yield return ("Fastest completed duty", DutyExt(completed, r => r.TimeInDuty.TotalSeconds, false,
                    r => FormatMilestoneDuration(r.TimeInDuty)));
                yield return ("Longest completed duty", DutyExt(completed, r => r.TimeInDuty.TotalSeconds, true,
                    r => FormatMilestoneDuration(r.TimeInDuty)));
                yield return ("Most deaths in a single duty", DutyExt(dutiesWithKnownDeaths, r => TotalDeaths(r).GetValueOrDefault(), true,
                    r => $"{TotalDeaths(r)} deaths"));
                yield return ("Highest deaths per minute in a duty", DutyExt(dutiesWithKnownDeaths.Where(r => r.TimeInDuty.TotalMinutes > 0),
                    r => TotalDeaths(r).GetValueOrDefault() / r.TimeInDuty.TotalMinutes, true,
                    r => $"{TotalDeaths(r) / r.TimeInDuty.TotalMinutes:F2} deaths/min"));
                yield return ("Most wipes in a single duty", DutyExt(records, r => r.WipeCount, true,
                    r => $"{r.WipeCount} wipes"));
                yield return ("Most Lalafell in one duty", DutyExt(records, r => byRecord[r].Targets, true,
                    r => $"{byRecord[r].Targets} {EncounterTargetLabel}"));
                yield return ("Most sprouts in one duty", DutyExt(records, r => byRecord[r].Sprouts, true,
                    r => $"{byRecord[r].Sprouts} sprouts"));
                yield return ("Most mentors in one duty", DutyExt(records, r => byRecord[r].Mentors, true,
                    r => $"{byRecord[r].Mentors} mentors"));
                yield return ("Most different races in one duty", DutyExt(records,
                    r => byRecord[r].Races, true, r => $"{byRecord[r].Races} races"));
                yield return ("Most wipes in a completed duty", DutyExt(completed,
                    r => r.WipeCount, true, r => $"{r.WipeCount} wipes"));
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
                yield return ("Player seen most often", PlayerBest(players.Values,
                    g => g.Count,
                    g => $"{DisplayPlayerIdentity(g.Key.Name, g.Key.World)} — {g.Count} encounters"));
                yield return ("Most deaths by one player in a duty", PlayerExt(mostDeaths, e => $"{e.Deaths} deaths"));
                yield return ("Highest deaths per minute by one player", PlayerExt(highestRate,
                    e => $"{e.Deaths / e.Record.TimeInDuty.TotalMinutes:F2} deaths/min ({e.Deaths} deaths)"));
                yield return ("Most total deaths by one player", PlayerBest(playersWithKnownDeaths,
                    g => g.Deaths,
                    g => $"{DisplayPlayerIdentity(g.Key.Name, g.Key.World)} — {g.Deaths} deaths"));
                yield return ("Highest average deaths per player encounter", PlayerBest(playersWithKnownDeaths,
                    g => g.Average,
                    g => $"{DisplayPlayerIdentity(g.Key.Name, g.Key.World)} — {g.Average:F2} deaths/encounter ({g.Known} known encounters)"));
                yield return ("Most different duties with one player", PlayerBest(players.Values,
                    g => g.DutyCount,
                    g => $"{DisplayPlayerIdentity(g.Key.Name, g.Key.World)} — {g.DutyCount} duties"));
                yield return ("Most deathless encounters with one player", PlayerBest(players.Values.Where(g => g.Deathless > 0),
                    g => g.Deathless,
                    g => $"{DisplayPlayerIdentity(g.Key.Name, g.Key.World)} — {g.Deathless} deathless encounters"));
            }
            var playerRecords = new List<(string Label, MilestoneResult Value)>();
            foreach (var row in PlayerRecords())
            {
                playerRecords.Add(row);
                yield return 0;
            }
            Add("Individual Player Records", playerRecords);

            string Streak(Func<DutyRecord, bool> qualifies)
            {
                var best = 0;
                var current = 0;
                DateTime bestStart = default;
                DateTime bestEnd = default;
                DateTime currentStart = default;

                foreach (var r in records)
                {
                    if (qualifies(r))
                    {
                        if (current == 0) currentStart = r.Timestamp;
                        current++;

                        if (current > best)
                        {
                            best = current;
                            bestStart = currentStart;
                            bestEnd = r.Timestamp;
                        }
                    }
                    else
                    {
                        current = 0;
                    }
                }

                return best == 0
                    ? NoData
                    : $"{best} duties — {bestStart:yyyy-MM-dd} to {bestEnd:yyyy-MM-dd}";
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
                yield return ("Longest streak without a wipe", Streak(r => r.WipeCount == 0));
                yield return ("Longest streak with wipes", Streak(r => r.WipeCount > 0));
                yield return ("Longest streak without a player death", Streak(r =>
                    byRecord[r].Known > 0 && byRecord[r].Known == byRecord[r].Players && byRecord[r].Deaths == 0));
                yield return ("Longest streak with deaths", Streak(r => TotalDeaths(r) > 0));
                yield return ("Longest streak without a Lalafell", Streak(r => byRecord[r].Targets == 0));
                yield return ("Longest streak with a Lalafell", Streak(r => byRecord[r].Targets > 0));
                yield return ("Longest streak without a sprout", Streak(r => byRecord[r].Sprouts == 0));
                yield return ("Longest streak without a mentor", Streak(r => byRecord[r].Mentors == 0));
                yield return ("Longest streak of the same duty", RepeatedDutyStreak());
                yield return ("Longest streak without repeating a duty", variety.Streak);
                yield return ("Longest gap between runs of the same duty", variety.Gap);
                yield return ("Longest streak of clears under 10 minutes",
                    Streak(r => r.Completed && r.TimeInDuty.TotalMinutes < 10));
                yield return ("Longest streak of runs over 30 minutes",
                    Streak(r => r.TimeInDuty.TotalMinutes > 30));
            }
            var streaks = new List<(string Label, MilestoneResult Value)>();
            foreach (var row in Streaks())
            {
                streaks.Add(row);
                yield return 0;
            }
            Add("Streaks and Droughts", streaks);

            string TopPeriod<TKey>(
                IEnumerable<IGrouping<TKey, DutyRecord>> groups,
                Func<IGrouping<TKey, DutyRecord>, double> metric,
                Func<IGrouping<TKey, DutyRecord>, string> label)
            {
                var best = groups.MaxBy(metric);
                return best == null ? NoData : label(best);
            }

            yield return 0;
            var byDay = records.GroupBy(r => r.Timestamp.Date).ToList();
            yield return 0;
            var byWeek = records.GroupBy(r => StartOfWeek(r.Timestamp)).ToList();
            yield return 0;
            var byMonth = records.GroupBy(r =>
                new DateTime(r.Timestamp.Year, r.Timestamp.Month, 1)).ToList();

            string ConsecutiveDays()
            {
                var days = byDay.Select(g => g.Key).OrderBy(d => d).ToList();
                var best = 0;
                var current = 0;
                DateTime start = default;
                DateTime bestStart = default;
                DateTime bestEnd = default;
                DateTime previous = default;

                foreach (var day in days)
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
                ("Most duties recorded in one day", TopPeriod(byDay,
                    g => g.Count(), g => $"{g.Count()} duties — {g.Key:yyyy-MM-dd}")),
                ("Most duties recorded in one week", TopPeriod(byWeek,
                    g => g.Count(), g => $"{g.Count()} duties — week of {g.Key:yyyy-MM-dd}")),
                ("Most duties recorded in one month", TopPeriod(byMonth,
                    g => g.Count(), g => $"{g.Count()} duties — {g.Key:yyyy-MM}")),
                ("Most time spent in duties in one day", TopPeriod(byDay,
                    g => g.Sum(r => r.TimeInDuty.Ticks),
                    g => $"{FormatMilestoneDuration(TimeSpan.FromTicks(g.Sum(r => r.TimeInDuty.Ticks)))} — {g.Key:yyyy-MM-dd}")),
                ("Most deaths observed in one day", TopPeriod(byDay.Where(g => days[g.Key].Deaths.HasValue),
                    g => days[g.Key].Deaths.GetValueOrDefault(),
                    g => $"{days[g.Key].Deaths} deaths — {g.Key:yyyy-MM-dd}")),
                ("Most wipes in one day", TopPeriod(byDay,
                    g => g.Sum(r => r.WipeCount),
                    g => $"{g.Sum(r => r.WipeCount)} wipes — {g.Key:yyyy-MM-dd}")),
                ("Most unique players in one day", TopPeriod(byDay,
                    g => days[g.Key].UniquePlayers,
                    g => $"{days[g.Key].UniquePlayers} players — {g.Key:yyyy-MM-dd}")),
                ("Most Lalafell in one day", TopPeriod(byDay,
                    g => days[g.Key].Targets,
                    g => $"{days[g.Key].Targets} {EncounterTargetLabel} — {g.Key:yyyy-MM-dd}")),
                ("Most sprouts in one day", TopPeriod(byDay,
                    g => days[g.Key].Sprouts,
                    g => $"{days[g.Key].Sprouts} sprouts — {g.Key:yyyy-MM-dd}")),
                ("Most mentors in one day", TopPeriod(byDay,
                    g => days[g.Key].Mentors,
                    g => $"{days[g.Key].Mentors} mentors — {g.Key:yyyy-MM-dd}")),
                ("Most days in a row recording duties", ConsecutiveDays()),
                ("Longest break between recorded duties", LongestBreak())
            });
        }

        private sealed record MilestoneEncounter(DutyRecord Record, PartyMemberSnapshot Player, int Deaths);

        private sealed class MilestonePlayer((string Name, string World) key)
        {
            public readonly (string Name, string World) Key = key;
            public DutyRecord? LastRun;
            private string? firstDuty;
            private HashSet<string>? otherDuties;
            public int DutyCount => 1 + (otherDuties?.Count ?? 0);

            public void TrackDuty(string duty)
            {
                if (Count == 1) firstDuty = duty;
                else if (duty != firstDuty) (otherDuties ??= new()).Add(duty);
            }
            public int Count, Known, Deaths, Deathless;
            public double Average => (double)Deaths / Known;
        }

        private sealed class MilestoneDay
        {
            public int UniquePlayers;
            public int? Deaths;
            public int Targets, Mentors, Sprouts;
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
