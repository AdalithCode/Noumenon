using Dalamud.Plugin.Services;

namespace Noumenon.Storage;

internal sealed class DiskSpaceMonitor : IDisposable
{
    private const long MiB = 1024 * 1024;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly MainWindow window;
    private readonly string folder;
    private Task<long>? read;
    private long nextCheck;
    private int announced;
    private bool readFailed;

    public DiskSpaceMonitor(string folder, IFramework framework, IClientState client,
        IChatGui chat, IPluginLog log, MainWindow window)
    {
        this.folder = folder;
        this.framework = framework;
        this.client = client;
        this.chat = chat;
        this.log = log;
        this.window = window;
        framework.Update += Update;
    }

    private long nextRetry;
    private string? announcedSave;
    private bool announcedPersonal;

    private void CheckSaves(long now)
    {
        var history = window.ActiveHistory;
        var warning = history?.SaveWarning;
        if (warning == null)
            nextRetry = 0;
        else if (nextRetry == 0)
            nextRetry = now + 30_000;
        else if (now >= nextRetry)
            nextRetry = now + (history!.RetrySave() ? 30_000 : 1_000);

        var personal = window.PersonalWarning;
        if ((warning == announcedSave && (personal != null) == announcedPersonal) || !client.IsLoggedIn)
            return;
        if (warning != announcedSave)
        {
            announcedSave = warning;
            if (warning == null) chat.Print("[Noumenon] Duty history saved successfully.");
            else chat.PrintError($"[Noumenon] {warning}");
        }
        if (personal != null && !announcedPersonal) chat.PrintError($"[Noumenon] {personal}");
        announcedPersonal = personal != null;
    }

    private void Update(IFramework _)
    {
        var now = Environment.TickCount64;
        CheckSaves(now);
        if (read == null)
        {
            if (now < nextCheck || !client.IsLoggedIn) return;
            read = Task.Run(() => new DriveInfo(folder).AvailableFreeSpace);
            return;
        }
        if (!read.IsCompleted) return;
        var result = read;
        read = null;
        nextCheck = now + 60_000;
        if (!result.IsCompletedSuccessfully)
        {
            var error = result.Exception;
            if (!readFailed) log.Warning(error, "Couldn't check free space for Noumenon.");
            readFailed = true;
            return;
        }

        readFailed = false;
        var (message, notify) = Check(result.Result, client.IsLoggedIn);
        window.DiskWarning = message;
        if (notify) chat.PrintError($"[Noumenon] {message}");
    }

    internal (string? Message, bool Notify) Check(long free, bool loggedIn)
    {
        var level = free < 500 * MiB ? 2 : free < 2048 * MiB ? 1 : 0;
        if (level == 0)
        {
            announced = 0;
            return (null, false);
        }

        // Only repeat the chat alert if space becomes critical or recovers and drops again.
        var notify = loggedIn && level > announced;
        if (notify) announced = level;
        var message = level == 2
            ? $"Only {free / MiB:N0} MiB free on the history drive. Free up space now or new records may be lost."
            : "Less than 2 GiB free on the history drive. Free up space so Noumenon can keep saving.";
        return (message, notify);
    }

    public void Dispose() => framework.Update -= Update;
}
