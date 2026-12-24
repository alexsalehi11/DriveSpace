using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;

namespace DriveSpace
{
    // Only used by the standalone release. Never run as part of a normal scan.
    internal static class Install
    {
        static byte[] Hash(string path)
        {
            using var stream = File.OpenRead(path);
            return SHA256.HashData(stream);
        }

        private static void CheckExisting(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The destination is a link.");
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            if (info.ProductName != "Drive Space" || info.OriginalFilename != "Drive Space.dll")
                throw new IOException("Another file uses this name. It was left untouched.");
        }

        internal static int CopyVerified(string source, string folder)
        {
            var dest = Path.Combine(folder, "Drive Space.exe");
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a folder that is not a directory link.");
            byte[] hash = Hash(source), previous = null;
            if (File.Exists(dest))
            {
                CheckExisting(dest);
                previous = Hash(dest);
                if (CryptographicOperations.FixedTimeEquals(previous, hash)) return 0;
            }
            string tmp = Path.Combine(folder, Path.GetRandomFileName());
            string backup = dest + "." + Guid.NewGuid().ToString("N") + ".bak";
            File.Copy(source, tmp, false);
            try
            {
                if (!CryptographicOperations.FixedTimeEquals(hash, Hash(tmp)))
                    throw new IOException("Copy verification failed.");
                if (previous == null) File.Move(tmp, dest, false);
                else
                {
                    CheckExisting(dest);
                    if (!CryptographicOperations.FixedTimeEquals(previous, Hash(dest)))
                        throw new IOException("The installed file changed. Retry the update.");
                    File.Replace(tmp, dest, backup);
                    if (!CryptographicOperations.FixedTimeEquals(previous, Hash(backup)))
                        throw new IOException("Check the backup at " + backup);
                }
                if (!CryptographicOperations.FixedTimeEquals(hash, Hash(dest)))
                    throw new IOException("Installation verification failed. Check the installation folder.");
            }
            finally { File.Delete(tmp); }
            return 0;
        }

        internal static int Run()
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "DriveSpace");
                string target = Path.Combine(dir, "Drive Space.exe");
                string shortcut = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),
                    "Drive Space.lnk");
                if (MessageBox.Show($"Install or update Drive Space for your account?\n\n{target}\n\nKeep a backup of the previous version and add a Start menu shortcut.",
                    "Drive Space setup", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
                    return 1;
                CopyVerified(Environment.ProcessPath, dir);
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                dynamic link = shell.CreateShortcut(shortcut);
                if (File.Exists(shortcut) && !String.Equals((string)link.TargetPath, target, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("An unrelated Start menu shortcut already exists. The app was copied to " + target);
                link.TargetPath = target;
                link.WorkingDirectory = dir;
                link.Save();
                MessageBox.Show("Open Drive Space from the Start menu.", "Drive Space");
                return 0;
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "Drive Space setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 1;
            }
        }
    }
}
