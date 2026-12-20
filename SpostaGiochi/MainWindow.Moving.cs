using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Spostamento della coda e riepilogo finale.
    public partial class MainWindow
    {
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

            // schermata di avanzamento a tutta larghezza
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
                tipFailed = r0.o != null && !r0.o.Ok;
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

            var acts = Row(B("Apri cronologia", () =>
            {
                doneView = null;
                view = "cronologia";
                Render();
            }, true),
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
    }
}
