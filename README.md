# Touchpad Pause

Pauses your laptop’s touchpad while you type and turns it back on half a second after your last keystroke. It’s designed for Windows Precision Touchpads from any manufacturer on Windows 11 24H2 or later.

I made this for my MSI Prestige 16 AI+. I like using the edge swipes to adjust brightness and volume, but my palms kept triggering them while I typed.

Download [TouchpadPause.exe](https://github.com/JacksonElia/touchpad-pause/releases/latest/download/TouchpadPause.exe), put it somewhere you’ll keep it, and double-click it. Right-click its tray icon to turn it off, start it with Windows, or quit.

On supported Synaptics touchpads, **Quiet mode** temporarily gives the app exclusive access to the pad while you type. This avoids the touchpad on/off popup. If your edge gestures still trigger, clear **Quiet mode** in the tray menu to use the Windows touchpad switch. Other Precision Touchpads use the Windows switch automatically.

Keyboard activity stays local. The app never records what you type.

## Build

Run `build.cmd` on Windows. It uses the included .NET Framework compiler.
