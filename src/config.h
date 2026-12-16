#pragma once
#include <windows.h>

#include <string>
#include <vector>

namespace wp {

// Head pose captured at the last recenter, persisted in anchors.ini so panels come back to
// the same place in the next session. Stored in STAGE space (fixed to the room) when the
// runtime supports it, otherwise LOCAL.
struct SavedAnchor {
  bool valid = false;
  bool stage = false;
  float x = 0, y = 0, z = 0;
  float yaw = 0;  // radians
};

struct PanelConfig {
  std::wstring section;      // INI section name, e.g. "Panel1"
  std::wstring anchorKey;    // its section in anchors.ini: "Panel1", or "<profile>|Panel1"
  std::wstring windowTitle;  // case-insensitive substring of the window title (optional)
  std::wstring processName;  // executable name, e.g. "chrome.exe" (optional)
  bool enabled = true;
  bool keepPlace = false;    // copied from another profile: shares the other panels' anchor when it shows up mid-game
  std::wstring monitor;      // monitor device name (e.g. \\.\DISPLAY1): captures the whole monitor
  int windowKind = 0;       // 0 any, 1 overlay (no title bar / always on top), 2 normal window
  bool showCursor = false;   // draw the mouse cursor when it is over the window
  std::wstring camera;       // camera name (part of it): shows a webcam instead of a window
  int cameraWidth = 1280, cameraHeight = 720, cameraFps = 60;  // wanted camera format

  // Pose relative to the panel's anchor (LOCAL space, or the head pose at the last recenter).
  // Meters: +X right, +Y up, -Z forward. Degrees for yaw/pitch.
  float x = 0.0f, y = -0.15f, z = -0.7f;
  float yawDeg = 0.0f, pitchDeg = 0.0f;
  float widthM = 0.35f;  // height follows the window aspect ratio

  float opacity = 1.0f;
  bool useWindowAlpha = false;
  bool chromaKey = false;
  float keyColor[3] = {0, 0, 0};
  float keyTolerance = 0.10f;
  float crop[4] = {0, 0, 0, 0};  // left, top, right, bottom: fraction of the source cut away
  bool mirror = false;           // flip left/right
  bool flip = false;             // flip up/down
  // Polygon crop (cameras): x0,y0,x1,y1,... in 0..1 of the camera image as it comes from the camera
  // (before mirror/flip). When set, it replaces crop[]: the panel shows its bounding box and
  // everything outside the polygon is transparent.
  std::vector<float> mask;
  float maskFeather = 0;         // soft edge, camera pixels
  // The polygon turns with the steering wheel (a camera looking at a non-round wheel): around
  // wheelPivot (0..1 of the camera image, < 0 = the polygon's center), by the wheel angle from the
  // control app, taken wheelDelayMs before each camera frame arrived (the webcam lags behind).
  bool wheelFollow = false;
  float wheelPivot[2] = {-1, -1};
  float wheelRange = 900;        // total rotation of the wheel, degrees (lock to lock)
  bool wheelInvert = false;
  float wheelDelayMs = 80;

  // When the panel is shown: 0 always, 1 when looking down, 2 while the "hold to show" shortcut
  // is held, 3 either of the two.
  int showWhen = 0;
  float lookDownDeg = 25.0f;     // head pitch below the horizon that counts as looking down

  int maxFps = 30;       // capture updates per second (0 = unlimited)
  int recenterSeq = 0;   // bumped by the control app to recenter this panel
  SavedAnchor savedAnchor;  // from anchors.ini (written by the layer)

  bool SameTarget(const PanelConfig& o) const {
    return windowTitle == o.windowTitle && processName == o.processName && windowKind == o.windowKind &&
           monitor == o.monitor && camera == o.camera && cameraWidth == o.cameraWidth &&
           cameraHeight == o.cameraHeight && cameraFps == o.cameraFps;
  }
  bool SameLook(const PanelConfig& o) const {
    return opacity == o.opacity && useWindowAlpha == o.useWindowAlpha && chromaKey == o.chromaKey &&
           keyColor[0] == o.keyColor[0] && keyColor[1] == o.keyColor[1] &&
           keyColor[2] == o.keyColor[2] && keyTolerance == o.keyTolerance && crop[0] == o.crop[0] &&
           crop[1] == o.crop[1] && crop[2] == o.crop[2] && crop[3] == o.crop[3] && mirror == o.mirror &&
           flip == o.flip && mask == o.mask && maskFeather == o.maskFeather && wheelFollow == o.wheelFollow &&
           wheelPivot[0] == o.wheelPivot[0] && wheelPivot[1] == o.wheelPivot[1] &&
           wheelRange == o.wheelRange && wheelInvert == o.wheelInvert && wheelDelayMs == o.wheelDelayMs;
  }
};

struct Config {
  std::vector<PanelConfig> panels;
  // [Control] section: commands from the control app (counters: a change triggers the action)
  int recenterAllSeq = 0;  // RecenterAll: recenter every panel
  int toggleAllSeq = 0;    // ToggleAll: show/hide all panels
  int selectSeq = 0;       // SelectSeq + Selected: briefly highlight the selected panel
  std::wstring selected;
  bool saveRecenter = false;  // SaveRecenter: persist recenter positions across sessions

  // Profile the panels came from: empty = config.ini (default profile).
  std::wstring profile;
  std::wstring profilePath;  // <DataDir>\profiles\<profile>.ini
  bool pinned = false;       // chosen by [Control] Profile= rather than by the game
};

std::wstring ConfigPath();   // <DataDir>\config.ini
std::wstring AnchorsPath();  // <DataDir>\anchors.ini
void SaveAnchor(const std::wstring& section, const SavedAnchor& a);  // blocking file IO
void EnsureDefaultConfig(const std::wstring& path);
// Reads the whole file in one go (atomic snapshot). Returns false - leaving `out` untouched -
// when the file can't be read right now (e.g. being replaced by the control app).
bool LoadConfig(const std::wstring& path, Config& out);

std::wstring ProfilesDir();                 // <DataDir>\profiles
std::vector<std::wstring> ListProfiles();   // profile names (file names without .ini), sorted
// [Control] from config.ini, panels from the active profile: the one pinned in [Control]
// Profile=, else the first profile whose Match= lists exeName, else config.ini itself.
// Returns false - leaving `out` untouched - when a file can't be read right now.
bool LoadActiveConfig(const std::wstring& exeName, Config& out);

}  // namespace wp
