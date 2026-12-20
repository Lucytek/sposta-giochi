using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Finestra principale: stato, costruzione e scelta della pagina. Ogni pagina ha il suo file MainWindow.*.cs.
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

        public MainWindow(AppState state)
        {
            st = state;
            Title = "Sposta giochi";
            Width = 1180;
            Height = 760;
            MinWidth = 900;
            MinHeight = 560;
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
            DockPanel.SetDock(credit, Dock.Bottom);
            sideDock.Children.Add(credit);
            sideDock.Children.Add(nav);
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

        /// <summary>
        /// Pulsanti con conferma: il primo clic chiede conferma, il secondo conferma.
        /// Un doppio clic veloce non conta come conferma.
        /// </summary>
        bool Confirmed(string key)
        {
            if (confirmKey != key)
            {
                confirmKey = key;
                confirmAt = DateTime.UtcNow;
                Render();
                return false;
            }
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

        // ---------- Tema ----------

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

        // ---------- Schermata attiva ----------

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

        void Save()
        {
            try { Store.Save(st); } catch (Exception ex) { MessageBox.Show("Non riesco a salvare le impostazioni: " + ex.Message, "Sposta giochi", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
    }
}
