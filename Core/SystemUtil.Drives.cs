using System;
using System.Collections.Generic;
using System.IO;
using System.Management;

namespace SpostaGiochi.Core
{
    // Dischi del PC e loro tipo.
    public static partial class SystemUtil
    {
        public static List<DriveModel> GetDrives()
        {
            var kinds = DiskKinds();
            var sysDrive = PathUtil.DriveOf(Environment.SystemDirectory);
            var list = new List<DriveModel>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    var letter = d.Name.TrimEnd('\\').ToUpperInvariant();
                    kinds.TryGetValue(letter.Substring(0, 1), out var kind);
                    list.Add(new DriveModel
                    {
                        Letter = letter,
                        RootPath = d.RootDirectory.FullName,
                        Label = string.IsNullOrWhiteSpace(d.VolumeLabel)
                            ? (letter == sysDrive ? "Sistema" : "Disco locale") : d.VolumeLabel,
                        Format = d.DriveFormat,
                        Total = d.TotalSize,
                        Free = d.AvailableFreeSpace,
                        Kind = kind,
                        IsRemovable = d.DriveType == DriveType.Removable || kind == DiskKind.USB,
                        IsSystem = letter == sysDrive,
                    });
                }
                catch { /* disco non leggibile: lo salto */ }
            }
            if (!string.IsNullOrEmpty(ScanPaths.TestDriveRoot))
            {
                Directory.CreateDirectory(ScanPaths.TestDriveRoot);
                var real = new DriveInfo(Path.GetPathRoot(ScanPaths.TestDriveRoot));
                list.Add(new DriveModel
                {
                    Letter = "PROVA", RootPath = ScanPaths.TestDriveRoot, Label = "Disco di prova", Format = real.DriveFormat,
                    Total = real.TotalSize, Free = real.AvailableFreeSpace, Kind = DiskKind.SSD,
                });
            }
            return list;
        }

        // il tipo di disco non cambia mentre il programma è aperto: lo chiedo a Windows una volta ogni 5 minuti
        static Dictionary<string, DiskKind> kindsCache;
        static DateTime kindsAt;
        static readonly object kindsGate = new object();

        /// <summary>Tipo di disco (HDD, SSD, NVMe, USB) per lettera, se Windows lo sa dire.</summary>
        static Dictionary<string, DiskKind> DiskKinds()
        {
            lock (kindsGate)
            {
                if (kindsCache == null || (DateTime.UtcNow - kindsAt).TotalMinutes > 5)
                {
                    kindsCache = ReadDiskKinds();
                    kindsAt = DateTime.UtcNow;
                }
                return new Dictionary<string, DiskKind>(kindsCache, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>Da chiamare quando si collega o scollega un disco.</summary>
        public static void ForgetDiskKinds() { lock (kindsGate) kindsCache = null; }

        static Dictionary<string, DiskKind> ReadDiskKinds()
        {
            var result = new Dictionary<string, DiskKind>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                var disks = new Dictionary<string, DiskKind>();
                using (var s = new ManagementObjectSearcher(scope,
                           new ObjectQuery("SELECT DeviceId, MediaType, BusType FROM MSFT_PhysicalDisk")))
                    foreach (ManagementObject o in s.Get())
                    {
                        int bus = Convert.ToInt32(o["BusType"] ?? 0), media = Convert.ToInt32(o["MediaType"] ?? 0);
                        var k = bus == 17 ? DiskKind.NVMe : bus == 7 ? DiskKind.USB
                              : media == 3 ? DiskKind.HDD : media == 4 ? DiskKind.SSD : DiskKind.Sconosciuto;
                        disks[Convert.ToString(o["DeviceId"])] = k;
                    }
                using (var s = new ManagementObjectSearcher(scope,
                           new ObjectQuery("SELECT DriveLetter, DiskNumber FROM MSFT_Partition")))
                    foreach (ManagementObject o in s.Get())
                    {
                        var dl = o["DriveLetter"];
                        if (dl == null) continue;
                        char c = Convert.ToChar(dl);
                        if (c == '\0') continue;
                        if (disks.TryGetValue(Convert.ToString(o["DiskNumber"]), out var k))
                            result[c.ToString()] = k;
                    }
            }
            catch { /* su alcuni PC questa informazione non è disponibile */ }
            return result;
        }
    }
}
