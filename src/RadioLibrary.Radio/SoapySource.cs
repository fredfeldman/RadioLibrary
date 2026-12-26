using System.Runtime.InteropServices;

namespace RadioLibrary.Radio;

/// <summary>A radio that SoapySDR has found.</summary>
/// <param name="Label">For the user.</param>
/// <param name="Driver">hackrf, sdrplay, rtlsdr, airspy…</param>
/// <param name="Arguments">What <see cref="SoapySource"/> takes, to find the same one again.</param>
public sealed record SoapyDevice(string Label, string Driver, string Arguments)
{
    public override string ToString() => Label;
}

/// <summary>
/// Any receiver that SoapySDR has a module for: RTL-SDR, HackRF, Airspy, SDRplay, LimeSDR, Pluto and more.
/// SoapySDR is not a part of this library and must be installed.
/// </summary>
/// <param name="device">From <see cref="Devices"/>, or arguments such as <c>driver=hackrf</c>.</param>
public sealed class SoapySource(string device) : IqSource
{
    // Two drivers at a time do not like being opened.
    private static readonly object Opening = new();

    private readonly object _using = new();
    private readonly string? _label;
    private nint _device, _stream;
    private float[] _iq = [];
    private int _rate = 2_000_000, _silent, _taken;
    private double _center = 100e6;
    private double? _gain;
    private string? _antenna;

    public SoapySource(SoapyDevice device) : this(device.Arguments) => _label = device.Label;

    /// <summary>The folder with SoapySDR, if it is neither beside the program nor in the usual places. Set it first of all.</summary>
    public static string? LibraryFolder { get => SoapyNative.Folder; set => SoapyNative.Folder = value; }

    /// <summary>Whether SoapySDR is there.</summary>
    public static bool IsAvailable => SoapyNative.IsAvailable;

    /// <summary>The radios that are plugged in. It may take seconds.</summary>
    /// <param name="filter">Such as <c>driver=hackrf</c>, which is faster.</param>
    /// <exception cref="RadioException">SoapySDR is not there.</exception>
    public static IReadOnlyList<SoapyDevice> Devices(string filter = "")
    {
        lock (Opening)
        {
            nint list = SoapyNative.SoapySDRDevice_enumerateStrArgs(filter, out nuint count);
            var devices = new List<SoapyDevice>();
            for (int i = 0; i < (int)count; i++)
            {
                var found = Marshal.PtrToStructure<SoapyNative.Kwargs>(list + i * Marshal.SizeOf<SoapyNative.Kwargs>());
                var values = new Dictionary<string, string>();
                for (int k = 0; k < (int)found.Size; k++)
                    values[SoapyNative.Text(Marshal.ReadIntPtr(found.Keys, k * nint.Size))] = SoapyNative.Text(Marshal.ReadIntPtr(found.Values, k * nint.Size));
                string driver = values.GetValueOrDefault("driver", "");
                // A label with a comma would be cut in two, and a serial number is enough.
                string arguments = string.Join(",", values.Where(v => v.Key is "driver" or "serial" || v.Key != "label" && !values.ContainsKey("serial"))
                    .Where(v => !v.Value.Contains(',') && !v.Value.Contains('=')).Select(v => $"{v.Key}={v.Value}"));
                devices.Add(new(values.GetValueOrDefault("label", driver), driver, arguments));
            }
            if (list != 0) SoapyNative.SoapySDRKwargsList_clear(list, count);
            return devices;
        }
    }

    public override string Name => _label ?? device;

    /// <summary>After <see cref="IqSource.Start"/> it is what the radio has made of it.</summary>
    public override int SampleRate
    {
        get => _rate;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            if (IsRunning) throw new InvalidOperationException("Stop it first.");
            _rate = value;
        }
    }

    public override double CenterFrequency
    {
        get => Volatile.Read(ref _center);
        set
        {
            if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_using)
            {
                if (_device != 0) SoapyNative.Check(SoapyNative.SoapySDRDevice_setFrequency(_device, SoapyNative.Receive, 0, value, 0), "Cannot tune");
                Volatile.Write(ref _center, value);
            }
        }
    }

    /// <summary>In dB, from <see cref="GainRange"/>. Null is automatic, where the radio can.</summary>
    public double? Gain
    {
        get => _gain;
        set { lock (_using) { _gain = value; SetGain(); } }
    }

    /// <summary>In dB. Known after <see cref="IqSource.Start"/>.</summary>
    public (double Low, double High) GainRange { get; private set; }

    /// <summary>In Hz. Known after <see cref="IqSource.Start"/>.</summary>
    public IReadOnlyList<(double Low, double High)> SampleRates { get; private set; } = [];

    /// <summary>Known after <see cref="IqSource.Start"/>.</summary>
    public IReadOnlyList<string> Antennas { get; private set; } = [];

    /// <summary>One of <see cref="Antennas"/>, or null for the usual one.</summary>
    public string? Antenna
    {
        get => _antenna;
        set
        {
            lock (_using)
            {
                if (_device != 0 && value is not null) SoapyNative.Check(SoapyNative.SoapySDRDevice_setAntenna(_device, SoapyNative.Receive, 0, value), "Cannot take this antenna");
                _antenna = value;
            }
        }
    }

    /// <summary>How often samples were lost, because the computer or the handler was too slow.</summary>
    public long Overflows { get; private set; }

    private void SetGain()
    {
        if (_device == 0) return;
        if (SoapyNative.SoapySDRDevice_hasGainMode(_device, SoapyNative.Receive, 0))
            SoapyNative.Check(SoapyNative.SoapySDRDevice_setGainMode(_device, SoapyNative.Receive, 0, _gain is null), "Cannot set the gain");
        if (_gain is { } gain) SoapyNative.Check(SoapyNative.SoapySDRDevice_setGain(_device, SoapyNative.Receive, 0, gain), "Cannot set the gain");
    }

    private protected override void Open(CancellationToken stop)
    {
        lock (Opening) lock (_using)
        {
            _device = SoapyNative.SoapySDRDevice_makeStrArgs(device);
            if (_device == 0) throw new RadioException($"{Name} cannot be opened: {SoapyNative.Text(SoapyNative.SoapySDRDevice_lastError())}");

            SampleRates = Ranges(SoapyNative.SoapySDRDevice_getSampleRateRange(_device, SoapyNative.Receive, 0, out nuint count), count);
            Antennas = SoapyNative.Strings(SoapyNative.SoapySDRDevice_listAntennas(_device, SoapyNative.Receive, 0, out count), count);
            var gains = SoapyNative.SoapySDRDevice_getGainRange(_device, SoapyNative.Receive, 0);
            GainRange = (gains.Minimum, gains.Maximum);

            if (_antenna is not null) Antenna = _antenna;
            SoapyNative.Check(SoapyNative.SoapySDRDevice_setSampleRate(_device, SoapyNative.Receive, 0, _rate), $"Cannot take {_rate} samples a second");
            _rate = (int)Math.Round(SoapyNative.SoapySDRDevice_getSampleRate(_device, SoapyNative.Receive, 0));
            CenterFrequency = _center;
            SetGain();

            _stream = SoapyNative.SoapySDRDevice_setupStream(_device, SoapyNative.Receive, "CF32", [0], 1, 0);
            if (_stream == 0) throw new RadioException($"{Name} gives no samples: {SoapyNative.Text(SoapyNative.SoapySDRDevice_lastError())}");
            SoapyNative.Check(SoapyNative.SoapySDRDevice_activateStream(_device, _stream, 0, 0, 0), $"{Name} does not begin");
        }
        _iq = new float[Math.Max(1024, _rate / 30) * 2];
        (_silent, _taken) = (0, 0);
    }

    private static (double, double)[] Ranges(nint list, nuint count)
    {
        var ranges = Enumerable.Range(0, (int)count).Select(i => Marshal.PtrToStructure<SoapyNative.Range>(list + i * Marshal.SizeOf<SoapyNative.Range>())).Select(r => (r.Minimum, r.Maximum)).ToArray();
        if (list != 0) SoapyNative.SoapySDR_free(list);
        return ranges;
    }

    private protected override unsafe bool Read(CancellationToken stop)
    {
        int result;
        fixed (float* first = _iq)
        {
            void* at = first + _taken * 2;
            result = SoapyNative.SoapySDRDevice_readStream(_device, _stream, &at, (nuint)(_iq.Length / 2 - _taken), out _, out _, 100_000);
        }
        if (result == SoapyNative.Overflow) { Overflows++; return true; }
        if (result is SoapyNative.TimedOut or 0)
        {
            // Some are slow to begin.
            if (++_silent > 50) throw new RadioException($"{Name} gives no more samples.");
            return true;
        }
        if (result < 0) throw new RadioException($"{Name} has stopped: {SoapyNative.Text(SoapyNative.SoapySDR_errToStr(result))}");
        _silent = 0;
        _taken += result;
        // The pieces of some drivers are tiny.
        if (_taken < _iq.Length / 2) return true;
        _taken = 0;
        Emit(_iq, CenterFrequency, _rate);
        return true;
    }

    private protected override void Close()
    {
        lock (Opening) lock (_using)
        {
            if (_stream != 0)
            {
                SoapyNative.SoapySDRDevice_deactivateStream(_device, _stream, 0, 0);
                SoapyNative.SoapySDRDevice_closeStream(_device, _stream);
            }
            if (_device != 0) SoapyNative.SoapySDRDevice_unmake(_device);
            (_stream, _device) = (0, 0);
        }
    }
}
