namespace Noumenon.Storage;

internal static class StorageUsage
{
    internal static (string Total, string[] Details) Read(string folder)
    {
        var sizes = new Dictionary<string, long>
        {
            ["Duty history"] = 0, ["Personal activity"] = 0,
            ["Daily backups"] = 0, ["Upgrade backups"] = 0,
            ["Manual and restore backups"] = 0, ["Personal backups"] = 0,
            ["CSV exports"] = 0, ["Recovery and other files"] = 0
        };
        var root = new DirectoryInfo(folder);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        foreach (var file in root.EnumerateFiles("*", options))
        {
            var relative = Path.GetRelativePath(root.FullName, file.FullName).Replace('\\', '/');
            var category = relative switch
            {
                "history.sqlite" or "history.sqlite-wal" or "history.sqlite-shm" or "history.sqlite-journal" => "Duty history",
                "activity.sqlite" or "activity.sqlite-wal" or "activity.sqlite-shm" or "activity.sqlite-journal" => "Personal activity",
                _ when relative.StartsWith("activity-backups/") => "Personal backups",
                _ when relative.StartsWith("backups/history-auto-") => "Daily backups",
                _ when relative.StartsWith("backups/history-before-v") && SqliteHistoryStore.UpgradeTimestamp(file.Name) != null => "Upgrade backups",
                _ when relative.StartsWith("backups/history-manual-") || relative.StartsWith("backups/history-before-restore-") => "Manual and restore backups",
                _ when file.Extension.Equals(".csv", StringComparison.OrdinalIgnoreCase) => "CSV exports",
                _ => "Recovery and other files"
            };
            sizes[category] += file.Length;
        }

        return (Format(sizes.Values.Sum()), sizes.Select(x => $"{x.Key}   {Format(x.Value)}").ToArray());
    }

    private static string Format(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1048576 => $"{bytes / 1024d:N1} KiB",
        < 1073741824 => $"{bytes / 1048576d:N1} MiB",
        _ => $"{bytes / 1073741824d:N2} GiB"
    };
}
