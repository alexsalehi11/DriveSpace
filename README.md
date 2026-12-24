# Drive Space

A Windows disk usage viewer for finding the files and folders that take up space. It shows the difference between a file’s logical size and its estimated footprint on disk. That distinction matters when a synced directory contains online-only placeholders.

![Drive Space showing an example folder with synthetic data](docs/example.png)

## Run from source

On Windows 11 with the .NET 10 SDK, run these commands from the repository root.

```powershell
dotnet build DriveSpace.csproj -c Release
dotnet run --project DriveSpace.csproj -c Release -- "C:\Windows\Fonts"
```

Omit the folder argument to scan your user profile. Use **Browse folders** or the drive selector to change scope. **Refresh scan** takes a new snapshot. The app runs as the current user.

## Explore a scan

- **Contents** ranks immediate children. Open a folder to drill down, then use **Up** to return.
- **Largest files** searches across nested folders. **Archives** narrows that view to supported archive names. Results are limited to the largest 1,000 matches.
- **Open in Explorer** opens the directory or selects the file. Inside an archive it selects the archive itself.
- Open a ZIP to compare packed and uncompressed sizes. Other supported formats, including 7z, RAR and TAR, rely on the installed Windows tar reader. Format and listing support vary. No archive extraction is needed.

## Interpreting the numbers

The scanner skips links it can identify and reports inaccessible entries. Allocation is an estimate. Shared hard links, sparse or compressed files, online-only data, system metadata and unreadable directories can all affect comparisons with volume usage. A cloud provider may download an online-only archive when you open it.

The viewer has no delete command. A scan stays in memory. Use a small test folder first to check the workflow.

## Development

Run `pwsh -NoProfile -File ./Test-Storage.ps1` on Windows with PowerShell 7. The test creates a disposable folder and checks recursion, filtering, archive detection and ZIP sizes. The workflow also builds the WPF app.

Storage.cs handles enumeration, ranking and archive indexing. Program.cs drives the UI defined in Window.xaml. For bug reports, include the Windows version, filesystem and a minimal reproduction with invented filenames. Keep real directory listings private.

[MIT license](LICENSE).
