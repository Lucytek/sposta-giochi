using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SpostaGiochi.Core;

namespace SpostaGiochi.Test
{
    // Spostamenti e annullamenti completi, launcher per launcher, ed errori.
    static partial class Program
    {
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
            foreach (var f in Directory.GetFiles(o.Backup.BackupPath, "*", SearchOption.AllDirectories).Take(10))
            {
                File.SetAttributes(f, FileAttributes.Normal);
                File.Delete(f);
            }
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
            var small = FakeDrive(other);
            small.Free = g.SizeBytes;
            small.Total = g.SizeBytes * 2;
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
    }
}
