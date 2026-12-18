using System.Text.Json;
using RoBIM.Manager.Core;

internal static class ManagerUpdateTests
{
    public static void Run(string root, Action<string, Action> test)
    {
        void Require(bool condition) { if (!condition) throw new Exception("Manager update policy failed"); }
        string Release(string version,bool draft=false,bool prerelease=true,string digest="") => JsonSerializer.Serialize(new {
            tag_name="v"+version,draft,prerelease,assets=new[]{new {name="RoBIM-Manager-Setup.exe",id=123,digest=digest.Length==0 ? "sha256:"+new string('a',64) : digest}} });
        ManagerUpdate? Select(string current,params string[] releases)
        { using var json=JsonDocument.Parse("["+string.Join(',',releases)+"]"); return ManagerUpdates.Select(json.RootElement,current); }
        test("ManagerUpdateSelectsNewestVerifiedSetupIndependentOfApiOrder",()=>Require(Select("1.0.0-preview.50",Release("1.0.0-preview.52"),Release("1.0.0-preview.51"))?.Version=="1.0.0-preview.52"));
        test("ManagerUpdateNeverDowngradesOrReinstallsCurrent",()=>Require(Select("1.0.0-preview.51",Release("1.0.0-preview.50"),Release("1.0.0-preview.51")) is null));
        test("ManagerStableDoesNotAutomaticallyInstallPrerelease",()=>Require(Select("1.0.0",Release("2.0.0-test.1")) is null));
        test("ManagerStableCanOptIntoNewerPrerelease",()=>{ using var json=JsonDocument.Parse("["+Release("2.0.0-test.1")+"]"); Require(ManagerUpdates.Select(json.RootElement,"1.0.0",true)?.Version=="2.0.0-test.1"); });
        test("ManagerPrereleaseOptInDoesNotDowngrade",()=>{ using var json=JsonDocument.Parse("["+Release("0.1.0-test.1")+"]"); Require(ManagerUpdates.Select(json.RootElement,"1.0.0",true) is null); });
        test("ManagerPreviewCanPromoteToStable",()=>Require(Select("1.0.0-preview.51",Release("1.0.0",prerelease:false))?.Version=="1.0.0"));
        test("ManagerUpdateRejectsDraftAndMissingDigest",()=>Require(Select("1.0.0-preview.50",Release("1.0.0-preview.51",draft:true),Release("1.0.0-preview.52",digest:"invalid")) is null));
        test("ManualManagerTestIsOptionalForStableInstall",()=>
        {
            using var releases=JsonDocument.Parse("["+Release("2.0.5",prerelease:false)+","+Release("2.0.6-test.1")+"]");
            var offers=ManagerUpdates.ManualOffers(releases.RootElement,"2.0.4",true);
            Require(offers.Standard?.Version=="2.0.5" && offers.OptionalTest?.Version=="2.0.6-test.1");
            Require(ManagerUpdates.ManualOffers(releases.RootElement,"2.0.5",false).OptionalTest is null);
            Require(ManagerUpdates.ManualOffers(releases.RootElement,"2.0.5",true).OptionalTest?.Version=="2.0.6-test.1");
            Require(ManagerUpdates.Select(releases.RootElement,"2.0.5") is null);
        });
        test("ManagerRestartChecksTheDownloadedAssetAndManifest",()=>
        {
            var dir=Directory.CreateDirectory(Path.Combine(root,"restart-digest")).FullName;
            var zip=Path.Combine(dir,"RoBIM-Manager-AppPatch.zip");
            var json=Path.Combine(dir,"RoBIM-Manager-AppPatch.json");
            var setup=Path.Combine(dir,"RoBIM-Manager-Setup.exe");
            File.WriteAllText(zip,"patch"); File.WriteAllText(json,"manifest"); File.WriteAllText(setup,"setup");
            var offer=new ManagerUpdate("2.0.5",1,SafeFiles.Hash(setup),2,SafeFiles.Hash(zip),3,SafeFiles.Hash(json));
            Require(ManagerUpdates.VerifyDownload(zip,offer)==offer.PatchDigest);
            Require(ManagerUpdates.VerifyDownload(setup,offer)==offer.Digest);
            void Reject(string path)
            {
                try { ManagerUpdates.VerifyDownload(path,offer); }
                catch(IOException) { return; }
                throw new Exception("Modified asset accepted");
            }
            File.AppendAllText(json,"changed"); Reject(zip);
            File.WriteAllText(json,"manifest"); File.AppendAllText(zip,"changed"); Reject(zip);
            File.AppendAllText(setup,"changed"); Reject(setup);
        });
        test("ManagerAutoUpdateCannotClaimUnmanagedDirectory",()=>
        {
            var directory=Path.Combine(root,"unmanaged-manager");Directory.CreateDirectory(directory);
            Require(!ManagerUpdates.NativeInstallation(directory));
            File.WriteAllText(Path.Combine(directory,".robim-manager-native.ini"),"Product=Other\nPath="+directory);
            Require(!ManagerUpdates.NativeInstallation(directory));
        });
    }
}
