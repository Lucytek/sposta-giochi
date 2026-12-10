using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SpostaGiochi.Core;

namespace SpostaGiochi.Test
{
    /// <summary>
    /// Prove dello spostamento su cartelle create apposta in %TEMP%\SpostaGiochiTest.
    /// La "sorgente" e la "destinazione" sono due cartelle sullo stesso disco che fanno finta di essere due dischi.
    /// </summary>
    static class Program
    {
        static int fails, passes;
        static string Root;

        static void Check(bool ok, string what)
        {
            if (ok) { passes++; Console.WriteLine("  OK   " + what); }
            else { fails++; Console.WriteLine("  ERR  " + what); }
        }

        static int Main()
        {
            Root = Path.Combine(Path.GetTempPath(), "SpostaGiochiTest");
            if (Directory.Exists(Root)) SystemUtil.DeleteFolder(Root);
            Directory.CreateDirectory(Root);
            Store.DataDir = Path.Combine(Root, "dati");
            ScanPaths.SkipGog = true;
            ScanPaths.SkipXbox = true;
            ScanPaths.SkipOthers = true;   // le prove non leggono i launcher veri del PC
            ScanPaths.AllowSameDrive = true;
            ScanPaths.BackupRootOverride = Path.Combine(Root, "DiscoC");
            ScanPaths.SteamRootOverride = Path.Combine(Root, "nessuno");
            ScanPaths.EpicDataOverride = Path.Combine(Root, "nessuno");
            Mover.ForcedWorkers = 4;   // copia di più file insieme, come su SSD

            try
            {
                TestHash();
                TestBackupSetting();
                TestStore();
                TestPathUtil();
                TestVdf();
                TestSteam();
                TestEpic();
                TestManualAndJunction();
                TestFailures();
                TestAdvisor();
                TestCleaner();
                TestEpicV2();
            }
            catch (Exception ex) { fails++; Console.WriteLine("  ERR  eccezione: " + ex); }

            Console.WriteLine();
            Console.WriteLine($"Risultato: {passes} superati, {fails} non superati");
            try { SystemUtil.DeleteFolder(Root); } catch { }
            return fails == 0 ? 0 : 1;
        }

        // Disco finto: tanta capacità, tipo SSD
        static DriveModel FakeDrive(string folder) => new DriveModel
        {
            Letter = PathUtil.DriveOf(folder), RootPath = folder, Label = "Prova", Format = "NTFS",
            Total = 1L << 40, Free = 1L << 39, Kind = DiskKind.SSD,
        };

        static void MakeGame(string dir, int files, int seed)
        {
            var rnd = new Random(seed);
            Directory.CreateDirectory(Path.Combine(dir, "bin", "sotto cartella"));
            for (int i = 0; i < files; i++)
            {
                var b = new byte[rnd.Next(10, 300_000)];
                rnd.NextBytes(b);
                var sub = i % 3 == 0 ? "bin" : i % 3 == 1 ? Path.Combine("bin", "sotto cartella") : "";
                File.WriteAllBytes(Path.Combine(dir, sub, "file " + i + ".dat"), b);
            }
            var big = new byte[9_437_201]; rnd.NextBytes(big);   // file grande: più blocchi da 4 MB
            File.WriteAllBytes(Path.Combine(dir, "bin", "grande.pak"), big);
            File.WriteAllText(Path.Combine(dir, "gioco.exe"), "finto eseguibile");
            File.SetAttributes(Path.Combine(dir, "gioco.exe"), FileAttributes.ReadOnly);
        }

        static Dictionary<string, string> Snapshot(string dir)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    d[f.Substring(dir.Length)] = Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(f)));
            return d;
        }

        static bool SameFiles(Dictionary<string, string> a, Dictionary<string, string> b) =>
            a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);

        // ---------------------------------------------------------------

        static void TestHash()
        {
            Console.WriteLine("Impronta XXH64");
            Check(XxHash64.Of(new byte[0]) == 0xEF46DB3751D8E999UL, "testo vuoto");
            Check(XxHash64.Of(System.Text.Encoding.ASCII.GetBytes("a")) == 0xD24EC4F1A98C6E5BUL, "\"a\"");
            Check(XxHash64.Of(System.Text.Encoding.ASCII.GetBytes("abc")) == 0x44BC2CF5AD770999UL, "\"abc\"");
            var rnd = new Random(3);
            var data = new byte[100_003]; rnd.NextBytes(data);
            var whole = XxHash64.Of(data);
            bool same = true;
            for (int t = 0; t < 20; t++)
            {
                var h = new XxHash64(); int off = 0;
                while (off < data.Length) { var n = Math.Min(rnd.Next(1, 200), data.Length - off); h.Append(data, off, n); off += n; }
                same &= h.Digest() == whole;
            }
            Check(same, "a pezzi di misura casuale dà lo stesso risultato");
            data[50_000] ^= 1;
            Check(XxHash64.Of(data) != whole, "un solo bit cambiato cambia l'impronta");

            Console.WriteLine("Copia adattiva");
            var hits = new int[3000]; long units = 0;
            FastCopy.ForEach(hits.Length, new CopyPlan { Start = 1, Candidates = new[] { 1, 2, 4 } }, CancellationToken.None,
                i => { Thread.Sleep(5); Interlocked.Increment(ref hits[i]); Interlocked.Add(ref units, 1000); },
                () => Interlocked.Read(ref units));
            Check(hits.All(x => x == 1), "ogni file viene copiato una volta sola mentre cambia il numero di file insieme");
            Check(FastCopy.LastChosen > 1, "con lavoro che si divide bene sceglie più file insieme (" + FastCopy.LastChosen + ")");
            var gate = new object(); var serial = new int[2000]; long u2 = 0;
            FastCopy.ForEach(serial.Length, new CopyPlan { Start = 1, Candidates = new[] { 1, 2, 4 } }, CancellationToken.None,
                i => { lock (gate) Thread.Sleep(3); serial[i]++; Interlocked.Add(ref u2, 1000); },
                () => Interlocked.Read(ref u2));
            Check(FastCopy.LastChosen == 1, "se più file insieme non aiuta resta a uno (" + FastCopy.LastChosen + ")");
            bool stopped = false;
            try { FastCopy.ForEach(500, CopyPlan.Fixed(4), CancellationToken.None, i => { if (i == 100) throw new MoveException("prova"); }); }
            catch (MoveException) { stopped = true; }
            Check(stopped, "un errore su un file ferma tutto e arriva al programma");
            // al primo errore anche i file già in copia negli altri thread si fermano subito
            int interrupted = 0, finished = 0;
            try
            {
                FastCopy.ForEach(8, CopyPlan.Fixed(4), CancellationToken.None, (i, tk) =>
                {
                    if (i == 0) { Thread.Sleep(100); throw new MoveException("disco pieno"); }
                    for (int k = 0; k < 100; k++) { if (tk.IsCancellationRequested) { Interlocked.Increment(ref interrupted); tk.ThrowIfCancellationRequested(); } Thread.Sleep(20); }
                    Interlocked.Increment(ref finished);
                });
            }
            catch (MoveException ex) { stopped = ex.Message == "disco pieno"; }
            Check(stopped && interrupted >= 3 && finished == 0, "dopo un errore gli altri file in copia si fermano subito (" + interrupted + " fermati, " + finished + " finiti)");
        }

        static void TestStore()
        {
            Console.WriteLine("Salvataggio di stato.json");
            var file = Path.Combine(Store.DataDir, "stato.json");
            var s = new AppState(); s.ManualGames.Add(new ManualGame { Id = "x", Name = "Cronologia preziosa", Path = @"C:\x" });
            Store.Save(s);
            var good = File.ReadAllText(file);
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var loaded = Store.Load();
                Check(Store.Blocked && Store.LoadWarning != null && loaded.ManualGames.Count == 0, "file bloccato da un altro programma: avvisa invece di considerarlo rovinato");
                Store.Save(loaded);   // non deve sovrascrivere la cronologia buona con una vuota
            }
            Check(File.ReadAllText(file) == good && !Directory.GetFiles(Store.DataDir, "*.rovinato-*").Any(), "la cronologia buona resta intatta");
            var again = Store.Load();
            Check(!Store.Blocked && again.ManualGames.Count == 1, "appena il file si sblocca, tutto torna a posto");
            again.Settings.Theme = "scuro"; Store.Save(again);
            Check(File.Exists(file + ".bak") && File.ReadAllText(file + ".bak") == good, "tiene la versione precedente come .bak");
            File.Delete(file);
            Check(Store.Load().Settings.Theme == "auto" && Store.Load().ManualGames.Count == 1, "se stato.json manca (salvataggio interrotto) riparte dalla versione precedente");
            File.Delete(file + ".bak");
            // salvataggi da più parti nello stesso momento non si rovinano a vicenda
            var errors = 0;
            System.Threading.Tasks.Parallel.For(0, 40, i => { try { Store.Save(again); } catch { Interlocked.Increment(ref errors); } });
            Check(errors == 0 && Store.Load().ManualGames.Count == 1, "40 salvataggi contemporanei senza errori");
            File.Delete(file); if (File.Exists(file + ".bak")) File.Delete(file + ".bak");
        }

        static void TestBackupSetting()
        {
            Console.WriteLine("Copia di sicurezza a scelta");
            Check(!new AppState().Settings.KeepBackup, "di partenza è spenta");
            var dir = Store.DataDir; Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "stato.json");
            File.WriteAllText(file, "{\"Settings\":{\"KeepBackup\":true,\"Verify\":true}}");
            Check(!Store.Load().Settings.KeepBackup, "le impostazioni vecchie (accesa di partenza) vengono spente una volta");
            var s = Store.Load(); s.Settings.KeepBackup = true; Store.Save(s);
            Check(Store.Load().Settings.KeepBackup, "se l'utente la accende, resta accesa");
            File.Delete(file);
        }

        static void TestPathUtil()
        {
            Console.WriteLine("Percorsi");
            Check(PathUtil.ReplacePath(@"C:\Giochi\X\a.exe", @"C:\Giochi\X", @"D:\Y") == @"D:\Y\a.exe", "sostituzione normale");
            Check(PathUtil.ReplacePath(@"C:\Giochi\X2\a.exe", @"C:\Giochi\X", @"D:\Y") == @"C:\Giochi\X2\a.exe", "non tocca cartelle con nome simile");
            Check(PathUtil.ReplacePath(@"{""p"":""C:\\Giochi\\X""}", @"C:\Giochi\X", @"D:\Y") == @"{""p"":""D:\\Y""}", "percorso in JSON");
            Check(PathUtil.ReplacePath("\"c:/giochi/x/a.exe\"", @"C:\Giochi\X", @"D:\Y") == "\"D:/Y/a.exe\"", "barre in avanti, maiuscole diverse");
            Check(PathUtil.IsUnder(@"C:\A\B", @"C:\A") && !PathUtil.IsUnder(@"C:\AB", @"C:\A"), "cartella dentro cartella");
            var refused = false;
            try { SystemUtil.DeleteFolder(@"C:\"); } catch (MoveException) { refused = true; }
            Check(refused, "rifiuta di cancellare la radice di un disco");
        }

        static void TestVdf()
        {
            Console.WriteLine("File di Steam");
            var text = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"440\"\t\t\"123\"\n\t\t}\n\t}\n}\n";
            var v = Vdf.Parse(text);
            Check(v.Get("libraryfolders").Get("0").Str("path") == @"C:\Program Files (x86)\Steam", "legge il percorso con le barre");
            var again = Vdf.Parse(Vdf.Write(v));
            Check(again.Get("libraryfolders").Get("0").Get("apps").Str("440") == "123", "riscrive e rilegge uguale");
        }

        static void TestSteam()
        {
            Console.WriteLine("Steam");
            var steam = Path.Combine(Root, "DiscoC", "Steam");
            var other = Path.Combine(Root, "DiscoD");
            Directory.CreateDirectory(other);
            var apps = Path.Combine(steam, "steamapps");
            var game = Path.Combine(apps, "common", "Orbita Zero");
            MakeGame(game, 40, 1);
            File.WriteAllText(Path.Combine(apps, "appmanifest_4242.acf"),
                "\"AppState\"\n{\n\t\"appid\"\t\t\"4242\"\n\t\"name\"\t\t\"Orbita Zero\"\n\t\"installdir\"\t\t\"Orbita Zero\"\n\t\"SizeOnDisk\"\t\t\"1000\"\n}\n");
            var lfText = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + steam.Replace("\\", "\\\\") + "\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"4242\"\t\t\"1000\"\n\t\t}\n\t}\n}\n";
            File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), lfText);
            ScanPaths.SteamRootOverride = steam;

            var st = new AppState(); st.Settings.KeepBackup = true;   // queste prove controllano anche la copia di sicurezza
            var g = GameScanner.ScanAll(st, new List<DriveModel>()).Single(x => x.Launcher == Launcher.Steam);
            Check(g.Name == "Orbita Zero" && g.SteamAppId == "4242", "trova il gioco Steam");
            g.SizeBytes = GameScanner.FolderSize(g.InstallPath);
            var before = Snapshot(game);

            // TargetFor crea "SteamLibrary" nella radice del disco di arrivo
            var o = new Mover(st).Move(g, FakeDrive(other), null, CancellationToken.None);
            Check(o.Ok, "spostamento riuscito " + (o.Error ?? ""));
            var newGame = Path.Combine(other, "SteamLibrary", "steamapps", "common", "Orbita Zero");
            Check(Directory.Exists(newGame) && SameFiles(before, Snapshot(newGame)), "tutti i file uguali nella nuova libreria");
            Check(!Directory.Exists(game), "l'originale non è più nel vecchio percorso");
            Check(o.Backup != null && SameFiles(before, Snapshot(o.Backup.BackupPath)), "copia di sicurezza completa");
            Check(File.Exists(Path.Combine(other, "SteamLibrary", "steamapps", "appmanifest_4242.acf")) && !File.Exists(Path.Combine(apps, "appmanifest_4242.acf")), "manifest spostato nella nuova libreria");
            var libs = Vdf.Parse(File.ReadAllText(Path.Combine(apps, "libraryfolders.vdf"))).Get("libraryfolders");
            var newLib = libs.Children.FirstOrDefault(c => c.Str("path") != null && PathUtil.Same(c.Str("path"), Path.Combine(other, "SteamLibrary")));
            Check(newLib?.Get("apps")?.Str("4242") != null && libs.Get("0").Get("apps").Str("4242") == null, "libreria aggiunta e gioco registrato lì");
            var g2 = GameScanner.ScanAll(st, new List<DriveModel>()).Single(x => x.Launcher == Launcher.Steam);
            Check(PathUtil.Same(g2.InstallPath, newGame), "dopo lo spostamento Steam lo vede nel nuovo percorso");

            // annullamento
            var err = new Mover(st).Undo(st.History[0]);
            Check(err == null, "annullamento riuscito " + (err ?? ""));
            Check(Directory.Exists(game) && SameFiles(before, Snapshot(game)) && !Directory.Exists(newGame), "gioco tornato al suo posto, uguale");
            Check(File.ReadAllText(Path.Combine(apps, "libraryfolders.vdf")) == lfText, "file delle librerie di Steam ripristinato identico");
            Check(File.Exists(Path.Combine(apps, "appmanifest_4242.acf")), "manifest ripristinato");
            Check(st.Backups.Count == 0, "copia di sicurezza tolta dall'elenco");

            // di nuovo, senza copia di sicurezza
            st.Settings.KeepBackup = false;
            g = GameScanner.ScanAll(st, new List<DriveModel>()).Single(x => x.Launcher == Launcher.Steam);
            g.SizeBytes = GameScanner.FolderSize(g.InstallPath);
            o = new Mover(st).Move(g, FakeDrive(other), null, CancellationToken.None);
            Check(o.Ok && o.Backup == null && !Directory.Exists(game) && SameFiles(before, Snapshot(newGame)), "spostamento senza copia di sicurezza");
            err = new Mover(st).Undo(st.History[0]);
            Check(err == null && SameFiles(before, Snapshot(game)) && !Directory.Exists(newGame), "annullamento ricopiando i file " + (err ?? ""));

            // dopo lo spostamento Steam installa un altro gioco: annullare non deve farglielo dimenticare
            st.Settings.KeepBackup = true;
            g = GameScanner.ScanAll(st, new List<DriveModel>()).Single(x => x.Launcher == Launcher.Steam);
            g.SizeBytes = GameScanner.FolderSize(g.InstallPath);
            o = new Mover(st).Move(g, FakeDrive(other), null, CancellationToken.None);
            var lfPath = Path.Combine(apps, "libraryfolders.vdf");
            var root2 = Vdf.Parse(File.ReadAllText(lfPath));
            root2.Get("libraryfolders").Get("0").Get("apps").Set("777", "5000");
            File.WriteAllText(lfPath, Vdf.Write(root2));
            // la copia di sicurezza viene cancellata a metà (programma chiuso durante la cancellazione)
            Mover.MarkDeleting(st, o.Backup);
            foreach (var f in Directory.GetFiles(o.Backup.BackupPath, "*", SearchOption.AllDirectories).Take(10)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
            err = new Mover(st).Undo(st.History[0]);
            var libs3 = Vdf.Parse(File.ReadAllText(lfPath)).Get("libraryfolders");
            Check(err == null && libs3.Get("0").Get("apps").Str("777") == "5000" && libs3.Get("0").Get("apps").Str("4242") != null,
                "annullando, Steam ricorda anche il gioco installato dopo " + (err ?? ""));
            Check(SameFiles(before, Snapshot(game)), "una copia di sicurezza cancellata a metà non viene usata: il gioco torna intero");
            Check(!Directory.Exists(o.Backup.BackupPath), "e la copia incompleta viene tolta dal disco");
            ScanPaths.SteamRootOverride = Path.Combine(Root, "nessuno");
        }

        static void TestEpic()
        {
            Console.WriteLine("Epic Games");
            var data = Path.Combine(Root, "ProgramData", "Epic");
            var man = Path.Combine(data, "EpicGamesLauncher", "Data", "Manifests");
            Directory.CreateDirectory(man);
            Directory.CreateDirectory(Path.Combine(data, "UnrealEngineLauncher"));
            var game = Path.Combine(Root, "DiscoC", "Epic Games", "Valdor");
            MakeGame(game, 25, 2);
            var j = game.Replace("\\", "\\\\");
            var item = Path.Combine(man, "ABC.item");
            File.WriteAllText(item, "{\"DisplayName\":\"Cronache di Valdor\",\"AppName\":\"Valdor\",\"InstallLocation\":\"" + j +
                "\",\"ManifestLocation\":\"" + j + "\\\\.egstore\",\"StagingLocation\":\"" + j + "\\\\.egstore\\\\bps\",\"InstallSize\":1000}");
            // un DLC: file suo, ma stessa cartella del gioco
            var dlc = Path.Combine(man, "DLC.item");
            File.WriteAllText(dlc, "{\"DisplayName\":\"Valdor - Pacchetto armi\",\"AppName\":\"ValdorArmi\",\"MainGameAppName\":\"Valdor\",\"InstallLocation\":\"" + j +
                "\",\"ManifestLocation\":\"" + j + "\\\\.egstore\",\"InstallSize\":10}");
            var dat = Path.Combine(data, "UnrealEngineLauncher", "LauncherInstalled.dat");
            var datText = "{\"InstallationList\":[{\"InstallLocation\":\"" + j + "\",\"AppName\":\"Valdor\"}]}";
            File.WriteAllText(dat, datText);
            ScanPaths.EpicDataOverride = data;

            var st = new AppState(); st.Settings.KeepBackup = true;   // queste prove controllano anche la copia di sicurezza
            var g = GameScanner.ScanAll(st, new List<DriveModel>()).Single(x => x.Launcher == Launcher.Epic);
            Check(g.Name == "Cronache di Valdor", "trova il gioco Epic (e mostra il gioco, non il suo DLC)");
            g.SizeBytes = GameScanner.FolderSize(g.InstallPath);
            var before = Snapshot(game);
            var other = Path.Combine(Root, "DiscoE");
            Directory.CreateDirectory(other);
            var o = new Mover(st).Move(g, FakeDrive(other), null, CancellationToken.None);
            var newGame = Path.Combine(other, "Epic Games", "Valdor");
            Check(o.Ok && SameFiles(before, Snapshot(newGame)), "spostamento riuscito " + (o.Error ?? ""));
            var itemText = File.ReadAllText(item);
            Check(itemText.Contains(newGame.Replace("\\", "\\\\")) && !itemText.Contains(j + "\""), "file .item aggiornato");
            Check(File.ReadAllText(dat).Contains(newGame.Replace("\\", "\\\\")), "LauncherInstalled.dat aggiornato");
            Check(File.ReadAllText(dlc).Contains(newGame.Replace("\\", "\\\\")), "anche il file del DLC punta alla nuova cartella");
            var g2 = GameScanner.ScanAll(st, new List<DriveModel>()).Single(x => x.Launcher == Launcher.Epic);
            Check(PathUtil.Same(g2.InstallPath, newGame), "Epic lo vede nel nuovo percorso");
            var err = new Mover(st).Undo(st.History[0]);
            Check(err == null && File.ReadAllText(dat) == datText && SameFiles(before, Snapshot(game)), "annullamento riuscito " + (err ?? ""));
            ScanPaths.EpicDataOverride = Path.Combine(Root, "nessuno");
            Mover.ForcedWorkers = 4;   // copia di più file insieme, come su SSD
        }

        static void TestManualAndJunction()
        {
            Console.WriteLine("Giochi senza launcher");
            var st = new AppState(); st.Settings.KeepBackup = true;   // queste prove controllano anche la copia di sicurezza
            var a = Path.Combine(Root, "DiscoC", "Giochi", "Tower Siege");
            var b = Path.Combine(Root, "DiscoC", "Giochi", "Fortezza Grigia");
            MakeGame(a, 15, 3); MakeGame(b, 15, 4);
            st.ManualGames.Add(new ManualGame { Id = "man:a", Name = "Tower Siege", Path = a });
            st.ManualGames.Add(new ManualGame { Id = "man:b", Name = "Fortezza Grigia", Path = b, UseJunction = true });
            var other = Path.Combine(Root, "DiscoF");
            Directory.CreateDirectory(other);
            var list = GameScanner.ScanAll(st, new List<DriveModel>());
            var ga = list.Single(x => x.Id == "man:a");
            var gb = list.Single(x => x.Id == "man:b");
            ga.SizeBytes = GameScanner.FolderSize(a); gb.SizeBytes = GameScanner.FolderSize(b);

            var beforeA = Snapshot(a);
            var o = new Mover(st).Move(ga, FakeDrive(other), null, CancellationToken.None);
            Check(o.Ok && !Directory.Exists(a) && SameFiles(beforeA, Snapshot(Path.Combine(other, "Giochi", "Tower Siege"))), "spostamento completo " + (o.Error ?? ""));

            var beforeB = Snapshot(b);
            o = new Mover(st).Move(gb, FakeDrive(other), null, CancellationToken.None);
            Check(o.Ok && SystemUtil.IsReparsePoint(b), "collegamento creato nel percorso originale " + (o.Error ?? ""));
            Check(SameFiles(beforeB, Snapshot(b)), "dal vecchio percorso si vedono ancora tutti i file");
            var err = new Mover(st).Undo(st.History[0]);
            Check(err == null && !SystemUtil.IsReparsePoint(b) && SameFiles(beforeB, Snapshot(b)), "annullamento con collegamento " + (err ?? ""));

            st.Settings.AllowJunction = false;
            Check(Checks.Blocked(gb, st.Settings) != null, "bloccato se i collegamenti sono disattivati");
        }

        static void TestFailures()
        {
            Console.WriteLine("Errori e sicurezza");
            var st = new AppState(); st.Settings.KeepBackup = true;   // queste prove controllano anche la copia di sicurezza
            var src = Path.Combine(Root, "DiscoC", "Giochi", "Pixel Harbor");
            MakeGame(src, 20, 5);
            st.ManualGames.Add(new ManualGame { Id = "man:p", Name = "Pixel Harbor", Path = src });
            var g = GameScanner.ScanAll(st, new List<DriveModel>()).Single(x => x.Id == "man:p");
            g.SizeBytes = GameScanner.FolderSize(src);
            var before = Snapshot(src);

            // annullato durante la copia
            var cts = new CancellationTokenSource();
            var prog = new SyncProgress(m => { if (m.Done > 0) cts.Cancel(); });
            var other = Path.Combine(Root, "DiscoG");
            Directory.CreateDirectory(other);
            var o = new Mover(st).Move(g, FakeDrive(other), prog, cts.Token);
            Check(o.Cancelled && SameFiles(before, Snapshot(src)), "annullato: originale intatto");
            Check(!Directory.Exists(Path.Combine(other, "Giochi", "Pixel Harbor")), "annullato: copia parziale tolta");

            // spazio insufficiente
            var small = FakeDrive(other); small.Free = g.SizeBytes; small.Total = g.SizeBytes * 2;
            Check(Checks.ForDrive(g, small) != null, "rifiuta un disco senza margine di spazio");
            o = new Mover(st).Move(g, small, null, CancellationToken.None);
            Check(!o.Ok && SameFiles(before, Snapshot(src)), "spazio insufficiente: originale intatto");

            // cartella di arrivo già piena
            var clash = Path.Combine(other, "Giochi", "Pixel Harbor");
            Directory.CreateDirectory(clash);
            File.WriteAllText(Path.Combine(clash, "altro.txt"), "non mio");
            o = new Mover(st).Move(g, FakeDrive(other), null, CancellationToken.None);
            Check(!o.Ok && File.Exists(Path.Combine(clash, "altro.txt")) && SameFiles(before, Snapshot(src)), "non sovrascrive una cartella esistente");
            Check(st.History.All(h => h.IsError), "gli errori finiscono in cronologia");

            var x = new Game { Launcher = Launcher.Xbox, InstallPath = @"C:\XboxGames\X" };
            Check(Checks.Blocked(x, st.Settings) != null, "Xbox bloccato con spiegazione");

            Check(Store.Load() != null && File.Exists(Path.Combine(Store.DataDir, "stato.json")), "stato salvato e riletto");
        }

        class SyncProgress : IProgress<MoveProgress>
        {
            readonly Action<MoveProgress> a;
            public SyncProgress(Action<MoveProgress> a) { this.a = a; }
            public void Report(MoveProgress v) => a(v);
        }

        static void TestAdvisor()
        {
            Console.WriteLine("Consigli");
            var now = new DateTime(2026, 12, 10, 12, 0, 0);
            var fast = new DriveModel { Letter = "C:", RootPath = @"C:\", Label = "Sistema", Total = 1000L << 30, Free = 400L << 30, Kind = DiskKind.NVMe, Format = "NTFS" };
            var slow = new DriveModel { Letter = "A:", RootPath = @"A:\", Label = "Disco", Total = 2000L << 30, Free = 1500L << 30, Kind = DiskKind.HDD, Format = "NTFS" };
            var full = new DriveModel { Letter = "B:", RootPath = @"B:\", Label = "Giochi", Total = 500L << 30, Free = 40L << 30, Kind = DiskKind.SSD, Format = "NTFS" };
            var drives = new List<DriveModel> { fast, slow, full };
            var recent = new Game { Id = "g1", Name = "Usato spesso", Launcher = Launcher.Steam, InstallPath = @"A:\SteamLibrary\steamapps\common\X", SizeBytes = 30L << 30, LastPlayed = now.AddDays(-1) };
            var idle = new Game { Id = "g2", Name = "Fermo", Launcher = Launcher.Steam, InstallPath = @"C:\Steam\steamapps\common\Y", SizeBytes = 50L << 30, LastPlayed = now.AddDays(-200) };
            var unknown = new Game { Id = "g3", Name = "Mai visto", Launcher = Launcher.Ea, InstallPath = @"C:\Giochi\Z", SizeBytes = 20L << 30, UseJunction = true };
            var s = new Settings();
            var tips = Advisor.Compute(new List<Game> { recent, idle, unknown }, drives, s, now);
            Check(tips.Any(t => t.Type == "fast" && t.Game == recent && t.To == fast), "gioco usato di recente sul disco lento: consiglia il disco veloce");
            Check(tips.Any(t => t.Type == "idle" && t.Game == idle && t.To == slow), "gioco fermo da 200 giorni sul disco veloce: consiglia quello lento");
            Check(tips.Any(t => t.Type == "full" && t.Drive == full), "disco con meno del 15% libero: avviso");
            Check(!tips.Any(t => t.Game == unknown), "nessun consiglio per un gioco di cui non so quando è stato aperto");
            Check(tips.First().Type == "full", "l'avviso del disco pieno viene per primo");
            s.IdleDays = 365;
            Check(!Advisor.Compute(new List<Game> { idle }, drives, s, now).Any(t => t.Type == "idle"), "con soglia di un anno, 200 giorni non è fermo");
            s.IgnoredTips.Add("fast-g1");
            Check(!Advisor.Compute(new List<Game> { recent }, drives, s, now).Any(t => t.Key == "fast-g1"), "\"Non mostrarlo più\" lo nasconde");
            var valorant = new Game { Name = "VALORANT", Launcher = Launcher.Riot, InstallPath = @"A:\Giochi\Riot Games\VALORANT\live", UseJunction = true };
            Check(Mover.TargetFor(valorant, fast) == @"C:\Giochi\VALORANT", "cartella dal nome generico (live): arriva col nome del gioco");
        }

        static void TestCleaner()
        {
            Console.WriteLine("Pulizia");
            var steam = Path.Combine(Root, "PuliziaSteam");
            var apps = Path.Combine(steam, "steamapps");
            Directory.CreateDirectory(Path.Combine(apps, "common", "Gioco Vivo"));
            File.WriteAllText(Path.Combine(apps, "common", "Gioco Vivo", "gioco.exe"), "x");
            File.WriteAllText(Path.Combine(apps, "appmanifest_100.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"100\"\n\t\"name\"\t\t\"Gioco Vivo\"\n\t\"installdir\"\t\t\"Gioco Vivo\"\n}\n");
            File.WriteAllText(Path.Combine(apps, "appmanifest_200.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"200\"\n\t\"name\"\t\t\"Gioco Fermo\"\n\t\"installdir\"\t\t\"Gioco Fermo\"\n}\n");
            Directory.CreateDirectory(Path.Combine(apps, "common", "Gioco Fermo"));
            File.WriteAllText(Path.Combine(apps, "common", "Gioco Fermo", "fermo.exe"), "x");
            File.WriteAllText(Path.Combine(apps, "libraryfolders.vdf"), "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + steam.Replace("\\", "\\\\") + "\"\n\t}\n}\n");
            void Junk(string rel, int kb) { var p = Path.Combine(apps, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllBytes(p, new byte[kb * 1024]); }
            Junk(@"downloading\999\pezzo.bin", 300);
            Junk(@"shadercache\100\cache.bin", 200);      // gioco aperto ieri: non si tocca
            Junk(@"shadercache\200\cache.bin", 200);      // gioco fermo da 3 mesi
            Junk(@"shadercache\555\cache.bin", 100);      // gioco disinstallato
            Junk(@"common\Vecchio\dati.pak", 1500);        // cartella rimasta
            Junk(@"common\Moddato\Mods\mio.mod", 1100);     // cartella rimasta con mod
            ScanPaths.SteamRootOverride = steam;
            var st = new AppState();
            var games = GameScanner.ScanAll(st, new List<DriveModel>());
            var now = DateTime.Now;
            games.Single(g => g.SteamAppId == "100").LastPlayed = now.AddDays(-1);
            games.Single(g => g.SteamAppId == "200").LastPlayed = now.AddDays(-90);
            var steps = new List<string>();
            var cats = Cleaner.Scan(games, steps.Add, now);
            CleanItem Find(string cat, string part) => cats.Single(c => c.Id == cat).Items.FirstOrDefault(i => i.Shown.Contains(part));
            Check(steps.Count == 4, "la ricerca passa per i 4 passaggi");
            var dl = Find("dl", "999");
            Check(dl != null && dl.Selected && !dl.Locked && dl.Title == "Gioco non più installato", "download interrotto di un gioco non installato: proposto");
            var shRecent = Find("sh", @"\100");
            Check(shRecent != null && shRecent.Locked && !shRecent.Selected, "cache shader di un gioco aperto ieri: non la tocco");
            var shOld = Find("sh", @"\200");
            Check(shOld != null && shOld.Selected && !shOld.Locked, "cache shader di un gioco fermo da 3 mesi: proposta");
            var shGone = Find("sh", @"\555");
            Check(shGone != null && shGone.Selected, "cache shader di un gioco disinstallato: proposta");
            var orOld = Find("or", "Vecchio");
            Check(orOld != null && !orOld.Selected && !orOld.Locked && orOld.ToRecycleBin, "cartella rimasta: proposta ma non spuntata, va nel Cestino");
            var orMod = Find("or", "Moddato");
            Check(orMod != null && orMod.Locked, "cartella rimasta con le mod: la lascio");
            Check(Find("or", "Gioco Vivo") == null && Find("or", "Gioco Fermo") == null, "le cartelle dei giochi installati non sono mai proposte");
            var errs = Cleaner.Clean(new[] { dl, shOld, shGone, shRecent }, null);
            Check(errs.Count == 0 && !Directory.Exists(Path.Combine(apps, "downloading", "999")) && !Directory.Exists(Path.Combine(apps, "shadercache", "200"))
                  && !Directory.Exists(Path.Combine(apps, "shadercache", "555")), "pulizia dei file spuntati riuscita");
            Check(Directory.Exists(Path.Combine(apps, "shadercache", "100")) && Directory.Exists(Path.Combine(apps, "common", "Gioco Vivo"))
                  && Directory.Exists(Path.Combine(apps, "common", "Vecchio")), "quello che non era spuntato o era bloccato è ancora lì");
            ScanPaths.SteamRootOverride = Path.Combine(Root, "nessuno");
        }

        static void TestEpicV2()
        {
            Console.WriteLine("Epic Games (nuovo launcher)");
            var data = Path.Combine(Root, "EpicNuovo");
            var v2 = Path.Combine(data, "eglv2");
            Directory.CreateDirectory(Path.Combine(v2, "cache", "prod"));
            var game = Path.Combine(Root, "DiscoC", "Giochi", "Fabbrica");
            MakeGame(game, 20, 2);
            var vecchia = Path.Combine(Root, "DiscoC", "Giochi", "FabbricaVecchia");
            string J(string p) => p.Replace("\\", "\\\\");
            var lines = new[]
            {
                "{\"version\":1,\"entries\":4}",
                "{\"installationId\":\"AAA\",\"complete\":true,\"dir\":\"" + J(vecchia) + "\",\"namespace\":\"crab\",\"itemId\":\"it1\",\"artifactId\":\"CrabEA\"}",
                "{\"installationId\":\"AAA\",\"complete\":true,\"dir\":\"" + J(game) + "\",\"namespace\":\"crab\",\"itemId\":\"it1\",\"artifactId\":\"CrabEA\"}",
                "{\"installationId\":\"BBB\",\"complete\":true,\"dir\":\"" + J(game) + "\",\"namespace\":\"crab\",\"itemId\":\"it2\",\"artifactId\":\"Extra\",\"parentInstallationId\":\"AAA\"}",
                "{\"installationId\":\"CCC\",\"complete\":false,\"dir\":\"" + J(Path.Combine(Root, "DiscoC")) + "\",\"namespace\":\"x\",\"itemId\":\"it3\",\"artifactId\":\"Mezzo\"}",
            };
            File.WriteAllText(Path.Combine(v2, "installations.jsonl"), string.Join("\n", lines) + "\n");
            File.WriteAllText(Path.Combine(v2, "cache", "prod", "catalog-cache.json"), "{\"items\":{\"it1\":{\"item\":{\"id\":\"it1\",\"title\":\"Fabbrica Galattica\"}}}}");
            File.WriteAllText(Path.Combine(v2, "last-played.json"), "{\"acc\":{\"crab:it1:CrabEA\":\"2026-11-01T10:00:00.000+00:00\"}}");
            ScanPaths.EpicDataOverride = data;
            var st = new AppState();
            var found = GameScanner.ScanAll(st, new List<DriveModel>()).Where(x => x.Launcher == Launcher.Epic).ToList();
            Check(found.Count == 1, "trova un solo gioco (niente contenuti aggiuntivi né installazioni a metà)");
            var g = found.FirstOrDefault();
            Check(g != null && g.Name == "Fabbrica Galattica" && PathUtil.Same(g.InstallPath, game), "nome dal catalogo e cartella dall'ultima riga del registro");
            Check(g != null && g.LastPlayed?.Date == new DateTime(2026, 11, 1), "ultima volta giocato letta da Epic");
            Check(g != null && g.UseJunction, "si sposta lasciando un collegamento");
            if (g != null)
            {
                g.SizeBytes = GameScanner.FolderSize(g.InstallPath);
                var before = Snapshot(game);
                var other = Path.Combine(Root, "DiscoEpicNuovo");
                Directory.CreateDirectory(other);
                var o = new Mover(st).Move(g, FakeDrive(other), null, CancellationToken.None);
                var moved = Path.Combine(other, "Epic Games", "Fabbrica");
                Check(o.Ok && SameFiles(before, Snapshot(moved)) && SystemUtil.IsReparsePoint(game) && SameFiles(before, Snapshot(game)),
                      "spostato, e il vecchio percorso porta ancora ai file " + (o.Error ?? ""));
                var err = new Mover(st).Undo(st.History[0]);
                Check(err == null && !SystemUtil.IsReparsePoint(game) && SameFiles(before, Snapshot(game)), "annullamento riuscito " + (err ?? ""));
            }
            ScanPaths.EpicDataOverride = Path.Combine(Root, "nessuno");
        }
    }
}
