namespace Noumenon.DutyTracking
{
    [Flags]
    public enum DutyOptions
    {
        None = 0,
        Unrestricted = 1,
        LevelSync = 2,
        MinimumItemLevel = 4,
        SilenceEcho = 8,
        LimitedLeveling = 16
    }

    public readonly record struct FrontlineSpawn(int X, int Z);

    public class DutyRecord
    {
        public DateTime Timestamp { get; set; } = DateTime.Now;
        public DateTime? CheckpointUtc { get; set; }
        // Other players at queue pop. Null means no confirmed snapshot.
        public int? PremadeCount { get; set; }
        // Zero means a confirmed regular registration. Null means the source wasn't observed.
        public byte? QueueRouletteId { get; set; }
        public uint? QueuedJobId { get; set; }
        public long? QueueStartUnix { get; set; }
        public int? QueueWaitSeconds { get; set; }
        public DutyOptions? QueueOptions { get; set; }
        public byte? QueueLootRule { get; set; }
        public bool? HasNpcHelpers { get; set; }
        public FrontlineSpawn? Spawn { get; set; }
        public bool? IsTrust { get; set; }
        public long? InProgressStartUnix { get; set; }

        internal string? WorqorSpawn()
        {
            if (!MatchesDuty(1080, "Worqor Chirteh (Triumph)") ||
                string.IsNullOrWhiteSpace(RecorderName) || string.IsNullOrWhiteSpace(RecorderWorld))
                return null;

            // Only this map has a confirmed fixed layout. Keep the measured position separate.
            string? team = null;
            foreach (var player in Party)
            {
                if (player.Name != RecorderName || player.World != RecorderWorld || string.IsNullOrEmpty(player.PvPTeam))
                    continue;
                if (team != null && team != player.PvPTeam) return null;
                team = player.PvPTeam;
            }

            return team switch
            {
                "Maelstrom" => "Northwest",
                "Adders" => "Northeast",
                "Flames" => "South",
                _ => null
            };
        }

        internal TimeSpan? TimeBeforeJoining()
        {
            if (!JoinedInProgress || InProgressStartUnix is not > 0) return null;
            var seconds = new DateTimeOffset(Timestamp.ToUniversalTime()).ToUnixTimeSeconds() - InProgressStartUnix.Value;
            return seconds is >= 0 and < 86400 ? TimeSpan.FromSeconds(seconds) : null;
        }
        public uint? ContentFinderConditionId { get; set; }

        internal bool MatchesDuty(uint? id, string name) =>
            ContentFinderConditionId is > 0 && id is > 0
                ? ContentFinderConditionId == id
                : string.Equals(DutyName, name, StringComparison.OrdinalIgnoreCase);

        public string DutyName { get; set; } = string.Empty;
        public string DutyType { get; set; } = string.Empty;
        public bool JoinedInProgress { get; set; }
        public int WipeCount { get; set; }
        public int LalafellCount { get; set; }
        public bool Completed { get; set; }
        public string PlayerJob { get; set; } = string.Empty;
        public string RecorderName { get; set; } = string.Empty;
        public string RecorderWorld { get; set; } = string.Empty;
        public TimeSpan TimeInDuty { get; set; }
        public List<PartyMemberSnapshot> Party { get; set; } = new();
        public List<DeathTimestamp> DeathTimestamps { get; set; } = new();
        public bool DeathTimestampsRecorded { get; set; }
        public List<DutyPull> Pulls { get; set; } = new();
        public bool PullsRecorded { get; set; }
        public string Note { get; set; } = string.Empty;
        public bool IsFavorite { get; set; }
        public int? PvPDeaths { get; set; }
        public bool? PvPRosterComplete { get; set; }
        public bool TrackPvpEnemies { get; set; } = true;
        public int? PvPPlacement { get; set; }
        public bool PvPCombatStatsComplete { get; set; }
        public PvP.PvpMode PvPMode { get; set; }
        public bool PvPResultsComplete { get; set; }
        public bool PvPExtendedStatsComplete { get; set; }
        public bool PvPLookupFinished { get; set; }

        internal DutyPull? ActivePull => Pulls.LastOrDefault() is { Ended: null } pull ? pull : null;

        internal void ClosePull(TimeSpan elapsed, DutyPullOutcome outcome)
        {
            var pull = ActivePull;
            if (pull == null) return;
            var end = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
            if (pull.Started is { } start && end < start) end = start;
            foreach (var death in DeathTimestamps.Where(death => death.PullNumber == pull.Number))
                if (end < death.Elapsed) end = death.Elapsed;
            Pulls[^1] = pull with { Ended = end, Outcome = outcome };
        }
    }
}
