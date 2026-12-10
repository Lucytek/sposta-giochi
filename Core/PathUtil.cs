using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SpostaGiochi.Core
{
    public static class PathUtil
    {
        static readonly CultureInfo It = CultureInfo.GetCultureInfo("it-IT");

        /// <summary>Lettera del disco, per esempio "C:".</summary>
        public static string DriveOf(string p)
        {
            if (string.IsNullOrEmpty(p)) return "";
            try
            {
                var r = Path.GetPathRoot(p);
                return string.IsNullOrEmpty(r) ? "" : r.TrimEnd('\\').ToUpperInvariant();
            }
            catch { return ""; }
        }

        /// <summary>Percorso completo, con le barre di Windows e senza barra finale.</summary>
        public static string Clean(string p)
        {
            var full = Path.GetFullPath(p.Replace('/', '\\'));
            return full.Length > 3 ? full.TrimEnd('\\') : full;
        }

        public static bool Same(string a, string b) =>
            string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);

        /// <summary>Vero se child è parent o sta dentro parent.</summary>
        public static bool IsUnder(string child, string parent)
        {
            var c = Clean(child).TrimEnd('\\') + "\\";
            var p = Clean(parent).TrimEnd('\\') + "\\";
            return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Forma lunga \\?\ per superare il limite di 260 caratteri.</summary>
        public static string L(string p)
        {
            if (p.StartsWith(@"\\?\")) return p;
            if (p.StartsWith(@"\\")) return @"\\?\UNC\" + p.Substring(2);
            return @"\\?\" + p;
        }

        public static string Size(long bytes)
        {
            if (bytes < 0) return "calcolo…";
            double gb = bytes / 1e9;
            if (gb >= 1000) return (gb / 1000).ToString("0.00", It) + " TB";
            if (gb >= 0.1) return gb.ToString("0.0", It) + " GB";
            return (bytes / 1e6).ToString("0", It) + " MB";
        }

        public static string Number(long n) => n.ToString("#,0", It);

        public static string Duration(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds)) return "—";
            if (seconds < 60) return Math.Max(1, (int)Math.Ceiling(seconds)) + " s";
            int m = (int)Math.Ceiling(seconds / 60);
            if (m < 60) return m + " min";
            return (m / 60) + " h" + (m % 60 > 0 ? " " + (m % 60) + " min" : "");
        }

        public static string Date(DateTime d) => d.ToString("dd/MM/yyyy", It);

        /// <summary>
        /// Sostituisce un percorso con un altro in un testo, nelle tre forme in cui compare di solito:
        /// normale (C:\Giochi\X), come in JSON (C:\\Giochi\\X) e con le barre in avanti (C:/Giochi/X).
        /// Non tocca percorsi che solo iniziano allo stesso modo (C:\Giochi\X2).
        /// </summary>
        public static string ReplacePath(string text, string oldPath, string newPath)
        {
            if (string.IsNullOrEmpty(text)) return text;
            oldPath = oldPath.TrimEnd('\\');
            newPath = newPath.TrimEnd('\\');
            var r = Rep(text, oldPath.Replace("\\", "\\\\"), newPath.Replace("\\", "\\\\"));
            r = Rep(r, oldPath, newPath);
            r = Rep(r, oldPath.Replace('\\', '/'), newPath.Replace('\\', '/'));
            return r;
        }

        static string Rep(string text, string oldValue, string newValue)
        {
            var rx = new Regex(Regex.Escape(oldValue) + @"(?=$|[\\/""'\s;,|<>\]\)=])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return rx.Replace(text, m => newValue);
        }

        public static bool ContainsPath(string text, string path) =>
            !string.IsNullOrEmpty(text) && ReplacePath(text, path, "\u0001") != text;
    }

    /// <summary>Legge e riscrive file di testo mantenendo la stessa codifica.</summary>
    public static class TextFile
    {
        public static bool TryRead(string path, out string text, out Encoding enc)
        {
            text = null; enc = null;
            var b = File.ReadAllBytes(PathUtil.L(path));
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF)
            { enc = new UTF8Encoding(true); text = Encoding.UTF8.GetString(b, 3, b.Length - 3); return true; }
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE)
            { enc = new UnicodeEncoding(false, true); text = Encoding.Unicode.GetString(b, 2, b.Length - 2); return true; }
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF)
            { enc = new UnicodeEncoding(true, true); text = Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2); return true; }
            if (Array.IndexOf(b, (byte)0) >= 0) return false; // file binario
            try { text = new UTF8Encoding(false, true).GetString(b); enc = new UTF8Encoding(false); }
            catch (DecoderFallbackException) { enc = Encoding.Default; text = enc.GetString(b); }
            return true;
        }

        public static void Write(string path, string text, Encoding enc)
        {
            var pre = enc.GetPreamble();
            var body = enc.GetBytes(text);
            var all = new byte[pre.Length + body.Length];
            Buffer.BlockCopy(pre, 0, all, 0, pre.Length);
            Buffer.BlockCopy(body, 0, all, pre.Length, body.Length);
            File.WriteAllBytes(PathUtil.L(path), all);
        }
    }
}
