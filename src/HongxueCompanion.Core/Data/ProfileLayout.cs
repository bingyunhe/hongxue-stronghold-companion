namespace HongxueCompanion.Core.Data;

internal static class ProfileLayout
{
    private static readonly HashSet<string> Preferences = new(StringComparer.OrdinalIgnoreCase)
    {
        "appearance.json", "assistant-hotkey.json", "automatic-current-run-filters.json", "automatic-purchases.json",
        "auto-recognition.json", "navigation-visibility.json", "hot-data-update.json",
        "automatic-round-enemies.json", "board-overlay.json", "close-behavior.json", "enemy-hotkey.json",
        "enemy-route-overlay.json", "game-connection.json", "game-start.json", "game-theme.json", "game-theme-auto.json",
        "guide-hotkey.json", "guide-window.json", "light-theme.json", "multiple-lineups.json", "operator-filter-sections.json",
        "purchase-recognition-speed.json", "recognition-hotkey.json", "side-panel-position.json", "skipped_version.txt",
        "startup-information.json", "terminal-level.json", "update-proxy.json", SettingsManager.ShopMarkerFile
    };

    internal static string? ArchivePath(string name, ConfigurationScope scope)
    {
        if (scope == ConfigurationScope.Lineups || name.Equals(CrashReportStore.FileName, StringComparison.OrdinalIgnoreCase)) return null;
        name = name.ToLowerInvariant();
        if (Preferences.Contains(name)) return "settings/" + name;
        if (name is "custom-operators.json" or "deploy-pool.json"
            || scope == ConfigurationScope.Full && name is "tracking.json" or "skland-history.json")
            return "data/" + name;
        return null;
    }

    // Local secrets and pending imports never belong to a portable package.
    internal static string? FlatDestination(string name) => name.ToLowerInvariant() switch
    {
        "mirrorchyan.cdk" => "settings/mirrorchyan.cdk",
        "pending-configuration.zip" => "data/pending-configuration.zip",
        "configuration-import.lock" => "data/configuration-import.lock",
        _ => ArchivePath(name, ConfigurationScope.Full)
    };

    internal static bool IsLegacySetting(string name)
    {
        if (ArchivePath(name, ConfigurationScope.Full) != null) return true;
        if (!name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) return IsBackup(name);
        var start = name.IndexOf('.');
        var end = name.IndexOf('.', start + 1);
        return end > 0 && ArchivePath(name[..end], ConfigurationScope.Full) != null;
    }

    internal static bool IsBackup(string name) =>
        name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
        || IsCorruptBackup(name);

    internal static bool IsCorruptBackup(string name) =>
        name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) && name.Contains(".corrupt-", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        && (name.StartsWith("tracking.corrupt-", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("deploy-pool.corrupt-", StringComparison.OrdinalIgnoreCase));

    // Call under the same lock as the read. Never replace an earlier backup.
    internal static void Quarantine(string path, string category, Exception error)
    {
        var data = new DirectoryInfo(Path.GetDirectoryName(path)!);
        var root = data.Name.Equals("data", StringComparison.OrdinalIgnoreCase) ? data.Parent! : data;
        var stamp = DateTime.Now;
        try
        {
            RejectLink(path);
            string name;
            string destination;
            do
            {
                name = $"{Path.GetFileNameWithoutExtension(path)}.corrupt-{stamp:yyyyMMdd-HHmmssfff}.bak";
                destination = BackupPath(root.FullName, name);
                stamp = stamp.AddMilliseconds(1);
            } while (File.Exists(destination));
            File.Move(path, destination);
            AppLogger.Warn(category, $"{Path.GetFileName(path)} 损坏，已隔离至 backups/{name}，按空数据读取。{error.GetType().Name}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn(category, $"{Path.GetFileName(path)} 损坏，隔离失败，保留原件并按空数据读取。{ex.Message}");
        }
    }

    internal static void RejectLink(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"配置路径包含链接，操作已停止：{path}");
    }

    internal static string BackupPath(string root, string name, string? subdirectory = null)
    {
        var folder = Path.Combine(root, "backups");
        RejectLink(folder);
        if (subdirectory != null)
        {
            foreach (var part in subdirectory.Split('/'))
            {
                folder = Path.Combine(folder, part);
                RejectLink(folder);
            }
        }
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        RejectLink(path);
        return path;
    }

    internal static void Organize(string root)
    {
        RejectLink(root);
        foreach (var folder in new[] { "settings", "data", "lineups", "backups", "lineups/order",
                     "data/share-links", "backups/lineups", "backups/lineups/order", "share-links", "configuration-backups" })
            RejectLink(Path.Combine(root, folder));
        foreach (var folder in new[] { "settings", "data", "lineups", "backups" })
            Directory.CreateDirectory(Path.Combine(root, folder));

        var cutoff = DateTime.UtcNow.AddMinutes(-5);
        foreach (var folder in new[] { "", "settings", "data", "lineups", "lineups/order", "share-links",
                     "data/share-links", "configuration-backups" })
        {
            var directory = new DirectoryInfo(Path.Combine(root, folder));
            if (!directory.Exists) continue;
            foreach (var file in directory.EnumerateFiles())
            {
                if (file.Extension.Equals(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && file.LastWriteTimeUtc < cutoff)
                    {
                        try { file.Delete(); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        { AppLogger.Warn("Settings", $"临时文件仍在使用或不可删除，留待下次启动清理：{ex.Message}"); }
                    }
                    continue;
                }

                var relative = folder switch
                {
                    "share-links" => "data/share-links/" + file.Name,
                    "configuration-backups" when file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
                        => "backups/" + file.Name,
                    "lineups" or "lineups/order" when file.Extension.Equals(".bak", StringComparison.OrdinalIgnoreCase)
                        => $"backups/{folder}/" + file.Name,
                    "" or "settings" or "data" when IsBackup(file.Name) => "backups/" + file.Name,
                    "" => FlatDestination(file.Name),
                    _ => null
                };
                if (relative == null && folder == "") continue;
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"配置文件是链接，迁移已停止：{file.Name}");
                if (relative == null) continue;

                var destination = Path.Combine(root, relative);
                RejectLink(destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                if (File.Exists(destination))
                    destination = BackupPath(root, $"{file.Name}.legacy-{Guid.NewGuid():N}.bak");
                File.Move(file.FullName, destination);
            }
            if (folder is "share-links" or "configuration-backups" && !directory.EnumerateFileSystemInfos().Any())
                directory.Delete();
        }
    }
}
