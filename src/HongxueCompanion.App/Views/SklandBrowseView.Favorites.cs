using System.IO;
using System.Windows;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App.Views;

public partial class SklandBrowseView
{
    private Task<SklandFilters>? filterRequest;
    private Task<SklandFavoritesSnapshot?>? favoritesState;
    private Task? favoritesSync;
    private CancellationTokenSource? favoritesCancellation;
    private SklandFavoritesCache FavoritesCache => new(session.Current!.FavoritesPath(session.DataDirectory));

    private async Task<SklandFilters> LoadFiltersAsync()
    {
        if (session.Current is not { } current) return await catalogue.LoadFiltersAsync();
        var resource = await session.Client.LoadGuideResourceAsync(current.Cred, current.Role, default);
        return SklandGuideCatalogue.ReadFilters(resource);
    }

    private async Task<SklandFilters> RequestFiltersAsync()
    {
        var request = filterRequest ??= LoadFiltersAsync();
        try { return await request; }
        finally { if (filterRequest == request) filterRequest = null; }
    }

    private async Task EnsureFiltersAsync()
    {
        if (options != null) return;
        var filters = await RequestFiltersAsync();
        if (options != null) return;
        options = filters;
        BuildFilter(Core, filters.Core);
        BuildFilter(Extra, filters.Extra);
        BuildFilter(Strategy, filters.Strategies);
        FilterStrategies();
    }

    internal async Task PrefetchAsync()
    {
        await session.LoadAsync();
        UpdateAccount();
        if (SignedIn || loading || loaded) return;
        await (prefetchedPage ??= PrefetchFirstPageAsync());
    }

    private async Task<SklandBrowsePage?> PrefetchFirstPageAsync()
    {
        try
        {
            await RequestFiltersAsync();
            return await catalogue.LoadAsync(null, SklandGuideQuery.Empty);
        }
        catch (Exception ex) when (GuideReadError(ex))
        {
            // The foreground read retries if the speculative request failed.
            AppLogger.Warn("Skland", $"预加载攻略列表失败: {ex.GetType().Name}");
            return null;
        }
    }

    private Task<SklandFavoritesSnapshot?> CachedFavorites() => favoritesState ??= Task.Run(FavoritesCache.Read);

    private void ShowFavorites(SklandFavoritesSnapshot snapshot)
    {
        var offset = ListScroll.VerticalOffset;
        guides.Clear();
        guides.AddRange(snapshot.Guides);
        loaded = true;
        next = null;
        Filter();
        ListScroll.ScrollToVerticalOffset(offset);
    }

    private async Task OpenFavoritesAsync(bool force)
    {
        if (session.Current is not { } current)
        {
            CountText.Text = "";
            Status.Text = session.LoadError ?? "请点击「登录」查看我的收藏。";
            return;
        }
        var state = CachedFavorites();
        var snapshot = await state;
        if (section != "collected" || state != favoritesState) return;
        if (snapshot != null && snapshot.Account == current.ArchiveKey && (options == null || snapshot.Season == options.Season))
        {
            if (!loaded) ShowFavorites(snapshot);
            Status.Text = snapshot.Updated == DateTimeOffset.UnixEpoch ? "本地收藏" : $"上次同步 {snapshot.Updated.ToLocalTime():MM-dd HH:mm}";
            if (snapshot.Season == options?.Season && !force && IsFresh(snapshot)) return;
        }
        else Status.Text = "正在读取收藏…";
        await (favoritesSync ??= SyncFavoritesAsync(current, force));
    }

    private static bool IsFresh(SklandFavoritesSnapshot snapshot) =>
        DateTimeOffset.Now - snapshot.Updated < TimeSpan.FromMinutes(30);

    private async Task SyncFavoritesAsync(SklandCredential current, bool force)
    {
        using var cancel = new CancellationTokenSource();
        favoritesCancellation = cancel;
        await Task.Yield(); // Publish the shared task before any synchronous completion or tab switch.
        UpdateAccount();
        try
        {
            await EnsureFiltersAsync();
            cancel.Token.ThrowIfCancellationRequested();
            var account = current.ArchiveKey;
            var old = await CachedFavorites();
            cancel.Token.ThrowIfCancellationRequested();
            if (old?.Account == account && old.Season == options!.Season)
            {
                if (!force && IsFresh(old)) return;
            }
            else if (section == "collected" && loaded) ResetFeed();
            if (section == "collected") Status.Text = "正在同步收藏…";
            var collected = new List<SklandBrowseGuide>();
            var ids = new HashSet<string>();
            var cursors = new HashSet<string>();
            string? cursor = null;
            do
            {
                var page = await session.Client.LoadGuidePageAsync(current.Cred, current.Role, "collected",
                    cursor, SklandGuideQuery.Empty, options!.Season, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                collected.AddRange(page.Guides.Where(g => ids.Add(g.Id)).Select(g => g with { IsCollected = true }));
                cursor = page.Next;
                if (cursor != null && !cursors.Add(cursor)) throw new InvalidDataException("官网重复返回同一页。");
                if (section == "collected" && cursor != null) Status.Text = $"正在同步收藏，已读取 {collected.Count} 篇…";
            } while (cursor != null);
            var snapshot = new SklandFavoritesSnapshot(account, options!.Season, DateTimeOffset.Now, collected);
            favoritesState = Task.FromResult<SklandFavoritesSnapshot?>(snapshot);
            if (section == "collected")
            {
                ShowFavorites(snapshot);
                Status.Text = $"同步完成 · {snapshot.Updated.ToLocalTime():HH:mm} · 共 {collected.Count} 篇";
            }
            try { FavoritesCache.Save(snapshot); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn("Skland", $"保存攻略收藏缓存失败: {ex.GetType().Name}");
                if (section == "collected") Status.Text = "收藏已更新，本次未能保存到本地。";
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            if (section == "collected" && favoritesCancellation == cancel && SignedIn) Status.Text = "已停止同步。";
        }
        catch (Exception ex) when (GuideReadError(ex))
        {
            AppLogger.Warn("Skland", $"全量同步攻略收藏失败: {ex.GetType().Name}");
            if (section == "collected" && favoritesCancellation == cancel) Status.Text = !SignedIn ? "账号已变化，请重新登录。"
                : (loaded ? "已保留上次收藏。" : "") + "同步失败，可点「同步收藏」重试。" + ex.Message;
        }
        finally
        {
            if (favoritesCancellation == cancel)
            {
                favoritesCancellation = null;
                favoritesSync = null;
                UpdateAccount();
            }
        }
    }

    private async Task UpdateFavoriteReactionAsync(SklandBrowseGuide guide, string kind, bool active)
    {
        var state = CachedFavorites();
        var snapshot = await state;
        if (state != favoritesState || session.Current == null || options == null) return;
        if (snapshot?.Account != session.Current.ArchiveKey || snapshot.Season != options.Season)
        {
            if (kind != "collected" || !active) return;
            // A single local addition is not a completed full sync.
            snapshot = new(session.Current.ArchiveKey, options.Season, DateTimeOffset.UnixEpoch, []);
        }
        var items = snapshot.Guides.ToList();
        int index = items.FindIndex(g => g.Id == guide.Id);
        if (kind == "collected" && active && index < 0) items.Insert(0, guide with { IsCollected = true });
        else if (kind == "collected" && !active && index >= 0) items.RemoveAt(index);
        else if (kind == "liked" && index >= 0) items[index] = items[index] with { IsLiked = active };
        else return;
        snapshot = snapshot with { Guides = items };
        favoritesState = Task.FromResult<SklandFavoritesSnapshot?>(snapshot);
        FavoritesCache.Save(snapshot);
    }
}
