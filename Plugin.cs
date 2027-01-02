using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Noumenon.DutyTracking;
using Noumenon.PvP;
using Noumenon.Storage;

namespace Noumenon
{
    public sealed class Plugin : IDalamudPlugin
    {
        public string Name => "Noumenon";
        private static readonly string[] CommandNames = ["/noumenon", "/nom", "/lastduty"];
        private readonly IDalamudPluginInterface pluginInterface;
        private readonly ICommandManager commandManager;
        private readonly IPluginLog log;
        private readonly IContextMenu contextMenu;
        private readonly Configuration config;
        private readonly WindowSystem windowSystem = new("Noumenon");
        private readonly DutyTrackerService tracker;
        private readonly MainWindow mainWindow;
        private readonly ActivityTracker? personal;
        private readonly DiskSpaceMonitor? diskSpace;
        private readonly DutyTimerWindow dutyTimerWindow;
        private readonly PvpMatchService pvpMatchService;
        private readonly PreviousPlayerNotifications? previousPlayerNotifications;
        private readonly CodeWarmUp? codeWarmUp;
        private readonly List<string> registeredCommands = new();
        private bool drawSubscribed;
        private bool mainUiSubscribed;
        private bool configUiSubscribed;
        private bool contextMenuSubscribed;
        private bool disposed;

        public Plugin(
            IDalamudPluginInterface pluginInterface,
            ICommandManager commandManager,
            IClientState clientState,
            IDutyState dutyState,
            ICondition condition,
            IPartyList partyList,
            IObjectTable objectTable,
            IDataManager dataManager,
            IFramework framework,
            IPluginLog log,
            IChatGui chat,
            IContextMenu contextMenu,
            ITextureProvider textureProvider,
            IGameGui gameGui,
            IAgentLifecycle agents,
            IPlayerState playerState)
        {
            this.pluginInterface = pluginInterface;
            this.commandManager = commandManager;
            this.log = log;
            this.contextMenu = contextMenu;

            var savedConfig = pluginInterface.GetPluginConfig() as Configuration;
            config = savedConfig ?? new Configuration();

            try
            {
                config.Initialize(pluginInterface, ex => log.Error(ex, "Noumenon history storage error."), createDatabase: savedConfig == null);
                var timerTypes = config.TimerVisibleContentTypeIds.Distinct().ToList();
                var columnSettingsChanged = config.UpgradePvpColumnSettings();
                var settingsChanged = savedConfig == null || columnSettingsChanged ||
                    timerTypes.Count != config.TimerVisibleContentTypeIds.Count;
                config.TimerVisibleContentTypeIds = timerTypes;
                if (config.StorageAvailable && settingsChanged)
                    config.Save();

                tracker = new DutyTrackerService(
                    clientState,
                    dutyState,
                    condition,
                    partyList,
                    objectTable,
                    dataManager,
                    framework,
                    log,
                    config,
                    () => PvpAvailability.IsEnabled(pluginInterface), agents: agents);

                pvpMatchService = new PvpMatchService(
                    pluginInterface,
                    framework,
                    log,
                    config);

                var exportDir = pluginInterface.GetPluginConfigDirectory();
                Directory.CreateDirectory(exportDir);

                mainWindow = new MainWindow(
                    config,
                    tracker,
                    exportDir,
                    objectTable,
                    pluginInterface.UiBuilder.FontAtlas);
                personal = new ActivityTracker(config, framework, clientState, condition, playerState,
                    objectTable, tracker, log, exportDir);
                mainWindow.PlayerState = playerState;
                mainWindow.Personal = personal;
                diskSpace = new DiskSpaceMonitor(exportDir, framework, clientState, chat, log, mainWindow);
                mainWindow.PlayerTrackImporter = new PlayerTrackLinkImport(pluginInterface, dataManager, config, log);
                windowSystem.AddWindow(mainWindow);
                if (!config.StorageAvailable)
                    mainWindow.IsOpen = true;

                dutyTimerWindow = new DutyTimerWindow(
                    tracker,
                    mainWindow,
                    config);
                windowSystem.AddWindow(dutyTimerWindow);

                foreach (var command in CommandNames)
                {
                    if (commandManager.AddHandler(command, new Dalamud.Game.Command.CommandInfo(OnCommand)
                        {
                            HelpMessage = command == "/lastduty"
                                ? "Open your latest saved duty in Noumenon."
                                : $"Open Noumenon. Recording is on by default. Use '{command} disarm' to turn it off or '{command} arm' to turn it back on. Your choice is saved.",
                        }))
                        registeredCommands.Add(command);
                    else
                        log.Warning($"Could not register {command}; another plugin is using it.");
                }

                mainWindow.PartyTextures = textureProvider;
                mainWindow.GameData = dataManager;
                mainWindow.WorldLog = log;
                previousPlayerNotifications = new PreviousPlayerNotifications(
                    config, tracker, partyList, objectTable, condition, framework, chat, mainWindow.HandlePreviousPartyNotification, gameGui);

                contextMenu.OnMenuOpened += OnContextMenuOpened;
                contextMenuSubscribed = true;

                pluginInterface.UiBuilder.Draw += DrawUi;
                drawSubscribed = true;
                pluginInterface.UiBuilder.OpenMainUi += OnOpenMainUi;
                mainUiSubscribed = true;
                pluginInterface.UiBuilder.OpenConfigUi += OnOpenConfigUi;
                configUiSubscribed = true;

                try { codeWarmUp = new CodeWarmUp(); }
                catch (Exception ex) { log.Warning(ex, "Window code will compile on first use."); }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private void DrawUi()
        {
            windowSystem.Draw();
            mainWindow.DrawIndependentWindows();
        }

        private readonly HashSet<(string Name, string World)> knownPlayers = new();
        private (long Version, int Count, Dictionary<string, string> Aliases)? knownPlayersKey;

        private bool HasPlayerHistory(string name, string world)
        {
            var history = config.History;
            var key = (history.ChangeVersion, history.Records.Count, config.PlayerTrackAliases);
            if (knownPlayersKey != key)
            {
                knownPlayers.Clear();
                foreach (var record in history.Records)
                    foreach (var player in record.Party)
                        knownPlayers.Add(PlayerIdentityLinks.Resolve(config, player.Name, player.World));
                knownPlayersKey = key;
            }

            return knownPlayers.Contains(PlayerIdentityLinks.Resolve(config, name, world));
        }

        private void OnContextMenuOpened(IMenuOpenedArgs args)
        {
            if (!config.StorageAvailable || args.Target is not MenuTargetDefault target ||
                string.IsNullOrWhiteSpace(target.TargetName) ||
                target.TargetHomeWorld.RowId == 0 || !target.TargetHomeWorld.IsValid)
                return;

            var name = target.TargetName;
            var world = target.TargetHomeWorld.Value.Name.ExtractText();
            if (!HasPlayerHistory(name, world))
                return;

            args.AddMenuItem(new MenuItem
            {
                Name = "View duty history",
                PrefixChar = 'N',
                OnClicked = _ =>
                {
                    if (!disposed && config.StorageAvailable)
                        mainWindow.OpenPlayerHistory(name, world);
                }
            });
        }

        private void OnOpenMainUi()
        {
            mainWindow.IsOpen = true;
        }

        private void OnOpenConfigUi() => mainWindow.OpenSettings();

        private void OnCommand(string command, string args)
        {
            if (command == "/lastduty")
            {
                mainWindow.OpenLastDuty();
                return;
            }

            args = args.Trim().ToLowerInvariant();

            switch (args)
            {
                case "arm":
                    if (!config.StorageAvailable)
                    {
                        mainWindow.IsOpen = true;
                        log.Warning("Duty recording is paused because history storage is unavailable.");
                        break;
                    }
                    tracker.Armed = true;
                    log.Information("Noumenon: recording enabled.");
                    break;

                case "disarm":
                    tracker.Armed = false;
                    log.Information("Noumenon: recording disabled.");
                    break;

                default:
                    mainWindow.IsOpen = !mainWindow.IsOpen;
                    break;
            }
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            codeWarmUp?.Dispose();
            if (contextMenuSubscribed)
                Cleanup(() => contextMenu.OnMenuOpened -= OnContextMenuOpened, "player context menu");
            if (drawSubscribed)
                Cleanup(() => pluginInterface.UiBuilder.Draw -= DrawUi, "drawing callback");
            if (mainUiSubscribed)
                Cleanup(() => pluginInterface.UiBuilder.OpenMainUi -= OnOpenMainUi, "main window callback");
            if (configUiSubscribed)
                Cleanup(() => pluginInterface.UiBuilder.OpenConfigUi -= OnOpenConfigUi, "settings callback");
            foreach (var command in registeredCommands)
                Cleanup(() => commandManager.RemoveHandler(command), $"{command} command handler");
            Cleanup(() => previousPlayerNotifications?.Dispose(), "previous-player notifications");
            Cleanup(() => diskSpace?.Dispose(), "disk space monitoring");
            Cleanup(windowSystem.RemoveAllWindows, "windows");
            Cleanup(() => pvpMatchService?.Dispose(), "PvP tracking");
            Cleanup(() => mainWindow?.Dispose(), "main window");
            Cleanup(() => personal?.StopSampling(), "personal sampling");
            Cleanup(() => tracker?.Dispose(), "duty tracking");
            Cleanup(config.DisposeHistory, "history storage; check the recovery file if saving failed");
            Cleanup(() => personal?.Dispose(), "personal activity");
        }

        private void Cleanup(Action action, string resource)
        {
            try { action(); }
            catch (Exception ex)
            {
                try { log.Error(ex, $"Could not clean up {resource}."); }
                catch { }
            }
        }
    }
}
