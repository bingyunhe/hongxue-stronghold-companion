using System.IO;
using System.Windows;
using System.Windows.Controls;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    internal void InitUpdateProxy(Uri? proxy)
    {
        UpdateService.SetCustomProxy(proxy);
        UpdateProxyBox.Text = proxy?.OriginalString ?? "";
        UpdateProxyStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        UpdateProxyStatus.Text = proxy is null
            ? "仅用于检查更新与下载；支持 HTTP / SOCKS5，留空则自动跟随系统代理。"
            : "已启用更新代理（仅更新与下载）；留空保存可恢复跟随系统代理。";
    }

    private async void OnSaveUpdateProxy(object sender, RoutedEventArgs e)
    {
        SaveUpdateProxyButton.IsEnabled = UpdateProxyBox.IsEnabled = false;
        try
        {
            InitUpdateProxy(await _settingsManager.SaveUpdateProxyAsync(UpdateProxyBox.Text));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            UpdateProxyStatus.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            UpdateProxyStatus.Text = ex is InvalidDataException
                ? "代理地址无效，请输入如 http://127.0.0.1:7890 或 socks5://127.0.0.1:7890"
                : "保存失败，请检查 Windows 用户和设置目录权限。";
        }
        finally { SaveUpdateProxyButton.IsEnabled = UpdateProxyBox.IsEnabled = true; }
    }
}
