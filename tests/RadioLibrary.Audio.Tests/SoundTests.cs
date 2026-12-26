using RadioLibrary.Audio;

namespace RadioLibrary.Tests;

public class SoundBufferTests
{
    private const int Latency = 4800;

    private static float[] Ramp(int from, int count) => [.. Enumerable.Range(from, count).Select(i => i / 1e6f)];

    private static SoundBuffer Playing(out float[] output)
    {
        var buffer = new SoundBuffer(Latency);
        buffer.Write(Ramp(0, Latency), 1);
        buffer.Read(output = new float[1000]);
        return buffer;
    }

    [Fact]
    public void Waits_for_the_latency_and_then_plays_every_sample()
    {
        var buffer = new SoundBuffer(Latency);
        var output = new float[2000];
        buffer.Write(Ramp(0, Latency - 1), 1);
        buffer.Read(output);
        Assert.All(output, v => Assert.Equal(0, v));
        buffer.Write(Ramp(Latency - 1, 1), 1);
        buffer.Read(output);
        // After the fade in
        for (int i = 300; i < 1000; i++) Assert.Equal((i / 1e6f, i / 1e6f), (output[2 * i], output[2 * i + 1]));
    }

    [Fact]
    public void Two_channels_stay_apart_and_more_are_left_out()
    {
        var buffer = new SoundBuffer(100);
        buffer.Write([.. Enumerable.Range(0, 390).SelectMany(_ => new[] { 0.25f, -0.5f, 0.9f })], 3);
        var output = new float[600];
        buffer.Read(output);
        Assert.Equal(0.25f, output[^2], 1e-6f);
        Assert.Equal(-0.5f, output[^1], 1e-6f);
    }

    [Fact]
    public void Runs_dry_without_a_click_and_starts_again()
    {
        var buffer = new SoundBuffer(480);
        float[] loud = new float[960];
        Array.Fill(loud, 0.8f);
        var all = new List<float>();
        for (int round = 0; round < 3; round++)
        {
            buffer.Write(loud, 1);
            var output = new float[4000];
            buffer.Read(output);
            all.AddRange(output);
        }
        Assert.Equal(3, buffer.Gaps);
        Assert.True(all.Max() > 0.79f);
        for (int i = 2; i < all.Count; i++) Assert.True(Math.Abs(all[i] - all[i - 2]) < 0.01f, $"Jump at {i}");
    }

    [Fact]
    public void Too_much_is_thrown_away_and_not_played_late()
    {
        var buffer = Playing(out _);
        for (int i = 0; i < 50; i++) buffer.Write(Ramp(0, 1600), 1);
        Assert.InRange(buffer.Waiting, 1, Latency * 4);
        Assert.True(buffer.Skips > 0);
        buffer.Write(new float[Latency * 20], 1);
        Assert.InRange(buffer.Waiting, 1, Latency * 4);
    }

    /// <summary>A radio whose clock is 0.2 % beside that of the sound card, for two minutes.</summary>
    [Theory]
    [InlineData(1.002)]
    [InlineData(0.998)]
    [InlineData(1)]
    public void Clocks_that_differ_never_break_the_sound(double speed)
    {
        var buffer = new SoundBuffer(Latency);
        var output = new float[960];
        double due = 0;
        double phase = 0;
        float last = 0, step = 0;
        for (int block = 0; block < 12000; block++)
        {
            due += 480 * speed;
            // In blocks of 33 ms, as the demo has them
            if (due >= 1584)
            {
                due -= 1584;
                var samples = new float[1584];
                for (int i = 0; i < samples.Length; i++) samples[i] = 0.5f * (float)Math.Sin(phase += 2 * Math.PI * 1000 / 48000);
                buffer.Write(samples, 1);
            }
            buffer.Read(output);
            for (int i = 0; i < output.Length; i += 2)
            {
                step = Math.Max(step, Math.Abs(output[i] - last));
                last = output[i];
            }
        }
        Assert.Equal((0, 0), (buffer.Gaps, buffer.Skips));
        // A sine of 1 kHz moves at most 0.0654 a sample.
        Assert.InRange(step, 0.06, 0.067);
    }

    [Fact]
    public void Volume_changes_without_a_click_and_mutes_whole()
    {
        var buffer = new SoundBuffer(100);
        float[] loud = new float[396];
        Array.Fill(loud, 1);
        buffer.Write(loud, 1);
        var output = new float[600];
        buffer.Read(output);
        buffer.Volume = 0;
        buffer.Write(loud[..200], 1);
        float before = output[^1];
        buffer.Read(output = new float[500]);
        Assert.InRange(before - output[0], 0, 0.01);
        Assert.Equal(0, output[^1]);
    }

    [Fact]
    public void Broken_samples_are_silent()
    {
        var buffer = new SoundBuffer(100);
        float[] bad = new float[390];
        Array.Fill(bad, float.NaN);
        buffer.Write(bad, 1);
        var output = new float[600];
        buffer.Read(output);
        Assert.All(output, v => Assert.Equal(0, v));
    }
}

public class SoundOutputTests
{
    private sealed class FakeDevices : ISoundDevices
    {
        public readonly object Lock = new();
        public string? Default = "speaker";
        public HashSet<string> Plugged = ["speaker", "headphones"];
        public List<(string Id, int Rate)> Opened = [];
        public int Open;
        public bool Busy;
        public Action<Exception?>? Fail;
        public SoundBuffer? Buffer;

        public IReadOnlyList<SoundDevice> List() => [];
        public string? DefaultId() { lock (Lock) return Default; }
        public bool Exists(string id) { lock (Lock) return Plugged.Contains(id); }

        public IDisposable Play(string id, int rate, SoundBuffer buffer, Action<Exception?> failed)
        {
            lock (Lock)
            {
                if (Busy) throw new InvalidOperationException("Another program has it.");
                Opened.Add((id, rate));
                (Fail, Buffer) = (failed, buffer);
                Open++;
            }
            return new Handle(this);
        }

        private sealed class Handle(FakeDevices owner) : IDisposable
        {
            public void Dispose() { lock (owner.Lock) owner.Open--; }
        }

        public void Unplug(string id)
        {
            Action<Exception?>? fail;
            lock (Lock) { Plugged.Remove(id); if (Default == id) Default = null; fail = Fail; }
            fail?.Invoke(new IOException("Gone"));
        }
    }

    private static (SoundOutput, FakeDevices) New()
    {
        var devices = new FakeDevices();
        return (new(devices, 100, TimeSpan.FromMilliseconds(20)), devices);
    }

    /// <summary>Waits long, and looks once more at the end: a busy computer may give the other thread no turn for many seconds.</summary>
    private static void Until(Func<bool> done, string what) => Assert.True(SpinWait.SpinUntil(done, 60000) || done(), "Never: " + what);

    [Fact]
    public void Goes_on_when_the_device_is_back()
    {
        var (output, devices) = New();
        using (output)
        {
            output.DeviceId = "headphones";
            output.Start();
            Until(() => output.PlayingOn == "headphones", "playing");
            devices.Unplug("headphones");
            Until(() => output.State == SoundState.Waiting, "waiting");
            Assert.NotNull(output.Error);
            Assert.Equal(0, devices.Open);
            // Never on a loudspeaker that nobody asked for.
            Thread.Sleep(100);
            Assert.Single(devices.Opened);
            output.Write(new float[4800], 48000);
            Assert.Equal(0, output.Buffered);
            lock (devices.Lock) devices.Plugged.Add("headphones");
            Until(() => output.State == SoundState.Playing, "playing again");
            Assert.Null(output.Error);
        }
        Assert.Equal(0, devices.Open);
    }

    [Fact]
    public void Follows_the_default_of_Windows()
    {
        var (output, devices) = New();
        using (output)
        {
            output.Start();
            Until(() => output.PlayingOn == "speaker", "speaker");
            lock (devices.Lock) devices.Default = "headphones";
            Until(() => output.PlayingOn == "headphones", "headphones");
            Assert.Equal(1, devices.Open);
            output.DeviceId = "speaker";
            Until(() => output.PlayingOn == "speaker", "the chosen one");
        }
    }

    [Fact]
    public void Another_rate_opens_the_device_again()
    {
        var (output, devices) = New();
        using (output)
        {
            output.Volume = 0.3;
            output.Start();
            Until(() => output.State == SoundState.Playing, "playing");
            output.Write(new float[960], 44100, 2);
            Until(() => { lock (devices.Lock) return devices.Opened.Count == 2 && devices.Open == 1; }, "opened again");
            Assert.Equal(("speaker", 44100), devices.Opened[1]);
            Assert.Equal(0.3f, devices.Buffer!.Volume);
            output.IsMuted = true;
            Assert.Equal(0, devices.Buffer.Volume);
            Assert.Equal(0.3, output.Volume);
        }
    }

    [Fact]
    public void Tries_again_when_the_device_cannot_be_opened()
    {
        var (output, devices) = New();
        using (output)
        {
            devices.Busy = true;
            output.Start();
            Until(() => output.Error == "Another program has it.", "the reason");
            lock (devices.Lock) devices.Busy = false;
            Until(() => output.State == SoundState.Playing, "playing");
        }
    }

    [Fact]
    public void Stop_lets_go_and_Start_goes_on()
    {
        var (output, devices) = New();
        using (output)
        {
            output.Write(new float[100], 48000);
            Assert.Equal(SoundState.Stopped, output.State);
            for (int i = 0; i < 3; i++)
            {
                output.Start();
                Until(() => output.State == SoundState.Playing, "playing");
                output.Stop();
                Until(() => output.State == SoundState.Stopped, "stopped");
                Assert.Equal(0, devices.Open);
            }
        }
        output.Dispose();
        Assert.Throws<ObjectDisposedException>(output.Start);
    }

    [Fact]
    public void Refuses_what_makes_no_sense()
    {
        var (output, _) = New();
        using (output)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => output.Volume = double.NaN);
            Assert.Throws<ArgumentOutOfRangeException>(() => output.Volume = 1.1);
            Assert.Throws<ArgumentOutOfRangeException>(() => output.Write([], 48000, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => output.Write([], 0));
        }
    }
}
