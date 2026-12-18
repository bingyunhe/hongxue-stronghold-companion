using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

internal sealed class SklandSessionWindow : Window
{
    internal const string Home = "https://game.skland.com/arknights/stronghold-guide";
    private const string HistoryPath = "/web/v1/game/garrison/guide/history-log";
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token,
        [MarshalAs(UnmanagedType.LPWStr)] out string path);

    internal static string UserProfile
    {
        get
        {
            // FOLDERID_LocalAppDataLow is the per-user, non-roaming location for a restricted browser host.
            SHGetKnownFolderPath(new Guid("A520A1A4-1780-4FF6-BD18-167343C5AF16"), 0, IntPtr.Zero, out var localLow);
            return Path.Combine(localLow, "HongxueCompanion", "Skland", "Browser");
        }
    }
    internal string Profile { get; }
    private readonly WebView2 browser = new();
    private readonly TextBlock hint = new() { Text = "请在森空岛官网完成验证，再点击「完成登录」。", Margin = new Thickness(8) };
    private readonly Button done = new() { Content = "完成登录", Margin = new Thickness(8) };
    private TaskCompletionSource<bool>? login;
    private Task? initializing;
    private readonly SemaphoreSlim pageAccess = new(1);
    private readonly DispatcherTimer idle = new() { Interval = TimeSpan.FromSeconds(1) };
    private Task suspending = Task.CompletedTask;
    private int pageUsers;
    private bool disposed;
    private static readonly string Bridge = ReadBridge();
    internal string? AccountId { get; private set; }
    internal event Action? AccountInvalidated;
    internal string? AvatarUrl { get; private set; }
    internal string? Nickname { get; private set; }

    private static string ReadBridge()
    {
        var assembly = typeof(SklandSessionWindow).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream(assembly.GetManifestResourceNames()
            .Single(n => n.EndsWith(".SklandGuideSession.js", StringComparison.Ordinal)))!);
        return reader.ReadToEnd();
    }

    internal SklandSessionWindow(Window owner, string profile)
    {
        Profile = profile;
        Owner = owner;
        Title = "森空岛官网登录";
        Width = 860; Height = 700;
        MinWidth = 400; MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var panel = new DockPanel();
        var bar = new DockPanel();
        bar.SetResourceReference(Panel.BackgroundProperty, "PanelBackgroundBrush");
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        done.SetResourceReference(StyleProperty, "DialogPrimaryButton");
        DockPanel.SetDock(done, Dock.Right);
        bar.Children.Add(done); bar.Children.Add(hint);
        DockPanel.SetDock(bar, Dock.Top);
        panel.Children.Add(bar); panel.Children.Add(browser);
        Content = new Border { Child = panel };
        done.Click += async (_, _) =>
        {
            done.IsEnabled = false;
            try
            {
                if (await ReadAccountAsync()) { Hide(); login?.TrySetResult(true); }
                else hint.Text = "尚未取得登录账号，请在官网完成登录后重试。";
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            { hint.Text = ex.Message; }
            finally { done.IsEnabled = true; }
        };
        Closing += (_, e) =>
        {
            if (disposed || !Owner.IsVisible && login == null) return;
            e.Cancel = true; Hide(); login?.TrySetResult(false);
        };
        idle.Tick += (_, _) =>
        {
            idle.Stop();
            if (!disposed && !IsVisible && pageUsers == 0) suspending = SuspendAsync();
        };
        owner.Closed += (_, _) => { disposed = true; idle.Stop(); login?.TrySetResult(false); browser.Dispose(); Close(); };
    }

    private async Task SuspendAsync()
    {
        try { await browser.CoreWebView2.TrySuspendAsync(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotImplementedException)
        { if (!disposed) AppLogger.Warn("Skland", $"Browser suspension unavailable ({ex.HResult:X8})."); }
    }

    // All callers run on the window dispatcher. Count overlapping requests, including navigation.
    private async Task EnterPageAsync()
    {
        pageUsers++;
        idle.Stop();
        await suspending;
        if (disposed) throw new ObjectDisposedException(nameof(SklandSessionWindow));
        try
        {
            if (browser.CoreWebView2.IsSuspended) browser.CoreWebView2.Resume();
        }
        catch (NotImplementedException) { /* Older runtimes cannot suspend the page. */ }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        { throw new IOException("无法恢复森空岛页面，请重试。", ex); }
    }

    private void LeavePage()
    {
        if (--pageUsers == 0 && !disposed && !IsVisible) idle.Start();
    }

    internal async Task InitializeAsync()
    {
        try { await (initializing ??= InitializeBrowserAsync()); }
        catch { initializing = null; throw; }
    }

    private async Task InitializeBrowserAsync()
    {
        // Create the WPF control's HWND before the hidden session is used to restore an account.
        bool starting = browser.CoreWebView2 == null;
        if (starting)
        {
            ShowActivated = false;
            var handle = new WindowInteropHelper(this).EnsureHandle();
            // WebView2 needs a shown HWND. Cloak its desktop surface before WPF can present the first frame.
            SystemBorder.SetCloaked(handle, true);
            try
            {
                Show();
                await Dispatcher.InvokeAsync(UpdateLayout, System.Windows.Threading.DispatcherPriority.Loaded);
                Directory.CreateDirectory(Profile);
                var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Profile);
                await browser.EnsureCoreWebView2Async(env);
            }
            finally
            {
                if (!disposed)
                {
                    Hide();
                    SystemBorder.SetCloaked(handle, false);
                    ShowActivated = true;
                }
            }
        }
        var web = browser.CoreWebView2!;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        await NavigateAsync(Home);
    }

    private async Task NavigateAsync(string url)
    {
        var web = browser.CoreWebView2!;
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Navigated(object? sender, CoreWebView2NavigationCompletedEventArgs e) =>
            ready.TrySetResult(e.IsSuccess);
        web.NavigationCompleted += Navigated;
        try
        {
            await EnterPageAsync();
            web.Navigate(url);
            if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(35))) throw new IOException("森空岛官网加载失败。");
        }
        finally { web.NavigationCompleted -= Navigated; LeavePage(); }
    }

    internal async Task<bool> LoginAsync()
    {
        await InitializeAsync();
        if (login != null) { Activate(); return await login.Task; }
        if (await ReadAccountAsync()) return true;
        if (login != null) { Activate(); return await login.Task; }
        var pending = login = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await EnterPageAsync();
            Show(); Activate();
            // Let the player interact with the first-party dialog, including if they cancel it.
            _ = CallLoginAsync(pending);
            return await pending.Task;
        }
        finally { pending.TrySetResult(false); login = null; LeavePage(); }
    }

    private async Task CallLoginAsync(TaskCompletionSource<bool> pending)
    {
        try
        {
            // LoginAsync owns the page until the dialog completes or is cancelled.
            await CallOnPageAsync("login", new { }, TimeSpan.FromMinutes(5), pending.Task);
            if (!pending.Task.IsCompleted && await ReadAccountAsync() && !pending.Task.IsCompleted)
            { Hide(); pending.TrySetResult(true); }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        { if (!pending.Task.IsCompleted) hint.Text = "请在官网点「未登录」，登录后点「完成登录」。"; }
    }

    internal async Task<bool> ReadAccountAsync()
    {
        var user = await CallAsync("account", new { });
        AccountId = user.ValueKind == JsonValueKind.Null ? null : user.GetProperty("id").GetString();
        AvatarUrl = AccountId != null && user.TryGetProperty("avatar", out var avatar)
            && Uri.TryCreate(avatar.GetString(), UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps
            ? url.AbsoluteUri : null;
        Nickname = AccountId == null ? null : user.GetProperty("name").GetString();
        return AccountId != null;
    }

    internal async Task RestoreAccountAsync()
    {
        await InitializeAsync();
        try { await ReadAccountAsync(); }
        catch
        {
            // Retry navigation as well if the page loaded but its account module did not.
            initializing = null;
            throw;
        }
    }

    internal async Task SignOutAsync()
    {
        await pageAccess.WaitAsync();
        try
        {
            await EnterPageAsync();
            await browser.CoreWebView2.Profile.ClearBrowsingDataAsync();
            AccountId = Nickname = AvatarUrl = null;
            initializing = null;
        }
        finally { LeavePage(); pageAccess.Release(); }
    }

    internal async Task<JsonElement> CallAsync(string command, object args, TimeSpan? timeout = null)
    {
        await pageAccess.WaitAsync();
        try
        {
            await EnterPageAsync();
            return await CallOnPageAsync(command, args, timeout);
        }
        finally { LeavePage(); pageAccess.Release(); }
    }

    private async Task<JsonElement> CallOnPageAsync(string command, object args, TimeSpan? timeout = null, Task? dialogClosed = null)
    {
        var web = browser.CoreWebView2;
        if (!Uri.TryCreate(web.Source, UriKind.Absolute, out var location) || location.GetLeftPart(UriPartial.Authority) != "https://game.skland.com")
            throw new IOException("请完成官网登录并返回攻略站。");
        var id = Guid.NewGuid().ToString("N");
        var expectedAccount = AccountId;
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Received(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out var source) || source.GetLeftPart(UriPartial.Authority) != "https://game.skland.com") return;
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("requestId", out var requestId) || requestId.GetString() != id) return;
            if (root.TryGetProperty("error", out var error))
            {
                if (expectedAccount != null && expectedAccount == AccountId && root.TryGetProperty("changed", out var changed) && changed.GetBoolean())
                {
                    AccountId = Nickname = AvatarUrl = null;
                    AccountInvalidated?.Invoke();
                }
                completion.TrySetException(new IOException(error.GetString()));
            }
            else completion.TrySetResult(root.GetProperty("value").Clone());
        }
        web.WebMessageReceived += Received;
        try
        {
            var input = JsonSerializer.Serialize(args);
            await web.ExecuteScriptAsync($"void (async()=>{{if(location.origin!=='https://game.skland.com')return; const requestId='{id}'; {Bridge}; try{{const value=await runGuideCommand('{command}',{input});chrome.webview.postMessage({{requestId,value}})}}catch(e){{chrome.webview.postMessage({{requestId,changed:e.name==='GuideAccountChanged',error:String(e.message || '官网操作失败。').slice(0,240)}})}}}})()");
            var limit = timeout ?? TimeSpan.FromSeconds(30);
            if (dialogClosed == null) return await completion.Task.WaitAsync(limit);
            if (await Task.WhenAny(completion.Task, dialogClosed).WaitAsync(limit) == dialogClosed)
                return default;
            return await completion.Task;
        }
        finally { web.WebMessageReceived -= Received; }
    }

    internal async Task<SklandBrowsePage> LoadAsync(string section, string? cursor, SklandGuideQuery query, CancellationToken ct, string? season = null)
    {
        var data = await CallAsync("list", new { accountId = AccountId, section, cursor, season, sortType = query.SortType,
            titleKeyword = query.Title, seasonBondId = query.Core, regularBondIds = query.Extra, strategyId = query.Strategy }).WaitAsync(ct);
        return SklandGuideCatalogue.ReadPage(data, cursor);
    }

    internal async Task<SklandHistoryRecord[]> LoadHistoryAsync(string accountId)
    {
        await pageAccess.WaitAsync();
        try
        {
            await EnterPageAsync();
            if (AccountId != accountId) throw new IOException("当前账号已变化，请重新同步。");
            await CallOnPageAsync("history-role", new { accountId });
            var raw = await CaptureHistoryAsync("history", accountId);
            if (raw is { ValueKind: JsonValueKind.Object } envelope && envelope.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var firstCode) && firstCode == 10001)
            {
                await CallOnPageAsync("history-role", new { accountId });
                raw = await CaptureHistoryAsync("history", accountId);
                if (raw is not { ValueKind: JsonValueKind.Object })
                    throw new IOException("首次同步返回业务码 10001，重新读取角色后未收到新的战绩响应。");
                if (raw.Value.TryGetProperty("code", out var retry) && retry.ValueKind == JsonValueKind.Number
                    && retry.TryGetInt32(out var rejected) && rejected != 0)
                    throw new InvalidDataException($"已重新读取游戏角色，森空岛仍未提供战绩（业务码 {rejected}）。");
            }
            if (raw is { ValueKind: JsonValueKind.False })
            {
                var returnPage = browser.CoreWebView2.Source;
                try
                {
                    await NavigateAsync(Home + "/edit");
                    await CallOnPageAsync("history-role", new { accountId });
                    raw = await CaptureHistoryAsync("history-editor", accountId);
                }
                finally
                {
                    try { await NavigateAsync(returnPage); }
                    catch (Exception ex) when (ex is IOException or TimeoutException)
                    {
                        // Reconnect from the home page if the network drops during restoration.
                        initializing = null;
                    }
                }
            }
            if (raw == null) throw new IOException("没有收到森空岛历史战绩响应，请稍后重试。");

            var records = SklandHistoryService.Parse(raw.Value);
            if (records.Length == 0) return records;
            var groups = records.GroupBy(record => (record.SeasonId, record.VersionId)).ToArray();
            var versions = groups.Select((group, index) => new
            {
                key = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                seasonId = group.Key.SeasonId, versionId = group.Key.VersionId,
                charIds = group.SelectMany(record => record.Operators).Select(op => op.CharId).Distinct(),
                equipIds = group.SelectMany(record => record.EquipmentIds).Distinct(),
                bondIds = group.SelectMany(record => record.Covenants).Select(bond => bond.Id).Distinct(),
                skillIds = group.SelectMany(record => record.Operators).Select(op => op.SkillId).Where(id => id.Length > 0).Distinct(),
                moduleIds = group.SelectMany(record => record.Operators).Select(op => op.ModuleId).Where(id => id.Length > 0).Distinct()
            }).ToArray();
            try
            {
                var result = await CallOnPageAsync("history-resources", new { accountId, versions }, TimeSpan.FromSeconds(12));
                var names = result.Deserialize<Dictionary<string, SklandHistoryNames>>()!;
                return groups.SelectMany((group, index) =>
                    group.Select(record => record with { Names = names.GetValueOrDefault(versions[index].key) })).ToArray();
            }
            catch (Exception ex) when (AccountId == accountId && (ex is IOException or TimeoutException or JsonException))
            {
                // Historical resource tables can be retired even while the match itself is still returned.
                return records;
            }
        }
        finally { LeavePage(); pageAccess.Release(); }
    }

    private async Task<JsonElement?> CaptureHistoryAsync(string command, string accountId)
    {
        var web = browser.CoreWebView2;
        var response = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool received = false;
        async void Receive(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (received || e.Request.Method != "GET" || !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps || uri.Host is not ("zonai.skland.com" or "game.skland.com")
                || uri.AbsolutePath != HistoryPath || uri.Query.Contains("recordId=", StringComparison.Ordinal)) return;
            received = true;
            try
            {
                using var stream = await e.Response.GetContentAsync();
                if (stream == null) throw new IOException("森空岛返回了空的历史战绩响应。");
                // The WebView2 COM stream requires synchronous reads at buffer offset zero.
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                copy.Position = 0;
                using var json = JsonDocument.Parse(copy);
                response.TrySetResult(json.RootElement.Clone());
            }
            catch (Exception ex) when (ex is IOException or JsonException or COMException or InvalidOperationException)
            { response.TrySetException(new InvalidDataException("无法读取森空岛历史战绩响应。", ex)); }
        }
        web.WebResourceResponseReceived += Receive;
        try
        {
            JsonElement result = default;
            try { result = await CallOnPageAsync(command, new { accountId }, TimeSpan.FromSeconds(17)); }
            catch (Exception ex) when (AccountId == accountId && (ex is IOException or TimeoutException) && (received || command == "history"))
            {
                // The official decoder can fail after a valid response, or the method may have moved.
            }
            if (result.ValueKind == JsonValueKind.Object) return result;
            if (result.ValueKind == JsonValueKind.False) return result;
            try { return await response.Task.WaitAsync(TimeSpan.FromSeconds(command == "history" ? 5 : 15)); }
            catch (TimeoutException) when (command == "history" && !received) { return null; }
        }
        finally { web.WebResourceResponseReceived -= Receive; }
    }
}
