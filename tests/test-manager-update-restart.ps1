$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$src=Join-Path $root 'artifacts/RoBIM-Manager'
$work=Join-Path $root ('artifacts/update-smoke-'+[guid]::NewGuid().ToString('N'))
$app=Join-Path $work 'installed'
New-Item -ItemType Directory -Path $work | Out-Null
Copy-Item -LiteralPath $src -Destination $app -Recurse
$stage=Join-Path $work 'ManagerUpdates/smoke'
New-Item -ItemType Directory -Path "$stage/payload" -Force | Out-Null
Set-Content "$app/.robim-manager-native.ini" -Value @('Product=RoBIM.Manager',"Path=$app") -Encoding ascii
Set-Content "$stage/payload/probe.txt" -Value 'verified' -Encoding ascii
Compress-Archive -LiteralPath "$stage/payload/probe.txt" -DestinationPath "$stage/RoBIM-Manager-AppPatch.zip"
@{schemaVersion=1;version='2.0.5';files=@{'probe.txt'=(Get-FileHash "$stage/payload/probe.txt").Hash}} | ConvertTo-Json | Set-Content "$stage/RoBIM-Manager-AppPatch.json" -Encoding utf8
# Replace the UI entry assembly in the isolated copy only. Exercise production Launch and Apply without opening a user session.
@'
<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType><AssemblyName>RoBIM.Manager</AssemblyName><ImplicitUsings>enable</ImplicitUsings><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup>
<ItemGroup><Compile Include="Probe.cs"/><Reference Include="Manager.Core"><HintPath>installed/Manager.Core.dll</HintPath></Reference></ItemGroup>
</Project>
'@ | Set-Content "$work/Probe.csproj" -Encoding utf8
@'
using RoBIM.Manager.Core;
if (args.Length==2 && args[0]=="--apply-manager-update") return ManagerUpdates.Apply(args[1]);
var app=AppContext.BaseDirectory;
if (args.Length==0) { File.WriteAllText(Path.Combine(app,"restarted.txt"),File.ReadAllText(Path.Combine(app,"probe.txt"))); return 0; }
var data=args[0];
var stage=Path.Combine(data,"ManagerUpdates","smoke");
var zip=Path.Combine(stage,"RoBIM-Manager-AppPatch.zip");
var json=Path.Combine(stage,"RoBIM-Manager-AppPatch.json");
var offer=new ManagerUpdate("2.0.5",1,new string('a',64),2,SafeFiles.Hash(zip).ToLowerInvariant(),3,SafeFiles.Hash(json).ToLowerInvariant());
ManagerUpdates.Launch(new ManagerPaths(data,"",""),zip,offer);
return 0;
'@ | Set-Content "$work/Probe.cs" -Encoding utf8
dotnet build "$work/Probe.csproj" -o "$work/build" --nologo -p:NuGetAudit=false
if($LASTEXITCODE){throw 'Probe compile failed'}
Copy-Item "$work/build/RoBIM.Manager.dll" "$app/RoBIM.Manager.dll" -Force
$env:DOTNET_DISABLE_GUI_ERRORS='1'
$p=Start-Process -FilePath "$app/RoBIM.Manager.exe" -ArgumentList ('"'+$work+'"') -WindowStyle Hidden -PassThru -Wait
if($p.ExitCode){throw "Probe launch failed $($p.ExitCode)"}
for($n=0;$n -lt 60 -and !(Test-Path "$app/restarted.txt");$n++){Start-Sleep -Milliseconds 250}
if((Get-Content "$stage/result.txt") -ne 'applied' -or (Get-Content "$app/restarted.txt") -ne 'verified'){throw 'Patch or restart failed'}
Write-Output "PASS isolated self-contained patch + restart $work"
