using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

public partial class SklandPublishWindow : Window
{
    private readonly SklandPublishDraft draft;
    private readonly SklandAccountSession session;
    private readonly SklandCredential? credential;
    private readonly string receipt;
    private JsonElement resource;
    private bool sending;

    internal SklandPublishWindow(Lineup lineup, IReadOnlyList<Strategy> strategies, SklandAccountSession session,
        CovenantCalculator calculator)
    {
        draft = SklandPublishDraft.FromLineup(lineup);
        this.session = session;
        credential = session.Current;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential?.ArchiveKey + "/" + lineup.Id)));
        receipt = Path.Combine(session.DataDirectory, "SklandSubmissions", key + ".json");
        InitializeComponent();
        WindowUiScale.PrepareCentered(this);
        Account.Text = "发布账号 · " + (credential?.Role.Label ?? "尚未登录");
        DraftTitle.Text = draft.Title;
        var names = draft.StrategyIds.Select(id => strategies.FirstOrDefault(s => s.Id == id)?.Name ?? id).ToArray();
        StrategyText.Text = "首选策略 · " + (names.FirstOrDefault() ?? "未指定") +
            (names.Length > 1 ? "\n备选策略 · " + string.Join("、", names.Skip(1)) : "");
        RenderStages(SklandPublishDraft.PublishStages(lineup).Select(stage =>
            calculator.Compute(new Lineup { Slots = stage.Slots }).Where(bond => bond.Activated)
                .Select(bond => bond.Name).ToArray()).ToArray());
        Loaded += async (_, _) => await PrepareAsync();
        Closing += (_, e) => { if (sending) e.Cancel = true; };
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    internal void RenderStages(string[][] bonds)
    {
        StageList.ItemsSource = draft.Tabs.Select((stage, index) => new
        {
            Heading = stage.Final ? "成型阵容" : $"{stage.Name} · 第 {stage.Start}–{stage.End} 回合",
            Operators = "干员 · " + string.Join("、", stage.Operators.Select(op => op.Name + (op.Elite ? "（精锐）" : ""))),
            Gear = "需求装备 · " + (stage.Gear.Length > 0 ? string.Join("、", stage.Gear) : "无"),
            Bonds = "达成盟约 · " + (bonds[index].Length > 0 ? string.Join("、", bonds[index]) : "无"),
            Notes = stage.Notes
        }).ToList();
    }

    private async Task PrepareAsync()
    {
        Submit.IsEnabled = false;
        if (credential == null) { Status.Text = "重新登录后可提交。"; return; }
        try
        {
            var existing = File.Exists(receipt) ? await File.ReadAllTextAsync(receipt) : null;
            if (existing != null)
            {
                using var doc = JsonDocument.Parse(existing);
                var record = doc.RootElement;
                string? guideId = record.TryGetProperty("guideId", out var id) ? id.GetString() : null;
                if (!string.IsNullOrEmpty(guideId))
                {
                    Status.Text = "此阵容已提交，可到「我发布的」查看审核状态。";
                    ShowGuideLink(guideId);
                    return;
                }
                Status.Text = "上次提交结果待核对。请先在「我发布的」确认。";
                if (MessageBox.Show(this, "如果官网已有这篇攻略，请取消。已在「我发布的」核实没有这篇攻略，并准备重新提交？",
                    "核对上次提交", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                File.Delete(receipt);
            }
            var access = await session.Client.CanCreateGuideAsync(credential.Cred, credential.Role, default);
            if (!access.CanCreate)
            {
                AppLogger.Warn("Skland", "当前账号暂无攻略发布资格。");
                Status.Text = string.IsNullOrWhiteSpace(access.Reason) ? "此账号暂无发布资格，请核对绑定角色和攻略站发布规则。" : access.Reason;
                return;
            }
            resource = await session.Client.LoadGuideResourceAsync(credential.Cred, credential.Role, default);
            _ = draft.CreateBody(resource);
            Status.Text = "提交后由森空岛审核。";
            Submit.IsEnabled = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or TimeoutException or JsonException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Skland", $"检查发布资格或准备攻略资源失败: {ex.GetType().Name}");
            Status.Text = ex.Message;
        }
    }

    private void ShowGuideLink(string id)
    {
        CopyGuide.Tag = "https://game.skland.com/arknights/stronghold-guide/detail?header=0&guideId=" + Uri.EscapeDataString(id);
        Submit.Visibility = Visibility.Collapsed;
        CopyGuide.Visibility = Visibility.Visible;
    }

    private void OnCopyGuide(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText((string)CopyGuide.Tag); Status.Text = "攻略链接已复制。"; }
        catch (System.Runtime.InteropServices.ExternalException) { Status.Text = "剪贴板正被占用，请再点一次。"; }
    }

    private async void OnSubmit(object sender, RoutedEventArgs e)
    {
        var title = DraftTitle.Text.Trim();
        if (title.Length is 0 or > 40 || Original.IsChecked != true) { Status.Text = "请填写 1–40 字的标题并确认发布权。"; return; }
        if (sending || !Submit.IsEnabled) return;
        if (credential == null || session.Current?.ArchiveKey != credential.ArchiveKey || session.Current.Cred != credential.Cred)
        {
            Status.Text = "账号已变化，请重新打开发布窗口。";
            return;
        }
        sending = true;
        Submit.IsEnabled = false;
        bool recorded = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
            var pending = JsonSerializer.SerializeToUtf8Bytes(new { title, state = "pending", attempt = Guid.NewGuid() });
            using (var file = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(pending);
            recorded = true;
            string id;
            try
            {
                id = await session.Client.CreateGuideAsync(credential.Cred, credential.Role,
                    draft with { Title = title, Scope = Scope.Text.Trim() }, resource, default);
            }
            catch (SklandGuideRejectedException ex)
            {
                Status.Text = ex.Message;
                try
                {
                    if (File.ReadAllBytes(receipt).AsSpan().SequenceEqual(pending)) File.Delete(receipt);
                }
                catch (FileNotFoundException) { /* The attempt no longer has a receipt. */ }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                {
                    AppLogger.Warn("Skland", $"清理本次发布回执失败: {cleanup.GetType().Name}");
                    Status.Text += " 未能清理本次回执，请检查目录权限。";
                }
                return;
            }
            var pendingFile = receipt + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(pendingFile, JsonSerializer.Serialize(new { guideId = id, title, state = "submitted" }));
                File.Move(pendingFile, receipt, true);
            }
            finally { File.Delete(pendingFile); }
            Status.Text = "已提交森空岛审核，可在「我发布的」查看。";
            ShowGuideLink(id);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or TimeoutException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            AppLogger.Warn("Skland", $"提交攻略失败: {ex.GetType().Name}");
            Status.Text = recorded ? "提交结果待核对，请查看「我发布的」。" + ex.Message : ex.Message;
        }
        finally { sending = false; }
    }
}
