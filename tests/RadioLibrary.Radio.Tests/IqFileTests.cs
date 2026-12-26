using System.Diagnostics;
using System.Text;
using RadioLibrary.Radio;

namespace RadioLibrary.Tests;

public class IqFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("iq").FullName;
    public void Dispose() => Directory.Delete(_folder, true);
    private string In(string name) => Path.Combine(_folder, name);

    private static float[] Tone(int count) => [.. Enumerable.Range(0, count * 2).Select(i => (float)(0.7 * (i % 2 == 0 ? Math.Cos(i / 2 * 0.1) : Math.Sin(i / 2 * 0.1))))];

    /// <summary>Everything there is, as fast as it goes.</summary>
    private static List<(double Center, float[] Iq)> PlayAll(IqPlayer player)
    {
        var blocks = new List<(double, float[])>();
        using var end = new ManualResetEventSlim();
        Exception? error = null;
        player.Speed = 0;
        player.Samples += (iq, center, _) => blocks.Add((center, iq.ToArray()));
        player.Stopped += e => { error = e; end.Set(); };
        player.Start();
        Assert.True(end.Wait(10000));
        Assert.Null(error);
        return blocks;
    }

    [Theory]
    [InlineData("a.wav", IqFormat.Cu8, 0.005)]
    [InlineData("a.wav", IqFormat.Cs16, 0.0001)]
    [InlineData("a.wav", IqFormat.Cf32, 0)]
    [InlineData("a", IqFormat.Cu8, 0.005)]
    [InlineData("a.sigmf-data", IqFormat.Cs8, 0.005)]
    [InlineData("a.sigmf-meta", IqFormat.Cs16, 0.0001)]
    [InlineData("a", IqFormat.Cf32, 0)]
    public void What_is_recorded_comes_back(string name, IqFormat format, double tolerance)
    {
        var iq = Tone(10_000);
        string file;
        using (var recorder = new IqRecorder(In(name), 48000, 145_500_000, format, "A test"))
        {
            recorder.Write(iq.AsSpan(0, 6000));
            recorder.Write(iq.AsSpan(6000));
            file = recorder.FilePath;
            Assert.Equal((10_000, 0), (recorder.Samples, recorder.Clipped));
            recorder.Dispose();
            Assert.Equal(new FileInfo(file).Length, recorder.FileSize);
        }
        using var player = new IqPlayer(file);
        Assert.Equal((48000, 10_000L, format, 145_500_000.0), (player.SampleRate, player.Length, player.Format, player.CenterFrequency));
        Assert.Equal(name.EndsWith("wav") ? null : "A test", player.Description);
        var back = PlayAll(player).SelectMany(b => b.Iq).ToArray();
        Assert.Equal(iq.Length, back.Length);
        Assert.All(iq.Zip(back), p => Assert.InRange(Math.Abs(p.First - p.Second), 0, tolerance));
    }

    [Fact]
    public void Retuning_is_remembered()
    {
        using (var recorder = new IqRecorder(In("a"), 48000, 1e6))
        {
            // Tuned before the first sample
            recorder.Write(Tone(5000), 2e6);
            recorder.Write(Tone(3000), 2e6);
            recorder.Write(Tone(4000), 3e6);
        }
        using var player = new IqPlayer(In("a.sigmf-meta"));
        var blocks = PlayAll(player);
        Assert.Equal(8000, blocks.Where(b => b.Center == 2e6).Sum(b => b.Iq.Length / 2));
        Assert.Equal(4000, blocks.Where(b => b.Center == 3e6).Sum(b => b.Iq.Length / 2));

        using var wav = new IqRecorder(In("a.wav"), 48000, 1e6);
        wav.Write(Tone(10), 1e6);
        Assert.Throws<InvalidOperationException>(() => wav.Write(Tone(10), 2e6));
    }

    [Fact]
    public void Too_loud_is_cut_off_and_counted()
    {
        using var recorder = new IqRecorder(In("a"), 48000, 0);
        recorder.Write([1, -1, 1.5f, -2, float.NaN, 0.5f]);
        Assert.Equal(2, recorder.Clipped);
        recorder.Dispose();
        var bytes = File.ReadAllBytes(In("a.sigmf-data"));
        Assert.Equal([32767, -32768, 32767, -32768, 0, 16384], Enumerable.Range(0, 6).Select(i => (int)BitConverter.ToInt16(bytes, 2 * i)));
    }

    [Fact]
    public void Nothing_is_overwritten()
    {
        new IqRecorder(In("a"), 48000, 0).Dispose();
        Assert.Throws<IOException>(() => new IqRecorder(In("a"), 48000, 0));
        new IqRecorder(In("a.wav"), 48000, 0).Dispose();
        Assert.Throws<IOException>(() => new IqRecorder(In("a.wav"), 48000, 0));
    }

    [Fact]
    public void A_wav_file_beyond_4_GB_has_the_larger_header()
    {
        // The limit is lowered, so that it does not take 4 GB.
        using (var recorder = new IqRecorder(In("a.wav"), 48000, 7e6, IqFormat.Cs16, null, null, 1000)) recorder.Write(Tone(1000));
        var bytes = File.ReadAllBytes(In("a.wav"));
        Assert.Equal("RF64", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("ds64", Encoding.ASCII.GetString(bytes, 12, 4));
        Assert.Equal(bytes.Length - 8, BitConverter.ToInt64(bytes, 20));
        Assert.Equal(4000, BitConverter.ToInt64(bytes, 28));
        using var player = new IqPlayer(In("a.wav"));
        Assert.Equal((1000L, 7e6), (player.Length, player.CenterFrequency));
    }

    [Theory]
    [InlineData("a.wav")]
    [InlineData("a")]
    public void A_recording_that_broke_off_can_be_played(string name)
    {
        var recorder = new IqRecorder(In(name), 48000, 7e6);
        recorder.Write(Tone(500_000));
        // Copied before its end is written, as if the computer had stopped.
        Directory.CreateDirectory(In("copy"));
        foreach (string file in Directory.GetFiles(_folder))
            using (var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var to = File.Create(Path.Combine(_folder, "copy", Path.GetFileName(file)))) from.CopyTo(to);
        recorder.Dispose();
        using var player = new IqPlayer(Path.Combine(_folder, "copy", name == "a" ? "a.sigmf-data" : name));
        Assert.InRange(player.Length, 200_000, 500_000);
        Assert.Equal(7e6, player.CenterFrequency);
    }

    [Fact]
    public void Files_of_other_programs_are_read()
    {
        // The extensible form, a chunk of odd length, and the frequency only in the name
        using (var w = new BinaryWriter(File.Create(In("HDSDR_20260101_120000Z_7100kHz_RF.wav"))))
        {
            w.Write("RIFF"u8); w.Write(0); w.Write("WAVE"u8);
            w.Write("LIST"u8); w.Write(3); w.Write(new byte[4]);
            w.Write("fmt "u8); w.Write(40); w.Write((ushort)0xFFFE); w.Write((ushort)2); w.Write(96000); w.Write(384000); w.Write((ushort)4); w.Write((ushort)16);
            w.Write((ushort)22); w.Write((ushort)16); w.Write(3); w.Write((ushort)1); w.Write(new byte[14]);
            w.Write("data"u8); w.Write(400); w.Write(new byte[400]);
        }
        using var player = new IqPlayer(In("HDSDR_20260101_120000Z_7100kHz_RF.wav"));
        Assert.Equal((96000, 100L, 7.1e6), (player.SampleRate, player.Length, player.CenterFrequency));

        File.WriteAllBytes(In("x.cs8"), [0, 0, 64, 192]);
        using var raw = new IqPlayer(In("x.cs8"), IqFormat.Cs8, 2_000_000, 98e6);
        Assert.Equal([0, 0, 0.5f, -0.5f], PlayAll(raw).SelectMany(b => b.Iq));
        Assert.Equal(98e6, IqPlayer.FrequencyIn("x_98.000MHz_10Msps"));
        Assert.Equal(0, IqPlayer.FrequencyIn("gqrx"));
    }

    [Theory]
    [InlineData("{", "damaged")]
    [InlineData("{\"global\":{\"core:datatype\":\"rf64_le\",\"core:sample_rate\":1}}", "not supported")]
    [InlineData("{\"global\":{\"core:datatype\":\"cu8\"}}", "sample rate")]
    [InlineData("{\"global\":{\"core:datatype\":\"cu8\",\"core:sample_rate\":\"x\"}}", "damaged")]
    [InlineData("{\"global\":{\"core:datatype\":\"cu8\",\"core:sample_rate\":8}}", "empty")]
    public void Bad_files_are_explained(string meta, string expected)
    {
        File.WriteAllText(In("a.sigmf-meta"), meta);
        File.WriteAllBytes(In("a.sigmf-data"), []);
        Assert.Contains(expected, Assert.Throws<RadioException>(() => new IqPlayer(In("a.sigmf-data"))).Message);
        File.WriteAllText(In("b.wav"), "RIFFxxxxWAVEfmt");
        Assert.Throws<RadioException>(() => new IqPlayer(In("b.wav")));
        Assert.Throws<RadioException>(() => new IqPlayer(In("b.txt")));
    }

    [Fact]
    public async Task Plays_in_real_time_and_can_be_paused_moved_and_repeated()
    {
        using (var recorder = new IqRecorder(In("a"), 48000, 0)) recorder.Write(Tone(48000));
        using var player = new IqPlayer(In("a.sigmf-data"));
        long samples = 0;
        bool stopped = false;
        player.Samples += (iq, _, _) => Interlocked.Add(ref samples, iq.Length / 2);
        var clock = new Stopwatch();
        // Measured here: the test itself may get its turn later.
        player.Stopped += _ => { clock.Stop(); stopped = true; };
        clock.Start();
        player.Start();
        await Wait.For(() => stopped, "end");
        Assert.Equal(48000, samples);
        // The last block does not wait for its own end.
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.9, 3);
        Assert.False(player.IsRunning);

        (player.Loop, stopped) = (true, false);
        player.Start();
        player.Position = TimeSpan.FromSeconds(0.9);
        await Wait.For(() => player.Position.TotalSeconds < 0.5, "beginning again");
        player.IsPaused = true;
        await Task.Delay(100);
        var (at, had) = (player.Position, Interlocked.Read(ref samples));
        await Task.Delay(200);
        Assert.Equal((at, had), (player.Position, Interlocked.Read(ref samples)));
        player.IsPaused = false;
        await Wait.For(() => Interlocked.Read(ref samples) > had, "going on");
        player.Stop();
        had = samples;
        await Task.Delay(100);
        Assert.Equal(had, samples);
        Assert.False(stopped);
        Assert.Throws<NotSupportedException>(() => player.CenterFrequency = 5);
    }

    [Fact]
    public async Task A_handler_may_stop_the_source_or_fail()
    {
        using (var recorder = new IqRecorder(In("a"), 48000, 0)) recorder.Write(Tone(48000));
        using var player = new IqPlayer(In("a.sigmf-data")) { Loop = true };
        IqHandler stop = (_, _, _) => player.Stop();
        player.Samples += stop;
        player.Start();
        await Wait.For(() => !player.IsRunning, "stop");
        player.Samples -= stop;

        Exception? error = null;
        player.Stopped += e => error = e;
        player.Samples += (_, _, _) => throw new InvalidDataException("mine");
        player.Start();
        await Wait.For(() => error is not null, "error");
        Assert.Equal("mine", error!.Message);
    }
}
