using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace SpostaGiochi.Core
{
    // Cartelle e file: collegamenti, scrittura definitiva su disco e cancellazione.
    public static partial class SystemUtil
    {
        // ---------- Collegamenti junction ----------

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool RemoveDirectoryW(string path);

        public static bool IsReparsePoint(string path)
        {
            try { return (File.GetAttributes(PathUtil.L(path)) & FileAttributes.ReparsePoint) != 0; }
            catch { return false; }
        }

        public static void CreateJunction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEnd();
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 || !IsReparsePoint(link))
                    throw new MoveException("Non sono riuscito a creare il collegamento nel percorso originale. " + err.Trim());
            }
        }

        /// <summary>Toglie solo il collegamento, senza toccare i file a cui punta.</summary>
        public static void RemoveJunction(string link)
        {
            if (!IsReparsePoint(link)) throw new MoveException("Il percorso " + link + " non è un collegamento.");
            if (!RemoveDirectoryW(PathUtil.L(link)))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        /// <summary>File system del disco che contiene il percorso (null se non si sa).</summary>
        public static string FormatOf(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(PathUtil.Clean(path))).DriveFormat; }
            catch { return null; }
        }

        /// <summary>I collegamenti (junction) funzionano su NTFS e ReFS (anche Dev Drive di Windows 11).</summary>
        public static bool SupportsJunction(string format) =>
            string.Equals(format, "NTFS", StringComparison.OrdinalIgnoreCase) || string.Equals(format, "ReFS", StringComparison.OrdinalIgnoreCase);

        // ---------- Scrittura definitiva su disco ----------

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool FlushFileBuffers(Microsoft.Win32.SafeHandles.SafeFileHandle h);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        /// <summary>
        /// Fa scrivere davvero sul disco i file appena copiati (Windows li tiene un po' in memoria).
        /// Prima prova a svuotare tutto il disco in un colpo (serve essere amministratore),
        /// altrimenti lo fa file per file.
        /// </summary>
        public static void FlushToDisk(string folder, IEnumerable<string> files)
        {
            var root = Path.GetPathRoot(PathUtil.Clean(folder));
            if (root != null && root.Length >= 2 && root[1] == ':')
            {
                using (var h = CreateFileW(@"\\.\" + root.Substring(0, 2), 0x40000000 /* GENERIC_WRITE */, 3 /* READ|WRITE */, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0, IntPtr.Zero))
                    if (!h.IsInvalid && FlushFileBuffers(h)) return;
            }
            var list = files.ToList();
            FastCopy.ForEach(list.Count, new CopyPlan { Start = 4, Candidates = new[] { 4 } }, System.Threading.CancellationToken.None, i =>
            {
                var p = PathUtil.L(list[i]);
                // i file in sola lettura si aprono in scrittura solo togliendo per un attimo l'attributo
                var attr = File.GetAttributes(p);
                var ro = (attr & FileAttributes.ReadOnly) != 0;
                if (ro) File.SetAttributes(p, attr & ~FileAttributes.ReadOnly);
                try
                {
                    using (var fs = new FileStream(p, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1))
                        fs.Flush(true);
                }
                finally { if (ro) File.SetAttributes(p, attr); }
            });
        }

        // ---------- Cancellazione sicura ----------

        /// <summary>
        /// Cancella una cartella e tutto il suo contenuto. I collegamenti al suo interno vengono tolti
        /// senza entrare nelle cartelle a cui puntano. Rifiuta percorsi troppo corti (radici dei dischi).
        /// </summary>
        public static void DeleteFolder(string path, Action<long, string> onFile = null)
        {
            var clean = PathUtil.Clean(path);
            if (clean.Count(c => c == '\\') < 2)
                throw new MoveException("Per sicurezza non cancello una cartella così in alto: " + clean);
            var sys = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            if (sys.Any(s => !string.IsNullOrEmpty(s) && PathUtil.Same(s, clean)))
                throw new MoveException("Per sicurezza non cancello una cartella di sistema: " + clean);
            if (IsReparsePoint(clean)) { RemoveJunction(clean); return; }
            DeleteTree(new DirectoryInfo(PathUtil.L(clean)), onFile);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFileW(string path);

        /// <summary>
        /// Cancellazione veloce: prima elenca tutto, poi cancella i file con più thread
        /// (quanti, lo decide misurando la velocità), infine toglie le cartelle dalla più profonda.
        /// Ogni file costa una sola operazione, due solo se è in sola lettura.
        /// </summary>
        static void DeleteTree(DirectoryInfo root, Action<long, string> onFile)
        {
            var files = new List<FileInfo>();
            var dirs = new List<DirectoryInfo> { root };
            var links = new List<DirectoryInfo>();
            for (int k = 0; k < dirs.Count; k++)
                foreach (var e in dirs[k].EnumerateFileSystemInfos())
                {
                    if (e is DirectoryInfo d)
                    {
                        if ((d.Attributes & FileAttributes.ReparsePoint) != 0) links.Add(d);   // collegamento: lo tolgo senza entrarci
                        else dirs.Add(d);
                    }
                    else files.Add((FileInfo)e);
                }

            long count = 0;
            var gate = new object();
            FastCopy.ForEach(files.Count, new CopyPlan { Start = 2, Candidates = new[] { 1, 2, 4, 8 } }, System.Threading.CancellationToken.None, i =>
            {
                var f = files[i];
                if ((f.Attributes & (FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Hidden)) != 0)
                    File.SetAttributes(f.FullName, FileAttributes.Normal);
                if (!DeleteFileW(f.FullName))
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err != 2) throw new IOException("Non riesco a cancellare " + f.FullName, new Win32Exception(err));
                }
                System.Threading.Interlocked.Increment(ref count);
                if (onFile != null) lock (gate) onFile(f.Length, f.FullName);
            }, () => System.Threading.Interlocked.Read(ref count));

            foreach (var l in links)
                if (!RemoveDirectoryW(l.FullName)) throw new Win32Exception(Marshal.GetLastWin32Error());
            for (int k = dirs.Count - 1; k >= 0; k--)
            {
                var d = dirs[k];
                if ((d.Attributes & FileAttributes.ReadOnly) != 0) d.Attributes &= ~FileAttributes.ReadOnly;
                d.Delete(false);
            }
        }
    }
}
