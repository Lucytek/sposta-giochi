using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    /// <summary>
    /// Schermata di avanzamento dello spostamento, come nell'anteprima:
    /// percentuale grande, barra, file corrente, caselle con copiati / file / velocità / tempo rimasto,
    /// elenco delle fasi a destra e, per la coda, l'elenco dei giochi.
    /// </summary>
    class MoveView
    {
        // Peso della verifica rispetto alla copia (rileggere è più veloce che copiare).
        const double VerifyWeight = 1.0;

        readonly List<Game> queue;
        readonly Settings s;
        readonly Func<Game, string> targetOf;
        readonly Func<Game, double> estimate;
        public UIElement Root { get; }

        readonly TextBlock title = T("", 24, true);
        readonly TextBlock path = Mono("");
        readonly TextBlock totalLine = T("", 13, false, Muted);
        readonly TextBlock percent = new TextBlock { FontSize = 52, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 0) };
        readonly ProgressBar bar = Bar(0);
        readonly TextBlock file = Mono("");
        readonly TextBlock vCopied = Val(), vFiles = Val(), vSpeed = Val(), vLeft = Val();
        readonly StackPanel stagesPanel = new StackPanel();
        readonly StackPanel queuePanel = new StackPanel();
        readonly Button stop;

        int current = -1;
        List<string> stageKeys = new List<string>();
        int stageIndex = -1;
        readonly DateTime started = DateTime.Now;
        DateTime gameStarted;
        readonly DispatcherTimer timer;

        // velocità: misurata sugli ultimi 30 secondi e mescolata con la media della fase,
        // così i tratti con tanti file piccoli non fanno saltare la stima
        double rate;          // velocità usata per il resto della fase in corso (byte/s)
        double copySecs;      // durata della copia, usata per stimare la verifica
        double stageLeft = double.NaN;   // stima del resto della fase in corso
        readonly Queue<(DateTime t, long b)> samples = new Queue<(DateTime, long)>();
        DateTime stageStarted;
        string lastStage;
        MoveProgress last;
        double shownLeft = double.NaN;   // tempo rimasto mostrato, cambia con gradualità
        DateTime lastTick;

        public MoveView(List<Game> queue, Settings settings, Func<Game, string> targetOf, Func<Game, double> estimate, Action cancel)
        {
            this.queue = queue; s = settings; this.targetOf = targetOf; this.estimate = estimate;
            percent.Foreground = Ink;
            stop = B(queue.Count > 1 ? "Ferma e ripristina" : "Annulla e ripristina", () =>
            {
                stop.IsEnabled = false;
                stop.Content = "Annullo e rimetto tutto com'era…";
                cancel();
            });

            // colonna sinistra: numeri
            var tiles = new UniformGrid { Columns = 2, Margin = new Thickness(0, 14, 0, 14) };
            tiles.Children.Add(Tile("Copiati", vCopied));
            tiles.Children.Add(Tile("File", vFiles));
            tiles.Children.Add(Tile("Velocità", vSpeed));
            tiles.Children.Add(Tile("Tempo rimasto", vLeft));
            var left = Col(percent, bar, file.M(0, 2, 0, 0), tiles, Row(stop));

            // colonna destra: fasi e coda
            var right = Col(stagesPanel, queuePanel);

            var grid = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 260 });
            grid.Children.Add(left);
            Grid.SetColumn(right, 2); grid.Children.Add(right);

            var page = Col(title, path.M(0, 8, 0, 0), totalLine.M(0, 6, 0, 0), grid);
            page.Margin = new Thickness(32, 26, 32, 26);
            page.MaxWidth = 1100;
            page.HorizontalAlignment = HorizontalAlignment.Left;
            // larghezza fissa: dipende solo dalla finestra, non dalla lunghezza dei nomi dei file
            var sv = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            sv.SizeChanged += (o, e) => page.Width = Math.Max(300, Math.Min(page.MaxWidth, sv.ViewportWidth > 0 ? sv.ViewportWidth : sv.ActualWidth) - page.Margin.Left - page.Margin.Right);
            Root = sv;

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (o, e) => UpdateTimes();
            lastTick = DateTime.Now;
            timer.Start();
        }

        public void Stop() => timer.Stop();

        static TextBlock Mono(string t) => new TextBlock
        {
            Text = t, FontFamily = new FontFamily("Cascadia Mono, Consolas"), FontSize = 12.5,
            Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        static TextBlock Val() => T("—", 15, true, null, false);

        static Border Tile(string label, TextBlock value) => new Border
        {
            BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 8, 8),
            Child = Col(T(label, 12, false, Muted), value.M(0, 2, 0, 0)),
        };

        // ---------------- fasi ----------------

        static string Label(string key)
        {
            switch (key)
            {
                case "Controllo": return "Controllo spazio e permessi";
                case "Copia di sicurezza": return "Copia di sicurezza della cartella originale";
                default: return key;
            }
        }

        List<string> StagesFor(Game g)
        {
            var l = new List<string> { "Controllo" };
            if (s.RestorePoint) l.Add("Punto di ripristino");
            l.Add("Copia dei file");
            if (s.Verify) l.Add("Verifica dei file");
            l.Add(Mover.UpdateStageName(g));
            l.Add(s.KeepBackup ? "Copia di sicurezza" : "Rimozione dell'originale");
            return l;
        }

        void RenderStages()
        {
            stagesPanel.Children.Clear();
            for (int i = 0; i < stageKeys.Count; i++)
            {
                var state = i < stageIndex ? 2 : i == stageIndex ? 1 : 0; // 2 fatto, 1 in corso, 0 da fare
                var row = new DockPanel();
                var icon = StageIcon(state);
                DockPanel.SetDock(icon, Dock.Left);
                row.Children.Add(icon);
                var text = T(Label(stageKeys[i]), 14, state == 1, state == 0 ? Muted : Ink);
                text.VerticalAlignment = VerticalAlignment.Center;
                text.Margin = new Thickness(12, 0, 0, 0);
                row.Children.Add(text);
                stagesPanel.Children.Add(new Border
                {
                    Child = row, Padding = new Thickness(10, 11, 10, 11), CornerRadius = new CornerRadius(8),
                    Background = state == 1 ? AccentSoft : Brushes.Transparent, Margin = new Thickness(0, 0, 0, 4),
                });
            }
        }

        static FrameworkElement StageIcon(int state)
        {
            const double size = 22;
            if (state == 2)
            {
                var g = new Grid { Width = size, Height = size };
                g.Children.Add(new Ellipse { Fill = Ok });
                g.Children.Add(new Path
                {
                    Data = Geometry.Parse("M6.5,11.5 L9.8,14.8 L15.8,8"), Stroke = Surface, StrokeThickness = 2.2,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                });
                return g;
            }
            if (state == 1)
            {
                // cerchio che gira
                var arc = new Ellipse
                {
                    Width = size, Height = size, Stroke = Accent, StrokeThickness = 2.4,
                    StrokeDashArray = new DoubleCollection { 5, 3.2 }, StrokeDashCap = PenLineCap.Round,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                };
                var rt = new RotateTransform();
                arc.RenderTransform = rt;
                rt.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.1)) { RepeatBehavior = RepeatBehavior.Forever });
                return arc;
            }
            return new Ellipse { Width = size, Height = size, Stroke = Muted, StrokeThickness = 1.6 };
        }

        void RenderQueue(Dictionary<int, bool> results)
        {
            queuePanel.Children.Clear();
            if (queue.Count < 2) return;
            queuePanel.Children.Add(T("Coda", 14, true).M(4, 18, 0, 6));
            for (int i = 0; i < queue.Count; i++)
            {
                string state; Brush fg;
                if (results.TryGetValue(i, out var ok)) { state = ok ? "Spostato" : "Non riuscito"; fg = ok ? Ok : Bad; }
                else if (i == current) { state = "In corso"; fg = Accent; }
                else { state = "In attesa"; fg = Muted; }
                var dp = new DockPanel { Margin = new Thickness(4, 4, 4, 4) };
                var st = T(state, 12.5, true, fg, false); DockPanel.SetDock(st, Dock.Right); dp.Children.Add(st);
                var size = T(PathUtil.Size(queue[i].SizeBytes), 12.5, false, Muted, false).M(0, 0, 12, 0);
                DockPanel.SetDock(size, Dock.Right); dp.Children.Add(size);
                dp.Children.Add(T(queue[i].Name, 13.5, i == current, Ink, false));
                queuePanel.Children.Add(dp);
            }
        }

        readonly Dictionary<int, bool> done = new Dictionary<int, bool>();

        // ---------------- eventi dallo spostamento ----------------

        public void StartGame(int i, Game g)
        {
            current = i;
            gameStarted = DateTime.Now;
            last = null; lastStage = null; rate = 0; copySecs = 0; stageLeft = double.NaN; samples.Clear(); shownLeft = double.NaN;
            title.Text = queue.Count > 1 ? $"Sposto {g.Name} ({i + 1} di {queue.Count})" : "Sposto " + g.Name;
            path.Text = g.InstallPath + "  →  " + targetOf(g);
            stageKeys = StagesFor(g);
            stageIndex = 0;
            percent.Text = "0%"; bar.Value = 0; file.Text = "";
            vCopied.Text = "0 GB di " + PathUtil.Size(g.SizeBytes);
            vFiles.Text = "—"; vSpeed.Text = "—";
            RenderStages();
            RenderQueue(done);
            UpdateTimes();
        }

        public void GameDone(int i, bool ok)
        {
            done[i] = ok;
            if (ok) { stageIndex = stageKeys.Count; RenderStages(); percent.Text = "100%"; bar.Value = 1; }
            RenderQueue(done);
        }

        public void Report(MoveProgress m)
        {
            var idx = stageKeys.IndexOf(m.Stage);
            if (idx >= 0 && idx != stageIndex) { stageIndex = idx; RenderStages(); }
            if (m.Stage != lastStage)
            {
                lastStage = m.Stage; samples.Clear(); stageStarted = DateTime.Now;
            }
            if (m.Total <= 0) return;
            last = m;

            var now = DateTime.Now;
            samples.Enqueue((now, m.Done));
            while (samples.Count > 2 && (now - samples.Peek().t).TotalSeconds > 30) samples.Dequeue();
            var first = samples.Peek();
            var win = (now - first.t).TotalSeconds;
            var stageSecs = (now - stageStarted).TotalSeconds;
            if (win >= 1 && stageSecs >= 1)
            {
                var winRate = (m.Done - first.b) / win;
                var avg = m.Done / stageSecs;
                rate = stageSecs < 10 ? winRate : 0.5 * winRate + 0.5 * avg;
            }
            // avanzamento "misto": metà per i GB e metà per il numero di file,
            // così sia i file grandi sia quelli piccolissimi contano in modo giusto
            var pb = (double)m.Done / m.Total;
            var pf = m.FilesTotal > 0 ? (double)m.FilesDone / m.FilesTotal : pb;
            var mixed = 0.5 * pb + 0.5 * pf;
            if (mixed > 0.02 && stageSecs > 3)
            {
                stageLeft = stageSecs * (1 - mixed) / mixed;
                if (m.Stage == "Copia dei file") copySecs = stageSecs / mixed;   // durata prevista della copia intera
            }
            var verifying = m.Stage == "Verifica dei file";
            var weightTotal = 1 + (s.Verify ? VerifyWeight : 0);
            var doneUnits = verifying ? 1 + VerifyWeight * m.Done / m.Total : (double)m.Done / m.Total;
            var frac = Math.Min(0.99, doneUnits / weightTotal);
            percent.Text = (int)(frac * 100) + "%";
            bar.Value = frac;
            file.Text = m.CurrentFile ?? "";
            vCopied.Text = (verifying ? "Verificati " : "") + PathUtil.Size(m.Done) + " di " + PathUtil.Size(m.Total);
            vFiles.Text = PathUtil.Number(m.FilesDone) + " di " + PathUtil.Number(m.FilesTotal);
        }

        /// <summary>Tempo rimasto per questo gioco e tempo totale stimato (con il resto della coda). Una volta al secondo.</summary>
        void UpdateTimes()
        {
            var now = DateTime.Now;
            var tick = Math.Max(0, (now - lastTick).TotalSeconds);
            lastTick = now;
            var elapsed = (now - started).TotalSeconds;
            vSpeed.Text = rate > 0 ? (rate / 1e6).ToString("0") + " MB/s" : "—";

            double raw = double.NaN;
            if (last != null && !double.IsNaN(stageLeft))
            {
                var verifying = last.Stage == "Verifica dei file";
                raw = stageLeft + 2;
                // la verifica rilegge tutto: di solito un po' più in fretta della copia
                if (s.Verify && !verifying) raw += copySecs * 0.7;
            }
            else if (current >= 0 && last == null)
                raw = Estimate(queue[current]);

            // niente salti: il valore mostrato scende col tempo e si avvicina alla nuova stima,
            // più in fretta quando la stima migliora
            if (!double.IsNaN(raw))
            {
                if (double.IsNaN(shownLeft)) shownLeft = raw;
                else
                {
                    shownLeft = Math.Max(0, shownLeft - tick);
                    shownLeft += (raw - shownLeft) * (raw < shownLeft ? 0.4 : 0.2);
                }
            }

            var later = copySecs > 0 && last != null && last.Total > 0 ? last.Total / copySecs : rate;            double leftQueue = 0;
            for (int i = current + 1; i < queue.Count; i++)
                leftQueue += later > 0 ? Math.Max(0, queue[i].SizeBytes) / later * (s.Verify ? 2 : 1) : Estimate(queue[i]);

            vLeft.Text = double.IsNaN(shownLeft) ? "calcolo…" : Nice(shownLeft);
            var total = elapsed + (double.IsNaN(shownLeft) ? 0 : shownLeft) + leftQueue;
            totalLine.Text = "Tempo stimato totale: circa " + Nice(total)
                + " · trascorso " + PathUtil.Duration(elapsed)
                + (queue.Count > 1 && current + 1 < queue.Count ? " · compresi gli altri " + (queue.Count - current - 1) + " giochi della coda" : "");
        }

        /// <summary>Arrotonda: a 5 secondi sotto il minuto, a 10 secondi sotto i 2 minuti, poi al minuto.</summary>
        static string Nice(double secs)
        {
            if (secs < 60) secs = Math.Max(5, Math.Ceiling(secs / 5) * 5);
            else if (secs < 120) secs = Math.Round(secs / 10) * 10;
            else secs = Math.Round(secs / 60) * 60;
            return PathUtil.Duration(secs);
        }
        /// <summary>Stima prima di avere una velocità misurata, in base al tipo dei due dischi.</summary>
        double Estimate(Game g) => estimate(g);
    }
}
