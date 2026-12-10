using System;
using System.Windows;
using SpostaGiochi.Core;

namespace SpostaGiochi
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => LogError(e.ExceptionObject as Exception);
            app.DispatcherUnhandledException += (s, e) =>
            {
                LogError(e.Exception);
                MessageBox.Show("Si è verificato un errore imprevisto:\n\n" + e.Exception.Message,
                    "Sposta giochi", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            // --dati <cartella>: usa un'altra cartella per impostazioni e cronologia (serve per le prove)
            var args = Environment.GetCommandLineArgs();
            var i = Array.IndexOf(args, "--dati");
            if (i > 0 && i + 1 < args.Length) Store.DataDir = args[i + 1];
            // --disco-prova <cartella>: aggiunge una cartella come disco di arrivo (solo per le prove)
            var j = Array.IndexOf(args, "--disco-prova");
            if (j > 0 && j + 1 < args.Length)
            {
                ScanPaths.TestDriveRoot = args[j + 1];
                ScanPaths.BackupRootOverride = System.IO.Path.Combine(args[j + 1], "copie");
            }
            var state = Store.Load();
            if (Store.LoadWarning != null)
                MessageBox.Show(Store.LoadWarning, "Sposta giochi", MessageBoxButton.OK, MessageBoxImage.Warning);
            app.Run(new MainWindow(state));
        }

        /// <summary>Scrive gli errori imprevisti in errori.txt, nella cartella dati del programma.</summary>
        static void LogError(Exception ex)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Store.DataDir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(Store.DataDir, "errori.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + ex + "\r\n\r\n");
            }
            catch { }
        }
    }
}
