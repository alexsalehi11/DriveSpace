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

        internal static int CopyVerified(string source, string folder)
        {
            var dest = Path.Combine(folder, "Drive Space.exe");
            Directory.CreateDirectory(folder);
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a folder that is not a directory link.");
            byte[] hash = Hash(source);
            if (!File.Exists(dest))
            {
                string tmp = Path.Combine(folder, Path.GetRandomFileName());
                File.Copy(source, tmp, false);
                try
                {
                    if (!CryptographicOperations.FixedTimeEquals(hash, Hash(tmp)))
                        throw new IOException("Copy verification failed.");
                    File.Move(tmp, dest, false);
                }
                finally { File.Delete(tmp); }
            }
            if ((File.GetAttributes(dest) & FileAttributes.ReparsePoint) != 0 ||
                !CryptographicOperations.FixedTimeEquals(hash, Hash(dest)))
                throw new IOException("A different installation exists. Move it first or run the portable version.");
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
                if (MessageBox.Show($"Install Drive Space for your account?\n\n{target}\n\nAdd a Start menu shortcut. No startup service.",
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
