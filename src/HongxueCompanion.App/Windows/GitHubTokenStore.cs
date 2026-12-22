namespace HongxueCompanion.App.Windows;

internal sealed class GitHubTokenStore(string directory) : ProtectedSettingStore(directory, "github.token")
{
    public bool HasSavedToken => HasSavedValue;
}
