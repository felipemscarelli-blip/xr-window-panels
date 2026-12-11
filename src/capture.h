#pragma once
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace wp {

struct WindowInfo {
  HWND hwnd;
  std::wstring title;
  std::wstring process;  // executable file name, e.g. chrome.exe
};
std::vector<WindowInfo> ListWindows();
// Window kinds for apps with several windows of the same name (e.g. a settings window and an
// overlay). Overlay = no title bar, or always on top.
enum WindowKind { kAnyWindow = 0, kOverlayWindow = 1, kNormalWindow = 2 };
bool IsOverlayWindow(HWND h);
// Largest non-minimized window matching all filters (empty filter / kAnyWindow = any).
HWND FindWindowMatch(const std::wstring& titleSubstring, const std::wstring& processName,
                     int kind = kAnyWindow);

struct MonitorInfo {
  HMONITOR handle;
  std::wstring device;  // e.g. \\.\DISPLAY1
  RECT rect;
  bool primary;
};
std::vector<MonitorInfo> ListMonitors();
// Monitor by device name (case-insensitive), or nullptr.
HMONITOR FindMonitor(const std::wstring& device);

// Anything a panel can show: a window, a monitor or a camera. All methods except the destructor
// are called on the render thread and never block.
class FrameSource {
 public:
  virtual ~FrameSource() = default;
  virtual void SetMaxFps(int fps) = 0;
  // Returns true when Texture() received new content.
  virtual bool Update() = 0;
  // Lock the shared texture for the consumer device (non-blocking).
  virtual bool BeginRead() = 0;
  virtual void EndRead() = 0;
  virtual ID3D11Texture2D* Texture() const = 0;  // nullptr while there is nothing to show
  virtual UINT Width() const = 0;
  virtual UINT Height() const = 0;
  virtual uint64_t Generation() const = 0;  // changes when Texture() is a different texture
  virtual bool IsCapturing() const = 0;
  virtual int MeasuredFps() const = 0;
  virtual bool IsBusy() const { return false; }  // device in use by another program (cameras)
  // Saves the next frame as a 32-bit BMP (cameras; written off the render thread).
  virtual void RequestSnapshot(const std::wstring& path) { (void)path; }
  // QueryPerformanceCounter time the frame now in Texture() arrived (cameras; 0 = unknown).
  // Valid between BeginRead and EndRead.
  virtual int64_t FrameTime() const { return 0; }
};

// Captures one desktop window with Windows.Graphics.Capture.
//
// Performance design (the render thread must never stall):
//  * Window search, D3D device creation and capture-session startup run on a private
//    worker thread. The render thread only adopts a ready session.
//  * Capture uses its own D3D11 device (same GPU); frames are copied into a shared
//    keyed-mutex texture opened on the game's device. Mutex waits use timeout 0.
//  * Copies are rate-limited by maxFps; only new content triggers work.
class WindowCapture : public FrameSource {
 public:
  WindowCapture(ID3D11Device* consumerDevice, std::wstring titleSubstring, std::wstring processName,
                int maxFps, bool showCursor = false, int windowKind = kAnyWindow,
                std::wstring monitor = L"");  // monitor device name: capture that monitor instead of a window
  ~WindowCapture() override;
  WindowCapture(const WindowCapture&) = delete;
  WindowCapture& operator=(const WindowCapture&) = delete;

  void SetMaxFps(int fps) override;
  bool Update() override;
  bool BeginRead() override;
  void EndRead() override;
  ID3D11Texture2D* Texture() const override { return m_consumerTex.Get(); }  // nullptr when no window
  UINT Width() const override { return m_width; }
  UINT Height() const override { return m_height; }
  uint64_t Generation() const override { return m_generation; }
  bool IsCapturing() const override { return m_active; }
  int MeasuredFps() const override { return m_fps; }

 private:
  void WorkerLoop(std::stop_token st);
  bool CreateOwnDevice();
  void RequestStart();
  void CloseActive();
  bool EnsureSharedTexture(UINT w, UINT h);
  void ReleaseTextures();

  struct Impl;
  std::unique_ptr<Impl> m;

  const std::wstring m_title;
  const std::wstring m_process;
  std::atomic<int> m_maxFps;
  const bool m_showCursor;
  const int m_kind;
  const std::wstring m_monitor;

  Microsoft::WRL::ComPtr<ID3D11Device> m_consumerDevice;
  Microsoft::WRL::ComPtr<ID3D11Device> m_ownDevice;
  Microsoft::WRL::ComPtr<ID3D11DeviceContext> m_ownCtx;

  // Render-thread state
  bool m_active = false;
  HWND m_hwnd = nullptr;
  HMONITOR m_hmon = nullptr;
  int64_t m_lastCopy = 0, m_nextWindowCheck = 0, m_fpsWindowStart = 0;
  int m_fpsCount = 0, m_fps = 0;
  Microsoft::WRL::ComPtr<ID3D11Texture2D> m_ownTex;
  Microsoft::WRL::ComPtr<IDXGIKeyedMutex> m_ownMutex;
  Microsoft::WRL::ComPtr<ID3D11Texture2D> m_consumerTex;
  Microsoft::WRL::ComPtr<IDXGIKeyedMutex> m_consumerMutex;
  UINT m_width = 0, m_height = 0;
  uint64_t m_generation = 0;

  // Worker hand-off
  std::mutex m_mutex;
  std::condition_variable_any m_cv;
  bool m_needStart = true;            // guarded by m_mutex
  std::atomic<bool> m_hasPending{false};

  std::jthread m_worker;  // last member: stopped and joined first
};

}  // namespace wp
