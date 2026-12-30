// Modified for ASP Assistant Regulation on 2026-11-11; see NOTICE.
using System.Text.Json;
using System.Text.Json.Serialization;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.Core.Data;

public sealed record NavigationVisibility(bool Codex = true, bool Tracking = true, bool Lineups = true, bool RunInfo = true,
    bool History = true, string[]? Order = null)
{
    public static IReadOnlyList<string> DefaultOrder { get; } =
        [nameof(Codex), nameof(Tracking), nameof(Lineups), nameof(RunInfo), nameof(History)];

    internal NavigationVisibility Normalize()
    {
        var visible = Codex || Tracking || Lineups || RunInfo || History ? this : this with { Codex = true };
        return Order != null && (Order.Length != DefaultOrder.Count || !Order.ToHashSet().SetEquals(DefaultOrder))
            ? visible with { Order = null } : visible;
    }
}

public class SettingsManager
{
    private const string OperatorFilterSectionsFile = "operator-filter-sections.json";
    internal const string ShopMarkerFile = "shop-marker.json";
    private static readonly JsonSerializerOptions MarkerJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    public string DirectoryPath { get; }
    public string DataDirectory => Path.Combine(DirectoryPath, "data");
    public string PreferencesDirectory => Path.Combine(DirectoryPath, "settings");
    private string Backup(string name) => ProfileLayout.BackupPath(DirectoryPath, name);
    private readonly SemaphoreSlim _sidePanelPositionLock = new(1, 1);
    private readonly SemaphoreSlim _trackingLock = new(1, 1);
    private readonly SemaphoreSlim _deployPoolLock = new(1, 1);
    private readonly SemaphoreSlim _customSelectionLock = new(1, 1);
    private readonly SemaphoreSlim _preferenceLock = new(1, 1);
    public string? DeployPoolRecoveryNotice { get; private set; }
    private static readonly JsonSerializerOptions ThemeJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter<GameShopTheme>(allowIntegerValues: false) }
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public SettingsManager(string settingsDir) => DirectoryPath = UserSettingsDirectory.PrepareProfile(settingsDir);

    public SettingsManager(string appDataDirectory, string? overrideDirectory)
        => DirectoryPath = UserSettingsDirectory.Prepare(appDataDirectory, overrideDirectory);

    public async Task<MainWindowCloseBehavior> LoadMainWindowCloseBehaviorAsync()
    {
        try
        {
            var json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "close-behavior.json"));
            return JsonSerializer.Deserialize<string>(json) switch
            {
                nameof(MainWindowCloseBehavior.Ask) => MainWindowCloseBehavior.Ask,
                nameof(MainWindowCloseBehavior.MinimizeToTray) => MainWindowCloseBehavior.MinimizeToTray,
                nameof(MainWindowCloseBehavior.Exit) => MainWindowCloseBehavior.Exit,
                _ => throw new JsonException("关闭行为设置无效")
            };
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return MainWindowCloseBehavior.Ask;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.Warn("Settings", $"关闭行为设置读取失败，将每次询问：{ex.Message}");
            return MainWindowCloseBehavior.Ask;
        }
    }

    public Task SaveMainWindowCloseBehaviorAsync(MainWindowCloseBehavior behavior)
        => SavePreferenceAsync("close-behavior.json", JsonSerializer.Serialize(behavior.ToString()));

    internal static Uri? ParseUpdateProxy(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DynamicSystemProxy.TryParseProxy(text, out var proxy)) return proxy;
        throw new InvalidDataException("更新代理地址无效。");
    }

    public async Task<Uri?> LoadUpdateProxyAsync()
    {
        try
        {
            var json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "update-proxy.json"));
            return ParseUpdateProxy(JsonSerializer.Deserialize<string>(json) ?? throw new JsonException("更新代理配置为空。"));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            AppLogger.Warn("Settings", $"更新代理读取失败，将跟随系统代理：{ex.Message}");
            return null;
        }
    }

    public async Task<Uri?> SaveUpdateProxyAsync(string? proxyText)
    {
        var proxy = ParseUpdateProxy(proxyText);
        await SavePreferenceAsync("update-proxy.json", JsonSerializer.Serialize(proxy?.OriginalString ?? ""));
        return proxy;
    }

    internal static ShopMarkerSettings ParseShopMarkers(ReadOnlySpan<byte> json)
    {
        var markers = JsonSerializer.Deserialize<ShopMarkerSettings>(json, MarkerJsonOptions)
            ?? throw new JsonException("商店标记设置为空");
        markers.Normalize();
        return markers;
    }

    public async Task<ShopMarkerSettings> LoadShopMarkersAsync()
    {
        try
        {
            return ParseShopMarkers(await File.ReadAllBytesAsync(Path.Combine(PreferencesDirectory, ShopMarkerFile)));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.Warn("Settings", $"商店标记设置读取失败：{ex.Message}");
            return new();
        }
    }

    public Task SaveShopMarkersAsync(ShopMarkerSettings settings)
    {
        settings.Normalize();
        return SavePreferenceAsync(ShopMarkerFile, JsonSerializer.Serialize(settings, MarkerJsonOptions));
    }

    public async Task<OperatorFilterSections> LoadOperatorFilterSectionsAsync()
    {
        try
        {
            var json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, OperatorFilterSectionsFile));
            return JsonSerializer.Deserialize<OperatorFilterSections>(json, JsonOptions)
                ?? throw new JsonException("图鉴筛选区设置为空");
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.Warn("Settings", $"图鉴筛选区设置读取失败：{ex.Message}");
            return new();
        }
    }

    public Task SaveOperatorFilterSectionsAsync(OperatorFilterSections sections)
        => SavePreferenceAsync(OperatorFilterSectionsFile, JsonSerializer.Serialize(sections, JsonOptions));

    public async Task<GameStartSettings> LoadGameStartSettingsAsync()
    {
        try
        {
            var json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "game-start.json"));
            var settings = JsonSerializer.Deserialize<GameStartSettings>(json, JsonOptions);
            if (settings is null || !Enum.IsDefined(settings.WithLineups) || !Enum.IsDefined(settings.WithoutLineups)
                || !Enum.IsDefined(settings.FixedTarget))
                throw new JsonException("游戏开始设置无效");
            return settings;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            AppLogger.Warn("Settings", $"Using default game-start navigation: {ex.Message}");
            return new();
        }
    }

    public Task SaveGameStartSettingsAsync(GameStartSettings settings)
        => SavePreferenceAsync("game-start.json", JsonSerializer.Serialize(settings, JsonOptions));

    public async Task<GameConnectionSettings> LoadGameConnectionAsync()
    {
        try
        {
            var json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "game-connection.json"));
            var settings = JsonSerializer.Deserialize<GameConnectionSettings>(json, JsonOptions);
            if (settings is null || !Enum.IsDefined(settings.Source)
                || settings.AdbPath is null || settings.AdbSerial is null || settings.WindowTitle is null
                || !Enum.IsDefined(settings.Emulator) || settings.AndroidPackageName is null || settings.AndroidDisplayId < 0)
                throw new JsonException("游戏连接设置无效");
            return settings;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            AppLogger.Warn("Settings", $"Using PC capture settings: {ex.Message}");
            return new();
        }
    }

    public Task SaveGameConnectionAsync(GameConnectionSettings settings)
        => SavePreferenceAsync("game-connection.json", JsonSerializer.Serialize(settings, JsonOptions));

    public async Task<bool> LoadLightThemeAsync()
    {
        var path = Path.Combine(PreferencesDirectory, "light-theme.json");
        if (!File.Exists(path)) return false;
        return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(path));
    }

    public async Task<List<string>> LoadCustomOperatorSelectionAsync()
        => (await LoadCustomRosterAsync()).Select(e => e.Name).ToList();

    public async Task<List<CustomRosterEntry>> LoadCustomRosterAsync()
    {
        var path = Path.Combine(DataDirectory, "custom-operators.json");
        await _customSelectionLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return ParseCustomRoster(doc.RootElement);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return []; }
        catch (JsonException ex)
        {
            ProfileLayout.Quarantine(path, "Settings", ex);
            return [];
        }
        finally { _customSelectionLock.Release(); }
    }

    internal static List<CustomRosterEntry> ParseCustomRoster(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array) throw new JsonException("自选干员配置需要数组");
        var entries = root.EnumerateArray().Select(item => item.ValueKind switch
        {
            JsonValueKind.String => new CustomRosterEntry(item.GetString()!),
            JsonValueKind.Object => item.Deserialize<CustomRosterEntry>(JsonOptions)!,
            _ => throw new JsonException("无效的自选干员记录")
        }).ToList();
        ValidateRoster(entries);
        return entries;
    }

    private static void ValidateRoster(IReadOnlyList<CustomRosterEntry> entries)
    {
        if (entries.Count > 12 || entries.Any(e => e == null || string.IsNullOrWhiteSpace(e.Name) || e.Tier is not (null or 5 or 6)
            || e.Slot is < 0 or > 5) || entries.Select(e => e.Name).Distinct().Count() != entries.Count
            || entries.Where(e => e.Tier.HasValue).GroupBy(e => e.Tier).Any(g => g.Count() > 6))
            throw new JsonException("自选编队最多 12 名，Ⅴ阶和Ⅵ阶各最多 6 名，同名干员只能选一次。");
    }

    public Task SaveCustomOperatorSelectionAsync(IReadOnlyList<string> names)
        => SaveCustomSelectionJsonAsync(JsonSerializer.Serialize(names, JsonOptions));

    public Task SaveCustomRosterAsync(IReadOnlyList<CustomRosterEntry> entries)
    {
        ValidateRoster(entries);
        return SaveCustomSelectionJsonAsync(JsonSerializer.Serialize(entries, JsonOptions));
    }

    private Task SaveCustomSelectionJsonAsync(string json)
        => SaveFileAsync(_customSelectionLock, Path.Combine(DataDirectory, "custom-operators.json"), json);

    public async Task SaveLightThemeAsync(bool isLight)
    {
        await SavePreferenceAsync("light-theme.json", JsonSerializer.Serialize(isLight));
    }

    internal static void ValidateSidebarAppearance(SidebarAppearance appearance)
    {
        if (appearance.Night is null) throw new JsonException("夜间主题配置不能为空");
        if (appearance.ScaleOverrides is null) throw new JsonException("界面比例配置不能为空");
        if (appearance.DefaultOperatorSkills is null) throw new JsonException("默认技能配置不能为空");
    }

    /// <summary>
    /// Side panel theme + day/night. Older installs only have light-theme.json: its value becomes the night
    /// choice of 终端 (the former only theme).
    /// </summary>
    public async Task<SidebarAppearance> LoadSidebarAppearanceAsync()
    {
        var path = Path.Combine(PreferencesDirectory, "appearance.json");
        try
        {
            if (File.Exists(path))
            {
                var appearance = JsonSerializer.Deserialize<SidebarAppearance>(await File.ReadAllTextAsync(path), ThemeJsonOptions) ?? new();
                appearance.UiScale = double.IsFinite(appearance.UiScale) ? Math.Clamp(appearance.UiScale, 0.75, 1.5) : 1;
                ValidateSidebarAppearance(appearance);
                foreach (var target in appearance.ScaleOverrides.Keys.ToArray())
                {
                    var value = appearance.ScaleOverrides[target];
                    if (!Enum.IsDefined(target) || !double.IsFinite(value)) appearance.ScaleOverrides.Remove(target);
                    else appearance.ScaleOverrides[target] = Math.Clamp(value, 0.75, 1.5);
                }
                return appearance;
            }
        }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "侧栏外观配置无法解析，使用默认值");
            return new SidebarAppearance();
        }
        // Older installs followed the 模式主题 with 终端 at night unless light-theme.json said otherwise.
        if (File.Exists(Path.Combine(PreferencesDirectory, "light-theme.json")))
            return new SidebarAppearance
            {
                FollowModeTheme = true,
                Night = { [GameShopTheme.Terminal] = !await LoadLightThemeAsync() }
            };
        return new SidebarAppearance();
    }

    private sealed record SavedTerminalLevel(int Level, DateTime SavedAtUtc);

    /// <summary>Terminal level of the current run, kept so restarting the app mid-run does not lose it.</summary>
    public static readonly TimeSpan TerminalLevelMaxAge = TimeSpan.FromHours(2);

    /// <summary>The saved level, or null when there is none or it is older than <see cref="TerminalLevelMaxAge"/>.</summary>
    public async Task<int?> LoadTerminalLevelAsync(DateTime? nowUtc = null)
    {
        var path = Path.Combine(PreferencesDirectory, "terminal-level.json");
        try
        {
            if (!File.Exists(path)) return null;
            var saved = JsonSerializer.Deserialize<SavedTerminalLevel>(await File.ReadAllTextAsync(path));
            if (saved is null || saved.Level is < 1 or > 6) return null;
            return (nowUtc ?? DateTime.UtcNow) - saved.SavedAtUtc <= TerminalLevelMaxAge ? saved.Level : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>Saves the run's level; 0 clears it (new run).</summary>
    public async Task SaveTerminalLevelAsync(int level, DateTime? nowUtc = null)
    {
        try
        {
            await SavePreferenceAsync("terminal-level.json",
                JsonSerializer.Serialize(new SavedTerminalLevel(level, nowUtc ?? DateTime.UtcNow)));
        }
        catch (IOException ex)
        {
            AppLogger.Warn("Settings", $"终端等级保存失败：{ex.Message}");
        }
    }

    public async Task SaveSidebarAppearanceAsync(SidebarAppearance appearance)
    {
        await SavePreferenceAsync("appearance.json", JsonSerializer.Serialize(appearance, ThemeJsonOptions));
    }

    public async Task<GameShopTheme?> LoadGameShopThemeAsync()
    {
        var path = Path.Combine(PreferencesDirectory, "game-theme.json");
        try
        {
            var theme = JsonSerializer.Deserialize<GameShopTheme>(await File.ReadAllTextAsync(path), ThemeJsonOptions);
            if (Enum.IsDefined(theme)) return theme;
            AppLogger.Warn("Settings", "模式主题值无效，启动时重新选择");
            return null;
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "模式主题配置无法解析，启动时重新选择");
            return null;
        }
    }

    private async Task<bool> LoadOptionalSwitchAsync(string file, bool defaultValue = false)
    {
        try
        {
            return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, file)));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return defaultValue;
        }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", $"{file} 设置无效，已关闭");
            return false;
        }
    }

    public async Task<bool> LoadHotDataUpdateAsync()
    {
        try { return await LoadOptionalSwitchAsync("hot-data-update.json", defaultValue: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn("HotData", $"无法读取自动更新设置，本次关闭自动检查（{ex.GetType().Name}）");
            return false;
        }
    }

    public Task SaveHotDataUpdateAsync(bool enabled) =>
        SavePreferenceAsync("hot-data-update.json", JsonSerializer.Serialize(enabled));

    public Task<bool> LoadAutomaticGameThemeAsync() => LoadOptionalSwitchAsync("game-theme-auto.json");

    public async Task SaveAutomaticGameThemeAsync(bool automatic)
    {
        await SavePreferenceAsync("game-theme-auto.json", JsonSerializer.Serialize(automatic));
    }

    public async Task SaveGameShopThemeAsync(GameShopTheme theme)
    {
        await SavePreferenceAsync("game-theme.json", JsonSerializer.Serialize(theme, ThemeJsonOptions));
    }

    public Task<bool> LoadTrackMultipleLineupsAsync() => LoadOptionalSwitchAsync("multiple-lineups.json");

    public async Task SaveTrackMultipleLineupsAsync(bool enabled)
    {
        await SavePreferenceAsync("multiple-lineups.json", JsonSerializer.Serialize(enabled));
    }

    public async Task<bool> LoadAutoRecognitionEnabledAsync()
    {
        try
        {
            return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "auto-recognition.json")));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "自动识别总开关设置无效，恢复默认开启");
            return true;
        }
    }

    public Task SaveAutoRecognitionEnabledAsync(bool enabled) =>
        SavePreferenceAsync("auto-recognition.json", JsonSerializer.Serialize(enabled));

    public async Task<NavigationVisibility> LoadNavigationVisibilityAsync()
    {
        try
        {
            string json;
            try { json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "settings.json")); }
            catch (FileNotFoundException)
            {
                json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "navigation-visibility.json"));
            }
            return (JsonSerializer.Deserialize<NavigationVisibility>(json, JsonOptions)
                ?? throw new JsonException("导航栏设置为空")).Normalize();
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "导航栏设置无效，恢复显示全部栏位");
            return new();
        }
    }

    public Task SaveNavigationVisibilityAsync(NavigationVisibility visibility) =>
        SavePreferenceAsync("settings.json", JsonSerializer.Serialize(visibility.Normalize(), JsonOptions));

    public async Task<bool> LoadPassiveCaptureEnabledAsync()
    {
        try
        {
            return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "passive-capture.json")));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "旁路监听设置无效，恢复关闭");
            return false;
        }
    }

    public Task SavePassiveCaptureEnabledAsync(bool enabled) =>
        SavePreferenceAsync("passive-capture.json", JsonSerializer.Serialize(enabled));

    public Task<bool> LoadAutomaticPurchaseTrackingAsync() => LoadOptionalSwitchAsync("automatic-purchases.json");

    public async Task SaveAutomaticPurchaseTrackingAsync(bool enabled)
    {
        await SavePreferenceAsync("automatic-purchases.json", JsonSerializer.Serialize(enabled));
    }

    public async Task<bool> LoadAutomaticRoundEnemiesAsync()
    {
        try
        {
            return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "automatic-round-enemies.json")));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "回合敌人自动获取设置无效，恢复关闭");
            return false;
        }
    }

    public Task SaveAutomaticRoundEnemiesAsync(bool enabled) =>
        SavePreferenceAsync("automatic-round-enemies.json", JsonSerializer.Serialize(enabled));

    public async Task<bool> LoadStartupInformationAsync()
    {
        try
        {
            return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "startup-information.json")));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "中途启动自动识别对局信息设置无效，恢复关闭");
            return false;
        }
    }

    public Task SaveStartupInformationAsync(bool enabled) =>
        SavePreferenceAsync("startup-information.json", JsonSerializer.Serialize(enabled));

    public async Task<bool> LoadAutomaticCurrentRunFiltersAsync()
    {
        try
        {
            return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(
                Path.Combine(PreferencesDirectory, "automatic-current-run-filters.json")));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (JsonException)
        {
            AppLogger.Warn("Settings", "只看本局自动勾选设置无效，恢复关闭");
            return false;
        }
    }

    public Task SaveAutomaticCurrentRunFiltersAsync(bool enabled) =>
        SavePreferenceAsync("automatic-current-run-filters.json", JsonSerializer.Serialize(enabled));

    /// <summary>Draw deployable cells over the game board.</summary>
    public async Task<bool> LoadShowBoardOverlayAsync()
    {
        var path = Path.Combine(PreferencesDirectory, "board-overlay.json");
        if (!File.Exists(path)) return false;
        try { return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(path)); }
        catch (JsonException) { return false; }
    }

    public async Task<bool> LoadShowEnemyRoutesAsync()
    {
        var path = Path.Combine(PreferencesDirectory, "enemy-route-overlay.json");
        if (!File.Exists(path)) return false;
        try { return JsonSerializer.Deserialize<bool>(await File.ReadAllTextAsync(path)); }
        catch (JsonException) { return false; }
    }

    public Task SaveShowEnemyRoutesAsync(bool enabled) =>
        SavePreferenceAsync("enemy-route-overlay.json", JsonSerializer.Serialize(enabled));

    public async Task SaveShowBoardOverlayAsync(bool enabled)
    {
        await SavePreferenceAsync("board-overlay.json", JsonSerializer.Serialize(enabled));
    }

    public async Task<DeployPoolState> LoadDeployPoolAsync()
    {
        var path = Path.Combine(DataDirectory, "deploy-pool.json");
        string json;
        try { json = await File.ReadAllTextAsync(path); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        try { return ParseDeployPool(json); }
        catch (JsonException)
        {
            var preserved = Backup($"deploy-pool.corrupt-{Guid.NewGuid():N}.json");
            File.Copy(path, preserved);
            DeployPoolState recovered;
            string backup;
            try
            {
                var backupPath = Backup("deploy-pool.json.bak");
                if (!File.Exists(backupPath))
                    backupPath = File.Exists(path + ".bak") ? path + ".bak" : Path.Combine(DirectoryPath, "deploy-pool.json.bak");
                ProfileLayout.RejectLink(backupPath);
                backup = await File.ReadAllTextAsync(backupPath);
                recovered = ParseDeployPool(backup);
            }
            catch (Exception ex) when (ex is FileNotFoundException or JsonException)
            {
                throw new InvalidDataException($"干员拥有状态已损坏，且没有可用备份。原文件与备份均未覆盖，损坏副本保存在：{preserved}", ex);
            }
            var temporary = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, backup);
                File.Move(temporary, path, true);
            }
            finally { File.Delete(temporary); }
            DeployPoolRecoveryNotice = $"干员拥有状态文件损坏，已恢复上一份有效备份。最近一次修改可能需要重新录入。\n\n损坏原件已保留：{preserved}";
            AppLogger.Warn("Settings", DeployPoolRecoveryNotice);
            return recovered;
        }
    }

    internal static DeployPoolState ParseDeployPool(string json)
    {
        var state = JsonSerializer.Deserialize<DeployPoolState>(json, JsonOptions)
            ?? throw new JsonException("干员拥有状态不能为空");
        if (state.FieldCount is not (8 or 9) || !Enum.IsDefined(state.Mode))
            throw new JsonException("部署人数或部署模式无效");
        if (state.Owned is null || state.Elite is null || state.Extra is null || state.Counts is null
            || state.Owned.Concat(state.Elite).Concat(state.Extra).Any(string.IsNullOrWhiteSpace)
            || state.Counts.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is < 1 or > 9)
            || state.FieldCopies == null || state.ManualLimits == null
            || state.FieldCopies.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value < 1 || p.Value > state.CountOf(p.Key))
            || state.ManualLimits.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is not {Count: >= 0 and <= 9}))
            throw new JsonException("干员拥有状态包含无效字段");
        if (state.CarriedCustom is { } carried)
        {
            ValidateRoster(carried);
            if (carried.Any(e => e.Tier == null) || carried.GroupBy(e => e.Tier).Any(g => g.Count() > 2))
                throw new JsonException("本局自选干员必须指定等阶，每阶最多 2 名");
        }
        return state;
    }

    public Task SaveDeployPoolAsync(DeployPoolState state)
        => SaveFileAsync(_deployPoolLock, Path.Combine(DataDirectory, "deploy-pool.json"), JsonSerializer.Serialize(state, JsonOptions));

    public Task<AssistantHotkey?> LoadAssistantHotkeyAsync() => LoadHotkeyAsync("assistant-hotkey.json", null);
    public Task<AssistantHotkey?> LoadRecognitionHotkeyAsync() => LoadHotkeyAsync("recognition-hotkey.json", new(6, 0xBF));
    public Task<AssistantHotkey?> LoadGuideHotkeyAsync() => LoadHotkeyAsync("guide-hotkey.json", null);
    public Task<AssistantHotkey?> LoadEnemyHotkeyAsync() => LoadHotkeyAsync("enemy-hotkey.json", null);

    private async Task<AssistantHotkey?> LoadHotkeyAsync(string file, AssistantHotkey? initial)
    {
        string json;
        try { json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, file)); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return initial; }
        var hotkey = JsonSerializer.Deserialize<AssistantHotkey?>(json, JsonOptions);
        if (hotkey?.ConflictReason() is { } reason) throw new JsonException(reason);
        return hotkey;
    }

    public Task SaveAssistantHotkeyAsync(AssistantHotkey? key) => SaveHotkeyAsync("assistant-hotkey.json", key);
    public Task SaveRecognitionHotkeyAsync(AssistantHotkey? key) => SaveHotkeyAsync("recognition-hotkey.json", key);
    public Task SaveGuideHotkeyAsync(AssistantHotkey? key) => SaveHotkeyAsync("guide-hotkey.json", key);
    public Task SaveEnemyHotkeyAsync(AssistantHotkey? hotkey) => SaveHotkeyAsync("enemy-hotkey.json", hotkey);

    public GuideWindowSettings LoadGuideWindow()
    {
        try
        {
            var value = JsonSerializer.Deserialize<GuideWindowSettings>(File.ReadAllText(Path.Combine(PreferencesDirectory, "guide-window.json")));
            if (value is { Width: >= 300 and <= 16000, Height: >= 240 and <= 16000, FontSize: >= 12 and <= 32 }) return value;
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { AppLogger.Warn("Settings", $"攻略窗口设置读取失败：{ex.Message}"); }
        return new();
    }
    public Task SaveGuideWindowAsync(GuideWindowSettings value) =>
        SavePreferenceAsync("guide-window.json", JsonSerializer.Serialize(value));

    private Task SaveHotkeyAsync(string fileName, AssistantHotkey? hotkey)
        => SavePreferenceAsync(fileName, JsonSerializer.Serialize(hotkey, JsonOptions));

    internal Task SaveWhatsNewProgressAsync(string content)
        => SavePreferenceAsync(WhatsNewStateStore.FileName, content);

    private Task SavePreferenceAsync(string fileName, string content)
        => SaveFileAsync(_preferenceLock, Path.Combine(PreferencesDirectory, fileName), content);

    private async Task SaveFileAsync(SemaphoreSlim gate, string path, string content, bool keepBackup = true)
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        await gate.WaitAsync();
        try
        {
            await File.WriteAllTextAsync(temporary, content);
            if (keepBackup)
            {
                try { File.Copy(path, Backup(Path.GetFileName(path) + ".bak"), true); }
                catch (FileNotFoundException) { /* First save. */ }
            }
            File.Move(temporary, path, true);
        }
        finally
        {
            try { File.Delete(temporary); }
            finally { gate.Release(); }
        }
    }

    public async Task<SidePanelPositionSettings> LoadSidePanelPositionAsync()
    {
        string json;
        try
        {
            json = await File.ReadAllTextAsync(Path.Combine(PreferencesDirectory, "side-panel-position.json"));
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new SidePanelPositionSettings();
        }
        var settings = JsonSerializer.Deserialize<SidePanelPositionSettings>(json, JsonOptions)
            ?? throw new JsonException("侧边栏位置配置不能为空");
        ValidateSidePanelPosition(settings);
        return settings;
    }

    internal static void ValidateSidePanelPosition(SidePanelPositionSettings settings)
    {
        if (settings.Placement is { } placement && (!double.IsFinite(placement.Left) || !double.IsFinite(placement.Top)
            || placement.Left < int.MinValue || placement.Left > int.MaxValue
            || placement.Top < int.MinValue || placement.Top > int.MaxValue
            || !double.IsFinite(placement.WidthDip) || placement.WidthDip <= 0
            || !double.IsFinite(placement.HeightDip) || placement.HeightDip < 1))
            throw new JsonException("侧边栏位置或尺寸无效");
        if (settings.FollowOffsetDip is { } offset && (!double.IsFinite(offset.X) || !double.IsFinite(offset.Y)))
            throw new JsonException("侧边栏跟随偏移无效");
    }

    public Task SaveSidePanelPositionAsync(SidePanelPositionSettings settings)
        => SaveFileAsync(_sidePanelPositionLock, Path.Combine(PreferencesDirectory, "side-panel-position.json"),
            JsonSerializer.Serialize(settings, JsonOptions), keepBackup: false);

    public void BackupTrackingBeforeStageMigration()
        => File.Copy(Path.Combine(DataDirectory, "tracking.json"), Backup($"tracking.pre-stages-{Guid.NewGuid():N}.bak"));

    public Task SaveTrackingEntriesAsync(List<TrackingEntry> entries)
        => SaveTrackingStateAsync(new TrackingState { Entries = entries });

    public async Task SaveTrackingStateAsync(TrackingState state)
    {
        var json = JsonSerializer.Serialize(state, JsonOptions);
        var path = Path.Combine(DataDirectory, "tracking.json");
        await _trackingLock.WaitAsync();
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            try
            {
                var previous = await File.ReadAllTextAsync(path);
                if (previous.TrimStart().StartsWith("[", StringComparison.Ordinal))
                    File.Copy(path, Backup($"tracking.json.pre-sources-{Guid.NewGuid():N}.bak"));
                File.Copy(path, Backup("tracking.json.bak"), true);
            }
            catch (FileNotFoundException) { }
            await File.WriteAllTextAsync(temporary, json);
            File.Move(temporary, path, true);
        }
        finally
        {
            try { File.Delete(temporary); }
            finally { _trackingLock.Release(); }
        }
    }

    public async Task<List<TrackingEntry>> LoadTrackingEntriesAsync(LineupEquipmentService equipmentRules)
        => (await LoadTrackingStateAsync(equipmentRules)).Entries;

    private static List<TrackingEntry> DeserializeLegacyTrackingEntries(JsonElement array)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartArray();
        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                throw new JsonException("追踪条目必须是对象");
            writer.WriteStartObject();
            foreach (var property in entry.EnumerateObject())
            {
                if (property.Name.Equals("origins", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Array)
                {
                    var origins = property.Value.EnumerateArray();
                    if (origins.All(origin => origin.ValueKind == JsonValueKind.String)) continue;
                    if (origins.Any(origin => origin.ValueKind != JsonValueKind.Object))
                        throw new JsonException("追踪来源必须全部为字符串或全部为对象");
                }
                property.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.Flush();
        return JsonSerializer.Deserialize<List<TrackingEntry>>(buffer.WrittenSpan, JsonOptions)!;
    }

    internal static TrackingState ParseTrackingState(JsonElement root)
    {
        var state = root.ValueKind == JsonValueKind.Array
            ? new TrackingState { Entries = DeserializeLegacyTrackingEntries(root) }
            : root.Deserialize<TrackingState>(JsonOptions) ?? throw new JsonException("追踪配置不能为空");
        if (state.PurchasedEquipment is null || state.PurchasedEquipment.Any(string.IsNullOrWhiteSpace)
            || state.Entries is null || state.Lineups is null || state.Lineups.Any(l => l is null || string.IsNullOrEmpty(l.Id))
            || state.Lineups.Select(l => l.Id).Distinct().Count() != state.Lineups.Count
            || state.Entries.Any(e => e is null || e.Origins is null || e.Equipments is null
                || e.Origins.Any(o => o is null || o.LineupId is null || o.Equipments is null
                    || o.Placeholder is { } p && (string.IsNullOrWhiteSpace(p.GroupKey) || string.IsNullOrWhiteSpace(p.Label)
                        || p.RequiredCount <= 0))))
            throw new JsonException("追踪来源配置无效");
        if (state.Lineups.Any(l => TerminalUpgradeReminder.DataError(l.UpgradeReminders).Length > 0)
            || state.UpgradeReminderProgress is null
            || state.UpgradeReminderProgress.Any(p => p is null || string.IsNullOrEmpty(p.LineupId) || p.TargetLevel is < 2 or > 6)
            || state.UpgradeReminderProgress.Select(p => (p.LineupId, p.TargetLevel)).Distinct().Count() != state.UpgradeReminderProgress.Count)
            throw new JsonException("升本提醒追踪配置无效");
        foreach (var lineup in state.Lineups)
        {
            if (lineup.Stages is null || lineup.Stages.Any(s => s is null || string.IsNullOrWhiteSpace(s.Id) || string.IsNullOrWhiteSpace(s.Name)
                || s.StartRound.HasValue != s.EndRound.HasValue || s.StartRound < 1 || s.EndRound > 15 || s.StartRound > s.EndRound
                || s.RecommendedEquipments is null || s.RecommendedEquipments.Any(string.IsNullOrWhiteSpace))
                || lineup.Stages.Select(s => s.Id).Distinct().Count() != lineup.Stages.Count
                || (lineup.Stages.Count > 0 && (lineup.Stages.Count(s => s.IsFinal) != 1 || !lineup.Stages.Any(s => s.Id == lineup.SelectedStageId))))
                throw new JsonException("追踪阶段配置无效");
        }
        if (state.Entries.SelectMany(e => e.Origins).Any(o => o.StageId is null || (o.StageId.Length > 0
            && !state.Lineups.Any(l => l.Id == o.LineupId && l.Stages.Any(s => s.Id == o.StageId)))))
            throw new JsonException("追踪阶段来源无效");
        return state;
    }

    public async Task<TrackingState> LoadTrackingStateAsync(LineupEquipmentService equipmentRules)
    {
        var path = Path.Combine(DataDirectory, "tracking.json");
        string json;
        try { json = await File.ReadAllTextAsync(path); }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(); }
        using var document = JsonDocument.Parse(json);
        var state = ParseTrackingState(document.RootElement);
        var entries = state.Entries;
        var changed = false;
        foreach (var entry in entries.Where(e => e.Type == TrackingType.Operator))
        {
            var slot = new LineupSlot { OperatorName = entry.Name, Equipments = entry.Equipments,
                IsElite = entry.IsElite, TransformedCovenant = entry.TransformedCovenant };
            if (!equipmentRules.UpgradeSlot(slot)) continue;
            entry.TransformedCovenant = slot.TransformedCovenant;
            changed = true;
        }
        if (changed)
        {
            foreach (var name in entries.Where(e => e.Type == TrackingType.Operator && !e.IsAcquired).SelectMany(e => e.Equipments).Distinct().ToList())
                if (!entries.Any(e => e.Type == TrackingType.Equipment && e.Name == name))
                    entries.Add(new TrackingEntry { Name = name, Type = TrackingType.Equipment, IsManual = false });
            File.Copy(path, Backup($"tracking.json.pre-equipment-{Guid.NewGuid():N}.bak"));
            await SaveTrackingStateAsync(state);
        }
        return state;
    }

    public async Task<string?> LoadSkippedVersionAsync()
    {
        var path = Path.Combine(PreferencesDirectory, "skipped_version.txt");
        if (!File.Exists(path))
            return null;

        var tag = await File.ReadAllTextAsync(path);
        return tag.Trim();
    }

    public async Task SaveSkippedVersionAsync(string tag)
    {
        await SavePreferenceAsync("skipped_version.txt", tag.Trim());
    }

}
