using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Pannello di destra: dettaglio del gioco o della coda e scelta del disco.
    public partial class MainWindow
    {
        void RenderDet()
        {
            RenderDetCore();
            if (view == "libera") RenderDisks();
        }

        void RenderDetCore()
        {
            if (detHost == null) return;
            if (doneView != null) { detHost.Content = doneView; return; }
            var sel = games.Where(x => picked.Contains(x.Id)).ToList();
            if (sel.Count == 0)
            {
                detHost.Content = Card(Col(T("Scegli un gioco", 16, true), T(view == "libera" ? "Spunta uno o più giochi per vedere dove spostarli e quanto spazio liberi." : "Clicca un gioco per vederne i dettagli, oppure spunta più giochi per spostarli insieme.", 13.5, false, Muted).M(0, 6, 0, 0)), null, null, 22);
                return;
            }
            var p = new StackPanel();
            if (sel.Count == 1) SingleHeader(p, sel[0]);
            else QueueHeader(p, sel);

            var movable = sel.Where(Movable).ToList();
            if (movable.Count == 0) { detHost.Content = p; return; }

            p.Children.Add(T("Sposta su", 14, true).M(0, 6, 0, 8));
            foreach (var d in drives.OrderBy(x => x.Letter)) p.Children.Add(DriveCard(d, movable));
            var target = drives.FirstOrDefault(d => d.Letter == dest);
            var canGo = target != null && movable.Any(g => Checks.ForDrive(g, target) == null);
            var nGo = target == null ? 0 : movable.Count(g => Checks.ForDrive(g, target) == null);
            var go = B(target == null ? "Scegli il disco di destinazione" : view == "libera" ? "Sposta " + (nGo == 1 ? "1 gioco" : nGo + " giochi") + " su " + target.Letter : "Sposta su " + target.Letter, () => _ = StartMove(), true);
            go.IsEnabled = canGo;
            p.Children.Add(Row(go, B("Annulla selezione", () =>
            {
                picked.Clear();
                dest = null;
                Render();
            })).M(0, 6, 0, 0));
            if (target != null && target.IsRemovable)
                p.Children.Add(Notice("Disco esterno", "Se scolleghi questo disco, i giochi spostati qui non si avvieranno finché non lo ricolleghi.", false).M(0, 12, 0, 0));
            detHost.Content = p;
        }

        void SingleHeader(StackPanel p, Game g)
        {
            var from = DriveOf(g);
            p.Children.Add(Card(Col(
                T(g.Name, 20, true),
                T(g.LauncherName, 13, false, Muted).M(0, 2, 0, 10),
                Info("Percorso", g.InstallPath),
                Info("Dimensione", PathUtil.Size(g.SizeBytes)),
                Info("Disco", g.Drive + (from != null ? " · " + from.KindName + " · " + PathUtil.Size(from.Free) + " liberi" : "")),
                Info("Ultima volta giocato", g.LastPlayed.HasValue ? PathUtil.Date(g.LastPlayed.Value) : "—"),
                Mover.LauncherProcess(g.Launcher) is var lp && lp != null && st.Settings.CloseLaunchers && view == "giochi"
                    ? Info("Launcher", lp.Value.label + " viene chiuso durante lo spostamento") : new Border())));
            // come viene spostato il gioco di questo launcher
            var ln = g.LauncherName;
            if (view == "giochi" && g.Launcher != Launcher.Xbox)
            {
                var upd = !g.UseJunction && g.Launcher != Launcher.Manuale;
                var how = upd
                    ? Card(Col(T("✓ Aggiorno " + ln + " da solo", 13.5, true, Ok), T("Dopo lo spostamento " + ln + " trova il gioco nella nuova cartella, senza riscaricare nulla.", 13, false, Ink).M(0, 3, 0, 0)), OkSoft, null, 12)
                    : g.UseJunction
                    ? Card(Col(T("🔗 Sposto e lascio un collegamento", 13.5, true, Warn),
                        T((g.Launcher == Launcher.Manuale ? "Questo gioco cerca i file sempre nello stesso percorso." : ln + " non permette di cambiare la cartella di un gioco dall'esterno.")
                          + " Sposto il gioco e nel vecchio percorso lascio un collegamento alla nuova cartella: " + (g.Launcher == Launcher.Manuale ? "il gioco" : ln)
                          + " continua a trovarlo lì. Il disco di arrivo deve restare collegato, e il collegamento non va cancellato.", 13, false, Ink).M(0, 3, 0, 0)), WarnSoft, WarnLine, 12)
                    : Card(Col(T("✓ Aggiorno registro e collegamenti", 13.5, true, Ok), T("Dopo lo spostamento aggiorno le voci di Windows e i collegamenti sul desktop e nel menu Start.", 13, false, Ink).M(0, 3, 0, 0)), OkSoft, null, 12);
                p.Children.Add(how.M(0, 10, 0, 0));
            }
            var iss = Issue(g);
            if (iss.level == null) return;
            // l'avviso del collegamento è già spiegato nel riquadro qui sopra
            if (iss.level == "warn" && g.UseJunction && view == "giochi") return;
            var box = Notice(iss.level == "bad" ? "Non si può spostare" : "Da sapere", iss.reason, iss.level == "bad");
            var acts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            if (g.IsRunning) acts.Children.Add(B("L'ho chiuso", () => _ = RefreshRunning()));
            if (g.Launcher == Launcher.Xbox) acts.Children.Add(B("Apri l'app Xbox", () => SystemUtil.StartAsUser("xbox:")));
            if (g.UseJunction && !st.Settings.AllowJunction) acts.Children.Add(B("Apri impostazioni", () =>
            {
                picked.Clear();
                view = "impostazioni";
                Render();
            }));
            if (acts.Children.Count > 0) ((StackPanel)((Border)box).Child).Children.Add(acts);
            p.Children.Add(box);
        }

        void QueueHeader(StackPanel p, List<Game> sel)
        {
            var ok = sel.Where(Movable).ToList();
            var skip = sel.Where(x => !Movable(x)).ToList();
            var list = new StackPanel();
            foreach (var g in sel)
            {
                var x = B("✕", () => { picked.Remove(g.Id); Render(); });
                x.Padding = new Thickness(8, 2, 8, 2);
                DockPanel.SetDock(x, Dock.Right);
                var size = T(PathUtil.Size(g.SizeBytes), 13, false, Muted, false).M(0, 0, 10, 0);
                DockPanel.SetDock(size, Dock.Right);
                var dp = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                dp.Children.Add(x); dp.Children.Add(size);
                dp.Children.Add(T(g.Name + (Movable(g) ? "" : " — verrà saltato"), 13.5, false, Movable(g) ? Ink : Muted, false));
                list.Children.Add(dp);
            }
            p.Children.Add(Card(Col(T("Coda: " + sel.Count + " giochi", 20, true),
                T(PathUtil.Size(ok.Sum(x => Math.Max(0, x.SizeBytes))) + " da spostare, uno dopo l'altro", 13, false, Muted).M(0, 2, 0, 10), list)));
            if (skip.Count > 0)
                p.Children.Add(Notice(skip.Count == 1 ? "1 gioco verrà saltato" : skip.Count + " giochi verranno saltati",
                    string.Join("\n", skip.Select(x => x.Name + ": " + Issue(x).reason)), false));
        }

        static UIElement Info(string k, string v)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(T(k, 13, false, Muted));
            var t = T(v, 13);
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            return g;
        }

        UIElement DriveCard(DriveModel d, List<Game> movable)
        {
            var reasons = movable.Select(g => Checks.ForDrive(g, d)).ToList();
            var fits = movable.Where((g, i) => reasons[i] == null).ToList();
            var usable = fits.Count > 0;
            var on = dest == d.Letter && usable;
            var need = fits.Sum(g => Math.Max(0, g.SizeBytes));
            var after = d.Free - need;

            var head = new DockPanel();
            var spd = T(d.KindName + (d.IsRemovable ? " · esterno" : ""), 12.5, false, Muted, false);
            DockPanel.SetDock(spd, Dock.Right); head.Children.Add(spd);
            head.Children.Add(T(d.Letter + "  " + d.Label, 14.5, true, Ink, false));
            var used = d.Total > 0 ? 1 - (double)d.Free / d.Total : 0;
            var col = Col(head, Bar(used), T(PathUtil.Size(d.Free) + " liberi su " + PathUtil.Size(d.Total), 12.5, false, Muted));
            if (usable)
            {
                double secs = 0;
                foreach (var g in fits) secs += Checks.EstimateSeconds(Math.Max(0, g.SizeBytes), DriveOf(g), d) * (st.Settings.Verify ? 2 : 1);
                col.Children.Add(T("Dopo: " + PathUtil.Size(after) + " liberi · circa " + PathUtil.Duration(secs), 12.5, false, Ok).M(0, 4, 0, 0));
                if (fits.Count < movable.Count)
                    col.Children.Add(T((movable.Count - fits.Count) + " giochi non ci stanno o sono già qui e verranno saltati.", 12.5, false, Warn).M(0, 2, 0, 0));
            }
            else
            {
                var why = movable.Count == 1 ? reasons[0] : "Nessun gioco della coda si può spostare qui.";
                col.Children.Add(T(why, 12.5, false, Bad).M(0, 4, 0, 0));
            }
            var b = new Border
            {
                Child = col, Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(10),
                Background = on ? AccentSoft : Surface, BorderBrush = on ? Accent : Line,
                BorderThickness = new Thickness(on ? 2 : 1), Margin = new Thickness(0, 0, 0, 8),
                Opacity = usable ? 1 : 0.6, Cursor = usable ? Cursors.Hand : Cursors.No,
            };
            b.MouseLeftButtonUp += (s, e) =>
            {
                if (!usable || busy) return;
                dest = d.Letter;
                RenderDet();
            };
            return b;
        }
    }
}
