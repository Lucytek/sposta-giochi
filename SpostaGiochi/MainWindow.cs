using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    public partial class MainWindow : Window
    {
        readonly AppState st;
        List<Game> games = new List<Game>();
        List<DriveModel> drives = new List<DriveModel>();
        readonly HashSet<string> picked = new HashSet<string>();
        string dest;
        string view = "giochi";
        bool busy;
        CancellationTokenSource cts;
        bool closeWhenDone; // l'utente ha chiuso la finestra durante un'operazione: chiudo appena finisce
        string confirmKey; // pulsante "clicca di nuovo per confermare"
        DateTime confirmAt;

        /// <summary>
        /// Pulsanti con conferma: il primo clic chiede conferma, il secondo conferma.
        /// Un doppio clic veloce non conta come conferma.
        /// </summary>
        bool Confirmed(string key)
        {
            if (confirmKey != key) { confirmKey = key; confirmAt = DateTime.UtcNow; Render(); return false; }
            if ((DateTime.UtcNow - confirmAt).TotalMilliseconds < 600) return false;
            confirmKey = null;
            return true;
        }

        /// <summary>Fine di un'operazione: se intanto l'utente ha chiuso la finestra, ora chiudo davvero.</summary>
        bool EndBusy()
        {
            busy = false;
            if (!closeWhenDone) return false;
            Dispatcher.BeginInvoke(new Action(Close));
            return true;
        }

        // filtri della lista
        string query = "";
        string driveFilter = "";
        string launcherFilter = "";
        string sort = "nome";
        bool hideAlert;

        readonly Grid root = new Grid();
        readonly StackPanel nav = new StackPanel();
        readonly DockPanel sideDock = new DockPanel { LastChildFill = true };
        readonly TextBlock credit = new TextBlock { Text = "Sviluppata da Lucytek", FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 8, 4, 2) };
        readonly ContentControl main = new ContentControl();
        UIElement listPanel;
        StackPanel listRows;
        ContentControl detHost;
        UIElement doneView;
        readonly ColumnDefinition sideCol = new ColumnDefinition();
        Border side;
        ImageSource appIcon;
        double listOffset; // posizione della lista dei giochi

        // ================= Tema =================

        void ApplyTheme()
        {
            var t = st.Settings.Theme ?? "auto";
            var dark = t == "scuro" || (t == "auto" && Ui.WindowsIsDark());
            Ui.ApplyTheme(dark);
            Background = Bg;
            side.Background = Side; side.BorderBrush = Line;
            Ui.TitleBar(this, dark);
            Render();
        }

        void OnWindowsTheme(object s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
        {
            if ((st.Settings.Theme ?? "auto") == "auto" && Ui.WindowsIsDark() != Ui.IsDark)
                Dispatcher.BeginInvoke(new Action(ApplyTheme));
        }

        public MainWindow(AppState state)
        {
            st = state;
            Title = "Sposta giochi";
            Width = 1180; Height = 760; MinWidth = 900; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            try
            {
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(System.Reflection.Assembly.GetExecutingAssembly().Location))
                    appIcon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty,
                        System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(64, 64));
                Icon = appIcon;
            }
            catch { }

            root.ColumnDefinitions.Add(sideCol);
            root.ColumnDefinitions.Add(new ColumnDefinition());
            DockPanel.SetDock(credit, Dock.Bottom); sideDock.Children.Add(credit); sideDock.Children.Add(nav);
            side = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = sideDock };
            root.Children.Add(side);
            SourceInitialized += (s, e) => ApplyTheme();
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnWindowsTheme;
            Closed += (s, e) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnWindowsTheme;
            ApplyTheme();
            Grid.SetColumn(main, 1);
            root.Children.Add(main);
            Content = root;

            Closing += (s, e) =>
            {
                if (!busy) return;
                // non chiudo mai a metà: prima rimetto tutto a posto (o lascio finire), poi chiudo da solo
                e.Cancel = true;
                if (closeWhenDone) return;
                if (cts != null)
                {
                    if (MessageBox.Show("È in corso uno spostamento. Lo annullo, rimetto tutto com'era e poi chiudo il programma da solo. Procedo?",
                            "Sposta giochi", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                    closeWhenDone = true;
                    cts.Cancel();
                }
                else
                {
                    if (MessageBox.Show("Sto finendo un'operazione che non si può interrompere a metà. Chiudo il programma appena ha finito?",
                            "Sposta giochi", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                    closeWhenDone = true;
                }
            };
            Loaded += async (s, e) => { await Reload(); await CheckLaunches(); };
            var watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            watch.Tick += async (s, e) => { await CheckLaunches(); await TrackPlaying(); };
            watch.Start();
            Render();
        }

        // ================= Dati =================

        bool scanning;
        int reloadGen;   // ogni nuova ricerca ferma il calcolo delle dimensioni di quella prima

        async Task Reload()
        {
            if (scanning) return;
            scanning = true;
            var gen = ++reloadGen;
            List<SizeCacheEntry> cache;
            try
            {
                ShowMain(Col(T("Cerco i giochi installati…", 16, true), T("Steam, Epic Games, GOG, Xbox e giochi aggiunti a mano.", 13, false, Muted).M(0, 6, 0, 0)).M(28, 28, 28, 28));
                var known = st.Sizes.ToList();
                var r = await Task.Run(() =>
                {
                    var d = SystemUtil.GetDrives();
                    var g = GameScanner.ScanAll(st, d);
                    var running = SystemUtil.RunningExePaths();
                    foreach (var x in g) x.IsRunning = SystemUtil.AnyRunningUnder(running, x.InstallPath);
                    // dimensioni già calcolate le volte scorse: valgono finché il gioco non è cambiato
                    var fresh = new List<SizeCacheEntry>();
                    foreach (var x in g.Where(x => x.Launcher != Launcher.Xbox))
                    {
                        DateTime w;
                        try { w = Directory.GetLastWriteTimeUtc(PathUtil.L(x.InstallPath)); } catch { continue; }
                        var c = known.FirstOrDefault(k => PathUtil.Same(k.Path, x.InstallPath));
                        if (c != null && c.Reported == x.SizeBytes && c.Written == w && c.Real > 0) { x.SizeBytes = c.Real; fresh.Add(c); }
                    }
                    return (d, g, fresh);
                });
                drives = r.d; games = r.g;
                cache = r.fresh;
                picked.RemoveWhere(id => !games.Any(g => g.Id == id));
                Render();
            }
            finally { scanning = false; }

            // dimensioni mancanti (e quelle di Steam, che a volte sono vecchie), calcolate in sottofondo una alla volta
            var todo = games.Where(x => x.Launcher != Launcher.Xbox && (x.SizeBytes < 0 || x.Launcher == Launcher.Steam)
                                        && !cache.Any(c => PathUtil.Same(c.Path, x.InstallPath))).ToList();
            var changed = false;
            foreach (var g in todo)
            {
                // durante uno spostamento non rallento i dischi
                while (busy && gen == reloadGen) await Task.Delay(1000);
                if (gen != reloadGen) return;
                var reported = g.SizeBytes;
                var res = await Task.Run(() =>
                {
                    DateTime w;
                    try { w = Directory.GetLastWriteTimeUtc(PathUtil.L(g.InstallPath)); } catch { w = DateTime.MinValue; }
                    return (real: GameScanner.FolderSize(g.InstallPath), w);
                });
                if (gen != reloadGen) return;
                if (res.real > 0)
                {
                    cache.Add(new SizeCacheEntry { Path = g.InstallPath, Reported = reported, Written = res.w, Real = res.real });
                    changed = true;
                    if (res.real != g.SizeBytes) { g.SizeBytes = res.real; ShowSize(g); }
                }
            }
            if (sort == "dim" && view == "giochi" && !busy && todo.Count > 0) FillRows();
            // tengo solo i giochi ancora installati
            if (changed || cache.Count != st.Sizes.Count) { st.Sizes = cache; if (!busy) Save(); }
        }

        /// <summary>Aggiorna la dimensione di un gioco già in elenco senza ridisegnare la schermata (ricerca e menu restano come sono).</summary>
        void ShowSize(Game g)
        {
            if (busy) return;
            if (view == "giochi" && rowMap.TryGetValue(g.Id, out var row)) row.size.Text = PathUtil.Size(g.SizeBytes);
            if (view == "giochi" && picked.Contains(g.Id)) RenderDet();
        }
        async Task RefreshRunning()
        {
            var running = await Task.Run(() => SystemUtil.RunningExePaths());
            foreach (var x in games) x.IsRunning = SystemUtil.AnyRunningUnder(running, x.InstallPath);
            Render();
        }

        // ================= Primo avvio dopo lo spostamento =================

        readonly Dictionary<string, DateTime> seenRunning = new Dictionary<string, DateTime>();
        readonly HashSet<string> autoDeleting = new HashSet<string>();
        string autoNotice;
        bool checkingLaunches;

        /// <summary>
        /// Cancella da sola la copia di sicurezza quando il gioco spostato si è avviato bene dalla nuova cartella:
        /// - è rimasto aperto almeno un minuto (controllo ogni 10 secondi mentre Sposta giochi è aperto), oppure
        /// - per Steam, Steam segna un avvio successivo allo spostamento (vale anche se Sposta giochi era chiuso).
        /// </summary>
        async Task CheckLaunches()
        {
            if (checkingLaunches || busy || st.Backups.Count == 0) return;
            checkingLaunches = true;
            try
            {
                var backups = st.Backups.ToList();
                var entries = backups.Select(b => st.History.FirstOrDefault(h => h.Id == b.HistoryId)).ToList();
                var now = DateTime.Now;
                // file e processi letti fuori dall'interfaccia, così la finestra non si blocca
                var steamDue = backups.Where(b => b.SteamPlaytime != null && (!lastPlaytimeCheck.TryGetValue(b.HistoryId, out var t) || (now - t).TotalSeconds >= 60)).ToList();
                foreach (var b in steamDue) lastPlaytimeCheck[b.HistoryId] = now;
                var steamIds = steamDue.ToDictionary(b => b.HistoryId, b => games?.FirstOrDefault(x => x.Id == b.GameId)?.SteamAppId);
                var info = await Task.Run(() =>
                {
                    var running = SystemUtil.RunningExePaths();
                    var exists = entries.Select(e => e != null && !string.IsNullOrEmpty(e.ToPath) && Directory.Exists(e.ToPath)).ToList();
                    var playtime = steamIds.ToDictionary(kv => kv.Key, kv => kv.Value == null ? null : GameScanner.SteamPlaytime(kv.Value));
                    return (running, exists, playtime);
                });
                for (int i = 0; i < backups.Count; i++)
                {
                    var b = backups[i]; var e = entries[i];
                    if (busy || autoDeleting.Contains(b.HistoryId) || !st.Backups.Contains(b)) continue;
                    if (e == null || e.Undone || !info.exists[i]) continue;
                    bool ok = false;
                    if (SystemUtil.AnyRunningUnder(info.running, e.ToPath))
                    {
                        if (!seenRunning.TryGetValue(b.HistoryId, out var since)) seenRunning[b.HistoryId] = now;
                        else if ((now - since).TotalSeconds >= 60) ok = true;
                    }
                    else seenRunning.Remove(b.HistoryId);   // chiuso prima di un minuto: non conta
                    var g = games?.FirstOrDefault(x => x.Id == b.GameId);
                    if (g != null && g.Launcher == Launcher.Steam && PathUtil.Same(g.InstallPath, e.ToPath))
                    {
                        if (b.SteamPlaytime != null)
                        {
                            // Steam aggiunge minuti di gioco solo se il gioco è rimasto aperto: un avvio fallito non conta
                            if (info.playtime.TryGetValue(b.HistoryId, out var pt) && pt != null && pt > b.SteamPlaytime) ok = true;
                        }
                        else if (g.LastPlayed.HasValue && g.LastPlayed.Value > b.Date.AddMinutes(1)) ok = true;   // copie fatte con versioni vecchie
                    }
                    if (!ok) continue;

                    autoDeleting.Add(b.HistoryId);
                    if (view == "copie") Render();
                    string err = null;
                    try
                    {
                        Mover.MarkDeleting(st, b);   // da qui in poi la copia non si usa più per annullare
                        if (Directory.Exists(b.BackupPath)) await Task.Run(() => SystemUtil.DeleteFolder(b.BackupPath));
                    }
                    catch (Exception ex) { err = ex.Message; }
                    autoDeleting.Remove(b.HistoryId);
                    seenRunning.Remove(b.HistoryId);
                    if (err != null) continue;   // riproverò al prossimo controllo; resta comunque eliminabile a mano
                    st.Backups.Remove(b);
                    Save();
                    autoNotice = "Copia di " + b.GameName + " cancellata: liberati " + PathUtil.Size(b.SizeBytes) + " su " + PathUtil.DriveOf(b.BackupPath)
                        + ". Il gioco si è avviato correttamente dalla nuova cartella. Lo spostamento si può ancora annullare dalla Cronologia, ricopiando i file.";
                    drives = await Task.Run(() => SystemUtil.GetDrives());
                    if (!busy) { if (view == "copie" || view == "giochi") Render(); else RenderNav(); }
                }
            }
            catch { /* controllo in sottofondo: un errore non deve disturbare */ }
            finally { checkingLaunches = false; }
        }

        readonly Dictionary<string, DateTime> lastPlaytimeCheck = new Dictionary<string, DateTime>();
        void Save() { try { Store.Save(st); } catch (Exception ex) { MessageBox.Show("Non riesco a salvare le impostazioni: " + ex.Message, "Sposta giochi", MessageBoxButton.OK, MessageBoxImage.Warning); } }

        DriveModel DriveOf(Game g) => drives.FirstOrDefault(d => string.Equals(d.Letter, g.Drive, StringComparison.OrdinalIgnoreCase));

        /// <summary>Problema del gioco: "bad" non si sposta, "warn" si sposta con un avviso.</summary>
        (string level, string reason) Issue(Game g)
        {
            var b = Checks.Blocked(g, st.Settings);
            if (b != null) return ("bad", b);
            if (g.IsRunning) return ("bad", "Il gioco è aperto: chiudilo prima di spostarlo.");
            var w = Checks.Warning(g);
            if (w != null) return ("warn", w);
            return (null, null);
        }

        bool Movable(Game g) => Issue(g).level != "bad";

        // ================= Navigazione =================

        void Render()
        {
            RenderNav();
            switch (view)
            {
                case "cronologia": ShowMain(HistoryView()); break;
                case "copie": ShowMain(BackupsView()); break;
                case "impostazioni": ShowMain(SettingsView()); break;
                case "libera": ShowMain(LiberaView()); break;
                case "pulizia": ShowMain(PuliziaView()); break;
                case "consigli": ShowMain(ConsigliView()); break;
                default: ShowMain(GamesView()); break;
            }
        }

        void ShowMain(UIElement e) => main.Content = e;

        void RenderNav()
        {
            nav.Children.Clear();
            var mini = st.Settings.SidebarCollapsed;
            sideCol.Width = new GridLength(mini ? 64 : 220);
            side.Padding = mini ? new Thickness(8, 12, 8, 12) : new Thickness(12, 12, 12, 12);
            var iconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            TextBlock Glyph(string g, Brush fg) => new TextBlock { Text = g, FontFamily = iconFont, FontSize = 17, Foreground = fg, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

            // pulsante per restringere / allargare la barra
            var toggle = new Border
            {
                Child = Glyph("", Muted), Width = 40, Height = 36, CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = mini ? "Allarga il menu" : "Restringi il menu", Margin = new Thickness(0, 0, 0, 10),
            };
            toggle.MouseEnter += (s, e) => toggle.Background = Surface;
            toggle.MouseLeave += (s, e) => toggle.Background = Brushes.Transparent;
            toggle.MouseLeftButtonUp += (s, e) => { st.Settings.SidebarCollapsed = !st.Settings.SidebarCollapsed; Save(); RenderNav(); };
            nav.Children.Add(toggle);
            // firma in fondo al menu; col menu ristretto resta solo nel suggerimento del logo
            credit.Foreground = Muted; credit.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;

            UIElement logo = appIcon != null
                ? (UIElement)new Image { Source = appIcon, Width = 30, Height = 30 }
                : new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = Accent };
            if (mini) { ((FrameworkElement)logo).ToolTip = "Sposta giochi · Sviluppata da Lucytek"; ((FrameworkElement)logo).HorizontalAlignment = HorizontalAlignment.Center; ((FrameworkElement)logo).Margin = new Thickness(0, 0, 0, 18); nav.Children.Add(logo); }
            else nav.Children.Add(Row(logo, T("Sposta giochi", 16, true).M(10, 4, 0, 0)).M(4, 0, 0, 20));

            void Item(string key, string glyph, string label, int badge = 0)
            {
                var sel = view == key;
                UIElement content;
                if (mini)
                {
                    var g = new Grid { Width = 24, Height = 24 };
                    g.Children.Add(Glyph(glyph, sel ? Accent : Ink));
                    if (badge > 0)
                        g.Children.Add(new Border
                        {
                            Background = Accent, CornerRadius = new CornerRadius(7), MinWidth = 14, Height = 14,
                            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                            Margin = new Thickness(0, -6, -8, 0),
                            Child = new TextBlock { Text = badge.ToString(), FontSize = 9.5, FontWeight = FontWeights.SemiBold, Foreground = OnAccent, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(3, 0, 3, 0) },
                        });
                    content = g;
                }
                else
                {
                    var row = new DockPanel();
                    if (badge > 0) { var p = Pill(badge.ToString(), OnAccent, Accent); DockPanel.SetDock(p, Dock.Right); row.Children.Add(p); }
                    var ic = Glyph(glyph, sel ? Accent : Ink); ic.Margin = new Thickness(0, 0, 12, 0);
                    DockPanel.SetDock(ic, Dock.Left); row.Children.Add(ic);
                    row.Children.Add(T(label, 14, sel, sel ? Accent : Ink, false));
                    content = row;
                }
                var b = new Border
                {
                    Child = content, Padding = mini ? new Thickness(0, 10, 0, 10) : new Thickness(12, 9, 10, 9), CornerRadius = new CornerRadius(8),
                    Background = sel ? Surface : Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2),
                    Cursor = busy ? Cursors.No : Cursors.Hand, Opacity = busy && !sel ? 0.5 : 1,
                    ToolTip = mini ? label + (badge > 0 ? " (" + badge + ")" : "") : null,
                };
                if (!sel)
                {
                    b.MouseEnter += (s, e) => { if (!busy) b.Background = AccentSoft; };
                    b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
                }
                b.MouseLeftButtonUp += (s, e) =>
                {
                    if (busy) return;
                    if (key != view) { picked.Clear(); dest = null; }
                    doneView = null; confirmKey = null; view = key; Render();
                };
                nav.Children.Add(b);
            }
            Item("giochi", "", "Giochi");
            Item("libera", "", "Libera spazio");
            Item("pulizia", "", "Pulizia");
            Item("consigli", "", "Consigli", Tips().Count);
            Item("cronologia", "", "Cronologia");
            Item("copie", "", "Copie di sicurezza", st.Backups.Count);
            Item("impostazioni", "", "Impostazioni");
        }

        // ================= Giochi =================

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
            if (nTips > 0)
            {
                var go = B("Vedi i consigli", () => { if (busy) return; picked.Clear(); dest = null; view = "consigli"; Render(); }, true);
                DockPanel.SetDock(go, Dock.Right);
                var al = new DockPanel(); al.Children.Add(go);
                al.Children.Add(T("💡 " + (nTips == 1 ? "1 consiglio" : nTips + " consigli") + " per sistemare meglio i tuoi giochi tra i dischi.", 13.5, false, Ink).M(0, 4, 10, 0));
                top.Children.Add(Card(al, AccentSoft, Accent, 12).M(0, 0, 0, 10));
            }

            // avviso sopra la lista
            // i giochi dei launcher che si spostano col collegamento non sono un problema: lo spiega il riquadro nel dettaglio
            var problems = games.Select(x => new { g = x, i = Issue(x) }).Where(x => x.i.level == "bad" || (x.i.level == "warn" && x.g.Launcher == Launcher.Manuale)).ToList();
            if (problems.Count > 0 && !hideAlert)
            {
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
                        link.MouseLeftButtonUp += (s, e) => { if (busy) return; picked.Clear(); picked.Add(id); dest = null; Render(); };
                        names.Children.Add(link);
                    }
                    body.Children.Add(Col(T(grp.Key, 12.5, false, Ink), names).M(0, 8, 0, 0));
                }
                var bad = problems.Any(p => p.i.level == "bad");
                var title = problems.Count == 1 ? "1 gioco con un avviso" : problems.Count + " giochi con un avviso";
                var hide = B("Nascondi", () => { hideAlert = true; Render(); });
                DockPanel.SetDock(hide, Dock.Right);
                var hd = new DockPanel(); hd.Children.Add(hide); hd.Children.Add(T(title, 14, true, bad ? Bad : Warn));
                top.Children.Add(Card(Col(hd, body), bad ? BadSoft : WarnSoft, bad ? BadLine : WarnLine, 12));
            }

            // filtri
            var q = new TextBox { Text = query, Padding = new Thickness(8, 6, 8, 6), FontSize = 13.5, MinWidth = 180, ToolTip = "Cerca per nome" };
            var hint = T("Cerca un gioco", 13.5, false, Muted, false);
            hint.IsHitTestVisible = false; hint.Margin = new Thickness(11, 0, 0, 0); hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Visibility = query == "" ? Visibility.Visible : Visibility.Collapsed;
            q.TextChanged += (s, e) => { query = q.Text; hint.Visibility = q.Text == "" ? Visibility.Visible : Visibility.Collapsed; FillRows(); };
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
            so.SelectionChanged += (s, e) => { sort = so.SelectedIndex == 1 ? "dim" : so.SelectedIndex == 2 ? "data" : "nome"; FillRows(); };
            // ricerca su una riga intera, sotto i tre menu larghi uguali: così niente resta schiacciato
            var qg = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            q.MinWidth = 0; qg.Children.Add(q); qg.Children.Add(hint);
            top.Children.Add(qg);
            var fg = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            for (int c = 0; c < 3; c++) fg.ColumnDefinitions.Add(new ColumnDefinition());
            fd.MinWidth = fl.MinWidth = so.MinWidth = 0; fd.Margin = new Thickness(0);
            fg.Children.Add(fd); Grid.SetColumn(fl, 1); fg.Children.Add(fl); Grid.SetColumn(so, 2); fg.Children.Add(so);
            top.Children.Add(fg);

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
                dp.Children.Add(cb); dp.Children.Add(right); dp.Children.Add(mid);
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
                card.KeyDown += (s, e) => { if (e.Key == Key.Enter || e.Key == Key.Space) { if (view == "libera") Toggle(id); else Open(id); e.Handled = true; } };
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
            picked.Clear(); picked.Add(id); dest = null; doneView = null; Refresh();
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

        // ================= Dettaglio / coda =================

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
            p.Children.Add(Row(go, B("Annulla selezione", () => { picked.Clear(); dest = null; Render(); })).M(0, 6, 0, 0));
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
            if (g.UseJunction && !st.Settings.AllowJunction) acts.Children.Add(B("Apri impostazioni", () => { picked.Clear(); view = "impostazioni"; Render(); }));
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
            var t = T(v, 13); Grid.SetColumn(t, 1); g.Children.Add(t);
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
            b.MouseLeftButtonUp += (s, e) => { if (!usable || busy) return; dest = d.Letter; RenderDet(); };
            return b;
        }

        // ================= Spostamento =================

        async Task StartMove()
        {
            var target = drives.FirstOrDefault(d => d.Letter == dest);
            if (target == null || busy) return;
            var queue = games.Where(x => picked.Contains(x.Id) && Movable(x) && Checks.ForDrive(x, target) == null).ToList();
            var skipped = games.Where(x => picked.Contains(x.Id)).Except(queue).ToList();
            if (queue.Count == 0) return;

            busy = true;
            // un controllo in sottofondo che sta cancellando una copia di sicurezza finisce prima di cominciare
            while (checkingLaunches) await Task.Delay(200);
            cts = new CancellationTokenSource();
            RenderNav();
            FillRows();
            var results = new List<(Game g, MoveOutcome o)>();
            var stopped = false;

            // schermata di avanzamento a tutta larghezza, come nell'anteprima
            var tgt = target;
            var mv = new MoveView(queue, st.Settings,
                g => { try { return Mover.TargetFor(g, tgt); } catch { return tgt.RootPath; } },
                g => Checks.EstimateSeconds(Math.Max(0, g.SizeBytes), DriveOf(g), tgt) * (st.Settings.Verify ? 2 : 1) + 2,
                () => cts?.Cancel());
            ShowMain(mv.Root);

            try
            {
                var mover = new Mover(st);
                for (int i = 0; i < queue.Count; i++)
                {
                    var g = queue[i];
                    mv.StartGame(i, g);
                    var prog = new Progress<MoveProgress>(mv.Report);
                    var token = cts.Token;
                    MoveOutcome o;
                    try { o = await Task.Run(() => mover.Move(g, target, prog, token)); }
                    catch (Exception ex) { o = new MoveOutcome { Error = ex.Message }; }
                    mv.GameDone(i, o.Ok);
                    results.Add((g, o));
                    if (o.Cancelled) { stopped = true; break; }
                    // annullato mentre il gioco era già alla fine: questo è finito bene, ma non comincio il prossimo
                    if (token.IsCancellationRequested) { stopped = true; break; }
                    if (!o.Ok && !st.Settings.ContinueOnError && i + 1 < queue.Count) { stopped = true; break; }
                    // aggiorno lo spazio libero del disco di arrivo per i controlli successivi
                    drives = await Task.Run(() => SystemUtil.GetDrives());
                    target = drives.FirstOrDefault(d => d.Letter == dest) ?? target;
                }
            }
            finally
            {
                mv.Stop();
                cts.Dispose(); cts = null;
            }
            if (EndBusy()) return;
            doneView = DoneBox(results, queue.Skip(results.Count).ToList(), skipped, stopped);
            if (view == "consigli")
            {
                // dalla pagina Consigli: resto lì e scrivo com'è andata
                var r0 = results.FirstOrDefault();
                tipMsg = r0.o == null ? null : r0.o.Ok ? "✓ " + r0.g.Name + " spostato su " + target.Letter + (r0.o.Entry.Junction ? " (nel vecchio percorso c'è un collegamento: non cancellarlo)" : "")
                                                      : "Non spostato: " + r0.g.Name + ": " + r0.o.Error;
                doneView = null;
            }
            picked.Clear(); dest = null;
            await Reload();
        }

        UIElement DoneBox(List<(Game g, MoveOutcome o)> results, List<Game> notStarted, List<Game> skipped, bool stopped)
        {
            var ok = results.Where(r => r.o.Ok).ToList();
            var bad = results.Where(r => !r.o.Ok).ToList();
            var where = dest;
            string title = ok.Count == 0 ? "Nessun gioco spostato"
                : ok.Count == 1 && results.Count == 1 ? ok[0].g.Name + " è stato spostato"
                : (ok.Count == 1 ? "1 gioco spostato" : ok.Count + " giochi spostati") + (bad.Count > 0 ? ", " + bad.Count + " non riuscit" + (bad.Count == 1 ? "o" : "i") : "");
            var p = new StackPanel();
            p.Children.Add(T(title, 20, true, ok.Count > 0 && bad.Count == 0 ? Ok : Ink));
            foreach (var r in ok)
            {
                var txt = "• " + r.g.Name + " → " + r.o.Entry.ToPath;
                p.Children.Add(T(txt, 13, false, Ink).M(0, 6, 0, 0));
                if (r.o.Backup != null)
                    p.Children.Add(T("  La cartella originale è conservata sul disco " + PathUtil.DriveOf(r.o.Backup.BackupPath) + " come copia di sicurezza (" + PathUtil.Size(r.o.Backup.SizeBytes) + "). Viene cancellata al primo avvio riuscito del gioco; fino ad allora puoi annullare dalla Cronologia.", 12.5, false, Muted));
                if (r.o.Entry.Junction)
                    p.Children.Add(T("  Nel percorso originale c'è un collegamento al gioco: non cancellarlo.", 12.5, false, Warn));
                if (!string.IsNullOrEmpty(r.o.Note)) p.Children.Add(T("  " + r.o.Note, 12.5, false, Warn));
            }
            foreach (var r in bad) p.Children.Add(T("• " + r.g.Name + ": " + r.o.Error, 13, false, Bad).M(0, 6, 0, 0));
            if (stopped && notStarted.Count > 0) p.Children.Add(T("Non avviati: " + string.Join(", ", notStarted.Select(x => x.Name)), 13, false, Muted).M(0, 6, 0, 0));
            if (skipped.Count > 0) p.Children.Add(T("Saltati: " + string.Join(", ", skipped.Select(x => x.Name)), 13, false, Muted).M(0, 6, 0, 0));
            if (bad.Count > 0) p.Children.Add(T("I giochi non riusciti sono rimasti dov'erano, intatti.", 13, false, Muted).M(0, 6, 0, 0));

            var acts = Row(B("Apri cronologia", () => { doneView = null; view = "cronologia"; Render(); }, true),
                           B("Torna ai giochi", () => { doneView = null; Render(); }));
            if (ok.Count == 1 && results.Count == 1 && ok[0].g.Launcher != Launcher.Manuale)
                acts.Children.Add(B("Apri " + ok[0].g.LauncherName, () => OpenLauncher(ok[0].g)));
            acts.Margin = new Thickness(0, 14, 0, 0);
            p.Children.Add(acts);
            return Card(p, ok.Count > 0 && bad.Count == 0 ? OkSoft : Surface, null, 20);
        }

        static void OpenLauncher(Game g)
        {
            switch (g.Launcher)
            {
                case Launcher.Steam: SystemUtil.StartAsUser("steam://open/games"); break;
                case Launcher.Epic: SystemUtil.StartAsUser("com.epicgames.launcher://"); break;
                case Launcher.Gog: SystemUtil.StartAsUser("goggalaxy://"); break;
            }
        }

        // ================= Cronologia =================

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
            if (autoDeleting.Contains(e.Id)) { MessageBox.Show("Sto cancellando la copia di sicurezza di questo gioco: riprova tra qualche secondo."); return; }
            busy = true;
            string err;
            try
            {
                while (checkingLaunches) await Task.Delay(200);
                var running = await Task.Run(() => SystemUtil.RunningExePaths());
                if (SystemUtil.AnyRunningUnder(running, e.ToPath)) { busy = false; MessageBox.Show("Il gioco è aperto: chiudilo prima."); Render(); return; }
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

        // ================= Copie di sicurezza =================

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
            if (list.Count == 0) { busy = false; Render(); return; }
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

        // ================= Impostazioni =================

        UIElement SettingsView()
        {
            var s = st.Settings;
            var p = new StackPanel { Margin = new Thickness(28, 20, 28, 20), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
            p.Children.Add(T("Impostazioni", 22, true).M(0, 0, 0, 14));
            void Opt(string title, string desc, bool value, Action<bool> set)
            {
                var cb = new CheckBox { IsChecked = value, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 12, 0) };
                cb.Click += (o, e) => { set(cb.IsChecked == true); Save(); };
                var dp = new DockPanel();
                DockPanel.SetDock(cb, Dock.Left);
                dp.Children.Add(cb);
                dp.Children.Add(Col(T(title, 14.5, true), T(desc, 12.5, false, Muted)));
                p.Children.Add(Card(dp, null, null, 14));
            }
            // Tema: tre pulsanti, quello scelto è evidenziato
            var cur = s.Theme ?? "auto";
            var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var (key, label) in new[] { ("auto", "Come Windows"), ("chiaro", "Chiaro"), ("scuro", "Scuro") })
                themeRow.Children.Add(B(label, () => { if (s.Theme == key) return; s.Theme = key; Save(); ApplyTheme(); }, cur == key));
            p.Children.Add(Card(Col(T("Tema", 14.5, true),
                T(cur == "auto" ? "Segue il tema scelto in Windows (ora " + (Ui.WindowsIsDark() ? "scuro" : "chiaro") + ")." : "Usa sempre il tema " + cur + ".", 12.5, false, Muted),
                themeRow), null, null, 14));
            Opt("Verifica i file dopo la copia", "Rilegge ogni file copiato e lo confronta con l'originale. Più lento, ma sicuro.", s.Verify, v => s.Verify = v);
            Opt("Conserva la vecchia cartella fino al primo avvio", "Cancella l'originale solo dopo che il gioco si è avviato correttamente dalla nuova posizione.", s.KeepBackup, v => s.KeepBackup = v);
            Opt("Chiudi da solo i launcher prima di spostare", "Il launcher del gioco (Steam, Epic, GOG, Ubisoft, EA e gli altri) viene chiuso prima dello spostamento. Riaprilo tu quando ha finito.", s.CloseLaunchers, v => s.CloseLaunchers = v);
            Opt("Permetti i collegamenti", "Per i giochi che funzionano solo nel percorso originale: li sposto e lascio un collegamento al loro posto.", s.AllowJunction, v => s.AllowJunction = v);
            Opt("Crea un punto di ripristino", "Prima di ogni spostamento chiede a Windows un punto di ripristino (se è attivo).", s.RestorePoint, v => s.RestorePoint = v);
            Opt("Continua la coda se un gioco non riesce", "Se è spento, la coda si ferma al primo errore.", s.ContinueOnError, v => s.ContinueOnError = v);
            if (st.Settings.IgnoredTips.Count > 0)
            {
                var n = st.Settings.IgnoredTips.Count;
                var rs = B("Mostrali di nuovo", () => { st.Settings.IgnoredTips.Clear(); Save(); Render(); });
                DockPanel.SetDock(rs, Dock.Right);
                var dp = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
                dp.Children.Add(rs);
                dp.Children.Add(Col(T("Consigli nascosti", 14, true), T((n == 1 ? "1 consiglio nascosto" : n + " consigli nascosti") + " con \"Non mostrarlo più\".", 12.5, false, Muted)));
                p.Children.Add(Card(dp, null, null, 12));
            }
            if (st.ManualGames.Count > 0)
            {
                p.Children.Add(T("Giochi aggiunti a mano", 16, true).M(0, 10, 0, 8));
                foreach (var m in st.ManualGames.ToList())
                {
                    var rm = B("Togli dalla lista", () => { st.ManualGames.Remove(m); Save(); _ = Reload(); });
                    DockPanel.SetDock(rm, Dock.Right);
                    var dp = new DockPanel();
                    dp.Children.Add(rm);
                    dp.Children.Add(Col(T(m.Name + (m.UseJunction ? " · con collegamento" : ""), 14, true), T(m.Path, 12.5, false, Muted)));
                    p.Children.Add(Card(dp, null, null, 12));
                }
            }
            p.Children.Add(T("Dati del programma: " + Store.DataDir, 12, false, Muted).M(0, 10, 0, 0));
            return new ScrollViewer { Content = p, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
    }

    static class UiExt
    {
        public static FrameworkElement Centered(this FrameworkElement e)
        {
            e.HorizontalAlignment = HorizontalAlignment.Center;
            e.VerticalAlignment = VerticalAlignment.Center;
            return e;
        }
    }
}
