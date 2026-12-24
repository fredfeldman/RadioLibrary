# Changes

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
