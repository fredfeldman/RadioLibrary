using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace RadioLibrary.Audio;

/// <summary>A sound device that is plugged in.</summary>
/// <param name="Id">What <see cref="SoundOutput.DeviceId"/> takes. It stays the same after a restart.</param>
/// <param name="Name">As Windows shows it.</param>
/// <param name="IsDefault">Whether Windows plays on it at the moment.</param>
public sealed record SoundDevice(string Id, string Name, bool IsDefault)
{
    public override string ToString() => Name;
}

/// <summary>What <see cref="SoundOutput"/> needs of Windows. The tests have another.</summary>
internal interface ISoundDevices
{
    IReadOnlyList<SoundDevice> List();
    /// <summary>Null if there is no device at all.</summary>
    string? DefaultId();
    bool Exists(string id);
    /// <param name="failed">Called when the device stops by itself, on any thread.</param>
    IDisposable Play(string id, int rate, SoundBuffer buffer, Action<Exception?> failed);
}

internal sealed class WindowsDevices : ISoundDevices
{
    public IReadOnlyList<SoundDevice> List()
    {
        using var enumerator = new MMDeviceEnumerator();
        string? standard = DefaultId();
        var list = new List<SoundDevice>();
        foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            using (device) list.Add(new(device.ID, device.FriendlyName, device.ID == standard));
        return list;
    }

    public string? DefaultId()
    {
        using var enumerator = new MMDeviceEnumerator();
        if (!enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) return null;
        using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return device.ID;
    }

    public bool Exists(string id)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(id);
            return device.State == DeviceState.Active;
        }
        // An unknown device
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException) { return false; }
    }

    public IDisposable Play(string id, int rate, SoundBuffer buffer, Action<Exception?> failed)
    {
        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.GetDevice(id);
        WasapiOut? player = null;
        try
        {
            player = new WasapiOut(device, AudioClientShareMode.Shared, true, 40);
            player.PlaybackStopped += (_, e) => failed(e.Exception);
            player.Init(new Source(rate, buffer));
            player.Play();
            return new Playing(player, device);
        }
        catch
        {
            player?.Dispose();
            device.Dispose();
            throw;
        }
    }

    private sealed class Playing(WasapiOut player, MMDevice device) : IDisposable
    {
        public void Dispose()
        {
            try { player.Dispose(); }
            // It is gone already.
            catch (System.Runtime.InteropServices.COMException) { }
            device.Dispose();
        }
    }

    private sealed class Source(int rate, SoundBuffer buffer) : IWaveProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);

        public int Read(byte[] bytes, int offset, int count)
        {
            buffer.Read(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(bytes.AsSpan(offset, count)));
            return count;
        }
    }
}
