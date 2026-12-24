#Requires -Version 7
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'Storage.cs')
$root = [IO.Directory]::CreateTempSubdirectory('DriveSpace-Test-').FullName
$cancel = [Threading.CancellationToken]::None
try {
    $nested = [IO.Directory]::CreateDirectory((Join-Path $root 'sub')).FullName
    [IO.File]::WriteAllBytes((Join-Path $nested 'sample.bin'), [byte[]]::new(8192))
    [IO.File]::WriteAllBytes((Join-Path $root 'zero.txt'), [byte[]]::new(0))
    $tree = [DriveSpace.Scan]::new($root,$cancel).Work.GetAwaiter().GetResult()
    if ($tree.Size -ne 8192 -or $tree.FileCount -ne 2) { throw 'Incorrect recursive totals' }
    $count = 0
    $items = [DriveSpace.View]::Largest($tree,$true,'SAMPLE',1,[ref]$count)
    if ($count -ne 1 -or $items[0].Name -ne 'sample.bin') { throw 'Incorrect search' }
    $zip = Join-Path $root 'demo.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($nested,$zip)
    $index = [DriveSpace.Archives]::ReadAsync($zip,$cancel).GetAwaiter().GetResult()
    if ($index.Size -ne 8192 -or $index.FileCount -ne 1 -or $index.Allocated -ge 8192) { throw 'Incorrect ZIP totals' }
    $tree = [DriveSpace.Scan]::new($root,$cancel).Work.GetAwaiter().GetResult()
    $items = [DriveSpace.View]::Largest($tree,$true,'',10,[ref]$count,$true)
    if ($count -ne 1 -or $items[0].Name -ne 'demo.zip') { throw 'Incorrect archive filter' }
    foreach ($pair in @(@('C:\example','\\?\C:\example'),@('\\demo\share\x','\\?\UNC\demo\share\x'),@('\\?\C:\example','\\?\C:\example'),@('\\?\UNC\demo\share','\\?\UNC\demo\share'))) {
        if ([DriveSpace.Scan]::ExtendedPath($pair[0]) -cne $pair[1]) { throw 'Path prefix changed' }
    }
    $more = Join-Path $root 'nested.zip'
    $archive = [IO.Compression.ZipFile]::Open($more,'Create')
    try {
        $null=$archive.CreateEntry('One/Two/Three/dados de março.txt')
        $null=$archive.CreateEntry('One/Two/empty/')
    } finally { $archive.Dispose() }
    $deep=[DriveSpace.Archives]::ReadAsync($more,$cancel).GetAwaiter().GetResult()
    $hits=[DriveSpace.View]::Largest($deep,$true,'março',1,[ref]$count)
    if($count -ne 1 -or $hits[0].Path -cne 'One\Two\Three\dados de março.txt'){ throw 'Nested ZIP path' }
    $stop=[Threading.CancellationTokenSource]::new()
    $stop.Cancel()
    $cancelled=[DriveSpace.Archives]::ReadAsync($more,$stop.Token)
    if(!$cancelled.IsCanceled){throw 'Expected a cancelled task'}
    $stop.Dispose()
    'PASS: totals, search, filters, packed size, nested ZIP, Unicode, UNC, extended paths and cancellation'
} finally {
    if ([IO.Path]::GetFileName($root) -like 'DriveSpace-Test-*' -and
        [IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
