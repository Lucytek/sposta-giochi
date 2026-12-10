using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using Microsoft.Win32;

namespace SpostaGiochi.Core
{
    /// <summary>Salva impostazioni, cronologia e copie di sicurezza in %APPDATA%\SpostaGiochi\stato.json.</summary>
    public static class Store
    {
        public static string DataDir { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SpostaGiochi");

        static string FilePath => Path.Combine(DataDir, "stato.json");

        static DataContractJsonSerializer Ser() => new DataContractJsonSerializer(typeof(AppState));

        static readonly object gate = new object();

        /// <summary>
        /// stato.json esiste ma non si è potuto leggere perché bloccato da un altro programma:
        /// finché resta così non salvo, per non sovrascrivere la cronologia buona con una vuota.
        /// </summary>
        public static bool Blocked { get; private set; }
        /// <summary>Messaggio da mostrare una volta all'avvio (null = tutto bene).</summary>
        public static string LoadWarning { get; private set; }

        static AppState Read(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return (AppState)Ser().ReadObject(fs) ?? new AppState();
        }

        public static AppState Load()
        {
            Blocked = false; LoadWarning = null;
            if (!File.Exists(FilePath))
            {
                // salvataggio interrotto a metà: resta la copia precedente
                if (File.Exists(BakPath)) try { return Read(BakPath); } catch { }
                return new AppState();
            }
            for (int attempt = 0; ; attempt++)
            {
                try { return Read(FilePath); }
                catch (IOException) when (attempt < 10) { System.Threading.Thread.Sleep(300); }   // bloccato per un attimo (antivirus, backup)
                catch (IOException ex)
                {
                    Blocked = true;
                    LoadWarning = "Non riesco a leggere le impostazioni e la cronologia (" + ex.Message + "). Finché non riapri il programma non salvo nulla, per non perderle.";
                    return new AppState();
                }
                catch (UnauthorizedAccessException ex)
                {
                    Blocked = true;
                    LoadWarning = "Non ho il permesso di leggere le impostazioni e la cronologia (" + ex.Message + "). Finché non riapri il programma non salvo nulla, per non perderle.";
                    return new AppState();
                }
                catch
                {
                    // file davvero rovinato: lo metto da parte e provo la copia precedente
                    try { File.Move(FilePath, FilePath + ".rovinato-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); } catch { }
                    if (File.Exists(BakPath)) try { return Read(BakPath); } catch { }
                    return new AppState();
                }
            }
        }

        static string BakPath => FilePath + ".bak";

        public static void Save(AppState s)
        {
            if (Blocked) return;
            lock (gate)
            {
                Directory.CreateDirectory(DataDir);
                byte[] data;
                using (var ms = new MemoryStream()) { Ser().WriteObject(ms, s); data = ms.ToArray(); }
                var tmp = FilePath + ".tmp";
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            fs.Write(data, 0, data.Length);
                            fs.Flush(true);   // davvero sul disco, non solo nella memoria di Windows
                        }
                        // sostituzione in un colpo solo, tenendo la versione precedente come .bak
                        if (File.Exists(FilePath)) File.Replace(tmp, FilePath, BakPath, true);
                        else File.Move(tmp, FilePath);
                        return;
                    }
                    catch (IOException) when (attempt < 5) { System.Threading.Thread.Sleep(200); }
                    catch (UnauthorizedAccessException) when (attempt < 5) { System.Threading.Thread.Sleep(200); }
                }
            }
        }
    }
    /// <summary>Registra ogni modifica fatta fuori dalla cartella del gioco, per poterla annullare.</summary>
    public class UndoLog
    {
        readonly string dir;
        readonly List<UndoStep> steps;
        int n;

        public UndoLog(string dir, List<UndoStep> steps) { this.dir = dir; this.steps = steps; }

        string Snapshot(string path)
        {
            Directory.CreateDirectory(dir);
            var copy = Path.Combine(dir, "f" + (n++) + Path.GetExtension(path) + ".bak");
            File.Copy(path, copy, true);
            return copy;
        }

        public void SaveFile(string path) => steps.Add(new UndoStep { Type = "file", Path = path, Saved = Snapshot(path) });

        /// <summary>
        /// File condiviso da tutti i giochi (per esempio quello di Epic): all'annullamento non rimetto
        /// la copia intera, che cancellerebbe i giochi installati dopo, ma cambio solo il percorso di questo gioco.
        /// </summary>
        public void SharedText(string path, string oldPath, string newPath) =>
            steps.Add(new UndoStep { Type = "testo", Path = path, Saved = Snapshot(path), OldValue = oldPath, Name = newPath });

        /// <summary>
        /// Elenco delle librerie di Steam: all'annullamento riporto solo questo gioco nella sua libreria,
        /// lasciando com'è tutto quello che Steam ha cambiato nel frattempo.
        /// </summary>
        public void SteamLibrary(string path, string appId, string oldLib, string newLib, bool newLibCreated) =>
            steps.Add(new UndoStep
            {
                Type = "steamlib", Path = path, Saved = Snapshot(path), Key = appId,
                OldValue = oldLib, Name = newLib, ValueKind = newLibCreated ? "creata" : "",
            });

        public void Created(string path) => steps.Add(new UndoStep { Type = "creato", Path = path });

        public void Registry(RegistryHive hive, RegistryView view, string key, string name, string oldValue, RegistryValueKind kind) =>
            steps.Add(new UndoStep
            {
                Type = "registro",
                Hive = hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM",
                View = view == RegistryView.Registry32 ? "32" : view == RegistryView.Registry64 ? "64" : "",
                Key = key, Name = name, OldValue = oldValue, ValueKind = kind.ToString(),
            });

        /// <summary>Annulla i passi dall'ultimo al primo. Restituisce gli eventuali problemi.</summary>
        public static List<string> Apply(List<UndoStep> steps)
        {
            var errors = new List<string>();
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                var s = steps[i];
                try
                {
                    switch (s.Type)
                    {
                        case "file":
                            Directory.CreateDirectory(Path.GetDirectoryName(s.Path));
                            if (File.Exists(s.Path)) File.SetAttributes(s.Path, FileAttributes.Normal);
                            File.Copy(s.Saved, s.Path, true);
                            break;
                        case "testo":
                            if (!File.Exists(s.Path)) { File.Copy(s.Saved, s.Path, true); break; }
                            TextFile.TryRead(s.Path, out var cur, out var enc);
                            var back = PathUtil.ReplacePath(cur, s.Name, s.OldValue);
                            if (back != cur) TextFile.Write(s.Path, back, enc);
                            break;
                        case "steamlib":
                            UndoSteamLibrary(s);
                            break;
                        case "creato":
                            if (File.Exists(s.Path)) { File.SetAttributes(s.Path, FileAttributes.Normal); File.Delete(s.Path); }
                            break;
                        case "registro":
                            RegistryFix.Restore(s);
                            break;
                    }
                }
                catch (Exception ex) { errors.Add((s.Path ?? s.Key) + ": " + ex.Message); }
            }
            return errors;
        }

        static void UndoSteamLibrary(UndoStep s)
        {
            if (!File.Exists(s.Path)) { File.Copy(s.Saved, s.Path, true); return; }
            var root = Vdf.Parse(File.ReadAllText(s.Path));
            var libs = root.Get("libraryfolders");
            if (libs?.Children == null) { File.Copy(s.Saved, s.Path, true); return; }
            VNode Find(string p) => libs.Children.FirstOrDefault(c => c.IsObject && c.Str("path") != null && PathUtil.Same(c.Str("path"), p));
            var oldNode = Find(s.OldValue);
            var newNode = Find(s.Name);
            if (oldNode == null) { File.Copy(s.Saved, s.Path, true); return; }   // libreria originale sparita: copia intera
            var newApps = newNode?.Get("apps");
            var size = newApps?.Str(s.Key);
            if (size != null)
            {
                newApps.Remove(s.Key);
                var oa = oldNode.Get("apps");
                if (oa == null) { oa = new VNode { Key = "apps", Children = new List<VNode>() }; oldNode.Children.Add(oa); }
                oa.Set(s.Key, size);
            }
            // (se il gioco non è nella nuova libreria il file non era ancora stato cambiato: resta com'è)
            // la libreria l'avevo aggiunta io e ora è vuota: la tolgo
            if (s.ValueKind == "creata" && newNode != null && (newApps?.Children == null || newApps.Children.Count == 0))
                libs.Children.Remove(newNode);
            File.WriteAllText(s.Path, Vdf.Write(root));
        }
    }
}
