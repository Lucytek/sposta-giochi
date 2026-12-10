using System;
using System.Collections.Generic;
using System.Linq;

namespace SpostaGiochi.Core
{
    public class Tip
    {
        /// <summary>Chiave stabile, per "Non mostrarlo più".</summary>
        public string Key;
        /// <summary>"full" (disco quasi pieno), "fast" (da mettere sul disco veloce), "idle" (fermo su un disco veloce).</summary>
        public string Type;
        public string Icon, Title, Text;
        public Game Game;
        /// <summary>Disco consigliato (per i consigli su un gioco).</summary>
        public DriveModel To;
        /// <summary>Disco quasi pieno (per "full").</summary>
        public DriveModel Drive;
    }

    /// <summary>Consigli su dove tenere i giochi: quelli usati spesso sul disco veloce, quelli fermi su quello lento.</summary>
    public static class Advisor
    {
        /// <summary>Giocato negli ultimi giorni: conviene il disco più veloce.</summary>
        public const int RecentDays = 7;

        public static string Ago(DateTime when, DateTime now)
        {
            var d = (int)Math.Floor((now.Date - when.Date).TotalDays);
            if (d <= 0) return "oggi";
            if (d == 1) return "ieri";
            if (d < 30) return d + " giorni fa";
            if (d < 365) { var m = (int)Math.Round(d / 30.0); return m <= 1 ? "un mese fa" : m + " mesi fa"; }
            return "più di un anno fa";
        }

        static string Slow(DriveModel d) => d.IsRemovable ? "disco esterno" : d.Kind == DiskKind.HDD ? "disco meccanico" : "disco lento";

        public static List<Tip> Compute(List<Game> games, List<DriveModel> drives, Settings s, DateTime now)
        {
            var tips = new List<Tip>();
            var real = drives.Where(d => d.Letter != "PROVA").ToList();
            DriveModel Of(Game g) => real.FirstOrDefault(d => string.Equals(d.Letter, g.Drive, StringComparison.OrdinalIgnoreCase));
            bool Fits(Game g, DriveModel d) => Checks.ForDrive(g, d) == null && Checks.Blocked(g, s) == null && !g.IsRunning;

            foreach (var g in games.Where(x => x.SizeBytes > 0 && x.LastPlayed.HasValue))
            {
                var from = Of(g);
                if (from == null) continue;
                var days = (now - g.LastPlayed.Value).TotalDays;
                // usato di recente ma sul disco più lento: meglio il più veloce che ha posto
                if (days <= RecentDays && from.Rank == 1 && real.Any(d => d.Rank > 1))
                {
                    var to = real.Where(d => d.Rank > from.Rank && Fits(g, d)).OrderByDescending(d => d.Rank).ThenByDescending(d => d.Free).FirstOrDefault();
                    if (to != null)
                        tips.Add(new Tip
                        {
                            Key = "fast-" + g.Id, Type = "fast", Icon = "⚡", Game = g, To = to,
                            Title = g.Name + ": spostalo sul disco veloce",
                            Text = "L'hai giocato " + Ago(g.LastPlayed.Value, now) + ", ma è su " + from.Letter + " (" + Slow(from) + ", il più lento). Su " + to.Letter + " i caricamenti saranno più rapidi.",
                        });
                }
                // fermo da tempo ma su un disco veloce: fa posto ai giochi che usi
                if (days >= s.IdleDays && from.Rank >= 2)
                {
                    var to = real.Where(d => d.Rank == 1 && Fits(g, d)).OrderByDescending(d => d.Free).FirstOrDefault();
                    if (to != null)
                        tips.Add(new Tip
                        {
                            Key = "idle-" + g.Id, Type = "idle", Icon = "💤", Game = g, To = to,
                            Title = g.Name + ": non lo apri da " + Ago(g.LastPlayed.Value, now).Replace(" fa", ""),
                            Text = "Occupa " + PathUtil.Size(g.SizeBytes) + " su " + from.Letter + ", uno dei dischi più veloci. Spostalo su " + to.Letter + " per fare posto ai giochi che usi; se ti torna la voglia, lo riporti indietro in un clic.",
                        });
                }
            }
            foreach (var d in real.Where(x => x.Total > 0))
            {
                var pct = (double)d.Free / d.Total * 100;
                if (pct < 15)
                    tips.Add(new Tip
                    {
                        Key = "full-" + d.Letter, Type = "full", Icon = "⚠️", Drive = d,
                        Title = "Il disco " + d.Letter + " è quasi pieno",
                        Text = "Hai solo " + PathUtil.Size(d.Free) + " liberi (" + Math.Round(pct) + "%). Sotto il 10–15% Windows, gli aggiornamenti dei giochi e i caricamenti rallentano.",
                    });
            }
            var order = new Dictionary<string, int> { ["full"] = 0, ["fast"] = 1, ["idle"] = 2 };
            return tips.Where(t => !s.IgnoredTips.Contains(t.Key))
                       .OrderBy(t => order[t.Type]).ThenByDescending(t => t.Game?.SizeBytes ?? 0).ToList();
        }
    }
}
