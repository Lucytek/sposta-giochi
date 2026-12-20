using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Pagina Impostazioni.
    public partial class MainWindow
    {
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
                themeRow.Children.Add(B(label, () =>
                {
                    if (s.Theme == key) return;
                    s.Theme = key;
                    Save();
                    ApplyTheme();
                }, cur == key));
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
                var rs = B("Mostrali di nuovo", () =>
                {
                    st.Settings.IgnoredTips.Clear();
                    Save();
                    Render();
                });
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
                    var rm = B("Togli dalla lista", () =>
                    {
                        st.ManualGames.Remove(m);
                        Save();
                        _ = Reload();
                    });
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
}
