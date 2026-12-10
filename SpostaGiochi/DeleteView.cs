using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    /// <summary>
    /// Avanzamento dell'eliminazione delle copie di sicurezza: percentuale, barra, file corrente,
    /// caselle con spazio liberato / copie / file eliminati / tempo rimasto, ed elenco delle copie.
    /// </summary>
    class DeleteView
    {
        readonly List<BackupEntry> list;
        readonly long totalBytes;
        public UIElement Root { get; }

        readonly TextBlock title = T("", 24, true);
        readonly TextBlock sub = T("", 13, false, Muted);
        readonly TextBlock percent = new TextBlock { FontSize = 52, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 0) };
        readonly ProgressBar bar = Bar(0);
        readonly TextBlock file = new TextBlock
        {
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        readonly TextBlock vFreed = Val(), vCopies = Val(), vFiles = Val(), vLeft = Val();
        readonly StackPanel listPanel = new StackPanel();
        readonly DispatcherTimer timer;
        readonly DateTime started = DateTime.Now;
        readonly Dictionary<int, bool> done = new Dictionary<int, bool>();

        int current = -1;
        long bytesBefore;   // byte delle copie già finite
        long bytesNow;      // byte eliminati della copia in corso
        long files;

        public DeleteView(List<BackupEntry> list)
        {
            this.list = list;
            totalBytes = list.Sum(b => Math.Max(0, b.SizeBytes));
            percent.Foreground = Ink;
            file.Foreground = Muted;
            title.Text = list.Count == 1 ? "Elimino la copia di sicurezza di " + list[0].GameName : "Elimino " + list.Count + " copie di sicurezza";
            sub.Text = "Libero " + PathUtil.Size(totalBytes) + ". I giochi spostati non vengono toccati.";

            var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(0, 14, 0, 14) };
            tiles.Children.Add(Tile("Spazio liberato", vFreed));
            tiles.Children.Add(Tile("Copie", vCopies));
            tiles.Children.Add(Tile("File eliminati", vFiles));
            tiles.Children.Add(Tile("Tempo rimasto", vLeft));
            var left = Col(percent, bar, file.M(0, 2, 0, 0), tiles);

            var grid = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
            grid.Children.Add(left);
            Grid.SetColumn(listPanel, 2); grid.Children.Add(listPanel);

            var page = Col(title, sub.M(0, 8, 0, 0), grid);
            page.Margin = new Thickness(32, 26, 32, 26);
            page.MaxWidth = 1100;
            page.HorizontalAlignment = HorizontalAlignment.Left;
            // larghezza fissa: dipende solo dalla finestra, non dalla lunghezza dei nomi dei file
            var sv = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            sv.SizeChanged += (o, e) => page.Width = Math.Max(300, Math.Min(page.MaxWidth, sv.ViewportWidth > 0 ? sv.ViewportWidth : sv.ActualWidth) - page.Margin.Left - page.Margin.Right);
            Root = sv;

            percent.Text = "0%";
            vFreed.Text = "0 GB di " + PathUtil.Size(totalBytes);
            vFiles.Text = "0";
            vLeft.Text = "calcolo…";
            RenderList();
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (o, e) => Update();
            timer.Start();
        }

        public void Stop() => timer.Stop();

        static TextBlock Val() => T("—", 15, true, null, false);

        static Border Tile(string label, TextBlock value) => new Border
        {
            BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 8, 8),
            Child = Col(T(label, 12, false, Muted), value.M(0, 2, 0, 0)),
        };

        void RenderList()
        {
            listPanel.Children.Clear();
            listPanel.Children.Add(T(list.Count == 1 ? "Copia" : "Copie", 14, true).M(4, 0, 0, 6));
            for (int i = 0; i < list.Count; i++)
            {
                string state; Brush fg;
                if (done.TryGetValue(i, out var ok)) { state = ok ? "Eliminata" : "Non riuscita"; fg = ok ? Ok : Bad; }
                else if (i == current) { state = "In corso"; fg = Accent; }
                else { state = "In attesa"; fg = Muted; }
                var dp = new DockPanel { Margin = new Thickness(4, 4, 4, 4) };
                var st = T(state, 12.5, true, fg, false); DockPanel.SetDock(st, Dock.Right); dp.Children.Add(st);
                var size = T(PathUtil.Size(list[i].SizeBytes), 12.5, false, Muted, false).M(0, 0, 12, 0);
                DockPanel.SetDock(size, Dock.Right); dp.Children.Add(size);
                dp.Children.Add(T(list[i].GameName, 13.5, i == current, Ink, false));
                listPanel.Children.Add(new Border
                {
                    Child = dp, CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 4, 6, 4),
                    Background = i == current ? AccentSoft : Brushes.Transparent, Margin = new Thickness(0, 0, 0, 2),
                });
            }
        }

        public void Start(int i)
        {
            current = i; bytesNow = 0;
            vCopies.Text = (i + 1) + " di " + list.Count;
            RenderList();
            Update();
        }

        public void Done(int i, bool ok)
        {
            done[i] = ok;
            bytesBefore += Math.Max(0, list[i].SizeBytes);
            bytesNow = 0;
            RenderList();
            Update();
        }

        /// <summary>Chiamata (già sul thread dell'interfaccia) con i byte e i file eliminati finora nella copia in corso.</summary>
        public void Report(long bytes, long filesSoFar, string path)
        {
            bytesNow = bytes;
            files = filesSoFar;
            file.Text = path ?? "";
            Update();
        }

        void Update()
        {
            var freed = bytesBefore + Math.Min(bytesNow, current >= 0 ? Math.Max(0, list[current].SizeBytes) : 0);
            var frac = totalBytes > 0 ? Math.Min(0.99, (double)freed / totalBytes) : 0;
            if (done.Count == list.Count) frac = 1;
            percent.Text = (int)(frac * 100) + "%";
            bar.Value = frac;
            vFreed.Text = PathUtil.Size(freed) + " di " + PathUtil.Size(totalBytes);
            vFiles.Text = PathUtil.Number(files);
            var secs = (DateTime.Now - started).TotalSeconds;
            vLeft.Text = frac > 0.02 && secs > 1.5 ? PathUtil.Duration(secs / frac - secs) : "calcolo…";
        }
    }
}
