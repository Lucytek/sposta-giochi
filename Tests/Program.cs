using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SpostaGiochi.Core;

namespace SpostaGiochi.Test
{
    /// <summary>
    /// Prove dello spostamento su cartelle create apposta in %TEMP%\SpostaGiochiTest.
    /// La "sorgente" e la "destinazione" sono due cartelle sullo stesso disco che fanno finta di essere due dischi.
    /// </summary>
    static partial class Program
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
    }
}
