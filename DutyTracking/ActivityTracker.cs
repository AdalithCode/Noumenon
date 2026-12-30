using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Noumenon.Storage;

namespace Noumenon.DutyTracking;

internal sealed class ActivityTracker : IDisposable
{
    private readonly Configuration config;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly ICondition flags;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly DutyTrackerService duties;
    private readonly IPluginLog log;
    private readonly string folder;
    private readonly CommendationObserver rewards = new();
    private ActivityStore? store;
    private string? name;
    private uint home;
    private long next;
    private bool jumping;
    private bool housingFailed;

    private unsafe ActivityPlace WithHousing(ActivityPlace place)
    {
        if (housingFailed || place.InDuty) return place;
        try
        {
            var manager = FFXIVClientStructs.FFXIV.Client.Game.HousingManager.Instance();
            if (manager == null || manager->CurrentTerritory == null) return place;
            if ((void*)manager->CurrentTerritory == manager->IndoorTerritory)
                return place with { Indoors = true };
            if (!config.TrackHousingWards || (void*)manager->CurrentTerritory != manager->OutdoorTerritory)
                return place;
            var ward = manager->GetCurrentWard();
            var division = manager->GetCurrentDivision();
            if (ward >= 0 && division is 1 or 2)
                return place with { Ward = ward + 1, Division = division };
        }
        catch (Exception ex)
        {
            housingFailed = true;
            log.Warning(ex, "Housing details unavailable. Continuing personal tracking.");
        }
        return place;
    }
    private IdleDetector idle;
    private bool inputFailed;
    private bool? inputSinceSample;
    public long? InactiveMs => idle.Available ? idle.InactiveMs : null;

    // Latch brief input between one-second samples. No keys or text are saved.
    private unsafe bool? ReadGameInput()
    {
        if (inputFailed) return null;
        try
        {
            var input = FFXIVClientStructs.FFXIV.Client.UI.UIInputData.Instance();
            if (input == null) return null;
            ref var mouse = ref input->CursorInputs;
            if (mouse.IsGameWindowFocused && (input->KeyboardInputsChanged ||
                mouse.DeltaX != 0 || mouse.DeltaY != 0 || mouse.MouseWheel != 0 ||
                mouse.MouseButtonPressedFlags != 0 || mouse.MouseButtonReleasedFlags != 0))
                return true;
            ref var pad = ref input->GamepadInputs;
            return input->GamepadInputsButtonsChanged || input->GamepadInputs2ButtonsChanged ||
                pad.LeftStickX is < -20 or > 20 || pad.LeftStickY is < -20 or > 20 ||
                pad.RightStickX is < -20 or > 20 || pad.RightStickY is < -20 or > 20;
        }
        catch (Exception ex)
        {
            inputFailed = true;
            log.Warning(ex, "Game input unavailable. Using the game's AFK status.");
            return null;
        }
    }

    public ActivityClock? Clock { get; private set; }
    public int Samples { get; private set; }
    public double TotalMs { get; private set; }
    public double PeakMs { get; private set; }
    public long Allocated { get; private set; }
    public bool Failed { get; private set; }

    public ActivityTracker(Configuration config, IFramework framework, IClientState client, ICondition flags,
        IPlayerState player, IObjectTable objects, DutyTrackerService duties, IPluginLog log, string folder)
    {
        this.config = config;
        this.framework = framework;
        this.client = client;
        this.flags = flags;
        this.player = player;
        this.objects = objects;
        this.duties = duties;
        this.log = log;
        this.folder = folder;
        flags.ConditionChange += OnCondition;
        framework.Update += Update;
    }

    private void OnCondition(ConditionFlag flag, bool value)
    {
        if (flag is not (ConditionFlag.Jumping or ConditionFlag.Jumping61) || Clock == null ||
            Failed || !config.TrackPersonalActivity) return;
        try
        {
            if (value && !jumping) Clock.Jump();
            jumping = value || flags[ConditionFlag.Jumping] || flags[ConditionFlag.Jumping61];
        }
        catch (Exception ex) { Fail(ex); }
    }

    public int? Received(DutyRecord run) =>
        store?.Received(run.Timestamp.ToUniversalTime().Ticks, run.RecorderName);

    private long? missingSince;

    private void MissingPlayer(long now)
    {
        if (Clock == null) return;
        missingSince ??= now;
        if (now - missingSince >= 5000) End("unavailable");
    }

    private void End(string reason)
    {
        missingSince = null;
        var old = Clock;
        Clock = null;
        name = null;
        jumping = false;
        idle = default;
        inputSinceSample = null;
        rewards.Reset();
        old?.Finish(reason);
    }

    private void Fail(Exception ex)
    {
        Failed = true;
        Clock = null;
        log.Error(ex, "Personal tracking stopped. Duty tracking is unaffected.");
    }

    private Task? maintenance;
    public bool Busy => maintenance != null;
    public string? BackupMessage { get; private set; }
    public bool WeeklyFailed => store?.BackupError != null;

    public string[] AvailableBackups()
    {
        try { return ActivityStore.ListBackups(folder); }
        catch (Exception ex)
        {
            log.Error(ex, "Could not list personal backups.");
            BackupMessage = "Couldn't list personal backups. Check /xllog.";
            return [];
        }
    }

    private ActivityClock? savedClock;
    private (string Name, uint Home)? savedCharacter;

    public (string Name, uint Home)? CurrentCharacter =>
        player is { IsLoaded: true } && player.HomeWorld.RowId != 0 && !string.IsNullOrEmpty(player.CharacterName)
            ? (player.CharacterName, player.HomeWorld.RowId) : null;

    public ActivityClock? SavedClock()
    {
        if (Busy || Clock != null || CurrentCharacter is not { } character) return null;
        if (savedCharacter != character)
        {
            savedCharacter = character;
            savedClock = File.Exists(Path.Combine(folder, "activity.sqlite"))
                ? new ActivityClock(new ActivityStore(folder, readOnly: true), character.Name, character.Home)
                : null;
        }
        return savedClock;
    }

    public void StartBackup(string? restore = null) => StartMaintenance(() =>
    {
        ActivityStore.Maintain(folder, restore);
        return restore == null ? "Personal backup saved in activity-backups." : "Personal activity restored.";
    }, restoring: restore != null);

    public void ClearActivity((string Name, uint Home)? target)
    {
        if (config.AnonymousMode || !duties.CanRestoreHistory || (target != null && target != CurrentCharacter)) return;
        StartMaintenance(() => ActivityStore.ClearActivity(folder, target)
            ? "Personal activity cleared. A safety copy is in activity-backups."
            : "No personal activity to clear.");
    }

    private void StartMaintenance(Func<string>? action, bool restoring = false)
    {
        if (Busy || config.TrackPersonalActivity || !config.StorageAvailable) return;
        savedClock = null;
        savedCharacter = null;
        try { End("disabled"); }
        catch (Exception ex) { Fail(ex); return; }
        var old = store;
        store = null;
        BackupMessage = null;
        maintenance = Task.Run(() =>
        {
            try
            {
                old?.Dispose();
                // After a reported failure, allow explicit maintenance on the last saved database.
                if (!restoring && old?.Failure is { } failure && (action == null || !Failed)) throw failure;
                BackupMessage = action?.Invoke();
                Failed = false;
            }
            catch (Exception ex)
            {
                if (action == null || old?.Failure != null) Failed = true;
                log.Error(ex, "Personal activity maintenance failed.");
                BackupMessage = "Couldn't finish. Check that personal activity has been saved and see /xllog.";
            }
        });
    }

    private void Update(IFramework _)
    {
        if (maintenance is { IsCompleted: false }) return;
        maintenance = null;
        if (Failed) return;
        try
        {
            if (store?.Failure is { } error) { Fail(error); return; }
            if (!config.TrackPersonalActivity || !config.StorageAvailable)
            {
                if (!config.TrackPersonalActivity && config.StorageAvailable && store != null) StartMaintenance(null);
                else if (Clock != null) End("disabled");
                return;
            }
            var now = Environment.TickCount64;
            if (Clock != null && inputSinceSample != true) inputSinceSample = ReadGameInput();
            if (now < next) return;
            var input = inputSinceSample;
            inputSinceSample = null;
            next = now + 1000;
            var utc = DateTime.UtcNow.Ticks;
            if (!client.IsLoggedIn)
            {
                End("logout");
                return;
            }
            if (flags[ConditionFlag.BetweenAreas] || flags[ConditionFlag.BetweenAreas51])
            {
                missingSince = null;
                idle = default;
                Clock?.Sample(now, utc, default, default);
                return;
            }
            if (!player.IsLoaded || objects.LocalPlayer is not { } local)
            {
                MissingPlayer(now);
                return;
            }
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var world = player.CurrentWorld.RowId;
            var job = local.ClassJob.RowId;
            var territory = client.TerritoryType;
            var origin = player.HomeWorld.RowId;
            var character = player.CharacterName;
            if (territory == 0 || job == 0 || world == 0 || origin == 0 || string.IsNullOrWhiteSpace(character))
            {
                MissingPlayer(now);
                return;
            }
            missingSince = null;
            if (name != character || home != origin)
            {
                End("character");
                name = character;
                home = origin;
                store ??= new ActivityStore(folder);
                savedCharacter = null;
                savedClock = null;
                Clock = new ActivityClock(store, character, origin);
            }

            var inDuty = flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] ||
                flags[ConditionFlag.BoundByDuty95] || duties.ActiveDuty != null;
            var place = WithHousing(new ActivityPlace(territory, world, job, inDuty,
                DutyId: duties.ActiveDuty?.ContentFinderConditionId, QueuedRoulette: duties.QueuedRoulette));
            var sprint = false;
            var food = 0f;
            foreach (var status in local.StatusList)
            {
                if (status?.StatusId == 50) sprint = true;
                if (status?.StatusId == 48) food = Math.Max(food, status.RemainingTime);
            }
            var travel = local.IsCasting ? (local.CastActionType, local.CastActionId) switch
            {
                (1, 5) or (5, 7) => 5, // Teleport
                (1, 6) or (5, 8) => 6, // Return
                _ => 0
            } : 0;
            var gpose = client.IsGPosing;
            var cutscene = !gpose &&
                (flags[ConditionFlag.OccupiedInCutSceneEvent] || flags[ConditionFlag.WatchingCutscene78]);
            var away = idle.Sample(now, input ?? ReadGameInput(), player.IsAwayFromKeyboard, cutscene, local.Position);
            var state = new ActivityState(away, flags[ConditionFlag.InCombat],
                flags[ConditionFlag.Crafting], flags[ConditionFlag.Gathering], flags[ConditionFlag.Fishing],
                flags[ConditionFlag.Mounted], flags[ConditionFlag.InFlight], duties.WaitingInQueue,
                cutscene,
                flags[ConditionFlag.OccupiedSummoningBell], local.IsDead, sprint, local.Position,
                local.CurrentMount?.RowId ?? 0, local.CurrentMinion?.RowId ?? 0, food, travel,
                flags[ConditionFlag.RidingPillion] || flags[ConditionFlag.UsingChocoboTaxi], GPose: gpose);
            var reward = rewards.Sample(duties.ActiveDuty, (int)player.PlayerCommendations, now);
            if (reward != null) log.Debug($"Observed {reward.Value.Received} commendations for a duty.");
            Clock!.Sample(now, utc, place, state, reward);
            var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Samples++;
            Allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            TotalMs += elapsed;
            PeakMs = Math.Max(PeakMs, elapsed);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private bool stopped;
    public void StopSampling()
    {
        if (stopped) return;
        stopped = true;
        framework.Update -= Update;
        flags.ConditionChange -= OnCondition;
        End("unload");
    }

    public void Dispose()
    {
        try { StopSampling(); }
        finally
        {
            maintenance?.GetAwaiter().GetResult();
            store?.Dispose();
            if (!Failed && store?.Failure is { } error) Fail(error);
        }
    }
}
