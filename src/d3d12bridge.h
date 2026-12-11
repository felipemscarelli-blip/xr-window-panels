#pragma once
#include <windows.h>
#include <d3d11_4.h>
#include <d3d12.h>
#include <wrl/client.h>

#include <cstdint>

namespace wp {

// Draws panels for D3D12 games (OpenXR D3D12 swapchains) with our own D3D11 device.
//
//   D3D11 (ours)      blit the captured window into a shared texture, signal fence "blit"
//   game's D3D12 queue wait "blit", copy the shared texture into the swapchain image,
//                      signal fence "copy"
//
// The copy runs on the queue the game gave OpenXR, so the runtime sees it as part of the game's
// frame. Both fences are waited on by the GPU only: the render thread never blocks, except when a
// panel is torn down (it waits for that panel's last copy, at most a second).
class D3D12Bridge {
 public:
  struct Target {  // one per panel: the shared texture the blit writes
    Microsoft::WRL::ComPtr<ID3D11Texture2D> tex11;
    Microsoft::WRL::ComPtr<ID3D11RenderTargetView> rtv;
    Microsoft::WRL::ComPtr<ID3D12Resource> tex12;
    UINT width = 0, height = 0;
    uint64_t lastCopy = 0;  // "copy" fence value of the last copy that read it
  };

  ~D3D12Bridge();
  bool Init(ID3D12Device* device, ID3D12CommandQueue* queue);

  ID3D11Device1* Device11() const { return m_dev11.Get(); }
  ID3D11DeviceContext1* Context11() const { return m_ctx11.Get(); }

  // texFormat may be the TYPELESS form of rtvFormat (some drivers only share those).
  bool CreateTarget(Target& t, UINT width, UINT height, DXGI_FORMAT texFormat, DXGI_FORMAT rtvFormat);
  void ReleaseTarget(Target& t);  // waits for its last copy

  // A command list is free (check before acquiring a swapchain image).
  bool CanSubmit() const;
  // Before drawing into t.rtv: the GPU waits until the previous copy has read it.
  void BeginDraw(Target& t);
  // After drawing into t.rtv: copies it into image (in D3D12_RESOURCE_STATE_RENDER_TARGET, as
  // OpenXR hands out swapchain images) on the game's queue.
  bool Submit(Target& t, ID3D12Resource* image);
  // Waits (CPU) until every submitted copy finished. Teardown only.
  void WaitIdle(DWORD timeoutMs = 1000);

 private:
  bool WaitCopy(uint64_t value, DWORD timeoutMs);

  Microsoft::WRL::ComPtr<ID3D12Device> m_dev12;
  Microsoft::WRL::ComPtr<ID3D12CommandQueue> m_queue;
  Microsoft::WRL::ComPtr<ID3D11Device5> m_dev11;
  Microsoft::WRL::ComPtr<ID3D11DeviceContext4> m_ctx11;

  Microsoft::WRL::ComPtr<ID3D11Fence> m_blit11;  // signaled by D3D11, waited by the D3D12 queue
  Microsoft::WRL::ComPtr<ID3D12Fence> m_blit12;
  uint64_t m_blitValue = 0;
  Microsoft::WRL::ComPtr<ID3D12Fence> m_copy12;  // signaled by the D3D12 queue, waited by D3D11 / CPU
  Microsoft::WRL::ComPtr<ID3D11Fence> m_copy11;
  uint64_t m_copyValue = 0;

  struct Slot {
    Microsoft::WRL::ComPtr<ID3D12CommandAllocator> alloc;
    Microsoft::WRL::ComPtr<ID3D12GraphicsCommandList> list;
    uint64_t value = 0;  // "copy" fence value when its commands are done
  };
  static constexpr int kSlots = 8;
  Slot m_slots[kSlots];
  int m_next = 0;
  HANDLE m_event = nullptr;
};

}  // namespace wp
