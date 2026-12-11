#pragma once
// Shared-memory block between the layer (inside the game) and the control app.
// Layout is mirrored in control/ControlPanel.cs (byte offsets) - keep in sync.
#include <cstddef>
#include <cstdint>

namespace wp {

constexpr wchar_t kSharedName[] = L"Local\\XRWindowPanels_Shared_v1";
constexpr uint32_t kSharedMagic = 0x50575258;  // "XRWP"
constexpr uint32_t kSharedVersion = 5;  // 2: profile fields; 3: holdShow; 4: camera snapshots; 5: wheel
constexpr int kMaxSharedPanels = 16;

enum PanelState : int32_t {
  kStateDisabled = 0,
  kStateSearching = 1,  // window not found yet
  kStateCapturing = 2,  // capture running, no frame yet
  kStateShowing = 3,    // visible in VR
  kStateHidden = 4,     // hidden with Ctrl+F12
  kStateBusy = 5,       // camera in use by another program
  kStateStandby = 6,    // waiting to be shown (looking down / hold-to-show shortcut)
};

#pragma pack(push, 4)
struct SharedPanelStatus {    // 80 bytes
  wchar_t section[32];        // +0
  int32_t state;              // +64
  int32_t width;              // +68
  int32_t height;             // +72
  int32_t fps;                // +76
};

struct SharedBlock {
  uint32_t magic;             // +0
  uint32_t version;           // +4
  volatile int32_t configSeq; // +8   control app increments after writing config.ini
  int32_t reserved;           // +12
  int64_t heartbeat;          // +16  GetTickCount64() of the layer, updated ~2x/s
  wchar_t app[64];            // +24  game executable name
  int32_t panelCount;         // +152
  SharedPanelStatus panels[kMaxSharedPanels];  // +156
  // Version 2
  wchar_t profile[64];        // +1436 active profile name ("" = default, config.ini)
  int32_t profilePinned;      // +1564 1 = chosen in the control app, 0 = picked by the game
  // Version 3
  volatile int32_t holdShow;  // +1568 written by the control app: 1 while "hold to show" is held
  // Version 4: the control app asks for a picture of a camera panel (crop editor). It writes the
  // section, then increments snapshotSeq; the layer saves <DataDir>\camera_snapshot.bmp.
  volatile int32_t snapshotSeq;   // +1572
  wchar_t snapshotSection[32];    // +1576
  // Version 5: steering wheel position, written by the control app (Raw Input) for camera crops
  // that turn with the wheel. The layer keeps a short history to match the camera's delay.
  volatile int64_t wheelTime;  // +1640 QueryPerformanceCounter time of the reading (0 = no wheel)
  volatile float wheelPos;     // +1648 -1..1 of the axis, 0 = centered
};
#pragma pack(pop)

static_assert(sizeof(SharedPanelStatus) == 80);
static_assert(offsetof(SharedBlock, panels) == 156);
static_assert(offsetof(SharedBlock, profile) == 1436);
static_assert(offsetof(SharedBlock, profilePinned) == 1564);
static_assert(offsetof(SharedBlock, holdShow) == 1568);
static_assert(offsetof(SharedBlock, snapshotSeq) == 1572);
static_assert(offsetof(SharedBlock, snapshotSection) == 1576);
static_assert(offsetof(SharedBlock, wheelTime) == 1640);
static_assert(offsetof(SharedBlock, wheelPos) == 1648);

}  // namespace wp
