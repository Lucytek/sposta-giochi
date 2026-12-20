using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SpostaGiochi.Core;
using static SpostaGiochi.Ui;

namespace SpostaGiochi
{
    // Elenco dei giochi e dei dischi: ricerca, dimensioni e stato di ogni gioco.
    public partial class MainWindow
    {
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
    }
}
