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

### Video

With the camera's photo/video switch on video, the shutter button (A / Space) starts and stops recording to the card. While recording,
the top right shows a red circle, the time recorded and the time left. Start recording first, then run Replay sequence for a recorded focus
pull. The gallery is closed to you while recording. The shooting menu's exposure settings are the photo ones.

### Menus

In a menu row with several values, left/right steps to the next one. A (or moving the mouse over the row) opens the list of values:
up/down and A to pick, B to close without picking. A does not take a photo while the shooting menu is open.

### Focus automation

Focus automation is there to help with creation of focus stacks, and to automate focus pulling when recording videos. 
When using this feature, your camera should be on a tripod. You should probably perform at least short lens calibration before using this feature.

> **Note:** since accurate lens movement generally cannot be guaranteed, focus pulling isn't very accurate.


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


#### Automated focus pulling

In 'set positions', press Y to set how the lens gets to the selected position:

* **Transit time** — time spent travelling to it (not for the first position in the list)
* **Hold time** — how long the lens stays there
* **Transition** — linear, ease in, ease out or ease in-out (default)

Durations can be changed with left thumb stick with 0.1s accuracy.

The two symbols beside the transit time say whether the lens can do it accurately when filming at 30 and at 60 fps, judging by the walk tests
of the calibration (save it first; calibrations saved by older versions have to be redone). Playing the sequence
(Focus automation → Replay sequence) goes through the positions in the order they were placed
(sorting the list does not change that), with an overlay showing the stage: going to the start, moving or holding.
Positions set with autofocus that have not been sorted with accurate measuring are measured accurately first, then the replay starts.

You can replay sequence by selecting **Replay sequence** option in the focus automation menu. 

#### Calibration

You can calibrate movement speed by running _Calibration_. The timing tests run at 480, 240, 120 and 40 steps per move, fastest first, and each speed gets its own calibration. If the lens range is too short for 480, the fastest speed it allows (above 240) is used instead. The focus test runs once, at 40. In the short test, a pause that passed at a faster speed is only checked once at slower ones. Calibration comes in three variants: short (runs each test 5 times), full (runs each test 10 times), and fullest (runs each test 10 times, if certain test gets a failure at certain duration, it doesn't skip shorter durations). The results determine how fast accurate measuring (and automated focus pulling) can work.

### Overlays

Overlays provide some nifty tools that should help you to properly expsoe and frame your shots.

#### Zebras and clipping

You can enable clipping and zebra overlays. Clipping overlay shows areas where clipping occurs. Zebras marks areas that are in the top/bottom _n_ % of the histogram.

#### Guides

You can enable your bog standard guides (rule of thirds, golden ratio, rule of triangles, rule of diagonals, etc.).

#### Safe zones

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

_Manual_ calibration takes a safe pause (0 to 200 ms) for each of the four speeds, measures the lens range with the fastest reliable speed
of the last automatic calibration, then runs a range test and short, medium and long random walks (3, 5 and 10 points), five times each
from both ends, at those pauses. The result can be saved under a name whether it passes or not.

Calibrations are saved as `calibrations/focus/<camera>/lens/<lens>/v1-short.cfg` (or `full`, `fullest`, `manual-<name>`). The lens is named
`unknown_<focal length>_f<max aperture>_id<model id>`, as the camera reports no manufacturer. 

_Focus automation → Lens profile_ lists the profiles for the lens on the camera; _More_ lists those of other cameras and lenses. The one in
use is, in this order: the profile you picked or saved last for this camera and lens, your newest calibration of it, `v1-default.cfg` from
`lens-calibrations/<camera>/lens/<lens>/` in the project, your default for the camera, or none. Lens folders are matched without the
manufacturer at the start of the name.
