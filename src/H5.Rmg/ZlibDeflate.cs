namespace H5.Rmg;

/// <summary>
/// Raw DEFLATE as the exe's map save makes it: 0x00aaaba0 calls zlib1.dll 1.2.3 (the install's bin/zlib1.dll)
/// <c>deflateInit2_(strm, 9, Z_DEFLATED, -15, 8, Z_DEFAULT_STRATEGY, "1.2.3", 0x38)</c>, then one
/// <c>deflate(strm, Z_FINISH)</c> over the whole file. This is a port of that zlib's deflate.c (deflate_slow, the level 9
/// configuration: good 32, lazy 258, nice 258, chain 4096; longest_match, fill_window) and trees.c (Huffman trees,
/// stored / static / dynamic block choice) for that one call; the output is zlib's byte for byte (every entry of the
/// user's exe-saved .h5m files, test <c>ZlibDeflateMatchesTheExeSavedMaps</c>). The window starts zeroed (zlib reads
/// up to MAX_MATCH bytes past the input end in longest_match; zero matches the saved maps).
/// </summary>
public static class ZlibDeflate
{
    const int WBits = 15, WSize = 1 << WBits, WMask = WSize - 1, WindowSize = 2 * WSize;
    const int HashBits = 8 + 7, HashSize = 1 << HashBits, HashMask = HashSize - 1, HashShift = (HashBits + 3 - 1) / 3;
    const int LitBufSize = 1 << (8 + 6);
    const int MinMatch = 3, MaxMatch = 258, MinLookahead = MaxMatch + MinMatch + 1, MaxDist = WSize - MinLookahead;
    const int GoodMatch = 32, MaxLazy = 258, NiceMatch = 258, MaxChain = 4096, TooFar = 4096;
    const int LengthCodes = 29, Literals = 256, LCodes = Literals + 1 + LengthCodes, DCodes = 30, BlCodes = 19;
    const int HeapSize = 2 * LCodes + 1, MaxBits = 15, MaxBlBits = 7, EndBlock = 256, Rep3_6 = 16, Repz3_10 = 17, Repz11_138 = 18;

    static readonly int[] ExtraLBits = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
    static readonly int[] ExtraDBits = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13 };
    static readonly int[] ExtraBlBits = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 7 };
    static readonly int[] BlOrder = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

    // tr_static_init
    static readonly byte[] LengthCode = new byte[MaxMatch - MinMatch + 1], DistCode = new byte[512];
    static readonly int[] BaseLength = new int[LengthCodes], BaseDist = new int[DCodes];
    static readonly ushort[] StaticLCode = new ushort[LCodes + 2], StaticLLen = new ushort[LCodes + 2];
    static readonly ushort[] StaticDCode = new ushort[DCodes], StaticDLen = new ushort[DCodes];

    static ZlibDeflate()
    {
        int length = 0, code;
        for (code = 0; code < LengthCodes - 1; code++)
        {
            BaseLength[code] = length;
            for (int n = 0; n < 1 << ExtraLBits[code]; n++) LengthCode[length++] = (byte)code;
        }
        LengthCode[length - 1] = (byte)code;
        int dist = 0;
        for (code = 0; code < 16; code++)
        {
            BaseDist[code] = dist;
            for (int n = 0; n < 1 << ExtraDBits[code]; n++) DistCode[dist++] = (byte)code;
        }
        dist >>= 7;
        for (; code < DCodes; code++)
        {
            BaseDist[code] = dist << 7;
            for (int n = 0; n < 1 << (ExtraDBits[code] - 7); n++) DistCode[256 + dist++] = (byte)code;
        }
        var blCount = new ushort[MaxBits + 1];
        int i = 0;
        while (i <= 143) { StaticLLen[i++] = 8; blCount[8]++; }
        while (i <= 255) { StaticLLen[i++] = 9; blCount[9]++; }
        while (i <= 279) { StaticLLen[i++] = 7; blCount[7]++; }
        while (i <= 287) { StaticLLen[i++] = 8; blCount[8]++; }
        GenCodes(StaticLCode, StaticLLen, LCodes + 1, blCount);
        for (i = 0; i < DCodes; i++) { StaticDLen[i] = 5; StaticDCode[i] = (ushort)BiReverse(i, 5); }
    }

    static int DCode(int dist) => dist < 256 ? DistCode[dist] : DistCode[256 + (dist >> 7)];

    static int BiReverse(int code, int len)
    {
        int res = 0;
        do { res |= code & 1; code >>= 1; res <<= 1; } while (--len > 0);
        return res >> 1;
    }

    static void GenCodes(ushort[] code, ushort[] len, int maxCode, ushort[] blCount)
    {
        var next = new ushort[MaxBits + 1];
        int c = 0;
        for (int bits = 1; bits <= MaxBits; bits++) next[bits] = (ushort)(c = (c + blCount[bits - 1]) << 1);
        for (int n = 0; n <= maxCode; n++)
        {
            int l = len[n];
            if (l == 0) continue;
            code[n] = (ushort)BiReverse(next[l]++, l);
        }
    }

    /// <summary>The raw DEFLATE stream of <paramref name="data"/> (zlib 1.2.3, level 9, memLevel 8, 15-bit window).</summary>
    public static byte[] Compress(ReadOnlySpan<byte> data) => new State(data.ToArray()).Run();

    /// <summary>A Huffman tree: zlib's ct_data unions (Freq / Code share one field, Dad / Len the other).</summary>
    sealed class Tree
    {
        public readonly ushort[] Fc, Dl;
        public readonly ushort[]? SLen;
        public readonly int[] Extra; public readonly int ExtraBase, Elems, MaxLength;
        public int MaxCode;
        public Tree(int size, ushort[]? sLen, int[] extra, int extraBase, int elems, int maxLength)
        { Fc = new ushort[size]; Dl = new ushort[size]; SLen = sLen; Extra = extra; ExtraBase = extraBase; Elems = elems; MaxLength = maxLength; }
    }

    sealed class State
    {
        readonly byte[] _in; int _next;
        readonly byte[] _window = new byte[WindowSize];
        readonly ushort[] _prev = new ushort[WSize], _head = new ushort[HashSize];
        int _insH, _blockStart, _matchLength = MinMatch - 1, _prevMatch, _matchAvailable, _strStart, _matchStart, _lookahead;
        int _prevLength = MinMatch - 1;
        readonly Tree _l = new(HeapSize, StaticLLen, ExtraLBits, Literals + 1, LCodes, MaxBits);
        readonly Tree _d = new(2 * DCodes + 1, StaticDLen, ExtraDBits, 0, DCodes, MaxBits);
        readonly Tree _bl = new(2 * BlCodes + 1, null, ExtraBlBits, 0, BlCodes, MaxBlBits);
        readonly ushort[] _blCount = new ushort[MaxBits + 1];
        readonly int[] _heap = new int[2 * LCodes + 1];
        int _heapLen, _heapMax;
        readonly byte[] _depth = new byte[2 * LCodes + 1];
        readonly byte[] _lBuf = new byte[LitBufSize];
        readonly ushort[] _dBuf = new ushort[LitBufSize];
        int _lastLit;
        long _optLen, _staticLen;
        readonly List<byte> _out = new();
        uint _biBuf; int _biValid;

        public State(byte[] input) { _in = input; InitBlock(); }

        public byte[] Run()
        {
            DeflateSlow();
            return _out.ToArray();
        }

        // ---- deflate.c ----
        void UpdateHash(byte c) => _insH = ((_insH << HashShift) ^ c) & HashMask;

        int InsertString(int str)
        {
            UpdateHash(_window[str + MinMatch - 1]);
            int head = _prev[str & WMask] = _head[_insH];
            _head[_insH] = (ushort)str;
            return head;
        }

        void FillWindow()
        {
            do
            {
                int more = WindowSize - _lookahead - _strStart;
                if (_strStart >= WSize + MaxDist)
                {
                    Array.Copy(_window, WSize, _window, 0, WSize);
                    _matchStart -= WSize; _strStart -= WSize; _blockStart -= WSize;
                    for (int n = 0; n < HashSize; n++) { int m = _head[n]; _head[n] = (ushort)(m >= WSize ? m - WSize : 0); }
                    for (int n = 0; n < WSize; n++) { int m = _prev[n]; _prev[n] = (ushort)(m >= WSize ? m - WSize : 0); }
                    more += WSize;
                }
                if (_next == _in.Length) return;
                int len = Math.Min(_in.Length - _next, more);
                Array.Copy(_in, _next, _window, _strStart + _lookahead, len);
                _next += len;
                _lookahead += len;
                if (_lookahead >= MinMatch) { _insH = _window[_strStart]; UpdateHash(_window[_strStart + 1]); }
            } while (_lookahead < MinLookahead && _next != _in.Length);
        }

        int LongestMatch(int curMatch)
        {
            int chainLength = MaxChain, scan = _strStart, bestLen = _prevLength, niceMatch = NiceMatch;
            int limit = _strStart > MaxDist ? _strStart - MaxDist : 0;
            int strend = _strStart + MaxMatch;
            var w = _window;
            byte scanEnd1 = w[scan + bestLen - 1], scanEnd = w[scan + bestLen];
            if (_prevLength >= GoodMatch) chainLength >>= 2;
            if (niceMatch > _lookahead) niceMatch = _lookahead;
            do
            {
                int match = curMatch;
                if (w[match + bestLen] != scanEnd || w[match + bestLen - 1] != scanEnd1 || w[match] != w[scan] || w[++match] != w[scan + 1]) continue;
                // scan[2] and match[2] are equal when the hashes are (HASH_BITS >= 8): zlib skips them.
                int s = scan + 2;
                match++;
                while (w[++s] == w[++match] && s < strend) { }
                int len = MaxMatch - (strend - s);
                if (len > bestLen)
                {
                    _matchStart = curMatch;
                    bestLen = len;
                    if (len >= niceMatch) break;
                    scanEnd1 = w[scan + bestLen - 1];
                    scanEnd = w[scan + bestLen];
                }
            } while ((curMatch = _prev[curMatch & WMask]) > limit && --chainLength != 0);
            return bestLen <= _lookahead ? bestLen : _lookahead;
        }

        void FlushBlock(bool eof)
        {
            FlushBlockTrees(_blockStart >= 0 ? _blockStart : -1, _strStart - _blockStart, eof);
            _blockStart = _strStart;
        }

        void DeflateSlow()
        {
            for (;;)
            {
                if (_lookahead < MinLookahead)
                {
                    FillWindow();
                    if (_lookahead == 0) break;    // flush is Z_FINISH: no need_more return
                }
                int hashHead = 0;
                if (_lookahead >= MinMatch) hashHead = InsertString(_strStart);
                _prevLength = _matchLength; _prevMatch = _matchStart;
                _matchLength = MinMatch - 1;
                if (hashHead != 0 && _prevLength < MaxLazy && _strStart - hashHead <= MaxDist)
                {
                    _matchLength = LongestMatch(hashHead);
                    if (_matchLength <= 5 && _matchLength == MinMatch && _strStart - _matchStart > TooFar) _matchLength = MinMatch - 1;
                }
                if (_prevLength >= MinMatch && _matchLength <= _prevLength)
                {
                    int maxInsert = _strStart + _lookahead - MinMatch;
                    bool flush = TallyDist(_strStart - 1 - _prevMatch, _prevLength - MinMatch);
                    _lookahead -= _prevLength - 1;
                    _prevLength -= 2;
                    do { if (++_strStart <= maxInsert) InsertString(_strStart); } while (--_prevLength != 0);
                    _matchAvailable = 0;
                    _matchLength = MinMatch - 1;
                    _strStart++;
                    if (flush) FlushBlock(false);
                }
                else if (_matchAvailable != 0)
                {
                    if (TallyLit(_window[_strStart - 1])) FlushBlock(false);
                    _strStart++;
                    _lookahead--;
                }
                else
                {
                    _matchAvailable = 1;
                    _strStart++;
                    _lookahead--;
                }
            }
            if (_matchAvailable != 0) { TallyLit(_window[_strStart - 1]); _matchAvailable = 0; }
            FlushBlock(true);
        }

        // ---- trees.c ----
        void InitBlock()
        {
            for (int n = 0; n < LCodes; n++) _l.Fc[n] = 0;
            for (int n = 0; n < DCodes; n++) _d.Fc[n] = 0;
            for (int n = 0; n < BlCodes; n++) _bl.Fc[n] = 0;
            _l.Fc[EndBlock] = 1;
            _optLen = _staticLen = 0;
            _lastLit = 0;
        }

        bool TallyLit(byte c)
        {
            _dBuf[_lastLit] = 0; _lBuf[_lastLit++] = c;
            _l.Fc[c]++;
            return _lastLit == LitBufSize - 1;
        }

        bool TallyDist(int dist, int lc)
        {
            _dBuf[_lastLit] = (ushort)dist; _lBuf[_lastLit++] = (byte)lc;
            dist--;
            _l.Fc[LengthCode[lc] + Literals + 1]++;
            _d.Fc[DCode(dist)]++;
            return _lastLit == LitBufSize - 1;
        }

        bool Smaller(ushort[] fc, int n, int m) => fc[n] < fc[m] || (fc[n] == fc[m] && _depth[n] <= _depth[m]);

        void PqDownHeap(ushort[] fc, int k)
        {
            int v = _heap[k], j = k << 1;
            while (j <= _heapLen)
            {
                if (j < _heapLen && Smaller(fc, _heap[j + 1], _heap[j])) j++;
                if (Smaller(fc, v, _heap[j])) break;
                _heap[k] = _heap[j]; k = j; j <<= 1;
            }
            _heap[k] = v;
        }

        void GenBitLen(Tree t)
        {
            var fc = t.Fc; var dl = t.Dl;
            int h, n, m, bits, overflow = 0;
            for (bits = 0; bits <= MaxBits; bits++) _blCount[bits] = 0;
            dl[_heap[_heapMax]] = 0;
            for (h = _heapMax + 1; h < HeapSize; h++)
            {
                n = _heap[h];
                bits = dl[dl[n]] + 1;
                if (bits > t.MaxLength) { bits = t.MaxLength; overflow++; }
                dl[n] = (ushort)bits;
                if (n > t.MaxCode) continue;
                _blCount[bits]++;
                int xbits = n >= t.ExtraBase ? t.Extra[n - t.ExtraBase] : 0;
                int f = fc[n];
                _optLen += (long)f * (bits + xbits);
                if (t.SLen != null) _staticLen += (long)f * (t.SLen[n] + xbits);
            }
            if (overflow == 0) return;
            do
            {
                bits = t.MaxLength - 1;
                while (_blCount[bits] == 0) bits--;
                _blCount[bits]--;
                _blCount[bits + 1] += 2;
                _blCount[t.MaxLength]--;
                overflow -= 2;
            } while (overflow > 0);
            for (bits = t.MaxLength; bits != 0; bits--)
            {
                n = _blCount[bits];
                while (n != 0)
                {
                    m = _heap[--h];
                    if (m > t.MaxCode) continue;
                    if (dl[m] != bits) { _optLen += ((long)bits - dl[m]) * fc[m]; dl[m] = (ushort)bits; }
                    n--;
                }
            }
        }

        void BuildTree(Tree t)
        {
            var fc = t.Fc; var dl = t.Dl;
            int n, m, maxCode = -1, node;
            _heapLen = 0; _heapMax = HeapSize;
            for (n = 0; n < t.Elems; n++)
            {
                if (fc[n] != 0) { _heap[++_heapLen] = maxCode = n; _depth[n] = 0; }
                else dl[n] = 0;
            }
            while (_heapLen < 2)
            {
                node = _heap[++_heapLen] = maxCode < 2 ? ++maxCode : 0;
                fc[node] = 1;
                _depth[node] = 0;
                _optLen--;
                if (t.SLen != null) _staticLen -= t.SLen[node];
            }
            t.MaxCode = maxCode;
            for (n = _heapLen / 2; n >= 1; n--) PqDownHeap(fc, n);
            node = t.Elems;
            do
            {
                n = _heap[1]; _heap[1] = _heap[_heapLen--]; PqDownHeap(fc, 1);
                m = _heap[1];
                _heap[--_heapMax] = n;
                _heap[--_heapMax] = m;
                fc[node] = (ushort)(fc[n] + fc[m]);
                _depth[node] = (byte)((_depth[n] >= _depth[m] ? _depth[n] : _depth[m]) + 1);
                dl[n] = dl[m] = (ushort)node;
                _heap[1] = node++;
                PqDownHeap(fc, 1);
            } while (_heapLen >= 2);
            _heap[--_heapMax] = _heap[1];
            GenBitLen(t);
            GenCodes(fc, dl, maxCode, _blCount);
        }

        void ScanTree(Tree t, int maxCode)
        {
            var dl = t.Dl; var bl = _bl.Fc;
            int prevLen = -1, curLen, nextLen = dl[0], count = 0, maxCount = 7, minCount = 4;
            if (nextLen == 0) { maxCount = 138; minCount = 3; }
            dl[maxCode + 1] = 0xffff;
            for (int n = 0; n <= maxCode; n++)
            {
                curLen = nextLen; nextLen = dl[n + 1];
                if (++count < maxCount && curLen == nextLen) continue;
                else if (count < minCount) bl[curLen] += (ushort)count;
                else if (curLen != 0) { if (curLen != prevLen) bl[curLen]++; bl[Rep3_6]++; }
                else if (count <= 10) bl[Repz3_10]++;
                else bl[Repz11_138]++;
                count = 0; prevLen = curLen;
                if (nextLen == 0) { maxCount = 138; minCount = 3; }
                else if (curLen == nextLen) { maxCount = 6; minCount = 3; }
                else { maxCount = 7; minCount = 4; }
            }
        }

        void SendTree(Tree t, int maxCode)
        {
            var dl = t.Dl;
            int prevLen = -1, curLen, nextLen = dl[0], count = 0, maxCount = 7, minCount = 4;
            if (nextLen == 0) { maxCount = 138; minCount = 3; }
            for (int n = 0; n <= maxCode; n++)
            {
                curLen = nextLen; nextLen = dl[n + 1];
                if (++count < maxCount && curLen == nextLen) continue;
                else if (count < minCount) { do { SendCode(curLen, _bl); } while (--count != 0); }
                else if (curLen != 0)
                {
                    if (curLen != prevLen) { SendCode(curLen, _bl); count--; }
                    SendCode(Rep3_6, _bl); SendBits(count - 3, 2);
                }
                else if (count <= 10) { SendCode(Repz3_10, _bl); SendBits(count - 3, 3); }
                else { SendCode(Repz11_138, _bl); SendBits(count - 11, 7); }
                count = 0; prevLen = curLen;
                if (nextLen == 0) { maxCount = 138; minCount = 3; }
                else if (curLen == nextLen) { maxCount = 6; minCount = 3; }
                else { maxCount = 7; minCount = 4; }
            }
        }

        int BuildBlTree()
        {
            ScanTree(_l, _l.MaxCode);
            ScanTree(_d, _d.MaxCode);
            BuildTree(_bl);
            int maxBlIndex;
            for (maxBlIndex = BlCodes - 1; maxBlIndex >= 3; maxBlIndex--) if (_bl.Dl[BlOrder[maxBlIndex]] != 0) break;
            _optLen += 3 * (maxBlIndex + 1) + 5 + 5 + 4;
            return maxBlIndex;
        }

        void SendAllTrees(int lcodes, int dcodes, int blcodes)
        {
            SendBits(lcodes - 257, 5); SendBits(dcodes - 1, 5); SendBits(blcodes - 4, 4);
            for (int rank = 0; rank < blcodes; rank++) SendBits(_bl.Dl[BlOrder[rank]], 3);
            SendTree(_l, lcodes - 1);
            SendTree(_d, dcodes - 1);
        }

        void CompressBlock(ushort[] lCode, ushort[] lLen, ushort[] dCode, ushort[] dLen)
        {
            int lx = 0;
            if (_lastLit != 0)
                do
                {
                    int dist = _dBuf[lx], lc = _lBuf[lx++];
                    if (dist == 0) SendBits(lCode[lc], lLen[lc]);
                    else
                    {
                        int code = LengthCode[lc];
                        SendBits(lCode[code + Literals + 1], lLen[code + Literals + 1]);
                        int extra = ExtraLBits[code];
                        if (extra != 0) SendBits(lc - BaseLength[code], extra);
                        dist--;
                        code = DCode(dist);
                        SendBits(dCode[code], dLen[code]);
                        extra = ExtraDBits[code];
                        if (extra != 0) SendBits(dist - BaseDist[code], extra);
                    }
                } while (lx < _lastLit);
            SendBits(lCode[EndBlock], lLen[EndBlock]);
        }

        /// <summary>_tr_flush_block (zlib 1.2.3; level &gt; 0, Z_DEFAULT_STRATEGY); <paramref name="buf"/> -1 = NULL.</summary>
        void FlushBlockTrees(int buf, int storedLen, bool eof)
        {
            BuildTree(_l);
            BuildTree(_d);
            int maxBlIndex = BuildBlTree();
            long optLenB = (_optLen + 3 + 7) >> 3, staticLenB = (_staticLen + 3 + 7) >> 3;
            if (staticLenB <= optLenB) optLenB = staticLenB;
            int last = eof ? 1 : 0;
            if (storedLen + 4 <= optLenB && buf != -1)
            {
                SendBits((0 << 1) + last, 3);
                BiWindup();
                _out.Add((byte)storedLen); _out.Add((byte)(storedLen >> 8));
                _out.Add((byte)~storedLen); _out.Add((byte)(~storedLen >> 8));
                for (int i = 0; i < storedLen; i++) _out.Add(_window[buf + i]);
            }
            else if (staticLenB == optLenB)
            {
                SendBits((1 << 1) + last, 3);
                CompressBlock(StaticLCode, StaticLLen, StaticDCode, StaticDLen);
            }
            else
            {
                SendBits((2 << 1) + last, 3);
                SendAllTrees(_l.MaxCode + 1, _d.MaxCode + 1, maxBlIndex + 1);
                CompressBlock(_l.Fc, _l.Dl, _d.Fc, _d.Dl);
            }
            InitBlock();
            if (eof) BiWindup();
        }

        void SendCode(int c, Tree t) => SendBits(t.Fc[c], t.Dl[c]);

        void SendBits(int value, int length)
        {
            _biBuf |= (uint)value << _biValid;
            _biValid += length;
            while (_biValid >= 16) { _out.Add((byte)_biBuf); _out.Add((byte)(_biBuf >> 8)); _biBuf >>= 16; _biValid -= 16; }
        }

        void BiWindup()
        {
            if (_biValid > 8) { _out.Add((byte)_biBuf); _out.Add((byte)(_biBuf >> 8)); }
            else if (_biValid > 0) _out.Add((byte)_biBuf);
            _biBuf = 0; _biValid = 0;
        }
    }
}
