using System.IO;
using System.Security.Cryptography;
using System.Windows;

namespace HongxueCompanion.App.Windows;

public partial class SidePanelWindow
{
    private void RefreshGitHubTokenStatus()
    {
        GitHubTokenStatus.Text = "已保存（本机加密）· 留空保存可清除";
        GitHubTokenStatus.Visibility = _githubToken.HasSavedToken ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnSaveGitHubToken(object sender, RoutedEventArgs e)
    {
        SaveGitHubTokenButton.IsEnabled = GitHubTokenBox.IsEnabled = false;
        try
        {
            await _githubToken.SaveAsync(GitHubTokenBox.Password);
            RefreshGitHubTokenStatus();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            GitHubTokenStatus.Text = "保存失败，请检查 Windows 用户和设置目录权限。";
            GitHubTokenStatus.Visibility = Visibility.Visible;
        }
        finally
        {
            GitHubTokenBox.Clear();
            SaveGitHubTokenButton.IsEnabled = GitHubTokenBox.IsEnabled = true;
        }
    }
}
