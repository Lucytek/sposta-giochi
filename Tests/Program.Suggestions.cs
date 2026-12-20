using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpostaGiochi.Core;

namespace SpostaGiochi.Test
{
    // Consigli e pulizia.
    static partial class Program
    {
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
            void Junk(string rel, int kb)
            {
                var p = Path.Combine(apps, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.WriteAllBytes(p, new byte[kb * 1024]);
            }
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
    }
}
