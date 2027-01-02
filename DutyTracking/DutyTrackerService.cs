using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Party;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Noumenon.DutyTracking
{
    public partial class DutyTrackerService : IDisposable
    {
        private readonly IClientState clientState;
        private readonly IDutyState dutyState;
        private readonly ICondition condition;
        private readonly IPartyList partyList;
        private readonly IObjectTable objectTable;
        private readonly IDataManager dataManager;
        private readonly IFramework framework;
        private readonly IPluginLog log;
        private readonly Configuration config;
        private readonly Func<bool> pvpStatsEnabled;
        private readonly Func<uint, DutyRecordingMode> readDutyMode;
        private bool currentStartedThisSession;
        private SpawnCapture? spawnCapture;

        private sealed class SpawnCapture
        {
            private FrontlineSpawn? first;
            private FrontlineSpawn? confirmed;
            public bool NeedsPosition => confirmed == null;
            private DateTime nextSample;

            public bool Due(DateTime now)
            {
                if (now < nextSample) return false;
                nextSample = now.AddSeconds(1);
                return true;
            }

            public bool Observe(DutyRecord run, TimeSpan elapsed, System.Numerics.Vector3 position)
            {
                if (run.Spawn != null || elapsed > TimeSpan.FromMinutes(3)) return false;
                if (confirmed == null)
                {
                    if (elapsed > TimeSpan.FromSeconds(30)) return false;
                    if (!float.IsFinite(position.X) || !float.IsFinite(position.Z) ||
                        Math.Abs(position.X) > 10000 || Math.Abs(position.Z) > 10000 ||
                        (position.X == 0 && position.Z == 0)) return true;

                    var point = new FrontlineSpawn((int)MathF.Round(position.X), (int)MathF.Round(position.Z));
                    if (first is not { } start || Math.Abs(start.X - point.X) > 12 || Math.Abs(start.Z - point.Z) > 12)
                    {
                        first = point;
                        return true;
                    }
                    confirmed = start;
                }

                // Without a queue signal the duty-start event can arrive after the countdown.
                if (run.JoinedInProgress) return true;
                run.Spawn = confirmed;
                return false;
            }
        }
        private static readonly TimeSpan InitialPartyRefreshPeriod = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan InitialPartyRefreshInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan PartyRefreshInterval = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan PvpPlayerRefreshInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan HistorySaveInterval = TimeSpan.FromSeconds(15);
        private DateTime nextPartyRefresh = DateTime.MinValue;
        private DateTime nextPvpPlayerRefresh = DateTime.MinValue;
        private DateTime nextHistorySave = DateTime.MinValue;
        private DutyRecord? current;
        private uint? deathTrackingTerritory;
        private bool pendingRestoreNeeded;
        private bool territoryCheckNeeded;
        private bool dutyStartedWhileWaiting;
        public DutyRecord? ActiveDuty => current;
        public uint? ActiveContentTypeId { get; private set; }
        private readonly Dictionary<string, bool> previousDeathStates = new();
        public bool Armed
        {
            get => config.StorageAvailable && config.RecordDuties;
            set
            {
                if (config.RecordDuties == value)
                    return;
                config.RecordDuties = value;
                config.Save();
            }
        }
        public bool PvpTrackingAvailable => pvpStatsEnabled();
        internal bool CanRestoreHistory => current == null && !pendingRestoreNeeded &&
            CanCheckDutyState() && !territoryCheckNeeded && !condition[ConditionFlag.BoundByDuty];

        public DutyTrackerService(
            IClientState clientState,
            IDutyState dutyState,
            ICondition condition,
            IPartyList partyList,
            IObjectTable objectTable,
            IDataManager dataManager,
            IFramework framework,
            IPluginLog log,
            Configuration config,
            Func<bool>? pvpStatsEnabled = null,
            Func<uint, DutyRecordingMode>? readDutyMode = null,
            IAgentLifecycle? agents = null)
        {
            this.clientState = clientState;
            this.dutyState = dutyState;
            this.condition = condition;
            this.partyList = partyList;
            this.objectTable = objectTable;
            this.dataManager = dataManager;
            this.framework = framework;
            this.log = log;
            this.config = config;
            this.pvpStatsEnabled = pvpStatsEnabled ?? (() => false);
            this.readDutyMode = readDutyMode ?? DutyRecordingModeReader.Read;

            WatchNpcRegistration(agents);
            this.clientState.TerritoryChanged += OnTerritoryChanged;
            this.dutyState.DutyStarted += OnDutyStarted;
            this.dutyState.DutyWiped += OnDutyWiped;
            this.dutyState.DutyRecommenced += OnDutyRecommenced;
            this.dutyState.DutyCompleted += OnDutyCompleted;
            this.framework.Update += OnFrameworkUpdate;
            pendingRestoreNeeded = config.StorageAvailable && config.History.PendingDuty != null;
            territoryCheckNeeded = pendingRestoreNeeded;
        }

        private void OnTerritoryChanged(uint territoryId)
        {
            if (!config.StorageAvailable)
                return;

            territoryCheckNeeded = true;
            if (territoryId == 0 || territoryId != clientState.TerritoryType || !CanCheckDutyState())
                return;
            territoryCheckNeeded = false;

            CheckCurrentTerritory();
            if (!pendingRestoreNeeded && !territoryCheckNeeded && dutyStartedWhileWaiting)
            {
                ApplyDutyStartFallback();
                dutyStartedWhileWaiting = false;
            }
        }

        private void CheckCurrentTerritory()
        {
            if (pendingRestoreNeeded)
            {
                RestorePendingDuty();
                if (pendingRestoreNeeded)
                    return;
            }

            var cfc = FindContentFinderCondition(clientState.TerritoryType, out var dutyId);
            var mode = cfc == null ? DutyRecordingMode.Standard : readDutyMode(clientState.TerritoryType);
            if (mode == DutyRecordingMode.Unavailable)
            {
                territoryCheckNeeded = true;
                return;
            }

            if (current != null)
            {
                var sameRecorder = IsRecordedByCurrentPlayer(current);
                if (sameRecorder && cfc != null && current.MatchesDuty(dutyId, cfc.Value.Name.ExtractText()))
                {
                    if (IsExcludedMode(mode))
                    {
                        StopExcludedDuty();
                        return;
                    }
                    ActiveContentTypeId = cfc.Value.ContentType.RowId;
                    deathTrackingTerritory = clientState.TerritoryType;
                    return;
                }

                if (sameRecorder)
                    FinalizeCurrent(completed: false);
                else
                    FinalizeInterruptedDuty();
            }

            if (cfc == null || !Armed || IsExcludedMode(mode) ||
                !DutyClassification.SupportedTypes.Any(type => type.Id == cfc.Value.ContentType.RowId))
                return;

            StartNewDuty(cfc.Value, dutyId, mode);
        }
        private void OnDutyStarted(IDutyStateEventArgs args)
        {
            if (territoryCheckNeeded || pendingRestoreNeeded)
            {
                dutyStartedWhileWaiting = true;
                OnTerritoryChanged(clientState.TerritoryType);
                return;
            }
            ApplyDutyStartFallback();
        }

        private void ApplyDutyStartFallback()
        {
            if (current != null && !joinStatusFromPop &&
                (currentStartedThisSession || CanCorrectRestoredStart(current)))
                current.JoinedInProgress = false;
        }

        private static bool CanCorrectRestoredStart(DutyRecord run) =>
            run.QueueOptions == null && run.QueueRouletteId == null && run.QueuedJobId == null &&
            run.QueueWaitSeconds == null && run.QueueLootRule == null && run.InProgressStartUnix == null;

        private void OnDutyWiped(IDutyStateEventArgs args)
        {
            if (current != null)
            {
                PrepareWipedPull();
                CaptureResetDeaths();
                current.WipeCount++;
                FinishWipedPull();
            }
        }

        private void OnDutyCompleted(IDutyStateEventArgs args)
        {
            dutyStartedWhileWaiting = false;
            if (current == null && pendingRestoreNeeded)
            {
                var pending = config.History.PendingDuty;
                var player = objectTable.LocalPlayer;
                if (pending == null || !clientState.IsLoggedIn || player == null || !player.IsValid() ||
                    player.HomeWorld.RowId == 0 || !player.HomeWorld.IsValid || !IsRecordedByCurrentPlayer(pending))
                    return;

                ContentFinderCondition? duty;
                uint? dutyId;
                if (args != null && args.ContentFinderCondition.IsValid && args.ContentFinderCondition.RowId != 0)
                {
                    duty = args.ContentFinderCondition.Value;
                    dutyId = duty.Value.RowId;
                }
                else
                    duty = FindContentFinderCondition(args?.TerritoryType.RowId ?? clientState.TerritoryType, out dutyId);
                if (duty == null || !pending.MatchesDuty(dutyId, duty.Value.Name.ExtractText()))
                    return;

                // Completion can arrive before the first safe frame restores this duty.
                current = pending;
                pendingRestoreNeeded = false;
                currentStartedThisSession = false;
                InterruptPullAtCheckpoint();
            }
            if (current != null && deathTrackingTerritory == clientState.TerritoryType && CanCheckDutyState() &&
                IsExcludedMode(readDutyMode(clientState.TerritoryType)))
            {
                StopExcludedDuty();
                return;
            }
            CaptureNearbyPvpPlayers();
            FinalizeCurrent(completed: true);
        }
        private void OnFrameworkUpdate(IFramework fw)
        {
            UpdateQueue();
            if (queuePartyDuty != null && queuePartyDuty != current) ClearPartyTrace();
            if (!config.StorageAvailable)
                return;

            if (!CanCheckDutyState())
            {
                rosterTimer.Reset();
                if (current != null || pendingRestoreNeeded)
                {
                    territoryCheckNeeded = true;
                    if (!clientState.IsLoggedIn)
                    {
                        previousDeathStates.Clear();
                        InterruptPullAtCheckpoint();
                    }
                    else
                        CaptureResetDeaths();
                }
                return;
            }

            if (pendingRestoreNeeded)
            {
                RestorePendingDuty();
                if (pendingRestoreNeeded)
                    return;

                if (current == null)
                    territoryCheckNeeded = true;
            }

            if (territoryCheckNeeded)
                OnTerritoryChanged(clientState.TerritoryType);

            if (territoryCheckNeeded)
                return;

            if (current == null)
                return;

            if (!condition[ConditionFlag.BoundByDuty])
                return;

            var mode = readDutyMode(clientState.TerritoryType);
            if (mode == DutyRecordingMode.Unavailable)
                return;
            if (IsExcludedMode(mode))
            {
                StopExcludedDuty();
                return;
            }

            if (mode == DutyRecordingMode.NpcParty && current.HasNpcHelpers != true)
                ConfirmNpcMode(current);

            if (current.DutyType == "PvP" && !PvpTrackingAvailable)
                return;

            if (objectTable.LocalPlayer is not { } localPlayer)
                return;

            var now = DateTime.UtcNow;
            if (spawnCapture != null && currentStartedThisSession && spawnCapture.Due(now) &&
                !spawnCapture.Observe(current, now - current.Timestamp.ToUniversalTime(),
                    spawnCapture.NeedsPosition ? localPlayer.Position : default))
            {
                spawnCapture = null;
                if (current.Spawn is { } spawn)
                    log.Information($"Frontline spawn | {current.DutyName} | X {spawn.X}, Z {spawn.Z}");
            }
            if (now >= nextPartyRefresh)
            {
                var refreshInterval =
                    now - current.Timestamp.ToUniversalTime() < InitialPartyRefreshPeriod
                        ? InitialPartyRefreshInterval
                        : PartyRefreshInterval;

                nextPartyRefresh = now + refreshInterval;
                PopulatePartyDetails();
            }
            if (current.DutyType == "PvP" && now >= nextPvpPlayerRefresh)
            {
                nextPvpPlayerRefresh = now + PvpPlayerRefreshInterval;
                CaptureNearbyPvpPlayers();
            }
            SampleRoster();
            UpdatePullState();
            UpdateDeathStates();
            if (now >= nextHistorySave)
            {
                nextHistorySave = now + HistorySaveInterval;
                current.CheckpointUtc = now;
                config.History.SavePending();
            }
        }
        private void RestorePendingDuty()
        {
            if (!pendingRestoreNeeded)
                return;

            if (!CanCheckDutyState())
                return;

            var cfc = FindContentFinderCondition(clientState.TerritoryType, out var dutyId);
            var mode = cfc == null ? DutyRecordingMode.Standard : readDutyMode(clientState.TerritoryType);
            if (mode == DutyRecordingMode.Unavailable)
                return;

            pendingRestoreNeeded = false;
            currentStartedThisSession = false;
            joinStatusFromPop = false;
            current = config.History.PendingDuty;
            if (current == null)
                return;

            var sameRecorder = IsRecordedByCurrentPlayer(current);
            if (sameRecorder && condition[ConditionFlag.BoundByDuty] && cfc != null &&
                current.MatchesDuty(dutyId, cfc.Value.Name.ExtractText()))
            {
                if (IsExcludedMode(mode))
                {
                    FinalizeInterruptedDuty();
                    return;
                }
                ActiveContentTypeId = cfc.Value.ContentType.RowId;
                deathTrackingTerritory = clientState.TerritoryType;
            }
            else
            {
                if (!sameRecorder)
                    log.Warning("Pending duty recorder does not match the logged-in character, or is unknown. Keeping it incomplete.");
                FinalizeInterruptedDuty();
                return;
            }

            log.Information($"Restored pending duty: {current.DutyName}");
            InterruptPullAtCheckpoint();
        }

        private bool CanCheckDutyState()
        {
            // Login and loading screens can report a temporary territory or player.
            if (!clientState.IsLoggedIn || clientState.TerritoryType == 0 ||
                condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
                return false;
            var player = objectTable.LocalPlayer;
            return player != null && !string.IsNullOrWhiteSpace(player.Name.TextValue) &&
                player.HomeWorld.RowId != 0;
        }

        private bool IsRecordedByCurrentPlayer(DutyRecord record)
        {
            var player = objectTable.LocalPlayer;
            return player != null && !string.IsNullOrWhiteSpace(record.RecorderName) &&
                !string.IsNullOrWhiteSpace(record.RecorderWorld) &&
                record.RecorderName == player.Name.TextValue &&
                record.RecorderWorld == player.HomeWorld.Value.Name.ExtractText();
        }

        private void FinalizeInterruptedDuty()
        {
            if (current == null)
                return;
            var checkpoint = current.CheckpointUtc;
            if (checkpoint == null)
            {
                checkpoint = current.Timestamp.ToUniversalTime() + current.TimeInDuty;
                log.Warning($"Pending duty {current.DutyName} has no checkpoint. Using its saved duration.");
            }
            log.Information($"Recovered incomplete duty: {current.DutyName}");
            FinalizeCurrent(completed: false, endedAtUtc: checkpoint);
        }
        private void StartNewDuty(ContentFinderCondition duty, uint? dutyId, DutyRecordingMode mode)
        {
            if (duty.ContentType.RowId == 6 && !PvpTrackingAvailable)
            {
                log.Warning("PvP recording is disabled until PvP Tracker is enabled.");
                return;
            }
            ActiveContentTypeId = duty.ContentType.RowId;
            currentStartedThisSession = true;
            var dutyName = CapitalizeFirstLetter(duty.Name.ExtractText());
            var dutyType = DutyClassification.NormalizeType(duty.ContentType.Value.Name.ExtractText());

            if (DutyClassification.NamedType(dutyName) is { } namedType)
                dutyType = namedType;
            else if (dutyName.Contains("Savage"))
                dutyType = "Savage Raids";
            else if (dutyName.Contains("(Extreme)") ||
                     dutyName.Contains("The Minstrel's Ballad:"))
                dutyType = "Extreme Trials";
            else if (duty.AllianceRoulette)
                dutyType = "Alliance Raids";

            var localPlayer = objectTable.LocalPlayer;
            current = new DutyRecord
            {
                ContentFinderConditionId = dutyId,
                HasNpcHelpers = mode == DutyRecordingMode.NpcParty,
                DutyName = dutyName,
                DutyType = dutyType,
                DeathTimestampsRecorded = dutyType != "PvP",
                PullsRecorded = dutyType != "PvP",
                PvPRosterComplete = dutyType == "PvP" ? false : null,
                TrackPvpEnemies = config.TrackPvpEnemies,
                RecorderName = localPlayer?.Name.TextValue ?? string.Empty,
                RecorderWorld = localPlayer?.HomeWorld.Value.Name.ExtractText() ?? string.Empty,
                JoinedInProgress = true,
                CheckpointUtc = DateTime.UtcNow
            };
            if (current.HasNpcHelpers == true)
                ConfirmNpcMode(current);
            ApplyAcceptedQueue();
            current.PvPMode = DutyClassification.Mode(current);
            spawnCapture = current.PvPMode == PvP.PvpMode.Frontline && !(joinStatusFromPop && current.JoinedInProgress)
                ? new SpawnCapture() : null;
            ResetPullTracking();

            deathTrackingTerritory = clientState.TerritoryType;
            previousDeathStates.Clear();
            nextPartyRefresh = DateTime.MinValue;
            nextPvpPlayerRefresh = DateTime.MinValue;
            config.History.PendingDuty = current;
            config.History.SaveActiveDuty();
        }

        private static bool IsExcludedMode(DutyRecordingMode mode) =>
            mode == DutyRecordingMode.Explorer;

        private void StopExcludedDuty()
        {
            if (!currentStartedThisSession)
            {
                FinalizeInterruptedDuty();
                return;
            }
            // Mode flags can arrive after entry. Drop only this visit's new pending record.
            current = null;
            config.History.PendingDuty = null;
            deathTrackingTerritory = null;
            ActiveContentTypeId = null;
            previousDeathStates.Clear();
            dutyStartedWhileWaiting = false;
            territoryCheckNeeded = false;
            config.History.SaveActiveDuty();
        }

        private void FinalizeCurrent(bool completed, DateTime? endedAtUtc = null)
        {
            if (current == null)
                return;

            rosterTimer.Reset();
            npcRegistration = null;
            current.Completed = completed;
            var end = (endedAtUtc ?? DateTime.UtcNow).ToUniversalTime();
            current.ClosePull(DutyElapsed(end), completed ? DutyPullOutcome.DutyCompleted :
                endedAtUtc.HasValue ? DutyPullOutcome.Interrupted : DutyPullOutcome.DutyLeft);
            var duration = end - current.Timestamp.ToUniversalTime();
            current.TimeInDuty = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;

            config.History.Records.Add(current);
            config.History.PendingDuty = null;
            config.History.SaveAppendedDuty();

            current = null;
            deathTrackingTerritory = null;
            ActiveContentTypeId = null;
            territoryCheckNeeded = false;

            previousDeathStates.Clear();
        }
        private readonly RosterTimer rosterTimer = new();

        private void SampleRoster()
        {
            var now = Environment.TickCount64;
            if (!rosterTimer.Due(now) || current == null) return;

            if (FindPlayerSnapshot(current.RecorderName, current.RecorderWorld) is { } self)
                rosterTimer.Include(self);
            foreach (var member in partyList)
                ObserveRosterMember(member);
            if (partyList.IsAlliance)
                for (var i = 0; i < AllianceSlotCount; i++)
                    if (GetAllianceMember(i) is { } member)
                        ObserveRosterMember(member);
            rosterTimer.CommitSample(now);
        }

        private void ObserveRosterMember(IPartyMember member)
        {
            if (!member.World.IsValid || member.World.RowId == 0) return;
            var name = member.Name.TextValue;
            if (string.IsNullOrWhiteSpace(name)) return;
            var world = member.World.Value.Name.ExtractText();
            var snapshot = FindPlayerSnapshot(name, world);
            if (snapshot == null)
            {
                ProcessPartyMember(member);
                snapshot = FindPlayerSnapshot(name, world);
            }
            if (snapshot != null) rosterTimer.Include(snapshot);
        }

        private void PopulatePartyDetails()
        {
            if (current == null)
                return;

            var localPlayer = objectTable.LocalPlayer;
            if (localPlayer == null)
                return;

            var localPlayerName = localPlayer.Name.TextValue;

            var lineup = new HashSet<(string Name, string World)>();
            foreach (var member in partyList)
            {
                var name = member.Name.TextValue;
                if (!string.IsNullOrWhiteSpace(name) && member.World.IsValid)
                    lineup.Add((name, member.World.Value.Name.ExtractText()));
                if (string.IsNullOrWhiteSpace(name) ||
                    (name == localPlayerName &&
                     member.World.RowId == localPlayer.HomeWorld.RowId))
                    continue;

                ProcessPartyMember(member);
            }

            if (partyList.IsAlliance)
            {
                for (int i = 0; i < AllianceSlotCount; i++)
                {
                    var member = GetAllianceMember(i);
                    if (member == null)
                        continue;
                    ProcessPartyMember(member);
                }
            }

            var localPlayerJob = localPlayer.ClassJob.Value.Abbreviation.ExtractText();
            var localPlayerWorld = localPlayer.HomeWorld.Value.Name.ExtractText();
            if (string.IsNullOrEmpty(current.RecorderName) || string.IsNullOrEmpty(current.RecorderWorld))
            {
                current.RecorderName = localPlayerName;
                current.RecorderWorld = localPlayerWorld;
            }
            var localPlayerRace = RaceIdToName(localPlayer.Customize[(int)CustomizeIndex.Race]);
            var localPlayerGender = GenderIdToName(localPlayer.Customize[(int)CustomizeIndex.Gender]);
            var localPlayerStatus = localPlayer.OnlineStatus.Value.Name.ExtractText();
            ProcessPlayer(localPlayerName, localPlayerJob, localPlayerRace, localPlayerGender, localPlayerWorld, localPlayerStatus);
            lineup.Add((localPlayerName, localPlayerWorld));
            UpdatePartyLineup(current, lineup);
            MarkPvpTeammate(localPlayerName, localPlayerWorld);

            current.LalafellCount = current.Party.Count(x =>
                x.Race == "Lalafell" && (x.Name != localPlayerName || x.World != localPlayerWorld));
        }

        private static void UpdatePartyLineup(DutyRecord duty, HashSet<(string Name, string World)> lineup)
        {
            if (duty.DutyType is "PvP" or "Alliance Raids" || lineup.Count is not (4 or 8)) return;
            if (lineup.Count == 4 && duty.DutyType != "Dungeons" && duty.Party.Count > 4 &&
                duty.Party.Count(player => player.InPartyLineup == true) != 4) return;
            if (duty.Party.Count(player => lineup.Contains((player.Name, player.World))) != lineup.Count) return;
            foreach (var player in duty.Party)
                player.InPartyLineup = lineup.Contains((player.Name, player.World));
        }

        private void CaptureNearbyPvpPlayers()
        {
            if (current?.DutyType != "PvP" || !PvpTrackingAvailable || pendingRestoreNeeded || territoryCheckNeeded || !CanCheckDutyState() ||
                !condition[ConditionFlag.BoundByDuty] || !IsRecordedByCurrentPlayer(current))
                return;

            foreach (var player in objectTable.OfType<IPlayerCharacter>())
            {
                if (!player.IsValid() || player.HomeWorld.RowId == 0 || !player.HomeWorld.IsValid ||
                    player.ClassJob.RowId == 0 || !player.ClassJob.IsValid)
                    continue;

                var name = player.Name.TextValue.Trim();
                var job = player.ClassJob.Value;
                // PvP can hide identities behind initials or job names. Don't invent a roster entry for those.
                if (!CanIdentifyPvpPlayer(name, job.Name.ExtractText(), job.NameEnglish.ToString()))
                    continue;
                var world = player.HomeWorld.Value.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(world))
                    continue;

                var self = name == current.RecorderName && world == current.RecorderWorld;
                var flags = player.StatusFlags;
                bool? enemy = self || (flags & (StatusFlags.PartyMember | StatusFlags.AllianceMember)) != 0
                    ? false : (flags & StatusFlags.Hostile) != 0 ? true : null;
                if (!current.TrackPvpEnemies && enemy != false)
                    continue;

                var customize = player.Customize;
                if (customize.Length <= Math.Max((int)CustomizeIndex.Race, (int)CustomizeIndex.Gender))
                    continue;
                var race = RaceIdToName(customize[(int)CustomizeIndex.Race]);
                var gender = race == "Unknown" ? "Unknown" : GenderIdToName(customize[(int)CustomizeIndex.Gender]);
                var status = player.OnlineStatus.IsValid ? player.OnlineStatus.Value.Name.ExtractText() : "Unknown";
                if (string.IsNullOrWhiteSpace(status))
                    status = "Unknown";
                ProcessPlayer(name, job.Abbreviation.ExtractText(), race, gender, world, status);
                if (enemy.HasValue)
                    FindPlayerSnapshot(name, world)!.PvPIsEnemy = enemy;
            }

            current.LalafellCount = current.Party.Count(player => player.Race == "Lalafell" &&
                (player.Name != current.RecorderName || player.World != current.RecorderWorld));
        }

        private static bool CanIdentifyPvpPlayer(string name, string jobName, string englishJobName) =>
            !string.IsNullOrWhiteSpace(name) && name.IndexOf(' ') > 0 && !name.Contains('.') && !name.Any(char.IsDigit) &&
            !string.Equals(name, jobName, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(name, englishJobName, StringComparison.OrdinalIgnoreCase);

        internal const int AllianceSlotCount = 20;

        internal IPartyMember? GetAllianceMember(int slot)
        {
            var address = partyList.GetAllianceMemberAddress(slot);
            if (address == nint.Zero)
                return null;

            var member = partyList.CreateAllianceMemberReference(address);
            return member != null && member.ContentId != 0 && member.World.IsValid && member.World.RowId != 0
                ? member : null;
        }

        private void ProcessPartyMember(IPartyMember member)
        {
            var gameObject = member.GameObject;
            if (gameObject == null) return;
            var name = member.Name.TextValue;
            if (string.IsNullOrWhiteSpace(name) || !member.World.IsValid || member.World.RowId == 0)
                return;

            var race = "Unknown";
            var gender = "Unknown";
            var status = "Unknown";
            var job = member.ClassJob.IsValid ? member.ClassJob.Value.Abbreviation.ExtractText() : "Unknown";
            var world = member.World.Value.Name.ExtractText();
            if (gameObject is ICharacter character)
            {
                race = RaceIdToName(character.Customize[(int)CustomizeIndex.Race]);
                gender = GenderIdToName(character.Customize[(int)CustomizeIndex.Gender]);
                if (character.OnlineStatus.IsValid)
                    status = character.OnlineStatus.Value.Name.ExtractText();
            }

            ProcessPlayer(name, job, race, gender, world, status);
            MarkQueuedTeammate((ulong)member.ContentId, name, world);
            MarkPvpTeammate(name, world);
        }

        private void MarkPvpTeammate(string name, string world)
        {
            if (current?.DutyType == "PvP" && FindPlayerSnapshot(name, world) is { } snapshot)
                snapshot.PvPIsEnemy = false;
        }

        private void ProcessPlayer(string name, string job, string race, string gender, string world, string status)
        {
            status = NormalizePlayerStatus(status);
            var duty = current!;
            var recorder = name == duty.RecorderName && world == duty.RecorderWorld;
            if (recorder && (string.IsNullOrWhiteSpace(job) || job == "Unknown"))
                job = duty.PlayerJob;
            var snapshot = FindPlayerSnapshot(name, world);
            if (snapshot == null)
            {
                snapshot = new PartyMemberSnapshot
                {
                    Name = name,
                    Job = job,
                    Race = race,
                    Gender = gender,
                    World = world,
                    Status = status,
                    DeathCount = 0
                };
                duty.Party.Add(snapshot);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(job) && job != "Unknown")
                    snapshot.Job = job;
                snapshot.Race = UpdateIfUnknown(snapshot.Race, race);
                snapshot.Gender = UpdateIfUnknown(snapshot.Gender, gender);
                snapshot.Status = UpdateIfUnknown(snapshot.Status, status);
            }
            if (recorder)
                duty.PlayerJob = snapshot.Job;
        }


        private void CaptureResetDeaths()
        {
            // A wipe can start loading on the same frame that the players die.
            if (current == null || pendingRestoreNeeded || !clientState.IsLoggedIn ||
                deathTrackingTerritory != clientState.TerritoryType ||
                !condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
                !condition[ConditionFlag.BoundByDuty] ||
                (current.DutyType == "PvP" && !PvpTrackingAvailable))
                return;

            var player = objectTable.LocalPlayer;
            if (player == null || !player.IsValid() || player.HomeWorld.RowId == 0 || !player.HomeWorld.IsValid ||
                !IsRecordedByCurrentPlayer(current))
                return;

            UpdateDeathStates();
        }

        private void UpdateDeathStates()
        {
            if (current == null)
                return;

            var localPlayer = objectTable.LocalPlayer;
            if (localPlayer == null)
                return;

            var localPlayerName = localPlayer.Name.TextValue;

            foreach (var member in partyList)
            {
                var name = member.Name.TextValue;

                if (string.IsNullOrWhiteSpace(name) ||
                    (name == localPlayerName &&
                     member.World.RowId == localPlayer.HomeWorld.RowId) ||
                    member.GameObject == null)
                    continue;

                var world = member.World.Value.Name.ExtractText();
                UpdatePlayerDeath(name, world, member.GameObject.IsDead);
            }

            if (partyList.IsAlliance)
            {
                for (int i = 0; i < AllianceSlotCount; i++)
                {
                    var member = GetAllianceMember(i);
                    if (member?.GameObject == null)
                        continue;

                    var name = member.Name.TextValue;
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    var world = member.World.Value.Name.ExtractText();
                    UpdatePlayerDeath(name, world, member.GameObject.IsDead);
                }
            }

            var localWorld = localPlayer.HomeWorld.Value.Name.ExtractText();

            UpdatePlayerDeath(localPlayerName, localWorld, localPlayer.IsDead);
        }
        private void UpdatePlayerDeath(string name, string world, bool isDead)
        {
            var snapshot = FindPlayerSnapshot(name, world);
            if (snapshot != null)
                TrackDeath(snapshot, $"{name}@{world}", isDead);
        }

        private PartyMemberSnapshot? FindPlayerSnapshot(string name, string world) =>
            current!.Party.Find(player => player.Name == name && player.World == world);

        private void TrackDeath(PartyMemberSnapshot snapshot, string playerKey, bool isDead)
        {
            if (isDead &&
                previousDeathStates.TryGetValue(playerKey, out var wasDead) &&
                !wasDead)
            {
                snapshot.DeathCount++;
                if (current is { DutyType: not "PvP" })
                {
                    var now = DateTime.UtcNow;
                    var elapsed = DutyElapsed(now);
                    var pullNumber = PullForDeath(elapsed);
                    current.DeathTimestamps.Add(new DeathTimestamp(
                        elapsed, snapshot.Name, snapshot.World) { PullNumber = pullNumber });
                    current.CheckpointUtc = now;
                }
            }

            previousDeathStates[playerKey] = isDead;
        }

        private static string NormalizePlayerStatus(string status)
        {
            return status switch
            {
                "New Adventurer" => "Sprout",
                "Party Leader" => "Party Member",
                "Viewing Cutscene" => "Unknown",
                _ => status
            };
        }
        private static string UpdateIfUnknown(string existing, string incoming)
        {
            if (string.IsNullOrWhiteSpace(existing) || existing == "Unknown")
            {
                if (!string.IsNullOrWhiteSpace(incoming) && incoming != "Unknown")
                    return incoming;
            }
            return existing;
        }

        private static string RaceIdToName(byte raceId) => raceId switch
        {
            1 => "Hyur",
            2 => "Elezen",
            3 => "Lalafell",
            4 => "Miqo'te",
            5 => "Roegadyn",
            6 => "Au Ra",
            7 => "Hrothgar",
            8 => "Viera",
            _ => "Unknown",
        };

        private static string GenderIdToName(byte genderId) => genderId switch
        {
            0 => "Male",
            1 => "Female",
            _ => "Unknown",
        };

        private ContentFinderCondition? FindContentFinderCondition(uint territoryId, out uint? dutyId)
        {
            var active = dutyState.ContentFinderCondition;
            if (active.RowId != 0 && active.IsValid && active.Value.TerritoryType.RowId == territoryId &&
                active.Value.Name.ExtractText().Length > 0)
            {
                dutyId = active.RowId;
                return active.Value;
            }

            dutyId = null;
            ContentFinderCondition? match = null;
            foreach (var row in dataManager.GetExcelSheet<ContentFinderCondition>())
            {
                if (row.RowId == 0 || row.TerritoryType.RowId != territoryId || row.Name.ExtractText().Length == 0)
                    continue;
                if (match != null)
                    return match; // Shared territory. Keep the old name fallback without assigning an ID.
                match = row;
            }
            dutyId = match?.RowId;
            return match;
        }

        private static string CapitalizeFirstLetter(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            return char.ToUpperInvariant(value[0]) +
                   value.Substring(1);
        }
        public void Dispose()
        {
            agents?.UnregisterListener(OnNpcEvent);
            this.clientState.TerritoryChanged -= OnTerritoryChanged;
            this.dutyState.DutyStarted -= OnDutyStarted;
            this.dutyState.DutyWiped -= OnDutyWiped;
            this.dutyState.DutyRecommenced -= OnDutyRecommenced;
            this.dutyState.DutyCompleted -= OnDutyCompleted;
            this.framework.Update -= OnFrameworkUpdate;
        }
    }
}
