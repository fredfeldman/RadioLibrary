# RadioLibrary

[![CI](https://github.com/fredfeldman/RadioLibrary/actions/workflows/ci.yml/badge.svg)](https://github.com/fredfeldman/RadioLibrary/actions/workflows/ci.yml)
[![License: GPL v3 or later](https://img.shields.io/badge/license-GPL--3.0--or--later-blue)](LICENSE)

Components for radio apps, for .NET 10 and .NET 8: spectrum and waterfall displays, a tuning dial and a signal meter for WPF,
demodulators, decoders for text and packets, sound output, an analyzer that tells what a signal is, satellite passes, and connections
to real radios and recordings.
Each part works without the others.

![A satellite band as a spectrum and a 3D waterfall](docs/images/satellite-band-3d.png)

| | |
|---|---|
| ![HF voice, spectrum and waterfall](docs/images/hf-voice.png) | ![Broadcast FM in stereo with RDS](docs/images/broadcast.png) |
| ![A receiver with dial, mode buttons and signal meter](docs/images/receiver.png) | ![A QPSK signal with its eye diagram and constellation](docs/images/data.png) |
| ![The analyzer names an FSK signal](docs/images/analyzer.png) | ![Audio spectrum in blocks](docs/images/audio-hi-fi-blocks.png) |
| ![RTTY as text, with a band plan and memories](docs/images/text.png) | ![The way of a satellite over the sky, and its next passes](docs/images/satellites.png) |

**Where it stands:** this is an early version. Names and defaults may still change before 1.0. Stations have been received
with a FLEX-8400. A HackRF One and an SDRplay RSPdx-R2 gave their samples, but no station was heard yet. The rest has only been tested with simulated radios:
`rtl_tcp`, `rigctld`, `rotctld`, CI-V by USB, and the IC-9700. The decoders have only read simulated signals. If you try it with a radio, please tell in an issue how it went.

| `RadioLibrary.Wpf` | Shows |
|---|---|
| `RfSpectrum` | The level of each frequency as a trace |
| `RfWaterfall` | Spectra as lines of colour over time |
| `RfWaterfall3D` | The same as a landscape, with the past in the distance |
| `WaterfallBar` | Buttons for a waterfall: live, pause, stop, review, time zoom, and tools to analyze signals |
| `AudioSpectrum` | The spectrum of sound, as bars, blocks or a line |
| `AudioSpectrum3D` | The same as a landscape |
| `Oscilloscope` | Sound or IQ over the time, with a trigger |
| `ConstellationDisplay` | The symbols of PSK and QAM as points, and how clean they are |
| `EyeDiagram` | The symbols of a data signal laid over each other |
| `TuningDial` | The frequency in large digits to turn, click or type, with VFO A and B |
| `SignalMeter` | S-units, dBm or SNR as a bar or needle, and power and SWR while transmitting |
| `ReceiverBar` | Buttons for mode, filter, AGC, squelch, noise tools and tone squelch |
| `BandStrip` | The bands and known stations above or below a spectrum |
| `SkyPlot` | The sky with satellites, the way of a pass, and where the rotator points |

| `RadioLibrary.Dsp` | Does |
|---|---|
| `Receiver` | IQ samples to sound: AM, SAM, NFM, WFM, USB, LSB, CW, DSB, DIGU, DIGL, or RAW, with tools against noise and CTCSS and DCS |
| `SignalAnalyzer` | Tells what a signal is, and which demodulator fits |
| `SymbolTracker` | Finds the symbols of PSK and QAM, for a constellation or a decoder |
| `CwDecoder`, `RttyDecoder`, `Psk31Decoder` | Sound to text: Morse, radio teletype and PSK31 |
| `PacketDecoder`, `AprsPacket` | Packet radio from sound, and what APRS says: positions, objects, messages, weather |
| `IqSpectrum` | IQ samples to levels for the RF displays |
| `Channelizer` | Splits a wide stream of IQ samples, so that many receivers can run at once |
| `Fft` | The transform by itself |

| `RadioLibrary.Audio` | Does |
|---|---|
| `SoundOutput` | Plays the sound on a device of Windows, and waits for the device when it is unplugged |
| `SoundInput` | Takes sound from a sound card, the USB port of a radio or a virtual cable, for the decoders and displays |
| `SoundRecorder`, `SoundPlayer` | Write sound to WAV, all or only with open squelch, and play it |

| `RadioLibrary.Radio` | Does |
|---|---|
| `SoapySource` | IQ samples from any receiver SoapySDR knows: RTL-SDR, HackRF, Airspy, SDRplay and more |
| `RtlTcpSource` | IQ samples from an RTL-SDR on this or another computer, by `rtl_tcp` |
| `FlexSource` | IQ samples from a FlexRadio 6000 or 8000 by the network, without SmartSDR |
| `IqRecorder`, `IqPlayer` | Write and play recordings of IQ samples: SigMF and WAV |
| `RigctldControl`, `IcomSerial` | Frequency, mode and PTT of nearly any radio by Hamlib, and of Icom radios by USB |
| `Ic9700` | The same for the IC-9700 by its network port, with satellite mode and the sound it receives |
| `RadioMonitor` | Keeps a dial and a radio together, and connects again |
| `RotctldControl` | Turns nearly any rotator by Hamlib |
| `Memory`, `MemoryFile` | Stations to come back to, in JSON or as CHIRP has them |
| `Scanner` | Goes through memories or a range, and stays where something is heard |
| `BandPlan` | What is where, for the three regions of the world, or from a file of your own |

| `RadioLibrary.Satellites` | Does |
|---|---|
| `Satellite` | Where a satellite is, and its passes, from TLE or the JSON of CelesTrak |
| `Look` | Azimuth, elevation, range and Doppler shift |
| `Transponder` | Which uplink belongs to which downlink |
| `RotatorPlan` | Follows a pass across north without turning back in the middle |

The RF displays take levels in dB per bin, from any source: an FFT, a sweep, a tuner scan. The audio displays take samples.
`RadioLibrary.Dsp`, `RadioLibrary.Radio` and `RadioLibrary.Satellites` need no WPF. `RadioLibrary.Audio` needs [NAudio](https://github.com/naudio/NAudio), and `SoapySource` needs
[SoapySDR](https://github.com/pothosware/SoapySDR) with the module for your radio, which you install yourself.

```powershell
dotnet run --project samples/RadioLibrary.Demo
```

The demo has every option in an editor beside the controls, uses to start from, and a receiver to tune by mouse. Its signals are
simulated until you press *Find radios* or open a recording, and it plays what the receiver hears. It is also ready to run in the [releases](https://github.com/fredfeldman/RadioLibrary/releases),
for Windows with the .NET 10 Desktop Runtime.

## Install

The packages are not on nuget.org. Download the `.nupkg` files from the
[releases](https://github.com/fredfeldman/RadioLibrary/releases) into a folder, and add the folder as a source:

```powershell
dotnet nuget add source D:\packages --name RadioLibrary
dotnet add package RadioLibrary.Wpf
```

`RadioLibrary.Wpf` brings `RadioLibrary.Dsp` along. Add `RadioLibrary.Audio` for sound, `RadioLibrary.Radio` for radios and recordings, and `RadioLibrary.Satellites` for satellites. For the demodulators alone, add only `RadioLibrary.Dsp`. It uses nothing
of Windows, but has only been tested there. Or clone this repository and refer to the projects.

In C#, the namespaces are `RadioLibrary` for the WPF controls, and `RadioLibrary.Dsp`, `RadioLibrary.Audio`, `RadioLibrary.Radio` and `RadioLibrary.Satellites` for the others.

## Use

With `xmlns:radio="urn:radiolibrary:wpf"`:

```xml
<Grid>
  <Grid.RowDefinitions>
    <RowDefinition Height="2*" />
    <RowDefinition Height="3*" />
  </Grid.RowDefinitions>
  <radio:RfSpectrum x:Name="Spectrum" Feed="{Binding Feed}"
                    CenterFrequency="{Binding Center}" Span="{Binding SampleRate}"
                    TunedFrequency="{Binding Tuned}" PassbandLow="-100000" PassbandHigh="100000" />
  <radio:RfWaterfall Grid.Row="1" SyncWith="{Binding ElementName=Spectrum}"
                     FrequencyAxis="None" Palette="Turbo" ReferenceLevel="-30" LevelRange="80" />
</Grid>
```

In the view model:

```csharp
public RfFeed Feed { get; } = new();

// On any thread. The span is copied, so the buffer can be used again.
Feed.Push(levels, centerHz, sampleRateHz);
```

- Levels go from the lowest frequency to the highest, so shift the output of an FFT first.
- Frequencies are in Hz, and levels in dB.
- `Push(levels)` alone takes the centre and span of the control. Give them yourself if the radio retunes while spectra are on their way.
- Without a view model, call `Push` on the control.
- `SyncWith` shares the feed, frequency view, tuning, cursor, marks and margins. Properties you set on the second control stay its own. Levels and colours are never shared.

## A receiver

```csharp
var spectrum = new IqSpectrum(4096);
var receiver = new Receiver(sampleRate, 48000, ReceiverSettings.For(DemodMode.Usb) with { Offset = 12000 });

// For each block of samples: I and Q in turn, -1 to 1.
spectrum.Compute(iq, levels);                       // the first 4096 pairs of the block
Feed.Push(levels, centerHz, sampleRate);
ReadOnlySpan<float> sound = receiver.Process(iq);   // all of it, any size
output.Write(sound, 48000, receiver.Channels);      // a SoundOutput, see below
AudioFeed.Push(sound, 48000, receiver.Channels);

// At any time, from any thread:
receiver.Settings = receiver.Settings with { Offset = tunedHz - centerHz };
```

`ReceiverSettings.For` gives the usual filter and sound for a mode:

| Mode | Filter, Hz | Volume |
|---|---|---|
| `Am`, `Sam` | -5000 to 5000 | By the depth of modulation |
| `Nfm` | -6250 to 6250 | Full at a `Deviation` of 5 kHz |
| `Wfm` | ±100 000, stereo, `DeEmphasis` 75 µs (use 50 in Europe) | Full at 75 kHz |
| `Usb`, `Lsb` | 200 to 2800, or below | Automatic |
| `Cw` | -250 to 250, heard at `CwPitch` | Automatic |
| `Dsb` | -3000 to 3000 | Automatic |
| `Digu`, `Digl` | 0 to 4000, or below, flat | Fixed, `Gain` in dB |
| `Raw` | -20 000 to 20 000 | Fixed, `Gain` in dB |

- `Raw` does not demodulate. It gives the tuned and filtered I and Q as two channels, so `Channels` is 2 and the array twice as long.
- `Sam` follows the carrier, up to 1 kHz beside the tuned frequency, and stays clear when it fades. `CarrierOffset` tells where it is.
- `Squelch` is a level in dB, compared with `SignalLevel`. While it is closed the sound is silence, not nothing.
- `Agc`, `AgcDecay` and `AgcMaxGain` set the automatic volume. A short click does not turn it down for long: it remembers only what lasts longer.
- Filters can be dragged while you listen. A new mode, a new `AudioCutoff`, or a filter that is much wider or narrower makes a short pause.
- With an `Offset` beyond half the sample rate there is silence. Move the centre of the radio to hear what is there.
- Sample rates may be any, also those that do not divide evenly.
- `Channels` is 2 for `Wfm` too, left and right in turn. While a station sends in mono, both are the same. `Stereo = false` gives one.

### Against noise

```csharp
receiver.Settings = receiver.Settings with
{
    NoiseBlanker = 15,                  // dB over the mean; NaN is off
    NoiseReduction = 0.6,               // 0 is off, 1 is the most
    AutoNotch = true,
    Notches = [1000],                   // Hz in the sound
    LowCut = 150,
    Equalizer = [new EqBand(2500, 6)],  // Hz and dB
};
```

- `NoiseBlanker` cuts out short pulses, such as sparks and electric fences, before the filter. Lower values cut more. Strong signals anywhere in the band can set off a low one.
- `NoiseReduction` turns down steady noise around a voice, by up to 24 dB. It delays the sound by 16 to 32 ms, and takes long tones for noise. Try 0.6: more sounds hollow with weak signals.
- `AutoNotch` finds up to eight tones that stand still, in about half a second. `NotchedTones` tells which. Long notes in music go too.
- With SSB and CW the notches work before the automatic volume, so a strong whistle does not turn the voice down.
- `DIGU`, `DIGL` and `RAW` have no noise reduction and no automatic notch, and CW has no automatic notch.
- `WithComfortOf(others)` takes all this and the squelch over to the settings of another mode.

### CTCSS and DCS

```csharp
receiver.Settings = ReceiverSettings.For(DemodMode.Nfm) with { ToneSquelch = SubTone.Ctcss(100.0) };   // or SubTone.Dcs(23)
SubTone? sent = receiver.SubTone;       // at any time, whatever the squelch
```

- With NFM, `SubTone` tells which of the 50 usual tones or 104 usual codes is sent, after about half a second.
- An inverted code is the same signal as another code: `Dcs(23, inverted: true)` is D047. So `SubTone` never says inverted.
- `ToneSquelch` also cuts off the sound below 300 Hz, so that the tone is not heard.

### Dial, meter and buttons

```xml
<radio:TuningDial Frequency="{Binding TunedFrequency, ElementName=Spectrum}" TuningStep="500" />
<radio:ReceiverBar x:Name="Bar" />
<radio:SignalMeter x:Name="Meter" LevelOffset="-40" S9Level="-93" />
```

```csharp
Bar.SettingsChanged += (_, _) => receiver.Settings = Bar.Settings;
Meter.Level = receiver.SignalLevel;      // ten times a second or so, on the UI thread
```

- Set `Bar.Settings` when something else changes them, such as a filter dragged in the spectrum. Each mode keeps the filter and AGC it was left with.
- `TuningDial` keeps the frequencies of both VFOs. Their modes are for you to keep: `ActiveVfoChanged` tells when to change them.
- `MinimumFrequency`, `MaximumFrequency` and `IsLocked` hold back the user, not the program.
- `LevelOffset` makes dBm of the dB of your receiver. Without it the S-units mean little. S9 is -73 dBm below 30 MHz, and -93 above.
- For SNR, `NoiseFloor` is the noise in the same filter as `Level`, not that in one bin of a spectrum.

### Sound

```csharp
var output = new SoundOutput { Volume = 0.5 };
output.Start();
output.Write(sound, receiver.AudioRate, receiver.Channels);     // from any thread

output.DeviceId = SoundOutput.Devices()[1].Id;                  // null follows the default of Windows
```

- When the device is unplugged, `State` becomes `Waiting`, and it goes on when the device is back. A device you chose is never replaced by another.
- `Write` never waits. The clocks of a radio and a sound card differ a little, and it makes up for that. But the sound must come in real time: too little breaks off (`Gaps`), too much is thrown away.
- Dispose it at the end.

Sound can come from elsewhere too. With a transceiver at the sound card or by USB, the decoders need no SDR:

```csharp
var input = new SoundInput { DeviceId = SoundInput.Devices()[0].Id, Channel = SoundChannel.Left };
var cw = new CwDecoder(input.SampleRate);
input.Samples += (sound, sampleRate, channels) => Tell(cw.Process(sound));      // on a thread of the device
input.Start();
```

- It gives one channel, unless `Channel` is `Both`. Some radios have their second receiver on the right.
- `Level` is for a meter. At 0 dB the sound is cut off already: turn down the radio or the input in Windows until the peaks stay below -10 dB or so.
- `State` and `Error` tell when the device is not there, as with `SoundOutput`. Windows must allow the program to use the microphone, also for a radio.

### Recording sound

```csharp
using var recorder = new SoundRecorder(@"D:\sound\evening.wav", receiver.AudioRate);
recorder.Write(sound, receiver.Channels, receiver.SquelchOpen);     // leave the last one out to write all

using var player = new SoundPlayer(@"D:\sound\evening.wav");
player.Samples += output.Write;                                     // or a decoder, with Speed = 0 as fast as it can
player.Start();
```

- While the squelch is closed, nothing is written but a `Tail` of half a second, so that calls stay apart. The file does not tell when each call was.
- The file can be played while it is written, and may be larger than 4 GB. `Clipped` counts what was too loud for 16 bits.
- `SoundPlayer` takes WAV files of other programs too, but no compressed ones.

### Broadcast FM

`receiver.IsStereo` tells whether the station sends in stereo. `receiver.Rds` has what it tells about itself: `StationName`,
`RadioText`, `ProgramId`, `ProgramTypeName()`, `Clock`, `AlternativeFrequencies` and the traffic flags. Read it at any time, from
any thread. RDS needs samples at 124 kHz or more, and stereo at 110 kHz.

With the usual filter of ±100 kHz, left and right are about 35 dB apart. ±150 kHz gives more than 40, if no neighbour is near.

### Many at once

```csharp
var channelizer = new Channelizer(2_400_000, 16_000);               // the sample rate, and how wide the widest signal is
var stations = offsets.Select(hz => (Channel: channelizer.Add(hz), Receiver: new Receiver(channelizer.ChannelRate, 8000))).ToArray();

channelizer.Process(iq);                                            // once for all
foreach (var (channel, receiver) in stations)
    receiver.Process(channel.Samples);                              // the signal is at 0 Hz, so Offset stays 0
```

- Each receiver by itself would take all the samples. At 2.4 million a second, that is some 4 % of a core for each. With the channelizer, 100 receivers for NFM took a third of a core together, and at 10 million a second about one. With one or two receivers it saves nothing.
- The receivers can run on several cores: use `Parallel.ForEach` in place of `foreach`.
- `Offset` of a channel can change at any time. `Channelizer` must be given all blocks, and by one thread.
- Within the bandwidth, other signals are 75 dB down or more. Do not tune the receivers beyond it.

## Real radios

```csharp
SoapyDevice device = SoapySource.Devices()[0];                  // takes seconds, so not on the UI thread
using IqSource source = new SoapySource(device) { SampleRate = 2_000_000, CenterFrequency = 98.5e6 };
// or: new RtlTcpSource("192.168.1.20"), new FlexSource(radio), new IqPlayer("evening.sigmf-meta")

source.Samples += (iq, centerHz, sampleRate) =>
{
    ReadOnlySpan<float> sound = receiver.Process(iq);
    recorder?.Write(iq, centerHz);
};
source.Stopped += error => { };          // it was unplugged, or null at the end of a recording
source.Start();                          // throws a RadioException with a message for the user
source.CenterFrequency = 101.1e6;        // at any time
```

- `Samples` comes on a thread of the source. Be quick there, or samples get lost: `Overflows` and `LostPackets` count that.
- Make the `Receiver` with the `sampleRate` that comes with the samples. The radio may have chosen one near yours, and some FlexRadios give less than asked for.
- Many receivers have a spike in the middle. Tune them a little beside the signal, and let `Offset` do the rest.
- `SoapySource.LibraryFolder` is the folder with SoapySDR, if it is not found by itself.
- `FlexSource.FindAsync` lists the radios in the network. One needs a free panadapter, and a place for another station.
- They only receive.

### Recordings

```csharp
using var recorder = new IqRecorder(@"D:\iq\evening", sampleRate, centerHz);          // SigMF. With .wav at the end, WAV
using var player = new IqPlayer(@"D:\iq\evening.sigmf-meta") { Loop = true, Speed = 1 };
player.Position = TimeSpan.FromSeconds(30);
```

- The samples take 4 bytes each as `Cs16`, the usual one: 28 GB an hour at 2 million a second. `Cu8` and `Cs8` take half, and `Cf32` twice as much.
- SigMF also remembers when the radio is retuned. A WAV file has one frequency, in the `auxi` chunk where other programs look for it, and may be larger than 4 GB.
- `Clipped` counts values beyond -1 to 1. `Speed = 0` plays as fast as it can, for decoders.

### Control

```csharp
await using RadioControl radio = new RigctldControl("127.0.0.1");
// or: new IcomSerial("COM3"), new Ic9700(new("192.168.1.30", user, password))
await using var monitor = new RadioMonitor(radio);
monitor.Changed += state => { };         // the knob of the radio was turned: state.Frequency, .Mode, .IsTransmitting
monitor.ProblemChanged += () => { };     // monitor.Problem is for the user, or null
monitor.Start();
monitor.Tune(145.5e6);                   // from any thread, never waits. Of many in a row, the last matters
```

- Without a monitor, `radio` has `ConnectAsync`, `GetFrequencyAsync`, `SetModeAsync`, `SetPttAsync` and so on. They tell of each error.
- A radio that was told to transmit is told to stop when it is disconnected, or connected again after a loss. If your program crashes or the cable falls out, it goes on transmitting: set the time-out timer of the radio.
- For the IC-9700, turn on Network Control in its menu and set up a user. It takes one program at a time. `Sound` is what it receives; the sound of a microphone is not sent.
- For satellites, `SetOperationAsync(Ic9700Operation.Satellite)`, then set both frequencies: `SetFrequencyAsync` receives, `SetTransmitFrequencyAsync` transmits. A `RadioMonitor` beside it follows the receiver.
- Other CI-V commands go by `SendAsync`.
- Do not store the password as plain text. `Log` never has it.

## What is this signal?

```csharp
SignalReport report = new SignalAnalyzer(sampleRate).Analyze(iq, offset: tunedHz - centerHz);
// report.Kind, .Confidence, .SymbolRate, .Shift, .Bandwidth, .SignalToNoise, .Demodulator
if (report.Settings is { } settings) receiver.Settings = settings;
```

| It knows | |
|---|---|
| Voice | AM, DSB, USB, LSB, NFM, WFM |
| Keyed | Morse, OOK, or a carrier alone |
| Tones | FSK with two tones or four, MSK and GMSK |
| Phase | BPSK, QPSK, π/4-QPSK, 8PSK, QAM |

- Give it about a second of samples, two for data below 60 symbols a second. It takes some tens of milliseconds, so do not call it on the UI thread.
- It is reliable from about 15 dB over the noise. At 10 dB, QAM becomes `Unknown`, and four tones look like a voice on NFM.
- `Unknown` means that there is a signal of another kind, such as OFDM. `Noise` means that there is none.
- Parts of a signal more than 1 kHz apart count as separate signals. So AM or FM with only a high test tone on it looks like a carrier.
- It names the modulation, not the system: DMR and P25 are both `Fsk4`.
- For data, `Demodulator` is what to feed a decoder from: `Digu` for narrow signals, around 1500 Hz, `Nfm` for tones, and `Raw` for wide PSK. The decoders here are for Morse, RTTY, PSK31 and packet only.

### Its symbols

```xml
<radio:ConstellationDisplay x:Name="Constellation" Modulation="Qpsk" />
<radio:EyeDiagram x:Name="Eye" SymbolRate="2400" />
```

```csharp
var receiver = new Receiver(sampleRate, 48000, ReceiverSettings.For(DemodMode.Raw) with { Offset = report.Offset });
var tracker = new SymbolTracker(48000, report.SymbolRate!.Value, report.Kind);

ReadOnlySpan<float> symbols = tracker.Process(receiver.Process(iq));
Constellation.Push(symbols);
Eye.Push(tracker.Waveform, 48000, 2);
```

- `SymbolTracker` takes BPSK, QPSK, π/4-QPSK, 8PSK and 16-QAM, with at least three samples for each symbol. `HasPoints` tells whether it can take a modulation.
- `IsLocked` tells whether it follows the signal, and `ErrorRatio` how clean that is, in dB (MER).
- The filter of the `Receiver` must let the whole signal through, and its middle must be close: within an eighth of the symbol rate for QPSK.
- For FSK, feed the `EyeDiagram` with the sound of `Nfm` with a `DeEmphasis` of 0.
- It gives symbols, not data: which phase stands for which bits is up to a decoder.

## Text and packets

```csharp
var cw = new CwDecoder(48000);              // with Cw
var rtty = new RttyDecoder(48000);          // with Digl: 45.45 baud, tones at 2125 and 2295 Hz
var psk = new Psk31Decoder(48000, 1000);    // with Digu: the signal at 1000 Hz in the sound
Text.AppendText(cw.Process(sound));         // the sound of a Receiver, one channel, any size

var packets = new PacketDecoder(48000);     // with Nfm
foreach (Ax25Frame frame in packets.Process(sound))
{
    AprsPacket aprs = AprsPacket.Parse(frame);
    // aprs.Kind, .Name, .Latitude, .Longitude, .Speed, .Altitude, .Weather, .Addressee, .Text
}
```

How weak a signal may be, measured with simulated ones in noise, in dB over the noise in 2.5 kHz:

| | Hardly any mistakes | About one letter in ten |
|---|---|---|
| Morse, 20 words a minute | -4 dB | -5 dB |
| Morse, 35 words a minute | -2 dB | -3 dB |
| RTTY | -3 dB | -6 dB |
| PSK31 | -9 dB | -11 dB |

- They write nothing while `HasSignal` is false, so that noise makes next to no letters.
- `CwDecoder` finds the pitch and speed by itself, from 5 to 60 words a minute. The text comes about two seconds late. It reads keyers and steady hands; one signal within some 100 Hz, not many.
- A PSK31 signal must be found within 6 Hz, and is followed from there. A backspace comes as `\b`, and a line may end with `\r` alone.
- For RTTY with USB, set `IsReversed`. Weather services use 50 baud and a shift of 450 Hz.
- Packets with a wrong check sum are left out. Below 30 MHz use `new PacketDecoder(48000, 300, 1600, 1800)` with `Digu`.
- `AprsPacket` reads positions of all three kinds, objects, messages, status and weather. Telemetry comes as text.

## Memories, scanner and band plan

```csharp
IReadOnlyList<Memory> memories = MemoryFile.Load("repeaters.csv");      // .json, or .csv from CHIRP
receiver.Settings = memories[0].ToSettings(centerHz);

var scanner = new Scanner { Places = memories };                        // or Scanner.Range(118e6, 137e6, 25e3, DemodMode.Am)
scanner.Tune += memory => receiver.Settings = memory.ToSettings(centerHz) with { Squelch = -70 };
scanner.Start();
scanner.Update(receiver.SquelchOpen);                                   // by a timer, 20 times a second

BandPlan plan = BandPlan.For(ItuRegion.Region1);                        // or BandPlan.Load("mine.json")
Strip.Bands = plan.Bands.Select(b => new RfBand(b.Start, b.Stop, b.Name)).ToArray();
Strip.Markers = plan.Spots.Select(s => new RfMarker(s.Frequency, s.Name)).ToArray();
```

```xml
<radio:BandStrip SyncWith="{Binding ElementName=Spectrum}" />
```

- The scanner needs a `Squelch`. `Resume` tells when it goes on: when it is silent for `HangTime`, after `ListenTime`, or by `Next()` only. `LockOut()` leaves a frequency out.
- `SettleTime` must be longer than your radio takes from tuning to the first new samples. The usual 150 ms are for moving `Offset`.
- CSV keeps what CHIRP has a place for. JSON keeps all.
- The band plan tells what is usual. It is no permission: where you may transmit differs from country to country.

## Satellites

```csharp
IReadOnlyList<Satellite> satellites = Satellite.Parse(text);    // TLE, or JSON from celestrak.org
Place home = Place.FromLocator("JO22nf");                       // or new Place(52.2, 5.1, 10)

Pass pass = satellites[0].Passes(home, DateTime.UtcNow, TimeSpan.FromDays(2), minElevation: 10).First();
// pass.Rise, .Top, .Set: each with .Time, .Azimuth, .Elevation

Look now = satellites[0].LookFrom(home, DateTime.UtcNow);
double receiveOn = now.Receive(145.8e6), transmitOn = now.Transmit(437.8e6);

using var rotator = new RotctldControl("127.0.0.1");
await rotator.ConnectAsync();
RotatorPlan plan = RotatorPlan.For(satellites[0].Track(home, pass), 0, 450, 90);        // how far it can turn
var (azimuth, elevation) = plan.Point(now);
await rotator.SetPositionAsync(azimuth, elevation);
```

```xml
<radio:SkyPlot RotatorAzimuth="120" RotatorElevation="30" />
```

- Elements get old. For low satellites take new ones every few days. CelesTrak asks to fetch a list no more than once in two hours; the library fetches nothing by itself.
- All times are in UTC.
- For a linear transponder, `new Transponder(...).TransmitFor(receivingHz, now)` tells where to transmit to hear yourself.
- A rotator moves an antenna. See that it is free to turn, and have a way to stop it: `StopAsync`.

## Mouse and keys

| Input | Does | Option |
|---|---|---|
| Click | Tunes, in steps of `TuningStep` | `ClickToTune`, event `FrequencyClick` |
| Drag | Pans, tunes or retunes the radio | `DragAction` |
| Wheel | Zooms or tunes; with Ctrl the other | `WheelAction` |
| Drag an edge of the passband | Changes `PassbandLow` or `PassbandHigh` | `AllowPassbandDrag` |
| Drag the level axis, or wheel over it | Changes `ReferenceLevel`, or `LevelRange` | `AllowAxisDrag` |
| Drag the time axis, or wheel over it | Looks back in the waterfall; with Ctrl the wheel zooms the time | `AllowAxisDrag` |
| Shift and drag in a waterfall | Draws a box and measures what is in it. Esc or a click takes it away | `MeasureOnDrag` does it without Shift |
| Drag with the right button | Turns `RfWaterfall3D` | `AllowRotate` |
| Drag with any button | Turns `AudioSpectrum3D` | `AllowRotate` |
| Drag the threshold | Changes `Threshold` | `AllowThresholdDrag` |
| ← → | Tunes; with Shift ten steps | |
| + − Home | Zooms in, out, all the way out. With Ctrl in a waterfall: the time | |
| Space, R, End | Pauses a waterfall or goes live, plays the past, goes live | |
| ↑ ↓ Page Up Page Down | Goes back and on in a waterfall, by a line or most of the view | |

On the `TuningDial`:

| Input | Does |
|---|---|
| Wheel over a digit, or click its upper or lower half | Turns it up or down |
| Right click on a digit | Makes it and all after it 0 |
| Wheel beside the digits, Page Up, Page Down | Tunes by `TuningStep` |
| ← → ↑ ↓ | Chooses a digit, and turns it |
| Typing `14.074` and Enter, or `7074k` | Tunes there: MHz, or with G, k or h. Esc leaves it |
| Click on A/B, A=B or LOCK | Goes to the other VFO, makes them equal, locks the dial |

A click on a name in the `BandStrip` tunes there. A click on a band raises `BandClick`, and one on the `SkyPlot` `SkyClick`.

On the RF displays, other buttons raise `FrequencyClick` and do nothing else.

## Options of all RF displays

| For | Properties |
|---|---|
| Data | `Feed`, `SyncWith`, `IsPaused`, `BinAlignment` (FFT or sweep), `Detector` (peak, average, minimum, sample), `Interpolate`, `LevelOffset` |
| Frequency | `CenterFrequency`, `Span`, `Zoom`, `MaxZoom`, `PanOffset`, `FrequencyOffset` (LNB or transverter) |
| Axes | `FrequencyAxis`, `FrequencyAxisMode`, `FrequencyUnit`, `FrequencyStep`, `FrequencyLabelSpacing`, `AxisWidth`, `ShowGrid` |
| Level | `ReferenceLevel`, `LevelRange`, `LevelUnit`, `AutoLevel`, `AutoLevelMargin`, `NoiseFloor` (read only) |
| Tuning | `TunedFrequency`, `PassbandLow`, `PassbandHigh`, `TuningStep` |
| Marks | `Markers`, `Bands`, `ShowMarks`, `ShowMarkLabels`, `ShowCenterLine`, `ShowCursor`. A waterfall has `ShowMarks` and `ShowGrid` off at first |
| Look | `Palette`, `PlotMargin`, `PlotBackground`, `TextBrush`, a brush for each other part, and `Background` and the font of any WPF control |

Palettes are `Classic`, `Turbo`, `Viridis`, `Inferno`, `Grayscale`, `Green` and `Ice`, or your own colours: `Palette="Black, #0040FF, Yellow, White"`.

## Options of RfSpectrum

| For | Properties |
|---|---|
| Trace | `TraceStyle` (line, filled, bars, dots), `TraceColoring` (solid or by level), `TraceBrush`, `FillBrush`, `TraceThickness`, `BarWidth`, `FlattenNoise` |
| Averaging and hold | `Averaging` (log or power), `AverageCount`, `ShowMaxHold`, `MaxHoldDecay`, `ShowMinHold`, `ClearHold()` |
| Measuring | `PeakLabelCount`, `PeakMinimum`, `ShowNoiseFloor`, `Threshold` |
| Axis | `LevelStep` |

`FlattenNoise` draws the noise level where the filters of a receiver make it uneven. It is for the look only: `Trace`, `NoiseFloor`, the readout at the mouse, peak labels and `Threshold` keep the levels as received, so they can differ from the level axis beside the trace. Signals up to about an eighth of the span stay; something wider can be taken for noise.

## Options of RfWaterfall

| For | Properties |
|---|---|
| Lines | `Direction`, `LinesPerSecond`, `LineDetector`, `LineHeight`, `TimeAt(y)` |
| Analysis | `MeasureOnDrag`, `Measure(...)`, `Measurement`, `ZoomToMeasurement()`, `ShowTimeTrace`, `ShowSpectrumTrace`, `TraceBrush` |
| Look | `Gamma`, `InvertPalette`, `EmptyColor` |
| Axis | `TimeAxis` (age, local time, UTC or none) |

Zooming, retuning and changing levels or colours redraw the past too. Each line stays at the frequencies it was received at.

## Options of RfWaterfall3D

| For | Properties |
|---|---|
| Surface | `SurfaceStyle` (surface, lines, both, bars), `LineThickness`, `Gamma`, `InvertPalette`, `Fade`, `FadeColor` |
| Lines | `DepthLines`, `LinesPerSecond`, `LineDetector`, `ShowTimes` |
| Camera | `Tilt`, `Skew`, `BackWidth`, `AllowRotate` |

## Time and analysis in the waterfalls

![A waterfall that is stopped, with a signal measured in it](docs/images/waterfall.png)

```xml
<StackPanel>
  <radio:WaterfallBar Waterfall="{Binding ElementName=Past}" />
  <radio:RfWaterfall x:Name="Past" Height="300" HistoryLines="10000" />
</StackPanel>
```

Both waterfalls have these, with or without the bar:

| For | Properties |
|---|---|
| Time | `State`, `ReviewSpeed`, `ReviewLoop`, `Step(lines)`, `ScrollOffset`, `ScrollToTime(time)`, `ViewTime`, `ShowState` |
| Time zoom | `TimeZoom`, `ZoomTime(factor)`, `ShowTimeRange(from, to)` |
| Past | `HistoryLines`: each line takes two bytes per bin, so 2048 lines of 4096 bins are 16 MB |
| Analysis | `Mode`, `TakeReference()` |
| Look | `FlattenNoise` |

| `State` | |
|---|---|
| `Live` | Shows what comes in |
| `Paused` | Stands still, and keeps what comes in meanwhile. Looking back pauses by itself |
| `Stopped` | Receives nothing more, so that the past is not pushed out. Only `Live` receives again |
| `Review` | Plays the past at `ReviewSpeed`, then goes live. Pauses of more than a second are cut short |

| `Mode` | The colours tell |
|---|---|
| `Level` | The level |
| `AboveNoise` | How far it is above the noise of its line: changes of gain and bursts of noise go away |
| `Changes` | What is not usual at its frequency: steady carriers go away, and what comes and goes stands out |
| `Difference` | The difference to a reference, such as before and after an antenna was turned |

- A mode, like all else, works on the past too. Except with `Level`, `LevelRange` is how many dB of difference the colours cover: 30 to 40 shows most.
- `FlattenNoise` shows uneven noise level, as in `RfSpectrum`, and works on the past too. The readout, the level over time and measurements keep the levels as received. `Difference` leaves it out, as the reference is just as uneven.
- A `TimeZoom` of 4 makes lines four times as high, and 0.25 joins four in a row. The row shows the strongest of them, so that short bursts stay, unless `Detector` says otherwise.
- A box tells peak, noise, middle, width, drift, and how long and how often a signal is there. `Measurement` has the numbers. It sees no more than the waterfall: `LinesPerSecond` limits how short a burst can be, and the bins how narrow a signal.
- `IsPaused` is different: it throws away what comes in, as on all displays.

## Options of the audio displays

```xml
<radio:AudioSpectrum Feed="{Binding AudioFeed}" Bands="ThirdOctave" DisplayStyle="Segments" />
```

| For | Properties |
|---|---|
| Data | `Feed`, `IsPaused`, `SampleRate`, `ChannelCount`, `Channels` (mix, left, right, both) |
| Analysis | `FftSize`, `FftWindow`, `FramesPerSecond`, `Bands` (full, even, octaves down to twelfths), `BandCount`, `BandLevel`, `Weighting` (A, C), `Slope` |
| Movement | `AttackTime`, `ReleaseTime` |
| Axes | `MinimumFrequency`, `MaximumFrequency`, `FrequencyScale`, `ReferenceLevel`, `LevelRange` |
| Marks | `Markers`, `FilterLow`, `FilterHigh`, `ShowPeakFrequency`, `ShowCursor`, event `FrequencyClick` |
| `AudioSpectrum` | `DisplayStyle`, `Coloring`, `ShowPeaks`, `PeakHoldTime`, `PeakFall`, `BarGap`, `SegmentHeight`, `SegmentGap`, `UnlitOpacity` |
| `AudioSpectrum3D` | `SurfaceStyle`, `BarGap`, `DepthLines`, `LinesPerSecond`, `Gamma`, `Fade`, `Tilt`, `Skew`, `BackWidth` |

They move with the sound and not with the clock: when no more samples come, the picture stands still.

## Options of the oscilloscope, the constellation and the eye diagram

| For | Properties |
|---|---|
| All | `Feed`, `IsPaused`, `SampleRate`, `ChannelCount`, `Range` (NaN follows the signal), `ShowGrid`, `ShowReadout`, `PlotMargin`, and a brush for each part |
| `Oscilloscope` | `TimeSpan` in ms, `Trigger` (none, rising, falling), `TriggerLevel`, `TriggerPosition`, `Channels`, `TraceBrush`, `RightBrush` |
| `ConstellationDisplay` | `Modulation`, `PointCount`, `PointSize`, `Palette`, `IdealBrush`, `ErrorRatio` (read only) |
| `EyeDiagram` | `SymbolRate`, `Symbols`, `TraceCount`, `Channels`, `Palette` |

An `AudioFeed` drives these too, beside the audio displays.

## Options of the band strip and the sky

| For | Properties |
|---|---|
| `BandStrip` | `SyncWith`, `Bands`, `Markers`, `BandBrush`, `MarkerBrush`, `TunedBrush` |
| `SkyPlot` | `Track`, `Points`, `RotatorAzimuth`, `RotatorElevation`, `BeamWidth`, and a brush for each part |

## Options of the dial, the meter and the buttons

| For | Properties |
|---|---|
| `TuningDial` | `Frequency`, `FrequencyA`, `FrequencyB`, `ActiveVfo`, `TuningStep`, `MinimumFrequency`, `MaximumFrequency`, `FrequencyOffset`, `IsLocked`, `Digits`, `DigitSize`, `ShowVfos` |
| `SignalMeter` | `Level`, `LevelOffset`, `NoiseFloor`, `IsTransmitting`, `Power`, `Swr`, `Unit`, `S9Level`, `Minimum`, `Maximum`, `MaximumPower`, `MeterStyle`, `ShowValue`, `AttackTime`, `ReleaseTime`, `ShowPeak`, `PeakHoldTime`, `PeakFall` |
| `ReceiverBar` | `Settings`, `SettingsFor`, `Modes`, `SquelchMinimum`, `SquelchMaximum`, `ShowAgc`, `ShowSquelch`, `ShowNoiseTools`, `ShowToneSquelch`, `BlankerLevel`, `ReductionStrength` |

## Work on the library

It takes Windows and the .NET 10 SDK, and the .NET 8 runtime for the tests on that.

```powershell
dotnet test
```

To render every use in the demo to a PNG:

```powershell
dotnet run --project samples/RadioLibrary.Demo -- --snapshot D:\some\folder
```

To release: set `Version` in `Directory.Build.props`, write a chapter in `CHANGELOG.md`, and push a tag such as `v0.1.0`. GitHub
tests it and makes a draft release to look over and publish.

## Credits

- The network protocol of Icom comes from [NineTether](https://github.com/fredfeldman/My9700), which follows [wfview](https://gitlab.com/eliggett/wfview) (GPL-3.0)
- The commands for split and satellite on the IC-9700 are those of [SkyCAT](https://github.com/VE3NEA/SkyCAT) (MIT)
- The orbits are computed by [SGP.NET](https://github.com/parzivail/SGP.NET) (MIT)

## License

Copyright (C) 2026 fredfeldman

RadioLibrary is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as
published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

It is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the [GNU General Public License](LICENSE) for more details.

SPDX-License-Identifier: GPL-3.0-or-later
