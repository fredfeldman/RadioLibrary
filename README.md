# RadioLibrary

Components for radio apps, for .NET 10 and .NET 8. They depend on no radio.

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
| `IqSpectrum` | IQ samples to levels for the RF displays |
| `Fft` | The transform by itself |

The RF displays take levels in dB per bin, from any source: an FFT, a sweep, a tuner scan. The audio displays take samples.
`RadioLibrary.Dsp` needs no WPF.

```powershell
dotnet run --project samples/RadioLibrary.Demo
```

The demo has every option in an editor beside the controls, uses to start from, and a receiver to tune by mouse. Its signals are
simulated, and it plays no sound.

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
| `Wfm` | ±100 000, mono, `DeEmphasis` 75 µs (use 50 in Europe) | Full at 75 kHz |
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
- The FM modes give mono sound: no stereo, RDS or CTCSS.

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

```powershell
dotnet test
```

To render every use in the demo to a PNG:

```powershell
dotnet run --project samples/RadioLibrary.Demo -- --snapshot D:\some\folder
```
