# RadioLibrary.Radio

Connects radio apps to radios:

- IQ samples from SoapySDR devices, `rtl_tcp` and FlexRadio
- Recordings of IQ in SigMF and WAV, to write and to play
- Frequency, mode and PTT with `rigctld`, or Icom CI-V by USB
- The Icom IC-9700 over the network, with its sound
- Memories (JSON and CHIRP), a scanner and band plans
- Rotators with `rotctld`

How to use it: https://github.com/fredfeldman/RadioLibrary

License: GPL-3.0-or-later. The network protocol of Icom follows [wfview](https://gitlab.com/eliggett/wfview) (GPL-3.0), and the
commands for the IC-9700 follow [SkyCAT](https://github.com/VE3NEA/SkyCAT) (MIT).
