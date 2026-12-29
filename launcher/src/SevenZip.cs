using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DeepSignalLauncher
{
    internal sealed class ArchiveEntry
    {
        public string Name;
        public long Size;
        public bool IsFolder;
        public bool HasData;
        public uint? Crc;
        public DateTime? Modified;
    }

    /// <summary>
    /// Reads .7z archives: one or several folders, the coders Copy, LZMA, LZMA2 and the x86 filter (BCJ), with CRC checks.
    /// Not supported on purpose: encryption, multi-volume archives, BCJ2 and other methods.
    /// </summary>
    internal sealed class SevenZipArchive : IDisposable
    {
        sealed class Coder { public ulong Method; public byte[] Properties = new byte[0]; public long UnpackedSize; }

        sealed class Folder
        {
            public readonly List<Coder> Coders = new List<Coder>();
            public readonly List<int[]> Pairs = new List<int[]>();      // { input index, output index }
            public long PackedAt, PackedSize;
            public uint? Crc;
            public int Streams = 1;
            public readonly List<ArchiveEntry> Entries = new List<ArchiveEntry>();

            /// <summary>The coders in the order the data goes through them.</summary>
            public List<Coder> Chain()
            {
                var chain = new List<Coder>();
                int at = 0;
                while (Pairs.Exists(delegate(int[] p) { return p[0] == at; })) at++;           // the coder whose input is the packed stream
                while (true)
                {
                    if (at >= Coders.Count || chain.Contains(Coders[at])) throw new BadArchiveException("the coders form no chain");
                    chain.Add(Coders[at]);
                    int[] next = Pairs.Find(delegate(int[] p) { return p[1] == at; });
                    if (next == null) break;
                    at = next[0];
                }
                if (chain.Count != Coders.Count) throw new BadArchiveException("the coders form no chain");
                return chain;
            }

            public long UnpackedSize { get { var c = Chain(); return c[c.Count - 1].UnpackedSize; } }
        }

        readonly FileStream file;
        List<Folder> folders = new List<Folder>();
        public readonly List<ArchiveEntry> Entries = new List<ArchiveEntry>();
        public long UnpackedSize { get; private set; }

        public SevenZipArchive(string path)
        {
            file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
            try { ReadHeaders(); }
            catch (IndexOutOfRangeException) { file.Dispose(); throw new BadArchiveException("the header is damaged"); }
            catch (ArgumentException) { file.Dispose(); throw new BadArchiveException("the header is damaged"); }
            catch (OverflowException) { file.Dispose(); throw new BadArchiveException("the header is damaged"); }
            catch { file.Dispose(); throw; }
        }

        public void Dispose() { file.Dispose(); }

        // ---------------------------------------------------------------- headers

        sealed class Reader
        {
            readonly byte[] d; public int Pos;
            public Reader(byte[] data) { d = data; }
            public int Left { get { return d.Length - Pos; } }
            public byte Byte() { return d[Pos++]; }
            public byte[] Bytes(int n) { if (n < 0 || n > Left) throw new BadArchiveException("the header is damaged"); var r = new byte[n]; Buffer.BlockCopy(d, Pos, r, 0, n); Pos += n; return r; }
            public uint UInt32() { uint v = BitConverter.ToUInt32(d, Pos); Pos += 4; return v; }
            public ulong UInt64() { ulong v = BitConverter.ToUInt64(d, Pos); Pos += 8; return v; }

            public long Number()
            {
                int first = Byte(); ulong value = 0;
                for (int i = 0, bit = 0x80; i < 8; i++, bit >>= 1)
                {
                    if ((first & bit) == 0) { value |= (ulong)(first & (bit - 1)) << (8 * i); break; }
                    value |= (ulong)Byte() << (8 * i);
                }
                if (value > long.MaxValue / 4) throw new BadArchiveException("the header is damaged");
                return (long)value;
            }

            public int Count() { long n = Number(); if (n > 10000000) throw new BadArchiveException("the header is damaged"); return (int)n; }

            public bool[] Bits(int n)
            {
                var r = new bool[n]; int b = 0, m = 0;
                for (int i = 0; i < n; i++) { if (m == 0) { b = Byte(); m = 0x80; } r[i] = (b & m) != 0; m >>= 1; }
                return r;
            }

            /// <summary>A bit vector that can be shortened to "all of them".</summary>
            public bool[] OptionalBits(int n)
            {
                if (Byte() == 0) return Bits(n);
                var r = new bool[n]; for (int i = 0; i < n; i++) r[i] = true; return r;
            }

            public uint?[] Digests(int n)
            {
                var have = OptionalBits(n); var r = new uint?[n];
                for (int i = 0; i < n; i++) if (have[i]) r[i] = UInt32();
                return r;
            }

            public void Expect(int id) { if (Byte() != id) throw new BadArchiveException("the header is damaged"); }
        }

        void ReadHeaders()
        {
            var begin = new byte[32];
            if (ReadAt(0, begin) < 32 || begin[0] != '7' || begin[1] != 'z' || begin[2] != 0xBC || begin[3] != 0xAF || begin[4] != 0x27 || begin[5] != 0x1C)
                throw new BadArchiveException("not a 7z archive");
            if (Crc32.Of(begin, 12, 20) != BitConverter.ToUInt32(begin, 8)) throw new BadArchiveException("the header is damaged");
            ulong at = BitConverter.ToUInt64(begin, 12), size = BitConverter.ToUInt64(begin, 20);
            if (size == 0) return;
            if (size > 1 << 28 || at > (ulong)file.Length || 32 + at + size > (ulong)file.Length) throw new BadArchiveException("the archive ends too early");
            var header = new byte[(int)size];
            ReadAt(32 + (long)at, header);
            if (Crc32.Of(header, 0, header.Length) != BitConverter.ToUInt32(begin, 28)) throw new BadArchiveException("the header is damaged");

            var r = new Reader(header);
            int id = r.Byte();
            while (id == 0x17)                                                      // the header itself is packed
            {
                var packed = ReadStreams(r, null);
                if (packed.Count != 1 || packed[0].UnpackedSize > 1 << 28) throw new BadArchiveException("the header is damaged");
                var sink = new MemorySink((int)packed[0].UnpackedSize);
                Unpack(packed[0], sink, CancellationToken.None);
                if (packed[0].Crc.HasValue && Crc32.Of(sink.Data, 0, sink.Data.Length) != packed[0].Crc.Value) throw new BadArchiveException("the header is damaged");
                r = new Reader(sink.Data);
                id = r.Byte();
            }
            if (id != 1) throw new BadArchiveException("the header is damaged");

            var streams = new List<ArchiveEntry>();
            id = r.Byte();
            if (id == 2) { while ((id = r.Byte()) != 0) r.Bytes(r.Count()); id = r.Byte(); }     // archive properties: nothing needed
            if (id == 3) throw new BadArchiveException("additional streams are not supported");
            if (id == 4) { folders = ReadStreams(r, streams); id = r.Byte(); }
            if (id == 5) { ReadFiles(r, streams); id = r.Byte(); }
            if (id != 0) throw new BadArchiveException("the header is damaged");
            foreach (var e in Entries) UnpackedSize += e.Size;
        }

        /// <summary>Folders with their place in the file. With <paramref name="streams"/> also the files' sizes and checksums.</summary>
        static List<Folder> ReadStreams(Reader r, List<ArchiveEntry> streams)
        {
            var result = new List<Folder>();
            long packedAt = 32; var sizes = new long[0];
            int id = r.Byte();
            if (id == 6)
            {
                packedAt += r.Number(); int n = r.Count();
                while ((id = r.Byte()) != 0)
                {
                    if (id == 9) { sizes = new long[n]; for (int i = 0; i < n; i++) sizes[i] = r.Number(); }
                    else if (id == 0xA) r.Digests(n);
                    else throw new BadArchiveException("the header is damaged");
                }
                id = r.Byte();
            }
            if (id == 7)
            {
                r.Expect(0xB); int n = r.Count();
                if (r.Byte() != 0) throw new BadArchiveException("external headers are not supported");
                for (int i = 0; i < n; i++) result.Add(ReadFolder(r));
                r.Expect(0xC);
                foreach (var f in result) foreach (var c in f.Coders) c.UnpackedSize = r.Number();
                while ((id = r.Byte()) != 0)
                {
                    if (id != 0xA) throw new BadArchiveException("the header is damaged");
                    var crc = r.Digests(n); for (int i = 0; i < n; i++) result[i].Crc = crc[i];
                }
                if (sizes.Length != n) throw new BadArchiveException("the header is damaged");
                for (int i = 0; i < n; i++) { result[i].PackedAt = packedAt; result[i].PackedSize = sizes[i]; packedAt += sizes[i]; }
                id = r.Byte();
            }
            var parts = new List<long[]>();
            if (id == 8)
            {
                id = r.Byte();
                if (id == 0xD) { foreach (var f in result) f.Streams = r.Count(); id = r.Byte(); }
                foreach (var f in result)
                {
                    var p = new long[f.Streams]; long rest = f.UnpackedSize;
                    for (int i = 0; i < p.Length; i++)
                    {
                        p[i] = i == p.Length - 1 ? rest : id == 9 ? r.Number() : 0;
                        rest -= p[i]; if (rest < 0) throw new BadArchiveException("the header is damaged");
                    }
                    parts.Add(p);
                }
                if (id == 9) id = r.Byte();
                int unknown = 0;
                foreach (var f in result) if (f.Streams != 1 || !f.Crc.HasValue) unknown += f.Streams;
                var crcs = new uint?[unknown];
                for (; id != 0; id = r.Byte())
                {
                    if (id != 0xA) throw new BadArchiveException("the header is damaged");
                    crcs = r.Digests(unknown);
                }
                if (streams != null)
                    for (int i = 0, k = 0; i < result.Count; i++)
                        foreach (long size in parts[i])
                            Add(result[i], streams, size, result[i].Streams == 1 && result[i].Crc.HasValue ? result[i].Crc : crcs[k++]);
                id = r.Byte();
            }
            else if (streams != null) foreach (var f in result) Add(f, streams, f.UnpackedSize, f.Crc);
            if (id != 0) throw new BadArchiveException("the header is damaged");
            return result;
        }

        static void Add(Folder f, List<ArchiveEntry> streams, long size, uint? crc)
        {
            var e = new ArchiveEntry { Size = size, Crc = crc, HasData = true };
            f.Entries.Add(e); streams.Add(e);
        }

        static Folder ReadFolder(Reader r)
        {
            var f = new Folder(); int n = r.Count();
            if (n < 1 || n > 8) throw new BadArchiveException("the header is damaged");
            for (int i = 0; i < n; i++)
            {
                int flags = r.Byte(); var c = new Coder();
                foreach (byte b in r.Bytes(flags & 15)) c.Method = c.Method << 8 | b;
                if ((flags & 0x10) != 0 && (r.Number() != 1 || r.Number() != 1)) throw new BadArchiveException("the packing method with several streams (BCJ2) is not supported");
                if ((flags & 0x20) != 0) c.Properties = r.Bytes(r.Count());
                f.Coders.Add(c);
            }
            for (int i = 0; i < n - 1; i++) f.Pairs.Add(new[] { r.Count(), r.Count() });
            f.Chain();
            return f;
        }

        void ReadFiles(Reader r, List<ArchiveEntry> streams)
        {
            int n = r.Count();
            var names = new string[n]; var times = new DateTime?[n]; var attributes = new uint[n];
            var noStream = new bool[n]; var emptyFile = new bool[0]; var anti = new bool[0]; int noStreams = 0;
            int id;
            while ((id = r.Byte()) != 0)
            {
                int size = r.Count(), next = r.Pos + size;
                if (size > r.Left) throw new BadArchiveException("the header is damaged");
                if (id == 0xE) { noStream = r.Bits(n); foreach (bool b in noStream) if (b) noStreams++; }
                else if (id == 0xF) emptyFile = r.Bits(noStreams);
                else if (id == 0x10) anti = r.Bits(noStreams);
                else if (id == 0x11)
                {
                    if (r.Byte() != 0) throw new BadArchiveException("external headers are not supported");
                    var all = Encoding.Unicode.GetString(r.Bytes(size - 1)).Split('\0');
                    if (all.Length != n + 1) throw new BadArchiveException("the header is damaged");
                    Array.Copy(all, names, n);
                }
                else if (id == 0x14 || id == 0x15)
                {
                    var have = r.OptionalBits(n);
                    if (r.Byte() != 0) throw new BadArchiveException("external headers are not supported");
                    for (int i = 0; i < n; i++)
                        if (have[i])
                        {
                            if (id == 0x15) attributes[i] = r.UInt32();
                            else { ulong t = r.UInt64(); if (t < 2650467743999999999UL) times[i] = DateTime.FromFileTimeUtc((long)t); }
                        }
                }
                r.Pos = next;
            }
            for (int i = 0, withData = 0, without = 0; i < n; i++)
            {
                ArchiveEntry e;
                if (noStream[i])
                {
                    if (without < anti.Length && anti[without]) throw new BadArchiveException("the header is damaged");
                    e = new ArchiveEntry { IsFolder = !(without < emptyFile.Length && emptyFile[without]) }; without++;
                }
                else e = streams[withData++];
                bool link = (attributes[i] & 0x400) != 0 || ((attributes[i] & 0x8000) != 0 && (attributes[i] >> 28) == 0xA);
                if (link || names[i] == null) throw new BadArchiveException("links are not supported");
                e.Name = names[i]; e.Modified = times[i];
                Entries.Add(e);
            }
        }

        int ReadAt(long at, byte[] to)
        {
            file.Position = at; int got = 0, n;
            while (got < to.Length && (n = file.Read(to, got, to.Length - got)) > 0) got += n;
            return got;
        }

        // ---------------------------------------------------------------- data

        /// <summary>Unpacks everything. The decoder and the disk work side by side.</summary>
        public void Extract(string target, CancellationToken cancel, Action<long> progress)
        {
            foreach (var e in Entries)
            {
                if (e.IsFolder) Directory.CreateDirectory(SafePath.Inside(target, e.Name));
                else if (!e.HasData) { var path = SafePath.Inside(target, e.Name); Directory.CreateDirectory(Path.GetDirectoryName(path)); using (File.Create(path)) { } }
            }
            foreach (var f in folders)
                using (var files = new FileSink(target, f.Entries, progress))
                using (var ahead = new WriteAhead(files, cancel))
                {
                    try { Unpack(f, ahead, ahead.Token); }
                    catch (OperationCanceledException) { ahead.ThrowWriterError(); throw; }
                    ahead.Complete();
                    files.Complete();
                }
        }

        void Unpack(Folder f, IByteSink sink, CancellationToken cancel)
        {
            var chain = f.Chain();
            for (int i = chain.Count - 1; i > 0; i--)
            {
                if (chain[i].Method == 0x03030103 || chain[i].Method == 4) sink = new X86Filter(sink, chain[i].UnpackedSize);
                else if (chain[i].Method != 0) throw Unsupported(chain[i]);
            }
            if (f.PackedAt + f.PackedSize > file.Length) throw new BadArchiveException("the archive ends too early");
            file.Position = f.PackedAt;
            var input = new PackedInput(file, f.PackedSize);
            var first = chain[0];
            if (first.Method == 0)
            {
                if (f.PackedSize != first.UnpackedSize) throw new BadArchiveException("the header is damaged");
                while (input.Unread > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    input.Fill(1);
                    sink.Write(input.Data, input.Pos, input.End - input.Pos); input.Pos = input.End;
                }
            }
            else if (first.Method == 0x21 && first.Properties.Length == 1 && first.Properties[0] <= 40)
            {
                int p = first.Properties[0];
                uint size = p == 40 ? 0xFFFFFFFF : (2u | ((uint)p & 1)) << (p / 2 + 11);
                using (var d = new LzmaDecoder(Fit(size, first), 4, sink, cancel)) d.DecodeLzma2(input, first.UnpackedSize);
            }
            else if (first.Method == 0x030101 && first.Properties.Length == 5)
            {
                using (var d = new LzmaDecoder(Fit(BitConverter.ToUInt32(first.Properties, 1), first), 12, sink, cancel)) d.DecodeLzma(input, first.Properties[0], first.UnpackedSize);
            }
            else throw Unsupported(first);
        }

        /// <summary>No need for a dictionary larger than the data itself.</summary>
        static uint Fit(uint dictionary, Coder c) { return (uint)Math.Min(dictionary, Math.Max(4096, c.UnpackedSize)); }

        static BadArchiveException Unsupported(Coder c) { return new BadArchiveException("the packing method " + c.Method.ToString("x") + " is not supported"); }

        // ---------------------------------------------------------------- sinks

        sealed class MemorySink : IByteSink
        {
            public readonly byte[] Data; int pos;
            public MemorySink(int size) { Data = new byte[size]; }
            public void Write(byte[] buffer, int offset, int count) { Buffer.BlockCopy(buffer, offset, Data, pos, count); pos += count; }
        }

        /// <summary>Cuts the unpacked stream into files and checks each file's CRC.</summary>
        sealed class FileSink : IByteSink, IDisposable
        {
            readonly string target; readonly List<ArchiveEntry> entries; readonly Action<long> progress;
            int index = -1; long left; uint crc; FileStream current; string path;

            public FileSink(string target, List<ArchiveEntry> entries, Action<long> progress) { this.target = target; this.entries = entries; this.progress = progress; }

            public void Write(byte[] buffer, int offset, int count)
            {
                while (count > 0)
                {
                    if (current == null) Next();
                    int n = (int)Math.Min(left, count);
                    if (n > 0)
                    {
                        crc = Crc32.Add(crc, buffer, offset, n);
                        TestHooks.BeforeWrite(n);
                        current.Write(buffer, offset, n);
                        progress(n);
                    }
                    offset += n; count -= n; left -= n;
                    if (left == 0) Finish();
                }
            }

            void Next()
            {
                if (++index >= entries.Count) throw new BadArchiveException("more data than files");
                var e = entries[index];
                path = SafePath.Inside(target, e.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                current = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                left = e.Size; crc = 0;
            }

            void Finish()
            {
                current.Dispose(); current = null;
                var e = entries[index];
                if (e.Crc.HasValue && e.Crc.Value != crc) throw new BadArchiveException("a file has a wrong checksum");
                if (e.Modified.HasValue) File.SetLastWriteTimeUtc(path, e.Modified.Value);
            }

            /// <summary>Files of length zero at the end, and a check that nothing is missing.</summary>
            public void Complete()
            {
                while (current == null && index + 1 < entries.Count && entries[index + 1].Size == 0) { Next(); Finish(); }
                if (current != null || index + 1 != entries.Count) throw new BadArchiveException("some files are missing");
            }

            public void Dispose() { if (current != null) current.Dispose(); }
        }

        /// <summary>Hands the data over to a second thread, so that decoding does not wait for the disk.</summary>
        sealed class WriteAhead : IByteSink, IDisposable
        {
            const int Size = 1 << 20;
            readonly BlockingCollection<ArraySegment<byte>> full = new BlockingCollection<ArraySegment<byte>>(8);
            readonly ConcurrentBag<byte[]> free = new ConcurrentBag<byte[]>();
            readonly CancellationTokenSource stop;
            readonly Task writer;
            public CancellationToken Token { get { return stop.Token; } }

            public WriteAhead(IByteSink next, CancellationToken cancel)
            {
                stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                writer = Task.Factory.StartNew(delegate
                {
                    try
                    {
                        foreach (var block in full.GetConsumingEnumerable(stop.Token)) { next.Write(block.Array, 0, block.Count); free.Add(block.Array); }
                    }
                    catch { stop.Cancel(); throw; }
                }, TaskCreationOptions.LongRunning);
            }

            public void Write(byte[] buffer, int offset, int count)
            {
                while (count > 0)
                {
                    byte[] block; if (!free.TryTake(out block)) block = new byte[Size];
                    int n = Math.Min(count, Size);
                    Buffer.BlockCopy(buffer, offset, block, 0, n);
                    try { full.Add(new ArraySegment<byte>(block, 0, n), stop.Token); }
                    catch (OperationCanceledException) { ThrowWriterError(); throw; }
                    offset += n; count -= n;
                }
            }

            public void Complete() { full.CompleteAdding(); try { writer.Wait(); } catch (AggregateException) { ThrowWriterError(); throw new OperationCanceledException(); } }

            /// <summary>When the writer failed, its own error is the interesting one, not the cancellation that follows from it.</summary>
            public void ThrowWriterError()
            {
                try { writer.Wait(); }
                catch (AggregateException a)
                {
                    foreach (var e in a.Flatten().InnerExceptions)
                        if (!(e is OperationCanceledException)) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw();
                }
            }

            public void Dispose()
            {
                stop.Cancel();
                try { writer.Wait(); } catch (AggregateException) { }
                full.Dispose(); stop.Dispose();
            }

        }

        /// <summary>Turns the absolute call and jump targets of x86 code back into relative ones (BCJ).</summary>
        sealed class X86Filter : IByteSink
        {
            readonly IByteSink next; long left;
            byte[] store = new byte[1 << 16]; int have; uint ip; uint previousMask;

            public X86Filter(IByteSink next, long size) { this.next = next; left = size; }

            public void Write(byte[] buffer, int offset, int count)
            {
                if (store.Length < have + count) Array.Resize(ref store, have + count);
                Buffer.BlockCopy(buffer, offset, store, have, count);
                have += count; left -= count;
                int done = Convert(store, have);
                if (left <= 0) done = have;                                         // the last four bytes are never code
                next.Write(store, 0, done);
                Buffer.BlockCopy(store, done, store, 0, have - done);
                have -= done;
            }

            static bool Sign(byte b) { return b == 0 || b == 0xFF; }

            int Convert(byte[] d, int size)
            {
                if (size < 5) return 0;
                int pos = 0; uint mask = previousMask & 7; int limit = size - 4;
                uint at = ip + 5;
                while (true)
                {
                    int p = pos;
                    while (p < limit && (d[p] & 0xFE) != 0xE8) p++;
                    int gap = p - pos; pos = p;
                    if (p >= limit) { previousMask = gap > 2 ? 0 : mask >> gap; ip += (uint)pos; return pos; }
                    if (gap > 2) mask = 0;
                    else
                    {
                        mask >>= gap;
                        if (mask != 0 && (mask > 4 || mask == 3 || Sign(d[p + (int)(mask >> 1) + 1]))) { mask = (mask >> 1) | 4; pos++; continue; }
                    }
                    if (Sign(d[p + 4]))
                    {
                        uint v = BitConverter.ToUInt32(d, p + 1), cur = at + (uint)pos;
                        pos += 5;
                        v -= cur;
                        if (mask != 0)
                        {
                            int sh = (int)(mask & 6) << 2;
                            if (Sign((byte)(v >> sh))) { v ^= (0x100u << sh) - 1; v -= cur; }
                            mask = 0;
                        }
                        d[p + 1] = (byte)v; d[p + 2] = (byte)(v >> 8); d[p + 3] = (byte)(v >> 16); d[p + 4] = (byte)(0 - ((v >> 24) & 1));
                    }
                    else { mask = (mask >> 1) | 4; pos++; }
                }
            }
        }
    }

    /// <summary>Keeps the names inside an archive from leaving the target folder.</summary>
    internal static class SafePath
    {
        static readonly string[] Reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        /// <summary>The full path for a name from an archive, or an error if the name is not a plain relative path.</summary>
        public static string Inside(string folder, string name)
        {
            var parts = name.Replace('\\', '/').TrimEnd('/').Split('/');
            foreach (string part in parts)
            {
                bool bad = part.Length == 0 || part.Trim(' ', '.').Length == 0 || part.EndsWith(".") || part.EndsWith(" ")
                    || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || Array.IndexOf(Reserved, part.Split('.')[0].TrimEnd().ToUpperInvariant()) >= 0;
                if (bad) throw new BadArchiveException("the archive wants to write to a forbidden place: " + name);
            }
            string root = folder.TrimEnd('\\') + "\\", full = root + string.Join("\\", parts);
            return full;
        }

        /// <summary>Lifts the limit of 260 characters.</summary>
        public static string Long(string path)
        {
            path = Path.GetFullPath(path);
            if (path.StartsWith(@"\\?\")) return path;
            return path.StartsWith(@"\\") ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
        }
    }

    internal static unsafe class Crc32
    {
        static readonly uint[] table = Build();

        static uint[] Build()
        {
            var t = new uint[8 * 256];
            for (uint i = 0; i < 256; i++) { uint r = i; for (int k = 0; k < 8; k++) r = (r & 1) != 0 ? r >> 1 ^ 0xEDB88320 : r >> 1; t[i] = r; }
            for (int i = 256; i < t.Length; i++) t[i] = t[t[i - 256] & 0xFF] ^ t[i - 256] >> 8;
            return t;
        }

        public static uint Of(byte[] data, int offset, int count) { return Add(0, data, offset, count); }

        /// <summary>Continues a checksum; begin with 0.</summary>
        public static uint Add(uint crc, byte[] data, int offset, int count)
        {
            if (count == 0) return crc;
            crc = ~crc;
            fixed (uint* t = table) fixed (byte* d = &data[offset])
            {
                byte* p = d, end = d + count;
                for (; end - p >= 8; p += 8)
                {
                    uint a = *(uint*)p ^ crc, b = *(uint*)(p + 4);
                    crc = t[1792 + (a & 0xFF)] ^ t[1536 + (a >> 8 & 0xFF)] ^ t[1280 + (a >> 16 & 0xFF)] ^ t[1024 + (a >> 24)]
                        ^ t[768 + (b & 0xFF)] ^ t[512 + (b >> 8 & 0xFF)] ^ t[256 + (b >> 16 & 0xFF)] ^ t[b >> 24];
                }
                for (; p < end; p++) crc = t[(crc ^ *p) & 0xFF] ^ crc >> 8;
            }
            return ~crc;
        }
    }
}
