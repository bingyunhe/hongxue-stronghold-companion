using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using HongxueCompanion.App.Converters;
using HongxueCompanion.App.Views;
using HongxueCompanion.App.Windows;
using HongxueCompanion.Core.Data;
using HongxueCompanion.Core.Models;
using HongxueCompanion.Core.Services;

namespace HongxueCompanion.App;

/// <summary>All publication is dispatcher-affine. The timer runs only while a validated
/// generation waits for a safe point, including native and nested modal dialogs.</summary>
internal sealed class GameDataReloadCoordinator : IDisposable
{
    internal sealed record Prepared(GameDataSnapshot Data, LiveFieldReader Reader, string[] Changed);
    private readonly HotDataStore _store;
    private readonly string _appVersion;
    private readonly Func<GameDataSnapshot, LiveFieldReader, bool> _trySwitchReaders;
    private readonly Action<GameDataSnapshot> _refresh;
    private readonly Func<bool> _busy;
    private readonly DispatcherTimer _retry = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly SemaphoreSlim _loading = new(1, 1);
    private Prepared? _pending;
    private bool _disposed;
    public GameDataSnapshot Current { get; private set; }
    public GameDataSnapshot? PendingSnapshot => _pending?.Data;
    public event Action<GameDataSnapshot>? SnapshotChanged;

    internal GameDataReloadCoordinator(HotDataStore store, string appVersion, GameDataSnapshot current,
        Func<GameDataSnapshot, LiveFieldReader, bool> trySwitchReaders, Action<GameDataSnapshot> refresh, Func<bool> busy)
    {
        _store = store;
        _appVersion = appVersion;
        Current = current;
        _trySwitchReaders = trySwitchReaders;
        _refresh = refresh;
        _busy = busy;
        _retry.Tick += (_, _) => TryApplyPending();
    }

    internal static async Task<Prepared> PrepareAsync(DataAssetResolver resolver,
        IReadOnlyDictionary<string, CustomRosterEntry>? selected, DataAssetResolver? previous = null)
    {
        var data = await GameDataSnapshot.LoadAsync(resolver, selected);
        var changed = resolver.ChangedAssetPaths(previous ?? DataAssetResolver.Builtin).ToArray();
        var reader = new LiveFieldReader(resolver, data.BoardData);
        try
        {
            if (resolver.IsHotDataActive) reader.ValidateTemplates();
            return new(data, reader, changed);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    internal static void Publish(Prepared prepared)
    {
        var data = prepared.Data;
        LocalPathToImageConverter.UseResolver(data.Resolver, prepared.Changed);
        SearchMatch.Apply(data.SearchIndex);
        EnemyCatalog.SetDefault(data.EnemyCatalog);
        CodexBounty.Apply(data.Bounties);
    }

    public Task StageAndActivateAsync(string stagingDir, DataManifest manifest) =>
        LoadAsync(validate => _store.StageAndActivate(stagingDir, manifest, _appVersion, validate));

    public Task ResetToBuiltinAsync() => LoadAsync(async validate =>
    {
        var prepared = await validate(_store.Builtin(_appVersion));
        _store.ResetToBuiltin();
        return prepared;
    });

    private async Task LoadAsync(Func<Func<DataAssetResolver, Task<Prepared>>, Task<Prepared>> load)
    {
        _retry.Dispatcher.VerifyAccess();
        await _loading.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var previous = Current.Resolver;
            _retry.Stop();
            var prepared = await Task.Run(() => load(resolver => PrepareAsync(resolver, null, previous)));
            if (_disposed) { prepared.Reader.Dispose(); return; }
            _pending?.Reader.Dispose();
            _pending = prepared;
        }
        finally
        {
            _loading.Release();
            if (_pending != null) _retry.Start();
        }
        TryApplyPending();
    }

    public bool TryApplyPending()
    {
        _retry.Dispatcher.VerifyAccess();
        if (_pending is not { } next || _loading.CurrentCount == 0 || _busy() || ComponentDispatcher.IsThreadModal ||
            Application.Current?.Windows.OfType<Window>().Any(w => w.IsVisible &&
                w is LineupEditorWindow or SklandPublishWindow or SklandDirectLoginWindow or CustomOperatorSelectionWindow) == true)
            return false;

        var custom = Current.Operators.Where(o => o.IsCustom).ToDictionary(o => o.Name);
        foreach (var op in next.Data.Operators.Where(o => o.IsCustom))
        {
            var old = custom.GetValueOrDefault(op.Name);
            op.SetRosterEntry(old?.RosterEntry);
            op.SetRunEntry(old?.CarriedThisRun, old?.RunEntry);
        }
        if (!_trySwitchReaders(next.Data, next.Reader)) return false;
        _pending = null;
        _retry.Stop();
        Publish(next);
        Current = next.Data;
        _refresh(Current);
        SnapshotChanged?.Invoke(Current);
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        _retry.Stop();
        _pending?.Reader.Dispose();
        _pending = null;
    }
}
