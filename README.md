# Drive Space

A Windows disk usage viewer for finding the files and folders that take up space. It shows the difference between a file’s logical size and its estimated footprint on disk. That distinction matters when a synced directory contains online-only placeholders.

![Drive Space showing an example folder with synthetic data](docs/example.png)

## Windows x64 download

[Download Drive Space 1.2.0](https://github.com/alexsalehi11/DriveSpace/releases/download/v1.2.0/DriveSpace-1.2.0-win-x64.zip) · [Release notes and SHA-256](https://github.com/alexsalehi11/DriveSpace/releases/tag/v1.2.0) · [Windows tests](https://github.com/alexsalehi11/DriveSpace/actions/workflows/checks.yml)

Extract the ZIP into a folder you control. Choose either option:

- **Portable:** open **Drive Space.exe**. The .NET runtime is bundled.
- **Per-user install:** run **Setup.cmd** in the release folder as a regular user. It checks the copied executable, installs the executable into your local Programs folder and adds a Start menu shortcut. No startup service or administrator rights are needed.

To upgrade, close Drive Space and run Setup.cmd from the new release. A different Drive Space version is backed up beside the executable as a .bak file. Identical copies stay in place. Unrelated executables and directory links are refused.

The executable is unsigned. Verify the ZIP digest against the release before running. Leave Windows security policies in place. If scripts are restricted, the portable executable works independently of the installer.

To remove a per-user install, close the application and remove the Drive Space shortcut and its installed executable. The installer preserves other versions and unrelated shortcuts. No scan history is stored by the application.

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

Run `pwsh -NoProfile -File ./Test-Storage.ps1` on Windows with PowerShell 7. The test creates a disposable folder and checks recursion, filtering, archive detection and ZIP sizes. The workflow also builds the WPF app. Run `./Publish.ps1` to create the release ZIP, or run `& '.\publish\Drive Space.exe' --self-test` to load its XAML and controls without displaying the main window. Release archives include only the standalone executable, setup scripts, licenses, runtime notices, README and checksums.

Storage.cs handles enumeration, ranking and archive indexing. Program.cs drives the UI defined in Window.xaml. For bug reports, include the Windows version, filesystem and a minimal reproduction with invented filenames. Keep real directory listings private.

[MIT license](LICENSE).
