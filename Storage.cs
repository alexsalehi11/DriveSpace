using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DriveSpace
{
    public sealed class Item
    {
        public string Name { get; }
        public bool IsDirectory { get; }
        public Item Parent { get; }
        public List<Item> Children { get; }
        public long Size { get; internal set; }
        public long? Allocated { get; internal set; }
        public int FileCount { get; internal set; }
        public string Path
        {
            get
            {
                if (Parent == null || Parent.Archive != null) return Name;
                var nodes = new Stack<string>();
                Item node = this;
                while (node.Parent != null && node.Parent.Archive == null)
                {
                    nodes.Push(node.Name);
                    node = node.Parent;
                }
                return System.IO.Path.Join(node.Name, string.Join(System.IO.Path.DirectorySeparatorChar, nodes));
            }
        }
        public string Archive { get; internal set; }
        public bool IsArchive => !IsDirectory && GetArchiveType(Name) != null;
        public string Type => IsDirectory ? "Folder" : IsArchive ? GetArchiveType(Name) : "File";
        internal long Weight => Allocated ?? Size;

        internal Item(string name, bool isDirectory, Item parent = null)
        {
            Name = name;
            IsDirectory = isDirectory;
            Parent = parent;
            if (isDirectory) Children = new List<Item>();
        }

        private static string GetArchiveType(string name)
        {
            if (Regex.IsMatch(name, @"\.tar\.(gz|bz2|xz|zst)$", RegexOptions.IgnoreCase)) return "TAR";
            switch (System.IO.Path.GetExtension(name).ToLowerInvariant())
            {
                case ".zip": return "ZIP";
                case ".7z": return "7Z";
                case ".rar": return "RAR";
                case ".tar": case ".tgz": case ".tbz2": case ".txz": return "TAR";
                default: return null;
            }
        }
    }

    public sealed class Scan
    {
        private const sbyte ExposePlaceholders = 2;

        [DllImport("ntdll.dll")]
        private static extern sbyte RtlSetThreadPlaceholderCompatibilityMode(sbyte mode);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetCompressedFileSize(string path, out uint high);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDiskFreeSpace(string root, out uint sectors, out uint bytes, out uint free, out uint total);

        private long allocationUnit;
        private int visited;
        private int inaccessible;
        public int Visited => Volatile.Read(ref visited);
        public int Inaccessible => Volatile.Read(ref inaccessible);
        public long? VolumeUsed { get; private set; }
        public long? VolumeFree { get; private set; }
        public Task<Item> Work { get; }

        public Scan(string path, CancellationToken token)
        {
            Work = Task.Run(() =>
            {
                var root = Path.GetPathRoot(path);
                if (string.Equals(root, path, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        var drive = new DriveInfo(root);
                        VolumeFree = drive.TotalFreeSpace;
                        VolumeUsed = drive.TotalSize - VolumeFree;
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { }
                }
                allocationUnit = GetDiskFreeSpace(root, out uint sectors, out uint bytes, out _, out _) ?
                    Math.Max(1L, (long)sectors * bytes) : 1L;
                var item = new Item(path, true);
                // Windows may disguise online-only files as ordinary files by default.
                sbyte previousMode = -1;
                try { previousMode = RtlSetThreadPlaceholderCompatibilityMode(ExposePlaceholders); }
                catch (EntryPointNotFoundException) { /* Older hosts still support ordinary directories. */ }
                try
                {
                    ScanFolder(new DirectoryInfo(path), item, token, true);
                    return item;
                }
                finally
                {
                    if (previousMode >= 0) RtlSetThreadPlaceholderCompatibilityMode(previousMode);
                }
            }, token);
        }

        private void ScanFolder(DirectoryInfo folder, Item item, CancellationToken token, bool isRoot = false)
        {
            item.Allocated = 0;
            try
            {
                foreach (var entry in folder.EnumerateFileSystemInfos())
                {
                    token.ThrowIfCancellationRequested();
                    Item child;
                    try
                    {
                        var flags = entry.Attributes;
                        if ((flags & FileAttributes.ReparsePoint) != 0 && entry.LinkTarget != null)
                            continue;

                        if (entry is DirectoryInfo directory)
                        {
                            child = new Item(entry.Name, true, item);
                            ScanFolder(directory, child, token);
                        }
                        else
                        {
                            var size = ((FileInfo)entry).Length;
                            child = new Item(entry.Name, false, item)
                            {
                                Size = size,
                                Allocated = GetAllocation(entry.FullName, size, flags),
                                FileCount = 1
                            };
                            Interlocked.Increment(ref visited);
                        }
                    }
                    catch (Exception error) when (error is UnauthorizedAccessException || error is IOException)
                    {
                        Interlocked.Increment(ref inaccessible);
                        continue;
                    }
                    Add(item, child);
                }
            }
            catch (Exception error) when (!isRoot && (error is UnauthorizedAccessException || error is IOException))
            {
                Interlocked.Increment(ref inaccessible);
            }
        }

        public static string ExtendedPath(string path)
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                path.StartsWith(@"\\.\", StringComparison.Ordinal)) return path;
            return path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
        }

        private long GetAllocation(string path, long length, FileAttributes flags)
        {
            const FileAttributes special = FileAttributes.Compressed | FileAttributes.SparseFile | FileAttributes.Offline | FileAttributes.ReparsePoint;
            if ((flags & special) != 0)
            {
                string extended = ExtendedPath(path);
                uint low = GetCompressedFileSize(extended, out uint high);
                if (low == uint.MaxValue && Marshal.GetLastWin32Error() != 0)
                {
                    Interlocked.Increment(ref inaccessible);
                    return 0;
                }
                length = ((long)high << 32) | low;
            }
            return (length + allocationUnit - 1) / allocationUnit * allocationUnit;
        }

        internal static void Add(Item folder, Item child)
        {
            folder.Children.Add(child);
            folder.Size += child.Size;
            if (folder.Allocated.HasValue)
                folder.Allocated += child.Allocated ?? 0;
            folder.FileCount += child.FileCount;
        }
    }

    public static class View
    {
        public static Item[] Largest(Item root, bool recursive, string search, int limit, out int count, bool archivesOnly = false)
        {
            IEnumerable<Item> candidates = recursive ? Files(root) : root.Children;
            if (archivesOnly)
                candidates = candidates.Where(item => item.IsArchive);
            if (!String.IsNullOrWhiteSpace(search))
                candidates = candidates.Where(item => item.Name.Contains(search, StringComparison.OrdinalIgnoreCase));
            var largest = new PriorityQueue<Item, long>();
            count = 0;
            foreach (var item in candidates)
            {
                count++;
                if (largest.Count < limit)
                    largest.Enqueue(item, item.Weight);
                else
                    largest.EnqueueDequeue(item, item.Weight);
            }
            return largest.UnorderedItems.Select(row => row.Element)
                .OrderByDescending(item => item.Weight).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static IEnumerable<Item> Files(Item folder)
        {
            var pending = new Stack<Item>();
            pending.Push(folder);
            while (pending.Count > 0)
            {
                foreach (var item in pending.Pop().Children)
                    if (item.IsDirectory) pending.Push(item);
                    else yield return item;
            }
        }

        public static string Format(long bytes)
        {
            if (bytes >= 1099511627776L) return (bytes / 1099511627776d).ToString("0.00") + " TiB";
            if (bytes >= 1073741824L) return (bytes / 1073741824d).ToString("0.00") + " GiB";
            if (bytes >= 1048576L) return (bytes / 1048576d).ToString("0.0") + " MiB";
            if (bytes >= 1024L) return (bytes / 1024d).ToString("0.0") + " KiB";
            return bytes.ToString("N0") + " B";
        }
    }

    public sealed class DisplayRow
    {
        public Item Entry { get; }
        public string Name => Entry.Name;
        public string FullLocation => Entry.Path;
        public string Type => Entry.Type;
        public long? Allocated => Entry.Allocated;
        public long Size => Entry.Size;
        public string AllocatedText => Allocated.HasValue ? View.Format(Allocated.Value) : "—";
        public string SizeText => View.Format(Size);
        public string Location { get; }
        public double Share { get; }
        public string ShareText => Share <= 0 ? "—" : Share < 0.1 ? "<0.1%" : Share.ToString("0.#") + "%";

        public DisplayRow(Item item, Item root)
        {
            Entry = item;
            Share = root.Weight > 0 ? 100d * item.Weight / root.Weight : 0;
            if (item.Parent == root)
            {
                Location = "";
                return;
            }
            var parts = new Stack<string>();
            for (Item part = item.Parent; part != null && part != root; part = part.Parent)
                parts.Push(part.Name);
            Location = string.Join(@"\", parts);
        }
    }

    public static class Archives
    {
        private static readonly Regex TarRow = new Regex(
            @"^(?<type>\S)\S*\s+\d+\s+\S+\s+\S+\s+(?<size>\d+)\s+\S+\s+\d+\s+\S+\s(?<name>.+)$",
            RegexOptions.CultureInvariant);

        public static Task<Item> ReadAsync(string path, CancellationToken token) =>
            Task.Run(() => Read(path, token), token);

        private static Item Read(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            bool zip = Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);
            var root = new Item(Path.GetFileName(path), true)
            {
                Archive = path,
                Allocated = zip ? 0L : (long?)null
            };
            var folders = new Dictionary<(Item, string), Item>();

            if (zip)
            {
                using var archive = ZipFile.OpenRead(path);
                foreach (var entry in archive.Entries)
                {
                    token.ThrowIfCancellationRequested();
                    AddEntry(root, folders, entry.FullName, entry.Length, entry.CompressedLength, entry.Name.Length == 0);
                }
            }
            else
            {
                string tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
                if (!File.Exists(tar))
                    throw new IOException("Windows tar.exe is unavailable. ZIP browsing still works.");
                var start = new ProcessStartInfo(tar)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (var arg in new[] { "--numeric-owner", "-tvf", path })
                    start.ArgumentList.Add(arg);
                using var process = Process.Start(start);
                using var cancel = token.Register(() =>
                {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                });
                var stderr = process.StandardError.ReadToEndAsync();
                string line;
                int unread = 0;
                while ((line = process.StandardOutput.ReadLine()) != null)
                {
                    token.ThrowIfCancellationRequested();
                    var match = TarRow.Match(line);
                    if (!match.Success) { unread++; continue; }
                    string type = match.Groups["type"].Value;
                    if (type != "-" && type != "d") continue;
                    AddEntry(root, folders, match.Groups["name"].Value.TrimStart(),
                        long.Parse(match.Groups["size"].Value, CultureInfo.InvariantCulture), null, type == "d");
                }
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                var message = stderr.GetAwaiter().GetResult().Trim();
                if (process.ExitCode != 0 || unread != 0)
                    throw new IOException(message.Length > 0 ? message : "Windows could not read this archive’s listing.");
            }
            return root;
        }

        private static void AddEntry(Item root, Dictionary<(Item, string), Item> folders,
            string path, long size, long? packed, bool isDirectory)
        {
            var names = path.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(name => name != ".").ToArray();
            if (names.Length == 0) return;
            if (names.Length > 512) throw new InvalidDataException("Archive folders exceed 512 levels.");
            Item folder = root;
            int directoryCount = isDirectory ? names.Length : names.Length - 1;
            for (int index = 0; index < directoryCount; index++)
            {
                if (!folders.TryGetValue((folder, names[index]), out Item child))
                {
                    child = new Item(names[index], true, folder) { Allocated = root.Allocated };
                    if (child.Allocated.HasValue) child.Allocated = 0;
                    folder.Children.Add(child);
                    folders.Add((folder, names[index]), child);
                }
                folder = child;
            }
            if (isDirectory) return;
            var file = new Item(names[names.Length - 1], false, folder) { Size = size, Allocated = packed, FileCount = 1 };
            folder.Children.Add(file);
            for (Item ancestor = folder; ancestor != null; ancestor = ancestor.Parent)
            {
                ancestor.Size = checked(ancestor.Size + size);
                if (ancestor.Allocated.HasValue) ancestor.Allocated += packed ?? 0;
                ancestor.FileCount++;
            }
        }
    }
}
