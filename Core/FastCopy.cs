using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Threading;
using System.Threading.Tasks;

namespace SpostaGiochi.Core
{
    /// <summary>
    /// Impronta XXH64: molto più leggera di SHA-256 e più che sufficiente per scoprire
    /// file copiati male (non serve a difendersi da chi modifica i file apposta).
    /// Implementazione dell'algoritmo pubblico xxHash64, a blocchi.
    /// </summary>
    public sealed class XxHash64
    {
        const ulong P1 = 11400714785074694791UL, P2 = 14029467366897019727UL, P3 = 1609587929392839161UL,
                    P4 = 9650029242287828579UL, P5 = 2870177450012600261UL;

        ulong v1, v2, v3, v4;
        readonly ulong seed;
        readonly byte[] mem = new byte[32];
        int memLen;
        long total;

        public XxHash64(ulong seed = 0)
        {
            this.seed = seed;
            v1 = seed + P1 + P2; v2 = seed + P2; v3 = seed; v4 = seed - P1;
        }

        static ulong Rotl(ulong x, int r) => (x << r) | (x >> (64 - r));
        static ulong Round(ulong acc, ulong input) { acc += input * P2; acc = Rotl(acc, 31); return acc * P1; }
        static ulong Merge(ulong acc, ulong val) { acc ^= Round(0, val); return acc * P1 + P4; }

        void Stripe(byte[] b, int i)
        {
            v1 = Round(v1, BitConverter.ToUInt64(b, i));
            v2 = Round(v2, BitConverter.ToUInt64(b, i + 8));
            v3 = Round(v3, BitConverter.ToUInt64(b, i + 16));
            v4 = Round(v4, BitConverter.ToUInt64(b, i + 24));
        }

        public void Append(byte[] b, int off, int len)
        {
            total += len;
            if (memLen > 0)
            {
                var take = Math.Min(32 - memLen, len);
                Buffer.BlockCopy(b, off, mem, memLen, take);
                memLen += take; off += take; len -= take;
                if (memLen < 32) return;
                Stripe(mem, 0); memLen = 0;
            }
            var end = off + len;
            while (off + 32 <= end) { Stripe(b, off); off += 32; }
            var rest = end - off;
            if (rest > 0) { Buffer.BlockCopy(b, off, mem, 0, rest); memLen = rest; }
        }

        public ulong Digest()
        {
            ulong h;
            if (total >= 32)
            {
                h = Rotl(v1, 1) + Rotl(v2, 7) + Rotl(v3, 12) + Rotl(v4, 18);
                h = Merge(h, v1); h = Merge(h, v2); h = Merge(h, v3); h = Merge(h, v4);
            }
            else h = seed + P5;
            h += (ulong)total;
            int i = 0;
            while (i + 8 <= memLen)
            {
                h ^= Round(0, BitConverter.ToUInt64(mem, i));
                h = Rotl(h, 27) * P1 + P4; i += 8;
            }
            if (i + 4 <= memLen)
            {
                h ^= BitConverter.ToUInt32(mem, i) * P1;
                h = Rotl(h, 23) * P2 + P3; i += 4;
            }
            while (i < memLen)
            {
                h ^= mem[i] * P5;
                h = Rotl(h, 11) * P1; i++;
            }
            h ^= h >> 33; h *= P2; h ^= h >> 29; h *= P3; h ^= h >> 32;
            return h;
        }

        public static ulong Of(byte[] b)
        {
            var x = new XxHash64(); x.Append(b, 0, b.Length); return x.Digest();
        }
    }

    /// <summary>
    /// Come copiare tra due dischi: con quanti file insieme partire e quali numeri provare.
    /// Il tipo di disco detto da Windows non è sempre giusto, perciò il numero definitivo
    /// lo decide la velocità misurata durante lo spostamento.
    /// </summary>
    public sealed class CopyPlan
    {
        public int Start;
        public int[] Candidates;
        public string Reason;

        public static CopyPlan For(DiskKind from, DiskKind to)
        {
            bool usb = from == DiskKind.USB || to == DiskKind.USB;
            bool unknown = from == DiskKind.Sconosciuto || to == DiskKind.Sconosciuto;
            bool hdd = from == DiskKind.HDD || to == DiskKind.HDD;
            if (usb || unknown) return new CopyPlan { Start = 1, Candidates = new[] { 1, 2, 4 }, Reason = "disco USB o sconosciuto" };
            if (hdd) return new CopyPlan { Start = 1, Candidates = new[] { 1, 2 }, Reason = "disco meccanico" };
            return new CopyPlan { Start = 4, Candidates = new[] { 4, 8 }, Reason = "SSD/NVMe" };
        }

        public static CopyPlan Fixed(int n) => new CopyPlan { Start = Math.Max(1, n), Candidates = new[] { Math.Max(1, n) }, Reason = "fisso" };
    }

    /// <summary>
    /// Copia e verifica veloci:
    /// - il numero di file copiati insieme si adatta misurando la velocità;
    /// - un solo passaggio di apertura/scrittura/chiusura per file (date impostate a file aperto);
    /// - i file grandi vengono letti a blocchi, leggendo il successivo mentre si scrive il corrente;
    /// - impronta XXH64 invece di SHA-256.
    /// </summary>
    public static class FastCopy
    {
        const int Block = 4 << 20;

        /// <summary>Peso di un file nel misurare la velocità: aprire e chiudere un file "vale" circa 128 KB.</summary>
        public const long FileCost = 128 << 10;

        /// <summary>Ultimo numero di file insieme scelto (per le prove).</summary>
        public static int LastChosen;

        /// <summary>
        /// Esegue work(i) su tutti gli indici, in ordine, con un numero di thread che si adatta:
        /// prova i numeri del piano per qualche secondo ciascuno e tiene il più veloce, poi ricontrolla ogni tanto.
        /// units() deve dire quanto lavoro è stato fatto finora (byte + FileCost per file).
        /// Al primo errore si ferma tutto e lo rilancia.
        /// </summary>
        public static void ForEach(int count, CopyPlan plan, CancellationToken ct, Action<int> work, Func<double> units = null)
            => ForEach(count, plan, ct, (i, _) => work(i), units);

        /// <summary>
        /// Come sopra, ma work riceve un token che si annulla anche al primo errore di un altro lavoratore:
        /// così, per esempio con il disco pieno, gli altri file in copia si fermano subito invece di finire.
        /// </summary>
        public static void ForEach(int count, CopyPlan plan, CancellationToken ct, Action<int, CancellationToken> work, Func<double> units = null)
        {
            var max = Math.Min(count, plan.Candidates.Concat(new[] { plan.Start }).Max());
            LastChosen = Math.Min(plan.Start, Math.Max(1, count));
            if (max <= 1)
            {
                for (int i = 0; i < count; i++) { ct.ThrowIfCancellationRequested(); work(i, ct); }
                return;
            }
            using (var halt = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var tok = halt.Token;
                int next = -1, stop = 0;
                int allowed = Math.Min(plan.Start, max);
                Exception first = null;
                var threads = new Task[max];
                for (int t = 0; t < max; t++)
                {
                    var id = t;
                    threads[t] = Task.Factory.StartNew(() =>
                    {
                        while (Volatile.Read(ref stop) == 0)
                        {
                            if (id >= Volatile.Read(ref allowed)) { Thread.Sleep(15); if (Volatile.Read(ref next) >= count) return; continue; }
                            var i = Interlocked.Increment(ref next);
                            if (i >= count) return;
                            try { tok.ThrowIfCancellationRequested(); work(i, tok); }
                            catch (Exception ex)
                            {
                                // il primo errore vince; gli annullamenti causati da lui non lo coprono
                                if (Interlocked.Exchange(ref stop, 1) == 0) first = ex;
                                try { halt.Cancel(); } catch { }
                                return;
                            }
                        }
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }

                // regolatore: gira su questo thread finché i lavoratori non hanno finito
                var adaptive = units != null && plan.Candidates.Length > 1;
                var all = Task.WhenAll(threads);
                Func<double, bool> wait = secs => all.Wait(TimeSpan.FromSeconds(secs));
                Func<int, double> measure = n =>
                {
                    Volatile.Write(ref allowed, n);
                    if (wait(0.5)) return double.NaN;            // assestamento
                    var u0 = units(); var sw = System.Diagnostics.Stopwatch.StartNew();
                    if (wait(2.5)) return double.NaN;
                    return (units() - u0) / sw.Elapsed.TotalSeconds;
                };
                while (adaptive && Volatile.Read(ref stop) == 0 && !all.IsCompleted)
                {
                    // prova ogni numero del piano e tiene il migliore (un altro solo se è almeno il 10% più veloce)
                    int best = Volatile.Read(ref allowed); double bestRate = double.NaN;
                    var order = new[] { best }.Concat(plan.Candidates.Where(c => c != best && c <= max)).ToList();
                    foreach (var n in order)
                    {
                        var r = measure(n);
                        if (double.IsNaN(r)) break;
                        if (double.IsNaN(bestRate) || r > bestRate * 1.10) { best = n; bestRate = r; }
                    }
                    if (all.IsCompleted) break;
                    Volatile.Write(ref allowed, best);
                    LastChosen = best;
                    if (wait(40)) break;                          // lavora così per un po', poi ricontrolla
                }
                all.Wait();
                if (first != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
            }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileTime(SafeFileHandle h, ref long creation, IntPtr access, ref long write);

        // memoria riutilizzata da ogni thread: niente allocazioni grandi per ogni file
        [ThreadStatic] static byte[] bufA;
        [ThreadStatic] static byte[] bufB;
        static byte[] A => bufA ?? (bufA = new byte[Block]);
        static byte[] B => bufB ?? (bufB = new byte[Block]);

        /// <summary>
        /// Copia un file in un solo passaggio: apre, scrive, imposta le date a file aperto, chiude.
        /// I file piccoli si leggono in un colpo; quelli grandi a blocchi, leggendo il successivo mentre si scrive.
        /// copied = byte effettivamente copiati (per accorgersi di file cambiati durante la copia).
        /// </summary>
        public static ulong CopyFile(string from, string to, long length, DateTime createdUtc, DateTime writtenUtc,
            CancellationToken ct, Action<int> onBytes, out long copied)
        {
            var h = new XxHash64();
            long total = 0;
            using (var i = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            using (var o = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                if (length <= Block)
                {
                    var buf = A;
                    int got = 0, r;
                    var want = (int)Math.Max(1, length);
                    while (got < want && (r = i.Read(buf, got, want - got)) > 0) got += r;
                    h.Append(buf, 0, got);
                    o.Write(buf, 0, got);
                    total += got;
                    onBytes?.Invoke(got);
                    // il file potrebbe essere più lungo del previsto: copio anche il resto
                    while ((r = i.Read(buf, 0, buf.Length)) > 0) { h.Append(buf, 0, r); o.Write(buf, 0, r); total += r; onBytes?.Invoke(r); }
                }
                else
                {
                    if (length >= 16 << 20) o.SetLength(length);   // riserva lo spazio: meno frammentazione
                    var cur = A;
                    var nxt = B;
                    int r = i.Read(cur, 0, cur.Length);
                    while (r > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        var buf = cur; var len = r; var other = nxt;
                        var readNext = Task.Run(() => i.Read(other, 0, other.Length));
                        var hash = Task.Run(() => h.Append(buf, 0, len));
                        o.Write(buf, 0, len);
                        hash.Wait();
                        r = readNext.Result;
                        total += len;
                        onBytes?.Invoke(len);
                        var t = cur; cur = nxt; nxt = t;
                    }
                    if (o.Position != o.Length) o.SetLength(o.Position);
                }
                long c = createdUtc.ToFileTimeUtc(), w = writtenUtc.ToFileTimeUtc();
                SetFileTime(o.SafeFileHandle, ref c, IntPtr.Zero, ref w);
            }
            copied = total;
            return h.Digest();
        }

        /// <summary>Rilegge un file e ne calcola l'impronta. Restituisce anche la lunghezza trovata.</summary>
        public static ulong HashFile(string path, CancellationToken ct, Action<int> onBytes, out long length)
        {
            var h = new XxHash64();
            using (var i = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
            {
                length = i.Length;
                if (length <= Block)
                {
                    var buf = A;
                    int got = 0, r, want = (int)Math.Max(1, length);
                    while (got < want && (r = i.Read(buf, got, want - got)) > 0) got += r;
                    h.Append(buf, 0, got);
                    onBytes?.Invoke(got);
                    return h.Digest();
                }
                var cur = A;
                var nxt = B;
                int n = i.Read(cur, 0, cur.Length);
                while (n > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var other = nxt;
                    var readNext = Task.Run(() => i.Read(other, 0, other.Length));
                    h.Append(cur, 0, n);
                    onBytes?.Invoke(n);
                    n = readNext.Result;
                    var t = cur; cur = nxt; nxt = t;
                }
            }
            return h.Digest();
        }
    }
}