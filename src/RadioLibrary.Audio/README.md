# RadioLibrary.Audio

`SoundOutput` plays the sound of a receiver on a sound device of Windows: any rate, one channel or two, with volume and mute.
When the device is unplugged it waits, and goes on when the device is back.

`SoundInput` takes sound from a sound card, the USB port of a radio or a virtual cable. `SoundRecorder` writes sound to WAV, all of it or
only with open squelch, and `SoundPlayer` plays it.

How to use it: https://github.com/fredfeldman/RadioLibrary

License: GPL-3.0-or-later. It uses [NAudio](https://github.com/naudio/NAudio), which is under the MIT license.
