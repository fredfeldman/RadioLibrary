# RadioLibrary.Dsp

Demodulators, spectra and a signal analyzer for radio apps, from IQ samples. It needs no WPF and no particular radio.

```csharp
var receiver = new Receiver(sampleRate, 48000, ReceiverSettings.For(DemodMode.Usb) with { Offset = 12000 });
ReadOnlySpan<float> sound = receiver.Process(iq);   // I and Q in turn, -1 to 1

SignalReport report = new SignalAnalyzer(sampleRate).Analyze(iq, offset: 12000);
```

How to use it, and its limits: https://github.com/fredfeldman/RadioLibrary

License: GPL-3.0-or-later
