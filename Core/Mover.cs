using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpostaGiochi.Core
{
    /// <summary>Sposta un gioco: copia, verifica, aggiorna il launcher, poi toglie (o tiene come copia) l'originale.</summary>
    public partial class Mover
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
                RollBack(ex, g, target, copyStarted, launcherChanged, outcome, undoDir);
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

        /// <summary>
        /// Spostamento non riuscito o annullato: rimette tutto com'era. Se l'originale non si può più rimettere al suo posto,
        /// la copia nuova è l'unica completa e resta dov'è.
        /// </summary>
        void RollBack(Exception ex, Game g, string target, bool copyStarted, bool launcherChanged, MoveOutcome outcome, string undoDir)
        {
            var entry = outcome.Entry;
            outcome.Cancelled = ex is OperationCanceledException;
            outcome.Error = outcome.Cancelled ? "Spostamento annullato." : Friendly(ex);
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
    }
}
