using System.Collections.Concurrent;
using System.Net;
using RadioLibrary.Dsp;
using RadioLibrary.Radio;

namespace RadioLibrary.Tests;

internal static class Wait
{
    public static async Task For(Func<bool> condition, string what, int seconds = 15)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, "waited for: " + what);
            await Task.Delay(10);
        }
    }
}

internal static class Background
{
    /// <summary>
    /// For the simulated radios that wait for bytes. In Task.Run they would take all threads of the pool on a computer with
    /// few cores, and everything else would stand still for seconds.
    /// </summary>
    public static void Run(Action action) => new Thread(() =>
    {
        // The test has ended and closed the connection.
        try { action(); }
        catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or ObjectDisposedException or InvalidOperationException) { }
    }) { IsBackground = true, Name = "Simulated radio" }.Start();
}

/// <summary>With a simulated IC-9700 on this computer. No real one is keyed here.</summary>
public class Ic9700Tests : IAsyncLifetime
{
    private readonly FakeIc9700 _fake = new();
    private readonly ConcurrentQueue<string> _log = new();
    private Ic9700? _radio;

    private Ic9700 Create(bool sound = false) => _radio = new(_fake.Address, sound) { Log = _log.Enqueue, StatusTimeout = 30_000 };
    private async Task<Ic9700> Connected(bool sound = false)
    {
        await Create(sound).ConnectAsync();
        return _radio!;
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        if (_radio is not null) await _radio.DisposeAsync();
        _fake.Dispose();
    }

    [Fact]
    public async Task Connects_and_leaves_the_radio_free()
    {
        var radio = await Connected();
        Assert.True(radio.IsConnected);
        Assert.True(_fake.IsInUse);
        Assert.Equal(145_900_000, await radio.GetFrequencyAsync());
        // It only looks, and changes nothing.
        Assert.Equal(["03"], _fake.Commands);

        await radio.DisconnectAsync();
        Assert.Equal(1, _fake.Logouts);
        Assert.False(_fake.IsInUse);
        await Assert.ThrowsAsync<RadioException>(() => radio.GetFrequencyAsync());
        await radio.ConnectAsync();
        Assert.Equal(2, _fake.Logins);
    }

    [Fact]
    public async Task Tells_why_it_cannot_connect()
    {
        var radio = Create();
        _fake.Password = "other";
        var error = await Assert.ThrowsAsync<RadioException>(() => radio.ConnectAsync());
        Assert.Contains("user name or password", error.Message);
        Assert.False(error.CanRetry);

        _fake.Password = "secret";
        _fake.BusyWith = "SHACK-PC";
        error = await Assert.ThrowsAsync<RadioException>(() => radio.ConnectAsync());
        Assert.Equal("The radio is in use by SHACK-PC (192.168.1.77)", error.Message);
        Assert.True(error.CanRetry);

        _fake.BusyWith = null;
        _fake.IsInUse = true;
        error = await Assert.ThrowsAsync<RadioException>(() => radio.ConnectAsync());
        Assert.StartsWith("The radio is busy", error.Message);

        error = await Assert.ThrowsAsync<RadioException>(() => new Ic9700(new("", "", "")).ConnectAsync());
        Assert.False(error.CanRetry);
    }

    [Fact]
    public async Task Tells_that_nothing_answers()
    {
        _fake.IgnoreAll = true;
        Assert.StartsWith("No answer from the radio", (await Assert.ThrowsAsync<RadioException>(() => Create().ConnectAsync())).Message);
    }

    [Fact]
    public async Task Connecting_can_be_canceled()
    {
        _fake.IgnoreAll = true;
        using var stop = new CancellationTokenSource(200);
        var began = DateTime.UtcNow;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create().ConnectAsync(stop.Token));
        Assert.True((DateTime.UtcNow - began).TotalSeconds < 3);
    }

    [Fact]
    public async Task Another_model_is_not_controlled()
    {
        _fake.CivAddress = _fake.Model = 0xA4;
        Assert.Contains("not an IC-9700", (await Assert.ThrowsAsync<RadioException>(() => Create().ConnectAsync())).Message);
    }

    [Fact]
    public async Task Another_address_and_other_ports_are_found()
    {
        _fake.CivAddress = 0x42;
        _fake.UsesOtherPorts = true;
        var radio = await Connected();
        Assert.Equal(0x42, radio.Address);
        Assert.Equal(145_900_000, await radio.GetFrequencyAsync());
    }

    [Fact]
    public async Task A_lost_reply_is_asked_for_again()
    {
        var radio = await Connected();
        _fake.LoseCivReplies = 1;
        Assert.Equal(145_900_000, await radio.GetFrequencyAsync());
        Assert.Single(_fake.Commands);
        Assert.True(_fake.SentAgain > 0);
    }

    [Fact]
    public async Task The_log_has_no_secrets()
    {
        _fake.UserName = "zq7user";
        _fake.Password = "zq7secret";
        var radio = await Connected();
        await radio.GetFrequencyAsync();
        await radio.DisposeAsync();

        Assert.Contains(_log, line => line.Contains("CI-V sent FE FE A2 E0 03 FD"));
        string log = string.Join("\n", _log).Replace(" ", "").Replace("-", "") + _fake.Address;
        foreach (string secret in new[] { "zq7secret", "zq7user" })
        {
            Assert.DoesNotContain(secret, log);
            Assert.DoesNotContain(Convert.ToHexString(IcomPacket.Encode(secret)[..7]), log);
        }
        Assert.DoesNotContain("9D8C7B6A", log);
        Assert.DoesNotContain("6A7B8C9D", log);
    }

    [Fact]
    public async Task Sound_comes_in_order_though_packets_get_lost()
    {
        _fake.AudioPackets = 60;
        _fake.LostAudio = [10, 20, 21, 40];
        var received = new ConcurrentQueue<int>();
        Create(true).Sound += samples => received.Enqueue((int)(samples[0] * 32768));
        await _radio!.ConnectAsync();
        await Wait.For(() => received.Count >= 60, "sound");
        Assert.Equal(Enumerable.Range(1, 60), received);
    }

    [Fact]
    public async Task Control_works_when_the_sound_is_refused()
    {
        _fake.RefuseAudio = true;
        var radio = await Connected(true);
        Assert.False(radio.HasSound);
        Assert.Equal(145_900_000, await radio.GetFrequencyAsync());
        Assert.Equal(2, _fake.Logins);
    }

    [Theory]
    [InlineData(DemodMode.Usb, 1, 0)]
    [InlineData(DemodMode.Digl, 0, 1)]
    [InlineData(DemodMode.Cw, 3, 0)]
    [InlineData(DemodMode.Nfm, 5, 0)]
    public async Task Sets_and_reads_frequency_and_mode(DemodMode mode, byte code, byte data)
    {
        var radio = await Connected();
        await radio.SetFrequencyAsync(145_987_650);
        await radio.SetModeAsync(mode);
        Assert.Equal((145_987_650, code, data), (_fake.Frequency[0], _fake.Mode[0], _fake.DataMode[0]));
        Assert.Equal(145_987_650, await radio.GetFrequencyAsync());
        Assert.Equal(mode, await radio.GetModeAsync());
    }

    [Fact]
    public async Task What_the_radio_does_not_have_is_refused()
    {
        var radio = await Connected();
        await Assert.ThrowsAsync<RadioRefusedException>(() => radio.SetModeAsync(DemodMode.Wfm));
        await Assert.ThrowsAsync<RadioRefusedException>(() => radio.SetModeAsync(DemodMode.Sam));
        await Assert.ThrowsAsync<RadioRefusedException>(() => radio.SetFrequencyAsync(24e9));
        await Assert.ThrowsAsync<RadioRefusedException>(() => radio.SendAsync([0x55]));
        await Assert.ThrowsAsync<ArgumentException>(() => radio.SendAsync([0x1C, 0x00, 0x01]));
        await Assert.ThrowsAsync<ArgumentException>(() => radio.SendAsync([0x14, 0xFD]));
        Assert.Equal([0x04, 0x05, 0x01], await radio.SendAsync([0x04]));
        Assert.True(radio.IsConnected);
        Assert.False(_fake.IsTransmitting);
    }

    [Fact]
    public async Task Satellite_uses_both_bands()
    {
        // They are the wrong way round and must be swapped.
        var radio = await Connected();
        await radio.SetOperationAsync(Ic9700Operation.Satellite);
        await radio.SetFrequencyAsync(435_612_340);
        await radio.SetTransmitFrequencyAsync(145_987_650);
        await radio.SetModeAsync(DemodMode.Digu);
        await radio.SetTransmitModeAsync(DemodMode.Lsb);
        await radio.SetToneAsync(74.4);

        Assert.True(_fake.IsSatellite);
        Assert.Equal([435_612_340, 145_987_650], _fake.Frequency);
        Assert.Equal([1, 0], _fake.Mode);
        Assert.Equal([1, 0], _fake.DataMode);
        Assert.Equal("000744", _fake.Tone);
        Assert.True(_fake.IsToneOn);
        Assert.Equal(145_987_650, await radio.GetTransmitFrequencyAsync());
        Assert.Equal(435_612_340, await radio.GetFrequencyAsync());
        Assert.Equal(DemodMode.Digu, await radio.GetModeAsync());

        await radio.SetToneAsync(null);
        Assert.False(_fake.IsToneOn);
        await radio.SetOperationAsync(Ic9700Operation.Simplex);
        Assert.False(_fake.IsSatellite);
    }

    [Fact]
    public async Task Split_uses_one_band_also_without_automatic_repeater_offset()
    {
        _fake.HasAutoRepeater = false;
        var radio = await Connected();
        await radio.SetOperationAsync(Ic9700Operation.Split);
        await radio.SetFrequencyAsync(145_800_000);
        await radio.SetTransmitFrequencyAsync(145_200_000);
        await radio.SetTransmitModeAsync(DemodMode.Usb);
        Assert.True(_fake.IsSplit);
        Assert.False(_fake.IsSatellite);
        Assert.Equal([145_800_000, 145_200_000], _fake.Frequency);
        Assert.Equal([5, 1], _fake.Mode);
        Assert.Equal(DemodMode.Nfm, await radio.GetModeAsync());
        Assert.Equal(145_200_000, await radio.GetTransmitFrequencyAsync());
    }

    [Fact]
    public async Task Leaving_stops_transmitting()
    {
        var radio = await Connected();
        await radio.SetPttAsync(true);
        Assert.True(await radio.GetPttAsync());
        await radio.DisposeAsync();
        Assert.False(_fake.IsTransmitting);
        Assert.Equal(1, _fake.Logouts);
    }

    [Fact]
    public async Task A_lost_connection_is_restored_and_does_not_transmit()
    {
        var radio = Create();
        await using var monitor = new RadioMonitor(radio, TimeSpan.FromMilliseconds(20)) { RetryDelay = TimeSpan.FromMilliseconds(100) };
        monitor.Start();
        monitor.SetPtt(true);
        // Forgotten, as there was no connection yet, or done.
        await Wait.For(() => monitor.State is not null, "connection");
        monitor.SetPtt(true);
        await Wait.For(() => _fake.IsTransmitting, "transmitting");
        int keyed = _fake.TimesKeyed;

        _fake.CloseConnection();
        await Wait.For(() => _fake.Logins == 2 && monitor.State is { IsTransmitting: false }, "connection again");
        await Task.Delay(200);
        Assert.False(_fake.IsTransmitting);
        Assert.Equal(keyed, _fake.TimesKeyed);
        Assert.Null(monitor.Problem);
    }

    [Fact]
    public async Task A_wrong_password_is_not_tried_again()
    {
        var radio = Create();
        _fake.Password = "other";
        await using var monitor = new RadioMonitor(radio) { RetryDelay = TimeSpan.FromMilliseconds(50) };
        monitor.Start();
        await Wait.For(() => monitor.Problem is not null, "problem");
        await Task.Delay(500);
        Assert.Contains("password", monitor.Problem);
        Assert.Equal(1, _fake.Logins);
    }

    [Fact]
    public async Task The_monitor_follows_the_knob_and_takes_the_last_of_many()
    {
        var radio = Create();
        var seen = new ConcurrentQueue<RadioState>();
        await using var monitor = new RadioMonitor(radio, TimeSpan.FromMilliseconds(20));
        monitor.Changed += seen.Enqueue;
        monitor.Start();
        await Wait.For(() => !seen.IsEmpty, "first state");
        _fake.Tune(0, 145_901_000);
        await Wait.For(() => monitor.State?.Frequency == 145_901_000, "knob");

        for (int i = 0; i <= 500; i++) monitor.Tune(145_000_000 + i * 100);
        monitor.SetMode(DemodMode.Usb);
        await Wait.For(() => monitor.State is { Frequency: 145_050_000, Mode: DemodMode.Usb }, "tuning");
        Assert.True(_fake.Commands.Count(c => c.StartsWith("05")) < 20);

        monitor.SetMode(DemodMode.Wfm);
        await Wait.For(() => monitor.Problem is not null, "refusal");
        monitor.Tune(145_100_000);
        await Wait.For(() => monitor.State?.Frequency == 145_100_000 && monitor.Problem is null, "going on");
        Assert.Equal(1, _fake.Logins);
    }

    [Fact]
    public async Task The_session_is_renewed_and_a_silent_radio_is_lost()
    {
        RadioException? reason = null;
        var control = new IcomControlStream(new(IPAddress.Loopback, _fake.ControlPort), 1234, new IcomLog(null)) { LostAfter = 1500, RenewPeriod = 300 };
        control.Lost += r => reason = r;
        await control.LoginAsync(_fake.UserName, _fake.Password, 1, 0, default);
        await Task.Delay(1800);
        Assert.Null(reason);
        _fake.IgnoreAll = true;
        await Wait.For(() => reason is not null, "loss");
        Assert.Contains("lost", reason!.Message);
        await control.DisposeAsync();
    }

    [Fact]
    public async Task A_radio_that_only_ignores_commands_is_lost()
    {
        RadioException? reason = null;
        var stream = new IcomCivStream(new(IPAddress.Loopback, _fake.CivPort), 1234, new IcomLog(null)) { ReopenAfter = 300, LostAfter = 1000 };
        stream.Lost += r => reason = r;
        await stream.OpenAsync(default);
        Assert.Equal((byte)0xA2, await stream.Civ.FindRadioAsync(6, default));
        _fake.IgnoreCiv = true;
        for (int i = 0; i < 40 && reason is null; i++)
            await Assert.ThrowsAsync<TimeoutException>(() => stream.Civ.ExchangeAsync(CivFrame.Build(0x03), 100, default));
        Assert.Contains("does not reply", reason!.Message);
        await stream.DisposeAsync();
    }
}
