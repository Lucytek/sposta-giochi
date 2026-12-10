using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace SpostaGiochi.Core
{
    /// <summary>Controlli prima dello spostamento: dice se un gioco si può spostare e perché no.</summary>
    public static class Checks
    {
        /// <summary>Motivo per cui il gioco non si può spostare affatto (null = si può).</summary>
        public static string Blocked(Game g, Settings s)
        {
            if (g.Launcher == Launcher.Xbox)
                return "I giochi Xbox / Game Pass stanno in una cartella protetta di Windows. Si spostano solo dall'app Xbox (Gestisci → File → Sposta).";
            if (g.UseJunction && !s.AllowJunction)
                return "Questo gioco si sposta solo lasciando un collegamento nel percorso originale, e nelle impostazioni i collegamenti sono disattivati.";
            return null;
        }

        /// <summary>Avvisi che non bloccano (per esempio il collegamento lasciato al posto della cartella).</summary>
        public static string Warning(Game g)
        {
            if (g.UseJunction && g.Launcher != Launcher.Manuale)
                return g.LauncherName + " non permette di cambiare la cartella di un gioco dall'esterno: lo sposto e lascio un collegamento nel vecchio percorso. Non cancellare quel collegamento.";
            if (g.UseJunction)
                return "Il gioco funziona solo nel percorso originale: lo sposto e lascio lì un collegamento. Non cancellare quel collegamento.";
            return null;
        }

        /// <summary>Motivo per cui non si può spostare su quel disco (null = si può).</summary>
        public static string ForDrive(Game g, DriveModel d)
        {
            if (!ScanPaths.AllowSameDrive && string.Equals(g.Drive, d.Letter, StringComparison.OrdinalIgnoreCase)) return "È già su questo disco.";
            if (g.SizeBytes < 0) return "Sto ancora calcolando la dimensione del gioco.";
            if (d.Free - g.SizeBytes < d.Reserve)
                return "Spazio insufficiente: dopo lo spostamento resterebbero meno di " + PathUtil.Size(d.Reserve) + " liberi.";
            if (g.UseJunction)
            {
                // il collegamento viene creato al posto della cartella originale, cioè sul disco di partenza
                var srcFs = SystemUtil.FormatOf(g.InstallPath);
                if (srcFs != null && !SystemUtil.SupportsJunction(srcFs))
                    return "Il collegamento si può creare solo su dischi NTFS, e il disco " + g.Drive + ": è " + srcFs + ".";
                if (d.Format != null && !SystemUtil.SupportsJunction(d.Format))
                    return "Il collegamento funziona solo verso dischi NTFS (questo è " + d.Format + ").";
            }
            return null;
        }

        public static double EstimateSeconds(long bytes, DriveModel from, DriveModel to)
        {
            var mbs = Math.Min(from?.SpeedMBs ?? 300, to.SpeedMBs);
            return bytes / 1e6 / mbs;
        }
    }

    /// <summary>Sposta un gioco: copia, verifica, aggiorna il launcher, poi toglie (o tiene come copia) l'originale.</summary>
    public class Mover
    {
        readonly AppState st;
        readonly Settings s;
        bool originalTouched;
        string pendingBackup;
        public Mover(AppState state) { st = state; s = state.Settings; }

        /// <summary>Cartella in cui finirà il gioco sul disco scelto.</summary>
        public static string TargetFor(Game g, DriveModel d)
        {
            var folder = Path.GetFileName(g.InstallPath.TrimEnd('\\'));
            switch (g.Launcher)
            {
                case Launcher.Steam:
                    var lib = GameScanner.SteamLibraries()
                        .FirstOrDefault(l => PathUtil.IsUnder(l, d.RootPath))
                        ?? Path.Combine(d.RootPath, "SteamLibrary");
                    return Path.Combine(lib, "steamapps", "common", g.SteamInstallDir);
                case Launcher.Epic: return Path.Combine(d.RootPath, "Epic Games", folder);
                case Launcher.Gog: return Path.Combine(d.RootPath, "GOG Games", folder);
                default:
                    // cartelle con nomi generici (per esempio VALORANT\live): uso il nome del gioco
                    var generic = new[] { "live", "game", "games", "bin", "install", "client", "data" };
                    if (generic.Any(x => x.Equals(folder, StringComparison.OrdinalIgnoreCase))) folder = MakeSafe(g.Name);
                    return Path.Combine(d.RootPath, "Giochi", folder);
            }
        }

        public MoveOutcome Move(Game g, DriveModel dest, IProgress<MoveProgress> progress, CancellationToken ct)
        {
            var entry = new HistoryEntry
            {
                Id = Guid.NewGuid().ToString("N"), Date = DateTime.Now, GameId = g.Id, GameName = g.Name,
                Launcher = g.LauncherName, FromPath = g.InstallPath, SizeBytes = g.SizeBytes, Junction = g.UseJunction,
            };
            var undoDir = Path.Combine(Store.DataDir, "annulla", entry.Id);
            var log = new UndoLog(undoDir, entry.Steps);
            string target = null;
            bool copyStarted = false, launcherChanged = false;
            var outcome = new MoveOutcome { Entry = entry };
            originalTouched = false; pendingBackup = null;
            void Stage(string t) => progress?.Report(new MoveProgress { Stage = t });

            try
            {
                using (new SystemUtil.KeepAwake())
                {
                    // 1. Controlli
                    Stage("Controllo");
                    var why = Checks.Blocked(g, s) ?? Checks.ForDrive(g, dest);
                    if (why != null) throw new MoveException(why);
                    if (SystemUtil.AnyRunningUnder(SystemUtil.RunningExePaths(), g.InstallPath))
                        throw new MoveException("Il gioco è aperto. Chiudilo e riprova.");
                    target = TargetFor(g, dest);
                    entry.ToPath = target;
                    if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
                        throw new MoveException("Sul disco " + dest.Letter + " esiste già una cartella piena con questo nome: " + target);
                    if (PathUtil.IsUnder(target, g.InstallPath) || PathUtil.IsUnder(g.InstallPath, target))
                        throw new MoveException("La cartella di arrivo è dentro quella del gioco (o il contrario).");
                    CloseLauncher(g);

                    if (s.RestorePoint)
                    {
                        Stage("Punto di ripristino");
                        try { SystemUtil.CreateRestorePoint("Sposta giochi: " + g.Name); }
                        catch (Exception ex) { outcome.Note = "Punto di ripristino non creato: " + ex.Message; }
                    }

                    // 2. Copia
                    Stage("Copia dei file");
                    var files = ListFiles(g.InstallPath);
                    long total = files.Sum(f => f.Length);
                    copyStarted = true;
                    var workers = PlanFor(g, dest);
                    var hashes = CopyAll(g.InstallPath, target, files, total, progress, ct, workers);
                    outcome.Files = files.Count;

                    // i dati devono essere davvero sul disco (non solo nella memoria di Windows)
                    // prima di toccare l'originale: se si stacca il disco o va via la corrente, la copia è intera
                    SystemUtil.FlushToDisk(target, files.Where(f => !f.Rel.EndsWith("\\")).Select(f => Path.Combine(target, f.Rel)));
                    ct.ThrowIfCancellationRequested();

                    // 3. Verifica
                    if (s.Verify)
                    {
                        Stage("Verifica dei file");
                        Verify(g.InstallPath, target, files, hashes, total, progress, ct, workers);
                    }
                    ct.ThrowIfCancellationRequested();

                    // 4. Aggiornamento del launcher e dei collegamenti
                    Stage(UpdateStageName(g));
                    launcherChanged = true;
                    UpdateLauncher(g, target, log);
                    if (!g.UseJunction)
                    {
                        RegistryFix.FixUninstallEntries(g.InstallPath, target, log);
                        Shortcuts.Fix(g.InstallPath, target, log);
                    }

                    // 5. Originale: copia di sicurezza o cancellazione
                    Stage(s.KeepBackup ? "Copia di sicurezza" : "Rimozione dell'originale");
                    var backup = FinishOriginal(g, target, entry);
                    outcome.Backup = backup;

                    entry.Result = "Spostato su " + dest.Letter;
                    outcome.Ok = true;
                }
            }
            catch (Exception ex)
            {
                outcome.Cancelled = ex is OperationCanceledException;
                outcome.Error = outcome.Cancelled ? "Spostamento annullato." : Friendly(ex);
                // rimetto tutto com'era: il gioco originale non è stato toccato
                var problems = new List<string>();
                bool keepTarget = false;
                if (originalTouched)
                {
                    // l'originale era già stato messo da parte: lo rimetto al suo posto prima di toccare la copia
                    try
                    {
                        if (SystemUtil.IsReparsePoint(g.InstallPath)) SystemUtil.RemoveJunction(g.InstallPath);
                        if (pendingBackup != null && Directory.Exists(pendingBackup) && !Directory.Exists(g.InstallPath))
                            Directory.Move(PathUtil.L(pendingBackup), PathUtil.L(g.InstallPath));
                        else keepTarget = true; // originale cancellato (anche solo in parte): la copia nuova è l'unica completa
                    }
                    catch (Exception rx)
                    {
                        keepTarget = true;
                        problems.Add("L'originale è rimasto in " + (pendingBackup ?? g.InstallPath) + " (" + rx.Message + ")");
                    }
                    if (keepTarget)
                        problems.Add("Il gioco completo è in " + target + ": non l'ho cancellato");
                }
                if (launcherChanged && !keepTarget) problems.AddRange(UndoLog.Apply(entry.Steps));
                if (!keepTarget && copyStarted && target != null && Directory.Exists(target) && !PathUtil.Same(target, g.InstallPath))
                {
                    try { SystemUtil.DeleteFolder(target); }
                    catch (Exception dx) { problems.Add("Copia parziale rimasta in " + target + ": " + dx.Message); }
                }
                if (problems.Count > 0) outcome.Error += " Attenzione: " + string.Join("; ", problems);
                entry.IsError = true;
                entry.Error = outcome.Error;
                entry.Result = keepTarget ? "Spostato con problemi" : outcome.Cancelled ? "Annullato" : "Non riuscito";
                if (!keepTarget)
                {
                    entry.Steps.Clear();
                    try { if (Directory.Exists(undoDir)) Directory.Delete(undoDir, true); } catch { }
                }
            }
            st.History.Insert(0, entry);
            if (outcome.Backup != null) st.Backups.Add(outcome.Backup);
            try { Store.Save(st); }
            catch (Exception sx)
            {
                // lo spostamento è comunque fatto: avviso soltanto, senza bloccare il programma
                outcome.Note = (outcome.Note == null ? "" : outcome.Note + " ") + "Non sono riuscito a salvare la cronologia (" + sx.Message + "): riprovo al prossimo salvataggio.";
            }
            return outcome;
        }

        public static string UpdateStageName(Game g)
        {
            switch (g.Launcher)
            {
                case Launcher.Steam: return "Aggiornamento di Steam";
                case Launcher.Epic: return g.UseJunction ? "Creazione del collegamento" : "Aggiornamento di Epic Games";
                case Launcher.Gog: return "Aggiornamento di GOG";
                case Launcher.Ubisoft: return "Aggiornamento di Ubisoft Connect";
                default: return g.UseJunction ? "Creazione del collegamento" : "Aggiornamento di registro e collegamenti";
            }
        }

        static string Friendly(Exception ex)
        {
            if (ex is MoveException) return ex.Message;
            if (ex is UnauthorizedAccessException) return "Windows non mi permette di accedere a un file (" + ex.Message + "). Forse un antivirus lo sta bloccando.";
            if (ex is IOException io && (io.HResult & 0xFFFF) == 112) return "Il disco di arrivo si è riempito.";
            if (ex is IOException) return "Errore di lettura o scrittura: " + ex.Message;
            return ex.Message;
        }

        // ---------------- Launcher ----------------

        void CloseLauncher(Game g)
        {
            var info = LauncherProcess(g.Launcher);
            if (info == null) return;
            var names = info.Value.names; var label = info.Value.label; var pathPart = info.Value.pathPart;
            if (ScanPaths.SteamRootOverride != null || ScanPaths.EpicDataOverride != null) return; // test
            // alcuni nomi sono generici (Rockstar usa "Launcher.exe"): in quel caso controllo anche la cartella del programma
            List<Process> Find()
            {
                var ps = names.SelectMany(Process.GetProcessesByName).ToList();
                if (pathPart == null) return ps;
                var mine = new List<Process>();
                foreach (var p in ps)
                {
                    var exe = SystemUtil.ImagePath(p.Id);
                    if (exe != null && exe.IndexOf(pathPart, StringComparison.OrdinalIgnoreCase) >= 0) mine.Add(p); else p.Dispose();
                }
                return mine;
            }
            // i processi vanno sempre rilasciati, anche quando li controllo di continuo
            bool AnyRunning() { var ps = Find(); var any = ps.Count > 0; foreach (var p in ps) p.Dispose(); return any; }
            if (!AnyRunning()) return;
            if (!s.CloseLaunchers) throw new MoveException(label + " è aperto. Chiudilo e riprova (o attiva \"Chiudi i launcher\" nelle impostazioni).");
            if (g.Launcher == Launcher.Steam)
            {
                var exe = Path.Combine(GameScanner.SteamRoot() ?? "", "steam.exe");
                if (File.Exists(exe)) Process.Start(exe, "-shutdown")?.Dispose();
            }
            else foreach (var p in Find()) using (p) { try { p.CloseMainWindow(); } catch { } }
            var until = DateTime.Now.AddSeconds(30);
            while (DateTime.Now < until && AnyRunning()) Thread.Sleep(500);
            foreach (var p in Find()) using (p) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
            if (AnyRunning())
                throw new MoveException("Non sono riuscito a chiudere " + label + ". Chiudilo a mano e riprova.");
        }

        /// <summary>Processi del launcher da chiudere prima dello spostamento (null = nessuno).</summary>
        public static (string[] names, string label, string pathPart)? LauncherProcess(Launcher l)
        {
            switch (l)
            {
                case Launcher.Steam: return (new[] { "steam" }, "Steam", null);
                case Launcher.Epic: return (new[] { "EpicGamesLauncher" }, "Epic Games Launcher", null);
                case Launcher.Gog: return (new[] { "GalaxyClient" }, "GOG Galaxy", null);
                case Launcher.Ubisoft: return (new[] { "upc", "UbisoftConnect" }, "Ubisoft Connect", null);
                case Launcher.Ea: return (new[] { "EADesktop" }, "EA app", null);
                case Launcher.BattleNet: return (new[] { "Battle.net" }, "Battle.net", null);
                case Launcher.Rockstar: return (new[] { "Launcher", "LauncherPatcher" }, "Rockstar Games Launcher", "Rockstar Games");
                case Launcher.Riot: return (new[] { "RiotClientServices", "Riot Client", "RiotClientUx" }, "Riot Client", null);
                case Launcher.Amazon: return (new[] { "Amazon Games UI" }, "Amazon Games", null);
                case Launcher.HoYoPlay: return (new[] { "HYP" }, "HoYoPlay", null);
                case Launcher.Itch: return (new[] { "itch" }, "itch", null);
                default: return null;
            }
        }

        void UpdateLauncher(Game g, string target, UndoLog log)
        {
            switch (g.Launcher)
            {
                case Launcher.Steam: UpdateSteam(g, target, log); break;
                case Launcher.Epic: if (g.EpicManifestPath != null) UpdateEpic(g, target, log); break;   // nuovo launcher: basta il collegamento
                case Launcher.Gog: RegistryFix.FixGog(g.GogId, g.InstallPath, target, log); break;
                case Launcher.Ubisoft: RegistryFix.FixUbisoft(g.UbisoftId, g.InstallPath, target, log); break;
            }
        }

        static void UpdateSteam(Game g, string target, UndoLog log)
        {
            var newLib = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(target))); // ...\steamapps\common\X
            var oldApps = Path.Combine(g.SteamLibrary, "steamapps");
            var newApps = Path.Combine(newLib, "steamapps");
            var acfName = "appmanifest_" + g.SteamAppId + ".acf";
            var oldAcf = Path.Combine(oldApps, acfName);
            var newAcf = Path.Combine(newApps, acfName);

            // file della libreria di Steam
            var lf = GameScanner.LibraryFoldersFile();
            if (lf == null || !File.Exists(lf)) throw new MoveException("Non trovo il file delle librerie di Steam.");
            var root = Vdf.Parse(File.ReadAllText(lf));
            var libs = root.Get("libraryfolders") ?? throw new MoveException("File delle librerie di Steam non valido.");
            VNode FindLib(string p) => libs.Children.FirstOrDefault(c => c.IsObject && c.Str("path") != null && PathUtil.Same(c.Str("path"), p));
            var oldNode = FindLib(g.SteamLibrary);
            var newNode = FindLib(newLib);
            log.SteamLibrary(lf, g.SteamAppId, g.SteamLibrary, newLib, newNode == null);
            if (newNode == null)
            {
                int next = libs.Children.Select(c => int.TryParse(c.Key, out var n) ? n : -1).DefaultIfEmpty(-1).Max() + 1;
                newNode = new VNode { Key = next.ToString(), Children = new List<VNode>() };
                newNode.Set("path", newLib);
                newNode.Set("label", "");
                newNode.Set("contentid", "0");
                newNode.Set("totalsize", "0");
                newNode.Children.Add(new VNode { Key = "apps", Children = new List<VNode>() });
                libs.Children.Add(newNode);
            }
            var oldAppsNode = oldNode?.Get("apps");
            var size = oldAppsNode?.Str(g.SteamAppId) ?? g.SizeBytes.ToString();
            oldAppsNode?.Remove(g.SteamAppId);
            var na = newNode.Get("apps");
            if (na == null) { na = new VNode { Key = "apps", Children = new List<VNode>() }; newNode.Children.Add(na); }
            na.Set(g.SteamAppId, size);

            // manifest del gioco: lo copio nella nuova libreria e tolgo il vecchio
            Directory.CreateDirectory(newApps);
            if (!File.Exists(Path.Combine(newLib, "steam.dll")) && !File.Exists(Path.Combine(newLib, "libraryfolder.vdf")) && !PathUtil.Same(newLib, GameScanner.SteamRoot()))
            {
                var marker = Path.Combine(newLib, "libraryfolder.vdf");
                File.WriteAllText(marker, "\"libraryfolder\"\n{\n\t\"contentid\"\t\t\"0\"\n\t\"label\"\t\t\"\"\n}\n");
                log.Created(marker);
            }
            if (File.Exists(newAcf)) log.SaveFile(newAcf); else log.Created(newAcf);
            File.Copy(oldAcf, newAcf, true);
            log.SaveFile(oldAcf);
            File.Delete(oldAcf);
            File.WriteAllText(lf, Vdf.Write(root));
        }

        static void UpdateEpic(Game g, string target, UndoLog log)
        {
            if (!File.Exists(g.EpicManifestPath)) throw new MoveException("Non trovo il file di Epic Games per questo gioco.");
            log.SaveFile(g.EpicManifestPath);
            TextFile.TryRead(g.EpicManifestPath, out var text, out var enc);
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var d = (Dictionary<string, object>)js.DeserializeObject(text);
            foreach (var k in new[] { "InstallLocation", "ManifestLocation", "StagingLocation" })
                if (d.TryGetValue(k, out var v) && v is string sv)
                    d[k] = PathUtil.ReplacePath(sv, g.InstallPath, target);
            TextFile.Write(g.EpicManifestPath, js.Serialize(d), enc);

            // i DLC dello stesso gioco hanno un loro file con la stessa cartella: vanno aggiornati anche quelli,
            // altrimenti Epic li crede mancanti e chiede di reinstallarli
            foreach (var other in Directory.GetFiles(Path.GetDirectoryName(g.EpicManifestPath), "*.item"))
            {
                if (PathUtil.Same(other, g.EpicManifestPath)) continue;
                try
                {
                    if (!TextFile.TryRead(other, out var ot, out var oe)) continue;
                    if (!(js.DeserializeObject(ot) is Dictionary<string, object> od)) continue;
                    if (!(od.TryGetValue("InstallLocation", out var il) && il is string ils && PathUtil.Same(PathUtil.Clean(ils), g.InstallPath))) continue;
                    log.SaveFile(other);
                    foreach (var k in new[] { "InstallLocation", "ManifestLocation", "StagingLocation" })
                        if (od.TryGetValue(k, out var v) && v is string sv)
                            od[k] = PathUtil.ReplacePath(sv, g.InstallPath, target);
                    TextFile.Write(other, js.Serialize(od), oe);
                }
                catch (MoveException) { throw; }
                catch { /* file di un altro gioco illeggibile: non è di questo gioco */ }
            }

            var dat = GameScanner.EpicLauncherInstalled;
            if (File.Exists(dat))
            {
                TextFile.TryRead(dat, out var dt, out var de);
                var nt = PathUtil.ReplacePath(dt, g.InstallPath, target);
                if (nt != dt) { log.SharedText(dat, g.InstallPath, target); TextFile.Write(dat, nt, de); }
            }
        }

        // ---------------- Originale ----------------

        BackupEntry FinishOriginal(Game g, string target, HistoryEntry entry)
        {
            BackupEntry backup = null;
            originalTouched = true;
            if (s.KeepBackup)
            {
                // spostamento sullo stesso disco: istantaneo, non occupa spazio in più
                var dir = Path.Combine(ScanPaths.BackupRootOverride ?? Path.GetPathRoot(g.InstallPath), "SpostaGiochi - copie di sicurezza");
                Directory.CreateDirectory(dir);
                var bpath = Path.Combine(dir, MakeSafe(g.Name) + " " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss"));
                Directory.Move(PathUtil.L(g.InstallPath), PathUtil.L(bpath));
                pendingBackup = bpath;
                backup = new BackupEntry
                {
                    HistoryId = entry.Id, GameId = g.Id, GameName = g.Name, BackupPath = bpath,
                    OriginalPath = g.InstallPath, SizeBytes = g.SizeBytes, Date = DateTime.Now,
                    // minuti di gioco registrati da Steam adesso: servono a capire se il prossimo avvio è riuscito
                    SteamPlaytime = g.Launcher == Launcher.Steam ? GameScanner.SteamPlaytime(g.SteamAppId) : null,
                };
            }
            else SystemUtil.DeleteFolder(g.InstallPath);

            if (g.UseJunction) SystemUtil.CreateJunction(g.InstallPath, target);
            return backup;
        }

        static string MakeSafe(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name.Trim().TrimEnd('.');
        }

        // ---------------- Copia e verifica ----------------

        class FileItem { public string Rel; public long Length; public DateTime Created, Written; public FileAttributes Attr; }

        static List<FileItem> ListFiles(string root)
        {
            var result = new List<FileItem>();
            var baseLen = PathUtil.L(root).TrimEnd('\\').Length + 1;
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(PathUtil.L(root)));
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                foreach (var e in d.EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new MoveException("Il gioco contiene un collegamento a un'altra cartella (" + e.FullName.Substring(baseLen) + "): per sicurezza non lo sposto.");
                    if (e is DirectoryInfo sub)
                    {
                        result.Add(new FileItem { Rel = sub.FullName.Substring(baseLen) + "\\", Length = 0, Created = sub.CreationTimeUtc, Written = sub.LastWriteTimeUtc, Attr = sub.Attributes });
                        stack.Push(sub);
                    }
                    else result.Add(new FileItem { Rel = e.FullName.Substring(baseLen), Length = ((FileInfo)e).Length, Created = e.CreationTimeUtc, Written = e.LastWriteTimeUtc, Attr = e.Attributes });
                }
            }
            return result;
        }

        static Dictionary<string, ulong> CopyAll(string src, string dst, List<FileItem> files, long total,
            IProgress<MoveProgress> progress, CancellationToken ct, CopyPlan plan = null)
        {
            plan = plan ?? CopyPlan.Fixed(1);
            var hashes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            Directory.CreateDirectory(PathUtil.L(dst));
            // prima tutte le cartelle, poi i file (anche più di uno alla volta)
            foreach (var f in files.Where(x => x.Rel.EndsWith("\\")))
                Directory.CreateDirectory(PathUtil.L(Path.Combine(dst, f.Rel)));
            var list = files.Where(x => !x.Rel.EndsWith("\\")).ToList();
            long done = 0; int n = 0;
            var gate = new object();
            var lastReport = DateTime.MinValue;
            string current = null;
            Action report = () =>
            {
                lock (gate)
                {
                    if ((DateTime.Now - lastReport).TotalMilliseconds <= 200) return;
                    lastReport = DateTime.Now;
                }
                progress?.Report(new MoveProgress { Stage = "Copia dei file", Done = Interlocked.Read(ref done), Total = total, FilesDone = Volatile.Read(ref n), FilesTotal = list.Count, CurrentFile = current });
            };
            FastCopy.ForEach(list.Count, plan, ct, (k, tk) =>
            {
                var f = list[k];
                var from = PathUtil.L(Path.Combine(src, f.Rel));
                var to = PathUtil.L(Path.Combine(dst, f.Rel));
                current = f.Rel;
                var h = FastCopy.CopyFile(from, to, f.Length, f.Created, f.Written, tk, len => { Interlocked.Add(ref done, len); report(); }, out var copied);
                // anche senza verifica: un file cambiato di dimensione durante la copia non passa
                if (copied != f.Length)
                    throw new MoveException("Il file " + f.Rel + " è cambiato durante la copia. Chiudi il gioco e il launcher e riprova.");
                lock (hashes) hashes[f.Rel] = h;
                // gli attributi speciali (sola lettura, nascosto, sistema) solo quando servono
                var special = f.Attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
                if (special != 0) File.SetAttributes(to, f.Attr & ~FileAttributes.Compressed & ~FileAttributes.Encrypted & ~FileAttributes.SparseFile);
                Interlocked.Increment(ref n);
                report();
            }, () => Interlocked.Read(ref done) + (double)Volatile.Read(ref n) * FastCopy.FileCost);
            // cartelle: date e attributi come l'originale (dopo i file, che cambierebbero la data di modifica)
            foreach (var f in files.Where(x => x.Rel.EndsWith("\\")).OrderByDescending(x => x.Rel.Length))
            {
                try
                {
                    var d = PathUtil.L(Path.Combine(dst, f.Rel)).TrimEnd('\\');
                    Directory.SetCreationTimeUtc(d, f.Created);
                    Directory.SetLastWriteTimeUtc(d, f.Written);
                    var special = f.Attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System);
                    if (special != 0) File.SetAttributes(d, FileAttributes.Directory | special);
                }
                catch { /* non essenziale: il gioco funziona lo stesso */ }
            }
            progress?.Report(new MoveProgress { Stage = "Copia dei file", Done = total, Total = total, FilesDone = n, FilesTotal = list.Count });
            return hashes;
        }

        static void Verify(string src, string dst, List<FileItem> files, Dictionary<string, ulong> hashes, long total,
            IProgress<MoveProgress> progress, CancellationToken ct, CopyPlan plan = null)
        {
            plan = plan ?? CopyPlan.Fixed(1);
            var list = files.Where(x => !x.Rel.EndsWith("\\")).ToList();
            long done = 0; int n = 0;
            var gate = new object();
            var lastReport = DateTime.MinValue;
            string current = null;
            Action report = () =>
            {
                lock (gate)
                {
                    if ((DateTime.Now - lastReport).TotalMilliseconds <= 200) return;
                    lastReport = DateTime.Now;
                }
                progress?.Report(new MoveProgress { Stage = "Verifica dei file", Done = Interlocked.Read(ref done), Total = total, FilesDone = Volatile.Read(ref n), FilesTotal = list.Count, CurrentFile = current });
            };
            FastCopy.ForEach(list.Count, plan, ct, (k, tk) =>
            {
                var f = list[k];
                var to = PathUtil.L(Path.Combine(dst, f.Rel));
                current = f.Rel;
                ulong h; long found;
                try { h = FastCopy.HashFile(to, tk, len => { Interlocked.Add(ref done, len); report(); }, out found); }
                catch (FileNotFoundException) { throw new MoveException("Verifica non riuscita: il file " + f.Rel + " non è stato copiato."); }
                if (found != f.Length)
                    throw new MoveException("Verifica non riuscita: il file " + f.Rel + " non è stato copiato bene.");
                ulong expected;
                lock (hashes) expected = hashes[f.Rel];
                if (h != expected)
                    throw new MoveException("Verifica non riuscita: il file " + f.Rel + " è diverso dall'originale.");
                Interlocked.Increment(ref n);
                report();
            }, () => Interlocked.Read(ref done) + (double)Volatile.Read(ref n) * FastCopy.FileCost);
            // la sorgente non deve essere cambiata durante la copia
            foreach (var f in list)
            {
                var from = new FileInfo(PathUtil.L(Path.Combine(src, f.Rel)));
                if (!from.Exists || from.Length != f.Length)
                    throw new MoveException("Il file " + f.Rel + " è cambiato durante la copia. Chiudi il gioco e il launcher e riprova.");
            }
        }

        /// <summary>Quanti file copiare insieme tra il disco del gioco e quello di arrivo.</summary>
        static CopyPlan PlanFor(Game g, DriveModel dest)
        {
            if (ForcedWorkers > 0) return CopyPlan.Fixed(ForcedWorkers);
            var from = DiskKind.Sconosciuto;
            try { from = SystemUtil.GetDrives().FirstOrDefault(d => string.Equals(d.Letter, g.Drive, StringComparison.OrdinalIgnoreCase))?.Kind ?? DiskKind.Sconosciuto; }
            catch { }
            return CopyPlan.For(from, dest.Kind);
        }

        /// <summary>Solo per le prove: forza il numero di file copiati insieme (0 = automatico).</summary>
        public static int ForcedWorkers;
        // ---------------- Annullamento e copie di sicurezza ----------------

        /// <summary>Riporta il gioco dov'era. Serve la copia di sicurezza, oppure abbastanza spazio per ricopiarlo.</summary>
        public string Undo(HistoryEntry e)
        {
            if (e.IsError || e.Undone) return "Questo spostamento non si può annullare.";
            var bk = st.Backups.FirstOrDefault(b => b.HistoryId == e.Id);
            try
            {
                // prima tutti i controlli, poi le modifiche: se qualcosa non va, il gioco resta com'è
                bool junction = e.Junction && SystemUtil.IsReparsePoint(e.FromPath);
                if (!junction && Directory.Exists(e.FromPath)) throw new MoveException("Nel percorso originale c'è già una cartella: " + e.FromPath);
                // una copia di sicurezza cancellata (anche solo in parte) non si usa mai: ricopio dalla nuova cartella
                bool useBackup = bk != null && !bk.Deleting && Directory.Exists(bk.BackupPath);
                List<FileItem> files = null; long need = 0;
                if (!useBackup)
                {
                    if (!Directory.Exists(e.ToPath)) throw new MoveException("Non trovo più il gioco in " + e.ToPath);
                    files = ListFiles(e.ToPath);
                    need = files.Sum(f => f.Length);
                    var free = new DriveInfo(Path.GetPathRoot(e.FromPath)).AvailableFreeSpace;
                    if (free < need) throw new MoveException("Sul disco originale non c'è abbastanza spazio per riportarlo indietro.");
                }
                if (junction) SystemUtil.RemoveJunction(e.FromPath);
                try
                {
                    if (useBackup) Directory.Move(PathUtil.L(bk.BackupPath), PathUtil.L(e.FromPath));
                    else
                    {
                        var h = CopyAll(e.ToPath, e.FromPath, files, need, null, CancellationToken.None);
                        SystemUtil.FlushToDisk(e.FromPath, files.Where(f => !f.Rel.EndsWith("\\")).Select(f => Path.Combine(e.FromPath, f.Rel)));
                        Verify(e.ToPath, e.FromPath, files, h, need, null, CancellationToken.None);
                    }
                }
                catch
                {
                    // non riuscito: tolgo la copia parziale (è nostra: prima lì non c'era nulla) e rimetto il collegamento
                    if (!useBackup) try { if (Directory.Exists(e.FromPath)) SystemUtil.DeleteFolder(e.FromPath); } catch { }
                    if (junction) try { if (!Directory.Exists(e.FromPath)) SystemUtil.CreateJunction(e.FromPath, e.ToPath); } catch { }
                    throw;
                }
                SystemUtil.DeleteFolder(e.ToPath);
                var problems = UndoLog.Apply(e.Steps);
                e.Undone = true;
                e.Result = "Annullato: tornato in " + PathUtil.DriveOf(e.FromPath);
                if (bk != null)
                {
                    st.Backups.Remove(bk);
                    // copia cancellata a metà e non usata: la tolgo dal disco
                    if (bk.Deleting) try { if (Directory.Exists(bk.BackupPath)) SystemUtil.DeleteFolder(bk.BackupPath); } catch { }
                }
                try { Store.Save(st); } catch { }
                return problems.Count == 0 ? null : "Gioco riportato indietro, ma alcuni file non sono stati ripristinati: " + string.Join("; ", problems);
            }
            catch (Exception ex) { try { Store.Save(st); } catch { } return Friendly(ex); }
        }

        /// <summary>
        /// Prima di cancellare una copia di sicurezza la segno come "in cancellazione" e lo salvo:
        /// se la cancellazione si interrompe a metà, Annulla non userà mai quella copia incompleta.
        /// </summary>
        public static void MarkDeleting(AppState st, BackupEntry b)
        {
            if (b.Deleting) return;
            b.Deleting = true;
            Store.Save(st);
        }

        public string DeleteBackup(BackupEntry b, Action<long, string> onFile = null)
        {
            try
            {
                MarkDeleting(st, b);
                if (Directory.Exists(b.BackupPath)) SystemUtil.DeleteFolder(b.BackupPath, onFile);
                st.Backups.Remove(b);
                try { Store.Save(st); } catch { }
                return null;
            }
            catch (Exception ex) { return Friendly(ex); }
        }
    }
}
