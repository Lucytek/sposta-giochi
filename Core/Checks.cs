using System;

namespace SpostaGiochi.Core
{
    /// <summary>Controlli prima dello spostamento: dice se un gioco si può spostare e perché no.</summary>
    public static class Checks
    {
        /// <summary>Motivo per cui il gioco non si può spostare affatto (null = si può).</summary>
        public static string Blocked(Game g, Settings s)
        {
            if (g.Launcher == Launcher.Xbox)
                return "I giochi Xbox / Game Pass stanno in una cartella protetta di Windows. Si spostano solo dall'app Xbox (Gestisci → File → Sposta).";
            if (g.UseJunction && !s.AllowJunction)
                return "Questo gioco si sposta solo lasciando un collegamento nel percorso originale, e nelle impostazioni i collegamenti sono disattivati.";
            return null;
        }

        /// <summary>Avvisi che non bloccano (per esempio il collegamento lasciato al posto della cartella).</summary>
        public static string Warning(Game g)
        {
            if (g.UseJunction && g.Launcher != Launcher.Manuale)
                return g.LauncherName + " non permette di cambiare la cartella di un gioco dall'esterno: lo sposto e lascio un collegamento nel vecchio percorso. Non cancellare quel collegamento.";
            if (g.UseJunction)
                return "Il gioco funziona solo nel percorso originale: lo sposto e lascio lì un collegamento. Non cancellare quel collegamento.";
            return null;
        }

        /// <summary>Motivo per cui non si può spostare su quel disco (null = si può).</summary>
        public static string ForDrive(Game g, DriveModel d)
        {
            if (!ScanPaths.AllowSameDrive && string.Equals(g.Drive, d.Letter, StringComparison.OrdinalIgnoreCase)) return "È già su questo disco.";
            if (g.SizeBytes < 0) return "Sto ancora calcolando la dimensione del gioco.";
            if (d.Free - g.SizeBytes < d.Reserve)
                return "Spazio insufficiente: dopo lo spostamento resterebbero meno di " + PathUtil.Size(d.Reserve) + " liberi.";
            if (g.UseJunction)
            {
                // il collegamento viene creato al posto della cartella originale, cioè sul disco di partenza
                var srcFs = SystemUtil.FormatOf(g.InstallPath);
                if (srcFs != null && !SystemUtil.SupportsJunction(srcFs))
                    return "Il collegamento si può creare solo su dischi NTFS, e il disco " + g.Drive + ": è " + srcFs + ".";
                if (d.Format != null && !SystemUtil.SupportsJunction(d.Format))
                    return "Il collegamento funziona solo verso dischi NTFS (questo è " + d.Format + ").";
            }
            return null;
        }

        public static double EstimateSeconds(long bytes, DriveModel from, DriveModel to)
        {
            var mbs = Math.Min(from?.SpeedMBs ?? 300, to.SpeedMBs);
            return bytes / 1e6 / mbs;
        }
    }
}
