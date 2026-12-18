using System.Diagnostics;
using RoBIM.Manager.Core;

namespace RoBIM.Manager;

public sealed partial class ManagerBackend
{
    private Dictionary<string, ReleaseOffer> updateOffers = [];
    private readonly Dictionary<string, string> updateErrors = [];
    private bool RemoteUpdate(ButtonCard card) => card.Selected && (IndependentRelease(card)
        ? SelectedInView(card) && NativeReleaseState(card).Update is not null
        : OfferFor(card) is { } offer && ReleaseUpdates.IsNewer(card.SelectedVersion, card.SelectedChannel, offer));

    // Applying an explicitly chosen change does not opt into unrelated cached updates.
    private string RequestAutomaticRevitApply(bool native, bool pyRevit, bool layout = false)
    {
        if(batchUpdating){batchNeedsNative|=native;batchNeedsLayout|=layout;return "일괄 업데이트 준비 후 적용을 요청합니다.";}
        if (!ReloadBridge.RevitRunning()) return "변경 저장 완료 · 다음 Revit 시작 시 적용";
        var messages = new List<string>();
        if (native && File.Exists(Path.Combine(paths.Data, "NativeRevit", "pending.json")))
        {
            try { NativeCommands().RequestReload(includeCachedUpdates: false); messages.Add("도구 자동 적용 요청 완료"); }
            catch (Exception ex) { messages.Add("변경 준비 유지 · 자동 적용 요청 실패: " + ex.Message); }
        }
        if (pyRevit || layout)
        {
            try { messages.Add(new RibbonLayouts(paths).RequestRevit(pyRevit)); }
            catch (Exception ex) { messages.Add("배치/선택 저장 유지 · 자동 적용 요청 실패: " + ex.Message); }
        }
        return string.Join(" · ", messages.Count == 0 ? ["변경 저장 완료"] : messages) + " · Revit 대기 상태에서 처리하며 실제 응답 후 적용 완료로 표시합니다.";
    }

    private PackageRow[] UpdateTargets()
    {
        var registered = availablePackages.ToList();
        return registered.Where(p => p.Package.Host != "pyrevit" && !RevitRuntimePolicy.LegacyRoBIM(ExtensionCatalog.Tool(p.Repository, p.Package))).ToArray();
    }

    private sealed record UpdateCheck(string Id, ReleaseOffer? Offer, string? Error,
        bool CheckedTest = false, ReleaseOffer? Test = null, string? TestError = null, ReleaseOffer? Stable = null, string? StableError = null);
    private static UpdateCheck ChannelCheck(string id, string channel, ReleaseChannels channels)
    {
        var offer = channel == "test" ? channels.Test : channels.Stable;
        var error = channel == "test" ? channels.TestError : channels.StableError;
        return new(id, offer, error ?? (offer is null ? "기본 배포 구분의 ZIP이 없습니다." : null),
            true, channels.Test, channels.TestError, channels.Stable, channels.StableError);
    }

    private async Task<UpdateCheck[]> CheckVersions(ExtensionRepository target, ExtensionRepository source)
    {
        // All release packages and both channels share the same GitHub response.
        using var releases = target.Packages.Any(p => p.Distribution == "release")
            ? await ReleaseUpdates.ReleaseList(source) : null;
        var entries = new List<UpdateCheck>();
        foreach (var previous in target.Packages)
        {
            var id = ExtensionCatalog.Tool(target, previous).Id;
            try
            {
                var package = ReferenceEquals(target, source) ? previous : ExtensionCatalog.CurrentPackage(previous, source);
                if (package.Distribution != "release")
                    entries.Add(new(id, await ReleaseUpdates.Check(source, package), null));
                else if ((package.Host == "revit" || CadFeaturePackages.IsFeature(package)) && package.Channel is "stable" or "test")
                {
                    var channels = ReleaseUpdates.SelectChannels(releases!.RootElement, package);
                    entries.Add(ChannelCheck(id, package.Channel, channels));
                }
                else entries.Add(new(id, ReleaseUpdates.Select(releases!.RootElement, package), null));
            }
            catch (Exception ex) { entries.Add(new(id, null, ex.Message)); }
        }
        return entries.ToArray();
    }

    private void ApplyVersion(UpdateCheck entry)
    {
        // A partial refresh must not erase another program's offers or errors.
        updateErrors.Remove(entry.Id);
        if (entry.Offer is not null) updateOffers[entry.Id] = entry.Offer;
        else
        {
            updateErrors[entry.Id] = entry.Error ?? "조회 실패";
            WriteLog(entry.Id + " 최신 확인 실패: " + entry.Error);
            if (entry.CheckedTest && entry.TestError == null && entry.StableError == null) updateOffers.Remove(entry.Id);
        }
        if (!entry.CheckedTest) return;
        void ApplyChannel(Dictionary<string, ReleaseOffer> offers, Dictionary<string, string> errors, ReleaseOffer? offer, string? error)
        {
            if (error != null) { errors[entry.Id] = error; return; }
            errors.Remove(entry.Id);
            if (offer == null) offers.Remove(entry.Id); else offers[entry.Id] = offer;
        }
        ApplyChannel(stableOffers, stableOfferErrors, entry.Stable, entry.StableError);
        ApplyChannel(testOffers, testOfferErrors, entry.Test, entry.TestError);
    }

    private bool ReleaseChanged(UpdateCheck entry)
    {
        if (!entry.CheckedTest) return entry.Offer != null && updateOffers.TryGetValue(entry.Id, out var previous) && previous != entry.Offer;
        if (entry.TestError != null || entry.StableError != null) return false;
        if (entry.Offer == null && (entry.Stable != null || entry.Test != null)) return true;
        var stable = stableOffers.GetValueOrDefault(entry.Id);
        var test = testOffers.GetValueOrDefault(entry.Id);
        // No previous releases means this is the initial version baseline.
        return (stable != null || test != null) && (stable != entry.Stable || test != entry.Test);
    }

    private async Task RefreshWithUpdates(string? host = null)
    {
        string? summary = null;
        await Run(host == null ? "전체 새로고침" : "버전 확인", async () =>
        {
            var watch = Stopwatch.StartNew();
            int added = 0, warnings = 0;
            await LoadRegisteredPackages();
            if (host == null || !availablePackages.Any(p => p.Package.Host == host))
            {
                try
                {
                    var before = availablePackages.Select(p => p.Repository.Repository).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var discovery = await Task.Run(() => new RepositoryDiscovery(paths).Refresh());
                    warnings = discovery.Warnings.Length;
                    nextDiscovery = DateTimeOffset.UtcNow.AddHours(warnings == 0 ? 6 : 1);
                    added = discovery.Repositories.Count(r => !before.Contains(r.Repository));
                    availablePackages.Clear();
                    foreach (var repo in discovery.Repositories)
                        foreach (var package in repo.Packages) availablePackages.Add(new(repo, package));
                    foreach (var warning in discovery.Warnings) WriteLog("저장소 검색 확인 필요: " + warning);
                }
                catch (Exception error) { warnings++; WriteLog("저장소 검색 실패 · 기존 목록 유지: " + error.Message); }
            }
            var targets = ReleaseUpdates.Targets(UpdateTargets().Select(p => p.Repository with { Packages = [p.Package] }), host);
            using var gate = new SemaphoreSlim(4);
            var checks = targets.Select(async target =>
            {
                await gate.WaitAsync();
                try
                {
                    var source = host == null ? await ExtensionSources().Inspect("https://github.com/" + target.Repository) : target;
                    if (host == null) foreach (var p in target.Packages) ExtensionCatalog.CurrentPackage(p, source);
                    var entries = await CheckVersions(target, source);
                    if (host != null && entries.Any(ReleaseChanged))
                    {
                        var changed = await ExtensionSources().Inspect("https://github.com/" + target.Repository);
                        // A promotion can also change the default channel in robim-package.json.
                        for (var i = 0; i < target.Packages.Length; i++)
                        {
                            var current = ExtensionCatalog.CurrentPackage(target.Packages[i], changed);
                            var entry = entries[i];
                            if (entry.CheckedTest && current.Channel != target.Packages[i].Channel)
                                entries[i] = ChannelCheck(entry.Id, current.Channel, new ReleaseChannels(
                                    entry.Stable, entry.Test, entry.StableError, entry.TestError));
                        }
                        return (Source: (ExtensionRepository?)changed, Entries: entries);
                    }
                    return (Source: host == null ? source : null, Entries: entries);
                }
                catch (Exception ex)
                {
                    return (Source: (ExtensionRepository?)null, Entries: target.Packages.Select(p =>
                        new UpdateCheck(ExtensionCatalog.Tool(target, p).Id, null, ex.Message)).ToArray());
                }
                finally { gate.Release(); }
            }).ToArray();
            int done = 0;
            long lastRender = 0;
            var ids = new HashSet<string>();
            await foreach (var check in Task.WhenEach(checks))
            {
                var result = await check;
                if (disposed) return;
                if (result.Source != null)
                {
                    try { ExtensionSources().Register(result.Source); }
                    catch (Exception ex) { warnings++; WriteLog("저장소 등록 정보 갱신 실패: " + ex.Message); }
                }
                foreach (var entry in result.Entries)
                {
                    ids.Add(entry.Id);
                    ApplyVersion(entry);
                    if (entry.Error != null || entry.TestError != null || entry.StableError != null) warnings++;
                }
                done++;
                if (done == 1 || watch.ElapsedMilliseconds - lastRender >= 350)
                {
                    lastRender = watch.ElapsedMilliseconds;
                    footerText = $"버전 확인 중 · 저장소 {done}/{targets.Length}";
                    BackendChanged?.Invoke();
                }
            }
            if (added > 0 && teamAccess != null) await teamAccess.RefreshTools();
            await RefreshStatuses();
            var cards = CommandInventory().Where(c => ids.Contains(c.Owner.Status.Tool.Id)).ToArray();
            var scope = host == null ? $"전체 · 새 저장소 {added}개" : host == "revit" ? "Revit" : "AutoCAD";
            summary = $"{scope} · 저장소 {done}개 · 업데이트 {cards.Count(c => AppearanceFor(c).Update)}개" +
                $" · 새 TEST {(CanUseTest ? cards.Count(NewTestAvailable) : 0)}개 · {watch.Elapsed.TotalSeconds:F1}초" +
                (warnings == 0 ? "" : $" · 조회 주의 {warnings}건 (작업 기록 확인)");
            WriteLog(summary);
        });
        if (summary != null) { footerText = summary; BackendChanged?.Invoke(); }
    }
}
