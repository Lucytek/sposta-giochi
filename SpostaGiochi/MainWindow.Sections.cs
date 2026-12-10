using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    /// <summary>Le sezioni Libera spazio, Pulizia e Consigli, come nell'anteprima approvata.</summary>
    public partial class MainWindow
    {
        // ================= Consigli: calcolo =================

        /// <summary>Consigli nascosti con "Non ora": tornano alla prossima apertura del programma.</summary>
        readonly HashSet<string> laterTips = new HashSet<string>();
        readonly Dictionary<string, string> tipDest = new Dictionary<string, string>();
        string tipMsg;

        List<Tip> Tips()
        {
            if (games == null || drives == null || games.Count == 0) return new List<Tip>();
            return Advisor.Compute(games, drives, st.Settings, DateTime.Now).Where(t => !laterTips.Contains(t.Key)).ToList();
        }

        static Brush DriveColor(int i) => Hex(new[] { "#7d8cff", "#5fd394", "#ffbf5c", "#ff8a7d", "#64c8ff", "#c38cff" }[i % 6]);

        static Brush Stripes(Brush b)
        {
            var c = ((SolidColorBrush)b).Color;
            var faint = Color.FromArgb(70, c.R, c.G, c.B);
            var g = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(6, 6), SpreadMethod = GradientSpreadMethod.Repeat };
            g.GradientStops.Add(new GradientStop(c, 0)); g.GradientStops.Add(new GradientStop(c, 0.5));
            g.GradientStops.Add(new GradientStop(faint, 0.5)); g.GradientStops.Add(new GradientStop(faint, 1));
            return g;
        }

        string Minutes(Game g, DriveModel to) =>
            PathUtil.Duration(Checks.EstimateSeconds(Math.Max(0, g.SizeBytes), DriveOf(g), to) * (st.Settings.Verify ? 2 : 1));

        // ================= Libera spazio =================

        string lQuery = "", lDrive = "", lSort = "old";
        UniformGrid disksHost;

        IEnumerable<Game> VisibleLibera()
        {
            IEnumerable<Game> v = games;
            if (!string.IsNullOrWhiteSpace(lQuery)) v = v.Where(x => x.Name.IndexOf(lQuery.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0);
            if (lDrive != "") v = v.Where(x => x.Drive == lDrive);
            if (lSort == "name") return v.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
            if (lSort == "size") return v.OrderByDescending(x => x.SizeBytes);
            // giocato meno di recente per primo; quelli di cui non so la data in fondo
            return v.OrderBy(x => x.LastPlayed.HasValue ? 0 : 1).ThenBy(x => x.LastPlayed ?? DateTime.MaxValue).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
        }

        UIElement LiberaView()
        {
            var root = new Grid { Margin = new Thickness(24, 20, 24, 16) };
            for (int i = 0; i < 3; i++) root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition());
            root.Children.Add(T("Libera spazio", 22, true));
            var sub = T("Spunta i giochi da spostare: sui dischi vedi subito quanto spazio si libera e quanto ne occupi dove li metti.", 13, false, Muted).M(0, 2, 0, 14);
            Grid.SetRow(sub, 1); root.Children.Add(sub);
            var real = drives.Where(d => d.Letter != "PROVA").ToList();
            disksHost = new UniformGrid { Columns = Math.Max(1, Math.Min(4, real.Count)), Margin = new Thickness(0, 0, 0, 14) };
            Grid.SetRow(disksHost, 2); root.Children.Add(disksHost);

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(LiberaList());
            detHost = new ContentControl();
            var sv = new ScrollViewer { Content = detHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(sv, 2); g.Children.Add(sv);
            Grid.SetRow(g, 3); root.Children.Add(g);
            RenderDet();   // disegna anche i dischi
            return root;
        }

        UIElement LiberaList()
        {
            var dock = new DockPanel();
            var q = new TextBox { Text = lQuery, Padding = new Thickness(8, 6, 8, 6), FontSize = 13.5, MinWidth = 160 };
            var hint = T("Cerca un gioco", 13.5, false, Muted, false);
            hint.IsHitTestVisible = false; hint.Margin = new Thickness(11, 0, 0, 0); hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Visibility = lQuery == "" ? Visibility.Visible : Visibility.Collapsed;
            q.TextChanged += (s, e) => { lQuery = q.Text; hint.Visibility = q.Text == "" ? Visibility.Visible : Visibility.Collapsed; FillRows(); };
            var fd = new ComboBox { MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), FontSize = 13.5 };
            fd.Items.Add("Tutti i dischi");
            foreach (var d in drives.Where(x => x.Letter != "PROVA").OrderBy(x => x.Letter)) fd.Items.Add("Disco " + d.Letter);
            fd.SelectedItem = lDrive == "" ? "Tutti i dischi" : "Disco " + lDrive;
            if (fd.SelectedItem == null) { lDrive = ""; fd.SelectedIndex = 0; }
            fd.SelectionChanged += (s, e) => { lDrive = fd.SelectedIndex <= 0 ? "" : ((string)fd.SelectedItem).Substring(6); RenderDisks(); FillRows(); };
            var so = new ComboBox { MinWidth = 170, Margin = new Thickness(8, 0, 0, 0), FontSize = 13.5 };
            foreach (var o in new[] { "Giocato meno di recente", "Nome", "Dimensione" }) so.Items.Add(o);
            so.SelectedIndex = lSort == "name" ? 1 : lSort == "size" ? 2 : 0;
            so.SelectionChanged += (s, e) => { lSort = so.SelectedIndex == 1 ? "name" : so.SelectedIndex == 2 ? "size" : "old"; FillRows(); };
            // come nella pagina Giochi: ricerca su una riga intera, menu sotto
            var qg = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            q.MinWidth = 0; qg.Children.Add(q); qg.Children.Add(hint);
            DockPanel.SetDock(qg, Dock.Top); dock.Children.Add(qg);
            var fg = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            for (int c = 0; c < 2; c++) fg.ColumnDefinitions.Add(new ColumnDefinition());
            fd.MinWidth = so.MinWidth = 0; fd.Margin = new Thickness(0);
            fg.Children.Add(fd); Grid.SetColumn(so, 1); fg.Children.Add(so);
            DockPanel.SetDock(fg, Dock.Top); dock.Children.Add(fg);

            listRows = new StackPanel();
            listRows.RequestBringIntoView += (s, e) => e.Handled = true;
            var sv = new ScrollViewer { Content = listRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            dock.Children.Add(sv);
            FillRows();
            return dock;
        }

        /// <summary>Le schede dei dischi in alto: spazio libero ora e dopo lo spostamento scelto.</summary>
        void RenderDisks()
        {
            if (disksHost == null || view != "libera") return;
            disksHost.Children.Clear();
            var sel = games.Where(x => picked.Contains(x.Id)).ToList();
            var target = drives.FirstOrDefault(d => d.Letter == dest);
            var moving = target == null ? new List<Game>() : sel.Where(g => Movable(g) && Checks.ForDrive(g, target) == null).ToList();
            var real = drives.Where(d => d.Letter != "PROVA").OrderBy(d => d.Letter).ToList();
            for (int i = 0; i < real.Count; i++)
            {
                var d = real[i];
                long outB = moving.Where(g => g.Drive == d.Letter).Sum(g => Math.Max(0, g.SizeBytes));
                long inB = d.Letter == dest ? moving.Sum(g => Math.Max(0, g.SizeBytes)) : 0;
                long used = Math.Max(0, d.Total - d.Free);
                long usedNow = Math.Max(0, used - outB);
                long after = d.Free + outB - inB;
                var usedPct = d.Total > 0 ? (double)used / d.Total : 0;
                var color = usedPct > 0.85 ? Bad : DriveColor(i);

                var head = new DockPanel();
                var lab = T(d.Label + " · " + d.KindName + (d.IsRemovable ? " · esterno" : ""), 12.5, false, Muted, false);
                lab.TextTrimming = TextTrimming.CharacterEllipsis; lab.Margin = new Thickness(8, 2, 0, 0);
                head.Children.Add(T(d.Letter, 15, true, Ink, false)); head.Children.Add(lab);
                var free = new TextBlock { Margin = new Thickness(0, 6, 0, 0), Foreground = Muted, FontSize = 13 };
                free.Inlines.Add(new System.Windows.Documents.Run(PathUtil.Size(d.Free)) { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ink });
                free.Inlines.Add(new System.Windows.Documents.Run(" liberi  su " + PathUtil.Size(d.Total)));

                // barra: usato · in uscita (verde a righe) · in arrivo (arancio a righe) · libero
                var bar = new Grid { Height = 12, ClipToBounds = true };
                double tot = Math.Max(1, d.Total);
                var parts = new (double v, Brush b)[] { (usedNow, color), (outB, Stripes(Ok)), (Math.Min(inB, Math.Max(0, d.Free)), Stripes(Warn)), (Math.Max(0, tot - usedNow - outB - inB), Side) };
                foreach (var pt in parts) bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, pt.v), GridUnitType.Star) });
                for (int k = 0; k < parts.Length; k++) { var r = new Border { Background = parts[k].b }; Grid.SetColumn(r, k); bar.Children.Add(r); }
                var barBox = new Border { CornerRadius = new CornerRadius(6), Child = bar, Margin = new Thickness(0, 8, 0, 6), ClipToBounds = true, Background = Side };
                barBox.Clip = null;

                TextBlock afterT;
                if (outB > 0) afterT = T("Dopo: " + PathUtil.Size(after) + " liberi (+" + PathUtil.Size(outB) + ")", 12.5, true, Ok, false);
                else if (inB > 0) afterT = T("Dopo: " + PathUtil.Size(after) + " liberi (−" + PathUtil.Size(inB) + ")", 12.5, true, Warn, false);
                else afterT = T(games.Count(g => g.Drive == d.Letter) + " giochi · " + Math.Round((double)d.Free / tot * 100) + "% libero", 12.5, false, Muted, false);

                var on = lDrive == d.Letter;
                var card = new Border
                {
                    Child = Col(head, free, barBox, afterT), Padding = new Thickness(14, 12, 14, 12), CornerRadius = new CornerRadius(12),
                    Background = on ? AccentSoft : Surface, BorderBrush = on ? Accent : Line, BorderThickness = new Thickness(on ? 2 : 1),
                    Margin = new Thickness(i == 0 ? 0 : 5, 0, i == real.Count - 1 ? 0 : 5, 0), Cursor = Cursors.Hand,
                    ToolTip = "Mostra solo i giochi su " + d.Letter,
                };
                var letter = d.Letter;
                card.MouseLeftButtonUp += (s, e) => { if (busy) return; lDrive = lDrive == letter ? "" : letter; Render(); };
                disksHost.Children.Add(card);
            }
        }

        // ================= Pulizia =================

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
                foreach (FrameworkElement x in c.Children) { x.HorizontalAlignment = HorizontalAlignment.Center; if (x is TextBlock tb) { tb.TextAlignment = TextAlignment.Center; tb.MaxWidth = 520; } }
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
                sumT.Inlines.Add("Si possono pulire "); sumT.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run(Gb(can))));
                sumT.Inlines.Add(" · spuntati "); sumT.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run(Gb(chosen))));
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
            var sum = new DockPanel(); sum.Children.Add(btns); sum.Children.Add(sumT);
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
            cb.Click += (s, e) => { foreach (var i in free) i.Selected = cb.IsChecked == true; confirmKey = null; Render(); };
            var title = Row(T(c.Title, 14.5, true, Ink, false));
            if (c.CheckFirst) title.Children.Add(Pill("Controlla prima", Warn, WarnSoft).M(8, 0, 0, 0));
            var mid = Col(title, T(c.Description, 12.5, false, Muted).M(0, 2, 0, 0));
            if (ex > 0) mid.Children.Add(T(ex + (ex == 1 ? " elemento lasciato" : " elementi lasciati") + " per sicurezza: apri l'elenco per vedere perché.", 12.5, false, Warn).M(0, 2, 0, 0));
            var size = Col(T(Gb(Chosen(c).Sum(i => i.Bytes)), 14, true, Ink, false), T("di " + Gb(c.Items.Sum(i => i.Bytes)), 12, false, Muted, false));
            foreach (FrameworkElement x in size.Children) x.HorizontalAlignment = HorizontalAlignment.Right;
            var open = openCats.Contains(c.Id);
            var exp = B(open ? "⌃" : "⌄", () => { if (!openCats.Remove(c.Id)) openCats.Add(c.Id); Render(); });
            exp.ToolTip = open ? "Nascondi dettagli" : "Mostra dettagli"; exp.Padding = new Thickness(10, 2, 10, 2); exp.VerticalAlignment = VerticalAlignment.Top;
            var hd = new DockPanel();
            DockPanel.SetDock(cb, Dock.Left); DockPanel.SetDock(exp, Dock.Right); DockPanel.SetDock(size, Dock.Right);
            hd.Children.Add(cb); hd.Children.Add(exp); hd.Children.Add(size.M(12, 0, 12, 0)); hd.Children.Add(mid);
            var body = Col(hd);
            if (open)
                foreach (var it in c.Items)
                {
                    var icb = new CheckBox { IsChecked = it.Selected && !it.Locked, IsEnabled = !it.Locked && !busy, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
                    var item = it;
                    icb.Click += (s, e) => { item.Selected = icb.IsChecked == true; confirmKey = null; Render(); };
                    var t = Row(T(it.Title, 13.5, false, Ink, false));
                    if (it.Locked) t.Children.Add(Pill("Non la tocco", Warn, WarnSoft).M(8, 0, 0, 0));
                    var path = T(it.Shown, 12, false, Muted); path.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    var col = Col(t, path.M(0, 2, 0, 0));
                    if (it.Why != null) col.Children.Add(T(it.Why, 12.5, false, it.Locked ? Warn : Muted).M(0, 2, 0, 0));
                    if (it.OpenPath != null)
                    {
                        var op = it.OpenPath;
                        var ob = B("Apri cartella", () => { try { System.Diagnostics.Process.Start("explorer.exe", "\"" + op + "\"")?.Dispose(); } catch { } });
                        ob.HorizontalAlignment = HorizontalAlignment.Left; ob.Padding = new Thickness(10, 2, 10, 2);
                        col.Children.Add(ob.M(0, 4, 0, 0));
                    }
                    var sz = T(Gb(it.Bytes), 13, false, Ink, false);
                    var row = new DockPanel { Margin = new Thickness(28, 10, 0, 0), Opacity = it.Locked ? 0.7 : 1 };
                    DockPanel.SetDock(icb, Dock.Left); DockPanel.SetDock(sz, Dock.Right);
                    row.Children.Add(icb); row.Children.Add(sz); row.Children.Add(col);
                    body.Children.Add(new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 10, 0, 0), Child = row });
                }
            return Card(body, null, c.CheckFirst ? WarnLine : null, 16).M(0, 0, 0, 10);
        }

        async Task ScanClean()
        {
            if (busy) return;
            pState = "busy"; confirmKey = null; Render();
            var list = games.ToList();
            List<CleanCategory> found;
            try
            {
                found = await Task.Run(() => Cleaner.Scan(list, s => Dispatcher.BeginInvoke(new Action(() => { if (pBusyText != null) pBusyText.Text = s; })), DateTime.Now));
            }
            catch (Exception ex) { found = new List<CleanCategory>(); pMsg = "Ricerca non riuscita: " + ex.Message; pMsgBad = true; }
            cats = found; pState = "res"; pOffset = 0;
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
                var mk = T("○", 14, false, Muted, false); mk.Width = 24; marks.Add(mk);
                var sz = T(Gb(x.items.Sum(i => i.Bytes)), 13, false, Muted, false);
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                DockPanel.SetDock(mk, Dock.Left); DockPanel.SetDock(sz, Dock.Right);
                row.Children.Add(mk); row.Children.Add(sz); row.Children.Add(T(x.c.Title, 13.5, false, Ink, false));
                steps.Children.Add(row);
            }
            var end = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 16, 0, 0) };
            var page = Col(T("Pulizia in corso", 22, true), T("Libero " + Gb(total) + ". Giochi installati, salvataggi e file di Windows non vengono toccati.", 13, false, Muted).M(0, 2, 0, 16),
                pct, bar, cur, steps, end);
            page.Margin = new Thickness(28, 20, 28, 20); page.MaxWidth = 760; page.HorizontalAlignment = HorizontalAlignment.Left;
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

        // ================= Consigli =================

        UIElement ConsigliView()
        {
            var p = new StackPanel { Margin = new Thickness(28, 20, 28, 20), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
            p.Children.Add(T("Consigli", 22, true));
            p.Children.Add(T("Guardo quanto usi ogni gioco e su che disco si trova: quelli che usi spesso vanno sul disco più veloce, quelli fermi da tempo su quello più lento o più grande.", 13, false, Muted).M(0, 2, 0, 12));

            // impostazioni dei consigli
            var idle = new ComboBox { FontSize = 13, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            var opts = new[] { (60, "2 mesi"), (90, "3 mesi"), (180, "6 mesi"), (365, "1 anno") };
            foreach (var o in opts) idle.Items.Add(o.Item2);
            idle.SelectedIndex = Math.Max(0, Array.FindIndex(opts, o => o.Item1 == st.Settings.IdleDays));
            idle.SelectionChanged += (s, e) => { st.Settings.IdleDays = opts[idle.SelectedIndex].Item1; tipMsg = null; Save(); Render(); };
            var show = new CheckBox { Content = "mostra i consigli anche nella pagina Giochi", IsChecked = st.Settings.TipsInGames, VerticalAlignment = VerticalAlignment.Center, Foreground = Ink, Margin = new Thickness(6, 0, 0, 0) };
            show.Click += (s, e) => { st.Settings.TipsInGames = show.IsChecked == true; Save(); };
            var set = new WrapPanel();
            set.Children.Add(T("Considero \"fermo\" un gioco non aperto da", 13, false, Ink, false).M(0, 4, 0, 0));
            set.Children.Add(idle);
            set.Children.Add(T("·", 13, false, Muted, false).M(0, 4, 0, 0));
            set.Children.Add(show);
            p.Children.Add(Card(set, null, null, 12).M(0, 0, 0, 12));
            if (tipMsg != null) p.Children.Add(T(tipMsg, 13.5, true, tipMsg.StartsWith("✓") || !tipMsg.StartsWith("Non") ? Ok : Bad).M(0, 0, 0, 10));

            var tips = Tips();
            if (tips.Count == 0) p.Children.Add(Card(T("✓ Nessun consiglio: i tuoi giochi sono già sistemati bene.", 13.5, false, Muted), null, null, 22));
            foreach (var t in tips) p.Children.Add(TipCard(t));
            return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }

        UIElement TipCard(Tip t)
        {
            var body = Col(T(t.Title, 15, true), T(t.Text, 13, false, Muted).M(0, 3, 0, 10));
            var acts = new WrapPanel();
            if (t.Game != null)
            {
                var g = t.Game;
                var from = DriveOf(g);
                var others = drives.Where(d => d.Letter != "PROVA" && d.Letter != g.Drive).OrderBy(d => d.Letter).ToList();
                if (!tipDest.TryGetValue(t.Key, out var chosenL) || others.All(d => d.Letter != chosenL)) chosenL = t.To.Letter;
                var to = others.First(d => d.Letter == chosenL);
                var combo = new ComboBox { FontSize = 13, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
                foreach (var d in others)
                {
                    var ok = Checks.ForDrive(g, d) == null;
                    combo.Items.Add(new ComboBoxItem
                    {
                        Content = d.Letter + " " + d.Label + (d.Letter == t.To.Letter ? " · consigliato" : "") + (ok ? " · " + PathUtil.Size(d.Free) + " liberi" : " · spazio insufficiente"),
                        IsEnabled = ok, Tag = d.Letter,
                    });
                }
                combo.SelectedIndex = others.IndexOf(to);
                combo.SelectionChanged += (s, e) => { if (combo.SelectedItem is ComboBoxItem ci) { tipDest[t.Key] = (string)ci.Tag; Render(); } };
                var chip = new Border { Background = Side, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3), Child = T(g.Drive + " " + (from?.Label ?? ""), 13, false, Ink, false), VerticalAlignment = VerticalAlignment.Center };
                var flow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
                flow.Children.Add(chip); flow.Children.Add(T("→", 14, false, Muted, false).M(8, 2, 0, 0)); flow.Children.Add(combo);
                flow.Children.Add(T("· " + PathUtil.Size(g.SizeBytes) + " · circa " + Minutes(g, to), 13, false, Muted, false).M(0, 3, 0, 0));
                body.Children.Add(flow);
                if (to.Letter != t.To.Letter)
                    body.Children.Add(T("Hai scelto un disco diverso da quello consigliato" + (t.Type == "fast" && to.Rank <= (from?.Rank ?? 1) ? ": non è più veloce di quello attuale, quindi i caricamenti non miglioreranno" : "") + ".", 13, false, Warn).M(0, -4, 0, 10));
                var go = B("Sposta su " + to.Letter, () => _ = MoveFromTip(t, to.Letter), true);
                go.IsEnabled = Checks.ForDrive(g, to) == null && Movable(g);
                acts.Children.Add(go);
            }
            else
            {
                var letter = t.Drive.Letter;
                acts.Children.Add(B("Libera spazio su " + letter, () => { if (busy) return; lDrive = letter; lSort = "old"; lQuery = ""; picked.Clear(); dest = null; doneView = null; view = "libera"; Render(); }, true));
            }
            acts.Children.Add(B("Non ora", () => { laterTips.Add(t.Key); tipMsg = "Nascosto fino alla prossima apertura del programma."; Render(); }).M(8, 0, 0, 0));
            var never = B("Non mostrarlo più", () => { st.Settings.IgnoredTips.Add(t.Key); Save(); tipMsg = "Non te lo mostrerò più (si può ripristinare dalle Impostazioni)."; Render(); });
            never.Background = Brushes.Transparent; never.BorderThickness = new Thickness(0);
            acts.Children.Add(never.M(8, 0, 0, 0));
            body.Children.Add(acts);

            var icon = T(t.Icon, 22, false, Ink, false); icon.Width = 40; icon.VerticalAlignment = VerticalAlignment.Top;
            var dp = new DockPanel(); DockPanel.SetDock(icon, Dock.Left); dp.Children.Add(icon); dp.Children.Add(body);
            var (bg, line) = t.Type == "full" ? (WarnSoft, WarnLine) : t.Type == "fast" ? (AccentSoft, Accent) : ((Brush)null, (Brush)null);
            return Card(dp, bg, line, 16).M(0, 0, 0, 10);
        }

        async Task MoveFromTip(Tip t, string letter)
        {
            if (busy || t.Game == null) return;
            picked.Clear(); picked.Add(t.Game.Id); dest = letter; tipMsg = null;
            await StartMove();
        }

        // ================= Ultima volta giocato (per i launcher che non lo dicono) =================

        DateTime lastTrack;

        /// <summary>Ogni minuto guardo quali giochi sono aperti e me lo segno.</summary>
        async Task TrackPlaying()
        {
            if (busy || games == null || games.Count == 0 || (DateTime.UtcNow - lastTrack).TotalSeconds < 60) return;
            lastTrack = DateTime.UtcNow;
            List<string> running;
            try { running = await Task.Run(() => SystemUtil.RunningExePaths()); } catch { return; }
            if (busy) return;
            var now = DateTime.Now; var changed = false;
            foreach (var g in games.Where(x => x.Launcher != Launcher.Xbox))
            {
                if (!SystemUtil.AnyRunningUnder(running, g.InstallPath)) continue;
                var e = st.LastSeen.FirstOrDefault(x => x.GameId == g.Id);
                if (e == null) st.LastSeen.Add(e = new SeenEntry { GameId = g.Id });
                e.Date = now; g.LastPlayed = now; changed = true;
            }
            if (changed) Save();
        }
    }
}
