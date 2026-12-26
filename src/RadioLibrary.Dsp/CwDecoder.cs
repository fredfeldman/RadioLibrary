using System.Numerics;
using System.Text;

namespace RadioLibrary.Dsp;

/// <summary>Reads Morse code. It finds the pitch and the speed by itself.</summary>
/// <remarks>It is made for keyers and good operators, from 5 to 60 words per minute. The text comes about two seconds late: by then it is known how loud and how high the signal is.</remarks>
public sealed class CwDecoder : TextDecoder
{
    private const string Table = "A.- B-... C-.-. D-.. E. F..-. G--. H.... I.. J.--- K-.- L.-.. M-- N-. O--- P.--. Q--.- R.-. S... T- U..- V...- W.-- X-..- Y-.-- Z--.. "
        + "0----- 1.---- 2..--- 3...-- 4....- 5..... 6-.... 7--... 8---.. 9----. ..-.-.- ,--..-- ?..--.. /-..-. =-...- '.----. !-.-.-- (-.--. )-.--.- &.-... "
        + ":---... ;-.-.-. +.-.-. --....- \".-..-. $...-..- @.--.-. _..--.-";

    private static readonly Dictionary<string, string> Read = [];
    private static readonly Dictionary<char, string> Write = [];

    static CwDecoder()
    {
        foreach (string entry in Table.Split(' ')) (Read[entry[1..]], Write[entry[0]]) = (entry[..1], entry[1..]);
        // + and AR are the same, and so are = and BT, & and AS, ( and KN.
        Read["...-.-"] = "<SK>";
        Read["-.-.-"] = "<KA>";
        Read["........"] = "<HH>";
    }

    /// <summary>The dots and dashes of a character, or null if it has none.</summary>
    public static string? Morse(char character) => Write.GetValueOrDefault(char.ToUpperInvariant(character));

    private readonly record struct Run(bool IsOn, double Length);

    private readonly Fir _lowI, _lowQ;
    private readonly double _rate;              // of the envelope, about 1000 a second
    private float[] _i = [], _q = [], _lowI2 = [], _lowQ2 = [];
    private Oscillator _oscillator;
    private readonly Fft _fft;
    private readonly double[] _window, _power;
    private readonly float[] _sound, _delayed;
    private readonly Complex[] _work;
    private int _soundAt, _untilLook, _delayedAt;
    private double _toneLasts;                  // in seconds, until it counts as gone

    private readonly Complex[] _last = new Complex[256];
    private readonly double[] _levels;          // of some seconds
    private readonly double[] _sorted = new double[400];
    private int _at, _levelAt, _untilLevels;
    private long _seen;
    private int _empty;
    private double _high, _floor, _noise;

    private bool _on;
    private double _length;                     // of this mark or gap so far
    private bool _letterDone = true, _spaceDone = true;
    private (bool, bool) _done;                 // the two before this mark
    private double _unit = 60;                  // in steps of the envelope
    private bool _known;
    private readonly List<Run> _held = [];
    private readonly Queue<double> _marks = new(), _gaps = new();
    private readonly StringBuilder _symbol = new(), _text = new();
    private double _pitch;

    /// <param name="pitch">In Hz, where to look first. The <see cref="ReceiverSettings.CwPitch"/>.</param>
    public CwDecoder(int sampleRate, double pitch = 700) : base(sampleRate)
    {
        _pitch = CheckedTone(pitch, sampleRate);
        int down = Math.Max(1, sampleRate / 1000);
        _rate = (double)sampleRate / down;
        var taps = FirDesign.LowPass(110, 120, sampleRate, 50);
        (_lowI, _lowQ) = (new(taps, down), new(taps, down));
        _levels = new double[(int)(4 * _rate)];
        int size = (int)BitOperations.RoundUpToPowerOf2((uint)(sampleRate * 0.25));
        (_fft, _window, _power, _sound, _work) = (new(size), Fft.Window(FftWindow.Hann, size), new double[size / 2], new float[size], new Complex[size]);
        _delayed = new float[(int)(0.7 * sampleRate)];
        Reset();
    }

    /// <summary>Looks for the strongest tone between <see cref="LowestPitch"/> and <see cref="HighestPitch"/>. Otherwise it stays where it is.</summary>
    public bool FindsPitch { get; set; } = true;
    /// <summary>In Hz.</summary>
    public double LowestPitch { get; set; } = 300;
    /// <summary>In Hz.</summary>
    public double HighestPitch { get; set; } = 1200;

    /// <summary>In Hz, the tone it listens to.</summary>
    public double Pitch
    {
        get => Volatile.Read(ref _pitch);
        set { Volatile.Write(ref _pitch, CheckedTone(value, SampleRate)); _oscillator.Tune(value, SampleRate); }
    }

    /// <summary>In words per minute, by the word PARIS. NaN before the first characters.</summary>
    public double Speed => _known ? 1200 / (_unit * 1000 / _rate) : double.NaN;

    public override bool HasSignal => _toneLasts > 0 && _high > 5.5 * _noise && _high > 1e-6;

    public override void Reset()
    {
        _oscillator = new();
        _oscillator.Tune(_pitch, SampleRate);
        Array.Clear(_last);
        Array.Clear(_levels);
        Array.Clear(_power);
        Array.Clear(_sound);
        Array.Clear(_delayed);
        (_delayedAt, _toneLasts, _empty) = (0, 0, (int)(0.75 * _rate));
        (_at, _levelAt, _untilLevels, _seen, _high, _floor, _noise, _on, _length, _letterDone, _spaceDone, _unit, _known) = (0, 0, 0, 0, 0, 0, 0, false, 0, true, true, 0.06 * _rate, false);
        (_soundAt, _untilLook) = (0, _sound.Length);
        _held.Clear();
        _marks.Clear();
        _gaps.Clear();
        _symbol.Clear();
        _text.Clear();
    }

    public override string Process(ReadOnlySpan<float> sound)
    {
        if (_i.Length < sound.Length) (_i, _q, _lowI2, _lowQ2) = (new float[sound.Length], new float[sound.Length], new float[sound.Length + 1], new float[sound.Length + 1]);
        for (int n = 0; n < sound.Length; n++)
        {
            float v = float.IsFinite(sound[n]) ? sound[n] : 0;
            var z = _delayed[_delayedAt] * _oscillator.Next();
            _delayed[_delayedAt] = v;
            _delayedAt = (_delayedAt + 1) % _delayed.Length;
            (_i[n], _q[n]) = ((float)z.Real, (float)z.Imaginary);
            _sound[_soundAt] = v;
            _soundAt = (_soundAt + 1) % _sound.Length;
            if (--_untilLook > 0) continue;
            _untilLook = _sound.Length / 2;
            _toneLasts -= (double)_untilLook / SampleRate;
            FindPitch();
        }
        int count = _lowI.Process(_i.AsSpan(0, sound.Length), _lowI2);
        _lowQ.Process(_q.AsSpan(0, sound.Length), _lowQ2);
        for (int n = 0; n < count; n++) Take(new(_lowI2[n], _lowQ2[n]));
        string text = _text.ToString();
        _text.Clear();
        return text;
    }

    private void FindPitch()
    {
        int size = _sound.Length;
        for (int n = 0; n < size; n++) _work[n] = _sound[(_soundAt + n) % size] * _window[n];
        _fft.Transform(_work);
        double hz = (double)SampleRate / size;
        int from = Math.Max(1, (int)(LowestPitch / hz)), to = Math.Min(_power.Length - 2, (int)(HighestPitch / hz));
        if (to <= from + 4) return;
        int top = from;
        for (int k = from - 1; k <= to + 1; k++)
        {
            // Over about half a second, as there are gaps
            _power[k] = 0.7 * _power[k] + 0.3 * (_work[k].Real * _work[k].Real + _work[k].Imaginary * _work[k].Imaginary);
            if (k >= from && k <= to && _power[k] > _power[top]) top = k;
        }
        var some = _power[from..(to + 1)];
        Array.Sort(some);
        // What it hears now stays, unless something else is clearly stronger.
        int now = Math.Clamp((int)Math.Round(_pitch / hz), from, to);
        double here = Math.Max(_power[now], Math.Max(_power[now - 1], _power[now + 1])), least = Math.Max(1e-9, 12 * some[some.Length / 2]);
        // Noise has no tone that stands out. What is heard now is read only later, so it must last until then.
        if (here > least) _toneLasts = 3.5;
        if (!FindsPitch || _power[top] < least || Math.Abs(top - now) > 1 && _power[top] < 3 * here) return;
        double a = Math.Sqrt(_power[top - 1]), b = Math.Sqrt(_power[top]), c = Math.Sqrt(_power[top + 1]);
        double pitch = (top + Math.Clamp(0.5 * (a - c) / (a - 2 * b + c), -0.5, 0.5)) * hz;
        if (Math.Abs(pitch - _pitch) > 3) Pitch = pitch;
        _toneLasts = 3.5;
    }

    private void Take(Complex z)
    {
        // Nothing has come through the delay yet. It would look like a very quiet band.
        if (_empty > 0) { _empty--; return; }
        _last[_at++ & 255] = z;
        // Half a dot wide: as narrow as can be, and still quick enough
        int width = _known ? Math.Clamp((int)(_unit * 0.5), 6, 120) : 16;
        Complex sum = 0;
        for (int n = 1; n <= width; n++) sum += _last[(_at - n) & 255];
        _levels[_levelAt] = sum.Magnitude / width;
        _levelAt = (_levelAt + 1) % _levels.Length;
        _seen++;
        if (--_untilLevels <= 0)
        {
            _untilLevels = 50;
            Measure();
        }
        // It reads what came a while ago. By now it is known how loud that was, compared with the rest.
        int late = (int)(0.8 * _rate);
        if (_seen > late) Read1(_levels[(_levelAt - 1 - late + 2 * _levels.Length) % _levels.Length]);
    }

    private void Measure()
    {
        int have = (int)Math.Min(_seen, _levels.Length), count = Math.Min(_sorted.Length, have);
        for (int n = 0; n < count; n++) _sorted[n] = _levels[(_levelAt - 1 - (int)((long)n * have / count) + 2 * _levels.Length) % _levels.Length];
        Array.Sort(_sorted, 0, count);
        (_high, _floor) = (_sorted[(int)(0.97 * count)], _sorted[(int)(0.2 * count)]);
        // What is no mark is noise. Where a level lies among those tells how strong it is.
        int marks = 0;
        while (marks < count && _sorted[count - 1 - marks] > (_high + _floor) / 2) marks++;
        _noise = _floor / Math.Sqrt(-2 * Math.Log(1 - Math.Min(0.9, 0.2 * count / Math.Max(1, count - marks))));
    }

    private void Read1(double level)
    {
        double middle = Math.Max(_floor + (_high - _floor) * (_on ? 0.42 : 0.52), (_on ? 2.2 : 2.9) * _noise);
        bool on = HasSignal && level > middle;
        if (on == _on)
        {
            _length++;
            if (!_on) Gap();
            return;
        }
        if (_length < _unit * 0.3)
        {
            // Too short for a dot, or for the gap after one: a click, or a hole.
            if (_held.Count > 0 && _held[^1].IsOn == on)
            {
                _length += _held[^1].Length;
                _held.RemoveAt(_held.Count - 1);
                // The gap goes on, and what was written for it stays.
                if (!on) (_letterDone, _spaceDone) = _done;
            }
            _on = on;
            return;
        }
        _held.Add(new(_on, _length));
        (_on, _length) = (on, 1);
        if (on) (_done, _letterDone, _spaceDone) = ((_letterDone, _spaceDone), false, false);
        Work();
    }

    /// <summary>A letter ends when the gap gets long, and not when the next one begins.</summary>
    private void Gap()
    {
        if (!_known)
        {
            // Nothing more comes: go by what there is.
            if (_held.Any(r => r.IsOn) && _length > 1.2 * _rate) Work(true);
            else return;
        }
        if (!_letterDone && _length >= 2 * _unit)
        {
            Work(true);
            EndLetter();
            _letterDone = true;
        }
        if (!_spaceDone && _length >= 5 * _unit)
        {
            _text.Append(' ');
            _spaceDone = true;
        }
        if (_length < 3 * _rate || !_known) return;
        // Whoever comes next may be quicker or slower.
        (_known, _unit) = (false, 0.06 * _rate);
        _marks.Clear();
        _gaps.Clear();
    }

    /// <summary>Reads what is held back. The last mark and gap may still change, unless there is no more.</summary>
    private void Work(bool all = false)
    {
        if (!_known)
        {
            if (_held.Count(r => r.IsOn) < 8 && !all) return;
            foreach (var run in _held) Learn(run);
            _known = true;
            _symbol.Clear();
            bool begun = false;
            // The gaps in between have not been read yet.
            for (int n = 0; n < _held.Count; n++)
            {
                if (_held[n].IsOn) { begun = true; Mark(_held[n].Length); }
                else if (begun && _held[n].Length >= 2 * _unit)
                {
                    EndLetter();
                    if (_held[n].Length >= 5 * _unit) _text.Append(' ');
                }
            }
            _held.Clear();
            return;
        }
        while (_held.Count > (all ? 0 : 1))
        {
            var run = _held[0];
            _held.RemoveAt(0);
            Learn(run);
            if (run.IsOn) Mark(run.Length);
        }
    }

    private void Mark(double length) => _symbol.Append(length < 2 * _unit ? '.' : '-');

    private void EndLetter()
    {
        if (_symbol.Length == 0) return;
        string symbol = _symbol.ToString();
        _symbol.Clear();
        _text.Append(Read.TryGetValue(symbol, out string? text) ? text : "#");
    }

    /// <summary>The length of a dot, from the last marks and gaps.</summary>
    private void Learn(Run run)
    {
        if (!run.IsOn)
        {
            if (run.Length < _rate) Keep(_gaps, run.Length);
            return;
        }
        Keep(_marks, run.Length);
        double[] marks = [.. _marks.Order()];
        // Dots and dashes are where the lengths make their largest jump.
        int split = 0;
        double jump = 1.7;
        for (int n = 1; n < marks.Length; n++) if (marks[n] / marks[n - 1] > jump) (split, jump) = (n, marks[n] / marks[n - 1]);
        double unit;
        if (split > 0) unit = marks.Sum() / (split + 3 * (marks.Length - split));
        else
        {
            // All alike. The shortest gaps are as long as a dot.
            double mean = marks.Average(), gap = _gaps.Count == 0 ? _unit : _gaps.Order().Take(_gaps.Count / 3 + 1).Average();
            unit = mean > 2 * gap ? mean / 3 : mean;
        }
        _unit = Math.Clamp(unit, 0.018 * _rate, 0.26 * _rate);
    }

    private static void Keep(Queue<double> queue, double length)
    {
        queue.Enqueue(length);
        while (queue.Count > 20) queue.Dequeue();
    }
}
