namespace RadioLibrary.Dsp;

/// <summary>From the RDS subcarrier, already moved to 0 Hz, to bits: IEC 62106, 1187.5 bits a second.</summary>
internal sealed class RdsReceiver
{
    private const double BitRate = 1187.5;

    private readonly Fir _lowI, _lowQ, _pulseI, _pulseQ;
    private readonly RdsBlocks _blocks = new();
    private readonly double _step, _lineRate;
    private float[] _i = [], _q = [], _i2 = [], _q2 = [];

    private double _clock, _lineRe, _lineIm, _beforeI, _beforeQ;
    private double _phase, _turn, _size;
    private bool _last;

    public RdsReceiver(double rate)
    {
        int down = Math.Max(1, (int)(rate / 19000));
        // The stereo sound ends 4 kHz away.
        var low = FirDesign.LowPass(3000, 1400, rate, 60);
        (_lowI, _lowQ) = (new(low, down), new(low, down));
        double lowered = rate / down;
        _step = BitRate / lowered;
        _lineRate = _step / 128;

        // The shape in which a bit was sent: one pulse up and one down, half a bit apart.
        int half = (int)(2.5 / _step);
        var pulse = new float[2 * half + 1];
        for (int n = -half; n <= half; n++) pulse[n + half] = (float)((Shape(n * _step + 0.25) - Shape(n * _step - 0.25)) * _step);
        (_pulseI, _pulseQ) = (new(pulse), new(pulse));
    }

    public RdsData Data => _blocks.Data;

    public void Reset() => _blocks.Reset();

    /// <summary>The pulse whose spectrum is a quarter of a cosine up to 2375 Hz.</summary>
    /// <param name="t">In bits.</param>
    private static double Shape(double t)
    {
        double x = 8 * t;
        return Math.Abs(Math.Abs(x) - 1) < 1e-6 ? 1 : 4 / Math.PI * Math.Cos(Math.PI / 2 * x) / (1 - x * x);
    }

    public void Process(ReadOnlySpan<float> i, ReadOnlySpan<float> q)
    {
        int room = _lowI.MaxOutput(i.Length) + 1;
        if (_i.Length < room) (_i, _q, _i2, _q2) = (new float[room], new float[room], new float[room], new float[room]);
        int count = _lowI.Process(i, _i);
        _lowQ.Process(q, _q);
        int made = _pulseI.Process(_i.AsSpan(0, count), _i2);
        _pulseQ.Process(_q.AsSpan(0, count), _q2);
        for (int n = 0; n < made; n++) Next(_i2[n], _q2[n]);
    }

    private void Next(double i, double q)
    {
        // The strength of the signal swings once per bit, and is highest in the middle of one.
        _clock += _step;
        double power = i * i + q * q, angle = -2 * Math.PI * _clock;
        _lineRe += (power * Math.Cos(angle) - _lineRe) * _lineRate;
        _lineIm += (power * Math.Sin(angle) - _lineIm) * _lineRate;
        if (_clock >= 1)
        {
            _clock -= 1;
            double part = Math.Clamp(_clock / _step, 0, 1);
            Bit(i + (_beforeI - i) * part, q + (_beforeQ - q) * part);
            double shift = 0.05 * Math.Atan2(_lineIm, _lineRe) / (2 * Math.PI);
            _clock += shift;
            // What was measured so far moves with the clock.
            double c = Math.Cos(-2 * Math.PI * shift), s = Math.Sin(-2 * Math.PI * shift);
            (_lineRe, _lineIm) = (_lineRe * c - _lineIm * s, _lineRe * s + _lineIm * c);
        }
        (_beforeI, _beforeQ) = (i, q);
    }

    private void Bit(double i, double q)
    {
        double c = Math.Cos(_phase), s = Math.Sin(_phase), along = i * c + q * s, across = q * c - i * s;
        _size += (Math.Abs(along) - _size) * 0.02;
        double error = _size > 1e-12 ? Math.Clamp((along > 0 ? across : -across) / _size, -1, 1) : 0;
        _turn = Math.Clamp(_turn + error * 0.0016, -0.1, 0.1);
        _phase = Math.IEEERemainder(_phase + _turn + error * 0.057, 2 * Math.PI);
        // A one is sent as a change, so it does not matter which way up the signal is.
        bool now = along > 0;
        _blocks.Add(now != _last);
        _last = now;
    }
}

/// <summary>Finds the blocks of 26 bits in a stream, mends small errors, and reads the groups of four.</summary>
internal sealed class RdsBlocks
{
    private const int Lost = 25, Forget = 10 * 1188;
    // Added to the check bits of each block, to tell which it is: A, B, C, D, and C in groups of version B
    private static readonly int[] Offsets = [0x0FC, 0x198, 0x168, 0x1B4, 0x350];
    private static readonly Dictionary<int, int> Errors = [];

    private readonly RdsGroups _groups = new();
    private readonly Queue<(long At, int Index)> _found = new();
    private readonly int[] _blocks = new int[4];        // -1 where it was not readable
    private int _bits, _left, _index, _bad, _silent;
    private long _at;
    private bool _synced, _mended;

    static RdsBlocks()
    {
        for (int n = 0; n < 26; n++)
        {
            Errors[Remainder(1 << n)] = 1 << n;
            if (n < 25) Errors[Remainder(3 << n)] = 3 << n;
        }
    }

    public RdsData Data => _groups.Data;

    public void Reset()
    {
        _synced = false;
        _found.Clear();
        _groups.Clear();
    }

    /// <summary>Of a block by the polynomial of RDS. Without errors, it is the offset of the block.</summary>
    public static int Remainder(int block)
    {
        for (int n = 25; n >= 10; n--) if ((block >> n & 1) != 0) block ^= 0x5B9 << n - 10;
        return block;
    }

    public void Add(bool bit)
    {
        _bits = (_bits << 1 | (bit ? 1 : 0)) & 0x3FFFFFF;
        _at++;
        // A station that is gone should not keep its name.
        if (++_silent == Forget) _groups.Clear();
        if (!_synced) Search();
        else if (--_left == 0)
        {
            _left = 26;
            Take();
        }
    }

    private void Search()
    {
        int which = Array.IndexOf(Offsets, Remainder(_bits));
        if (which < 0) return;
        int index = which == 4 ? 2 : which;
        while (_found.Count > 0 && _at - _found.Peek().At > 8 * 26) _found.Dequeue();
        // In noise, one in 200 looks like a block. Three that fit together are no chance.
        int fit = _found.Count(f => (_at - f.At) % 26 == 0 && ((_at - f.At) / 26 - (index - f.Index)) % 4 == 0);
        _found.Enqueue((_at, index));
        if (fit < 2) return;
        _found.Clear();
        (_synced, _left, _index, _bad, _mended) = (true, 26, index, 0, false);
        Array.Fill(_blocks, -1);
        Take();
    }

    private void Take()
    {
        int remainder = Remainder(_bits), block = _bits;
        bool versionB = _blocks[1] >= 0 && (_blocks[1] & 0x800) != 0;
        int offset = Offsets[_index == 2 && versionB ? 4 : _index];
        bool good = remainder == offset || _index == 2 && _blocks[1] < 0 && remainder == Offsets[4];
        // Mending would also find something in noise, so it is only for a signal that is good otherwise.
        if (!good && _bad < 4 && Errors.TryGetValue(remainder ^ offset, out int error))
        {
            block ^= error;
            good = _mended = true;
        }
        _bad = good ? Math.Max(0, _bad - 2) : _bad + 1;
        _blocks[_index] = good ? block >> 10 : -1;
        if (_index == 3)
        {
            if (_blocks[1] >= 0)
            {
                _silent = 0;
                _groups.Read(_blocks[0], _blocks[1], _blocks[2], _blocks[3], !_mended);
            }
            Array.Fill(_blocks, -1);
            _mended = false;
        }
        _index = (_index + 1) % 4;
        if (_bad > Lost) _synced = false;
    }
}

/// <summary>Reads the groups: station name, text, and the rest.</summary>
internal sealed class RdsGroups
{
    private const string High =
        "áàéèíìóòúùÑÇŞß¡Ĳâäêëîïôöûüñçşǧıĳªα©‰Ǧěňőπ€£$←↑→↓º¹²³±İńűµ¿÷°¼½¾§ÁÀÉÈÍÌÓÒÚÙŘČŠŽĐĿÂÄÊËÎÏÔÖÛÜřčšžđŀÃÅÆŒŷÝÕØÞŊŔĆŚŹŦðãåæœŵýõøþŋŕćśźŧ ";

    private readonly int[] _name = new int[8], _text = new int[64], _nameSeen = new int[4];
    private readonly SortedSet<double> _others = [];
    private int _nameHas, _textHas, _textFirm, _textBefore, _textFlag = -1, _lastId = -1;
    private RdsData _data = RdsData.None;

    /// <summary>May be read from any thread.</summary>
    public RdsData Data => Volatile.Read(ref _data);

    public void Clear()
    {
        (_nameHas, _textHas, _textFirm, _textBefore, _textFlag, _lastId) = (0, 0, 0, 0, -1, -1);
        _others.Clear();
        Array.Clear(_nameSeen);
        Volatile.Write(ref _data, RdsData.None);
    }

    /// <summary>The blocks of a group, -1 where one was lost. The second must be there.</summary>
    /// <param name="firm">Whether they came without errors. Mending goes wrong at times, so what was mended must come twice.</param>
    public void Read(int a, int b, int c, int d, bool firm = true)
    {
        int type = b >> 12;
        bool versionB = (b & 0x800) != 0;
        int id = a >= 0 ? a : versionB ? c : -1;
        if (id >= 0)
        {
            // Twice, before it counts. Another one is another station.
            if (id == _lastId && id != _data.ProgramId)
            {
                if (_data.ProgramId is not null) Clear();
                Volatile.Write(ref _data, _data with { ProgramId = id });
            }
            _lastId = id;
        }
        var data = !firm ? _data : _data with { TrafficProgram = (b & 0x400) != 0, ProgramType = b >> 5 & 31 };
        switch (type)
        {
            case 0:
                if (firm) data = data with { TrafficAnnouncement = (b & 16) != 0, IsMusic = (b & 8) != 0 };
                if (firm && !versionB && c >= 0) data = Others(data, c);
                if (d >= 0) data = Name(data, b & 3, d, firm);
                break;
            case 2:
                data = Text(data, (b & 16) != 0 ? 1 : 0, b & 15, versionB ? [d] : [c, d], firm);
                break;
            case 4 when firm && !versionB && c >= 0 && d >= 0:
                int day = (b & 3) << 15 | c >> 1, hour = (c & 1) << 4 | d >> 12, minute = d >> 6 & 63, halves = (d & 31) * ((d & 32) != 0 ? -1 : 1);
                if (day > 0 && hour < 24 && minute < 60 && Math.Abs(halves) <= 28)
                    data = data with { Clock = new DateTimeOffset(new DateTime(1858, 11, 17).AddDays(day).AddMinutes(hour * 60 + minute), TimeSpan.Zero).ToOffset(TimeSpan.FromMinutes(30 * halves)) };
                break;
        }
        // Only what is new, so that a reader can compare references.
        if (data != _data) Volatile.Write(ref _data, data);
    }

    private RdsData Others(RdsData data, int pair)
    {
        int before = _others.Count;
        // 250 says that the next one is not an FM frequency.
        if (pair >> 8 is >= 1 and <= 204) _others.Add((875 + (pair >> 8)) * 1e5);
        if (pair >> 8 != 250 && (pair & 255) is >= 1 and <= 204) _others.Add((875 + (pair & 255)) * 1e5);
        return _others.Count == before ? data : data with { AlternativeFrequencies = [.. _others] };
    }

    private RdsData Name(RdsData data, int part, int pair, bool firm)
    {
        bool same = _name[2 * part] == pair >> 8 && _name[2 * part + 1] == (pair & 255);
        if (!firm && !same)
        {
            // It counts if it comes again.
            if (_nameSeen[part] == 0) (_name[2 * part], _name[2 * part + 1]) = (pair >> 8, pair & 255);
            _nameHas = 0;
            return data;
        }
        if (!same) Array.Clear(_nameSeen);
        _nameSeen[part]++;
        (_name[2 * part], _name[2 * part + 1]) = (pair >> 8, pair & 255);
        // Some stations let words walk through the name. So its parts belong together if they came one after the other, or,
        // where noise takes many away, if each came twice without a change.
        _nameHas = part == 0 ? 1 : part == _nameHas ? _nameHas + 1 : 0;
        if (_nameHas != 4 && _nameSeen.Min() < 2) return data;
        _nameHas = 0;
        return data with { StationName = Letters(_name) };
    }

    private RdsData Text(RdsData data, int flag, int part, int[] pairs, bool firm)
    {
        if (pairs.Contains(-1) || !firm && flag != _textFlag) return data;
        // The station turns the flag over for a new text.
        if (flag != _textFlag) (_textFlag, _textHas, _textFirm, _textBefore) = (flag, 0, 0, 0);

        int width = 2 * pairs.Length, bit = 1 << part;
        var letters = Enumerable.Range(0, width).Select(n => pairs[n / 2] >> (n % 2 == 0 ? 8 : 0) & 255).ToArray();
        var place = _text.AsSpan(part * width, width);
        bool same = (_textHas & bit) != 0 && place.SequenceEqual(letters);
        // Without a mark for its end, a text ends where it has twice begun again.
        bool again = false;
        if (part == 0)
        {
            again = same && _textHas == _textBefore;
            _textBefore = _textHas;
        }
        if (!same && (_textHas & bit) != 0)
        {
            if (!firm) return data;
            // Another text, without the flag
            if ((_textFirm & bit) != 0) (_textHas, _textFirm) = (0, 0);
        }
        letters.CopyTo(place);
        _textHas |= bit;
        if (firm || same) _textFirm |= bit;

        int whole = 0;
        while (whole < 16 && (_textFirm >> whole & 1) != 0) whole++;
        int end = Array.IndexOf(_text, 13, 0, whole * width);
        if (end >= 0) return data with { RadioText = Letters(_text.AsSpan(0, end)) };
        return whole == 16 || again && _textHas == (1 << whole) - 1 ? data with { RadioText = Letters(_text.AsSpan(0, whole * width)) } : data;
    }

    internal static string Letters(ReadOnlySpan<int> codes)
    {
        var letters = new char[codes.Length];
        for (int n = 0; n < codes.Length; n++) letters[n] = codes[n] >= 128 ? High[codes[n] - 128] : codes[n] >= 32 ? (char)codes[n] : ' ';
        return new string(letters).Trim();
    }
}
