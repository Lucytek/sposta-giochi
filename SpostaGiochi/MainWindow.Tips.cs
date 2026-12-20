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
    // Pagina Consigli.
    public partial class MainWindow
    {
        /// <summary>Consigli nascosti con "Non ora": tornano alla prossima apertura del programma.</summary>
        readonly HashSet<string> laterTips = new HashSet<string>();
        readonly Dictionary<string, string> tipDest = new Dictionary<string, string>();
        string tipMsg;
        /// <summary>Vero se tipMsg racconta uno spostamento non riuscito: solo allora è rosso.</summary>
        bool tipFailed;

        List<Tip> Tips()
        {
            if (games == null || drives == null || games.Count == 0) return new List<Tip>();
            return Advisor.Compute(games, drives, st.Settings, DateTime.Now).Where(t => !laterTips.Contains(t.Key)).ToList();
        }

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
            idle.SelectionChanged += (s, e) =>
            {
                st.Settings.IdleDays = opts[idle.SelectedIndex].Item1;
                tipMsg = null;
                Save();
                Render();
            };
            var show = new CheckBox { Content = "mostra i consigli anche nella pagina Giochi", IsChecked = st.Settings.TipsInGames, VerticalAlignment = VerticalAlignment.Center, Foreground = Ink, Margin = new Thickness(6, 0, 0, 0) };
            show.Click += (s, e) => { st.Settings.TipsInGames = show.IsChecked == true; Save(); };
            var set = new WrapPanel();
            set.Children.Add(T("Considero \"fermo\" un gioco non aperto da", 13, false, Ink, false).M(0, 4, 0, 0));
            set.Children.Add(idle);
            set.Children.Add(T("·", 13, false, Muted, false).M(0, 4, 0, 0));
            set.Children.Add(show);
            p.Children.Add(Card(set, null, null, 12).M(0, 0, 0, 12));
            if (tipMsg != null) p.Children.Add(T(tipMsg, 13.5, true, tipFailed ? Bad : Ok).M(0, 0, 0, 10));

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
                combo.SelectionChanged += (s, e) =>
                {
                    if (combo.SelectedItem is ComboBoxItem ci) { tipDest[t.Key] = (string)ci.Tag; Render(); }
                };
                var chip = new Border { Background = Side, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3), Child = T(g.Drive + " " + (from?.Label ?? ""), 13, false, Ink, false), VerticalAlignment = VerticalAlignment.Center };
                var flow = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
                flow.Children.Add(chip);
                flow.Children.Add(T("→", 14, false, Muted, false).M(8, 2, 0, 0));
                flow.Children.Add(combo);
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
                acts.Children.Add(B("Libera spazio su " + letter, () =>
                {
                    if (busy) return;
                    lDrive = letter;
                    lSort = "old";
                    lQuery = "";
                    picked.Clear();
                    dest = null;
                    doneView = null;
                    view = "libera";
                    Render();
                }, true));
            }
            acts.Children.Add(B("Non ora", () =>
            {
                laterTips.Add(t.Key);
                tipFailed = false;
                tipMsg = "Nascosto fino alla prossima apertura del programma.";
                Render();
            }).M(8, 0, 0, 0));
            var never = B("Non mostrarlo più", () =>
            {
                st.Settings.IgnoredTips.Add(t.Key);
                Save();
                tipFailed = false;
                tipMsg = "Non te lo mostrerò più (si può ripristinare dalle Impostazioni).";
                Render();
            });
            never.Background = Brushes.Transparent; never.BorderThickness = new Thickness(0);
            acts.Children.Add(never.M(8, 0, 0, 0));
            body.Children.Add(acts);

            var icon = T(t.Icon, 22, false, Ink, false);
            icon.Width = 40;
            icon.VerticalAlignment = VerticalAlignment.Top;
            var dp = new DockPanel();
            DockPanel.SetDock(icon, Dock.Left);
            dp.Children.Add(icon);
            dp.Children.Add(body);
            var (bg, line) = t.Type == "full" ? (WarnSoft, WarnLine) : t.Type == "fast" ? (AccentSoft, Accent) : ((Brush)null, (Brush)null);
            return Card(dp, bg, line, 16).M(0, 0, 0, 10);
        }

        async Task MoveFromTip(Tip t, string letter)
        {
            if (busy || t.Game == null) return;
            picked.Clear();
            picked.Add(t.Game.Id);
            dest = letter;
            tipMsg = null;
            await StartMove();
        }

        string Minutes(Game g, DriveModel to) =>
            PathUtil.Duration(Checks.EstimateSeconds(Math.Max(0, g.SizeBytes), DriveOf(g), to) * (st.Settings.Verify ? 2 : 1));
    }
}
