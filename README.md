# RadioLibrary

[![CI](https://github.com/fredfeldman/RadioLibrary/actions/workflows/ci.yml/badge.svg)](https://github.com/fredfeldman/RadioLibrary/actions/workflows/ci.yml)
[![License: GPL v3 or later](https://img.shields.io/badge/license-GPL--3.0--or--later-blue)](LICENSE)

Components for radio apps, for .NET 10 and .NET 8: spectrum and waterfall displays for WPF, demodulators, and an analyzer that
tells what a signal is. They depend on no radio.

![A satellite band as a spectrum and a 3D waterfall](docs/images/satellite-band-3d.png)

| | |
|---|---|
| ![HF voice, spectrum and waterfall](docs/images/hf-voice.png) | ![Broadcast FM in stereo with RDS](docs/images/broadcast.png) |
| ![The analyzer names an FSK signal](docs/images/analyzer.png) | ![Audio spectrum in blocks](docs/images/audio-hi-fi-blocks.png) |

**Where it stands:** this is an early version. It has been tested with simulated signals, not yet with a real radio, and names and
defaults may still change before 1.0. If you try it with a radio, please tell in an issue how it went.

| `RadioLibrary.Wpf` | Shows |
|---|---|
| `RfSpectrum` | The level of each frequency as a trace |
| `RfWaterfall` | Spectra as lines of colour over time |
| `RfWaterfall3D` | The same as a landscape, with the past in the distance |
| `AudioSpectrum` | The spectrum of sound, as bars, blocks or a line |
| `AudioSpectrum3D` | The same as a landscape |

| `RadioLibrary.Dsp` | Does |
|---|---|
| `Receiver` | IQ samples to sound: AM, SAM, NFM, WFM, USB, LSB, CW, DSB, DIGU, DIGL, or RAW |
| `SignalAnalyzer` | Tells what a signal is, and which demodulator fits |
| `IqSpectrum` | IQ samples to levels for the RF displays |
| `Fft` | The transform by itself |

The RF displays take levels in dB per bin, from any source: an FFT, a sweep, a tuner scan. The audio displays take samples.
`RadioLibrary.Dsp` needs no WPF.

```powershell
dotnet run --project samples/RadioLibrary.Demo
```

The demo has every option in an editor beside the controls, uses to start from, and a receiver to tune by mouse. Its signals are
simulated, and it plays no sound. It is also ready to run in the [releases](https://github.com/fredfeldman/RadioLibrary/releases),
for Windows with the .NET 10 Desktop Runtime.

## Install

The packages are not on nuget.org. Download both `.nupkg` files from the
[releases](https://github.com/fredfeldman/RadioLibrary/releases) into a folder, and add the folder as a source:

```powershell
dotnet nuget add source D:\packages --name RadioLibrary
dotnet add package RadioLibrary.Wpf
```

`RadioLibrary.Wpf` brings `RadioLibrary.Dsp` along. For the demodulators alone, add only `RadioLibrary.Dsp`. It uses nothing
of Windows, but has only been tested there. Or clone this repository and refer to the projects.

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
player.Write(sound);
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
- `Agc`, `AgcDecay` and `AgcMaxGain` set the automatic volume.
- Sample rates may be any, also those that do not divide evenly.
- `Channels` is 2 for `Wfm` too, left and right in turn. While a station sends in mono, both are the same. `Stereo = false` gives one.

### Broadcast FM

`receiver.IsStereo` tells whether the station sends in stereo. `receiver.Rds` has what it tells about itself: `StationName`,
`RadioText`, `ProgramId`, `ProgramTypeName()`, `Clock`, `AlternativeFrequencies` and the traffic flags. Read it at any time, from
any thread. RDS needs samples at 124 kHz or more, and stereo at 110 kHz.

With the usual filter of ±100 kHz, left and right are about 35 dB apart. ±150 kHz gives more than 40, if no neighbour is near.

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
- For data, `Demodulator` is what to feed a decoder from: `Digu` for narrow signals, around 1500 Hz, `Nfm` for tones, and `Raw` for wide PSK. There are no data decoders here.

## Mouse and keys

| Input | Does | Option |
|---|---|---|
| Click | Tunes, in steps of `TuningStep` | `ClickToTune`, event `FrequencyClick` |
| Drag | Pans, tunes or retunes the radio | `DragAction` |
| Wheel | Zooms or tunes; with Ctrl the other | `WheelAction` |
| Drag an edge of the passband | Changes `PassbandLow` or `PassbandHigh` | `AllowPassbandDrag` |
| Drag the level axis, or wheel over it | Changes `ReferenceLevel`, or `LevelRange` | `AllowAxisDrag` |
| Drag the time axis, or wheel over it | Looks back in the waterfall | `AllowAxisDrag` |
| Drag with the right button | Turns `RfWaterfall3D` | `AllowRotate` |
| Drag with any button | Turns `AudioSpectrum3D` | `AllowRotate` |
| Drag the threshold | Changes `Threshold` | `AllowThresholdDrag` |
| ← → | Tunes; with Shift ten steps | |
| + − Home | Zooms in, out, all the way out | |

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
| Trace | `TraceStyle` (line, filled, bars, dots), `TraceColoring` (solid or by level), `TraceBrush`, `FillBrush`, `TraceThickness`, `BarWidth` |
| Averaging and hold | `Averaging` (log or power), `AverageCount`, `ShowMaxHold`, `MaxHoldDecay`, `ShowMinHold`, `ClearHold()` |
| Measuring | `PeakLabelCount`, `PeakMinimum`, `ShowNoiseFloor`, `Threshold` |
| Axis | `LevelStep` |

## Options of RfWaterfall

| For | Properties |
|---|---|
| Lines | `Direction`, `LinesPerSecond`, `LineDetector`, `LineHeight` |
| Past | `HistoryLines`, `ScrollOffset`, `TimeAt(y)` |
| Look | `Gamma`, `InvertPalette`, `EmptyColor` |
| Axis | `TimeAxis` (age, local time, UTC or none) |

Zooming, retuning and changing levels or colours redraw the past too. Each line stays at the frequencies it was received at.

## Options of RfWaterfall3D

| For | Properties |
|---|---|
| Surface | `SurfaceStyle` (surface, lines, both, bars), `LineThickness`, `Gamma`, `InvertPalette`, `Fade`, `FadeColor` |
| Lines | `DepthLines`, `LinesPerSecond`, `LineDetector`, `ShowTimes` |
| Camera | `Tilt`, `Skew`, `BackWidth`, `AllowRotate` |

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

## License

Copyright (C) 2026 fredfeldman

RadioLibrary is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as
published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

It is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the [GNU General Public License](LICENSE) for more details.

SPDX-License-Identifier: GPL-3.0-or-later
