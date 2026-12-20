using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Pagina Pulizia: ricerca e cancellazione dei file inutili.
    public partial class MainWindow
    {
        string pState = "start";           // start, busy, res
        List<CleanCategory> cats;
        readonly HashSet<string> openCats = new HashSet<string>();
        string pMsg; bool pMsgBad;
        long pFreedToday;
        TextBlock pBusyText;
        double pOffset;

        static string Gb(long b) => PathUtil.Size(b);
        static IEnumerable<CleanItem> Chosen(CleanCategory c) => c.Items.Where(i => i.Selected && !i.Locked);

        UIElement PuliziaView()
        {
            var p = new StackPanel { Margin = new Thickness(28, 20, 28, 20) };
            p.Children.Add(T("Pulizia", 22, true));
            p.Children.Add(T("Cerca i file che i giochi lasciano in giro e che non servono più. Propongo solo cose che si ricreano da sole o che non servono più a nessun programma installato.", 13, false, Muted).M(0, 2, 0, 16));

            if (pState == "start")
            {
                var c = Col(T("🧹", 40, false, Ink, false),
                    T("Controllo download interrotti, cache degli shader dei giochi che non apri da più di un mese, rapporti di errore e cartelle di giochi disinstallati, su tutti i dischi.", 13.5, false, Muted).M(0, 8, 0, 14),
                    B("Cerca file inutili", () => _ = ScanClean(), true));
                foreach (FrameworkElement x in c.Children)
                {
                    x.HorizontalAlignment = HorizontalAlignment.Center;
                    if (x is TextBlock tb) { tb.TextAlignment = TextAlignment.Center; tb.MaxWidth = 520; }
                }
                p.Children.Add(Card(c, null, null, 32));
                return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            }
            if (pState == "busy")
            {
                pBusyText = T("Cerco…", 13.5, false, Muted);
                pBusyText.HorizontalAlignment = HorizontalAlignment.Center; pBusyText.TextAlignment = TextAlignment.Center;
                var spin = new ProgressBar { IsIndeterminate = true, Height = 6, Width = 260, Foreground = Accent, Background = Side, BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 14) };
                p.Children.Add(Card(Col(spin, pBusyText), null, null, 32));
                return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            }

            // risultati
            if (pMsg != null) p.Children.Add(T(pMsg, 13.5, true, pMsgBad ? Bad : Ok).M(0, 0, 0, 12));
            var vis = cats.Where(c => c.Items.Count > 0).ToList();
            if (vis.Count == 0) p.Children.Add(Card(T("Tutto pulito: non ho trovato file inutili.", 13.5, false, Muted), null, null, 22));
            foreach (var c in vis) p.Children.Add(CategoryCard(c));

            var all = cats.SelectMany(c => c.Items).ToList();
            long can = all.Where(i => !i.Locked).Sum(i => i.Bytes), kept = all.Where(i => i.Locked).Sum(i => i.Bytes), chosen = cats.SelectMany(Chosen).Sum(i => i.Bytes);
            var sumT = new TextBlock { FontSize = 13.5, Foreground = Ink, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (can > 0)
            {
                sumT.Inlines.Add("Si possono pulire ");
                sumT.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run(Gb(can))));
                sumT.Inlines.Add(" · spuntati ");
                sumT.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run(Gb(chosen))));
                if (kept > 0) sumT.Inlines.Add("\n" + Gb(kept) + " lasciati per sicurezza");
            }
            else if (kept > 0) sumT.Text = "Niente da pulire · " + Gb(kept) + " lasciati per sicurezza";
            var btns = Row(B("Cerca di nuovo", () => { pMsg = null; _ = ScanClean(); }));
            if (can > 0)
            {
                var armed = confirmKey == "pulizia";
                var go = B(armed ? "Conferma: pulisci " + Gb(chosen) : "Pulisci " + Gb(chosen), () => { if (Confirmed("pulizia")) _ = RunClean(); }, !armed, armed);
                go.IsEnabled = chosen > 0;
                btns.Children.Add(go.M(8, 0, 0, 0));
            }
            DockPanel.SetDock(btns, Dock.Right);
            var sum = new DockPanel();
            sum.Children.Add(btns);
            sum.Children.Add(sumT);
            p.Children.Add(Card(sum, null, null, 14).M(0, 6, 0, 0));

            var sv = new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var restore = pOffset; var restored = false;
            sv.Loaded += (s, e) => { sv.ScrollToVerticalOffset(restore); restored = true; };
            sv.ScrollChanged += (s, e) => { if (restored) pOffset = sv.VerticalOffset; };
            return sv;
        }

        UIElement CategoryCard(CleanCategory c)
        {
            var free = c.Items.Where(i => !i.Locked).ToList();
            var ex = c.Items.Count - free.Count;
            var cb = new CheckBox { IsChecked = Chosen(c).Any(), IsEnabled = free.Count > 0 && !busy, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 12, 0) };
            cb.Click += (s, e) =>
            {
                foreach (var i in free) i.Selected = cb.IsChecked == true;
                confirmKey = null;
                Render();
            };
            var title = Row(T(c.Title, 14.5, true, Ink, false));
            if (c.CheckFirst) title.Children.Add(Pill("Controlla prima", Warn, WarnSoft).M(8, 0, 0, 0));
            var mid = Col(title, T(c.Description, 12.5, false, Muted).M(0, 2, 0, 0));
            if (ex > 0) mid.Children.Add(T(ex + (ex == 1 ? " elemento lasciato" : " elementi lasciati") + " per sicurezza: apri l'elenco per vedere perché.", 12.5, false, Warn).M(0, 2, 0, 0));
            var size = Col(T(Gb(Chosen(c).Sum(i => i.Bytes)), 14, true, Ink, false), T("di " + Gb(c.Items.Sum(i => i.Bytes)), 12, false, Muted, false));
            foreach (FrameworkElement x in size.Children) x.HorizontalAlignment = HorizontalAlignment.Right;
            var open = openCats.Contains(c.Id);
            var exp = B(open ? "⌃" : "⌄", () => { if (!openCats.Remove(c.Id)) openCats.Add(c.Id); Render(); });
            exp.ToolTip = open ? "Nascondi dettagli" : "Mostra dettagli";
            exp.Padding = new Thickness(10, 2, 10, 2);
            exp.VerticalAlignment = VerticalAlignment.Top;
            var hd = new DockPanel();
            DockPanel.SetDock(cb, Dock.Left);
            DockPanel.SetDock(exp, Dock.Right);
            DockPanel.SetDock(size, Dock.Right);
            hd.Children.Add(cb);
            hd.Children.Add(exp);
            hd.Children.Add(size.M(12, 0, 12, 0));
            hd.Children.Add(mid);
            var body = Col(hd);
            if (open)
                foreach (var it in c.Items)
                {
                    var icb = new CheckBox { IsChecked = it.Selected && !it.Locked, IsEnabled = !it.Locked && !busy, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
                    var item = it;
                    icb.Click += (s, e) =>
                    {
                        item.Selected = icb.IsChecked == true;
                        confirmKey = null;
                        Render();
                    };
                    var t = Row(T(it.Title, 13.5, false, Ink, false));
                    if (it.Locked) t.Children.Add(Pill("Non la tocco", Warn, WarnSoft).M(8, 0, 0, 0));
                    var path = T(it.Shown, 12, false, Muted); path.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    var col = Col(t, path.M(0, 2, 0, 0));
                    if (it.Why != null) col.Children.Add(T(it.Why, 12.5, false, it.Locked ? Warn : Muted).M(0, 2, 0, 0));
                    if (it.OpenPath != null)
                    {
                        var op = it.OpenPath;
                        var ob = B("Apri cartella", () =>
                        {
                            try { System.Diagnostics.Process.Start("explorer.exe", "\"" + op + "\"")?.Dispose(); } catch { }
                        });
                        ob.HorizontalAlignment = HorizontalAlignment.Left; ob.Padding = new Thickness(10, 2, 10, 2);
                        col.Children.Add(ob.M(0, 4, 0, 0));
                    }
                    var sz = T(Gb(it.Bytes), 13, false, Ink, false);
                    var row = new DockPanel { Margin = new Thickness(28, 10, 0, 0), Opacity = it.Locked ? 0.7 : 1 };
                    DockPanel.SetDock(icb, Dock.Left); DockPanel.SetDock(sz, Dock.Right);
                    row.Children.Add(icb);
                    row.Children.Add(sz);
                    row.Children.Add(col);
                    body.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 10, 0, 0), Child = row });
                }
            return Card(body, null, c.CheckFirst ? WarnLine : null, 16).M(0, 0, 0, 10);
        }

        async Task ScanClean()
        {
            if (busy) return;
            pState = "busy";
            confirmKey = null;
            Render();
            var list = games.ToList();
            List<CleanCategory> found;
            try
            {
                found = await Task.Run(() => Cleaner.Scan(list, s => Dispatcher.BeginInvoke(new Action(() => { if (pBusyText != null) pBusyText.Text = s; })), DateTime.Now));
            }
            catch (Exception ex)
            {
                found = new List<CleanCategory>();
                pMsg = "Ricerca non riuscita: " + ex.Message;
                pMsgBad = true;
            }
            cats = found;
            pState = "res";
            pOffset = 0;
            if (view == "pulizia") Render();
        }

        async Task RunClean()
        {
            if (busy || cats == null) return;
            var chosen = cats.Where(c => Chosen(c).Any()).Select(c => (c, items: Chosen(c).ToList())).ToList();
            long total = chosen.Sum(x => x.items.Sum(i => i.Bytes));
            if (total <= 0) return;
            busy = true; RenderNav();

            // schermata di avanzamento, come per gli spostamenti
            var pct = T("0%", 40, true);
            var bar = Bar(0);
            var cur = T("", 12.5, false, Muted, false); cur.TextTrimming = TextTrimming.CharacterEllipsis;
            var steps = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            var marks = new List<TextBlock>();
            foreach (var x in chosen)
            {
                var mk = T("○", 14, false, Muted, false);
                mk.Width = 24;
                marks.Add(mk);
                var sz = T(Gb(x.items.Sum(i => i.Bytes)), 13, false, Muted, false);
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                DockPanel.SetDock(mk, Dock.Left); DockPanel.SetDock(sz, Dock.Right);
                row.Children.Add(mk);
                row.Children.Add(sz);
                row.Children.Add(T(x.c.Title, 13.5, false, Ink, false));
                steps.Children.Add(row);
            }
            var end = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 16, 0, 0) };
            var page = Col(T("Pulizia in corso", 22, true), T("Libero " + Gb(total) + ". Giochi installati, salvataggi e file di Windows non vengono toccati.", 13, false, Muted).M(0, 2, 0, 16),
                pct, bar, cur, steps, end);
            page.Margin = new Thickness(28, 20, 28, 20);
            page.MaxWidth = 760;
            page.HorizontalAlignment = HorizontalAlignment.Left;
            ShowMain(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            long done = 0;
            var errors = new List<string>();
            try
            {
                for (int k = 0; k < chosen.Count; k++)
                {
                    marks[k].Text = "●"; marks[k].Foreground = Accent;
                    foreach (var it in chosen[k].items)
                    {
                        var err = await Task.Run(() => Cleaner.Clean(new[] { it }, (i, f) => Dispatcher.BeginInvoke(new Action(() => cur.Text = f))));
                        errors.AddRange(err);
                        done += it.Bytes;
                        var v = (double)done / total;
                        bar.Value = v; pct.Text = Math.Round(v * 100) + "%";
                        if (err.Count == 0) chosen[k].c.Items.Remove(it);
                    }
                    marks[k].Text = "✓"; marks[k].Foreground = Ok;
                }
            }
            catch (Exception ex) { errors.Add(ex.Message); }
            bar.Value = 1; pct.Text = "100%";
            if (EndBusy()) return;
            RenderNav();
            var freed = chosen.Sum(x => x.items.Where(i => !x.c.Items.Contains(i)).Sum(i => i.Bytes));
            pFreedToday += freed;
            cur.Text = errors.Count == 0 ? "Fatto: liberati " + Gb(freed) : "Liberati " + Gb(freed) + ", ma alcuni file non si sono potuti cancellare.";
            pMsg = "✓ Liberati " + Gb(freed) + (pFreedToday > freed ? " (in tutto oggi " + Gb(pFreedToday) + ")" : "")
                 + (errors.Count > 0 ? "\nNon cancellati: " + string.Join("; ", errors.Take(5)) + (errors.Count > 5 ? " e altri " + (errors.Count - 5) : "") : "");
            pMsgBad = errors.Count > 0 && freed == 0;
            end.Children.Add(B("Torna indietro", () => { drives = SystemUtil.GetDrives(); Render(); }, true));
            end.Visibility = Visibility.Visible;
            drives = await Task.Run(() => SystemUtil.GetDrives());
        }
    }
}
