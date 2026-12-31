using System;
using System.IO;
using System.Text;

namespace CS2MCP
{
    /// <summary>
    /// Writes small JSON state files through a flushed temp file and atomic
    /// replace, keeping the previous good version as a .bak sibling.
    /// </summary>
    internal static class AtomicFile
    {
        /// <summary>
        /// Restores the main file from a validated .bak copy without moving the
        /// corrupt main file over the good backup (it is kept as .corrupt).
        /// </summary>
        public static bool HealFromBackup(string path)
        {
            string backup = path + ".bak";
            if (!File.Exists(backup))
            {
                return false;
            }
            string temp = path + ".heal";
            string corrupt = UniqueCorruptPath(path);
            try
            {
                File.Copy(backup, temp, true);
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(temp, path, corrupt, true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(path, corrupt, true);
                        File.Delete(path);
                        File.Move(temp, path);
                    }
                }
                else
                {
                    File.Move(temp, path);
                }
                return true;
            }
            catch
            {
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch
                {
                    // Best-effort cleanup only.
                }
                return false;
            }
        }

        private static string UniqueCorruptPath(string path)
        {
            string corrupt = path + ".corrupt";
            if (!File.Exists(corrupt))
            {
                return corrupt;
            }
            string stamped = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
            int suffix = 1;
            string candidate = stamped;
            while (File.Exists(candidate))
            {
                candidate = stamped + "-" + suffix++;
            }
            return candidate;
        }

        public static void WriteAllText(string path, string contents)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            string temp = path + ".tmp";
            string backup = path + ".bak";
            try
            {
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.Write(contents);
                    writer.Flush();
                    stream.Flush(true);
                }
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(temp, path, backup, true);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(path, backup, true);
                        File.Delete(path);
                        File.Move(temp, path);
                    }
                }
                else
                {
                    File.Move(temp, path);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch
                {
                    // Best-effort cleanup only; preserve the original exception.
                }
                throw;
            }
        }
    }
}
