# Changes

## Next

- `FlattenNoise` of `RfSpectrum` and both waterfalls shows uneven noise level, for the look only
- `SoundRecorder` writes sound to WAV, all of it or only with open squelch, and `SoundPlayer` plays it
- `SoundInput` takes sound from a sound card, a radio by USB or a virtual cable, so that the decoders work without an SDR
- `Channelizer` splits a wide stream of IQ samples, so that a hundred receivers can run at once
- The demo records sound, decodes from a device or a file, and watches all memories at once

`SoundInput` has been tried with a real device, but none has been unplugged meanwhile.

## 0.2.0

- The waterfalls can pause, stop and play the past again, and zoom in time. They can show levels above the noise, only what changes, or the difference to a reference
- `RfWaterfall` measures the signal in a box: width, drift, bursts. It can draw the level over time and the spectrum of a line
- `WaterfallBar` for WPF, with buttons for all that
- `RfWaterfall3D` keeps its past, as `RfWaterfall` does. `LineCount` tells all lines kept, not only those in view
- `TuningDial`, `SignalMeter` and `ReceiverBar` for WPF
- `Oscilloscope`, `ConstellationDisplay` and `EyeDiagram` for WPF
- `Receiver` has a noise blanker, noise reduction, an automatic notch and fixed ones, a low cut and an equalizer
- `Receiver` finds CTCSS tones and DCS codes with NFM, and can stay silent without the right one
- `SymbolTracker` finds the symbols of PSK and QAM
- Decoders for Morse, RTTY, PSK31 and packet radio, and `AprsPacket` tells what APRS says
- `BandStrip` and `SkyPlot` for WPF
- `RadioLibrary.Audio`, a new package: `SoundOutput` plays the sound, and comes back after the device was unplugged
- `RadioLibrary.Radio`, a new package that connects to radios:
  - IQ samples by SoapySDR, `rtl_tcp` and from FlexRadio
  - Recordings of IQ samples in SigMF and WAV, to write and to play
  - Frequency, mode and PTT by `rigctld`, Icom CI-V by USB, and for the IC-9700 by the network, with its sound
  - Memories, also from CHIRP, a scanner, band plans, and rotators by `rotctld`
- `RadioLibrary.Satellites`, a new package: where satellites are, their passes, Doppler shift, transponders and plans for rotators
- The demo has a dial, a meter and sound, receives from real radios, records and plays, and controls a radio. It reads text, scans, and shows satellites

Build your program again when you come from 0.1.0. Its code need not change, but some properties of the waterfalls moved to a class they share.

Fixed in `Receiver`:

- Dragging a filter crackled. To make this possible, SSB comes about 11 ms later than before
- A short pulse silenced SSB and CW for a second or more, unless the noise blanker was on
- FM from a station beside the tuned frequency had a constant offset in the sound
- Tuned beyond what the samples hold, it played a station from the other end. Now there is silence

The tools against noise, the tone squelch, the symbol tracker and the decoders have only been tried with simulated signals.

The sound has been tried on a real device, but a real one has not been unplugged meanwhile. Stations have been received with a
FLEX-8400. A HackRF One and an SDRplay RSPdx-R2 gave their samples, but no station was heard yet. `rtl_tcp`, `rigctld`, `rotctld`, CI-V by USB and the IC-9700 have only been tried with simulated ones.

## 0.1.0

The first release, for .NET 10 and .NET 8.

**`RadioLibrary.Wpf`**, controls for WPF:

- RF spectrum, waterfall and 3D waterfall
- Audio spectrum, flat and in 3D

**`RadioLibrary.Dsp`**, without WPF:

- A receiver from IQ samples to sound: AM, SAM, NFM, WFM, USB, LSB, CW, DSB, DIGU, DIGL and RAW
- Stereo and RDS on broadcast FM
- A signal analyzer that names the modulation and suggests the demodulator

Everything has been tested with simulated signals, not yet with a real radio. Names and defaults may still change before 1.0.

The packages are not on nuget.org. The README tells how to use them from here. The demo needs the .NET 10 Desktop Runtime.
