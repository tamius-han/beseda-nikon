# Beseda Nikon

## Usage

* Right joystick: move focus within viewport 
* Left joystick: same as right; when zoomed in: pan
* (A): take photo
* (B): center focus / go back
* L1/R1: zoom in/out
* R2: focus
* L2: shooting menu (ISO/aperture/etc.)
* L4 (hold): manual focus pulling on left joystick (up: farther, down: nearer)
* View: side menu (zebras, histogram, UI display, controls)


## Dev & build

Requires Godot 4.8 **Mono** and the `.NET 10 SDK` (at least on CachyOS, .NET SDK is installed with godot-mono automatically). 

Export: install export templates, add a Linux or Windows preset, then add the Linux build to Steam as a non-Steam game.


## Windoze speciál

* You will need to find a 64-bit `libusb-1.0.dll` beside the Godot editor or exported .exe, and install WinUSB with Zadig. Or so Claude tells me, I'm using Linux. I don't care.


