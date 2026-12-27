using System.Buffers.Binary;
using RadioLibrary.Audio;

namespace RadioLibrary.Tests;

public sealed class SoundFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("RadioLibrary").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private string File_(string name = "sound.wav") => Path.Combine(_folder, name);

    private static float[] Noise(int count, int seed = 1)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => random.NextSingle() * 1.8f - 0.9f)];
    }

    private static float[] Play(string path, out int rate, out int channels)
    {
        using var player = new SoundPlayer(path) { Speed = 0 };
        var all = new List<float>();
        using var done = new ManualResetEventSlim();
        Exception? error = null;
        player.Samples += (samples, _, _) => all.AddRange(samples);
        player.Stopped += e => { error = e; done.Set(); };
        player.Start();
        Assert.True(done.Wait(60000));
        Assert.Null(error);
        (rate, channels) = (player.SampleRate, player.Channels);
        return [.. all];
    }

    private static void Same(float[] expected, float[] actual, float off)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++) Assert.True(Math.Abs(expected[i] - actual[i]) <= off, $"{i}: {expected[i]} but {actual[i]}");
    }

    [Theory]
    [InlineData(1, SoundFormat.Pcm16)]
    [InlineData(2, SoundFormat.Pcm16)]
    [InlineData(1, SoundFormat.Float32)]
    [InlineData(2, SoundFormat.Float32)]
    public void Plays_what_was_recorded(int channels, SoundFormat format)
    {
        var sound = Noise(10007 * channels);
        using (var recorder = new SoundRecorder(File_(), 44100, channels, format))
        {
            for (int at = 0; at < sound.Length; at += 777 * channels) recorder.Write(sound.AsSpan(at, Math.Min(777 * channels, sound.Length - at)), channels);
            Assert.Equal(10007 / 44100.0, recorder.Duration.TotalSeconds, 6);
            Assert.Equal(0, recorder.Clipped);
            recorder.Dispose();
            Assert.Equal(new FileInfo(File_()).Length, recorder.FileSize);
            Assert.Throws<ObjectDisposedException>(() => recorder.Write(sound, channels));
        }
        Same(sound, Play(File_(), out int rate, out int played), format == SoundFormat.Pcm16 ? 1 / 65536f : 0);
        Assert.Equal((44100, channels), (rate, played));
    }

    [Fact]
    public void Silence_is_left_out_but_for_a_tail()
    {
        using (var recorder = new SoundRecorder(File_(), 1000) { Tail = TimeSpan.FromMilliseconds(250) })
        {
            void Write(float v, int blocks, bool open)
            {
                var block = new float[100];
                Array.Fill(block, v);
                for (int i = 0; i < blocks; i++) recorder.Write(block, 1, open);
            }
            Write(0.1f, 5, false);
            Assert.Equal((TimeSpan.Zero, true), (recorder.Duration, recorder.IsWaiting));
            Write(0.2f, 3, true);
            Assert.False(recorder.IsWaiting);
            Write(0.3f, 10, false);
            Assert.True(recorder.IsWaiting);
            Write(0.4f, 1, true);
            // Open again before the tail is over: nothing is missing.
            Write(0.5f, 1, false);
            Write(0.6f, 1, true);
        }
        float[] expected = [.. Enumerable.Repeat(0.2f, 300), .. Enumerable.Repeat(0.3f, 250), .. Enumerable.Repeat(0.4f, 100), .. Enumerable.Repeat(0.5f, 100), .. Enumerable.Repeat(0.6f, 100)];
        Same(expected, Play(File_(), out _, out _), 1 / 65536f);
    }

    [Fact]
    public void Stereo_may_come_and_go()
    {
        using (var one = new SoundRecorder(File_("1.wav"), 8000))
        using (var two = new SoundRecorder(File_("2.wav"), 8000, 2))
            foreach (var recorder in new[] { one, two })
            {
                recorder.Write([0.5f, 0.25f]);
                recorder.Write([0.5f, 0.25f], 2);
                recorder.Write([0.5f, 0.25f, 0.9f], 3);
            }
        Same([0.5f, 0.25f, 0.375f, 0.375f], Play(File_("1.wav"), out _, out _), 0);
        Same([0.5f, 0.5f, 0.25f, 0.25f, 0.5f, 0.25f, 0.5f, 0.25f], Play(File_("2.wav"), out _, out _), 0);
    }

    [Fact]
    public void Tells_what_was_too_loud()
    {
        using (var recorder = new SoundRecorder(File_(), 8000))
        {
            recorder.Write([1, -1, 1.5f, -1.5f, float.NaN]);
            Assert.Equal(2, recorder.Clipped);
        }
        Same([1, -1, 1, -1, 0], Play(File_(), out _, out _), 1 / 32000f);
    }

    [Fact]
    public void One_that_broke_off_can_be_played()
    {
        var recorder = new SoundRecorder(File_(), 8000);
        recorder.Write(Noise(20000));
        // As the disk has it when the computer breaks off: other programs go by the length that it tells.
        File.Copy(File_(), File_("broken.wav"));
        Assert.Equal(40000u, BinaryPrimitives.ReadUInt32LittleEndian(File.ReadAllBytes(File_("broken.wav")).AsSpan(76)));
        Assert.Equal(20000, Play(File_("broken.wav"), out _, out _).Length);
        recorder.Dispose();
        // Even without any length
        byte[] bytes = File.ReadAllBytes(File_());
        bytes.AsSpan(76, 4).Clear();
        File.WriteAllBytes(File_("none.wav"), bytes);
        Assert.Equal(20000, Play(File_("none.wav"), out _, out _).Length);
    }

    [Fact]
    public void Large_files_have_the_large_header()
    {
        var sound = Noise(5000);
        using (var recorder = new SoundRecorder(File_(), 8000, 1, SoundFormat.Pcm16, 5000)) recorder.Write(sound);
        Assert.Equal("RF64"u8.ToArray(), File.ReadAllBytes(File_())[..4]);
        Same(sound, Play(File_(), out _, out _), 1 / 65536f);
    }

    [Theory]
    [InlineData(1, 8, 2 / 128f)]
    [InlineData(1, 24, 1e-6f)]
    [InlineData(1, 32, 1e-6f)]
    [InlineData(3, 64, 0)]
    public void Plays_what_other_programs_write(int tag, int bits, float off)
    {
        float[] sound = [0, 0.5f, -0.5f, 0.99f, -1, 0.1f];
        using (var writer = new BinaryWriter(File.Create(File_())))
        {
            writer.Write("RIFF"u8); writer.Write(0); writer.Write("WAVE"u8);
            // A chunk with an odd length, and the extended form of the format
            writer.Write("LIST"u8); writer.Write(3); writer.Write(new byte[4]);
            writer.Write("fmt "u8); writer.Write(40); writer.Write((ushort)0xFFFE); writer.Write((short)2); writer.Write(48000);
            writer.Write(48000 * bits / 4); writer.Write((short)(bits / 4)); writer.Write((short)bits); writer.Write((short)22); writer.Write((short)bits); writer.Write(3);
            writer.Write((short)tag); writer.Write(new byte[14]);
            writer.Write("data"u8); writer.Write(sound.Length * bits / 8);
            foreach (float v in sound)
                if (bits == 64) writer.Write((double)v);
                else if (bits == 8) writer.Write((byte)(v * 127 + 128));
                else writer.Write(BitConverter.GetBytes((int)Math.Clamp(v * 2147483648.0, int.MinValue, int.MaxValue)).AsSpan(4 - bits / 8));
            writer.Write("LIST"u8);
        }
        Same(sound, Play(File_(), out int rate, out int channels), off);
        Assert.Equal((48000, 2), (rate, channels));
    }

    [Fact]
    public void Refuses_what_it_cannot_play()
    {
        File.WriteAllText(File_("text.wav"), "This is no sound, but a text of some length.");
        Assert.Throws<InvalidDataException>(() => new SoundPlayer(File_("text.wav")));
        new SoundRecorder(File_("empty.wav"), 8000).Dispose();
        Assert.Throws<InvalidDataException>(() => new SoundPlayer(File_("empty.wav")));
        byte[] bytes = File.ReadAllBytes(File_("empty.wav"));
        // MP3 in WAV
        bytes[56] = 0x55;
        File.WriteAllBytes(File_("mp3.wav"), bytes);
        Assert.Throws<InvalidDataException>(() => new SoundPlayer(File_("mp3.wav")));
        Assert.Throws<InvalidDataException>(() => { File.WriteAllBytes(File_("short.wav"), bytes[..20]); return new SoundPlayer(File_("short.wav")); });
        // It does not hold on to the file, and an existing one is not replaced.
        File.Delete(File_("mp3.wav"));
        Assert.Throws<IOException>(() => new SoundRecorder(File_("text.wav"), 8000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SoundRecorder(File_("new.wav"), 8000, 3));
        Assert.False(File.Exists(File_("new.wav")));
    }

    [Fact]
    public void Plays_in_real_time_and_can_be_moved_and_repeated()
    {
        using (var recorder = new SoundRecorder(File_(), 8000)) for (int s = 0; s < 4; s++) recorder.Write([.. Enumerable.Repeat(s / 10f, 8000)]);
        using var player = new SoundPlayer(File_());
        long count = 0;
        float last = -1;
        player.Samples += (samples, _, _) => { Interlocked.Add(ref count, samples.Length); Volatile.Write(ref last, samples[^1]); };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        player.Start();
        Thread.Sleep(600);
        // It may come late on a busy computer, but never early.
        Assert.InRange(Interlocked.Read(ref count), 1, clock.Elapsed.TotalSeconds * 8000 + 600);
        // Before it comes near the end, or a busy computer may let it stop there.
        player.Loop = true;
        player.IsPaused = true;
        player.Position = TimeSpan.FromSeconds(3.5);
        player.IsPaused = false;
        Assert.True(SpinWait.SpinUntil(() => Math.Abs(Volatile.Read(ref last) - 0.3f) < 0.01, 60000));
        player.Speed = 100;
        Assert.True(SpinWait.SpinUntil(() => Interlocked.Read(ref count) > 200000, 60000));
        player.Stop();
        Assert.False(player.IsRunning);
        long after = Interlocked.Read(ref count);
        Thread.Sleep(100);
        Assert.Equal(after, Interlocked.Read(ref count));
    }

    [Fact]
    public void A_handler_may_dispose_and_its_error_is_told()
    {
        using (var recorder = new SoundRecorder(File_(), 8000)) recorder.Write(Noise(8000));
        var player = new SoundPlayer(File_()) { Speed = 0 };
        using var called = new ManualResetEventSlim();
        player.Samples += (_, _, _) => { player.Dispose(); called.Set(); };
        player.Start();
        Assert.True(called.Wait(60000));
        Assert.True(SpinWait.SpinUntil(() => !player.IsRunning, 60000));
        Assert.Throws<ObjectDisposedException>(player.Start);

        using var other = new SoundPlayer(File_()) { Speed = 0 };
        Exception? error = null;
        other.Samples += (_, _, _) => throw new InvalidOperationException("Mine");
        other.Stopped += e => { error = e; called.Set(); };
        called.Reset();
        other.Start();
        Assert.True(called.Wait(60000));
        Assert.Equal("Mine", error?.Message);
    }
}

public class SoundInputTests
{
    private sealed class FakeInputs : ISoundInputs
    {
        public readonly object Lock = new();
        public string? Default = "line";
        public HashSet<string> Plugged = ["line", "radio"];
        public int Open;
        public Captured? Taken;
        public Action<Exception?>? Fail;

        public IReadOnlyList<SoundDevice> List() => [];
        public string? DefaultId() { lock (Lock) return Default; }
        public bool Exists(string id) { lock (Lock) return Plugged.Contains(id); }

        public IDisposable Listen(string id, int rate, Captured taken, Action<Exception?> failed)
        {
            lock (Lock) { (Taken, Fail) = (taken, failed); Open++; }
            return new Handle(this);
        }

        private sealed class Handle(FakeInputs owner) : IDisposable
        {
            public void Dispose() { lock (owner.Lock) owner.Open--; }
        }
    }

    private static (SoundInput, FakeInputs) New()
    {
        var devices = new FakeInputs();
        return (new(devices, 48000, TimeSpan.FromMilliseconds(20)), devices);
    }

    private static void Until(Func<bool> done, string what) => Assert.True(SpinWait.SpinUntil(done, 60000) || done(), "Never: " + what);

    [Theory]
    [InlineData(SoundChannel.Mix, new[] { 0.3f, -0.1f })]
    [InlineData(SoundChannel.Left, new[] { 0.4f, 0f })]
    [InlineData(SoundChannel.Right, new[] { 0.2f, -0.2f })]
    [InlineData(SoundChannel.Both, new[] { 0.4f, 0.2f, 0f, -0.2f })]
    public void Gives_the_channels_that_are_wanted(SoundChannel channel, float[] expected)
    {
        var (input, devices) = New();
        using (input)
        {
            input.Channel = channel;
            float[] got = [];
            (int Rate, int Channels) form = default;
            input.Samples += (samples, rate, channels) => (got, form) = (samples.ToArray(), (rate, channels));
            input.Start();
            Until(() => input.State == SoundState.Listening, "listening");
            devices.Taken!([0.4f, 0.2f, 0, -0.2f], 2);
            Assert.Equal(expected, got, (a, b) => Math.Abs(a - b) < 1e-6);
            Assert.Equal((48000, channel == SoundChannel.Both ? 2 : 1), form);
            Assert.Equal(20 * Math.Log10(channel == SoundChannel.Right ? 0.2 : 0.4), input.Level, 0.01);

            devices.Taken!([0.5f, 0.25f], 1);
            Assert.Equal(channel == SoundChannel.Both ? [0.5f, 0.5f, 0.25f, 0.25f] : [0.5f, 0.25f], got);
        }
    }

    [Fact]
    public void Goes_on_when_the_device_is_back()
    {
        var (input, devices) = New();
        using (input)
        {
            input.DeviceId = "radio";
            input.Start();
            Until(() => input.ListeningTo == "radio", "listening");
            lock (devices.Lock) devices.Plugged.Remove("radio");
            devices.Fail!(new IOException("Gone"));
            Until(() => input.State == SoundState.Waiting, "waiting");
            Assert.NotNull(input.Error);
            // Never to a microphone that nobody asked for.
            Thread.Sleep(100);
            Assert.Null(input.ListeningTo);
            lock (devices.Lock) devices.Plugged.Add("radio");
            Until(() => input.State == SoundState.Listening, "listening again");
        }
        Assert.Equal(0, devices.Open);
    }

    [Fact]
    public void Tells_when_the_device_is_stuck()
    {
        var devices = new FakeInputs();
        using var input = new SoundInput(devices, 48000, TimeSpan.FromMilliseconds(20)) { Patience = TimeSpan.FromSeconds(1) };
        input.Start();
        Until(() => input.State == SoundState.Listening, "listening");
        Until(() => input.Error is not null, "stuck");
        devices.Taken!([0f], 1);
        Assert.Null(input.Error);
    }

    [Fact]
    public void Nothing_comes_after_stop_and_a_handler_may_fail_or_dispose()
    {
        var (input, devices) = New();
        int count = 0;
        input.Samples += (_, _, _) => { if (++count == 2) throw new InvalidOperationException("Mine"); if (count == 4) input.Dispose(); };
        input.Start();
        Until(() => input.State == SoundState.Listening, "listening");
        var taken = devices.Taken!;
        taken([0.1f], 1);
        taken([0.1f], 1);
        taken([0.1f], 1);
        Assert.Equal((3, SoundState.Listening), (count, input.State));
        input.Stop();
        taken([0.1f], 1);
        Assert.Equal(3, count);
        input.Start();
        Until(() => { lock (devices.Lock) return devices.Open == 1 && input.State == SoundState.Listening; }, "listening again");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        devices.Taken!([0.1f], 1);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), "It waited for itself.");
        Until(() => { lock (devices.Lock) return devices.Open == 0; }, "closed");
    }

    [Fact]
    public void Refuses_what_makes_no_sense()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SoundInput(1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SoundInput(1_000_000));
    }
}
