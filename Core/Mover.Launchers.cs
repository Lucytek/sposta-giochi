using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;

namespace SpostaGiochi.Core
{
    // Chiusura dei launcher e aggiornamento dei loro file dopo lo spostamento.
    public partial class Mover
    {
        void CloseLauncher(Game g)
        {
            var info = LauncherProcess(g.Launcher);
            if (info == null) return;
            var names = info.Value.names;
            var label = info.Value.label;
            var pathPart = info.Value.pathPart;
            if (ScanPaths.SteamRootOverride != null || ScanPaths.EpicDataOverride != null) return; // test
            // alcuni nomi sono generici (Rockstar usa "Launcher.exe"): in quel caso controllo anche la cartella del programma
            List<Process> Find()
            {
                var ps = names.SelectMany(Process.GetProcessesByName).ToList();
                if (pathPart == null) return ps;
                var mine = new List<Process>();
                foreach (var p in ps)
                {
                    var exe = SystemUtil.ImagePath(p.Id);
                    if (exe != null && exe.IndexOf(pathPart, StringComparison.OrdinalIgnoreCase) >= 0) mine.Add(p); else p.Dispose();
                }
                return mine;
            }
            // i processi vanno sempre rilasciati, anche quando li controllo di continuo
            bool AnyRunning()
            {
                var ps = Find();
                var any = ps.Count > 0;
                foreach (var p in ps) p.Dispose();
                return any;
            }
            if (!AnyRunning()) return;
            if (!s.CloseLaunchers) throw new MoveException(label + " è aperto. Chiudilo e riprova (o attiva \"Chiudi i launcher\" nelle impostazioni).");
            if (g.Launcher == Launcher.Steam)
            {
                var exe = Path.Combine(GameScanner.SteamRoot() ?? "", "steam.exe");
                if (File.Exists(exe)) Process.Start(exe, "-shutdown")?.Dispose();
            }
            else foreach (var p in Find()) using (p) { try { p.CloseMainWindow(); } catch { } }
            var until = DateTime.Now.AddSeconds(30);
            while (DateTime.Now < until && AnyRunning()) Thread.Sleep(500);
            foreach (var p in Find()) using (p) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
            if (AnyRunning())
                throw new MoveException("Non sono riuscito a chiudere " + label + ". Chiudilo a mano e riprova.");
        }

        /// <summary>Processi del launcher da chiudere prima dello spostamento (null = nessuno).</summary>
        public static (string[] names, string label, string pathPart)? LauncherProcess(Launcher l)
        {
            switch (l)
            {
                case Launcher.Steam: return (new[] { "steam" }, "Steam", null);
                case Launcher.Epic: return (new[] { "EpicGamesLauncher" }, "Epic Games Launcher", null);
                case Launcher.Gog: return (new[] { "GalaxyClient" }, "GOG Galaxy", null);
                case Launcher.Ubisoft: return (new[] { "upc", "UbisoftConnect" }, "Ubisoft Connect", null);
                case Launcher.Ea: return (new[] { "EADesktop" }, "EA app", null);
                case Launcher.BattleNet: return (new[] { "Battle.net" }, "Battle.net", null);
                case Launcher.Rockstar: return (new[] { "Launcher", "LauncherPatcher" }, "Rockstar Games Launcher", "Rockstar Games");
                case Launcher.Riot: return (new[] { "RiotClientServices", "Riot Client", "RiotClientUx" }, "Riot Client", null);
                case Launcher.Amazon: return (new[] { "Amazon Games UI" }, "Amazon Games", null);
                case Launcher.HoYoPlay: return (new[] { "HYP" }, "HoYoPlay", null);
                case Launcher.Itch: return (new[] { "itch" }, "itch", null);
                default: return null;
            }
        }

        void UpdateLauncher(Game g, string target, UndoLog log)
        {
            switch (g.Launcher)
            {
                case Launcher.Steam: UpdateSteam(g, target, log); break;
                case Launcher.Epic: if (g.EpicManifestPath != null) UpdateEpic(g, target, log); break;   // nuovo launcher: basta il collegamento
                case Launcher.Gog: RegistryFix.FixGog(g.GogId, g.InstallPath, target, log); break;
                case Launcher.Ubisoft: RegistryFix.FixUbisoft(g.UbisoftId, g.InstallPath, target, log); break;
            }
        }

        static void UpdateSteam(Game g, string target, UndoLog log)
        {
            var newLib = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(target))); // ...\steamapps\common\X
            var oldApps = Path.Combine(g.SteamLibrary, "steamapps");
            var newApps = Path.Combine(newLib, "steamapps");
            var acfName = "appmanifest_" + g.SteamAppId + ".acf";
            var oldAcf = Path.Combine(oldApps, acfName);
            var newAcf = Path.Combine(newApps, acfName);

            // file della libreria di Steam
            var lf = GameScanner.LibraryFoldersFile();
            if (lf == null || !File.Exists(lf)) throw new MoveException("Non trovo il file delle librerie di Steam.");
            var root = Vdf.Parse(File.ReadAllText(lf));
            var libs = root.Get("libraryfolders") ?? throw new MoveException("File delle librerie di Steam non valido.");
            VNode FindLib(string p) => libs.Children.FirstOrDefault(c => c.IsObject && c.Str("path") != null && PathUtil.Same(c.Str("path"), p));
            var oldNode = FindLib(g.SteamLibrary);
            var newNode = FindLib(newLib);
            log.SteamLibrary(lf, g.SteamAppId, g.SteamLibrary, newLib, newNode == null);
            if (newNode == null)
            {
                int next = libs.Children.Select(c => int.TryParse(c.Key, out var n) ? n : -1).DefaultIfEmpty(-1).Max() + 1;
                newNode = new VNode { Key = next.ToString(), Children = new List<VNode>() };
                newNode.Set("path", newLib);
                newNode.Set("label", "");
                newNode.Set("contentid", "0");
                newNode.Set("totalsize", "0");
                newNode.Children.Add(new VNode { Key = "apps", Children = new List<VNode>() });
                libs.Children.Add(newNode);
            }
            var oldAppsNode = oldNode?.Get("apps");
            var size = oldAppsNode?.Str(g.SteamAppId) ?? g.SizeBytes.ToString();
            oldAppsNode?.Remove(g.SteamAppId);
            var na = newNode.Get("apps");
            if (na == null) { na = new VNode { Key = "apps", Children = new List<VNode>() }; newNode.Children.Add(na); }
            na.Set(g.SteamAppId, size);

            // manifest del gioco: lo copio nella nuova libreria e tolgo il vecchio
            Directory.CreateDirectory(newApps);
            if (!File.Exists(Path.Combine(newLib, "steam.dll")) && !File.Exists(Path.Combine(newLib, "libraryfolder.vdf")) && !PathUtil.Same(newLib, GameScanner.SteamRoot()))
            {
                var marker = Path.Combine(newLib, "libraryfolder.vdf");
                File.WriteAllText(marker, "\"libraryfolder\"\n{\n\t\"contentid\"\t\t\"0\"\n\t\"label\"\t\t\"\"\n}\n");
                log.Created(marker);
            }
            if (File.Exists(newAcf)) log.SaveFile(newAcf); else log.Created(newAcf);
            File.Copy(oldAcf, newAcf, true);
            log.SaveFile(oldAcf);
            File.Delete(oldAcf);
            File.WriteAllText(lf, Vdf.Write(root));
        }

        static void UpdateEpic(Game g, string target, UndoLog log)
        {
            if (!File.Exists(g.EpicManifestPath)) throw new MoveException("Non trovo il file di Epic Games per questo gioco.");
            log.SaveFile(g.EpicManifestPath);
            TextFile.TryRead(g.EpicManifestPath, out var text, out var enc);
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var d = (Dictionary<string, object>)js.DeserializeObject(text);
            foreach (var k in new[] { "InstallLocation", "ManifestLocation", "StagingLocation" })
                if (d.TryGetValue(k, out var v) && v is string sv)
                    d[k] = PathUtil.ReplacePath(sv, g.InstallPath, target);
            TextFile.Write(g.EpicManifestPath, js.Serialize(d), enc);

            // i DLC dello stesso gioco hanno un loro file con la stessa cartella: vanno aggiornati anche quelli,
            // altrimenti Epic li crede mancanti e chiede di reinstallarli
            foreach (var other in Directory.GetFiles(Path.GetDirectoryName(g.EpicManifestPath), "*.item"))
            {
                if (PathUtil.Same(other, g.EpicManifestPath)) continue;
                try
                {
                    if (!TextFile.TryRead(other, out var ot, out var oe)) continue;
                    if (!(js.DeserializeObject(ot) is Dictionary<string, object> od)) continue;
                    if (!(od.TryGetValue("InstallLocation", out var il) && il is string ils && PathUtil.Same(PathUtil.Clean(ils), g.InstallPath))) continue;
                    log.SaveFile(other);
                    foreach (var k in new[] { "InstallLocation", "ManifestLocation", "StagingLocation" })
                        if (od.TryGetValue(k, out var v) && v is string sv)
                            od[k] = PathUtil.ReplacePath(sv, g.InstallPath, target);
                    TextFile.Write(other, js.Serialize(od), oe);
                }
                catch (MoveException) { throw; }
                catch { /* file di un altro gioco illeggibile: non è di questo gioco */ }
            }

            var dat = GameScanner.EpicLauncherInstalled;
            if (File.Exists(dat))
            {
                TextFile.TryRead(dat, out var dt, out var de);
                var nt = PathUtil.ReplacePath(dt, g.InstallPath, target);
                if (nt != dt) { log.SharedText(dat, g.InstallPath, target); TextFile.Write(dat, nt, de); }
            }
        }
    }
}
