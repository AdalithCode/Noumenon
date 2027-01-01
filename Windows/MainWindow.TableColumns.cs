using Dalamud.Bindings.ImGui;
using Noumenon.DutyTracking;
using System.Numerics;

namespace Noumenon
{
    public partial class MainWindow
    {
        private const float TableCellVerticalPadding = 3f;
        private const float PartyInfoCellVerticalPadding = 2f;
        private int[]? configuredColumnOrder;
        private int[]? configuredColumnPositions;
        private readonly Dictionary<string, int> tableHeaderLines = new();
        private string? configuredTableId;
        private string? draggedColumnTable;
        private string? draggedColumnId;
        private sealed record TableColumnOption(string Id, string Label, bool DefaultVisible = true, bool Required = false);

        private static readonly Dictionary<string, TableColumnOption[]> TableColumnOptions = new()
        {
            ["PvP records"] =
            [
                new("name", "Name", Required: true), new("world", "World"), new("job", "Job"),
                new("side", "Side"), new("damage", "Damage dealt"),
                new("kills", "Kills"), new("deaths", "Deaths"), new("assists", "Assists"),
                new("race", "Race"), new("gender", "Gender"), new("status", "Status", false),
                new("result", "Result"), new("taken", "Damage taken"), new("healing", "Healing done"),
                PvpDamagePerMinuteColumn("Damage dealt / min"), ..PvpSupportRateColumns("Damage taken / min", "Healing / min"),
                new("killsRate", "Kills / min", false), new("deathsRate", "Deaths / min", false),
                new("assistsRate", "Assists / min", false)
            ],
            ["Records"] =
            [
                new("duty", "Duty", Required: true), new("type", "Type"), new("job", "Job"),
                new("started", "Started"), new("time", "Time"), new("joined", "Joined in progress"),
                new("wipes", "Wipes"), new("lalafell", "Lalafell"), new("completed", "Completed"),
                new("sprouts", "Sprouts seen", false), new("mentors", "Mentors seen", false),
                new("players", "Players seen", false), new("deaths", "Known deaths", false),
                new("pvpPlacement", "PvP result", false), new("pvpDamage", "Your PvP damage", false),
                new("pvpKills", "Your PvP kills", false), new("pvpAssists", "Your PvP assists", false), ..PvpSupportColumns(),
                PvpDamagePerMinuteColumn("Your PvP damage / min"), ..PvpSupportRateColumns("Your PvP damage taken / min", "Your PvP healing / min"),
                PvpDeathsPerMinuteColumn(), new("queue", "Queue", false)
            ],
            ["Familiar Players"] =
            [
                new("name", "Player", Required: true), new("world", "Home World"),
                new("duties", "Duties Together"), new("job", "Last Job", false),
                new("race", "Race", false), new("gender", "Gender", false),
                new("deaths", "Total Deaths", false), new("last", "Last Seen", false),
                ..PvpStatisticColumns()
            ],
            ["People"] =
            [
                new("name", "Name", Required: true), new("world", "World"), new("race", "Race"),
                new("gender", "Gender"), new("seen", "Times seen"), new("deaths", "Total deaths"),
                new("average", "Deaths / encounter"), new("first", "First seen", false),
                new("last", "Last seen", false), new("duties", "Different duties", false),
                new("known", "Known death encounters", false), new("deathless", "Deathless encounters", false),
                new("sprouts", "Sprout encounters", false), new("mentors", "Mentor encounters", false),
                new("pvpDamage", "Damage dealt (PvP)", false), new("pvpKills", "Kills (PvP)", false),
                new("pvpAssists", "Assists (PvP)", false), new("teammates", "Teammate encounters", false),
                new("enemies", "Enemy encounters", false), ..PvpResultColumns(), ..PvpSupportColumns(),
                PvpDamagePerMinuteColumn(), ..PvpSupportRateColumns(), PvpDeathsPerMinuteColumn(),
                new("queuedTogether", "Queued together", false)
            ],
            ["Duty Analysis"] =
            [
                new("duty", "Duty", Required: true), new("runs", "Completed"), new("deaths", "Deaths"),
                new("averageDeaths", "Deaths / run"), new("wipes", "Total wipes"),
                new("averageWipes", "Wipes / run"), new("time", "Average time"), new("joined", "Joined in progress"),
                new("sprouts", "Sprouts seen", false), new("mentors", "Mentors seen", false),
                new("players", "Players seen", false), new("lalafell", "Lalafell seen", false), ..PvpStatisticColumns(),
                new("completionRate", "Completion rate"),
                new("firstClear", "First recorded clear", false),
                new("runsToFirstClear", "Runs to first clear", false),
                new("bestByJob", "Best time by job", false)
            ],
            ["Your Jobs"] =
            [
                new("job", "Job", Required: true), new("runs", "Runs"), new("time", "Time"),
                new("deaths", "Deaths"), new("average", "Deaths / run"), new("known", "Known runs"),
                ..PvpStatisticColumns(averages: true)
            ],
            ["Statistics: Race"] = StatisticColumns("Race"),
            ["Statistics: Race and gender"] = StatisticColumns("Race"),
            ["Statistics: Gender"] = StatisticColumns("Gender"),
            ["Statistics: Job"] = StatisticColumns("Job"),
            ["Statistics: Status"] = StatisticColumns("Status", percentage: true),
            ["Statistics: World"] = StatisticColumns("World", percentage: true),
            ["Statistics: Datacenter"] = StatisticColumns("Datacenter", percentage: true)
        };

        private static TableColumnOption[] StatisticColumns(string name, bool percentage = false) =>
        [
            new("group", name, Required: true), new("detail", "Gender", Required: true),
            new("seen", "Encounters"), new("deaths", "PvE deaths", !percentage),
            new("average", "PvE deaths / encounter"), new("percentage", "Percentage", percentage), ..PvpStatisticColumns(averages: true)
        ];

        private static string StatisticTableKey(PlayerStatistic statistic) =>
            "Statistics: " + (statistic == PlayerStatistic.RaceAndGender ? "Race and gender" : statistic.ToString());

        // Keep saved column IDs valid while the picker offers one version of each stat.
        private static string PvpRateAlias(string table, string id) => id switch
        {
            "pvpDamage" => "pvpDamagePerMinute",
            "pvpDamageTaken" => "pvpDamageTakenPerMinute",
            "pvpHealingDone" => "pvpHealingPerMinute",
            _ => id
        };

        private static bool IsRetiredPvpColumn(string table, string id) => table != "PvP records" && id is
            "pvpWins" or "pvpLosses" or "pvpFirst" or "pvpFirstRate" or
            "pvpSecond" or "pvpSecondRate" or "pvpThird" or "pvpThirdRate" or
            "pvpDamagePerMinute" or "pvpDamageTakenPerMinute" or "pvpHealingPerMinute";

        private string TableColumnLabel(string table, TableColumnOption column)
        {
            if (PvpOnly && column.Id == "duty") return "Map";
            if (uniquePlayers && table.StartsWith("Statistics:", StringComparison.Ordinal))
            {
                if (column.Id == "seen") return "Players";
                if (column.Id == "average") return "Avg PvE deaths";
                if (column.Id == "deaths") return "PvE deaths";
            }
            if (table == "Familiar Players")
            {
                if (column.Id == "duties") return "Duties";
                if (column.Id == "world") return "World";
                if (column.Id == "job") return "Job";
            }
            if (table == "PvP records")
                return ColumnLabel(column);
            var metric = column.Id switch
            {
                "pvpKills" => "Kills / min",
                "pvpAssists" => "Assists / min",
                "pvpDamage" => "Damage dealt / min",
                "pvpDamageTaken" => "Damage taken / min",
                "pvpHealingDone" => "Healing / min",
                "pvpWinRate" => "Winrate",
                _ => null
            };
            return metric == null ? ColumnLabel(column) : metric + " (PvP)";
        }

        private static int PvpColumnRank(string table, string id) => (table == "PvP records" ? id : id.Replace("pvp", "", StringComparison.Ordinal)) switch
        {
            "kills" or "Kills" => 0,
            "deaths" when table == "PvP records" => 1,
            "DeathsPerMinute" => 1,
            "assists" or "Assists" => 2,
            "damage" or "Damage" => 3,
            "taken" or "DamageTaken" => 4,
            "healing" or "HealingDone" => 5,
            "WinRate" => 6,
            _ => -1
        };

        private float FittedTableHeight(string id, int rows, bool horizontalScroll = false, float maxHeight = 0,
            float verticalPadding = TableCellVerticalPadding)
        {
            var textHeight = ImGui.GetTextLineHeight();
            var height = (textHeight + verticalPadding * 2) * (rows + 1) +
                (tableHeaderLines.GetValueOrDefault(id, 1) - 1) * textHeight +
                ImGui.GetStyle().ChildBorderSize * 2 +
                (horizontalScroll ? ImGui.GetStyle().ScrollbarSize : 0);
            return maxHeight > 0 ? Math.Min(height, maxHeight) : height;
        }

        private bool BeginConfiguredTable(string table, string id, bool verticalScroll = false,
            float height = 0, bool showDetail = false, int? fitRows = null, bool includePvp = true)
        {
            var visibleCount = TableColumnOptions[table].Select((column, index) => index)
                .Count(index => IsTableColumnVisible(table, index) && (includePvp || PvpColumnRank(table, TableColumnOptions[table][index].Id) < 0) &&
                    (!table.StartsWith("Statistics: ", StringComparison.Ordinal) || index != 1 || showDetail));
            if (!includePvp) id += "##NoPvp";
            if (activity != Activity.All && table is not ("PvP records" or "Familiar Players"))
                id += PvpOnly ? "##Pvp" : "##Pve";
            var availableWidth = Math.Max(1f, ImGui.GetContentRegionAvail().X);
            var minimumWidth = ImGui.GetFontSize() * (table == "Familiar Players"
                ? 12f + Math.Max(0, visibleCount - 1) * 7f
                : 9f + Math.Max(0, visibleCount - 1) * 4.25f);
            if (table == "Familiar Players" && visibleCount <= 4)
                minimumWidth = availableWidth;
            var horizontalScroll = minimumWidth > availableWidth;
            var cellPadding = table == "Familiar Players"
                ? new Vector2(4, PartyInfoCellVerticalPadding)
                : table is "Records" or "PvP records" ? new Vector2(7, 4) : new Vector2(8, TableCellVerticalPadding);
            var order = GetConfiguredColumnOrder(table);
            var tableId = order.Where((index, position) => index != position).Any()
                ? id + "##order:" + string.Join(',', order) : id;
            if (fitRows.HasValue)
                height = FittedTableHeight(tableId, fitRows.Value, horizontalScroll, height, cellPadding.Y);
            var flags = ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerH |
                ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable |
                ImGuiTableFlags.SizingStretchProp;
            if (table is "Records" or "Familiar Players")
                flags |= ImGuiTableFlags.SortTristate;
            if (verticalScroll)
                flags |= ImGuiTableFlags.ScrollY;
            if (horizontalScroll)
                flags |= ImGuiTableFlags.ScrollX;

            if (!BeginStyledTable(tableId, TableColumnOptions[table].Length, flags,
                new Vector2(0, height), horizontalScroll ? minimumWidth : 0, cellPadding))
                return false;
            configuredTableId = tableId;
            configuredColumnOrder = order;
            configuredColumnPositions = new int[order.Length];
            for (var position = 0; position < order.Length; position++)
                configuredColumnPositions[order[position]] = position;
            return true;
        }

        private int[] GetConfiguredColumnOrder(string table)
        {
            var columns = TableColumnOptions[table];
            var byId = columns.Select((column, index) => (column.Id, index))
                .ToDictionary(entry => entry.Id, entry => entry.index, StringComparer.Ordinal);
            var saved = config.TableColumnOrder != null && config.TableColumnOrder.TryGetValue(table, out var order)
                ? order : null;
            return (saved ?? Enumerable.Empty<string>())
                .Where(id => id != null && byId.ContainsKey(id))
                .Select(id => byId[id]).Concat(GetDefaultColumnOrder(table)).Distinct().ToArray();
        }

        private static int[] OrderPvpCombatColumns(string table, IEnumerable<int> indices)
        {
            var columns = TableColumnOptions[table];
            var order = indices.ToList();
            var combat = order.Where(index => PvpColumnRank(table, columns[index].Id) is >= 0 and <= 5)
                .OrderBy(index => PvpColumnRank(table, columns[index].Id)).ToArray();
            if (combat.Length == 0)
                return order.ToArray();
            var first = order.FindIndex(index => combat.Contains(index));
            order.RemoveAll(index => combat.Contains(index));
            order.InsertRange(first, combat);
            return order.ToArray();
        }

        private static int[] GetDefaultColumnOrder(string table)
        {
            var columns = TableColumnOptions[table];
            if (table == "PvP records")
                return new[] { "name", "world", "job", "side", "kills", "deaths", "assists", "damage", "taken", "healing",
                    "result", "race", "gender", "status", "killsRate", "deathsRate", "assistsRate",
                    "pvpDamagePerMinute", "pvpDamageTakenPerMinute", "pvpHealingPerMinute" }
                    .Select(id => Array.FindIndex(columns, column => column.Id == id)).ToArray();
            var order = Enumerable.Range(0, columns.Length).ToList();
            if (table == "Duty Analysis")
            {
                order.RemoveRange(30, 4);
                order.InsertRange(2, [30, 31, 32, 33]);
            }
            var assists = Array.FindIndex(columns, column => column.Id == "pvpAssists");
            if (assists >= 0)
            {
                var support = order.Where(index => columns[index].Id is "pvpDamageTaken" or "pvpHealingDone").ToArray();
                order.RemoveAll(index => support.Contains(index));
                order.InsertRange(order.IndexOf(assists) + 1, support);
            }
            foreach (var (scoreId, rateId) in new[]
                { ("pvpDamage", "pvpDamagePerMinute"), ("pvpDamageTaken", "pvpDamageTakenPerMinute"), ("pvpHealingDone", "pvpHealingPerMinute") })
            {
                var score = Array.FindIndex(columns, column => column.Id == scoreId);
                var rate = Array.FindIndex(columns, column => column.Id == rateId);
                if (score < 0 || rate < 0)
                    continue;
                order.Remove(rate);
                order.Insert(order.IndexOf(score) + 1, rate);
            }
            return OrderPvpCombatColumns(table, order);
        }

        private void MoveConfiguredColumn(string table, string sourceId, string targetId)
        {
            var columns = TableColumnOptions[table];
            var order = GetConfiguredColumnOrder(table).Select(index => columns[index].Id).ToList();
            var source = order.IndexOf(sourceId);
            var target = order.IndexOf(targetId);
            if (source < 0 || target < 0 || source == target)
                return;
            order.RemoveAt(source);
            order.Insert(target, sourceId);
            config.TableColumnOrder ??= new();
            config.TableColumnOrder[table] = order;
            config.Save();
        }

        private int ConfiguredSortColumn(int displayIndex) => configuredColumnOrder != null &&
            displayIndex >= 0 && displayIndex < configuredColumnOrder.Length ? configuredColumnOrder[displayIndex] : displayIndex;

        private bool SetConfiguredColumnIndex(int index) =>
            ImGui.TableSetColumnIndex(configuredColumnPositions == null ? index : configuredColumnPositions[index]);

        private bool BeginStyledTable(string id, int columns, ImGuiTableFlags flags,
            Vector2 size = default, float innerWidth = 0, Vector2? cellPadding = null)
        {
            flags = (flags & ~ImGuiTableFlags.BordersInnerV) | ImGuiTableFlags.BordersOuter | ImGuiTableFlags.BordersInnerH;
            ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, cellPadding ?? new Vector2(8, TableCellVerticalPadding));
            var customColors = WindowAppearance.SelectedTheme(config) == "Custom";
            ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, (customColors ? config.TableHeaderBackgroundColor : null) ??
                ImGui.ColorConvertFloat4ToU32(WindowAppearance.DefaultTableHeader));
            ImGui.PushStyleColor(ImGuiCol.TableRowBg, (customColors ? config.TableRowBackgroundColor : null) ?? ImGui.GetColorU32(ImGuiCol.TableRowBg));
            ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, (customColors ? config.AlternateRowBackgroundColor : null) ??
                ImGui.ColorConvertFloat4ToU32(WindowAppearance.DefaultAlternateRow));
            if (ImGui.BeginTable(id, columns, flags, size, innerWidth))
                return true;
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar();
            return false;
        }

        private void EndStyledTable()
        {
            ImGui.EndTable();
            configuredTableId = null;
            configuredColumnOrder = null;
            configuredColumnPositions = null;
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(ImGuiCol.Border), 3f);
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar();
        }

        private string TableHeaderLabel(string label, float availableWidth)
        {
            if (!config.WrapTableHeaders || availableWidth >= ImGui.GetFontSize() * 3f ||
                ImGui.CalcTextSize(label).X <= availableWidth)
                return label;

            return label switch
            {
                "Joined in progress" => "Joined in\nprogress",
                "Deaths / encounter" => "Deaths /\nencounter",
                "Known death encounters" => "Known death\nencounters",
                "Deathless encounters" => "Deathless\nencounters",
                "Sprout encounters" => "Sprout\nencounters",
                "Mentor encounters" => "Mentor\nencounters",
                "Different duties" => "Different\nduties",
                "Sprouts seen" => "Sprouts\nseen",
                "Mentors seen" => "Mentors\nseen",
                "Players seen" => "Players\nseen",
                _ when label == $"{EncounterTargetLabel} seen" => $"{EncounterTargetLabel}\nseen",
                "Known deaths" => "Known\ndeaths",
                "Average time" => "Average\ntime",
                _ => label
            };
        }

        private bool IsTableColumnVisible(string table, int index)
            => IsColumnEnabled(table, index) && ColumnFitsActivity(table, index);

        private bool ColumnFitsActivity(string table, int index)
        {
            if (activity == Activity.All || table is "Familiar Players" or "PvP records") return true;

            var id = TableColumnOptions[table][index].Id;
            if (PveOnly)
                return !id.StartsWith("pvp", StringComparison.Ordinal) && id is not ("teammates" or "enemies");
            if (table.StartsWith("Statistics: ", StringComparison.Ordinal))
                return id is not ("deaths" or "average");
            return id is not ("wipes" or "averageWipes" or "firstClear" or "runsToFirstClear" or "bestByJob");
        }

        private bool IsColumnEnabled(string table, int index)
        {
            var column = TableColumnOptions[table][index];
            if (IsRetiredPvpColumn(table, column.Id))
                return false;
            if (column.Required)
                return true;
            return config.TableColumns != null && config.TableColumns.TryGetValue(table, out var selected)
                ? selected != null && (selected.Contains(column.Id) || selected.Contains(PvpRateAlias(table, column.Id)))
                : column.DefaultVisible;
        }

        private void SetupConfiguredColumns(string table, string? groupLabel = null, bool showDetail = false, bool scrollable = false, bool includePvp = true)
        {
            var columns = TableColumnOptions[table];
            var labels = new string[columns.Length];
            foreach (var i in configuredColumnOrder ?? Enumerable.Range(0, columns.Length).ToArray())
            {
                var visible = IsTableColumnVisible(table, i) && (includePvp || PvpColumnRank(table, columns[i].Id) < 0) &&
                    (!table.StartsWith("Statistics: ", StringComparison.Ordinal) || i != 1 || showDetail);
                var flags = visible ? ImGuiTableColumnFlags.None : ImGuiTableColumnFlags.Disabled;
                flags |= ImGuiTableColumnFlags.WidthStretch;
                if (i == 0)
                    flags |= ImGuiTableColumnFlags.PreferSortAscending;
                if (table == "Records" && columns[i].Id == "started")
                    flags |= ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending;
                if (table == "Your Jobs" && columns[i].Id == "runs")
                    flags |= ImGuiTableColumnFlags.DefaultSort | ImGuiTableColumnFlags.PreferSortDescending;
                if (table == "People" && columns[i].Id == "seen")
                    flags |= ImGuiTableColumnFlags.PreferSortDescending;
                var label = i == 0 && groupLabel != null ? groupLabel : TableColumnLabel(table, columns[i]);
                if (table.StartsWith("Statistics: ", StringComparison.Ordinal) && i == 1)
                    label = "Gender";
                labels[i] = label;
                var weight = i == 0 ? 2f : 1f;
                if (table == "Records")
                    weight = columns[i].Id switch
                    {
                        "duty" => 2.4f,
                        "started" => 1.65f,
                        "type" => 1.5f,
                        "job" => 0.72f,
                        _ => 1f
                    };
                if (table == "Your Jobs")
                    weight = columns[i].Id switch
                    {
                        "job" => 0.9f,
                        "runs" => 1f,
                        "time" => 1.95f,
                        "deaths" => 0.85f,
                        "average" => 1.4f,
                        _ => 1.2f
                    };
                if (table == "Familiar Players")
                    weight = columns[i].Id switch
                    {
                        "name" => 2.5f,
                        "world" => 1.4f,
                        "job" => 0.8f,
                        _ => 1.2f
                    };
                ImGui.TableSetupColumn(label, flags, weight, (uint)i + 1);
            }
            if (scrollable)
                ImGui.TableSetupScrollFreeze(1, 1);
            var headerLines = 1;
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            for (var i = 0; i < columns.Length; i++)
            {
                if (!SetConfiguredColumnIndex(i))
                    continue;
                var header = table.StartsWith("Statistics:", StringComparison.Ordinal) && columns[i].Id == "average"
                    ? "PvE avg." : TableHeaderLabel(labels[i], ImGui.GetContentRegionAvail().X);
                headerLines = Math.Max(headerLines, header.Count(character => character == '\n') + 1);
                ImGui.TableHeader(header);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(table != "PvP records" && columns[i].Id is "pvpDamage" or "pvpKills" or "pvpDeathsPerMinute" or "pvpAssists" or "pvpDamageTaken" or "pvpHealingDone"
                        ? "Score divided by recorded duty minutes, including waiting time. Groups combine each player's score and time. Click to sort."
                        : columns[i].Id switch
                        {
                            "average" when table.StartsWith("Statistics:", StringComparison.Ordinal) => uniquePlayers
                                ? "Average PvE deaths per encounter, weighted equally per player."
                                : "Average deaths per PvE encounter. PvP matches are excluded.",
                            "bestByJob" => "Fastest full PvE clear with these filters. Hover over a time to see each job. Click to sort.",
                            "firstClear" => "First recorded PvE clear across all dates and jobs, regardless of filters.",
                            "runsToFirstClear" => "All recorded PvE visits through your first clear, including the clear. Each visit counts once.",
                            _ => labels[i] + " — click to sort"
                        });
            }
            if (configuredTableId != null)
                tableHeaderLines[configuredTableId] = headerLines;
        }

        private void DrawTableCell(int index, string text)
        {
            if (SetConfiguredColumnIndex(index))
            {
                var width = ImGui.GetContentRegionAvail().X;
                ImGui.TextUnformatted(text);
                if (ImGui.IsItemHovered() && ImGui.CalcTextSize(text).X > width)
                    ImGui.SetTooltip(text);
            }
        }

        private static List<T> SortTableRows<T>(IEnumerable<T> rows, Func<T, IComparable?> value,
            bool ascending, Func<T, string> name)
        {
            var knownFirst = rows.OrderBy(row => value(row) == null);
            return (ascending ? knownFirst.ThenBy(value) : knownFirst.ThenByDescending(value))
                .ThenBy(name).ToList();
        }

        private readonly record struct DutyPlayerCounts(int Players, int Sprouts, int Mentors, int TargetPlayers, int? Deaths, bool CompleteDeaths = false);

        private DutyPlayerCounts GetDutyPlayerCounts(DutyRecord record, HashSet<(string, string)>? excluded = null,
            Dictionary<(string, string), (bool Sprout, bool Mentor, bool Target)>? distinct = null)
        {
            var localName = objectTable.LocalPlayer?.Name.TextValue;
            int players = 0, sprouts = 0, mentors = 0, targets = 0, known = 0, deaths = 0;
            foreach (var player in record.Party)
            {
                if (string.IsNullOrWhiteSpace(player.Name) ||
                    (!IncludeSelfInView && IsRecordingPlayer(record, player, localName)) ||
                    !MatchesPlayerFilters(player))
                    continue;
                var identity = distinct == null ? default : PlayerIdentityLinks.Resolve(config, player.Name, player.World);
                if (excluded != null && ExcludedFromStats(record, player, excluded, distinct == null ? null : identity))
                    continue;
                players++;
                var sprout = GetPlayerStatus(player) == "Sprout";
                var mentor = IsMentor(player);
                var target = MatchesEncounterTarget(player);
                if (distinct != null)
                {
                    var prior = distinct.GetValueOrDefault(identity);
                    distinct[identity] = (prior.Sprout || sprout, prior.Mentor || mentor, prior.Target || target);
                }
                if (sprout) sprouts++;
                if (mentor) mentors++;
                if (target) targets++;
                if (EffectiveDeaths(record, player) is int count)
                {
                    deaths = checked(deaths + count);
                    known++;
                }
            }
            // Partial scoreboards contribute to totals, but not to the average per run.
            return new(players, sprouts, mentors, targets, known == 0 ? null : deaths, known > 0 && known == players);
        }

        private static bool IsMentor(PartyMemberSnapshot player) =>
            player.Status?.EndsWith("Mentor", StringComparison.OrdinalIgnoreCase) == true;

        private string settingsTable = "Records";
        private static readonly string[] TableSettingsOrder =
            ["PvP records", "Records", "People", "Statistics", "Your Jobs", "Duty Analysis", "Familiar Players"];

        private static readonly string[] TableDisplayNames = TableSettingsOrder
            .Select(name => name == "Familiar Players" ? "Party Overview" : name).ToArray();

        private static readonly string[] PveTableNames = TableDisplayNames[1..];

        private string ColumnChoiceLabel(string table, TableColumnOption column, bool statistics)
        {
            var label = statistics && column.Id == "group" ? "Category" : TableColumnLabel(table, column);
            return PvpColumnRank(table, column.Id) >= 0 ? label.Replace(" (PvP)", "", StringComparison.Ordinal) : label;
        }

        private void DrawColumnChoice(string table, string[] tables, int index, bool statistics)
        {
            var column = TableColumnOptions[table][index];
            ImGui.PushID(column.Id);
            try
            {
                var visible = tables.All(target => IsColumnEnabled(target, index));
                var mixed = !visible && tables.Any(target => IsColumnEnabled(target, index));
                var label = ColumnChoiceLabel(table, column, statistics);
                var pvpDisabled = BeginPvpControl(table == "PvP records" || column.Id.StartsWith("pvp", StringComparison.Ordinal));
                try
                {
                    ImGui.BeginDisabled(column.Required);
                    try
                    {
                        if (ImGui.Checkbox("##visible", ref visible))
                        {
                            foreach (var target in tables)
                            {
                                if (!config.TableColumns.TryGetValue(target, out var selected) || selected == null)
                                {
                                    selected = TableColumnOptions[target].Where(option => option.DefaultVisible).Select(option => option.Id).ToHashSet();
                                    config.TableColumns[target] = selected;
                                }
                                if (visible)
                                    selected.Add(column.Id);
                                else
                                    selected.Remove(column.Id);
                                if (PvpRateAlias(target, column.Id) != column.Id)
                                    selected.Remove(PvpRateAlias(target, column.Id));
                            }
                            config.Save();
                        }
                    }
                    finally
                    {
                        ImGui.EndDisabled();
                    }
                }
                finally
                {
                    EndPvpControl(pvpDisabled);
                }
                ImGui.SameLine();
                ImGui.Selectable($"{label}{(mixed ? " *" : "")}###dragColumn", false, ImGuiSelectableFlags.DontClosePopups,
                    new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight()));
                if (ImGui.IsItemHovered() && (column.Required || mixed))
                    ImGui.SetTooltip(column.Required ? "Always shown. Drag to change its position." :
                        "Some statistics tables have different choices. Use the checkbox to set them all.");
                if (ImGui.BeginDragDropSource())
                {
                    try
                    {
                        draggedColumnTable = table;
                        draggedColumnId = column.Id;
                        ImGui.SetDragDropPayload("DUTY_TRACKER_COLUMN", BitConverter.GetBytes(index), ImGuiCond.Once);
                        ImGui.TextUnformatted(label);
                    }
                    finally
                    {
                        ImGui.EndDragDropSource();
                    }
                }
                if (ImGui.BeginDragDropTarget())
                {
                    try
                    {
                        var payload = ImGui.AcceptDragDropPayload("DUTY_TRACKER_COLUMN", ImGuiDragDropFlags.None);
                        if (!payload.IsNull && payload.IsDelivery() && draggedColumnTable == table && draggedColumnId != null)
                        {
                            foreach (var target in tables)
                                MoveConfiguredColumn(target, draggedColumnId, column.Id);
                            draggedColumnTable = null;
                            draggedColumnId = null;
                        }
                    }
                    finally
                    {
                        ImGui.EndDragDropTarget();
                    }
                }
            }
            finally
            {
                ImGui.PopID();
            }
        }

        private static bool BeginCustomizationPopup(string popup, bool besideHeading = true)
        {
            var style = ImGui.GetStyle();
            const string label = "Customize";
            var width = ImGui.CalcTextSize(label).X + style.FramePadding.X * 2;
            if (besideHeading)
            {
                ImGui.SameLine();
                if (ImGui.GetContentRegionAvail().X < width) ImGui.NewLine();
            }
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - width));
            if (ImGui.SmallButton(label)) ImGui.OpenPopup(popup);
            if (!ImGui.IsPopupOpen(popup)) return false;
            var viewport = ImGui.GetMainViewport();
            var size = viewport.WorkSize;
            var origin = viewport.WorkPos;
            var widthLimit = Math.Min(ImGui.GetFontSize() * 38, size.X * .92f);
            var button = ImGui.GetItemRectMin();
            var anchor = ImGui.GetItemRectMax();
            var above = button.Y - origin.Y > origin.Y + size.Y - anchor.Y;
            anchor.X = Math.Clamp(anchor.X - widthLimit, origin.X, origin.X + size.X - widthLimit);
            anchor.Y = above ? button.Y - style.ItemSpacing.Y : anchor.Y + style.ItemSpacing.Y;
            var room = above ? anchor.Y - origin.Y : origin.Y + size.Y - anchor.Y;
            ImGui.SetNextWindowPos(anchor, ImGuiCond.Appearing, new Vector2(0, above ? 1 : 0));
            ImGui.SetNextWindowSizeConstraints(new Vector2(widthLimit, 0),
                new Vector2(widthLimit, Math.Min(room - style.WindowPadding.Y, size.Y * .8f)));
            return ImGui.BeginPopup(popup);
        }

        private void DrawColumnsButton(string section, bool includePvp = true)
        {
            ImGui.PushID(section);
            try
            {
                if (!BeginCustomizationPopup("ColumnEditor")) return;
                try
                {
                    DrawSectionHeading(section == "Familiar Players" ? "Party Overview" : CategoryDisplayLabel(section));
                    ImGui.Separator();
                    DrawTableColumnSettings(section, contextual: true, includePvp: includePvp);
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Done")) ImGui.CloseCurrentPopup();
                }
                finally { ImGui.EndPopup(); }
            }
            finally { ImGui.PopID(); }
        }

        private void DrawTableColumnSettings(string? fixedSection = null, bool contextual = false, bool includePvp = true)
        {
            config.TableColumns ??= new();
            var available = ImGui.GetContentRegionAvail().X;
            var resetWidth = ImGui.CalcTextSize("Reset columns").X + ImGui.GetStyle().FramePadding.X * 2;
            var inlineReset = fixedSection == null && available >= resetWidth + ImGui.GetFontSize() * 10;
            if (fixedSection == null)
            {
                ImGui.SetNextItemWidth(inlineReset ? available - resetWidth - ImGui.GetStyle().ItemSpacing.X : available);
                var names = PveOnly ? PveTableNames : TableDisplayNames;
                var offset = PveOnly ? 1 : 0;
                var selected = Math.Max(0, Array.IndexOf(TableSettingsOrder, settingsTable) - offset);
                if (ImGui.Combo("##ColumnSettingsTable", ref selected, names, names.Length))
                {
                    settingsTable = TableSettingsOrder[selected + offset];
                    draggedColumnTable = null;
                    draggedColumnId = null;
                }
            }
            var section = fixedSection ?? (PveOnly && settingsTable == "PvP records" ? "Records" : settingsTable);
            if (fixedSection == null && PveOnly) includePvp = false;
            var statistics = section == "Statistics";
            var table = statistics ? "Statistics: Race" : section;
            var columns = TableColumnOptions[table];
            var tables = statistics
                ? TableColumnOptions.Keys.Where(key => key.StartsWith("Statistics: ", StringComparison.Ordinal)).ToArray()
                : new[] { table };
            bool Offered(int index) => !IsRetiredPvpColumn(table, columns[index].Id) && columns[index].Id != "detail"
                && (!contextual || ColumnFitsActivity(table, index))
                && (includePvp || PvpColumnRank(table, columns[index].Id) < 0);

            void ResetColumns()
            {
                foreach (var target in tables)
                {
                    if (activity == Activity.All && includePvp)
                    {
                        config.TableColumns.Remove(target);
                        config.TableColumnOrder?.Remove(target);
                        continue;
                    }

                    // Reset only the slots shown in this editor.
                    var options = TableColumnOptions[target];
                    if (config.TableColumns.TryGetValue(target, out var enabled) && enabled != null)
                    {
                        for (var i = 0; i < options.Length; i++)
                        {
                            if (!Offered(i)) continue;
                            var option = options[i];
                            enabled.Remove(PvpRateAlias(target, option.Id));
                            if (option.DefaultVisible) enabled.Add(option.Id);
                            else enabled.Remove(option.Id);
                        }
                    }
                    if (config.TableColumnOrder?.ContainsKey(target) == true)
                    {
                        var defaults = new Queue<int>(GetDefaultColumnOrder(target).Where(Offered));
                        config.TableColumnOrder[target] = GetConfiguredColumnOrder(target)
                            .Select(i => options[Offered(i) ? defaults.Dequeue() : i].Id).ToList();
                    }
                }
                config.Save();
            }
            if (fixedSection == null)
            {
                if (inlineReset) ImGui.SameLine();
                if (ImGui.SmallButton("Reset columns"))
                    ResetColumns();
            }
            ImGui.PushTextWrapPos();
            try
            {
                ImGui.TextDisabled(statistics ? "Shared by Race, Gender, Job, Status, Home World and Datacenter. Drag to reorder." :
                    "Check to show. Drag names to reorder.");
            }
            finally { ImGui.PopTextWrapPos(); }

            ImGui.PushID(table);
            try
            {
                var order = GetConfiguredColumnOrder(table)
                    .Where(Offered)
                    .ToArray();
                // Keep the picker in table order, including when a score was dragged between general columns.
                var split = Array.FindIndex(order, index => PvpColumnRank(table, columns[index].Id) >= 0);
                if (split < 0 || order.Skip(split).Any(index => PvpColumnRank(table, columns[index].Id) < 0))
                    split = order.Length;
                foreach (var combat in new[] { false, true })
                {
                    var choices = combat ? order[split..] : order[..split];
                    if (choices.Length == 0) continue;
                    if (combat)
                    {
                        ImGui.Spacing();
                        ImGui.Separator();
                        ImGui.TextUnformatted(table == "PvP records" ? "Combat scores" : table is "Your Jobs" or "Duty Analysis" ? "Your PvP stats" : "PvP");
                    }
                    var count = SettingsChoiceColumns(choices.Select(index => ColumnChoiceLabel(table, columns[index], statistics) + " *"));
                    if (!ImGui.BeginTable(combat ? "CombatColumnChoices" : "GeneralColumnChoices", count, ImGuiTableFlags.SizingStretchSame)) continue;
                    try
                    {
                        foreach (var index in choices)
                        {
                            ImGui.TableNextColumn();
                            DrawColumnChoice(table, tables, index, statistics);
                        }
                    }
                    finally { ImGui.EndTable(); }
                }
            }
            finally { ImGui.PopID(); }
            if (fixedSection != null)
            {
                ImGui.Spacing();
                if (ImGui.SmallButton("Reset columns"))
                    ResetColumns();
                if (contextual && ImGui.IsItemHovered())
                    ImGui.SetTooltip("Reset visibility and order for this section across all activities.");
            }
        }
    }
}
