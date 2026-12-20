using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Menu laterale.
    public partial class MainWindow
    {
        void RenderNav()
        {
            nav.Children.Clear();
            var mini = st.Settings.SidebarCollapsed;
            sideCol.Width = new GridLength(mini ? 64 : 220);
            side.Padding = mini ? new Thickness(8, 12, 8, 12) : new Thickness(12, 12, 12, 12);

            nav.Children.Add(NavToggle(mini));
            // firma in fondo al menu; col menu ristretto resta solo nel suggerimento del logo
            credit.Foreground = Muted; credit.Visibility = mini ? Visibility.Collapsed : Visibility.Visible;

            UIElement logo = appIcon != null
                ? (UIElement)new Image { Source = appIcon, Width = 30, Height = 30 }
                : new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(8), Background = Accent };
            if (mini)
            {
                ((FrameworkElement)logo).ToolTip = "Sposta giochi · Sviluppata da Lucytek";
                ((FrameworkElement)logo).HorizontalAlignment = HorizontalAlignment.Center;
                ((FrameworkElement)logo).Margin = new Thickness(0, 0, 0, 18);
                nav.Children.Add(logo);
            }
            else nav.Children.Add(Row(logo, T("Sposta giochi", 16, true).M(10, 4, 0, 0)).M(4, 0, 0, 20));

            nav.Children.Add(NavItem("giochi", "", "Giochi", mini));
            nav.Children.Add(NavItem("libera", "", "Libera spazio", mini));
            nav.Children.Add(NavItem("pulizia", "", "Pulizia", mini));
            nav.Children.Add(NavItem("consigli", "", "Consigli", mini, Tips().Count));
            nav.Children.Add(NavItem("cronologia", "", "Cronologia", mini));
            nav.Children.Add(NavItem("copie", "", "Copie di sicurezza", mini, st.Backups.Count));
            nav.Children.Add(NavItem("impostazioni", "", "Impostazioni", mini));
        }

        static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        static TextBlock Glyph(string g, Brush fg) => new TextBlock
        {
            Text = g, FontFamily = IconFont, FontSize = 17, Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        };

        /// <summary>Pulsante per restringere o allargare il menu.</summary>
        UIElement NavToggle(bool mini)
        {
            var toggle = new Border
            {
                Child = Glyph("", Muted), Width = 40, Height = 36, CornerRadius = new CornerRadius(8),
                Background = Brushes.Transparent, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = mini ? "Allarga il menu" : "Restringi il menu", Margin = new Thickness(0, 0, 0, 10),
            };
            toggle.MouseEnter += (s, e) => toggle.Background = Surface;
            toggle.MouseLeave += (s, e) => toggle.Background = Brushes.Transparent;
            toggle.MouseLeftButtonUp += (s, e) =>
            {
                st.Settings.SidebarCollapsed = !st.Settings.SidebarCollapsed;
                Save();
                RenderNav();
            };
            return toggle;
        }

        /// <summary>Voce del menu; "badge" è il numero nel pallino (0 = niente pallino).</summary>
        UIElement NavItem(string key, string glyph, string label, bool mini, int badge = 0)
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
                if (badge > 0)
                {
                    var p = Pill(badge.ToString(), OnAccent, Accent);
                    DockPanel.SetDock(p, Dock.Right);
                    row.Children.Add(p);
                }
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
                doneView = null;
                confirmKey = null;
                view = key;
                Render();
            };
            return b;
        }
    }
}
