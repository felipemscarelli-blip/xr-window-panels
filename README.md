<p align="center">
  <img src="assets/icon-256.png" alt="XR Window Panels" width="112">
</p>

<h1 align="center">XR Window Panels</h1>

An OpenXR API layer that shows desktop windows as floating panels inside Direct3D 11 and Direct3D 12 VR apps and games (iRacing, ACC, LMU, AMS2, Assetto Corsa EVO, DesktopXR...). It was made to bring telemetry and coaching overlays into VR, such as the throttle and brake traces of a reference lap.

> 🇧🇷 [Versão em português](README.pt-BR.md)

<p align="center">
  <img src="assets/screenshot-en.png" alt="XR Window Panels control app" width="780">
</p>

## Install

1. Download the latest zip from [Releases](../../releases) and extract it to a folder.
2. Double-click **`Install.cmd`** in File Explorer and accept the administrator prompt.

- The layer is registered machine-wide (HKLM).
- The control app is copied over and gets a desktop shortcut: **XR Window Panels**.

Run the installer from File Explorer or a normal PowerShell, never from inside a packaged (MSIX) app. Windows redirects those apps' writes to a private copy, and games won't see the layer.

To remove it, use **`Uninstall.cmd`**. Your `config.ini` is kept.

## Control app (`XRWindowPanelsControl.exe`)

- **Panels**: add one panel per window. To give a panel a name of your own, click the ✎ next to its name, or double-click it in the list. Without a name it uses the window title, or for a web page the overlay name in the address.
- **Window**: pick the window from the list. It is matched by "Title contains" and "Process". For windows whose title changes (such as Chrome tabs), clear the title and keep only the process.
- **Show mouse cursor**: draws the mouse cursor when it is over the window. Off by default.
- **Window type** (Any / Overlay / Normal window): for apps that have several windows with the same name, such as a settings window and an overlay (FlyLap, for example). The list shows each window's type and size (`· overlay 840x520`), and picking one fills this in automatically.
- **Whole monitor**: the top of the window list has your monitors (`🖥 Monitor 1 · 3440x1440`). Picking one mirrors that whole monitor, starting at 15 updates/s. Everything on that monitor shows up in VR, notifications included, and if the game's VR mirror window is on it you will see VR inside VR.
  - Only monitors that extend the desktop are listed. A monitor set to duplicate the screen, or turned off in Windows display settings, does not show up: choose **Extend these displays** in Settings → System → Display.
- **Web page**: the first entry of the window list (`🌐 Web page (address)…`) turns the panel into a web page. Type the address, for example `localhost:8888/Dash` for a SimHub dashboard, or any `https://` page.
  - The control app opens the page in its own browser window (WebView2, already part of Windows 11) outside the screen, and the layer shows it like any other window. The control app must stay open, as it does for shortcuts.
  - **Transparency**: transparent parts of the page stay transparent in VR, and semi-transparent backgrounds stay semi-transparent (SimHub overlays, for example). Web panels start with **Use the window's own transparency** on; leave **Chroma key** off.
  - **Size** is the page resolution in pixels (1280×720 by default; smaller is lighter). **Zoom** enlarges or shrinks the page content.
  - The page animates at most at the panel's **Updates/s**, so an animated dashboard does not run at your monitor's refresh rate.
  - The pages only open while a VR game is connected, for the enabled web panels of the profile in use, and are paused while the panels are hidden with `Ctrl+F12`. Each page costs about 75 MB of memory (the first about 180 MB).
  - **Show on monitor** brings the page onto your monitor, so you can log in or click it. Logins and cookies are kept in `%LOCALAPPDATA%\XRWindowPanels\WebView2`.
- **Camera (webcam)**: the second entry of the window list (`📷 Camera (webcam)…`) turns the panel into a camera, for example one pointed at your desk to see the keyboard, button box and your hands without taking the headset off.
  - Pick the **Camera** and the **format** (1280×720 · 60 fps by default, light and quick). The layer uses the closest format the camera offers, decoded on the GPU.
    - Cropping doesn't add pixels: a small crop of a 1280×720 image has few of them and looks soft in VR. For a small crop pick a bigger format, such as 3840×2160 · 30 fps (it's decoded on the GPU, so it costs about the same CPU). The crop editor shows how many camera pixels the crop uses and offers the switch.
  - **✂ Draw crop…** opens a picture of the camera where you draw the part to show as a polygon: click to add points, drag a point to move it, click a line to insert a point, right-click a point to delete it, drag inside to move it all. Everything outside becomes transparent in VR, and the panel shrinks to the polygon. **Soft edge** fades the border. The panel in VR follows each change; **Cancel** puts back the previous crop.
    - The picture comes from the game while it is using the camera, otherwise from a quick capture (`capture_test.exe`, installed with the app). It is saved in `%LOCALAPPDATA%\XRWindowPanels\camera_snapshot.bmp`.
    - **Turn the crop with the wheel:** for a camera looking at a wheel that is not round (GT, formula). The crop turns with the wheel's angle around the ⊕ center, and the panel keeps a fixed size (the square that covers the turn). The panel's width still means the polygon's width, so switching it on doesn't change the wheel's size in VR.
      - Take the picture with the wheel straight and drag the ⊕ to the center of the wheel. While the editor is open, the dashed outline shows the crop turned by the wheel's current angle: turn the real wheel to check the center and the direction.
      - **Rotation:** the same as in the wheel base's software (e.g. 900°). **Invert:** if the crop turns the wrong way. **Camera delay:** how far the camera image lags behind (start with 80 ms; if the crop turns before the image on a quick turn, raise it; if after, lower it).
      - The wheel is read in the background through Raw Input, also while the game has focus. The app picks the base of a known maker by itself (Simagic, Fanatec, Moza, Logitech, Thrustmaster, Simucube, Asetek, Cammus); **Detect wheel** picks the axis that moves when you turn the wheel. The control app has to be running (it can sit in the tray).
      - If the game changes the base's rotation per car (e.g. iRacing setting it automatically), set Rotation to the car's. With the camera seeing the wheel from a steep angle, perspective flattens the turn and the fit gets less exact at large angles.
    - **Zoom:** the mouse wheel over the picture zooms in where the pointer is (up to 12×); the **−** and **+** buttons zoom on the selected point, and the **%** button shows the whole picture again. While zoomed in, dragging the picture moves around it. The **arrow keys** move the selected point by 1 camera pixel (10 with Shift).
  - **Another crop of the same camera:** the **+** button next to **Draw crop…** makes a new panel that shows another part of the same picture, for example the button box or the keyboard, while the first one follows the wheel. Each panel has its own crop, place, size, opacity and **Show** setting. The camera is opened only once, so panels with the same camera share its format.
  - **Mirror** flips left/right, **Flip** flips up/down; both together = a camera mounted upside down.
  - The camera is only opened while a VR game is connected and the panel is enabled; disabling the panel (or all the panels that use the camera) releases it.
  - A camera can only be used by one program at a time. While another program (Discord, OBS, Camo...) has it, the panel shows **Camera in use by another program** and tries again every few seconds. While the panel has it, those programs can't use it.
  - The headset's own camera is usually taken by the headset software and can't be used here.
- **The control app inside VR**: the first panel is the control app itself, already enabled with the cursor on, to your right. Use it to adjust everything without taking the headset off. Keep the app open behind the game (minimized, it goes to the tray and the window disappears).
- **Position**: these buttons can be held down to repeat.
  - Recenter (this panel) and Recenter all
  - Move ▲◀▶▼
  - Bigger/Smaller
  - Nearer/Further
  - Tilt/turn
  - "Step" switches between fine, normal and coarse adjustment.
- **Appearance**: opacity, chroma key (remove a background color), the window's own transparency.
- **Show** (any panel): **Always**, **When looking down** (fades in when you tilt your head more than the set angle below the horizon, and fades out when you look back up), **While holding the shortcut** (the **Show while held** shortcut, for example a wheel button), or both. Handy for the desk camera.
- **Updates/s**: how many times per second the panel image is refreshed. Lower is lighter.
- The footer shows whether a VR game is connected, and each panel's status in VR.
- **Closing the app doesn't remove the panels**: the layer draws them inside the game, so windows, monitors and cameras stay in VR. Web pages, custom shortcuts and the crop that turns with the wheel need the app open. To hide everything, press `Ctrl+F12`.

The app is in English, or in Portuguese when Windows is set to Portuguese. To force a language, set the `XRWP_LANG` environment variable to `en` or `pt`.

Changes show up in VR instantly. They are saved in `%LOCALAPPDATA%\XRWindowPanels\config.ini`.

- **Remember the recentered position** (option in the Position group, off by default): when on, recentering a panel makes the layer save that position in `anchors.ini` and restore it the next time you start the game. When off, recentering only lasts while the game is running.
  - The position is stored in the runtime's STAGE space, which is fixed to the room. That way the panel comes back to the same spot in the cockpit even if the runtime recenters the view.
  - If the runtime has no STAGE space, the layer uses LOCAL space.
  - If you redo the room setup on your headset, recenter again.
- **Start with Windows**: tick the option in the app's footer. The app then starts with Windows, minimized to the tray, so shortcuts work from the start.
  - Opening the app again (from the shortcut) brings up the window that is already running instead of a second copy.
- **Give focus back to the game** (option in the Position group, off by default): after you release a position button, the game gets focus back. Some overlays hide while the game is in the background (Track Titan, for example); with this on they stay visible. In a fullscreen game the control app goes behind the game.

### Profiles

A profile is its own set of panels. Use one per game, or several for the same game (GT3 and Formula, for example).

- **Default**: the panels you already had. It is used when no other profile matches the game.
- **New profile**: in the ⋯ menu next to the profile list. If a game is connected, the new profile can be set to start automatically with it, and it can start as a copy of the current panels.
- **Copy a panel to another profile**: right-click it in the panel list › **Copy to profile**. Everything goes along: window or camera, crop, look, size and position, including a remembered recenter. If that profile already has the panel, the app asks whether to replace it or keep both. With the game open, the copy appears in the same place, not in front of your head.
- **Games for this profile** (⋯ menu): the game executables that pick this profile automatically, separated by `;` (for example `iRacingSim64DX11.exe`). The **Add the connected game** button fills it in for you.
- **Use in every game** (⋯ menu): pins the profile, ignoring the game, until you choose **Choose by game** again. The **Next profile** shortcut pins the next profile, so you can switch from your wheel.
- When a game is connected, the app opens the profile in use and marks it **In use in the game**. You can also edit another profile; it will be used the next time it is picked.
- Each profile keeps its own remembered recenter positions.
- Files: the Default profile stays in `config.ini`; the others are in `%LOCALAPPDATA%\XRWindowPanels\profiles\<name>.ini`.

### Why doesn't it show?

If no game connects, or a panel is missing in VR, click **Why doesn't it show?** in the footer. The app checks these and says what to do about each problem:

- **Installation**: whether the layer is registered, switched on and complete, and whether an OpenXR runtime is active.
- **Other programs**: whether the Sim-QVFR launcher or an environment variable switches the layer off.
- **The game**: whether it is using OpenXR, loaded the layer, started VR, and uses Direct3D 11 or 12.
- **Each panel**: program closed, window minimized or with another title, camera in use, monitor off, panels hidden with `Ctrl+F12`, and so on.

The check doesn't read the game's memory or change anything. **Copy report** copies the result as text, to ask for help in an issue. It contains the names of your panels and the game, so read it before posting.

## In-game shortcuts

Built-in layer shortcuts (they work even without the app open):

- `Ctrl+F12`: show/hide the panels. While hidden, they use no GPU at all.
- `Ctrl+F11`: recenter all panels in front of your head.

### Custom shortcuts: keyboard, wheel and button box

In the control app, click **⌨ Shortcuts...** and double-click an action. Then press the key (Ctrl, Shift or Alt combos work) or the button on your wheel, button box or joystick.

- **Available actions**:
  - Recenter (selected / all)
  - Show/hide all
  - Next/previous panel
  - Next profile (pins it)
  - Show while held (panels set to show while the shortcut is held)
  - Enable/disable panel
  - Move ▲◀▶▼, Bigger/Smaller, Nearer/Further, Tilt/turn. These moves repeat while the button is held.
- **Which panel moves**: move actions apply to the selected panel. When you switch panels, it gets a **yellow border for 1.5 s in VR**, so you know which one is selected.
- **Controllers**: wheels, button boxes and joysticks are read through Raw Input (HID), with no button limit (Simagic bases, for example, expose more than 100), including the D-pad (POV/hat). The capture dialog shows live what each controller is sending.
- **App open**: shortcuts work while the game has focus, as long as the app is open. Minimized, it goes to the tray and keeps working.
- **Where they are saved**: `%LOCALAPPDATA%\XRWindowPanels\bindings.ini`.

## Performance

The goal is for the layer to cost the game almost nothing:

- **Off the game's render thread**: finding the window, starting the capture and reading the config run on separate low-priority threads.
- **Capture separate from the game**: it uses its own graphics device (with lowered GPU priority) and hands the image over through a shared texture. Nothing waits: if the resource is busy, it tries again next frame.
- **Work only on change**: the GPU only works when the window changes, and at most at the configured updates/s (30 by default). On other frames, the only cost is resubmitting the panel.
- **Game state untouched**: the game's Direct3D state is saved and restored only on frames that have something to draw.
- **Direct3D 12 games**: the panels are drawn with the layer's own Direct3D 11 device and copied into the VR image on the game's GPU queue. The two sides are kept in order by GPU fences, so the game's render thread never waits.

## Log

`%LOCALAPPDATA%\XRWindowPanels\layer.log`

## Build

Requires Visual Studio 2022 Build Tools (C++), CMake and git. The control app uses the .NET Framework `csc.exe` that ships with Windows, and the WebView2 DLLs in `third_party/webview2` (from Microsoft's `Microsoft.Web.WebView2` NuGet package, BSD license).

```powershell
cmake -S . -B <short-folder>\build -G "Visual Studio 17 2022" -A x64
cmake --build <short-folder>\build --config Release
```

Use a build folder with a short path: MSBuild fails on paths longer than 260 characters.

Test tool that works without VR:

```powershell
capture_test --list
capture_test --config
capture_test "Google Chrome" output.bmp
capture_test --cameras
capture_test --camera "EMEET" output.bmp --size 1280x720 --fps 60 --crop 10,0,10,20 --mirror
capture_test --camera "EMEET" output.bmp --mask "0.1,0.1;0.9,0.1;0.5,0.9" --feather 4
capture_test --camera "EMEET" output.bmp --mask "0.4,0.45;0.6,0.45;0.6,0.55;0.4,0.55" --wheel 30 --pivot 0.5,0.5
```

## Limitations

- Direct3D 11 and Direct3D 12 games only (not Vulkan or OpenGL). The log says which API a game uses.
- You can't interact with the panels using VR controllers.

## Support

XR Window Panels is free and open source. If it helps your racing and you'd like to support the project, any help is appreciated (the control app also has a **☕ Buy me a coffee** button):

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20me%20a%20coffee-FFDD00?logo=buymeacoffee&logoColor=black)](https://buymeacoffee.com/felipescarelli)
