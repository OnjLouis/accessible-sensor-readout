# Minisforum UM790 Pro

Enable the plug-in in **Options > Preferences > Plug-Ins**. Sensor Readout
shows CPU and memory/SSD fan RPM in **Fans** and the two embedded-controller
temperatures in **Temperatures**. The system EC temperature belongs to
the system sensor. Individual DIMM and SSD temperatures are separate readings.

The plug-in requires the official PawnIO 2.x installation and the bundled
LibreHardwareMonitor LPCIO module. Hardware access is restricted to the tested
UM790 Pro identity (F7BSC, BIOS 1.09 dated November 20, 2023, EC 2.6) and
the matching live IT5571 controller signature. The firmware retains control
of cooling. RPM and temperatures are sampled every three seconds. A failed
sample clears the reported readings until a later sample succeeds.

The implementation uses only the official PawnIO API and the signed LPCIO
module already supplied by Sensor Readout. The plug-in uses the standard
shared ISA mutex. It selects and parks hardware indexes for reads. It has
no operation for fan duty, fan ownership, policy tables, or fan curves.
Disable other direct EC utilities when testing this plug-in.

Hardware references

- [UM790 Pro F7BSC hardware and tachometer evidence](https://github.com/malwareslayer/minisforum-platform)
- [F7BSC and EC 2.6 compatibility evidence](https://github.com/zuyan9/FanControl.MinisforumUM/blob/v0.2.3/docs/technical.md)
- [Official PawnIO driver](https://pawnio.eu/)

Only the tested BIOS and EC revision are accepted. Additional revisions
need separate evidence. `Build.ps1` compiles the plug-in and runs its
standalone tests without accessing hardware.
