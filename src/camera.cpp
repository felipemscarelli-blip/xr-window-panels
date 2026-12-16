#include "camera.h"

#include <d3d11_4.h>
#include <mfapi.h>
#include <mferror.h>
#include <mfidl.h>
#include <mfreadwrite.h>

#include <algorithm>
#include <cmath>
#include <cwctype>

#include "log.h"

using Microsoft::WRL::ComPtr;

namespace wp {

static int64_t CamQpcFreq() {
  static const int64_t f = [] {
    LARGE_INTEGER v;
    QueryPerformanceFrequency(&v);
    return v.QuadPart;
  }();
  return f;
}
static int64_t CamNow() {
  LARGE_INTEGER v;
  QueryPerformanceCounter(&v);
  return v.QuadPart;
}

static std::wstring Lower(std::wstring s) {
  for (auto& c : s) c = (wchar_t)std::towlower(c);
  return s;
}

// MFStartup is reference counted: every user starts and shuts it down once.
struct MfScope {
  bool ok;
  MfScope() : ok(SUCCEEDED(MFStartup(MF_VERSION, MFSTARTUP_LITE))) {}
  ~MfScope() {
    if (ok) MFShutdown();
  }
};

static std::vector<ComPtr<IMFActivate>> EnumerateActivates(std::vector<CameraInfo>* infos) {
  std::vector<ComPtr<IMFActivate>> out;
  ComPtr<IMFAttributes> a;
  if (FAILED(MFCreateAttributes(&a, 1))) return out;
  a->SetGUID(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE, MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_GUID);
  IMFActivate** devs = nullptr;
  UINT32 count = 0;
  if (FAILED(MFEnumDeviceSources(a.Get(), &devs, &count))) return out;
  for (UINT32 i = 0; i < count; ++i) {
    CameraInfo info;
    WCHAR* s = nullptr;
    UINT32 len = 0;
    if (SUCCEEDED(devs[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_FRIENDLY_NAME, &s, &len))) {
      info.name = s;
      CoTaskMemFree(s);
    }
    if (SUCCEEDED(devs[i]->GetAllocatedString(MF_DEVSOURCE_ATTRIBUTE_SOURCE_TYPE_VIDCAP_SYMBOLIC_LINK, &s, &len))) {
      info.link = s;
      CoTaskMemFree(s);
    }
    ComPtr<IMFActivate> act;
    act.Attach(devs[i]);
    out.push_back(act);
    if (infos) infos->push_back(info);
  }
  CoTaskMemFree(devs);
  return out;
}

std::vector<CameraInfo> ListCameras() {
  MfScope mf;
  std::vector<CameraInfo> infos;
  EnumerateActivates(&infos);
  return infos;
}

// Asynchronous reads: a synchronous ReadSample can block forever once the camera is shut down,
// asynchronous ones can always be abandoned (stop requests are checked every 100 ms).
class ReaderCallback : public IMFSourceReaderCallback {
 public:
  ReaderCallback() {
    m_sampleEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    m_flushEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
  }
  STDMETHODIMP QueryInterface(REFIID iid, void** out) override {
    if (iid == __uuidof(IUnknown) || iid == __uuidof(IMFSourceReaderCallback)) {
      *out = static_cast<IMFSourceReaderCallback*>(this);
      AddRef();
      return S_OK;
    }
    *out = nullptr;
    return E_NOINTERFACE;
  }
  STDMETHODIMP_(ULONG) AddRef() override { return ++m_ref; }
  STDMETHODIMP_(ULONG) Release() override {
    ULONG r = --m_ref;
    if (r == 0) delete this;
    return r;
  }
  STDMETHODIMP OnReadSample(HRESULT hr, DWORD, DWORD flags, LONGLONG, IMFSample* sample) override {
    {
      std::lock_guard lock(m_mutex);
      m_hr = hr;
      m_flags = flags;
      m_sample = sample;
    }
    SetEvent(m_sampleEvent);
    return S_OK;
  }
  STDMETHODIMP OnFlush(DWORD) override {
    SetEvent(m_flushEvent);
    return S_OK;
  }
  STDMETHODIMP OnEvent(DWORD, IMFMediaEvent*) override { return S_OK; }

  // Waits up to timeoutMs for the result of the last ReadSample.
  bool Wait(DWORD timeoutMs, HRESULT& hr, DWORD& flags, ComPtr<IMFSample>& sample) {
    if (WaitForSingleObject(m_sampleEvent, timeoutMs) != WAIT_OBJECT_0) return false;
    std::lock_guard lock(m_mutex);
    hr = m_hr;
    flags = m_flags;
    sample = std::move(m_sample);
    return true;
  }
  bool WaitFlush(DWORD timeoutMs) { return WaitForSingleObject(m_flushEvent, timeoutMs) == WAIT_OBJECT_0; }

 private:
  ~ReaderCallback() {
    CloseHandle(m_sampleEvent);
    CloseHandle(m_flushEvent);
  }
  std::atomic<ULONG> m_ref{1};
  std::mutex m_mutex;
  HRESULT m_hr = S_OK;
  DWORD m_flags = 0;
  ComPtr<IMFSample> m_sample;
  HANDLE m_sampleEvent, m_flushEvent;
};

// Top-down 32-bit BMP, written to a temp file and moved over the target so readers never see half a file.
static bool WriteSnapshotBmp(const std::wstring& path, const uint8_t* data, UINT pitch, UINT w, UINT h) {
  BITMAPFILEHEADER fh{};
  BITMAPINFOHEADER ih{};
  ih.biSize = sizeof(ih);
  ih.biWidth = (LONG)w;
  ih.biHeight = -(LONG)h;
  ih.biPlanes = 1;
  ih.biBitCount = 32;
  ih.biCompression = BI_RGB;
  fh.bfType = 0x4D42;
  fh.bfOffBits = sizeof(fh) + sizeof(ih);
  fh.bfSize = fh.bfOffBits + w * h * 4;
  const std::wstring tmp = path + L".tmp";
  FILE* f = nullptr;
  if (_wfopen_s(&f, tmp.c_str(), L"wb") != 0 || !f) return false;
  fwrite(&fh, sizeof(fh), 1, f);
  fwrite(&ih, sizeof(ih), 1, f);
  std::vector<uint8_t> row(w * 4);
  for (UINT y = 0; y < h; ++y) {
    memcpy(row.data(), data + (size_t)y * pitch, w * 4);
    for (UINT x = 0; x < w; ++x) row[x * 4 + 3] = 255;  // opaque
    fwrite(row.data(), 4, w, f);
  }
  fclose(f);
  return MoveFileExW(tmp.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING) != 0;
}

void CameraCapture::RequestSnapshot(const std::wstring& path) {
  std::lock_guard lock(m_mutex);
  m_snapshotPath = path;
  m_snapshotWanted = true;
}

CameraCapture::CameraCapture(ID3D11Device* consumerDevice, std::wstring name, UINT width, UINT height, int fps,
                             int maxFps)
    : m_name(std::move(name)),
      m_wantW(width ? width : 1280),
      m_wantH(height ? height : 720),
      m_wantFps(fps > 0 ? fps : 60),
      m_maxFps(maxFps),
      m_consumerDevice(consumerDevice) {
  m_worker = std::jthread([this](std::stop_token st) { WorkerLoop(st); });
}

CameraCapture::~CameraCapture() {
  m_worker.request_stop();  // the worker checks it at least every 100 ms
  m_cv.notify_all();
  if (m_worker.joinable()) m_worker.join();
  if (m_pendingHandle) CloseHandle(m_pendingHandle);
}

bool CameraCapture::CreateOwnDevice() {
  if (m_ownDevice) return true;
  ComPtr<IDXGIDevice> consumerDxgi;
  ComPtr<IDXGIAdapter> adapter;
  if (FAILED(m_consumerDevice.As(&consumerDxgi)) || FAILED(consumerDxgi->GetAdapter(&adapter))) {
    Log("Camera: could not get the game's GPU");
    return false;
  }
  const D3D_FEATURE_LEVEL levels[] = {D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_11_0};
  ComPtr<ID3D11Device> dev;
  ComPtr<ID3D11DeviceContext> ctx;
  HRESULT hr = D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
                                 D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT, levels,
                                 _countof(levels), D3D11_SDK_VERSION, &dev, nullptr, &ctx);
  if (FAILED(hr)) {
    Log("Camera: D3D11CreateDevice failed: 0x%08X", (unsigned)hr);
    return false;
  }
  // Media Foundation uses the device from its own threads too.
  ComPtr<ID3D10Multithread> mt;
  if (SUCCEEDED(dev.As(&mt))) mt->SetMultithreadProtected(TRUE);
  ComPtr<IDXGIDevice> dxgi;
  if (SUCCEEDED(dev.As(&dxgi))) dxgi->SetGPUThreadPriority(-1);  // low priority compared to the game

  ComPtr<IMFDXGIDeviceManager> mgr;
  hr = MFCreateDXGIDeviceManager(&m_managerToken, &mgr);
  if (SUCCEEDED(hr)) hr = mgr->ResetDevice(dev.Get(), m_managerToken);
  if (FAILED(hr)) {
    Log("Camera: DXGI device manager failed: 0x%08X", (unsigned)hr);
    return false;
  }
  m_dxgiManager = mgr;
  m_ownDevice = dev;
  m_ownCtx = ctx;
  return true;
}

void CameraCapture::ReleaseOwnTexture() {
  m_ownTex.Reset();
  m_ownMutex.Reset();
  m_ownW = m_ownH = 0;
}

bool CameraCapture::EnsureOwnTexture(UINT w, UINT h) {
  if (m_ownTex && w == m_ownW && h == m_ownH) return true;
  ReleaseOwnTexture();
  D3D11_TEXTURE2D_DESC d{};
  d.Width = w;
  d.Height = h;
  d.MipLevels = 1;
  d.ArraySize = 1;
  d.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
  d.SampleDesc.Count = 1;
  d.Usage = D3D11_USAGE_DEFAULT;
  d.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
  d.MiscFlags = D3D11_RESOURCE_MISC_SHARED_NTHANDLE | D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX;
  HRESULT hr = m_ownDevice->CreateTexture2D(&d, nullptr, &m_ownTex);
  ComPtr<IDXGIResource1> res;
  HANDLE handle = nullptr;
  if (SUCCEEDED(hr)) hr = m_ownTex.As(&m_ownMutex);
  if (SUCCEEDED(hr)) hr = m_ownTex.As(&res);
  if (SUCCEEDED(hr))
    hr = res->CreateSharedHandle(nullptr, DXGI_SHARED_RESOURCE_READ | DXGI_SHARED_RESOURCE_WRITE, nullptr, &handle);
  if (FAILED(hr)) {
    Log("Camera: shared texture failed: 0x%08X", (unsigned)hr);
    ReleaseOwnTexture();
    return false;
  }
  m_ownW = w;
  m_ownH = h;
  std::lock_guard lock(m_mutex);
  if (m_pendingHandle) CloseHandle(m_pendingHandle);  // the render thread never opened the previous one
  m_pendingHandle = handle;
  m_pendingW = w;
  m_pendingH = h;
  m_pendingStop = m_stopSeq;
  m_pendingSeq = m_frameSeq;
  m_hasPending = true;
  return true;
}

namespace {
struct NativeFormat {
  DWORD index;
  GUID subtype;
  UINT32 w, h;
  double fps;
};

int SubtypeRank(const GUID& g) {
  if (g == MFVideoFormat_NV12) return 0;  // uncompressed, converted on the GPU
  if (g == MFVideoFormat_YUY2) return 1;
  if (g == MFVideoFormat_MJPG) return 2;  // needs a JPEG decoder
  if (g == MFVideoFormat_RGB32 || g == MFVideoFormat_ARGB32) return 1;
  return 9;
}

const char* SubtypeName(const GUID& g) {
  if (g == MFVideoFormat_NV12) return "NV12";
  if (g == MFVideoFormat_YUY2) return "YUY2";
  if (g == MFVideoFormat_MJPG) return "MJPG";
  if (g == MFVideoFormat_RGB32) return "RGB32";
  if (g == MFVideoFormat_ARGB32) return "ARGB32";
  return "other";
}
}  // namespace

CameraCapture::RunResult CameraCapture::RunCamera(std::stop_token st) {
  if (!CreateOwnDevice()) return kFailed;

  std::vector<CameraInfo> infos;
  auto acts = EnumerateActivates(&infos);
  int pick = -1;
  const std::wstring want = Lower(m_name);
  for (size_t i = 0; i < infos.size() && pick < 0; ++i)
    if (Lower(infos[i].name) == want) pick = (int)i;
  for (size_t i = 0; i < infos.size() && pick < 0; ++i)
    if (!want.empty() && Lower(infos[i].name).find(want) != std::wstring::npos) pick = (int)i;
  if (pick < 0) return kNotFound;

  IMFActivate* act = acts[pick].Get();
  ComPtr<IMFMediaSource> source;
  HRESULT hr = act->ActivateObject(IID_PPV_ARGS(&source));
  if (FAILED(hr)) {
    Log("Camera \"%s\": open failed: 0x%08X", Narrow(infos[pick].name).c_str(), (unsigned)hr);
    return hr == MF_E_HW_MFT_FAILED_START_STREAMING ? kInUse : kFailed;
  }
  auto closeSource = [&] {
    source->Shutdown();
    act->ShutdownObject();
  };

  ComPtr<ReaderCallback> callback;
  callback.Attach(new ReaderCallback);
  ComPtr<IMFAttributes> ra;
  MFCreateAttributes(&ra, 5);
  ra->SetUnknown(MF_SOURCE_READER_ASYNC_CALLBACK, callback.Get());
  ra->SetUnknown(MF_SOURCE_READER_D3D_MANAGER, m_dxgiManager.Get());
  ra->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE);
  ra->SetUINT32(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, TRUE);
  ra->SetUINT32(MF_LOW_LATENCY, TRUE);
  ComPtr<IMFSourceReader> reader;
  hr = MFCreateSourceReaderFromMediaSource(source.Get(), ra.Get(), &reader);
  if (FAILED(hr)) {
    Log("Camera: source reader failed: 0x%08X", (unsigned)hr);
    closeSource();
    return kFailed;
  }

  // Closest native format: size first (exact, else nearest area), then fps, then cheapest decode.
  std::vector<NativeFormat> fmts;
  for (DWORD i = 0;; ++i) {
    ComPtr<IMFMediaType> t;
    if (FAILED(reader->GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, i, &t))) break;
    NativeFormat f{i};
    t->GetGUID(MF_MT_SUBTYPE, &f.subtype);
    MFGetAttributeSize(t.Get(), MF_MT_FRAME_SIZE, &f.w, &f.h);
    UINT32 n = 0, d = 1;
    MFGetAttributeRatio(t.Get(), MF_MT_FRAME_RATE, &n, &d);
    f.fps = d ? (double)n / d : 0;
    if (SubtypeRank(f.subtype) < 9 && f.w && f.h) fmts.push_back(f);
  }
  const NativeFormat* best = nullptr;
  auto score = [&](const NativeFormat& f) {
    double area = std::fabs(std::log((double)f.w * f.h / ((double)m_wantW * m_wantH)));
    double fps = std::fabs(f.fps - m_wantFps) / 60.0;
    return area * 10 + fps + SubtypeRank(f.subtype) * 0.01;
  };
  for (auto& f : fmts)
    if (!best || score(f) < score(*best)) best = &f;
  if (!best) {
    Log("Camera \"%s\": no usable video format", Narrow(infos[pick].name).c_str());
    closeSource();
    return kFailed;
  }
  ComPtr<IMFMediaType> nt;
  reader->GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, best->index, &nt);
  hr = reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, nt.Get());
  ComPtr<IMFMediaType> ot;
  if (SUCCEEDED(hr)) hr = MFCreateMediaType(&ot);
  if (SUCCEEDED(hr)) {
    ot->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    ot->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_ARGB32);
    MFSetAttributeSize(ot.Get(), MF_MT_FRAME_SIZE, best->w, best->h);
    hr = reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, ot.Get());
    if (FAILED(hr)) {
      ot->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
      hr = reader->SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, nullptr, ot.Get());
    }
  }
  if (FAILED(hr)) {
    Log("Camera: BGRA conversion not available: 0x%08X", (unsigned)hr);
    closeSource();
    return kFailed;
  }
  Log("Camera \"%s\": %s %ux%u@%.0f", Narrow(infos[pick].name).c_str(), SubtypeName(best->subtype), best->w,
      best->h, best->fps);

  RunResult result = kFailed;
  bool streaming = false;
  int64_t fpsStart = CamNow();
  int fpsCount = 0;
  int64_t lastFrame = CamNow();
  bool requested = false;
  while (!st.stop_requested()) {
    if (!requested) {
      hr = reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, nullptr, nullptr, nullptr, nullptr);
      if (FAILED(hr)) {
        Log("Camera: read request failed: 0x%08X", (unsigned)hr);
        break;
      }
      requested = true;
    }
    DWORD flags = 0;
    ComPtr<IMFSample> sample;
    if (!callback->Wait(100, hr, flags, sample)) {
      if (CamNow() - lastFrame > CamQpcFreq() * 5) {  // no frame for 5 s: camera stalled, reopen it
        Log("Camera: no frames for 5 s - reopening");
        break;
      }
      continue;
    }
    requested = false;
    if (st.stop_requested()) break;
    if (FAILED(hr)) {
      if (hr == MF_E_HW_MFT_FAILED_START_STREAMING) {
        result = kInUse;
      } else {
        Log("Camera: read failed: 0x%08X", (unsigned)hr);
      }
      break;
    }
    if (flags & (MF_SOURCE_READERF_ERROR | MF_SOURCE_READERF_ENDOFSTREAM)) {
      Log("Camera: stream ended (flags 0x%X)", (unsigned)flags);
      break;
    }
    if (!sample) continue;
    lastFrame = CamNow();

    ComPtr<IMFMediaBuffer> buf;
    if (FAILED(sample->GetBufferByIndex(0, &buf))) continue;
    ComPtr<IMFDXGIBuffer> dxgiBuf;
    ComPtr<ID3D11Texture2D> tex;
    UINT sub = 0;
    UINT w = best->w, h = best->h;
    if (SUCCEEDED(buf.As(&dxgiBuf)) && SUCCEEDED(dxgiBuf->GetResource(IID_PPV_ARGS(&tex)))) {
      dxgiBuf->GetSubresourceIndex(&sub);
      D3D11_TEXTURE2D_DESC td;
      tex->GetDesc(&td);
      w = td.Width;
      h = td.Height;
    }
    if (!EnsureOwnTexture(w, h)) break;
    const int64_t arrived = CamNow();
    if (m_ownMutex->AcquireSync(0, 50) != S_OK) continue;  // render thread is reading: drop this frame
    if (tex) {
      D3D11_BOX box{0, 0, 0, w, h, 1};
      m_ownCtx->CopySubresourceRegion(m_ownTex.Get(), 0, 0, 0, 0, tex.Get(), sub, &box);
    } else {
      // Driver without GPU output: frames come in system memory (same BGRA layout).
      BYTE* data = nullptr;
      DWORD len = 0;
      if (SUCCEEDED(buf->Lock(&data, nullptr, &len))) {
        if (len >= w * h * 4) m_ownCtx->UpdateSubresource(m_ownTex.Get(), 0, nullptr, data, w * 4, 0);
        buf->Unlock();
      }
    }
    bool snap = false;
    if (m_snapshotWanted.load(std::memory_order_relaxed)) {
      D3D11_TEXTURE2D_DESC sd{};
      if (m_staging) m_staging->GetDesc(&sd);
      if (!m_staging || sd.Width != w || sd.Height != h) {
        m_staging.Reset();
        sd = {};
        sd.Width = w;
        sd.Height = h;
        sd.MipLevels = 1;
        sd.ArraySize = 1;
        sd.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        sd.SampleDesc.Count = 1;
        sd.Usage = D3D11_USAGE_STAGING;
        sd.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
        m_ownDevice->CreateTexture2D(&sd, nullptr, &m_staging);
      }
      if (m_staging) {
        m_ownCtx->CopyResource(m_staging.Get(), m_ownTex.Get());
        snap = true;
      }
    }
    m_frameTime.store(arrived, std::memory_order_release);  // set while holding the texture: matches its content
    m_ownMutex->ReleaseSync(0);
    m_ownCtx->Flush();
    if (snap) {
      std::wstring path;
      {
        std::lock_guard lock(m_mutex);
        path = m_snapshotPath;
        m_snapshotWanted = false;
      }
      D3D11_MAPPED_SUBRESOURCE map;
      if (!path.empty() && SUCCEEDED(m_ownCtx->Map(m_staging.Get(), 0, D3D11_MAP_READ, 0, &map))) {
        if (!WriteSnapshotBmp(path, (const uint8_t*)map.pData, map.RowPitch, w, h))
          Log("Camera: could not write %s", Narrow(path).c_str());
        m_ownCtx->Unmap(m_staging.Get(), 0);
      }
    }
    if (!streaming) {
      Log("Camera: first frame %ux%u (%s)", w, h, tex ? "GPU" : "system memory");
      streaming = true;
      m_status = kStreaming;
    }
    m_frameSeq.fetch_add(1, std::memory_order_release);
    ++fpsCount;
    const int64_t now = CamNow();
    if (now - fpsStart >= CamQpcFreq()) {
      m_fps = fpsCount;
      fpsCount = 0;
      fpsStart = now;
    }
  }
  m_fps = 0;
  if (st.stop_requested()) result = kStopped;
  m_stopSeq.fetch_add(1, std::memory_order_release);
  // Cancel the outstanding read before releasing the reader.
  if (SUCCEEDED(reader->Flush(MF_SOURCE_READER_ALL_STREAMS))) callback->WaitFlush(1000);
  reader.Reset();
  closeSource();
  ReleaseOwnTexture();
  m_staging.Reset();
  return result;
}

void CameraCapture::WorkerLoop(std::stop_token st) {
  SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
  const bool com = SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED));
  {
    MfScope mf;
    RunResult last = kStopped;
    while (!st.stop_requested() && mf.ok) {
      RunResult r = RunCamera(st);
      if (st.stop_requested() || r == kStopped) break;
      m_status = r == kInUse ? kBusy : kSearching;
      if (r != last) {
        if (r == kNotFound) Log("Camera \"%s\" not found yet", Narrow(m_name).c_str());
        if (r == kInUse) Log("Camera \"%s\" is in use by another program - retrying", Narrow(m_name).c_str());
      }
      last = r;
      std::unique_lock lock(m_mutex);
      m_cv.wait_for(lock, st, std::chrono::seconds(r == kInUse ? 3 : 2), [] { return false; });
    }
    m_ownCtx.Reset();
    m_dxgiManager.Reset();
    m_ownDevice.Reset();
  }
  if (com) CoUninitialize();
}

void CameraCapture::ReleaseConsumerTexture() {
  m_consumerTex.Reset();
  m_consumerMutex.Reset();
  m_width = m_height = 0;
  ++m_generation;
}

bool CameraCapture::Update() {
  // Adopt a new shared texture from the worker (never wait for it).
  if (m_hasPending.load(std::memory_order_acquire)) {
    std::unique_lock lock(m_mutex, std::try_to_lock);
    if (lock.owns_lock() && m_pendingHandle) {
      HANDLE h = m_pendingHandle;
      UINT w = m_pendingW, hh = m_pendingH;
      const uint32_t stop = m_pendingStop;
      const uint64_t seq0 = m_pendingSeq;
      m_pendingHandle = nullptr;
      m_hasPending = false;
      lock.unlock();
      ReleaseConsumerTexture();
      ComPtr<ID3D11Device1> dev1;
      HRESULT hr = m_consumerDevice.As(&dev1);
      if (SUCCEEDED(hr)) hr = dev1->OpenSharedResource1(h, IID_PPV_ARGS(&m_consumerTex));
      CloseHandle(h);
      if (SUCCEEDED(hr)) hr = m_consumerTex.As(&m_consumerMutex);
      if (FAILED(hr)) {
        Log("Camera: opening the shared texture failed: 0x%08X", (unsigned)hr);
        ReleaseConsumerTexture();
        return false;
      }
      m_width = w;
      m_height = hh;
      m_seenStop = stop;
      m_seenSeq = seq0;  // the next frame copied into it is the first one shown
    }
  }
  // Camera stopped (unplugged, taken by another program): nothing to show.
  const uint32_t stop = m_stopSeq.load(std::memory_order_acquire);
  if (stop != m_seenStop) {
    m_seenStop = stop;
    if (m_consumerTex) ReleaseConsumerTexture();
    return false;
  }
  if (!m_consumerTex) return false;

  const uint64_t seq = m_frameSeq.load(std::memory_order_acquire);
  if (seq == m_seenSeq) return false;
  const int64_t now = CamNow();
  const int fps = m_maxFps.load(std::memory_order_relaxed);
  if (fps > 0 && m_lastUpdate != 0 && now - m_lastUpdate < CamQpcFreq() / fps) return false;
  m_seenSeq = seq;
  m_lastUpdate = now;
  ++m_updates;
  return true;
}

bool CameraView::Update() {
  m_camera->Update();  // whichever panel comes first picks up the new frame
  if (!m_camera->Texture() || m_camera->Updates() == m_seen) return false;
  // The game asks at its own rate, so frames are seen a little early or late: keep the pace on
  // average (a strict minimum gap would drop every other frame of a 60 fps camera at a 60 limit).
  if (m_maxFps > 0) {
    const int64_t now = CamNow(), period = CamQpcFreq() / m_maxFps;
    if (now < m_next) return false;
    m_next = std::max(m_next, now - period) + period;
  }
  m_seen = m_camera->Updates();
  return true;
}

bool CameraCapture::BeginRead() { return m_consumerMutex && m_consumerMutex->AcquireSync(0, 0) == S_OK; }

void CameraCapture::EndRead() {
  if (m_consumerMutex) m_consumerMutex->ReleaseSync(0);
}

}  // namespace wp
