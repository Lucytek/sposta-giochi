using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpostaGiochi.Core
{
    // Annullamento di uno spostamento e copie di sicurezza.
    public partial class Mover
    {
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
