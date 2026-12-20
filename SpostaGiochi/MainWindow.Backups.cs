using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Pagina Copie di sicurezza.
    public partial class MainWindow
    {
        UIElement BackupsView()
        {
            var p = new StackPanel { Margin = new Thickness(28, 20, 28, 20) };
            var total = st.Backups.Sum(b => b.SizeBytes);
            var head = new DockPanel();
            if (st.Backups.Count > 1)
            {
                var all = B(confirmKey == "all" ? "Conferma: elimina tutte" : "Elimina tutte", () => _ = DeleteBackups(st.Backups.ToList(), "all"), false, confirmKey == "all");
                DockPanel.SetDock(all, Dock.Right); head.Children.Add(all);
            }
            head.Children.Add(T("Copie di sicurezza", 22, true));
            p.Children.Add(head);
            p.Children.Add(T(st.Backups.Count == 0 ? "Nessuna copia di sicurezza."
                : (st.Backups.Count == 1 ? "Una copia occupa " : st.Backups.Count + " copie occupano ") + PathUtil.Size(total) + ". Ognuna viene cancellata da sola al primo avvio riuscito del suo gioco; finché esiste, lo spostamento si può annullare dalla Cronologia.", 13, false, Muted).M(0, 2, 0, 14));
            if (autoNotice != null) p.Children.Add(Notice("Copia di sicurezza cancellata", autoNotice, false).M(0, 0, 0, 14));
            foreach (var b in st.Backups.ToList())
            {
                var key = "bk:" + b.HistoryId;
                var del = autoDeleting.Contains(b.HistoryId) ? (FrameworkElement)T("Il gioco è partito: la cancello…", 12.5, false, Muted)
                    : B(confirmKey == key ? "Conferma: elimina" : "Il gioco funziona: elimina", () => _ = DeleteBackups(new List<BackupEntry> { b }, key), false, confirmKey == key);
                del.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(del, Dock.Right);
                var dp = new DockPanel();
                dp.Children.Add(del);
                dp.Children.Add(Col(T(b.GameName, 14.5, true), T(b.BackupPath, 12.5, false, Muted),
                    T(PathUtil.Size(b.SizeBytes) + " · " + PathUtil.Date(b.Date) + (Directory.Exists(b.BackupPath) ? "" : " · cartella non più presente"), 12.5, false, Muted)));
                p.Children.Add(Card(dp, null, null, 14));
            }
            return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        async Task DeleteBackups(List<BackupEntry> list, string key)
        {
            if (busy) return;
            if (!Confirmed(key)) return;
            busy = true;
            while (checkingLaunches) await Task.Delay(200);
            // quelle che il controllo automatico sta già cancellando non le tocco una seconda volta
            list = list.Where(b => st.Backups.Contains(b) && !autoDeleting.Contains(b.HistoryId)).ToList();
            if (list.Count == 0)
            {
                busy = false;
                Render();
                return;
            }
            RenderNav();
            var view = new DeleteView(list);
            ShowMain(view.Root);
            var errors = new List<string>();
            long filesTotal = 0;
            try
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var b = list[i];
                    view.Start(i);
                    long bytes = 0; var lastPost = DateTime.MinValue;
                    Action<long, string> onFile = (len, path) =>
                    {
                        bytes += len; filesTotal++;
                        var now = DateTime.UtcNow;
                        if ((now - lastPost).TotalMilliseconds < 80) return;   // non intaso l'interfaccia
                        lastPost = now;
                        long by = bytes, fi = filesTotal;
                        var p = path.StartsWith(@"\\?\UNC\") ? @"\\" + path.Substring(8) : path.StartsWith(@"\\?\") ? path.Substring(4) : path;
                        var rel = p.StartsWith(b.BackupPath, StringComparison.OrdinalIgnoreCase) ? p.Substring(b.BackupPath.Length).TrimStart('\\') : p;
                        Dispatcher.BeginInvoke(new Action(() => view.Report(by, fi, rel)));
                    };
                    string err;
                    try { err = await Task.Run(() => new Mover(st).DeleteBackup(b, onFile)); }
                    catch (Exception ex) { err = ex.Message; }
                    view.Report(bytes, filesTotal, "");
                    view.Done(i, err == null);
                    if (err != null) errors.Add(b.GameName + ": " + err);
                }
            }
            finally { view.Stop(); }
            await Task.Delay(600);   // mostro per un attimo il 100%
            if (EndBusy()) return;
            if (errors.Count > 0) MessageBox.Show(string.Join("\n", errors), "Sposta giochi", MessageBoxButton.OK, MessageBoxImage.Warning);
            drives = await Task.Run(() => SystemUtil.GetDrives());
            Render();
        }
    }
}
