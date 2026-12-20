using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SpostaGiochi.Core
{
    public class CleanItem
    {
        public string Title;
        /// <summary>Percorso mostrato all'utente.</summary>
        public string Shown;
        /// <summary>Cartelle o file da cancellare davvero.</summary>
        public List<string> Targets = new List<string>();
        public long Bytes;
        public bool Selected;
        /// <summary>Lasciato per sicurezza: non si può spuntare.</summary>
        public bool Locked;
        public string Why;
        /// <summary>Cartella da aprire con "Apri cartella" (null = niente pulsante).</summary>
        public string OpenPath;
        /// <summary>Va nel Cestino invece di essere cancellato.</summary>
        public bool ToRecycleBin;
        /// <summary>Si cancella solo con Steam chiuso.</summary>
        public bool NeedsSteamClosed;
    }

    public class CleanCategory
    {
        public string Id, Title, Description;
        /// <summary>Cartelle di giochi disinstallati: "Controlla prima".</summary>
        public bool CheckFirst;
        public List<CleanItem> Items = new List<CleanItem>();
    }

    /// <summary>
    /// Cerca i file che i giochi lasciano in giro e che non servono più.
    /// Propone solo ciò che si ricrea da solo o che non serve più a nessun programma installato;
    /// non tocca mai programmi di installazione condivisi (per esempio Visual C++), salvataggi, file di Windows o cache dei driver.
    /// </summary>
    public static class Cleaner
    {
        public const int ShaderDays = 30;
        public const int ReportDays = 7;

        static bool SteamRunning()
        {
            var ps = Process.GetProcessesByName("steam");
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0 && ScanPaths.SteamRootOverride == null;
        }

        static long Size(string path)
        {
            try { return File.Exists(path) ? new FileInfo(path).Length : GameScanner.FolderSize(path); } catch { return 0; }
        }

        class Manifest { public string Id, Name, InstallDir, Library; }

        static List<Manifest> SteamManifests()
        {
            var list = new List<Manifest>();
            foreach (var lib in GameScanner.SteamLibraries())
            {
                var apps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(apps)) continue;
                foreach (var acf in Directory.GetFiles(apps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var s = Vdf.Parse(File.ReadAllText(acf)).Get("AppState");
                        if (s?.Str("appid") != null) list.Add(new Manifest { Id = s.Str("appid"), Name = s.Str("name"), InstallDir = s.Str("installdir"), Library = lib });
                    }
                    catch { }
                }
            }
            return list;
        }

        public static List<CleanCategory> Scan(List<Game> games, Action<string> step, DateTime now)
        {
            step?.Invoke("Controllo che Steam, Epic e GOG siano chiusi…");
            var steamOpen = SteamRunning();
            var manifests = SteamManifests();

            step?.Invoke("Cerco nelle librerie di Steam…");
            var downloads = InterruptedDownloads(manifests, steamOpen);
            step?.Invoke("Guardo le cache degli shader e quando hai aperto ogni gioco…");
            var shaders = ShaderCaches(games, manifests, now);
            var reports = ErrorReports(games, now);
            step?.Invoke("Confronto le cartelle con i giochi installati…");
            var leftovers = UninstalledFolders(games, manifests);

            return new List<CleanCategory> { downloads, shaders, reports, leftovers };
        }

        /// <summary>Aggiornamenti di Steam iniziati e mai finiti.</summary>
        static CleanCategory InterruptedDownloads(List<Manifest> manifests, bool steamOpen)
        {
            Manifest Man(string id) => manifests.FirstOrDefault(m => m.Id == id);
            var dl = new CleanCategory
            {
                Id = "dl", Title = "Download interrotti di Steam",
                Description = "Aggiornamenti iniziati e mai finiti. Li cancello solo con Steam chiuso: se servono, Steam li riscarica.",
            };
            foreach (var lib in GameScanner.SteamLibraries())
            {
                var dir = Path.Combine(lib, "steamapps", "downloading");
                if (!Directory.Exists(dir)) continue;
                foreach (var d in Directory.GetDirectories(dir))
                {
                    var id = Path.GetFileName(d);
                    var bytes = Size(d);
                    if (bytes <= 0) continue;
                    var m = Man(id);
                    var since = Directory.GetLastWriteTime(d).ToString("d MMMM", new System.Globalization.CultureInfo("it-IT"));
                    dl.Items.Add(new CleanItem
                    {
                        Title = m != null ? (m.Name ?? "Gioco " + id) + " – aggiornamento fermo dal " + since : "Gioco non più installato",
                        Shown = d, Targets = { d }, Bytes = bytes, Selected = !steamOpen, Locked = steamOpen, NeedsSteamClosed = true,
                        Why = steamOpen ? "Steam è aperto: chiudilo e cerca di nuovo" : null,
                    });
                }
            }
            return dl;
        }

        /// <summary>Cache degli shader dei giochi fermi o disinstallati.</summary>
        static CleanCategory ShaderCaches(List<Game> games, List<Manifest> manifests, DateTime now)
        {
            Manifest Man(string id) => manifests.FirstOrDefault(m => m.Id == id);
            Game SteamGame(string id) => games.FirstOrDefault(g => g.Launcher == Launcher.Steam && g.SteamAppId == id);
            var sh = new CleanCategory
            {
                Id = "sh", Title = "Cache degli shader",
                Description = "Solo dei giochi che non apri da più di " + ShaderDays + " giorni o che hai disinstallato: si ricreano da sole al prossimo avvio, che sarà un po' più lento. Non tocco le cache dei driver della scheda video.",
            };
            var shaderItems = new List<(CleanItem item, double days)>();
            foreach (var lib in GameScanner.SteamLibraries())
            {
                var dir = Path.Combine(lib, "steamapps", "shadercache");
                if (!Directory.Exists(dir)) continue;
                foreach (var d in Directory.GetDirectories(dir))
                {
                    var id = Path.GetFileName(d);
                    var bytes = Size(d);
                    if (bytes <= 0) continue;
                    // numeri oltre 2147483647: giochi esterni aggiunti a Steam, non so se ci sono ancora
                    if (!uint.TryParse(id, out var num) || num > int.MaxValue) continue;
                    var m = Man(id);
                    var g = SteamGame(id);
                    CleanItem it;
                    double days;
                    if (m == null)
                    {
                        it = new CleanItem { Title = "Gioco disinstallato (n. " + id + ")", Selected = true, Why = "il gioco non è più installato" };
                        days = double.MaxValue;
                    }
                    else if (g?.LastPlayed == null)
                    {
                        it = new CleanItem { Title = m.Name ?? "Gioco " + id, Selected = false, Why = "non so quando l'hai aperto l'ultima volta: spuntala tu se vuoi" };
                        days = double.MaxValue - 1;
                    }
                    else
                    {
                        days = (now - g.LastPlayed.Value).TotalDays;
                        var old = days >= ShaderDays;
                        it = new CleanItem
                        {
                            Title = m.Name ?? g.Name, Selected = old, Locked = !old,
                            Why = old ? "aperto l'ultima volta " + Advisor.Ago(g.LastPlayed.Value, now)
                                      : "aperto " + Advisor.Ago(g.LastPlayed.Value, now) + ": la lascio, servirebbe ricrearla subito",
                        };
                    }
                    it.Shown = d; it.Targets.Add(d); it.Bytes = bytes;
                    shaderItems.Add((it, days));
                }
            }
            sh.Items.AddRange(shaderItems.OrderByDescending(x => x.days).Select(x => x.item));
            return sh;
        }

        /// <summary>Rapporti di errore e file di log dei giochi.</summary>
        static CleanCategory ErrorReports(List<Game> games, DateTime now)
        {
            var lg = new CleanCategory
            {
                Id = "lg", Title = "Rapporti di errore dei giochi",
                Description = "File scritti quando un gioco si chiude male. Prendo solo quelli dei giochi, più vecchi di " + ReportDays + " giorni.",
            };
            var limit = now.AddDays(-ReportDays);
            var exeOwner = GameExes(games);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dumps = Path.Combine(local, "CrashDumps");
            if (Directory.Exists(dumps))
            {
                var byGame = new Dictionary<string, List<FileInfo>>();
                foreach (var f in new DirectoryInfo(dumps).GetFiles("*.dmp"))
                {
                    if (f.LastWriteTime > limit) continue;
                    var i = f.Name.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                    if (i <= 0) continue;
                    // solo rapporti di programmi che stanno nella cartella di un gioco
                    if (!exeOwner.TryGetValue(f.Name.Substring(0, i + 4), out var name)) continue;
                    if (!byGame.TryGetValue(name, out var l)) byGame[name] = l = new List<FileInfo>();
                    l.Add(f);
                }
                foreach (var kv in byGame.OrderByDescending(x => x.Value.Sum(f => f.Length)))
                    lg.Items.Add(new CleanItem
                    {
                        Title = kv.Key + " – " + (kv.Value.Count == 1 ? "1 rapporto" : kv.Value.Count + " rapporti"),
                        Shown = Path.Combine("%LOCALAPPDATA%", "CrashDumps", Path.GetFileNameWithoutExtension(kv.Value[0].Name).Split('.')[0] + ".exe.*.dmp"),
                        Targets = kv.Value.Select(f => f.FullName).ToList(), Bytes = kv.Value.Sum(f => f.Length), Selected = true,
                    });
            }
            // log dei giochi (Unreal Engine): %LOCALAPPDATA%\<gioco>\Saved\Logs\*.log
            var logs = new List<FileInfo>(); var logGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var d in Directory.GetDirectories(local))
                {
                    var ld = Path.Combine(d, "Saved", "Logs");
                    if (!Directory.Exists(ld)) continue;
                    foreach (var f in new DirectoryInfo(ld).GetFiles("*.log"))
                        if (f.LastWriteTime <= limit) { logs.Add(f); logGames.Add(d); }
                }
            }
            catch { }
            if (logs.Count > 0)
                lg.Items.Add(new CleanItem
                {
                    Title = "File di log di " + (logGames.Count == 1 ? "1 gioco" : logGames.Count + " giochi") + " (solo .log)",
                    Shown = @"%LOCALAPPDATA%\…\Saved\Logs\*.log", Targets = logs.Select(f => f.FullName).ToList(), Bytes = logs.Sum(f => f.Length), Selected = true,
                });
            return lg;
        }

        /// <summary>Cartelle rimaste di giochi che non risultano installati.</summary>
        static CleanCategory UninstalledFolders(List<Game> games, List<Manifest> manifests)
        {
            var or = new CleanCategory
            {
                Id = "or", Title = "Cartelle di giochi disinstallati", CheckFirst = true,
                Description = "Il gioco non risulta installato in nessun launcher, ma la cartella è rimasta. Vanno nel Cestino, così puoi recuperarle.",
            };
            var candidates = new List<string>();
            foreach (var lib in manifests.Select(m => m.Library).Concat(GameScanner.SteamLibraries()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var common = Path.Combine(lib, "steamapps", "common");
                if (!Directory.Exists(common)) continue;
                var used = new HashSet<string>(manifests.Where(m => PathUtil.Same(m.Library, lib) && m.InstallDir != null).Select(m => m.InstallDir), StringComparer.OrdinalIgnoreCase);
                candidates.AddRange(Directory.GetDirectories(common).Where(d => !used.Contains(Path.GetFileName(d))));
            }
            if (games.Any(g => g.Launcher == Launcher.Epic))
            {
                var epicPaths = games.Where(g => g.Launcher == Launcher.Epic).Select(g => g.InstallPath).ToList();
                var keep = new[] { "Launcher", "DirectXRedist", "Epic Online Services" };
                foreach (var parent in epicPaths.Select(Path.GetDirectoryName).Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Directory.Exists(parent) || Path.GetFileName(parent).IndexOf("Epic Games", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    candidates.AddRange(Directory.GetDirectories(parent).Where(d =>
                        !keep.Any(k => k.Equals(Path.GetFileName(d), StringComparison.OrdinalIgnoreCase)) && !epicPaths.Any(e => PathUtil.Same(e, d))));
                }
            }
            foreach (var d in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // mai una cartella che contiene un gioco installato o che sta dentro un gioco
                if (games.Any(g => PathUtil.IsUnder(g.InstallPath, d) || PathUtil.IsUnder(d, g.InstallPath))) continue;
                if (SystemUtil.IsReparsePoint(d)) continue;   // collegamento lasciato da uno spostamento
                if (SteamOwn.Contains(Path.GetFileName(d))) continue;   // cartelle di Steam stesso
                var bytes = Size(d);
                if (bytes <= 0) continue;
                if (bytes < (1L << 20)) continue;   // sotto 1 MB non vale la pena chiederlo
                var why = Precious(d);
                or.Items.Add(new CleanItem
                {
                    Title = Path.GetFileName(d), Shown = d, Targets = { d }, Bytes = bytes, Selected = false, ToRecycleBin = true, OpenPath = d,
                    Locked = why != null, Why = why ?? "nessun salvataggio o mod trovato",
                });
            }
            or.Items = or.Items.OrderByDescending(i => i.Bytes).ToList();
            return or;
        }

        static readonly HashSet<string> SteamOwn = new HashSet<string>(new[] { "Steam Controller Configs", "Steamworks Shared", "Steam.dll", "SteamLinuxRuntime", "Proton" }, StringComparer.OrdinalIgnoreCase);

        /// <summary>Motivo per lasciare stare una cartella (mod o salvataggi dentro), null se non c'è.</summary>
        static string Precious(string dir)
        {
            try
            {
                var stack = new Stack<(string p, int depth)>();
                stack.Push((dir, 0));
                while (stack.Count > 0)
                {
                    var (p, depth) = stack.Pop();
                    foreach (var sub in Directory.GetDirectories(p))
                    {
                        var n = Path.GetFileName(sub);
                        if (n.Equals("Mods", StringComparison.OrdinalIgnoreCase) || n.Equals("Mod", StringComparison.OrdinalIgnoreCase))
                            return "contiene una cartella Mods: la lascio, controllala tu";
                        if (new[] { "Saves", "Save", "SaveGames", "SaveGame", "Saved Games", "savegames" }.Any(s => s.Equals(n, StringComparison.OrdinalIgnoreCase)))
                            return "contiene dei salvataggi: la lascio, controllala tu";
                        if (depth < 3) stack.Push((sub, depth + 1));
                    }
                }
            }
            catch { return "non riesco a leggerla tutta: la lascio, controllala tu"; }
            return null;
        }

        /// <summary>Nome del gioco per ogni .exe che sta nella sua cartella (cerco fino a 4 livelli).</summary>
        static Dictionary<string, string> GameExes(List<Game> games)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in games.Where(x => x.Launcher != Launcher.Xbox))
            {
                try
                {
                    var stack = new Stack<(string p, int depth)>();
                    stack.Push((g.InstallPath, 0));
                    while (stack.Count > 0)
                    {
                        var (p, depth) = stack.Pop();
                        foreach (var f in Directory.GetFiles(p, "*.exe")) { var n = Path.GetFileName(f); if (!map.ContainsKey(n)) map[n] = g.Name; }
                        if (depth < 4) foreach (var s in Directory.GetDirectories(p)) stack.Push((s, depth + 1));
                    }
                }
                catch { }
            }
            // programmi di installazione condivisi: non sono "del gioco"
            foreach (var shared in map.Keys.Where(k => k.StartsWith("vc_redist", StringComparison.OrdinalIgnoreCase) || k.StartsWith("dxsetup", StringComparison.OrdinalIgnoreCase)
                                                      || k.StartsWith("UnityCrashHandler", StringComparison.OrdinalIgnoreCase) || k.StartsWith("CrashReport", StringComparison.OrdinalIgnoreCase)).ToList())
                map.Remove(shared);
            return map;
        }

        /// <summary>Cancella gli elementi scelti. onItem(elemento, byte liberati finora) dopo ognuno. Restituisce gli errori.</summary>
        public static List<string> Clean(IEnumerable<CleanItem> items, Action<CleanItem, string> onFile)
        {
            var errors = new List<string>();
            foreach (var it in items.Where(i => i.Selected && !i.Locked))
            {
                if (it.NeedsSteamClosed && SteamRunning()) { errors.Add(it.Title + ": Steam è aperto, chiudilo e riprova"); continue; }
                foreach (var t in it.Targets)
                {
                    try
                    {
                        onFile?.Invoke(it, t);
                        if (File.Exists(t))
                        {
                            File.SetAttributes(t, FileAttributes.Normal);
                            File.Delete(t);
                        }
                        else if (Directory.Exists(t))
                        {
                            if (it.ToRecycleBin)
                                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(t, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                            else SystemUtil.DeleteFolder(t);
                        }
                    }
                    catch (Exception ex) { errors.Add(it.Title + ": " + ex.Message); }
                }
            }
            return errors;
        }
    }
}
