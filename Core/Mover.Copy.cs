using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpostaGiochi.Core
{
    // Copia e verifica dei file.
    public partial class Mover
    {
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
                var h = FastCopy.CopyFile(from, to, f.Length, f.Created, f.Written, tk, len =>
                {
                    Interlocked.Add(ref done, len);
                    report();
                }, out var copied);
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
    }
}
