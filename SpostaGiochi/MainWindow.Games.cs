using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Pagina Giochi: filtri, elenco e aggiunta a mano.
    public partial class MainWindow
    {
        UIElement GamesView()
        {
            var g = new Grid { Margin = new Thickness(24, 20, 24, 16) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            listPanel = ListColumn();
            g.Children.Add(listPanel);
            detHost = new ContentControl();
            var sv = new ScrollViewer { Content = detHost, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(sv, 2);
            g.Children.Add(sv);
            RenderDet();
            return g;
        }

        UIElement ListColumn()
        {
            var dock = new DockPanel();
            var top = new StackPanel();
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var btns = Row(B("Aggiorna", async () => { if (!busy) await Reload(); }), B("Aggiungi gioco…", AddManual));
            DockPanel.SetDock(btns, Dock.Right);
            head.Children.Add(btns);
            head.Children.Add(Col(T("Giochi installati", 22, true), T(games.Count + " giochi trovati su " + games.Select(x => x.Drive).Distinct().Count() + " dischi · " + games.Select(x => x.Launcher).Distinct().Count() + " launcher", 13, false, Muted)));
            top.Children.Add(head);
            // consigli: avviso sopra la lista, se l'utente li vuole anche qui
            var nTips = st.Settings.TipsInGames ? Tips().Count : 0;
            if (nTips > 0) top.Children.Add(TipsBanner(nTips));
            var problems = ProblemsBanner();
            if (problems != null) top.Children.Add(problems);
            AddFilters(top);

            listRows = new StackPanel();
            var sv = new ScrollViewer { Content = listRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            // quando la schermata viene ridisegnata, la lista resta dov'era invece di tornare in cima
            listRows.RequestBringIntoView += (s, e) => e.Handled = true; // niente salti quando si clicca una riga
            var restore = listOffset;
            var restored = false;
            sv.Loaded += (s, e) => { sv.ScrollToVerticalOffset(restore); restored = true; };
            sv.ScrollChanged += (s, e) => { if (restored) listOffset = sv.VerticalOffset; };
            dock.Children.Add(sv);
            FillRows();
            return dock;
        }

        UIElement TipsBanner(int nTips)
        {
            var go = B("Vedi i consigli", () =>
            {
                if (busy) return;
                picked.Clear();
                dest = null;
                view = "consigli";
                Render();
            }, true);
            DockPanel.SetDock(go, Dock.Right);
            var al = new DockPanel(); al.Children.Add(go);
            al.Children.Add(T("💡 " + (nTips == 1 ? "1 consiglio" : nTips + " consigli") + " per sistemare meglio i tuoi giochi tra i dischi.", 13.5, false, Ink).M(0, 4, 10, 0));
            return Card(al, AccentSoft, Accent, 12).M(0, 0, 0, 10);
        }

        /// <summary>Avviso sopra la lista: i giochi che non si possono spostare, raggruppati per motivo (null = nessuno).</summary>
        UIElement ProblemsBanner()
        {
            // i giochi dei launcher che si spostano col collegamento non sono un problema: lo spiega il riquadro nel dettaglio
            var problems = games.Select(x => new { g = x, i = Issue(x) }).Where(x => x.i.level == "bad" || (x.i.level == "warn" && x.g.Launcher == Launcher.Manuale)).ToList();
            if (problems.Count == 0 || hideAlert) return null;
            // un gruppo per motivo: la spiegazione compare una volta sola, seguita dai nomi
            var body = new StackPanel();
            foreach (var grp in problems.GroupBy(p => p.i.reason))
            {
                var names = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
                foreach (var p in grp)
                {
                    var link = T(p.g.Name, 13, true, Accent, false);
                    link.Margin = new Thickness(0, 0, 14, 2);
                    link.Cursor = Cursors.Hand;
                    var id = p.g.Id;
                    link.MouseLeftButtonUp += (s, e) =>
                    {
                        if (busy) return;
                        picked.Clear();
                        picked.Add(id);
                        dest = null;
                        Render();
                    };
                    names.Children.Add(link);
                }
                body.Children.Add(Col(T(grp.Key, 12.5, false, Ink), names).M(0, 8, 0, 0));
            }
            var bad = problems.Any(p => p.i.level == "bad");
            var title = problems.Count == 1 ? "1 gioco con un avviso" : problems.Count + " giochi con un avviso";
            var hide = B("Nascondi", () => { hideAlert = true; Render(); });
            DockPanel.SetDock(hide, Dock.Right);
            var hd = new DockPanel();
            hd.Children.Add(hide);
            hd.Children.Add(T(title, 14, true, bad ? Bad : Warn));
            return Card(Col(hd, body), bad ? BadSoft : WarnSoft, bad ? BadLine : WarnLine, 12);
        }

        /// <summary>Ricerca per nome e menu per disco, launcher e ordine.</summary>
        void AddFilters(Panel top)
        {
            var q = new TextBox { Text = query, Padding = new Thickness(8, 6, 8, 6), FontSize = 13.5, MinWidth = 180, ToolTip = "Cerca per nome" };
            var hint = T("Cerca un gioco", 13.5, false, Muted, false);
            hint.IsHitTestVisible = false;
            hint.Margin = new Thickness(11, 0, 0, 0);
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Visibility = query == "" ? Visibility.Visible : Visibility.Collapsed;
            q.TextChanged += (s, e) =>
            {
                query = q.Text;
                hint.Visibility = q.Text == "" ? Visibility.Visible : Visibility.Collapsed;
                FillRows();
            };
            var fd = new ComboBox { MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), FontSize = 13.5 };
            fd.Items.Add("Tutti i dischi");
            foreach (var d in games.Select(x => x.Drive).Distinct().OrderBy(x => x)) fd.Items.Add(d);
            fd.SelectedItem = driveFilter == "" ? "Tutti i dischi" : driveFilter;
            if (fd.SelectedItem == null) { driveFilter = ""; fd.SelectedIndex = 0; }
            fd.SelectionChanged += (s, e) => { driveFilter = fd.SelectedIndex <= 0 ? "" : (string)fd.SelectedItem; FillRows(); };
            var fl = new ComboBox { MinWidth = 150, Margin = new Thickness(8, 0, 0, 0), FontSize = 13.5 };
            fl.Items.Add("Tutti i launcher");
            foreach (var l in games.Select(x => x.LauncherName).Distinct().OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)) fl.Items.Add(l);
            fl.SelectedItem = launcherFilter == "" ? "Tutti i launcher" : launcherFilter;
            if (fl.SelectedItem == null) { launcherFilter = ""; fl.SelectedIndex = 0; }
            fl.SelectionChanged += (s, e) => { launcherFilter = fl.SelectedIndex <= 0 ? "" : (string)fl.SelectedItem; FillRows(); };
            var so = new ComboBox { MinWidth = 150, Margin = new Thickness(8, 0, 0, 0), FontSize = 13.5 };
            foreach (var o in new[] { "Nome", "Dimensione", "Ultima volta giocato" }) so.Items.Add(o);
            so.SelectedIndex = sort == "dim" ? 1 : sort == "data" ? 2 : 0;
            so.SelectionChanged += (s, e) =>
            {
                sort = so.SelectedIndex == 1 ? "dim" : so.SelectedIndex == 2 ? "data" : "nome";
                FillRows();
            };
            // ricerca su una riga intera, sotto i tre menu larghi uguali: così niente resta schiacciato
            var qg = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            q.MinWidth = 0;
            qg.Children.Add(q);
            qg.Children.Add(hint);
            top.Children.Add(qg);
            var fg = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            for (int c = 0; c < 3; c++) fg.ColumnDefinitions.Add(new ColumnDefinition());
            fd.MinWidth = fl.MinWidth = so.MinWidth = 0; fd.Margin = new Thickness(0);
            fg.Children.Add(fd);
            Grid.SetColumn(fl, 1);
            fg.Children.Add(fl);
            Grid.SetColumn(so, 2);
            fg.Children.Add(so);
            top.Children.Add(fg);
        }

        IEnumerable<Game> Visible()
        {
            IEnumerable<Game> v = games;
            if (!string.IsNullOrWhiteSpace(query)) v = v.Where(x => x.Name.IndexOf(query.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0);
            if (view == "libera") return VisibleLibera();
            if (driveFilter != "") v = v.Where(x => x.Drive == driveFilter);
            if (launcherFilter != "") v = v.Where(x => x.LauncherName == launcherFilter);
            if (sort == "dim") v = v.OrderByDescending(x => x.SizeBytes);
            else if (sort == "data") v = v.OrderByDescending(x => x.LastPlayed ?? DateTime.MinValue);
            else v = v.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase);
            return v;
        }

        void FillRows()
        {
            if (listRows == null) return;
            listRows.Children.Clear();
            rowMap.Clear();
            var vis = Visible().ToList();
            var tipIds = new HashSet<string>(st.Settings.TipsInGames ? Tips().Where(x => x.Game != null).Select(x => x.Game.Id) : Enumerable.Empty<string>());
            if (vis.Count == 0)
                listRows.Children.Add(T(games.Count == 0 ? "Nessun gioco trovato. Usa \"Aggiungi gioco…\" per indicarne uno a mano." : "Nessun gioco corrisponde ai filtri.", 13.5, false, Muted).M(4, 12, 0, 0));
            foreach (var g in vis)
            {
                var iss = Issue(g);
                var on = picked.Contains(g.Id);
                var movable = Movable(g);
                // un gioco bloccato non si può spuntare, ma se è selezionato (clic sulla riga) si può togliere la spunta
                var cb = new CheckBox { IsChecked = on, IsEnabled = !busy && (movable || on), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
                var id = g.Id;
                cb.Click += (s, e) => { Toggle(id); };
                var sizeT = T(PathUtil.Size(g.SizeBytes), 13.5, true, Ink, false);
                var right = Col(sizeT);
                right.HorizontalAlignment = HorizontalAlignment.Right;
                var title = Row(T(g.Name, 14.5, true, Ink, false));
                if (iss.level == "bad") title.Children.Add(Pill(g.Launcher == Launcher.Xbox ? "Non spostabile" : g.IsRunning ? "Aperto" : "Bloccato", Bad, BadSoft));
                else if (iss.level == "warn") title.Children.Add(Pill("Collegamento", Warn, WarnSoft));
                if (view == "giochi" && tipIds.Contains(g.Id)) title.Children.Add(Pill("Consiglio", Accent, AccentSoft));
                var mid = Col(title, T(g.LauncherName + " · disco " + g.Drive + (g.LastPlayed.HasValue ? " · giocato il " + PathUtil.Date(g.LastPlayed.Value) : ""), 12.5, false, Muted, false));
                var dp = new DockPanel();
                DockPanel.SetDock(cb, Dock.Left); DockPanel.SetDock(right, Dock.Right);
                dp.Children.Add(cb);
                dp.Children.Add(right);
                dp.Children.Add(mid);
                var card = new Border
                {
                    Child = dp, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(10),
                    Background = on ? AccentSoft : Surface, BorderBrush = on ? Accent : Line, BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, Focusable = true,
                };
                // un clic sulla casella di spunta non deve contare anche come clic sulla riga
                card.MouseLeftButtonUp += (s, e) =>
                {
                    if (InsideCheckBox(e.OriginalSource as DependencyObject)) return;
                    // anche quando la casella è disattivata, un clic sopra di essa non apre il gioco
                    var pt = e.GetPosition(cb);
                    if (pt.X >= -4 && pt.Y >= -4 && pt.X <= cb.ActualWidth + 4 && pt.Y <= cb.ActualHeight + 4) return;
                    if (view == "libera") Toggle(id); else Open(id);
                };
                card.KeyDown += (s, e) =>
                {
                    if (e.Key == Key.Enter || e.Key == Key.Space) { if (view == "libera") Toggle(id); else Open(id); e.Handled = true; }
                };
                listRows.Children.Add(card);
                rowMap[id] = (card, cb, movable, sizeT);
            }
        }

        readonly Dictionary<string, (Border card, CheckBox cb, bool movable, TextBlock size)> rowMap = new Dictionary<string, (Border, CheckBox, bool, TextBlock)>();

        static bool InsideCheckBox(DependencyObject d)
        {
            while (d != null)
            {
                if (d is CheckBox) return true;
                d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }

        /// <summary>Aggiorna spunte e colori delle righe già presenti, senza ricostruirle.</summary>
        void UpdateRows()
        {
            foreach (var kv in rowMap)
            {
                var on = picked.Contains(kv.Key);
                kv.Value.cb.IsChecked = on;
                kv.Value.cb.IsEnabled = !busy && (kv.Value.movable || on);
                kv.Value.card.Background = on ? AccentSoft : Surface;
                kv.Value.card.BorderBrush = on ? Accent : Line;
            }
        }

        void Toggle(string id)
        {
            if (busy) return;
            if (!picked.Remove(id))
            {
                var g = games.FirstOrDefault(x => x.Id == id);
                if (g == null || !Movable(g)) { Refresh(); return; } // i giochi bloccati non si aggiungono alla coda
                picked.Add(id);
            }
            doneView = null; Refresh();
        }

        /// <summary>Clic sulla riga: apre solo quel gioco (anche se bloccato, per leggerne i motivi).</summary>
        void Open(string id)
        {
            if (busy) return;
            picked.Clear();
            picked.Add(id);
            dest = null;
            doneView = null;
            Refresh();
        }

        /// <summary>Aggiorna solo le righe e il pannello di destra, senza ricostruire la lista (che resta dov'era).</summary>
        void Refresh()
        {
            if ((view == "giochi" || view == "libera") && listRows != null) { UpdateRows(); RenderDet(); }
            else Render();
        }

        void AddManual()
        {
            if (busy) return;
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = "Scegli la cartella del gioco (quella che contiene il file .exe)" })
            {
                if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                var path = PathUtil.Clean(dlg.SelectedPath);
                if (Path.GetPathRoot(path).TrimEnd('\\').Length == path.TrimEnd('\\').Length)
                { MessageBox.Show("Scegli la cartella del gioco, non un intero disco."); return; }
                if (games.Any(x => PathUtil.Same(x.InstallPath, path)))
                { MessageBox.Show("Questo gioco è già nella lista."); return; }
                var junction = MessageBox.Show(
                    "Il gioco funziona anche se cambia cartella?\n\n" +
                    "Sì = lo sposto del tutto e aggiorno registro e collegamenti (va bene per quasi tutti i giochi).\n" +
                    "No = il gioco cerca i file sempre nello stesso percorso: lo sposto e lascio lì un collegamento.",
                    "Aggiungi gioco", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (junction == MessageBoxResult.Cancel) return;
                st.ManualGames.Add(new ManualGame
                {
                    Id = "man:" + Guid.NewGuid().ToString("N"), Name = Path.GetFileName(path), Path = path,
                    UseJunction = junction == MessageBoxResult.No,
                });
                Save();
                _ = Reload();
            }
        }
    }
}
