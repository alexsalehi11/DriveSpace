#Requires -Version 5.1
[CmdletBinding()]
param([string]$OutputDirectory=(Join-Path $PSScriptRoot 'publish'))
$ErrorActionPreference='Stop'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
& dotnet publish "$PSScriptRoot/DriveSpace.csproj" -c Release -r win-x64 --self-contained true -o $OutputDirectory -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -p:Version=1.2.0
if($LASTEXITCODE){throw 'Publish failed.'}
$names=@('Drive Space.exe','Setup.ps1','Setup.cmd','README.md','LICENSE')
foreach($name in $names[1..4]){Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $OutputDirectory}
$assets=Get-Content (Join-Path $PSScriptRoot 'obj/project.assets.json') -Raw | ConvertFrom-Json
$packages=$assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
$packs=$assets.project.frameworks.PSObject.Properties.Value.downloadDependencies
foreach ($pack in $packs) {
    if ($pack.name -notmatch '^Microsoft\.(NETCore|WindowsDesktop)\.App\.Runtime\.win-x64$') { continue }
    $version=($pack.version -split ',')[0].TrimStart('[')
    $location=Join-Path $packages ($pack.name.ToLowerInvariant()+'/'+$version)
    foreach($notice in Get-ChildItem -LiteralPath $location -File | Where-Object Name -match '^(LICENSE(\.TXT)?|THIRD-PARTY-NOTICES.TXT)$') {
        $name=$pack.name+'-'+$notice.Name
        Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $OutputDirectory $name)
        $names+=$name
    }
}
if($names.Count -lt 8){throw 'Missing runtime notices.'}
$names | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $OutputDirectory $_)).Hash+'  '+$_ } | Set-Content -LiteralPath (Join-Path $OutputDirectory 'SHA256SUMS.txt') -Encoding ascii
$files=@($names+'SHA256SUMS.txt'|ForEach-Object { Join-Path $OutputDirectory $_ })
Compress-Archive -LiteralPath $files -DestinationPath (Join-Path $OutputDirectory 'DriveSpace-1.2.0-win-x64.zip') -Force
