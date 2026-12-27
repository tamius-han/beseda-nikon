# Z50 Remote (Godot 4.8, C#)

Needs the **.NET** edition of Godot 4.8 and the .NET 10 SDK. Import `project.godot` and press F5 (Godot builds the C# first).

- Options go after `--` (in the editor: Project Settings, Editor, Run, Main Run Args): `--usb`, `--wifi [ip]`, `--guid <32 hex>`. Default: USB, then network scan.
- Steam Deck: uses the system `libusb-1.0.so.0`.
- Windows USB: place a 64-bit `libusb-1.0.dll` beside the Godot editor or exported .exe, and install WinUSB with Zadig.
- Export: install export templates, add a Linux or Windows preset, then add the Linux build to Steam as a non-Steam game.

Controls: sticks/arrows move focus, L1/R1 or -/= zoom, X/F focus, A/Space shoot, B/C center, Y/R rotate, View/Q menu (hold: gallery), Start/Esc quit.
