using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace SpostaGiochi.Core
{
    /// <summary>
    /// Giochi degli altri launcher (EA app, Ubisoft Connect, Battle.net, Rockstar, Riot, Amazon Games, HoYoPlay, itch.io).
    /// Si leggono solo registro e cartelle, senza modificare nulla.
    /// </summary>
    public static partial class GameScanner
    {
        class UninstallEntry { public string Key, Name, Publisher, Location, UninstallString; }

        /// <summary>Programmi installati come li vede "App installate" di Windows.</summary>
        static List<UninstallEntry> Uninstalls()
        {
            var list = new List<UninstallEntry>();
            void Read(RegistryHive hive, RegistryView view)
            {
                try
                {
                    using (var b = RegistryKey.OpenBaseKey(hive, view))
                    using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (k == null) return;
                        foreach (var n in k.GetSubKeyNames())
                            using (var e = k.OpenSubKey(n))
                            {
                                if (e == null) continue;
                                list.Add(new UninstallEntry
                                {
                                    Key = n, Name = (e.GetValue("DisplayName") as string)?.Trim(), Publisher = e.GetValue("Publisher") as string ?? "",
                                    Location = e.GetValue("InstallLocation") as string, UninstallString = e.GetValue("UninstallString") as string ?? "",
                                });
                            }
                    }
                }
                catch { }
            }
            Read(RegistryHive.LocalMachine, RegistryView.Registry64);
            Read(RegistryHive.LocalMachine, RegistryView.Registry32);
            Read(RegistryHive.CurrentUser, RegistryView.Default);
            return list;
        }

        static bool Usable(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                var p = PathUtil.Clean(path);
                // la radice di un disco non è mai la cartella di un gioco
                return Directory.Exists(p) && p.TrimEnd('\\').Length > 3;
            }
            catch { return false; }
        }

        static Game Junction(string id, string name, Launcher l, string path) => new Game
        {
            Id = id, Name = name, Launcher = l, InstallPath = PathUtil.Clean(path),
            // questi launcher non permettono di cambiare la cartella da fuori: si sposta lasciando un collegamento
            UseJunction = true,
        };

        static IEnumerable<Game> ScanOthers()
        {
            var games = new List<Game>();
            List<UninstallEntry> un = null;
            List<UninstallEntry> U() => un ?? (un = Uninstalls());
            void Add(Func<IEnumerable<Game>> f) { try { games.AddRange(f()); } catch { } }
            Add(() => ScanUbisoft(U()));
            Add(() => ScanEa(U()));
            Add(() => ScanBattleNet(U()));
            Add(() => ScanRockstar(U()));
            Add(() => ScanRiot(U()));
            Add(() => ScanAmazon(U()));
            Add(() => ScanHoYoPlay(U()));
            Add(ScanItch);
            return games;
        }

        // ---------------- Ubisoft Connect ----------------

        public const string UbisoftInstalls = @"SOFTWARE\Ubisoft\Launcher\Installs";

        static IEnumerable<Game> ScanUbisoft(List<UninstallEntry> un)
        {
            using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var k = b.OpenSubKey(UbisoftInstalls))
            {
                if (k == null) yield break;
                foreach (var id in k.GetSubKeyNames())
                {
                    string dir;
                    using (var g = k.OpenSubKey(id)) dir = g?.GetValue("InstallDir") as string;
                    if (!Usable(dir)) continue;
                    var name = un.FirstOrDefault(e => e.Key == "Uplay Install " + id)?.Name;
                    if (string.IsNullOrEmpty(name)) name = Path.GetFileName(PathUtil.Clean(dir).TrimEnd('\\'));
                    // Ubisoft Connect si aggiorna da solo: niente collegamento
                    yield return new Game { Id = "ubisoft:" + id, Name = name, Launcher = Launcher.Ubisoft, InstallPath = PathUtil.Clean(dir), UbisoftId = id };
                }
            }
        }

        // ---------------- EA app ----------------

        static IEnumerable<Game> ScanEa(List<UninstallEntry> un)
        {
            var skip = new[] { "EA app", "EA Desktop", "Origin" };
            foreach (var e in un)
            {
                if (e.Publisher.IndexOf("Electronic Arts", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (e.Key.StartsWith("Steam App", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(e.Name)) continue;
                if (skip.Any(s => e.Name.Equals(s, StringComparison.OrdinalIgnoreCase)) || !Usable(e.Location)) continue;
                yield return Junction("ea:" + e.Key, e.Name, Launcher.Ea, e.Location);
            }
            // giochi registrati alla vecchia maniera (Origin)
            using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var k = b.OpenSubKey(@"SOFTWARE\EA Games"))
            {
                if (k == null) yield break;
                foreach (var n in k.GetSubKeyNames())
                {
                    string dir;
                    using (var g = k.OpenSubKey(n)) dir = g?.GetValue("Install Dir") as string;
                    if (Usable(dir)) yield return Junction("ea:" + n, n, Launcher.Ea, dir);
                }
            }
        }

        // ---------------- Battle.net ----------------

        static IEnumerable<Game> ScanBattleNet(List<UninstallEntry> un) =>
            un.Where(e => e.Publisher.IndexOf("Blizzard", StringComparison.OrdinalIgnoreCase) >= 0
                          && !e.Key.Equals("Battle.net", StringComparison.OrdinalIgnoreCase)
                          && !e.Key.StartsWith("Steam App", StringComparison.OrdinalIgnoreCase)
                          && !string.IsNullOrEmpty(e.Name) && Usable(e.Location))
              .Select(e => Junction("bnet:" + e.Key, e.Name, Launcher.BattleNet, e.Location));

        // ---------------- Rockstar Games ----------------

        static bool RockstarTool(string s) =>
            s.IndexOf("Launcher", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("Social Club", StringComparison.OrdinalIgnoreCase) >= 0
            || s.IndexOf("SDK", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("Language Switcher", StringComparison.OrdinalIgnoreCase) >= 0;

        static IEnumerable<Game> ScanRockstar(List<UninstallEntry> un)
        {
            var list = new List<Game>();
            foreach (var e in un)
            {
                if (e.Publisher.IndexOf("Rockstar", StringComparison.OrdinalIgnoreCase) < 0 || string.IsNullOrEmpty(e.Name)) continue;
                if (e.Key.StartsWith("Steam App", StringComparison.OrdinalIgnoreCase) || RockstarTool(e.Name) || !Usable(e.Location)) continue;
                list.Add(Junction("rockstar:" + e.Key, e.Name, Launcher.Rockstar, e.Location));
            }
            using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var k = b.OpenSubKey(@"SOFTWARE\Rockstar Games"))
            {
                if (k != null)
                    foreach (var n in k.GetSubKeyNames())
                    {
                        if (RockstarTool(n)) continue;
                        // InstallFolderEpic / InstallFolderSteam: giochi Rockstar comprati su Epic o Steam (se quel launcher li elenca, vince lui)
                        string dir;
                        using (var g = k.OpenSubKey(n))
                            dir = new[] { "InstallFolder", "InstallFolderEpic", "InstallFolderSteam" }.Select(v => g?.GetValue(v) as string).FirstOrDefault(Usable);
                        if (dir != null) list.Add(Junction("rockstar:" + n, n, Launcher.Rockstar, dir));
                    }
            }
            return list;
        }

        // ---------------- Riot Games ----------------

        static IEnumerable<Game> ScanRiot(List<UninstallEntry> un) =>
            un.Where(e => e.Key.StartsWith("Riot Game ", StringComparison.OrdinalIgnoreCase)
                          && e.Key.IndexOf("Riot_Client", StringComparison.OrdinalIgnoreCase) < 0
                          && !string.IsNullOrEmpty(e.Name) && Usable(e.Location))
              .Select(e => Junction("riot:" + e.Key.Substring(10), e.Name, Launcher.Riot, e.Location));

        // ---------------- Amazon Games ----------------

        static IEnumerable<Game> ScanAmazon(List<UninstallEntry> un) =>
            un.Where(e => e.UninstallString.IndexOf("Amazon Game Remover", StringComparison.OrdinalIgnoreCase) >= 0
                          && !string.IsNullOrEmpty(e.Name) && Usable(e.Location))
              .Select(e => Junction("amazon:" + e.Key, e.Name, Launcher.Amazon, e.Location));

        // ---------------- HoYoPlay ----------------

        static IEnumerable<Game> ScanHoYoPlay(List<UninstallEntry> un)
        {
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["hk4e"] = "Genshin Impact", ["hkrpg"] = "Honkai: Star Rail", ["nap"] = "Zenless Zone Zero", ["bh3"] = "Honkai Impact 3rd",
            };
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Cognosphere\HYP\1_0"))
            {
                if (k == null) yield break;
                foreach (var biz in k.GetSubKeyNames())
                {
                    string dir;
                    using (var g = k.OpenSubKey(biz)) dir = g?.GetValue("GameInstallPath") as string;
                    if (!Usable(dir)) continue;
                    var name = un.FirstOrDefault(e => e.Key.StartsWith(biz + "_", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(e.Name))?.Name;
                    if (name == null) known.TryGetValue(biz.Split('_')[0], out name);
                    yield return Junction("hoyo:" + biz, name ?? biz, Launcher.HoYoPlay, dir);
                }
            }
        }

        // ---------------- itch.io ----------------

        static IEnumerable<Game> ScanItch()
        {
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "itch", "apps");
            if (!Directory.Exists(apps)) yield break;
            foreach (var d in Directory.GetDirectories(apps))
                yield return Junction("itch:" + Path.GetFileName(d), Path.GetFileName(d), Launcher.Itch, d);
        }
    }
}
