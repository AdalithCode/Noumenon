namespace Noumenon.DutyTracking;

public enum DutyPullOutcome { InProgress, CombatEnded, Wipe, Reset, DutyCompleted, DutyLeft, Interrupted }

public sealed record DutyPull(int Number, TimeSpan? Started, TimeSpan? Ended = null,
    DutyPullOutcome Outcome = DutyPullOutcome.InProgress)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public BossHpSample? Boss { get; init; }
}

public sealed record BossHpSample(uint BaseId, uint NameId, string Name, uint Hp, uint MaxHp, TimeSpan ObservedAt);
