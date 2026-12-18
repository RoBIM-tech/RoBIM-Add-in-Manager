using RoBIM.Manager.Core;

namespace RoBIM.Manager;

public sealed partial class ManagerBackend
{
    private readonly System.Windows.Threading.DispatcherTimer discoveryTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private DateTimeOffset nextDiscovery;
    private bool discovering;

    private async void OnDiscoveryTick(object? sender, EventArgs args)
    {
        if (discovering || busy || refreshingSnapshot || disposed || !Allowed || !authenticated ||
            !snapshotVerified || checkingAccess || DateTimeOffset.UtcNow < nextDiscovery) return;
        discovering = true;
        var account = connectedLogin;
        var started = DateTimeOffset.UtcNow;
        try
        {
            var catalog = new RepositoryDiscovery(paths);
            var settings = catalog.Settings();
            var found = await Task.Run(() => catalog.FindAdditions());
            if (disposed || busy || refreshingSnapshot || !Allowed || !authenticated || account != connectedLogin ||
                started < nextDiscovery) return;
            var current = catalog.Settings();
            if (settings.IncludeConnectedAccount != current.IncludeConnectedAccount ||
                !settings.Publishers.SequenceEqual(current.Publishers)) return;
            nextDiscovery = started.AddHours(found.Warnings.Length == 0 ? 6 : 1);
            foreach (var warning in found.Warnings) WriteLog("자동 검색 확인 필요: " + warning);
            if (found.Repositories.Count == 0) return;
            var sources = ExtensionSources();
            var registered = sources.Registered();
            var additions = found.Repositories.Where(r => !registered.Any(old => old.Repository.Equals(r.Repository, StringComparison.OrdinalIgnoreCase))
                && !RepositoryDiscovery.Conflicts(r, registered)).ToArray();
            if (additions.Length == 0) return;
            refreshingSnapshot = true;
            try
            {
                foreach (var repository in additions) sources.Register(repository);
                await LoadRegisteredPackages(force: true);
                await RefreshProductListAsync();
                WriteLog($"새 저장소 {additions.Length}개 자동 검색");
            }
            finally { refreshingSnapshot = false; }
            if (teamAccess != null && !disposed) await teamAccess.RefreshTools();
            if (!disposed) BackendChanged?.Invoke();
        }
        catch (Exception ex)
        {
            nextDiscovery = DateTimeOffset.UtcNow.AddHours(1);
            if (!disposed) WriteLog("자동 검색 보류: " + ex.Message);
        }
        finally { discovering = false; }
    }
}
