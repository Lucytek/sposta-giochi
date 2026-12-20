using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace SpostaGiochi.Core
{
    // Processi, sospensione, punto di ripristino e avvio di programmi.
    public static partial class SystemUtil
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

        // ---------- Avvio di un programma senza permessi di amministratore ----------

        /// <summary>Avvia un programma come utente normale (tramite Esplora risorse), non come amministratore.</summary>
        public static void StartAsUser(string target)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = false }); }
            catch { }
        }
    }
}
