#include "d3d12bridge.h"

#include <dxgi1_4.h>

#include "log.h"

using Microsoft::WRL::ComPtr;

namespace wp {

D3D12Bridge::~D3D12Bridge() {
  if (m_queue) WaitIdle();
  if (m_event) CloseHandle(m_event);
}

bool D3D12Bridge::Init(ID3D12Device* device, ID3D12CommandQueue* queue) {
  m_dev12 = device;
  m_queue = queue;

  // Our D3D11 device on the game's GPU (shared textures and fences need the same adapter).
  const LUID luid = device->GetAdapterLuid();
  ComPtr<IDXGIFactory4> factory;
  ComPtr<IDXGIAdapter1> adapter;
  if (FAILED(CreateDXGIFactory1(IID_PPV_ARGS(&factory))) ||
      FAILED(factory->EnumAdapterByLuid(luid, IID_PPV_ARGS(&adapter)))) {
    Log("D3D12: could not find the game's GPU");
    return false;
  }
  const D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
  ComPtr<ID3D11Device> dev;
  ComPtr<ID3D11DeviceContext> ctx;
  HRESULT hr = D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                 levels, _countof(levels), D3D11_SDK_VERSION, &dev, nullptr, &ctx);
  if (FAILED(hr)) {
    Log("D3D12: D3D11CreateDevice failed: 0x%08X", (unsigned)hr);
    return false;
  }
  if (FAILED(dev.As(&m_dev11)) || FAILED(ctx.As(&m_ctx11))) {
    Log("D3D12: ID3D11Device5 not available (Windows 10 1703 or later needed)");
    return false;
  }

  // Fence "blit": created in D3D11, opened in D3D12.
  HANDLE h = nullptr;
  hr = m_dev11->CreateFence(0, D3D11_FENCE_FLAG_SHARED, IID_PPV_ARGS(&m_blit11));
  if (SUCCEEDED(hr)) hr = m_blit11->CreateSharedHandle(nullptr, GENERIC_ALL, nullptr, &h);
  if (SUCCEEDED(hr)) hr = m_dev12->OpenSharedHandle(h, IID_PPV_ARGS(&m_blit12));
  if (h) CloseHandle(h), h = nullptr;
  if (FAILED(hr)) {
    Log("D3D12: shared fence (blit) failed: 0x%08X", (unsigned)hr);
    return false;
  }
  // Fence "copy": created in D3D12, opened in D3D11.
  hr = m_dev12->CreateFence(0, D3D12_FENCE_FLAG_SHARED, IID_PPV_ARGS(&m_copy12));
  if (SUCCEEDED(hr)) hr = m_dev12->CreateSharedHandle(m_copy12.Get(), nullptr, GENERIC_ALL, nullptr, &h);
  if (SUCCEEDED(hr)) hr = m_dev11->OpenSharedFence(h, IID_PPV_ARGS(&m_copy11));
  if (h) CloseHandle(h), h = nullptr;
  if (FAILED(hr)) {
    Log("D3D12: shared fence (copy) failed: 0x%08X", (unsigned)hr);
    return false;
  }

  const D3D12_COMMAND_LIST_TYPE type = queue->GetDesc().Type;
  for (auto& s : m_slots) {
    hr = m_dev12->CreateCommandAllocator(type, IID_PPV_ARGS(&s.alloc));
    if (SUCCEEDED(hr)) hr = m_dev12->CreateCommandList(0, type, s.alloc.Get(), nullptr, IID_PPV_ARGS(&s.list));
    if (SUCCEEDED(hr)) hr = s.list->Close();
    if (FAILED(hr)) {
      Log("D3D12: command list creation failed: 0x%08X", (unsigned)hr);
      return false;
    }
  }
  m_event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
  return m_event != nullptr;
}

bool D3D12Bridge::CreateTarget(Target& t, UINT width, UINT height, DXGI_FORMAT texFormat, DXGI_FORMAT rtvFormat) {
  ReleaseTarget(t);
  D3D11_TEXTURE2D_DESC td{};
  td.Width = width;
  td.Height = height;
  td.MipLevels = 1;
  td.ArraySize = 1;
  td.Format = texFormat;
  td.SampleDesc.Count = 1;
  td.Usage = D3D11_USAGE_DEFAULT;
  td.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
  td.MiscFlags = D3D11_RESOURCE_MISC_SHARED | D3D11_RESOURCE_MISC_SHARED_NTHANDLE;
  HRESULT hr = m_dev11->CreateTexture2D(&td, nullptr, &t.tex11);
  if (FAILED(hr)) {
    Log("D3D12: shared target %ux%u failed: 0x%08X", width, height, (unsigned)hr);
    return false;
  }
  D3D11_RENDER_TARGET_VIEW_DESC rd{};
  rd.Format = rtvFormat;
  rd.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
  hr = m_dev11->CreateRenderTargetView(t.tex11.Get(), &rd, &t.rtv);
  ComPtr<IDXGIResource1> res;
  HANDLE h = nullptr;
  if (SUCCEEDED(hr)) hr = t.tex11.As(&res);
  if (SUCCEEDED(hr)) hr = res->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, nullptr, &h);
  if (SUCCEEDED(hr)) hr = m_dev12->OpenSharedHandle(h, IID_PPV_ARGS(&t.tex12));
  if (h) CloseHandle(h);
  if (FAILED(hr)) {
    Log("D3D12: sharing the target with the game failed: 0x%08X", (unsigned)hr);
    t = Target{};
    return false;
  }
  t.width = width;
  t.height = height;
  t.lastCopy = 0;
  return true;
}

void D3D12Bridge::ReleaseTarget(Target& t) {
  if (t.tex12 && t.lastCopy) WaitCopy(t.lastCopy, 1000);
  t = Target{};
}

bool D3D12Bridge::CanSubmit() const {
  return m_slots[m_next].value <= m_copy12->GetCompletedValue();
}

void D3D12Bridge::BeginDraw(Target& t) {
  if (t.lastCopy) m_ctx11->Wait(m_copy11.Get(), t.lastCopy);
}

static D3D12_RESOURCE_BARRIER Transition(ID3D12Resource* r, D3D12_RESOURCE_STATES from, D3D12_RESOURCE_STATES to) {
  D3D12_RESOURCE_BARRIER b{};
  b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
  b.Transition.pResource = r;
  b.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
  b.Transition.StateBefore = from;
  b.Transition.StateAfter = to;
  return b;
}

bool D3D12Bridge::Submit(Target& t, ID3D12Resource* image) {
  Slot& s = m_slots[m_next];
  if (s.value > m_copy12->GetCompletedValue() || !t.tex12 || !image) return false;

  // D3D11 side: the blit is queued; signal and submit it now, the game's queue waits for it.
  ++m_blitValue;
  m_ctx11->Signal(m_blit11.Get(), m_blitValue);
  m_ctx11->Flush();

  if (FAILED(s.alloc->Reset()) || FAILED(s.list->Reset(s.alloc.Get(), nullptr))) return false;
  D3D12_RESOURCE_BARRIER before[] = {
      Transition(image, D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_COPY_DEST),
      Transition(t.tex12.Get(), D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE)};
  s.list->ResourceBarrier(2, before);
  s.list->CopyResource(image, t.tex12.Get());
  D3D12_RESOURCE_BARRIER after[] = {
      Transition(image, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_RENDER_TARGET),
      Transition(t.tex12.Get(), D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_COMMON)};
  s.list->ResourceBarrier(2, after);
  if (FAILED(s.list->Close())) return false;

  m_queue->Wait(m_blit12.Get(), m_blitValue);
  ID3D12CommandList* lists[] = {s.list.Get()};
  m_queue->ExecuteCommandLists(1, lists);
  ++m_copyValue;
  m_queue->Signal(m_copy12.Get(), m_copyValue);
  s.value = m_copyValue;
  t.lastCopy = m_copyValue;
  m_next = (m_next + 1) % kSlots;
  return true;
}

bool D3D12Bridge::WaitCopy(uint64_t value, DWORD timeoutMs) {
  if (!m_copy12 || m_copy12->GetCompletedValue() >= value) return true;
  if (FAILED(m_copy12->SetEventOnCompletion(value, m_event))) return false;
  if (WaitForSingleObject(m_event, timeoutMs) == WAIT_OBJECT_0) return true;
  Log("D3D12: GPU copy did not finish in %lu ms", timeoutMs);
  return false;
}

void D3D12Bridge::WaitIdle(DWORD timeoutMs) {
  WaitCopy(m_copyValue, timeoutMs);
}

}  // namespace wp
