using System;
using System.IO;
using System.Text;

namespace UnityCLIExtensions
{
    /// <summary>
    /// Keeps the package's JSON-lines logs (failures, field notes, the dialog journal) from growing without end: once a
    /// file passes <see cref="MaxBytes"/>, its oldest lines are dropped until <see cref="KeepBytes"/> remain.
    /// </summary>
    public static class JsonLines
    {
        /// <summary>A log is trimmed once it is bigger than this (4 MB, about ten thousand failures).</summary>
        public const long MaxBytes = 4L * 1024 * 1024;

        /// <summary>What a trimmed log keeps: its newest whole lines that fit in this.</summary>
        public const long KeepBytes = 2L * 1024 * 1024;

        /// <summary>
        /// Drops the oldest lines of <paramref name="path"/> when it is bigger than <paramref name="maxBytes"/>, keeping
        /// the newest whole lines that fit in <paramref name="keepBytes"/>. The new file is written beside it and moved
        /// over it, so a reader never sees half a file. Returns true when it trimmed. Never throws: a file another
        /// process holds is left for the next write.
        /// </summary>
        public static bool TrimIfLarge(string path, long maxBytes = MaxBytes, long keepBytes = KeepBytes)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= maxBytes) return false;
                byte[] tail;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, fs.Length - keepBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    tail = new byte[fs.Length - start];
                    int read = 0;
                    while (read < tail.Length)
                    {
                        int n = fs.Read(tail, read, tail.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    if (read < tail.Length) Array.Resize(ref tail, read);
                }
                // Start after the first line break: the first line is cut.
                int first = Array.IndexOf(tail, (byte)'\n');
                int from = first < 0 ? tail.Length : first + 1;
                string temp = path + ".trim";
                using (var outStream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    outStream.Write(tail, from, tail.Length - from);
                File.Copy(temp, path, true);
                File.Delete(temp);
                return true;
            }
            catch
            {
                try { File.Delete(path + ".trim"); } catch { }
                return false;
            }
        }
    }
}
