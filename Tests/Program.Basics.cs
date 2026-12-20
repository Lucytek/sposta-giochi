using System;
using System.IO;
using System.Linq;
using System.Threading;
using SpostaGiochi.Core;

namespace SpostaGiochi.Test
{
    // Impronte, copia adattiva, salvataggio, percorsi e file di Steam.
    static partial class Program
    {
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
                while (off < data.Length)
                {
                    var n = Math.Min(rnd.Next(1, 200), data.Length - off);
                    h.Append(data, off, n);
                    off += n;
                }
                same &= h.Digest() == whole;
            }
            Check(same, "a pezzi di misura casuale dà lo stesso risultato");
            data[50_000] ^= 1;
            Check(XxHash64.Of(data) != whole, "un solo bit cambiato cambia l'impronta");

            Console.WriteLine("Copia adattiva");
            var hits = new int[3000]; long units = 0;
            FastCopy.ForEach(hits.Length, new CopyPlan { Start = 1, Candidates = new[] { 1, 2, 4 } }, CancellationToken.None,
                i =>
                {
                    Thread.Sleep(5);
                    Interlocked.Increment(ref hits[i]);
                    Interlocked.Add(ref units, 1000);
                },
                () => Interlocked.Read(ref units));
            Check(hits.All(x => x == 1), "ogni file viene copiato una volta sola mentre cambia il numero di file insieme");
            Check(FastCopy.LastChosen > 1, "con lavoro che si divide bene sceglie più file insieme (" + FastCopy.LastChosen + ")");
            var gate = new object();
            var serial = new int[2000];
            long u2 = 0;
            FastCopy.ForEach(serial.Length, new CopyPlan { Start = 1, Candidates = new[] { 1, 2, 4 } }, CancellationToken.None,
                i =>
                {
                    lock (gate) Thread.Sleep(3);
                    serial[i]++;
                    Interlocked.Add(ref u2, 1000);
                },
                () => Interlocked.Read(ref u2));
            Check(FastCopy.LastChosen == 1, "se più file insieme non aiuta resta a uno (" + FastCopy.LastChosen + ")");
            bool stopped = false;
            try
            {
                FastCopy.ForEach(500, CopyPlan.Fixed(4), CancellationToken.None, i => { if (i == 100) throw new MoveException("prova"); });
            }
            catch (MoveException) { stopped = true; }
            Check(stopped, "un errore su un file ferma tutto e arriva al programma");
            // al primo errore anche i file già in copia negli altri thread si fermano subito
            int interrupted = 0, finished = 0;
            try
            {
                FastCopy.ForEach(8, CopyPlan.Fixed(4), CancellationToken.None, (i, tk) =>
                {
                    if (i == 0) { Thread.Sleep(100); throw new MoveException("disco pieno"); }
                    for (int k = 0; k < 100; k++)
                    {
                        if (tk.IsCancellationRequested) { Interlocked.Increment(ref interrupted); tk.ThrowIfCancellationRequested(); }
                        Thread.Sleep(20);
                    }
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
            var s = Store.Load();
            s.Settings.KeepBackup = true;
            Store.Save(s);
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
    }
}
