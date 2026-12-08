param([switch]$SkipCadBuild, [string]$CadPackagePath, [string]$RevitHostPackagePath, [string]$LibraryFeed, [switch]$SkipSetup)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.dotnet-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
python (Join-Path $PSScriptRoot 'scripts/validate_registration.py')
if ($LASTEXITCODE -ne 0) { throw 'Central button catalog validation failed.' }
# Loader packages are fetched by Manager after sign-in, never embedded in a Manager distribution.
$output = Join-Path $PSScriptRoot 'artifacts\RoBIM-Manager'
if (Test-Path -LiteralPath $output) {
    Get-ChildItem -LiteralPath $output -File | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
}
New-Item -ItemType Directory -Path $output -Force | Out-Null
$packageSources = @('https://api.nuget.org/v3/index.json')
if ($LibraryFeed) {
    $packageSources += [IO.Path]::GetFullPath($LibraryFeed)
    foreach ($cache in @((Join-Path $env:USERPROFILE '.nuget/packages'), (Join-Path $PSScriptRoot '.dotnet-home/.nuget/packages'))) {
        if (Test-Path -LiteralPath $cache -PathType Container) { $packageSources += $cache }
    }
}
# Keep HTTPS sources as URIs even with SDKs that normalize --source arguments as paths.
$restoreConfig = Join-Path $PSScriptRoot 'artifacts/manager-restore.config'
$entries = for ($i = 0; $i -lt $packageSources.Count; $i++) { '<add key="source' + $i + '" value="' + [Security.SecurityElement]::Escape($packageSources[$i]) + '" />' }
[IO.File]::WriteAllText($restoreConfig, ('<configuration><packageSources><clear />' + ($entries -join '') + '</packageSources></configuration>'), [Text.UTF8Encoding]::new($false))
$libraryArgs = @('-p:RestoreConfigFile=' + $restoreConfig)
if ($LibraryFeed) { $libraryArgs += @(('-p:RestorePackagesPath=' + (Join-Path $PSScriptRoot 'artifacts/access-packages')), '-p:NuGetAudit=false') }
& dotnet publish (Join-Path $PSScriptRoot 'RoBIM.Manager\RoBIM.Manager.csproj') -c Release -r win-x64 --self-contained true @libraryArgs -o $output --nologo
if ($LASTEXITCODE -ne 0) { throw 'Manager publish failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'docs/licenses/YamlDotNet-LICENSE.txt') -Destination (Join-Path $output 'YamlDotNet-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'docs/THIRD_PARTY_NOTICES.md') -Destination (Join-Path $output 'THIRD_PARTY_NOTICES.md') -Force
$runtimeConfig = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'RoBIM.Manager/bin/Release/net10.0-windows/win-x64/RoBIM.Manager.runtimeconfig.json') -Raw | ConvertFrom-Json
$assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'RoBIM.Manager/obj/project.assets.json') -Raw | ConvertFrom-Json
$netRuntimeVersion = ($runtimeConfig.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' } | Select-Object -First 1).version
foreach ($framework in $runtimeConfig.runtimeOptions.includedFrameworks) {
    $packageName = if ($framework.name -eq 'Microsoft.NETCore.App') { 'microsoft.netcore.app.runtime.win-x64' } else { 'microsoft.windowsdesktop.app.runtime.win-x64' }
    $packageRoot = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object { Join-Path $_ ($packageName + '/' + $framework.version) } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$packageRoot) { throw ('Runtime license package missing: ' + $packageName) }
    foreach ($license in @('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')) {
        $licenseFile = Join-Path $packageRoot $license
        if (!(Test-Path -LiteralPath $licenseFile) -and $license -eq 'LICENSE.TXT') { $licenseFile = Join-Path $packageRoot 'LICENSE' }
        if (Test-Path -LiteralPath $licenseFile) { Copy-Item -LiteralPath $licenseFile -Destination (Join-Path $output ($framework.name + '-' + $license)) -Force }
        elseif ($license -eq 'LICENSE.TXT') { throw ('Runtime license missing: ' + $framework.name) }
    }
}
foreach ($name in @('Install.ps1','Uninstall.ps1')) {
    $source = Join-Path $PSScriptRoot "installer\$name"
    [IO.File]::WriteAllText((Join-Path $output $name), [IO.File]::ReadAllText($source), [Text.UTF8Encoding]::new($true))
}
Compress-Archive -LiteralPath $output -DestinationPath (Join-Path $PSScriptRoot 'artifacts\RoBIM-Manager-Portable.zip') -Force
$portable = Join-Path $PSScriptRoot 'artifacts\RoBIM-Manager-Portable.zip'
(Get-FileHash -LiteralPath $portable -Algorithm SHA256).Hash | Set-Content -LiteralPath ($portable + '.sha256') -Encoding ASCII
Write-Host "Portable verified candidate: $portable"

$patchStage = Join-Path $PSScriptRoot 'artifacts\app-patch-staging'
if (Test-Path -LiteralPath $patchStage) { Remove-Item -LiteralPath $patchStage -Recurse -Force }
New-Item -ItemType Directory -Path $patchStage -Force | Out-Null
$patchFiles = [ordered]@{}
Get-ChildItem -LiteralPath $output -File | Where-Object {
    $_.Name -match '^(RoBIM\.Manager|Manager\.Core|YamlDotNet)\.' -or
    $_.Name -in @('Install.ps1','Uninstall.ps1','YamlDotNet-LICENSE.txt','THIRD_PARTY_NOTICES.md')
} | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $patchStage $_.Name) -Force
    $patchFiles[$_.Name] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$patchZip = Join-Path $PSScriptRoot 'artifacts\RoBIM-Manager-AppPatch.zip'
if (Test-Path -LiteralPath $patchZip) { Remove-Item -LiteralPath $patchZip -Force }
Compress-Archive -Path (Join-Path $patchStage '*') -DestinationPath $patchZip -Force
(Get-FileHash -LiteralPath $patchZip -Algorithm SHA256).Hash.ToLowerInvariant() | Set-Content -LiteralPath ($patchZip + '.sha256') -Encoding ASCII
$csprojXml = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'RoBIM.Manager\RoBIM.Manager.csproj') -Raw)
$appVersion = [string]$csprojXml.Project.PropertyGroup.Version
$patchManifest = [ordered]@{
    schemaVersion = 1
    version = $appVersion
    runtimeVersion = $netRuntimeVersion
    files = $patchFiles
} | ConvertTo-Json -Depth 4
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'artifacts\RoBIM-Manager-AppPatch.json'), $patchManifest, [Text.UTF8Encoding]::new($false))
Write-Host "AppPatch verified candidate: $patchZip"
if ($SkipSetup) { return }
$compiler = & (Join-Path $PSScriptRoot 'installer\Get-InnoCompiler.ps1')
& $compiler (Join-Path $PSScriptRoot 'installer\Manager.iss')
if ($LASTEXITCODE -ne 0) { throw 'Windows Setup compilation failed.' }
$setup = Join-Path $PSScriptRoot 'artifacts\RoBIM-Manager-Setup.exe'
Write-Output "Installer: $setup"
