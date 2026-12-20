using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SpostaGiochi.Core;

namespace SpostaGiochi
{
    // Controlli in sottofondo: primo avvio dopo lo spostamento e ultima volta giocato.
    public partial class MainWindow
    {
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

        DateTime lastTrack;

        /// <summary>Ogni minuto guardo quali giochi sono aperti e me lo segno.</summary>
        async Task TrackPlaying()
        {
            if (busy || games == null || games.Count == 0 || (DateTime.UtcNow - lastTrack).TotalSeconds < 60) return;
            lastTrack = DateTime.UtcNow;
            List<string> running;
            try { running = await Task.Run(() => SystemUtil.RunningExePaths()); } catch { return; }
            if (busy) return;
            var now = DateTime.Now; var changed = false;
            foreach (var g in games.Where(x => x.Launcher != Launcher.Xbox))
            {
                if (!SystemUtil.AnyRunningUnder(running, g.InstallPath)) continue;
                var e = st.LastSeen.FirstOrDefault(x => x.GameId == g.Id);
                if (e == null) st.LastSeen.Add(e = new SeenEntry { GameId = g.Id });
                e.Date = now;
                g.LastPlayed = now;
                changed = true;
            }
            if (changed) Save();
        }
    }
}
