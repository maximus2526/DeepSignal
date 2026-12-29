using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeepSignalLauncher
{
    /// <summary>Receives unpacked bytes in order.</summary>
    internal interface IByteSink
    {
        void Write(byte[] buffer, int offset, int count);
    }

    /// <summary>The archive's contents make no sense: it is damaged or not of a supported kind.</summary>
    internal sealed class BadArchiveException : Exception
    {
        public BadArchiveException(string message) : base(message) { }
    }

    /// <summary>Reads one packed stream; gives a pointer-friendly buffer with zero padding behind the data.</summary>
    internal sealed class PackedInput
    {
        public const int Padding = 64;
        public readonly byte[] Data = new byte[(1 << 20) + Padding];
        public int Pos, End;
        readonly Stream source;
        long left;

        public PackedInput(Stream source, long length) { this.source = source; left = length; }
        public bool SourceEmpty { get { return left == 0; } }
        public long Unread { get { return left + (End - Pos); } }

        /// <summary>Makes at least <paramref name="count"/> bytes available in a row, or as many as the stream still has.</summary>
        public void Fill(int count)
        {
            if (End - Pos >= count) return;
            Buffer.BlockCopy(Data, Pos, Data, 0, End - Pos);
            End -= Pos; Pos = 0;
            while (left > 0 && End < Data.Length - Padding)
            {
                int n = source.Read(Data, End, (int)Math.Min(left, Data.Length - Padding - End));
                if (n <= 0) throw new BadArchiveException("the archive ends too early");
                End += n; left -= n;
            }
            Array.Clear(Data, End, Padding);
        }

        public void Need(int count)
        {
            Fill(count);
            if (End - Pos < count) throw new BadArchiveException("a packed stream ends too early");
        }

        public byte ReadByte() { Need(1); return Data[Pos++]; }
    }

    /// <summary>
    /// LZMA and LZMA2 decoder, written after the public domain LZMA specification.
    /// Output goes into a sliding buffer that always keeps the last "dictionary" bytes.
    /// The bit decoding is written out in place instead of being a method: that is what makes it fast.
    /// </summary>
    internal sealed unsafe class LzmaDecoder : IDisposable
    {
        const uint Top = 1u << 24;
        const int IsMatch = 0, IsRep = 192, IsRepG0 = 204, IsRepG1 = 216, IsRepG2 = 228, IsRep0Long = 240,
                  PosSlot = 432, PosSpecial = 688, PosAlign = 816, LenCoder = 832, RepLenCoder = LenCoder + 514, Literal = RepLenCoder + 514;
        const int Lead = 16, Tail = 64;

        readonly ushort[] probsArray;
        readonly byte[] window;
        GCHandle probsPin, windowPin;
        readonly ushort* probs;
        readonly byte* start;               // first usable byte of the window; the byte before it is 0
        readonly int capacity;
        readonly uint dictionary;
        readonly IByteSink sink;
        readonly CancellationToken cancel;

        int pos, flushed;                   // offsets from start
        uint origin;                        // stream position of start, for the position dependent contexts
        int lc; uint lpMask, pbMask;
        uint range, code, rep0, rep1, rep2, rep3;
        int state, pending;                 // pending: rest of a match that did not fit below the limit
        bool endMark;

        public LzmaDecoder(uint dictionarySize, int maxLiteralBits, IByteSink sink, CancellationToken cancel)
        {
            if (dictionarySize > 1u << 30) throw new BadArchiveException("the dictionary is larger than 1 GB");
            dictionary = Math.Max(dictionarySize, 4096);
            capacity = (int)dictionary + Math.Max(1 << 22, (int)Math.Min(dictionary, 1u << 25));
            this.sink = sink; this.cancel = cancel;
            window = new byte[Lead + capacity + Tail];
            probsArray = new ushort[Literal + (0x300 << maxLiteralBits)];
            windowPin = GCHandle.Alloc(window, GCHandleType.Pinned);
            probsPin = GCHandle.Alloc(probsArray, GCHandleType.Pinned);
            start = (byte*)windowPin.AddrOfPinnedObject() + Lead;
            probs = (ushort*)probsPin.AddrOfPinnedObject();
        }

        public void Dispose()
        {
            if (windowPin.IsAllocated) windowPin.Free();
            if (probsPin.IsAllocated) probsPin.Free();
        }

        // ---------------------------------------------------------------- streams

        public void DecodeLzma2(PackedInput input, long unpackedSize)
        {
            bool needDictionary = true, needProperties = true, needState = true;
            long total = 0;
            while (true)
            {
                int control = input.ReadByte();
                if (control == 0) break;
                if (control >= 0xE0 || control == 1) { ResetDictionary(); needDictionary = false; needState = true; if (control == 1) needProperties = true; }
                else if (needDictionary) throw new BadArchiveException("the stream does not begin with a new dictionary");

                if (control < 0x80)
                {
                    if (control > 2) throw new BadArchiveException("unknown LZMA2 block");
                    input.Need(2);
                    int size = (input.Data[input.Pos] << 8 | input.Data[input.Pos + 1]) + 1; input.Pos += 2;
                    input.Need(size);
                    MakeRoom(size);
                    Marshal.Copy(input.Data, input.Pos, (IntPtr)(start + pos), size);
                    input.Pos += size; pos += size; total += size;
                }
                else
                {
                    input.Need(4);
                    int i = input.Pos;
                    int size = ((control & 31) << 16 | input.Data[i] << 8 | input.Data[i + 1]) + 1;
                    int packed = (input.Data[i + 2] << 8 | input.Data[i + 3]) + 1;
                    input.Pos += 4;
                    if (control >= 0xC0) { SetProperties(input.ReadByte(), 4); needProperties = false; }
                    if (needProperties) throw new BadArchiveException("a block without properties");
                    if (control >= 0xA0) { ResetState(); needState = false; }
                    if (needState) throw new BadArchiveException("a block without a state");
                    input.Need(packed);
                    if (packed < 5) throw new BadArchiveException("a block is too short");
                    MakeRoom(size);
                    int end = input.Pos + packed;
                    StartRange(input);
                    Decode(input, end, pos + size);
                    if (range < Top) { range <<= 8; code = (code << 8) | input.Data[input.Pos++]; }
                    if (input.Pos != end || code != 0 || pending != 0 || endMark) throw new BadArchiveException("a block is damaged");
                    total += size;
                }
                if (total > unpackedSize) throw new BadArchiveException("more data than promised");
                if (pos - flushed >= 1 << 18) Flush();
            }
            Flush();
            if (total != unpackedSize) throw new BadArchiveException("less data than promised");
        }

        public void DecodeLzma(PackedInput input, byte properties, long unpackedSize)
        {
            SetProperties(properties, 12);
            ResetDictionary(); ResetState();
            input.Need(5); StartRange(input);
            long left = unpackedSize;
            while (left > 0)
            {
                MakeRoom(1);
                int before = pos;
                input.Fill(1 << 16);
                int safe = input.SourceEmpty ? input.End : input.End - PackedInput.Padding;
                Decode(input, safe, (int)Math.Min(capacity, pos + Math.Min(left, 1 << 20)));
                if (input.Pos > input.End || endMark || (pos == before && input.SourceEmpty)) throw new BadArchiveException("the stream is damaged");
                left -= pos - before;
                Flush();
            }
        }

        void StartRange(PackedInput input)
        {
            byte[] d = input.Data; int i = input.Pos;
            if (d[i] != 0) throw new BadArchiveException("a block is damaged");
            range = 0xFFFFFFFF;
            code = (uint)(d[i + 1] << 24 | d[i + 2] << 16 | d[i + 3] << 8 | d[i + 4]);
            input.Pos += 5;
        }

        void SetProperties(int value, int maxLiteralBits)
        {
            if (value >= 9 * 5 * 5) throw new BadArchiveException("wrong LZMA properties");
            lc = value % 9; value /= 9;
            int lp = value % 5;
            if (lc + lp > maxLiteralBits) throw new BadArchiveException("wrong LZMA properties");
            lpMask = (1u << lp) - 1; pbMask = (1u << value / 5) - 1;
        }

        void ResetState()
        {
            for (int i = 0; i < probsArray.Length; i++) probs[i] = 1024;
            state = 0; rep0 = rep1 = rep2 = rep3 = 0; pending = 0; endMark = false;
        }

        void ResetDictionary() { Flush(); pos = flushed = 0; origin = 0; }

        void MakeRoom(int size)
        {
            if (pos + size <= capacity) return;
            Flush();
            int keep = (int)Math.Min((uint)pos, dictionary), drop = pos - keep;
            Buffer.BlockCopy(window, Lead + drop, window, Lead, keep);
            pos = flushed = keep; origin += (uint)drop;
        }

        void Flush()
        {
            cancel.ThrowIfCancellationRequested();
            if (pos > flushed) sink.Write(window, Lead + flushed, pos - flushed);
            flushed = pos;
        }

        // ---------------------------------------------------------------- the decoder itself

        /// <summary>Decodes until the output reaches <paramref name="limit"/> or the input passes <paramref name="stop"/>.</summary>
        void Decode(PackedInput input, int stop, int limit)
        {
            fixed (byte* data = input.Data)
            {
                byte* ip = data + input.Pos, ipStop = data + stop;
                byte* begin = this.start, o = begin + pos, oEnd = begin + limit;
                ushort* probs = this.probs;
                ushort* p;
                uint range = this.range, code = this.code, rep0 = this.rep0, rep1 = this.rep1, rep2 = this.rep2, rep3 = this.rep3;
                uint t, bound, mask, pbMask = this.pbMask, dictionary = this.dictionary, origin = this.origin;
                int state = this.state, len = pending;

                for (; len > 0 && o < oEnd; len--, o++) *o = o[-(long)rep0 - 1];

                while (o < oEnd && ip <= ipStop)
                {
                    uint at = (uint)(o - begin) + origin;
                    int posState = (int)(at & pbMask);

                    if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                    p = probs + (IsMatch + (state << 4) + posState); t = *p; bound = (range >> 11) * t;
                    if (code < bound)
                    {
                        range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                        // ---- a single byte
                        ushort* lit = probs + Literal + 0x300 * (int)(((at & lpMask) << lc) + ((uint)o[-1] >> (8 - lc)));
                        uint sym = 1;
                        if (state >= 7)
                        {
                            uint match = o[-(long)rep0 - 1], offs = 0x100, bit;
                            do
                            {
                                match <<= 1; bit = match & offs;
                                if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                                p = lit + offs + bit + sym; t = *p; bound = (range >> 11) * t;
                                mask = (uint)((long)((ulong)code - bound) >> 63);
                                code -= bound & ~mask; range = bound + (~mask & (range - bound - bound));
                                *p = (ushort)(t - (uint)((int)(t + (mask & 0xFFFFF81Fu)) >> 5));
                                sym = (sym << 1) + 1 + mask; offs &= bit ^ mask;
                            }
                            while (sym < 0x100);
                        }
                        else
                        {
                            do
                            {
                                if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                                p = lit + sym; t = *p; bound = (range >> 11) * t;
                                mask = (uint)((long)((ulong)code - bound) >> 63);
                                code -= bound & ~mask; range = bound + (~mask & (range - bound - bound));
                                *p = (ushort)(t - (uint)((int)(t + (mask & 0xFFFFF81Fu)) >> 5));
                                sym = (sym << 1) + 1 + mask;
                            }
                            while (sym < 0x100);
                        }
                        *o++ = (byte)sym;
                        state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                        continue;
                    }
                    else
                    {
                        range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                    }

                    int lenBase;
                    if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                    p = probs + (IsRep + state); t = *p; bound = (range >> 11) * t;
                    if (code < bound)
                    {
                        range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                        rep3 = rep2; rep2 = rep1; rep1 = rep0;
                        lenBase = LenCoder;
                    }
                    else
                    {
                        range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                        if (rep0 >= (ulong)(o - begin)) throw new BadArchiveException("a reference before the beginning");
                        if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                        p = probs + (IsRepG0 + state); t = *p; bound = (range >> 11) * t;
                        if (code < bound)
                        {
                            range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                            if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                            p = probs + (IsRep0Long + (state << 4) + posState); t = *p; bound = (range >> 11) * t;
                            if (code < bound)
                            {
                                range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                                *o = o[-(long)rep0 - 1]; o++;
                                state = state < 7 ? 9 : 11;
                                continue;
                            }
                            else
                            {
                                range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                            }
                        }
                        else
                        {
                            range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                            uint d;
                            if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                            p = probs + (IsRepG1 + state); t = *p; bound = (range >> 11) * t;
                            if (code < bound)
                            {
                                range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                                d = rep1;
                            }
                            else
                            {
                                range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                                if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                                p = probs + (IsRepG2 + state); t = *p; bound = (range >> 11) * t;
                                if (code < bound)
                                {
                                    range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                                    d = rep2;
                                }
                                else
                                {
                                    range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                                    d = rep3; rep3 = rep2;
                                }
                                rep2 = rep1;
                            }
                            rep1 = rep0; rep0 = d;
                        }
                        lenBase = RepLenCoder;
                    }

                    // ---- length
                    int tree, bits; uint m = 1;
                    if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                    p = probs + (lenBase); t = *p; bound = (range >> 11) * t;
                    if (code < bound)
                    {
                        range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                        tree = lenBase + 2 + (posState << 3); bits = 3; len = 2 - 8;
                    }
                    else
                    {
                        range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                        if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                        p = probs + (lenBase + 1); t = *p; bound = (range >> 11) * t;
                        if (code < bound)
                        {
                            range = bound; *p = (ushort)(t + ((2048 - t) >> 5));
                            tree = lenBase + 130 + (posState << 3); bits = 3; len = 10 - 8;
                        }
                        else
                        {
                            range -= bound; code -= bound; *p = (ushort)(t - (t >> 5));
                            tree = lenBase + 258; bits = 8; len = 18 - 256;
                        }
                    }
                    for (; bits > 0; bits--)
                    {
                        if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                        p = probs + tree + m; t = *p; bound = (range >> 11) * t;
                        mask = (uint)((long)((ulong)code - bound) >> 63);
                        code -= bound & ~mask; range = bound + (~mask & (range - bound - bound));
                        *p = (ushort)(t - (uint)((int)(t + (mask & 0xFFFFF81Fu)) >> 5));
                        m = (m << 1) + 1 + mask;
                    }
                    len += (int)m;

                    if (lenBase == LenCoder)
                    {
                        // ---- distance
                        state = state < 7 ? 7 : 10;
                        tree = PosSlot + ((len < 6 ? len - 2 : 3) << 6); m = 1;
                        for (bits = 6; bits > 0; bits--)
                        {
                            if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                            p = probs + tree + m; t = *p; bound = (range >> 11) * t;
                            mask = (uint)((long)((ulong)code - bound) >> 63);
                            code -= bound & ~mask; range = bound + (~mask & (range - bound - bound));
                            *p = (ushort)(t - (uint)((int)(t + (mask & 0xFFFFF81Fu)) >> 5));
                            m = (m << 1) + 1 + mask;
                        }
                        uint slot = m - 64;
                        if (slot < 4) rep0 = slot;
                        else
                        {
                            int direct = (int)(slot >> 1) - 1;
                            rep0 = 2 | (slot & 1);
                            if (slot < 14)
                            {
                                rep0 <<= direct;
                                tree = PosSpecial + (int)rep0 - (int)slot - 1;
                            }
                            else
                            {
                                for (direct -= 4; direct > 0; direct--)
                                {
                                    if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                                    range >>= 1; code -= range;
                                    mask = 0 - (code >> 31);
                                    code += range & mask;
                                    rep0 = (rep0 << 1) + 1 + mask;
                                }
                                rep0 <<= 4; direct = 4;
                                tree = PosAlign;
                            }
                            m = 1;
                            for (bits = 0; bits < direct; bits++)
                            {
                                if (range < Top) { range <<= 8; code = (code << 8) | *ip++; }
                                p = probs + tree + m; t = *p; bound = (range >> 11) * t;
                                mask = (uint)((long)((ulong)code - bound) >> 63);
                                code -= bound & ~mask; range = bound + (~mask & (range - bound - bound));
                                *p = (ushort)(t - (uint)((int)(t + (mask & 0xFFFFF81Fu)) >> 5));
                                m = (m << 1) + 1 + mask; rep0 += (1 + mask) << bits;
                            }
                            if (rep0 == 0xFFFFFFFF) { endMark = true; len = 0; break; }
                        }
                    }
                    else state = state < 7 ? 8 : 11;

                    if (rep0 >= (ulong)(o - begin) || rep0 >= dictionary) throw new BadArchiveException("a reference before the beginning");

                    // ---- repeat earlier bytes
                    int n = (int)Math.Min(len, oEnd - o);
                    long back = (long)rep0 + 1;
                    byte* to = o + n;
                    if (back >= 8) { do { *(ulong*)o = *(ulong*)(o - back); o += 8; } while (o < to); }   // may write up to 7 bytes too far: the next bytes cover them
                    else { do { *o = o[-back]; o++; } while (o < to); }
                    o = to;
                    len -= n;
                }

                this.range = range; this.code = code; this.rep0 = rep0; this.rep1 = rep1; this.rep2 = rep2; this.rep3 = rep3;
                this.state = state; pending = o < oEnd ? 0 : Math.Max(len, 0);
                pos = (int)(o - begin); input.Pos = (int)(ip - data);
            }
        }
    }
}
