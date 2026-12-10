using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace SpostaGiochi.Core
{
    public enum Launcher { Steam, Epic, Gog, Xbox, Manuale, Ea, Ubisoft, BattleNet, Rockstar, Riot, Amazon, HoYoPlay, Itch }

    public enum DiskKind { Sconosciuto, HDD, SSD, NVMe, USB }

    /// <summary>Un gioco installato trovato sul PC.</summary>
    public class Game
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public Launcher Launcher { get; set; }
        public string InstallPath { get; set; }
        /// <summary>Dimensione in byte; -1 finché non è stata calcolata.</summary>
        public long SizeBytes { get; set; } = -1;
        public DateTime? LastPlayed { get; set; }
        public bool IsRunning { get; set; }
        /// <summary>Solo giochi aggiunti a mano: si sposta lasciando un collegamento (junction).</summary>
        public bool UseJunction { get; set; }

        public string SteamAppId { get; set; }
        public string SteamLibrary { get; set; }
        public string SteamInstallDir { get; set; }
        public string EpicManifestPath { get; set; }
        public string EpicAppName { get; set; }
        public bool EpicIsDlc { get; set; }
        public string GogId { get; set; }
        public string UbisoftId { get; set; }

        public string Drive => PathUtil.DriveOf(InstallPath);

        public string LauncherName => Names.Of(Launcher);
    }

    public static class Names
    {
        public static string Of(Launcher l)
        {
            switch (l)
            {
                case Launcher.Steam: return "Steam";
                case Launcher.Epic: return "Epic Games";
                case Launcher.Gog: return "GOG";
                case Launcher.Xbox: return "Xbox / Game Pass";
                case Launcher.Ea: return "EA app";
                case Launcher.Ubisoft: return "Ubisoft Connect";
                case Launcher.BattleNet: return "Battle.net";
                case Launcher.Rockstar: return "Rockstar Games";
                case Launcher.Riot: return "Riot Games";
                case Launcher.Amazon: return "Amazon Games";
                case Launcher.HoYoPlay: return "HoYoPlay";
                case Launcher.Itch: return "itch.io";
                default: return "Installazione manuale";
            }
        }
    }

    /// <summary>Un disco su cui si può spostare un gioco.</summary>
    public class DriveModel
    {
        /// <summary>Lettera, per esempio "D:".</summary>
        public string Letter { get; set; }
        /// <summary>Cartella radice in cui creare le cartelle dei giochi, per esempio "D:\".</summary>
        public string RootPath { get; set; }
        public string Label { get; set; }
        public string Format { get; set; }
        public long Total { get; set; }
        public long Free { get; set; }
        public DiskKind Kind { get; set; }
        public bool IsRemovable { get; set; }
        public bool IsSystem { get; set; }

        /// <summary>Spazio che deve sempre restare libero: 10% sul disco di sistema, 5% sugli altri.</summary>
        /// <summary>Spazio che deve restare libero dopo uno spostamento: il 10% del disco.</summary>
        public long Reserve => (long)(Total * 0.10);
        /// <summary>Velocità del disco per i consigli: 3 = NVMe, 2 = SSD, 1 = disco meccanico, USB o sconosciuto.</summary>
        public int Rank => Kind == DiskKind.NVMe ? 3 : Kind == DiskKind.SSD ? 2 : 1;

        /// <summary>Velocità tipica in MB/s, usata solo per la stima iniziale del tempo.</summary>
        public double SpeedMBs
        {
            get
            {
                switch (Kind)
                {
                    case DiskKind.NVMe: return 1600;
                    case DiskKind.SSD: return 500;
                    case DiskKind.HDD: return 160;
                    case DiskKind.USB: return 250;
                    default: return 300;
                }
            }
        }

        public string KindName
        {
            get
            {
                switch (Kind)
                {
                    case DiskKind.NVMe: return "NVMe";
                    case DiskKind.SSD: return "SSD";
                    case DiskKind.HDD: return "HDD";
                    case DiskKind.USB: return "USB";
                    default: return "Disco";
                }
            }
        }
    }

    [DataContract]
    public class Settings
    {
        [DataMember] public bool Verify { get; set; }
        /// <summary>Copia di sicurezza della vecchia cartella: solo se l'utente mette la spunta.</summary>
        [DataMember] public bool KeepBackup { get; set; }
        /// <summary>Versione delle impostazioni salvate, per aggiornare i valori vecchi una volta sola.</summary>
        [DataMember] public int Version { get; set; }
        [DataMember] public bool CloseLaunchers { get; set; }
        [DataMember] public bool AllowJunction { get; set; }
        [DataMember] public bool RestorePoint { get; set; }
        [DataMember] public bool ContinueOnError { get; set; }
        /// <summary>"auto" (come Windows), "chiaro" o "scuro".</summary>
        [DataMember] public string Theme { get; set; }
        [DataMember] public bool SidebarCollapsed { get; set; }
        /// <summary>Consigli: un gioco è "fermo" se non viene aperto da questi giorni.</summary>
        [DataMember] public int IdleDays { get; set; }
        /// <summary>Consigli: mostrarli anche nella pagina Giochi.</summary>
        [DataMember] public bool TipsInGames { get; set; }
        /// <summary>Consigli nascosti con "Non mostrarlo più".</summary>
        [DataMember] public List<string> IgnoredTips { get; set; }

        public Settings() { Defaults(); Version = 2; }

        [OnDeserializing]
        void OnDeserializing(StreamingContext c) { Defaults(); Version = 0; }

        [OnDeserialized]
        void OnDeserialized(StreamingContext c)
        {
            // fino alla versione 1 la copia di sicurezza era accesa di partenza:
            // ora la tiene solo chi la sceglie, quindi la spengo una volta
            if (Version < 2) { KeepBackup = false; Version = 2; }
            if (IgnoredTips == null) IgnoredTips = new List<string>();
            if (IdleDays <= 0) IdleDays = 90;
        }

        void Defaults()
        {
            Verify = true; KeepBackup = false; CloseLaunchers = true;
            AllowJunction = true; RestorePoint = false; ContinueOnError = true;
            Theme = "auto"; SidebarCollapsed = false;
            IdleDays = 90; TipsInGames = true; IgnoredTips = new List<string>();
        }
    }

    /// <summary>Un passo da annullare: file salvato, file creato o valore del registro.</summary>
    [DataContract]
    public class UndoStep
    {
        /// <summary>"file" (ripristina copia), "creato" (cancella), "registro".</summary>
        [DataMember] public string Type { get; set; }
        [DataMember] public string Path { get; set; }
        [DataMember] public string Saved { get; set; }
        [DataMember] public string Hive { get; set; }
        [DataMember] public string View { get; set; }
        [DataMember] public string Key { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public string OldValue { get; set; }
        [DataMember] public string ValueKind { get; set; }
    }

    [DataContract]
    public class HistoryEntry
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public DateTime Date { get; set; }
        [DataMember] public string GameId { get; set; }
        [DataMember] public string GameName { get; set; }
        [DataMember] public string Launcher { get; set; }
        [DataMember] public string FromPath { get; set; }
        [DataMember] public string ToPath { get; set; }
        [DataMember] public long SizeBytes { get; set; }
        [DataMember] public string Result { get; set; }
        [DataMember] public string Error { get; set; }
        [DataMember] public bool IsError { get; set; }
        [DataMember] public bool Undone { get; set; }
        [DataMember] public bool Junction { get; set; }
        [DataMember] public List<UndoStep> Steps { get; set; } = new List<UndoStep>();

        [OnDeserializing]
        void OnDeserializing(StreamingContext c) { Steps = new List<UndoStep>(); }
    }

    [DataContract]
    public class BackupEntry
    {
        [DataMember] public string HistoryId { get; set; }
        [DataMember] public string GameId { get; set; }
        [DataMember] public string GameName { get; set; }
        [DataMember] public string BackupPath { get; set; }
        [DataMember] public string OriginalPath { get; set; }
        [DataMember] public long SizeBytes { get; set; }
        [DataMember] public DateTime Date { get; set; }
        /// <summary>Cancellazione iniziata: anche se si è interrotta, questa copia non va più usata per annullare.</summary>
        [DataMember] public bool Deleting { get; set; }
        /// <summary>Minuti di gioco segnati da Steam quando è stata creata la copia (null = non noti).</summary>
        [DataMember] public long? SteamPlaytime { get; set; }
    }

    /// <summary>Dimensione di un gioco già calcolata, per non ripercorrere tutte le cartelle a ogni avvio.</summary>
    [DataContract]
    public class SizeCacheEntry
    {
        [DataMember] public string Path { get; set; }
        /// <summary>Dimensione scritta dal launcher quando è stata calcolata (-1 = nessuna).</summary>
        [DataMember] public long Reported { get; set; }
        /// <summary>Data di modifica della cartella del gioco quando è stata calcolata.</summary>
        [DataMember] public DateTime Written { get; set; }
        [DataMember] public long Real { get; set; }
    }

    [DataContract]
    public class SeenEntry
    {
        [DataMember] public string GameId { get; set; }
        [DataMember] public DateTime Date { get; set; }
    }

    [DataContract]
    public class ManualGame
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public string Path { get; set; }
        [DataMember] public bool UseJunction { get; set; }
    }

    [DataContract]
    public class AppState
    {
        [DataMember] public Settings Settings { get; set; } = new Settings();
        [DataMember] public List<HistoryEntry> History { get; set; } = new List<HistoryEntry>();
        [DataMember] public List<BackupEntry> Backups { get; set; } = new List<BackupEntry>();
        [DataMember] public List<ManualGame> ManualGames { get; set; } = new List<ManualGame>();
        [DataMember] public List<SizeCacheEntry> Sizes { get; set; } = new List<SizeCacheEntry>();
        /// <summary>Ultima volta che il programma ha visto aperto ciascun gioco (per i launcher che non lo dicono).</summary>
        [DataMember] public List<SeenEntry> LastSeen { get; set; } = new List<SeenEntry>();

        [OnDeserializing]
        void OnDeserializing(StreamingContext c)
        {
            Settings = new Settings();
            History = new List<HistoryEntry>();
            Backups = new List<BackupEntry>();
            ManualGames = new List<ManualGame>();
            Sizes = new List<SizeCacheEntry>();
        }

        [OnDeserialized]
        void OnDeserialized(StreamingContext c)
        {
            // un file salvato con un elenco vuoto o mancante non deve lasciare liste nulle
            if (Settings == null) Settings = new Settings();
            if (History == null) History = new List<HistoryEntry>();
            if (Backups == null) Backups = new List<BackupEntry>();
            if (ManualGames == null) ManualGames = new List<ManualGame>();
            if (Sizes == null) Sizes = new List<SizeCacheEntry>();
            if (LastSeen == null) LastSeen = new List<SeenEntry>();
        }
    }

    /// <summary>Errore spiegato all'utente in parole semplici.</summary>
    public class MoveException : Exception
    {
        public MoveException(string message) : base(message) { }
    }

    public class MoveProgress
    {
        public string Stage { get; set; }
        public long Done { get; set; }
        public long Total { get; set; }
        public int FilesDone { get; set; }
        public int FilesTotal { get; set; }
        public string CurrentFile { get; set; }
    }

    public class MoveOutcome
    {
        public bool Ok { get; set; }
        public bool Cancelled { get; set; }
        public string Error { get; set; }
        public HistoryEntry Entry { get; set; }
        public BackupEntry Backup { get; set; }
        public string Note { get; set; }
        public int Files { get; set; }
    }
}
