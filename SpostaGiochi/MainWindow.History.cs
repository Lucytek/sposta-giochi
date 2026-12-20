using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Pagina Cronologia e annullamento di uno spostamento.
    public partial class MainWindow
    {
        UIElement HistoryView()
        {
            var p = new StackPanel { Margin = new Thickness(28, 20, 28, 20) };
            p.Children.Add(T("Cronologia", 22, true));
            p.Children.Add(T("Ogni spostamento fatto. Puoi riportare indietro un gioco finché la sua copia di sicurezza esiste (o se c'è spazio per ricopiarlo).", 13, false, Muted).M(0, 2, 0, 14));
            if (st.History.Count == 0) p.Children.Add(T("Nessuno spostamento ancora.", 13.5, false, Muted));
            foreach (var e in st.History)
            {
                var info = Col(
                    Row(T(e.GameName, 14.5, true, Ink, false), e.IsError ? Pill(e.Result, Bad, BadSoft) : e.Undone ? Pill("Annullato", Muted, Side) : Pill(e.Result, Ok, OkSoft)),
                    T(e.Date.ToString("dd/MM/yyyy HH:mm") + " · " + e.Launcher + " · " + PathUtil.Size(e.SizeBytes), 12.5, false, Muted),
                    T(e.FromPath + "  →  " + (e.ToPath ?? "—"), 12.5, false, Ink));
                if (e.IsError && !string.IsNullOrEmpty(e.Error)) info.Children.Add(T(e.Error, 12.5, false, Bad));
                var dp = new DockPanel();
                if (!e.IsError && !e.Undone)
                {
                    var key = "undo:" + e.Id;
                    var ub = B(confirmKey == key ? "Conferma: riporta indietro" : "Annulla spostamento", () => _ = UndoEntry(e, key), false, confirmKey == key);
                    ub.VerticalAlignment = VerticalAlignment.Center;
                    DockPanel.SetDock(ub, Dock.Right);
                    dp.Children.Add(ub);
                }
                dp.Children.Add(info);
                p.Children.Add(Card(dp, null, null, 14));
            }
            return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        async Task UndoEntry(HistoryEntry e, string key)
        {
            if (busy) return;
            if (!Confirmed(key)) return;
            if (autoDeleting.Contains(e.Id))
            {
                MessageBox.Show("Sto cancellando la copia di sicurezza di questo gioco: riprova tra qualche secondo.");
                return;
            }
            busy = true;
            string err;
            try
            {
                while (checkingLaunches) await Task.Delay(200);
                var running = await Task.Run(() => SystemUtil.RunningExePaths());
                if (SystemUtil.AnyRunningUnder(running, e.ToPath))
                {
                    busy = false;
                    MessageBox.Show("Il gioco è aperto: chiudilo prima.");
                    Render();
                    return;
                }
                ShowMain(Col(T("Riporto " + e.GameName + " sul disco " + PathUtil.DriveOf(e.FromPath) + "…", 16, true)).M(28, 28, 28, 28));
                err = await Task.Run(() => new Mover(st).Undo(e));
            }
            catch (Exception ex) { err = ex.Message; }
            if (EndBusy()) return;
            MessageBox.Show(err ?? e.GameName + " è tornato sul disco " + PathUtil.DriveOf(e.FromPath) + ".", "Sposta giochi",
                MessageBoxButton.OK, err == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
            await Reload();
            view = "cronologia"; Render();
        }
    }
}
