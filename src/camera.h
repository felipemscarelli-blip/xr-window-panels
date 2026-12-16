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

#include "capture.h"

namespace wp {

struct CameraInfo {
  std::wstring name;  // friendly name, e.g. "EMEET SmartCam S600L"
  std::wstring link;  // symbolic link (unique per device)
};
std::vector<CameraInfo> ListCameras();  // needs MFStartup (done by CameraCapture and ListCameras itself)

// Shows a webcam through Media Foundation.
//
// A worker thread opens the camera on our own D3D11 device (same GPU as the consumer), decodes and
// converts every frame to BGRA on the GPU and copies it into a shared keyed-mutex texture. The render
// thread only opens that texture on the consumer device and notices new frames: it never waits for
// the camera. While another program uses the camera, the worker retries every few seconds.
class CameraCapture : public FrameSource {
 public:
  // name: case-insensitive part of the camera's name. width/height/fps: wanted format; the closest
  // one the camera offers is used.
  CameraCapture(ID3D11Device* consumerDevice, std::wstring name, UINT width, UINT height, int fps, int maxFps);
  ~CameraCapture() override;
  CameraCapture(const CameraCapture&) = delete;
  CameraCapture& operator=(const CameraCapture&) = delete;

  void SetMaxFps(int fps) override { m_maxFps = fps; }
  bool Update() override;
  uint64_t Updates() const { return m_updates; }  // times Update() found a new frame
  bool BeginRead() override;
  void EndRead() override;
  ID3D11Texture2D* Texture() const override { return m_consumerTex.Get(); }
  UINT Width() const override { return m_width; }
  UINT Height() const override { return m_height; }
  uint64_t Generation() const override { return m_generation; }
  bool IsCapturing() const override { return m_status == kStreaming && m_consumerTex; }
  int MeasuredFps() const override { return m_fps; }
  bool IsBusy() const override { return m_status == kBusy; }
  void RequestSnapshot(const std::wstring& path) override;
  int64_t FrameTime() const override { return m_frameTime.load(std::memory_order_acquire); }

 private:
  enum Status { kSearching = 0, kBusy = 1, kStreaming = 2 };
  enum RunResult { kNotFound, kInUse, kFailed, kStopped };

  void WorkerLoop(std::stop_token st);
  RunResult RunCamera(std::stop_token st);
  bool CreateOwnDevice();
  bool EnsureOwnTexture(UINT w, UINT h);
  void ReleaseOwnTexture();
  void ReleaseConsumerTexture();

  const std::wstring m_name;
  const UINT m_wantW, m_wantH;
  const int m_wantFps;
  std::atomic<int> m_maxFps;
  std::atomic<int> m_status{kSearching};
  std::atomic<int> m_fps{0};
  std::atomic<uint64_t> m_frameSeq{0};
  std::atomic<int64_t> m_frameTime{0};  // arrival of the frame in the shared texture (QPC)
  std::atomic<uint32_t> m_stopSeq{0};  // bumped when the camera stops streaming

  Microsoft::WRL::ComPtr<ID3D11Device> m_consumerDevice;

  // Worker thread only
  Microsoft::WRL::ComPtr<ID3D11Device> m_ownDevice;
  Microsoft::WRL::ComPtr<ID3D11DeviceContext> m_ownCtx;
  Microsoft::WRL::ComPtr<IUnknown> m_dxgiManager;  // IMFDXGIDeviceManager
  UINT m_managerToken = 0;
  Microsoft::WRL::ComPtr<ID3D11Texture2D> m_ownTex;
  Microsoft::WRL::ComPtr<IDXGIKeyedMutex> m_ownMutex;
  UINT m_ownW = 0, m_ownH = 0;
  Microsoft::WRL::ComPtr<ID3D11Texture2D> m_staging;  // snapshot readback

  // Render thread only
  Microsoft::WRL::ComPtr<ID3D11Texture2D> m_consumerTex;
  Microsoft::WRL::ComPtr<IDXGIKeyedMutex> m_consumerMutex;
  UINT m_width = 0, m_height = 0;
  uint64_t m_generation = 0;
  uint64_t m_seenSeq = 0;
  uint64_t m_updates = 0;
  uint32_t m_seenStop = 0;
  int64_t m_lastUpdate = 0;

  // Hand-off, guarded by m_mutex
  std::mutex m_mutex;
  std::condition_variable_any m_cv;
  HANDLE m_pendingHandle = nullptr;  // new shared texture for the render thread to open
  UINT m_pendingW = 0, m_pendingH = 0;
  uint32_t m_pendingStop = 0;  // m_stopSeq when the pending texture was made
  uint64_t m_pendingSeq = 0;   // m_frameSeq when the pending texture was made (still empty)
  std::atomic<bool> m_hasPending{false};
  std::wstring m_snapshotPath;  // requested snapshot ("" = none)
  std::atomic<bool> m_snapshotWanted{false};

  std::jthread m_worker;  // last member: stopped and joined first
};

// One panel's view of a camera. A camera can only be opened once, so panels that show different
// crops of it share one CameraCapture (with no frame limit) and each keeps its own pace.
class CameraView : public FrameSource {
 public:
  CameraView(std::shared_ptr<CameraCapture> camera, int maxFps) : m_camera(std::move(camera)), m_maxFps(maxFps) {}

  void SetMaxFps(int fps) override { m_maxFps = fps; }
  bool Update() override;
  bool BeginRead() override { return m_camera->BeginRead(); }
  void EndRead() override { m_camera->EndRead(); }
  ID3D11Texture2D* Texture() const override { return m_camera->Texture(); }
  UINT Width() const override { return m_camera->Width(); }
  UINT Height() const override { return m_camera->Height(); }
  uint64_t Generation() const override { return m_camera->Generation(); }
  bool IsCapturing() const override { return m_camera->IsCapturing(); }
  int MeasuredFps() const override { return m_camera->MeasuredFps(); }
  bool IsBusy() const override { return m_camera->IsBusy(); }
  void RequestSnapshot(const std::wstring& path) override { m_camera->RequestSnapshot(path); }
  int64_t FrameTime() const override { return m_camera->FrameTime(); }

 private:
  const std::shared_ptr<CameraCapture> m_camera;
  int m_maxFps;
  uint64_t m_seen = 0;
  int64_t m_next = 0;  // QPC time from which the next frame may be shown
};

}  // namespace wp
