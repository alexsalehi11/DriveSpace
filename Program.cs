using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DriveSpace
{
    internal static class Program
    {
        private const int UseImmersiveDarkMode = 20;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == "--install")
            {
                if (File.Exists(Path.Combine(AppContext.BaseDirectory, "Drive Space.runtimeconfig.json")))
                {
                    MessageBox.Show("Use the self-contained release or run Setup.ps1 from source.", "Drive Space");
                    Environment.ExitCode = 1;
                }
                else Environment.ExitCode = Install.Run();
                return;
            }
            var app = new Application();
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DriveSpace.Window.xaml");
            var window = (Window)XamlReader.Load(stream);
            window.SourceInitialized += (_, _) =>
            {
                int enabled = 1;
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
            };
            var controller = new WindowController(window);
            if (args.Length == 1 && args[0] == "--self-test")
            {
                // Check XAML and control bindings without opening a window or scanning the user profile.
                window.Close();
                app.Shutdown();
                return;
            }
            string initial = args.Length == 1 ?
                args[0] : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            window.Loaded += async (_, _) => await controller.ScanAsync(initial);
            app.Run(window);
        }
    }

    internal sealed class WindowController
    {
        private const int RowLimit = 1000;
        private static readonly Brush Active = new SolidColorBrush(Color.FromRgb(38, 70, 75));
        private static readonly Brush Inactive = new SolidColorBrush(Color.FromRgb(32, 43, 58));
        private readonly Window window;
        private readonly DispatcherTimer progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(170) };
        private readonly DispatcherTimer filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        private readonly ComboBox drives;
        private readonly TextBox scopePath;
        private readonly TextBox filter;
        private readonly DataGrid rows;
        private readonly TextBlock status;
        private CancellationTokenSource operation;
        private Scan scan;
        private Item root;
        private Item current;
        private Item archiveFile;
        private Item beforeArchive;
        private int inaccessible;
        private long? volumeUsed;
        private long? volumeFree;
        private TimeSpan scanTime;
        private bool largest;
        private bool archivesOnly;
        private bool closed;

        private Button Button(string name) => (Button)window.FindName(name);
        private TextBlock Block(string name) => (TextBlock)window.FindName(name);
        private Item Selected => (rows.SelectedItem as DisplayRow)?.Entry;

        public WindowController(Window window)
        {
            this.window = window;
            drives = (ComboBox)window.FindName("Drives");
            scopePath = (TextBox)window.FindName("ScopePath");
            filter = (TextBox)window.FindName("Filter");
            rows = (DataGrid)window.FindName("Rows");
            status = Block("Status");

            UpdateDrives();
            SetBusy(false);
            drives.DropDownOpened += (_, _) => UpdateDrives();
            Button("DriveButton").Click += async (_, _) =>
            {
                if (drives.SelectedItem is string drive) await ScanAsync(drive);
            };
            Button("PathButton").Click += async (_, _) => await ScanAsync(scopePath.Text);
            scopePath.KeyDown += async (_, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                await ScanAsync(scopePath.Text);
            };
            Button("FolderButton").Click += async (_, _) =>
            {
                var dialog = new OpenFolderDialog { InitialDirectory = root?.Path ?? scopePath.Text };
                if (dialog.ShowDialog(window) == true) await ScanAsync(dialog.FolderName);
            };
            Button("ProfileButton").Click += async (_, _) =>
                await ScanAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            Button("RefreshButton").Click += async (_, _) =>
            {
                if (archiveFile != null) await InspectAsync(archiveFile, true);
                else await ScanAsync(root?.Path ?? scopePath.Text);
            };
            Button("CancelButton").Click += (_, _) =>
            {
                operation?.Cancel();
                Button("CancelButton").IsEnabled = false;
                status.Text = "Canceling…";
            };
            Button("ContentsButton").Click += (_, _) => { largest = archivesOnly = false; Render(); };
            Button("LargestButton").Click += (_, _) => { largest = true; archivesOnly = false; Render(); };
            Button("ArchivesButton").Click += (_, _) => { largest = archivesOnly = true; Render(); };
            Button("UpButton").Click += (_, _) => NavigateUp();
            Button("OpenButton").Click += async (_, _) => await EnterAsync();
            Button("ExplorerButton").Click += (_, _) => OpenExplorer();
            var rowMenu = new ContextMenu();
            var browse = new MenuItem();
            var explorer = new MenuItem { Header = "Open in Explorer" };
            var copy = new MenuItem { Header = "Copy full path" };
            rowMenu.Items.Add(browse);
            rowMenu.Items.Add(explorer);
            rowMenu.Items.Add(copy);
            rowMenu.Opened += (_, _) =>
            {
                browse.Header = Button("OpenButton").Content;
                browse.IsEnabled = Button("OpenButton").IsEnabled;
                explorer.IsEnabled = current != null;
                copy.IsEnabled = current != null;
            };
            browse.Click += async (_, _) => await EnterAsync();
            explorer.Click += (_, _) => OpenExplorer();
            copy.Click += (_, _) =>
            {
                if (current == null) return;
                try { Clipboard.SetText((archiveFile ?? Selected ?? current).Path); }
                catch (System.Runtime.InteropServices.COMException) { status.Text = "The clipboard is busy. Please try again."; }
            };
            rows.ContextMenu = rowMenu;
            rows.PreviewMouseRightButtonDown += (_, args) =>
            {
                if (args.OriginalSource is DependencyObject source &&
                    ItemsControl.ContainerFromElement(rows, source) is DataGridRow row)
                    row.IsSelected = true;
            };
            filter.TextChanged += (_, _) => { filterTimer.Stop(); filterTimer.Start(); };
            filterTimer.Tick += (_, _) => { filterTimer.Stop(); if (operation == null) Render(); };
            rows.SelectionChanged += (_, _) => UpdateSelection();
            rows.MouseDoubleClick += async (_, args) =>
            {
                if (args.OriginalSource is DependencyObject source &&
                    ItemsControl.ContainerFromElement(rows, source) is DataGridRow) await EnterAsync();
            };
            rows.PreviewKeyDown += async (_, args) =>
            {
                if (args.Key != Key.Enter) return;
                args.Handled = true;
                await EnterAsync();
            };
            window.PreviewKeyDown += async (_, args) =>
            {
                if (operation != null) return;
                if (args.Key == Key.F5)
                {
                    args.Handled = true;
                    if (archiveFile != null) await InspectAsync(archiveFile, true);
                    else await ScanAsync(root?.Path ?? scopePath.Text);
                }
                else if (args.Key == Key.Up && Keyboard.Modifiers == ModifierKeys.Alt)
                {
                    args.Handled = true;
                    NavigateUp();
                }
                else if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    args.Handled = true;
                    filter.Focus();
                    filter.SelectAll();
                }
            };

            progressTimer.Tick += (_, _) =>
            {
                if (scan != null && operation?.IsCancellationRequested == false)
                    status.Text = $"Scanning {scopePath.Text}   ·   {scan.Visited:N0} files checked";
            };
            window.Closed += (_, _) =>
            {
                closed = true;
                progressTimer.Stop();
                filterTimer.Stop();
                operation?.Cancel();
            };
        }

        private void UpdateDrives()
        {
            string preferred = drives.SelectedItem as string ?? Path.GetPathRoot(Environment.SystemDirectory);
            var available = DriveInfo.GetDrives().Select(drive => drive.Name).ToArray();
            if (drives.ItemsSource is string[] existing && existing.SequenceEqual(available)) return;
            drives.ItemsSource = available;
            drives.SelectedItem = preferred;
            if (drives.SelectedIndex < 0 && available.Length > 0) drives.SelectedIndex = 0;
        }

        public async Task ScanAsync(string input)
        {
            if (operation != null) return;
            string path = Environment.ExpandEnvironmentVariables(input.Trim().Trim('"'));
            if (!Directory.Exists(path)) { status.Text = $"Folder unavailable: {path}"; return; }
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            scopePath.Text = path;
            string drive = Path.GetPathRoot(path);
            if (drives.Items.Contains(drive)) drives.SelectedItem = drive;

            await RunAsync($"Scanning {path}…", async token =>
            {
                var watch = Stopwatch.StartNew();
                scan = new Scan(path, token);
                progressTimer.Start();
                Item result = await scan.Work;
                token.ThrowIfCancellationRequested();
                string prior = root?.Path == result.Path && archiveFile == null ? current?.Path : null;
                inaccessible = scan.Inaccessible;
                volumeUsed = scan.VolumeUsed;
                volumeFree = scan.VolumeFree;
                scanTime = watch.Elapsed;
                root = result;
                current = FindFolder(result, prior);
                archiveFile = beforeArchive = null;
                if (prior == null) ResetView();
            });
        }

        private static Item FindFolder(Item root, string previous)
        {
            if (previous == null || root.Path == previous) return root;
            var folder = root;
            foreach (string name in Path.GetRelativePath(root.Path, previous).Split(Path.DirectorySeparatorChar))
            {
                var child = folder.Children.FirstOrDefault(item => item.IsDirectory && item.Name == name);
                if (child == null) break;
                folder = child;
            }
            return folder;
        }

        private async Task RunAsync(string label, Func<CancellationToken, Task> work)
        {
            if (operation != null) return;
            using var source = new CancellationTokenSource();
            operation = source;
            SetBusy(true);
            status.Text = label;
            string problem = null;
            try { await work(source.Token); }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                problem = "Canceled. The previous results are still available.";
            }
            catch (Exception error) { problem = error.GetBaseException().Message; }
            finally
            {
                progressTimer.Stop();
                operation = null;
                scan = null;
            }
            if (closed) return;
            SetBusy(false);
            Render();
            if (problem != null) status.Text = problem;
        }

        private Task InspectAsync(Item item, bool refresh = false)
        {
            return RunAsync($"Reading {item.Name}…", async token =>
            {
                var archive = await Archives.ReadAsync(item.Path, token);
                token.ThrowIfCancellationRequested();
                if (!refresh) beforeArchive = current;
                archiveFile = item;
                current = archive;
                ResetView();
            });
        }

        private async Task EnterAsync()
        {
            var item = Selected;
            if (operation != null || item == null) return;
            if (item.IsDirectory)
            {
                current = item;
                ResetView();
                Render();
            }
            else if (archiveFile == null && item.IsArchive) await InspectAsync(item);
        }

        private void NavigateUp()
        {
            if (operation != null || current == null) return;
            if (current.Parent != null) current = current.Parent;
            else if (archiveFile != null)
            {
                current = beforeArchive;
                archiveFile = beforeArchive = null;
            }
            else return;
            ResetView();
            Render();
        }

        private void ResetView()
        {
            largest = archivesOnly = false;
            filter.Clear();
            filterTimer.Stop();
        }

        private void UpdateSelection()
        {
            var item = Selected;
            Button("UpButton").IsEnabled = operation == null && (current?.Parent != null || archiveFile != null);
            Button("ExplorerButton").IsEnabled = operation == null && current != null;
            Button("OpenButton").IsEnabled = operation == null && item != null &&
                (item.IsDirectory || (archiveFile == null && item.IsArchive));
            Button("OpenButton").Content = item?.IsDirectory == true ? "Browse folder" :
                item?.IsArchive == true && archiveFile == null ? "Inspect archive" : "Open selection";
        }

        private void SetBusy(bool busy)
        {
            foreach (string name in new[] { "DriveButton", "PathButton", "FolderButton", "ProfileButton",
                         "RefreshButton", "ContentsButton", "LargestButton", "ArchivesButton" })
                Button(name).IsEnabled = !busy;
            drives.IsEnabled = scopePath.IsEnabled = rows.IsEnabled = filter.IsEnabled = !busy;
            ((ProgressBar)window.FindName("Progress")).Visibility =
                Button("CancelButton").Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            Button("CancelButton").IsEnabled = busy;
            UpdateSelection();
        }

        private void Render()
        {
            if (current == null) return;
            bool insideArchive = archiveFile != null;
            bool hasPacked = insideArchive && current.Allocated.HasValue;
            bool atDriveRoot = current == root && volumeUsed.HasValue;
            Block("PrimaryLabel").Text = insideArchive ? "Packed entries" : atDriveRoot ? "Scanned on disk" : "On disk";
            Block("SizeLabel").Text = insideArchive ? "Unpacked size" : "File size";
            Block("Allocated").Text = current.Allocated.HasValue ? View.Format(current.Allocated.Value) : "—";
            Block("Logical").Text = View.Format(current.Size);
            Block("FileCount").Text = current.FileCount.ToString("N0");
            var location = Block("Location");
            location.Text = insideArchive ? $"{archiveFile.Name}{(current.Parent == null ? "" : $"   ›   {current.Path}")}" : current.Path;
            location.ToolTip = insideArchive ? archiveFile.Path : current.Path;
            Button("ContentsButton").Background = largest ? Inactive : Active;
            Button("LargestButton").Background = largest && !archivesOnly ? Active : Inactive;
            Button("ArchivesButton").Background = archivesOnly ? Active : Inactive;
            Button("ArchivesButton").Visibility = insideArchive ? Visibility.Collapsed : Visibility.Visible;
            rows.Columns[2].Header = insideArchive ? "Packed" : "On disk";
            rows.Columns[2].Visibility = insideArchive && !hasPacked ? Visibility.Collapsed : Visibility.Visible;
            rows.Columns[3].Header = insideArchive ? "Unpacked" : "File size";

            var entries = View.Largest(current, largest, filter.Text.Trim(), RowLimit, out int count, archivesOnly);
            rows.ItemsSource = entries.Select(item => new DisplayRow(item, current)).ToArray();
            foreach (var column in rows.Columns) column.SortDirection = null;
            rows.Columns[insideArchive && !hasPacked ? 3 : 2].SortDirection =
                System.ComponentModel.ListSortDirection.Descending;
            string detail = count > entries.Length ? $"Largest {entries.Length:N0} of {count:N0} items" : $"{entries.Length:N0} items";
            if (insideArchive)
            {
                detail += $"   ·   Selected archive file on disk: {View.Format(archiveFile.Allocated ?? 0)}";
                if (!hasPacked) detail += "   ·   Packed size per entry unavailable";
            }
            else
            {
                detail += $"   ·   Scan took {scanTime.TotalSeconds:0.0}s";
                if (inaccessible > 0) detail += $"   ·   {inaccessible:N0} inaccessible items or sizes";
                if (atDriveRoot)
                {
                    detail += $"\nVolume: {View.Format(volumeUsed.Value)} used   ·   {View.Format(volumeFree.Value)} free";
                    long unaccounted = volumeUsed.Value - current.Allocated.GetValueOrDefault();
                    if (unaccounted > 1024 * 1024) detail += $"   ·   {View.Format(unaccounted)} outside the scan totals";
                }
            }
            status.Text = detail;
            UpdateSelection();
        }

        private void OpenExplorer()
        {
            if (current == null) return;
            var entry = archiveFile ?? Selected ?? current;
            string path = entry.Path;
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var start = new ProcessStartInfo(Path.Combine(windows, "explorer.exe"))
            {
                UseShellExecute = false,
                WorkingDirectory = windows
            };
            if (entry.IsDirectory && Directory.Exists(path)) start.ArgumentList.Add(path);
            else if (!entry.IsDirectory && File.Exists(path)) start.Arguments = "/select,\"" + path + "\"";
            else { status.Text = $"This location has moved or is unavailable: {path}"; return; }
            try { Process.Start(start)?.Dispose(); }
            catch (System.ComponentModel.Win32Exception error) { status.Text = error.Message; }
        }
    }
}
