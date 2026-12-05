using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CodexProfileSwitcher
{
    public static class ManagedHomePaths
    {
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;
        private const uint ShareReadWriteDelete = 7;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(IntPtr handle, StringBuilder path, uint size, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        public static string DefaultRoot
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cps", "h"); }
        }

        public static void EnsureSocketFits(string home)
        {
            // Codex uses sockaddr_un even on Windows: the entire UTF-8 path,
            // including its terminator, must fit in the 108-byte sun_path.
            string socket = Path.Combine(Path.GetFullPath(home), "app-server-control", "app-server-control.sock");
            if (Encoding.UTF8.GetByteCount(socket) >= 108)
                throw new ManagedHomeMigrationException("Путь профиля слишком длинный для фонового сервера Codex. Нужна более короткая папка профилей.");
        }

        public static void CreateJunction(string linkPath, string targetPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(linkPath));
            ProcessStartInfo start = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                "/d /c mklink /J \"" + linkPath + "\" \"" + targetPath + "\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (Process process = Process.Start(start))
            {
                string output = process.StandardOutput.ReadToEnd();
                string error = process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0 || !Directory.Exists(linkPath) ||
                    (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) == 0)
                    throw new IOException("The legacy profile path could not be preserved.");
            }
        }

        public static void DeleteJunction(string linkPath)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(linkPath); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((attributes & FileAttributes.ReparsePoint) == 0)
                throw new IOException("The legacy profile alias is no longer a junction.");
            Directory.Delete(linkPath, false);
        }

        public static bool IsJunctionTo(string linkPath, string targetPath)
        {
            if (!Directory.Exists(linkPath) || (File.GetAttributes(linkPath) & FileAttributes.ReparsePoint) == 0) return false;
            IntPtr handle = CreateFile(linkPath, 0, ShareReadWriteDelete, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero);
            if (handle == new IntPtr(-1)) throw new IOException("The legacy profile alias target could not be checked safely.");
            try
            {
                StringBuilder resolved = new StringBuilder(1024);
                uint count = GetFinalPathNameByHandle(handle, resolved, (uint)resolved.Capacity, 0);
                if (count == 0 || count >= resolved.Capacity) throw new IOException("The legacy profile alias target could not be checked safely.");
                string actualPath = resolved.ToString();
                if (actualPath.StartsWith("\\\\?\\", StringComparison.Ordinal)) actualPath = actualPath.Substring(4);
                return String.Equals(Path.GetFullPath(actualPath).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(targetPath).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
            }
            finally { CloseHandle(handle); }
        }
    }

    public sealed class ManagedHomeMigrationException : InvalidOperationException
    {
        public ManagedHomeMigrationException(string message) : base(message) { }
    }
}
