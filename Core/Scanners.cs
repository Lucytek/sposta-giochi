using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace SpostaGiochi.Core
{
    /// <summary>Percorsi sostituibili, usati solo dai test su cartelle di prova.</summary>
    public static class ScanPaths
    {
        public static string SteamRootOverride;
        public static string EpicDataOverride;
        public static bool SkipGog;
        public static bool SkipXbox;
        /// <summary>Test: non leggere gli altri launcher (EA, Ubisoft, Battle.net, ...).</summary>
        public static bool SkipOthers;
        /// <summary>Test: cartelle sullo stesso disco che fanno finta di essere dischi diversi.</summary>
        public static bool AllowSameDrive;
        /// <summary>Test: dove mettere le copie di sicurezza invece della radice del disco.</summary>
        public static string BackupRootOverride;
        /// <summary>Prove dell'interfaccia: una cartella mostrata come disco di arrivo in più.</summary>
        public static string TestDriveRoot;
    }

    public static partial class GameScanner
    {
        public static List<Game> ScanAll(AppState st, List<DriveModel> drives)
        {
            var list = new List<Game>();
            void Add(Func<IEnumerable<Game>> f) { try { list.AddRange(f()); } catch { /* un launcher illeggibile non blocca gli altri */ } }
            Add(ScanSteam);
            Add(ScanEpic);
            Add(ScanEpicV2);
            if (!ScanPaths.SkipGog) Add(ScanGog);
            if (!ScanPaths.SkipOthers) Add(ScanOthers);
            if (!ScanPaths.SkipXbox) Add(() => ScanXbox(drives));
            Add(() => ScanManual(st));
            // lo stesso percorso trovato due volte: tengo il primo (i launcher vengono prima dei giochi aggiunti a mano)
            var result = list.GroupBy(g => PathUtil.Clean(g.InstallPath), StringComparer.OrdinalIgnoreCase)
                             .Select(x => x.First()).ToList();
            // un gioco dentro la cartella di un altro (per esempio un launcher che registra anche la sua cartella): tengo il più interno
            result = result.Where(g => !result.Any(o => o != g && PathUtil.IsUnder(o.InstallPath, g.InstallPath) && o.Launcher == g.Launcher)).ToList();
            // ultima volta giocato: Steam lo sa; per gli altri vale quando il programma li ha visti aperti
            foreach (var g in result)
            {
                var seen = st.LastSeen.FirstOrDefault(x => x.GameId == g.Id)?.Date;
                if (seen != null && (g.LastPlayed == null || seen > g.LastPlayed)) g.LastPlayed = seen;
            }
            return result;
        }

        // ---------------- Steam ----------------

        public static string SteamRoot()
        {
            if (ScanPaths.SteamRootOverride != null) return ScanPaths.SteamRootOverride;
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
            {
                var p = k?.GetValue("SteamPath") as string;
                if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return PathUtil.Clean(p);
            }
            using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var k = b.OpenSubKey(@"SOFTWARE\Valve\Steam"))
            {
                var p = k?.GetValue("InstallPath") as string;
                if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return PathUtil.Clean(p);
            }
            return null;
        }

        public static string LibraryFoldersFile()
        {
            var r = SteamRoot();
            return r == null ? null : Path.Combine(r, "steamapps", "libraryfolders.vdf");
        }

        public static List<string> SteamLibraries()
        {
            var result = new List<string>();
            var root = SteamRoot();
            if (root == null) return result;
            result.Add(PathUtil.Clean(root).TrimEnd('\\'));
            var lf = LibraryFoldersFile();
            if (File.Exists(lf))
            {
                var libs = Vdf.Parse(File.ReadAllText(lf)).Get("libraryfolders");
                if (libs?.Children != null)
                    foreach (var c in libs.Children)
                    {
                        var p = c.IsObject ? c.Str("path") : (int.TryParse(c.Key, out _) ? c.Value : null);
                        if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) result.Add(PathUtil.Clean(p).TrimEnd('\\'));
                    }
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static IEnumerable<Game> ScanSteam()
        {
            var games = new List<Game>();
            var stamps = new Dictionary<Game, DateTime>();
            foreach (var lib in SteamLibraries())
            {
                var apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var st = Vdf.Parse(File.ReadAllText(acf)).Get("AppState");
                        if (st == null) continue;
                        var id = st.Str("appid");
                        var dir = st.Str("installdir");
                        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(dir) || id == "228980") continue;
                        var path = Path.Combine(apps, "common", dir);
                        if (!Directory.Exists(path)) continue;
                        long.TryParse(st.Str("SizeOnDisk"), out var size);
                        DateTime? last = null;
                        if (long.TryParse(st.Str("LastPlayed"), out var lp) && lp > 0)
                            last = DateTimeOffset.FromUnixTimeSeconds(lp).LocalDateTime;
                        var stamp = File.GetLastWriteTimeUtc(acf);
                        var dup = games.FirstOrDefault(x => x.SteamAppId == id);
                        if (dup != null)
                        {
                            // lo stesso gioco in due librerie (un file rimasto da una vecchia installazione): tengo il più recente
                            if (stamps[dup] >= stamp) continue;
                            games.Remove(dup);
                        }
                        var game = new Game
                        {
                            Id = "steam:" + id, Name = st.Str("name") ?? dir, Launcher = Launcher.Steam,
                            InstallPath = PathUtil.Clean(path), SizeBytes = size > 0 ? size : -1, LastPlayed = last,
                            SteamAppId = id, SteamLibrary = lib, SteamInstallDir = dir,
                        };
                        stamps[game] = stamp;
                        games.Add(game);
                    }
                    catch { }
                }
            }
            return games;
        }

        /// <summary>
        /// Minuti totali di gioco che Steam ha registrato per un gioco (somma degli account su questo PC).
        /// Steam li aumenta solo se il gioco è rimasto aperto: serve a capire se un avvio è andato bene.
        /// </summary>
        public static long? SteamPlaytime(string appId)
        {
            try
            {
                var root = SteamRoot();
                if (root == null || string.IsNullOrEmpty(appId)) return null;
                var users = Path.Combine(root, "userdata");
                if (!Directory.Exists(users)) return null;
                long? total = null;
                foreach (var u in Directory.GetDirectories(users))
                {
                    var cfg = Path.Combine(u, "config", "localconfig.vdf");
                    if (!File.Exists(cfg)) continue;
                    var apps = Vdf.Parse(File.ReadAllText(cfg)).Get("UserLocalConfigStore")?.Get("Software")?.Get("Valve")?.Get("Steam")?.Get("apps");
                    var app = apps?.Get(appId);
                    if (app == null) continue;
                    if (long.TryParse(app.Str("Playtime"), out var m)) total = (total ?? 0) + m;
                    else total = total ?? 0;
                }
                return total;
            }
            catch { return null; }
        }

        // ---------------- Epic Games ----------------

        static string EpicData => ScanPaths.EpicDataOverride
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic");

        public static string EpicManifestsDir => Path.Combine(EpicData, "EpicGamesLauncher", "Data", "Manifests");
        public static string EpicLauncherInstalled => Path.Combine(EpicData, "UnrealEngineLauncher", "LauncherInstalled.dat");

        static IEnumerable<Game> ScanEpic()
        {
            var games = new List<Game>();
            if (!Directory.Exists(EpicManifestsDir)) return games;
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            foreach (var item in Directory.GetFiles(EpicManifestsDir, "*.item"))
            {
                try
                {
                    if (!(js.DeserializeObject(File.ReadAllText(item)) is Dictionary<string, object> d)) continue;
                    if (d.TryGetValue("bIsIncompleteInstall", out var inc) && inc is bool b && b) continue;
                    var path = d.TryGetValue("InstallLocation", out var p) ? p as string : null;
                    if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
                    long size = -1;
                    if (d.TryGetValue("InstallSize", out var s) && s != null) size = Convert.ToInt64(s);
                    var app = d.TryGetValue("AppName", out var a) ? a as string : Path.GetFileNameWithoutExtension(item);
                    // i DLC hanno un loro file ma la stessa cartella del gioco: in elenco va il gioco, non il DLC
                    var main = d.TryGetValue("MainGameAppName", out var mg) ? mg as string : null;
                    var isDlc = !string.IsNullOrEmpty(main) && !string.Equals(main, app, StringComparison.OrdinalIgnoreCase);
                    games.Add(new Game
                    {
                        Id = "epic:" + app,
                        Name = d.TryGetValue("DisplayName", out var n) ? (n as string ?? app) : app,
                        Launcher = Launcher.Epic, InstallPath = PathUtil.Clean(path),
                        SizeBytes = size > 0 ? size : -1, EpicManifestPath = item, EpicAppName = app, EpicIsDlc = isDlc,
                    });
                }
                catch { }
            }
            // prima i giochi, poi i DLC: a parità di cartella resta il gioco
            return games.OrderBy(g => g.EpicIsDlc).ToList();
        }

        /// <summary>Cartella del nuovo launcher Epic (da fine 2026): %LOCALAPPDATA%\com.epicgames.eglv2.</summary>
        public static string EpicV2Dir => ScanPaths.EpicDataOverride != null
            ? Path.Combine(ScanPaths.EpicDataOverride, "eglv2")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "com.epicgames.eglv2");

        /// <summary>
        /// Nuovo launcher Epic: installations.jsonl è un registro a righe (vale l'ultima riga di ogni installazione).
        /// Non ha un file per gioco da correggere, quindi questi giochi si spostano lasciando un collegamento.
        /// </summary>
        static IEnumerable<Game> ScanEpicV2()
        {
            var games = new List<Game>();
            var file = Path.Combine(EpicV2Dir, "installations.jsonl");
            if (!File.Exists(file)) return games;
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            string S(Dictionary<string, object> d, string k) => d.TryGetValue(k, out var v) ? v as string : null;

            var last = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
            string text;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs)) text = sr.ReadToEnd();
            foreach (var line in text.Split('\n'))
            {
                try
                {
                    if (!(js.DeserializeObject(line.Trim()) is Dictionary<string, object> d)) continue;
                    var id = S(d, "installationId");
                    if (id != null) last[id] = d;
                }
                catch { }
            }

            // nomi dei giochi dalla copia locale del catalogo, ultima volta giocato da last-played.json
            var titles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var cat = Path.Combine(EpicV2Dir, "cache", "prod", "catalog-cache.json");
                if (File.Exists(cat) && js.DeserializeObject(File.ReadAllText(cat)) is Dictionary<string, object> c
                    && c.TryGetValue("items", out var it) && it is Dictionary<string, object> items)
                    foreach (var kv in items)
                        if (kv.Value is Dictionary<string, object> e && e.TryGetValue("item", out var x) && x is Dictionary<string, object> item && S(item, "title") is string t)
                            titles[kv.Key] = t;
            }
            catch { }
            var played = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var lp = Path.Combine(EpicV2Dir, "last-played.json");
                if (File.Exists(lp) && js.DeserializeObject(File.ReadAllText(lp)) is Dictionary<string, object> accounts)
                    foreach (var acc in accounts.Values.OfType<Dictionary<string, object>>())
                        foreach (var kv in acc)
                            if (kv.Value is string s && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                            {
                                var local = dt.ToLocalTime();
                                if (!played.TryGetValue(kv.Key, out var old) || local > old) played[kv.Key] = local;
                            }
            }
            catch { }

            foreach (var d in last.Values)
            {
                // i contenuti aggiuntivi (per esempio Salva il mondo di Fortnite) stanno nella cartella del gioco principale
                if (!string.IsNullOrEmpty(S(d, "parentInstallationId"))) continue;
                if (d.TryGetValue("complete", out var c) && c is bool done && !done) continue;
                if ((d.TryGetValue("deleted", out var del) && del is bool b1 && b1) || (d.TryGetValue("uninstalled", out var un) && un is bool b2 && b2)) continue;
                var dir = S(d, "dir");
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || PathUtil.Clean(dir).TrimEnd('\\').Length <= 2) continue;
                var app = S(d, "artifactId") ?? S(d, "installationId");
                var itemId = S(d, "itemId");
                var name = itemId != null && titles.TryGetValue(itemId, out var t) ? t : Path.GetFileName(PathUtil.Clean(dir).TrimEnd('\\'));
                var g = new Game
                {
                    Id = "epic:" + app, Name = name, Launcher = Launcher.Epic, InstallPath = PathUtil.Clean(dir),
                    SizeBytes = -1, EpicAppName = app, UseJunction = true,
                };
                if (played.TryGetValue(S(d, "namespace") + ":" + itemId + ":" + app, out var when)) g.LastPlayed = when;
                games.Add(g);
            }
            return games;
        }

        // ---------------- GOG ----------------

        static IEnumerable<Game> ScanGog()
        {
            var games = new List<Game>();
            using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
            using (var k = b.OpenSubKey(@"SOFTWARE\GOG.com\Games"))
            {
                if (k == null) return games;
                var dlc = new HashSet<Game>();
                foreach (var id in k.GetSubKeyNames())
                {
                    using (var g = k.OpenSubKey(id))
                    {
                        var path = g?.GetValue("path") as string;
                        if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
                        var game = new Game
                        {
                            Id = "gog:" + id, Name = g.GetValue("gameName") as string ?? id, Launcher = Launcher.Gog,
                            InstallPath = PathUtil.Clean(path), GogId = id,
                        };
                        // i DLC hanno "dependsOn" e la stessa cartella del gioco
                        if (!string.IsNullOrEmpty(g.GetValue("dependsOn") as string)) dlc.Add(game);
                        games.Add(game);
                    }
                }
                // prima i giochi, poi i DLC: a parità di cartella resta il gioco
                return games.OrderBy(x => dlc.Contains(x)).ToList();
            }
        }

        // ---------------- Xbox / Game Pass ----------------

        static IEnumerable<Game> ScanXbox(List<DriveModel> drives)
        {
            var games = new List<Game>();
            foreach (var d in drives)
            {
                var root = Path.Combine(d.RootPath, "XboxGames");
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.GetDirectories(root))
                {
                    var name = Path.GetFileName(dir);
                    // cartelle di servizio dell'app Xbox, non giochi
                    if (name.StartsWith(".") || name.Equals("GameSave", StringComparison.OrdinalIgnoreCase)) continue;
                    games.Add(new Game { Id = "xbox:" + name, Name = name, Launcher = Launcher.Xbox, InstallPath = dir });
                }
            }
            return games;
        }

        // ---------------- Aggiunti a mano ----------------

        static IEnumerable<Game> ScanManual(AppState st)
        {
            foreach (var m in st.ManualGames)
            {
                if (!Directory.Exists(m.Path)) continue;
                yield return new Game
                {
                    Id = m.Id, Name = m.Name, Launcher = Launcher.Manuale,
                    InstallPath = PathUtil.Clean(m.Path), UseJunction = m.UseJunction,
                };
            }
        }

        /// <summary>Dimensione reale di una cartella (i collegamenti al suo interno non vengono seguiti).</summary>
        public static long FolderSize(string path)
        {
            long total = 0;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(PathUtil.L(path)));
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                try
                {
                    foreach (var e in d.EnumerateFileSystemInfos())
                    {
                        if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                        if (e is DirectoryInfo sub) stack.Push(sub);
                        else total += ((FileInfo)e).Length;
                    }
                }
                catch { }
            }
            return total;
        }
    }
}
