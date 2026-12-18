using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RoBIM.Manager.Core;

public sealed record ManagerUpdate(string Version, long AssetId, string Digest, long PatchAssetId = 0, string PatchDigest = "", long PatchManifestAssetId = 0, string PatchManifestDigest = "");
public sealed record ManagerPatchManifest(int SchemaVersion, string Version, string RuntimeVersion, Dictionary<string, string> Files);
public sealed record ManagerUpdateRequest(string Installer, string Digest, string Directory, int ParentId, long ParentStarted, string ManifestDigest = "");

public static class ManagerUpdates
{
    private static readonly System.Net.Http.HttpClient PublicClient = new() { Timeout = TimeSpan.FromMinutes(3) };
    private static async Task<System.Net.Http.HttpResponseMessage> PublicRequest(string path, string accept = "application/vnd.github+json")
    {
        using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, "https://api.github.com" + path);
        request.Headers.UserAgent.ParseAdd("RoBIM-Manager/1.0");
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        var response = await PublicClient.SendAsync(request, System.Net.Http.HttpCompletionOption.ResponseHeadersRead);
        if (!response.IsSuccessStatusCode) { var status = response.StatusCode; response.Dispose(); throw new IOException($"GitHub 업데이트 조회 실패 ({(int)status})"); }
        return response;
    }
    private const string Repository = "/repos/RoBIM-tech/RoBIM-Add-in-Manager";
    public static ManagerUpdate? Select(JsonElement releases, string current, bool allowPrerelease = false)
    {
        ManagerUpdate? selected = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            var prerelease = release.GetProperty("prerelease").GetBoolean();
            if (prerelease && !allowPrerelease && !current.Contains('-')) continue;
            var version = (release.GetProperty("tag_name").GetString() ?? "").TrimStart('v');
            if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$")) continue;
            if (!ReleaseUpdates.IsNewer(current, "", new(version, prerelease ? "test" : "stable"))) continue;
            var allAssets = release.GetProperty("assets").EnumerateArray().ToArray();
            var assets = allAssets.Where(a => a.GetProperty("name").GetString() == "RoBIM-Manager-Setup.exe").ToArray();
            if (assets.Length != 1) continue;
            var asset = assets[0]; var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            if (!Regex.IsMatch(digest, "^sha256:[a-fA-F0-9]{64}$") || asset.GetProperty("id").GetInt64() <= 0) continue;
            long patchAssetId = 0, manifestAssetId = 0;
            string patchDigest = "", manifestDigest = "";
            var patchAsset = allAssets.FirstOrDefault(a => a.GetProperty("name").GetString() == "RoBIM-Manager-AppPatch.zip");
            var manifestAsset = allAssets.FirstOrDefault(a => a.GetProperty("name").GetString() == "RoBIM-Manager-AppPatch.json");
            if (patchAsset.ValueKind == JsonValueKind.Object && manifestAsset.ValueKind == JsonValueKind.Object)
            {
                var pd = patchAsset.TryGetProperty("digest", out var pdEl) ? pdEl.GetString() ?? "" : "";
                var md = manifestAsset.TryGetProperty("digest", out var mdEl) ? mdEl.GetString() ?? "" : "";
                if (Regex.IsMatch(pd, "^sha256:[a-fA-F0-9]{64}$") && patchAsset.GetProperty("id").GetInt64() > 0 &&
                    Regex.IsMatch(md, "^sha256:[a-fA-F0-9]{64}$") && manifestAsset.GetProperty("id").GetInt64() > 0)
                {
                    patchAssetId = patchAsset.GetProperty("id").GetInt64();
                    patchDigest = pd[7..].ToLowerInvariant();
                    manifestAssetId = manifestAsset.GetProperty("id").GetInt64();
                    manifestDigest = md[7..].ToLowerInvariant();
                }
            }
            if (selected is null || ReleaseUpdates.IsNewer(selected.Version, "", new(version, "")))
                selected = new(version, asset.GetProperty("id").GetInt64(), digest[7..].ToLowerInvariant(), patchAssetId, patchDigest, manifestAssetId, manifestDigest);
        }
        return selected;
    }
    public static (ManagerUpdate? Standard, ManagerUpdate? OptionalTest) ManualOffers(JsonElement releases, string current, bool canUseTest)
    {
        var standard = Select(releases, current);
        var newest = canUseTest ? Select(releases, current, true) : null;
        return (standard, newest != standard ? newest : null);
    }

    public static async Task<(ManagerUpdate? Standard, ManagerUpdate? OptionalTest)> CheckManual(string current, bool canUseTest)
    {
        using var response = await PublicRequest(Repository + "/releases?per_page=100");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return ManualOffers(json.RootElement, current, canUseTest);
    }

    public static async Task<ManagerUpdate?> Check(string current, bool allowPrerelease = false)
    {
        using var response = await PublicRequest(Repository + "/releases?per_page=100");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return Select(json.RootElement, current, allowPrerelease);
    }
    private static async Task DownloadAssetAsync(long assetId, string destination, string expectedDigest, IProgress<(long Downloaded, long? Total)>? progress = null)
    {
        using var response = await PublicRequest(Repository + "/releases/assets/" + assetId, "application/octet-stream");
        var total = response.Content.Headers.ContentLength;
        await using (var input = await response.Content.ReadAsStreamAsync())
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[65536];
            long downloaded = 0;
            int read;
            while ((read = await input.ReadAsync(buffer)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, read));
                downloaded += read;
                progress?.Report((downloaded, total));
            }
        }
        if (!string.Equals(SafeFiles.Hash(destination), expectedDigest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Manager 업데이트 파일 검증에 실패했습니다. 기존 버전을 유지합니다.");
    }
    private static bool CanUseAppPatch(ManagerUpdate update)
    {
        if (update.PatchAssetId <= 0 || update.PatchManifestAssetId <= 0) return false;
        var processDir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
        return !string.IsNullOrWhiteSpace(processDir) && File.Exists(Path.Combine(processDir, "RoBIM.Manager.dll"));
    }
    public static async Task<string> Download(ManagerPaths paths, ManagerUpdate update, IProgress<(long Downloaded, long? Total)>? progress = null)
    {
        var directory = SafeFiles.Child(paths.Data, "ManagerUpdates/" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (CanUseAppPatch(update))
        {
            try
            {
                var manifestFile = SafeFiles.Child(directory, "RoBIM-Manager-AppPatch.json");
                await DownloadAssetAsync(update.PatchManifestAssetId, manifestFile, update.PatchManifestDigest);
                var manifest = JsonSerializer.Deserialize<ManagerPatchManifest>(File.ReadAllText(manifestFile), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                var currentRuntime = Environment.Version.ToString();
                if (manifest is { SchemaVersion: 1, Files: not null } &&
                    manifest.Version == update.Version && manifest.Files.Count > 0 &&
                    string.Equals(manifest.RuntimeVersion, currentRuntime, StringComparison.OrdinalIgnoreCase))
                {
                    var patchFile = SafeFiles.Child(directory, "RoBIM-Manager-AppPatch.zip");
                    await DownloadAssetAsync(update.PatchAssetId, patchFile, update.PatchDigest, progress);
                    return patchFile;
                }
            }
            catch
            {
                // Fall back to full Setup installer on patch manifest mismatch or transient error.
            }
        }
        var file = SafeFiles.Child(directory, "RoBIM-Manager-Setup.exe");
        await DownloadAssetAsync(update.AssetId, file, update.Digest, progress);
        return file;
    }
    public static bool NativeInstallation(string directory)
    {
        SafeFiles.NoLinks(directory);
        var marker = Path.Combine(directory, ".robim-manager-native.ini");
        return File.Exists(marker) && File.ReadAllLines(marker).Contains("Product=RoBIM.Manager") &&
            File.ReadAllLines(marker).Contains("Path=" + directory.TrimEnd(Path.DirectorySeparatorChar));
    }
    public static string VerifyDownload(string installer, ManagerUpdate offer)
    {
        var patch = Path.GetFileName(installer) == "RoBIM-Manager-AppPatch.zip";
        if (!patch && Path.GetFileName(installer) != "RoBIM-Manager-Setup.exe")
            throw new IOException("알 수 없는 Manager 업데이트 파일입니다.");
        var digest = patch ? offer.PatchDigest : offer.Digest;
        SafeFiles.NoLinks(installer);
        if (!string.Equals(SafeFiles.Hash(installer), digest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Manager 업데이트 파일 검증 실패 · 다시 다운로드하세요.");
        if (patch) VerifyManifest(Path.GetDirectoryName(installer)!, offer.PatchManifestDigest);
        return digest;
    }

    private static string VerifyManifest(string staging, string digest)
    {
        var path = SafeFiles.Child(staging, "RoBIM-Manager-AppPatch.json");
        if (!string.Equals(SafeFiles.Hash(path), digest, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Manager 패치 목록 검증 실패 · 다시 다운로드하세요.");
        return path;
    }

    public static void Launch(ManagerPaths paths, string installer, ManagerUpdate offer)
    {
        var directory = Path.GetDirectoryName(Environment.ProcessPath!)!;
        if (!NativeInstallation(directory)) throw new IOException("Manager 자동 업데이트는 Setup으로 설치한 버전에서 사용할 수 있습니다.");
        var staging = Path.GetDirectoryName(installer)!;
        var expected = SafeFiles.Child(paths.Data, "ManagerUpdates").TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(installer).StartsWith(expected, StringComparison.OrdinalIgnoreCase)) throw new IOException("업데이트 경로 오류");
        var digest = VerifyDownload(installer, offer);
        string helper;
        if (File.Exists(Path.Combine(directory, "RoBIM.Manager.dll")))
        {
            var updaterDir = SafeFiles.Child(staging, "updater");
            Directory.CreateDirectory(updaterDir);
            // The self-contained host needs its local runtime after the parent exits.
            foreach (var src in Directory.EnumerateFiles(directory, "*.dll"))
            {
                SafeFiles.NoLinks(src);
                File.Copy(src, SafeFiles.Child(updaterDir, Path.GetFileName(src)), overwrite: true);
            }
            foreach (var name in new[] { "RoBIM.Manager.runtimeconfig.json", "RoBIM.Manager.deps.json" })
                File.Copy(SafeFiles.Child(directory, name), SafeFiles.Child(updaterDir, name), overwrite: true);
            File.Copy(Environment.ProcessPath!, SafeFiles.Child(updaterDir, "RoBIM.Manager.Update.exe"), overwrite: true);
            helper = Path.Combine(updaterDir, "RoBIM.Manager.Update.exe");
        }
        else
        {
            helper = SafeFiles.Child(staging, "RoBIM.Manager.Update.exe");
            File.Copy(Environment.ProcessPath!, helper, false);
        }
        var requestFile = SafeFiles.Child(staging, "request.json");
        using var parent = Process.GetCurrentProcess();
        File.WriteAllText(requestFile, JsonSerializer.Serialize(new ManagerUpdateRequest(installer, digest, directory, parent.Id, parent.StartTime.ToUniversalTime().Ticks, offer.PatchManifestDigest)));
        var info = new ProcessStartInfo(helper) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        info.Environment["DOTNET_ROOT"] = directory;
        info.Environment["DOTNET_ROOT(x64)"] = directory;
        info.ArgumentList.Add("--apply-manager-update"); info.ArgumentList.Add(requestFile);
        _ = Process.Start(info) ?? throw new IOException("Manager 업데이트를 시작하지 못했습니다.");
    }
    public static int Apply(string requestFile)
    {
        ManagerUpdateRequest? request = null;
        try
        {
            SafeFiles.NoLinks(requestFile);
            request = JsonSerializer.Deserialize<ManagerUpdateRequest>(File.ReadAllText(requestFile)) ?? throw new IOException("업데이트 요청 오류");
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath!)!;
            var staging = Path.GetDirectoryName(requestFile)!;
            var isPatch = string.Equals(Path.GetFileName(request.Installer), "RoBIM-Manager-AppPatch.zip", StringComparison.OrdinalIgnoreCase);
            var expectedInstaller = Path.Combine(staging, isPatch ? "RoBIM-Manager-AppPatch.zip" : "RoBIM-Manager-Setup.exe");
            if (Path.GetFullPath(requestFile) != Path.Combine(staging, "request.json") ||
                Path.GetFullPath(request.Installer) != Path.GetFullPath(expectedInstaller) ||
                (!exeDir.Equals(staging, StringComparison.OrdinalIgnoreCase) && !exeDir.Equals(Path.Combine(staging, "updater"), StringComparison.OrdinalIgnoreCase)))
                throw new IOException("업데이트 요청 경로 오류");
            if (!Regex.IsMatch(request.Digest,"^[a-f0-9]{64}$") || !NativeInstallation(request.Directory)) throw new IOException("업데이트 설치 기록 오류");
            try
            {
                using var parent = Process.GetProcessById(request.ParentId);
                if (parent.StartTime.ToUniversalTime().Ticks != request.ParentStarted) throw new IOException("Manager 업데이트 세션 불일치");
                if (!parent.WaitForExit(60000)) throw new IOException("Manager 종료를 기다리고 있습니다. 업데이트를 다시 시도하세요.");
            }
            catch (ArgumentException) { }
            SafeFiles.NoLinks(request.Installer);
            using (var file = new FileStream(request.Installer, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!string.Equals(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)), request.Digest, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Manager 업데이트 파일 검증 실패");
            }
            if (isPatch)
            {
                var manifestPath = VerifyManifest(staging, request.ManifestDigest);
                var manifest = JsonSerializer.Deserialize<ManagerPatchManifest>(File.ReadAllText(manifestPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new IOException("Manager 패치 매니페스트 오류");
                var extractDir = Path.Combine(staging, "patch-files");
                SafeFiles.Extract(request.Installer, extractDir);
                foreach (var pair in manifest.Files)
                {
                    var extractedFile = SafeFiles.Child(extractDir, pair.Key);
                    if (!File.Exists(extractedFile) || !string.Equals(SafeFiles.Hash(extractedFile), pair.Value, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"Manager 패치 파일 검증 실패: {pair.Key}");
                }
                foreach (var pair in manifest.Files)
                {
                    var sourceFile = SafeFiles.Child(extractDir, pair.Key);
                    var targetFile = SafeFiles.Child(request.Directory, pair.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                    File.Copy(sourceFile, targetFile, overwrite: true);
                }
            }
            else
            {
                var info = new ProcessStartInfo(request.Installer) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                foreach (var arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/DIR=" + request.Directory, "/LOG=" + Path.Combine(staging, "setup.log") }) info.ArgumentList.Add(arg);
                using var setup = Process.Start(info) ?? throw new IOException("Manager 설치 시작 실패"); setup.WaitForExit();
                if (setup.ExitCode != 0) throw new IOException("Manager 업데이트 설치 실패: " + setup.ExitCode);
            }
            Process.Start(new ProcessStartInfo(Path.Combine(request.Directory,"RoBIM.Manager.exe")) { UseShellExecute = true });
            File.WriteAllText(Path.Combine(staging,"result.txt"),"applied"); return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"result.txt"),error.Message);
            if (request is not null && Regex.IsMatch(request.Digest,"^[a-f0-9]{64}$") && NativeInstallation(request.Directory))
            {
                var helperDir = new DirectoryInfo(AppContext.BaseDirectory);
                var updates = (helperDir.Name == "updater" ? helperDir.Parent!.Parent : helperDir.Parent)!.FullName;
                File.WriteAllText(SafeFiles.Child(updates,"failed-digest.txt"),request.Digest);
                Process.Start(new ProcessStartInfo(Path.Combine(request.Directory,"RoBIM.Manager.exe")) { UseShellExecute=true });
            }
            return 1;
        }
    }
}
