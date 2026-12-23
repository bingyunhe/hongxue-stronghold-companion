using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

public partial class SklandDirectLoginWindow : Window
{
    private readonly SklandDirectClient client;
    private readonly SklandCredential? previous;
    private CancellationTokenSource? pending;
    private string? authorized;
    internal SklandCredential? Selection { get; private set; }

    internal SklandDirectLoginWindow(SklandDirectClient client, SklandCredential? previous)
    {
        this.client = client;
        this.previous = previous;
        InitializeComponent();
        WindowUiScale.PrepareCentered(this);
        Actions.Visibility = previous == null ? Visibility.Collapsed : Visibility.Visible;
        Finish.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => Start(previous?.Cred);
        Closed += (_, _) =>
        {
            pending?.Cancel();
            if (authorized != null && authorized != previous?.Cred && Selection == null)
                client.ClearSigningCache(authorized);
            Input.Clear();
            Qr.Source = null;
        };
    }

    private void OnMethod(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || e.Source != Methods) return;
        if (Methods.SelectedIndex == 0) Start(null);
        else
        {
            pending?.Cancel();
            Qr.Source = null;
            Hint.Text = "支持 Cred 或 Cred,Token 格式，只使用第一段。";
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => Start(null);

    private void OnPaste(object sender, RoutedEventArgs e)
    {
        var text = Input.Password;
        Input.Clear();
        Start(text);
    }

    private async void Start(string? input)
    {
        pending?.Cancel();
        using var operation = new CancellationTokenSource();
        pending = operation;
        var ct = operation.Token;
        Qr.Source = null;
        try
        {
            if (input == null)
            {
                Hint.Text = "正在获取二维码…";
                var scanId = await client.BeginScanAsync(ct);
                ct.ThrowIfCancellationRequested();
                Qr.Source = SklandLoginQr.Render(scanId);
                Hint.Text = "请使用森空岛 App 扫描二维码。";
                while (input == null)
                {
                    await Task.Delay(2000, ct);
                    var scan = await client.PollAsync(scanId, ct);
                    ct.ThrowIfCancellationRequested();
                    if (scan.State == SklandScanState.Expired)
                    {
                        Qr.Source = null;
                        Hint.Text = "二维码已过期，请刷新。";
                        return;
                    }
                    if (scan.State == SklandScanState.Scanned) Hint.Text = "已扫码，请在手机上确认登录。";
                    input = scan.Cred;
                }
            }
            var cred = SklandDirectClient.CleanCred(input);
            Hint.Text = "正在读取绑定角色…";
            var roles = await client.RolesAsync(cred, ct);
            ct.ThrowIfCancellationRequested();
            authorized = cred;
            Actions.Visibility = Visibility.Visible;
            Qr.Source = null;
            Methods.Visibility = Visibility.Collapsed;
            Roles.ItemsSource = roles;
            Roles.SelectedItem = roles.FirstOrDefault(r => r.Uid == previous?.Role.Uid)
                ?? roles.FirstOrDefault(r => r.IsDefault) ?? roles[0];
            RolePanel.Visibility = Visibility.Visible;
            Finish.Visibility = Visibility.Visible;
            Finish.IsEnabled = true;
            Hint.Text = "请选择角色。战绩、攻略浏览与发布共用此账号。";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (InvalidDataException ex)
        {
            if (!ct.IsCancellationRequested) Hint.Text = ex.Message;
        }
        finally
        {
            if (pending == operation) pending = null;
        }
    }

    private void OnFinish(object sender, RoutedEventArgs e)
    {
        if (authorized == null || Roles.SelectedItem is not SklandRole role) return;
        Selection = new(authorized, role, role.Uid == previous?.Role.Uid ? previous.ActivityId : "");
        DialogResult = true;
    }

    private void OnLogout(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }
}
