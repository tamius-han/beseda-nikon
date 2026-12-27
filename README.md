# Beseda Nikon

## Usage

* Right joystick: move focus within viewport 
* Left joystick: same as right; when zoomed in: pan, keeping the focus box centred (except near the picture edges)
* (A): take photo
* (B): center focus / go back
* L1/R1: zoom in/out
* R2: focus
* L2: shooting menu (ISO/aperture/etc.)
* L4 (hold): manual focus pulling on left joystick (up: farther, down: nearer)
* Start: quit (asks first)
* View: side menu (zebras, histogram, UI display, controls, multiple exposure, focus automation, gallery)
* View (hold): photo gallery, newest first (also in the side menu)
  * D-pad / left stick: select; (A): open; View again: close
  * in a photo: D-pad left/right: previous/next, L1/R1 zoom, sticks pan
  * (B): reset zoom, then back to the grid
  * X: delete the photo and its RAW file (asks first)
  * RAW files are listed only when they have no JPEG
  * Y: save the photo (the JPEG, or the RAW if there is no JPEG) to your pictures folder; to change it, set `save_dir` under `[gallery]` in `ui.cfg` (in the app's user data folder, edit while the app is closed)
  * keyboard: X delete, R save


## Dev & build

Requires Godot 4.8 **Mono** and the `.NET 10 SDK` (at least on CachyOS, .NET SDK is installed with godot-mono automatically). 

Export: install export templates, add a Linux or Windows preset, then add the Linux build to Steam as a non-Steam game.


## Windoze speciál

* You will need to find a 64-bit `libusb-1.0.dll` beside the Godot editor or exported .exe, and install WinUSB with Zadig. Or so Claude tells me, I'm using Linux. I don't care.


