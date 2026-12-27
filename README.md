# Beseda Nikon

Remote control app that allows you to control your Nikon Z50 camera from a Steam Deck. It features basic camera controls, as well as features designed to help with focus stacking.

## FAQ: 

### What cameras are supported

* Nikon Z50 
* Likely any Nikon that's similar enough to Z50

You may test this app with your camera. If it works, feel free to open an issue and tell me about it. If it doesn't, feel free to add support (or have your LLM add support) and open a pull request (do NOT have your LLM open issues or write pull request). 

### You do know qDslrDashboard exists?

Yes. There's quite a bunch of things that I don't like about it. Most notably, it's very touch/mouse-heavy, but Steam Deck offers some handy control options. It also doesn't do autorotate,
remember your settings between app restarts, no zebras, focus/pan resets between each shot, I wasn't able to get focus stacking to work (there's an acceptable reason for that). 

qDslrDashboard is probably still the better program. For starters, it supports more cameras, and has extra features that I don't really need and therefore didn't implement.

## Features

### Shooting 

Allows you to set standard shooting parameters: autofocus, ISO, aperture, shutter speed, white balance, exposure compensation. Use joysticks to pan and change focus spot.

Viewport will autorotate based on camera orientation. You can manually rotate the viewport by pressing Y (by default). 

### Focus automation

This is here mostly to help with creation of focus stacks. When using this feature, your camera should be on a tripod. 

This feature comes in two modes: autofocus and manual. Select the desired mode, and then click 'set positions'. 

In autofocus mode, focus automation always uses pinpoint AF in AF-S (single point if the camera offers no pinpoint) and puts your settings back afterwards. L2 in the shooting view also has an **AF area** selector.

When using autofocus mode, you set points in the viewframe that you want to keep in focus. When in 'set positions' mode, L2 will open a menu that allows you to order selected positions according to focal distance:

* **back-to-front** — orders selected points from furthest back to closest to the camera
* **front-to-back** — orders selected points from closest to the camera to furthest back

Since lens/camera does not expose info about focus distance, ordering tries to measure how many steps can lens focus move before hitting end of its range.
This is not the most accurate process, as sending movement commands too quickly can result in some movement steps not being counted. Because of this, 
ordering has two modes:

* **Fast** — faster but less accurate: no pause between movement commands (pick it under L2 → Measuring)
* **Accurate** — waits between sending movement commands, according to calibration results

You can calibrate movement speed by running _Focus reliability test_. The timing tests run at 480, 240, 120 and 40 steps per move, fastest first, and each speed gets its own calibration. If the lens range is too short for 480, the fastest speed it allows (above 240) is used instead. The focus test runs once, at 40. In the short test, a pause that passed at a faster speed is only checked once at slower ones. Focus reliability test comes in two variants: short (runs each test 5 times), full (runs each test 10 times), and fullest (runs each test 10 times, if certain test gets a failure at certain duration, it doesn't skip shorter durations). Results of focus reliability test determine how fast accurate measuring (and automated focus pulling) can work.

### Zebras and clipping

You can enable clipping and zebra overlays. Clipping overlay shows areas where clipping occurs. Zebras marks areas that are in the top/bottom _n_ % of the histogram.

### Guides

You can enable your bog standard guides (rule of thirds, golden ratio, rule of triangles, rule of diagonals, etc.).

### Safe zones

Overlay that shows how a given aspect ratio fits within your frame. When using certain guides, you can align safe zone guides based on guide line positions.

Safe zones are always oriented the same way as the viewport.

## Usage

* Left joystick: pan viewport (focus is at center while panning)
* Right joystick: move focus within viewport 
* (A): take photo
* (B): center focus / go back
* L1/R1: zoom in/out
* R2: focus
* L2: shooting menu (ISO/aperture/etc.)
* L4 (hold): manual focus pulling on left joystick (up: farther, down: nearer)
* Start: exit
* View (press): opens side menu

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


