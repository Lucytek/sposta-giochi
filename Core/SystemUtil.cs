using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace SpostaGiochi.Core
{
    public static class SystemUtil
    {
        // ---------- Processi in esecuzione ----------

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        public static string ImagePath(int pid)
        {
            var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(32768);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>Percorsi completi dei programmi in esecuzione.</summary>
        public static List<string> RunningExePaths()
        {
            var list = new List<string>();
            foreach (var p in Process.GetProcesses())
            {
                try { var f = ImagePath(p.Id); if (f != null) list.Add(f); }
                catch { }
                finally { p.Dispose(); }
            }
            return list;
        }

        public static bool AnyRunningUnder(IEnumerable<string> exePaths, string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            var f = folder.TrimEnd('\\') + "\\";
            return exePaths.Any(e => e.StartsWith(f, StringComparison.OrdinalIgnoreCase));
        }

        // ---------- Sospensione del PC ----------

        [DllImport("kernel32.dll")]
        static extern uint SetThreadExecutionState(uint flags);

        /// <summary>Impedisce che il PC vada in sospensione finché l'oggetto è attivo.</summary>
        public sealed class KeepAwake : IDisposable
        {
            public KeepAwake() { SetThreadExecutionState(0x80000000 | 0x00000001); }
            public void Dispose() { SetThreadExecutionState(0x80000000); }
        }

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

        // ---------- Punto di ripristino ----------

        public static void CreateRestorePoint(string description)
        {
            var before = LastRestorePoint();
            using (var mc = new ManagementClass(new ManagementScope(@"\\.\root\default"),
                       new ManagementPath("SystemRestore"), null))
            {
                var r = mc.InvokeMethod("CreateRestorePoint", new object[] { description, 12, 100 });
                if (r != null && Convert.ToInt32(r) != 0)
                    throw new MoveException("Windows non ha creato il punto di ripristino (codice " + r + ").");
            }
            // Windows risponde "fatto" anche quando lo salta perché ne ha già creato uno nelle ultime 24 ore
            var after = LastRestorePoint();
            if (after.seq != null && after.seq == before.seq)
                throw new MoveException("Windows ne crea al massimo uno ogni 24 ore" +
                    (after.when != null ? " e l'ultimo è del " + after.when.Value.ToString("dd/MM/yyyy HH:mm") : "") +
                    ": vale quello.");
        }

        static (uint? seq, DateTime? when) LastRestorePoint()
        {
            try
            {
                uint? best = null; DateTime? when = null;
                using (var s = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\default"),
                           new ObjectQuery("SELECT SequenceNumber, CreationTime FROM SystemRestore")))
                    foreach (ManagementObject o in s.Get())
                        using (o)
                        {
                            var n = Convert.ToUInt32(o["SequenceNumber"]);
                            if (best == null || n > best)
                            {
                                best = n;
                                try { when = ManagementDateTimeConverter.ToDateTime(Convert.ToString(o["CreationTime"])); } catch { when = null; }
                            }
                        }
                return (best, when);
            }
            catch { return (null, null); }
        }

        // ---------- Dischi ----------

        public static List<DriveModel> GetDrives()
        {
            var kinds = DiskKinds();
            var sysDrive = PathUtil.DriveOf(Environment.SystemDirectory);
            var list = new List<DriveModel>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    var letter = d.Name.TrimEnd('\\').ToUpperInvariant();
                    kinds.TryGetValue(letter.Substring(0, 1), out var kind);
                    list.Add(new DriveModel
                    {
                        Letter = letter,
                        RootPath = d.RootDirectory.FullName,
                        Label = string.IsNullOrWhiteSpace(d.VolumeLabel)
                            ? (letter == sysDrive ? "Sistema" : "Disco locale") : d.VolumeLabel,
                        Format = d.DriveFormat,
                        Total = d.TotalSize,
                        Free = d.AvailableFreeSpace,
                        Kind = kind,
                        IsRemovable = d.DriveType == DriveType.Removable || kind == DiskKind.USB,
                        IsSystem = letter == sysDrive,
                    });
                }
                catch { /* disco non leggibile: lo salto */ }
            }
            if (!string.IsNullOrEmpty(ScanPaths.TestDriveRoot))
            {
                Directory.CreateDirectory(ScanPaths.TestDriveRoot);
                var real = new DriveInfo(Path.GetPathRoot(ScanPaths.TestDriveRoot));
                list.Add(new DriveModel
                {
                    Letter = "PROVA", RootPath = ScanPaths.TestDriveRoot, Label = "Disco di prova", Format = real.DriveFormat,
                    Total = real.TotalSize, Free = real.AvailableFreeSpace, Kind = DiskKind.SSD,
                });
            }
            return list;
        }

        // il tipo di disco non cambia mentre il programma è aperto: lo chiedo a Windows una volta ogni 5 minuti
        static Dictionary<string, DiskKind> kindsCache;
        static DateTime kindsAt;
        static readonly object kindsGate = new object();

        /// <summary>Tipo di disco (HDD, SSD, NVMe, USB) per lettera, se Windows lo sa dire.</summary>
        static Dictionary<string, DiskKind> DiskKinds()
        {
            lock (kindsGate)
            {
                if (kindsCache == null || (DateTime.UtcNow - kindsAt).TotalMinutes > 5)
                {
                    kindsCache = ReadDiskKinds();
                    kindsAt = DateTime.UtcNow;
                }
                return new Dictionary<string, DiskKind>(kindsCache, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>Da chiamare quando si collega o scollega un disco.</summary>
        public static void ForgetDiskKinds() { lock (kindsGate) kindsCache = null; }

        static Dictionary<string, DiskKind> ReadDiskKinds()
        {
            var result = new Dictionary<string, DiskKind>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                var disks = new Dictionary<string, DiskKind>();
                using (var s = new ManagementObjectSearcher(scope,
                           new ObjectQuery("SELECT DeviceId, MediaType, BusType FROM MSFT_PhysicalDisk")))
                    foreach (ManagementObject o in s.Get())
                    {
                        int bus = Convert.ToInt32(o["BusType"] ?? 0), media = Convert.ToInt32(o["MediaType"] ?? 0);
                        var k = bus == 17 ? DiskKind.NVMe : bus == 7 ? DiskKind.USB
                              : media == 3 ? DiskKind.HDD : media == 4 ? DiskKind.SSD : DiskKind.Sconosciuto;
                        disks[Convert.ToString(o["DeviceId"])] = k;
                    }
                using (var s = new ManagementObjectSearcher(scope,
                           new ObjectQuery("SELECT DriveLetter, DiskNumber FROM MSFT_Partition")))
                    foreach (ManagementObject o in s.Get())
                    {
                        var dl = o["DriveLetter"];
                        if (dl == null) continue;
                        char c = Convert.ToChar(dl);
                        if (c == '\0') continue;
                        if (disks.TryGetValue(Convert.ToString(o["DiskNumber"]), out var k))
                            result[c.ToString()] = k;
                    }
            }
            catch { /* su alcuni PC questa informazione non è disponibile */ }
            return result;
        }

        // ---------- Avvio di un programma senza permessi di amministratore ----------

        /// <summary>Avvia un programma come utente normale (tramite Esplora risorse), non come amministratore.</summary>
        public static void StartAsUser(string target)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = false }); }
            catch { }
        }
    }

    /// <summary>Corregge i percorsi nel registro di Windows, ricordando i valori vecchi.</summary>
    public static class RegistryFix
    {
        const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

        public static void FixUninstallEntries(string oldPath, string newPath, UndoLog log)
        {
            FixUnder(RegistryHive.LocalMachine, RegistryView.Registry64, Uninstall, oldPath, newPath, log);
            FixUnder(RegistryHive.LocalMachine, RegistryView.Registry32, Uninstall, oldPath, newPath, log);
            FixUnder(RegistryHive.CurrentUser, RegistryView.Default, Uninstall, oldPath, newPath, log);
        }

        public static void FixGog(string gogId, string oldPath, string newPath, UndoLog log)
        {
            if (string.IsNullOrEmpty(gogId)) return;
            FixKey(RegistryHive.LocalMachine, RegistryView.Registry32, @"SOFTWARE\GOG.com\Games\" + gogId, oldPath, newPath, log);
        }

        /// <summary>Ubisoft Connect: cartella del gioco nel registro (le barre sono "/" o "\", vanno bene entrambe).</summary>
        public static void FixUbisoft(string id, string oldPath, string newPath, UndoLog log)
        {
            if (string.IsNullOrEmpty(id)) throw new MoveException("Non trovo i dati di Ubisoft Connect per questo gioco.");
            FixKey(RegistryHive.LocalMachine, RegistryView.Registry32, GameScanner.UbisoftInstalls + "\\" + id, oldPath, newPath, log);
        }

        static void FixUnder(RegistryHive hive, RegistryView view, string parent, string oldPath, string newPath, UndoLog log)
        {
            string[] names;
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.OpenSubKey(parent))
            {
                if (k == null) return;
                names = k.GetSubKeyNames();
            }
            foreach (var n in names) FixKey(hive, view, parent + "\\" + n, oldPath, newPath, log);
        }

        static void FixKey(RegistryHive hive, RegistryView view, string keyPath, string oldPath, string newPath, UndoLog log)
        {
            var changes = new List<(string name, string oldV, string newV, RegistryValueKind kind)>();
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.OpenSubKey(keyPath))
            {
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    var kind = k.GetValueKind(name);
                    if (kind != RegistryValueKind.String && kind != RegistryValueKind.ExpandString) continue;
                    var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (v == null) continue;
                    var nv = PathUtil.ReplacePath(v, oldPath, newPath);
                    if (nv != v) changes.Add((name, v, nv, kind));
                }
            }
            if (changes.Count == 0) return;
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.OpenSubKey(keyPath, true))
            {
                foreach (var c in changes)
                {
                    log.Registry(hive, view, keyPath, c.name, c.oldV, c.kind);
                    k.SetValue(c.name, c.newV, c.kind);
                }
            }
        }

        public static void Restore(UndoStep s)
        {
            var hive = s.Hive == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
            var view = s.View == "32" ? RegistryView.Registry32 : s.View == "64" ? RegistryView.Registry64 : RegistryView.Default;
            var kind = (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), s.ValueKind);
            using (var b = RegistryKey.OpenBaseKey(hive, view))
            using (var k = b.OpenSubKey(s.Key, true))
                k?.SetValue(s.Name, s.OldValue, kind);
        }
    }

    /// <summary>Corregge i collegamenti (.lnk) su desktop e menu Start.</summary>
    public static class Shortcuts
    {
        static IEnumerable<string> Folders()
        {
            yield return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
            yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        }

        static IEnumerable<string> AllShortcuts()
        {
            foreach (var f in Folders().Where(f => !string.IsNullOrEmpty(f) && Directory.Exists(f)).Distinct())
            {
                var stack = new Stack<string>();
                stack.Push(f);
                while (stack.Count > 0)
                {
                    var dir = stack.Pop();
                    string[] files = new string[0], dirs = new string[0];
                    try { files = Directory.GetFiles(dir, "*.lnk"); dirs = Directory.GetDirectories(dir); }
                    catch { }
                    foreach (var x in files) yield return x;
                    foreach (var d in dirs) stack.Push(d);
                }
            }
        }

        static readonly string[] Props = { "TargetPath", "WorkingDirectory", "IconLocation", "Arguments" };

        public static void Fix(string oldPath, string newPath, UndoLog log)
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return;
            object shell = Activator.CreateInstance(type);
            try
            {
                foreach (var file in AllShortcuts())
                {
                    object lnk = null;
                    try
                    {
                        lnk = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { file });
                        var values = Props.ToDictionary(p => p, p => lnk.GetType().InvokeMember(p, BindingFlags.GetProperty, null, lnk, null) as string);
                        if (!values.Values.Any(v => PathUtil.ContainsPath(v, oldPath))) continue;
                        log.SaveFile(file);
                        foreach (var p in Props)
                        {
                            var nv = PathUtil.ReplacePath(values[p], oldPath, newPath);
                            if (nv != values[p])
                                lnk.GetType().InvokeMember(p, BindingFlags.SetProperty, null, lnk, new object[] { nv });
                        }
                        lnk.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                    }
                    catch (MoveException) { throw; }
                    catch { /* collegamento illeggibile: lo salto */ }
                    finally { if (lnk != null) Marshal.ReleaseComObject(lnk); }
                }
            }
            finally { Marshal.ReleaseComObject(shell); }
        }
    }
}
