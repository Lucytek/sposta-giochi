using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace SpostaGiochi.Core
{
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
}
