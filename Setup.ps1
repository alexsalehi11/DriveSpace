#Requires -Version 5.1
[CmdletBinding()]
param([string]$Destination=(Join-Path $env:LOCALAPPDATA 'Programs\DriveSpace'),[switch]$NoShortcut)
$ErrorActionPreference='Stop'
if(![Environment]::Is64BitOperatingSystem){throw 'Drive Space requires 64-bit Windows.'}
$payload=Join-Path $PSScriptRoot 'Drive Space.exe'
if(Test-Path -LiteralPath $payload -PathType Leaf){
    $manifest=Join-Path $PSScriptRoot 'SHA256SUMS.txt'
    if(!(Test-Path -LiteralPath $manifest)){throw 'Missing release checksum file.'}
    foreach($name in 'Drive Space.exe','Setup.ps1','Setup.cmd'){
        $hash=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $name)).Hash
        if((Get-Content -LiteralPath $manifest) -notcontains "$hash  $name"){throw "Checksum mismatch: $name"}
    }
} else {
    $project=Join-Path $PSScriptRoot 'DriveSpace.csproj'
    $sdk=Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if(!$sdk -or !(& $sdk.Source --list-sdks | Where-Object {$_ -match '^10\.'})){
        Write-Host 'No .NET 10 SDK. Downloading the standalone Windows x64 release instead.'
        $archive=Join-Path ([IO.Path]::GetTempPath()) ('DriveSpace-'+[guid]::NewGuid().ToString('N')+'.zip')
        $ProgressPreference='SilentlyContinue'
        $release=Invoke-RestMethod 'https://api.github.com/repos/alexsalehi11/DriveSpace/releases/tags/v1.2.0'
        $file=@($release.assets | Where-Object name -eq 'DriveSpace-1.2.0-win-x64.zip')
        if($file.Count -ne 1 -or $file[0].digest -notmatch '^sha256:[0-9a-f]{64}$'){throw 'Unable to verify release metadata.'}
        try {
            Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/alexsalehi11/DriveSpace/releases/download/v1.2.0/DriveSpace-1.2.0-win-x64.zip' -OutFile $archive
            if('sha256:'+(Get-FileHash -LiteralPath $archive).Hash -ne $file[0].digest){throw 'Release download failed verification.'}
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $zip=[IO.Compression.ZipFile]::OpenRead($archive)
            try{
                $payload=$archive+'.exe'
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('Drive Space.exe'),$payload,$false)
            }finally{$zip.Dispose()}
        }finally{if([IO.File]::Exists($archive)){[IO.File]::Delete($archive)}}
    }else{
        & "$PSScriptRoot\Publish.ps1"
        $payload=Join-Path $PSScriptRoot 'publish\Drive Space.exe'
    }
}
try{
    $folder=[IO.Directory]::CreateDirectory($Destination).FullName
    if([IO.File]::GetAttributes($folder) -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected destination link.'}
    $target=Join-Path $folder 'Drive Space.exe'
    $digest=(Get-FileHash -LiteralPath $payload).Hash
    $previous=$null
    if([IO.File]::Exists($target)){
        if([IO.File]::GetAttributes($target) -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected destination link.'}
        $info=[Diagnostics.FileVersionInfo]::GetVersionInfo($target)
        if($info.ProductName -cne 'Drive Space' -or $info.OriginalFilename -cne 'Drive Space.dll'){throw 'Unrelated executable preserved.'}
        $previous=(Get-FileHash -LiteralPath $target).Hash
    }
    if($previous -ne $digest){
        $tmp=Join-Path $folder ([IO.Path]::GetRandomFileName())
        [IO.File]::Copy($payload,$tmp,$false)
        try{
            if((Get-FileHash -LiteralPath $tmp).Hash -ne $digest){throw 'Staged copy differs.'}
            if($previous){
                $backup=$target+'.'+[guid]::NewGuid().ToString('N')+'.bak'
                if(([IO.File]::GetAttributes($target) -band [IO.FileAttributes]::ReparsePoint) -or
                   (Get-FileHash -LiteralPath $target).Hash -ne $previous){throw 'Destination changed.'}
                [IO.File]::Replace($tmp,$target,$backup)
                if((Get-FileHash -LiteralPath $backup).Hash -ne $previous){throw 'Check previous version backup.'}
                Write-Host "Previous version saved to $backup"
            }else{[IO.File]::Move($tmp,$target)}
        }finally{if([IO.File]::Exists($tmp)){[IO.File]::Delete($tmp)}}
    }
    if((Get-FileHash -LiteralPath $target).Hash -ne $digest){throw 'Installation failed verification.'}
    if(!$NoShortcut){
        $menu=[Environment]::GetFolderPath('Programs')
        $link=(New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $menu 'Drive Space.lnk'))
        if($link.TargetPath -and $link.TargetPath -ne $target){throw 'Existing shortcut points elsewhere. The executable was installed without replacing it.'}
        $link.TargetPath=$target
        $link.WorkingDirectory=$folder
        $link.Save()
    }
    Write-Host "Ready: $target"
}finally{if($archive -and $payload -eq ($archive+'.exe') -and [IO.File]::Exists($payload)){[IO.File]::Delete($payload)}}
