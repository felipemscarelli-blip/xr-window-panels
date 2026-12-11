// Desktop test for the capture path used by the layer.
//
//   capture_test --list                      list capturable windows
//   capture_test "<title part>" [out.bmp] [--chroma #RRGGBB] [--alpha]   (--alpha keeps window transparency)
//   capture_test "<title part>" out.bmp --d3d12   same, through the D3D12 path used for D3D12 games
//   capture_test --cameras                   list cameras
//   capture_test --camera "<name part>" [out.bmp] [--size 1280x720] [--fps 60] [--crop l,t,r,b] [--mirror] [--flip] [--quick]
//                                            [--snapshot pic.bmp]   also saves a picture as the layer does
//                                            [--mask "x,y;x,y;..."] [--feather px]   polygon crop (0..1), outside transparent
//                                            [--wheel deg] [--pivot x,y]   the polygon turned with the wheel, as the layer does
//                                            a webcam through the layer's camera path (crop in percent)
//
// Uses a separate "consumer" D3D11 device (like the game's), so it exercises the
// shared-texture handoff and the blit shader, then writes the result to a BMP.

#include <windows.h>
#include <d3d11.h>
#include <d3d12.h>
#include <wrl/client.h>

#include <algorithm>
#include <cstdio>
#include <memory>
#include <string>
#include <vector>

#include "crop.h"
#include "blitter.h"
#include "camera.h"
#include "capture.h"
#include "config.h"
#include "d3d12bridge.h"
#include "log.h"

using Microsoft::WRL::ComPtr;
using namespace wp;

static bool WriteBmp(const std::wstring& path, const uint8_t* data, UINT pitch, UINT w, UINT h) {
  BITMAPFILEHEADER fh{};
  BITMAPINFOHEADER ih{};
  ih.biSize = sizeof(ih);
  ih.biWidth = (LONG)w;
  ih.biHeight = -(LONG)h;  // top-down
  ih.biPlanes = 1;
  ih.biBitCount = 32;
  ih.biCompression = BI_RGB;
  fh.bfType = 0x4D42;
  fh.bfOffBits = sizeof(fh) + sizeof(ih);
  fh.bfSize = fh.bfOffBits + w * h * 4;
  FILE* f = nullptr;
  if (_wfopen_s(&f, path.c_str(), L"wb") != 0 || !f) return false;
  fwrite(&fh, sizeof(fh), 1, f);
  fwrite(&ih, sizeof(ih), 1, f);
  for (UINT y = 0; y < h; ++y) fwrite(data + (size_t)y * pitch, 4, w, f);
  fclose(f);
  return true;
}

// The layer's D3D12 path: our D3D11 device draws into a shared texture, a D3D12 queue copies it
// into a D3D12 "swapchain image" (kept in RENDER_TARGET state, as OpenXR does), then we read it back.
static int RunD3D12(const std::wstring& title, const std::wstring& out, BlitParams bp, int kind, const std::wstring& monitor) {
  ComPtr<ID3D12Device> dev12;
  if (FAILED(D3D12CreateDevice(nullptr, D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&dev12)))) {
    printf("FAIL: D3D12CreateDevice\n");
    return 1;
  }
  D3D12_COMMAND_QUEUE_DESC qd{};
  qd.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
  ComPtr<ID3D12CommandQueue> queue;
  dev12->CreateCommandQueue(&qd, IID_PPV_ARGS(&queue));
  D3D12Bridge bridge;
  if (!bridge.Init(dev12.Get(), queue.Get())) {
    printf("FAIL: bridge init\n");
    return 1;
  }
  WindowCapture cap(bridge.Device11(), title, L"", 0, false, kind, monitor);
  bool got = false;
  for (int i = 0; i < 100 && !got; ++i) {
    got = cap.Update();
    if (!got) Sleep(50);
  }
  if (!got) {
    printf("FAIL: no frame captured for \"%s\"\n", Narrow(title).c_str());
    return 2;
  }
  const UINT w = cap.Width(), h = cap.Height();
  bp.srcSize[0] = (float)w;
  bp.srcSize[1] = (float)h;
  const DXGI_FORMAT fmt = DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;  // what runtimes usually offer first

  D3D12_HEAP_PROPERTIES hp{D3D12_HEAP_TYPE_DEFAULT};
  D3D12_RESOURCE_DESC rd{};
  rd.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
  rd.Width = w;
  rd.Height = h;
  rd.DepthOrArraySize = 1;
  rd.MipLevels = 1;
  rd.Format = fmt;
  rd.SampleDesc.Count = 1;
  rd.Flags = D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
  ComPtr<ID3D12Resource> image;
  if (FAILED(dev12->CreateCommittedResource(&hp, D3D12_HEAP_FLAG_NONE, &rd, D3D12_RESOURCE_STATE_RENDER_TARGET, nullptr,
                                            IID_PPV_ARGS(&image)))) {
    printf("FAIL: D3D12 image\n");
    return 3;
  }
  D3D12Bridge::Target t;
  if (!bridge.CreateTarget(t, w, h, fmt, fmt) && !bridge.CreateTarget(t, w, h, DXGI_FORMAT_B8G8R8A8_TYPELESS, fmt)) {
    printf("FAIL: shared target\n");
    return 3;
  }
  Blitter blitter;
  ComPtr<ID3D11ShaderResourceView> srv;
  if (!blitter.Init(bridge.Device11()) || FAILED(bridge.Device11()->CreateShaderResourceView(cap.Texture(), nullptr, &srv))) {
    printf("FAIL: blitter/SRV\n");
    return 4;
  }
  bp.srgbTarget = true;
  bool ok = false;
  for (int frame = 0; frame < 3; ++frame) {  // several frames: exercises fence reuse and the target wait
    if (!bridge.CanSubmit() || !cap.BeginRead()) { Sleep(20); continue; }
    bridge.BeginDraw(t);
    blitter.Draw(bridge.Context11(), srv.Get(), t.rtv.Get(), w, h, bp);
    ok = bridge.Submit(t, image.Get());
    cap.EndRead();
  }
  bridge.WaitIdle();
  if (!ok) {
    printf("FAIL: submit\n");
    return 5;
  }

  // Read the D3D12 image back.
  D3D12_PLACED_SUBRESOURCE_FOOTPRINT fp{};
  UINT64 total = 0;
  dev12->GetCopyableFootprints(&rd, 0, 1, 0, &fp, nullptr, nullptr, &total);
  D3D12_HEAP_PROPERTIES rh{D3D12_HEAP_TYPE_READBACK};
  D3D12_RESOURCE_DESC bd{};
  bd.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
  bd.Width = total;
  bd.Height = 1;
  bd.DepthOrArraySize = 1;
  bd.MipLevels = 1;
  bd.SampleDesc.Count = 1;
  bd.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
  ComPtr<ID3D12Resource> readback;
  ComPtr<ID3D12CommandAllocator> alloc;
  ComPtr<ID3D12GraphicsCommandList> list;
  dev12->CreateCommittedResource(&rh, D3D12_HEAP_FLAG_NONE, &bd, D3D12_RESOURCE_STATE_COPY_DEST, nullptr, IID_PPV_ARGS(&readback));
  dev12->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&alloc));
  dev12->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, alloc.Get(), nullptr, IID_PPV_ARGS(&list));
  D3D12_RESOURCE_BARRIER b{};
  b.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
  b.Transition.pResource = image.Get();
  b.Transition.Subresource = 0;
  b.Transition.StateBefore = D3D12_RESOURCE_STATE_RENDER_TARGET;
  b.Transition.StateAfter = D3D12_RESOURCE_STATE_COPY_SOURCE;
  list->ResourceBarrier(1, &b);
  D3D12_TEXTURE_COPY_LOCATION src{image.Get(), D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX};
  src.SubresourceIndex = 0;
  D3D12_TEXTURE_COPY_LOCATION dst{readback.Get(), D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT};
  dst.PlacedFootprint = fp;
  list->CopyTextureRegion(&dst, 0, 0, 0, &src, nullptr);
  list->Close();
  ID3D12CommandList* lists[] = {list.Get()};
  queue->ExecuteCommandLists(1, lists);
  ComPtr<ID3D12Fence> fence;
  dev12->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&fence));
  queue->Signal(fence.Get(), 1);
  HANDLE ev = CreateEventW(nullptr, FALSE, FALSE, nullptr);
  fence->SetEventOnCompletion(1, ev);
  WaitForSingleObject(ev, 2000);
  CloseHandle(ev);
  void* data = nullptr;
  if (FAILED(readback->Map(0, nullptr, &data))) {
    printf("FAIL: map\n");
    return 6;
  }
  bool written = WriteBmp(out, (const uint8_t*)data + fp.Offset, fp.Footprint.RowPitch, w, h);
  readback->Unmap(0, nullptr);
  printf("%s: %ux%u via D3D12 -> %s\n", written ? "OK" : "FAIL writing file", w, h, Narrow(out).c_str());
  return written ? 0 : 7;
}

int wmain(int argc, wchar_t** argv) {
  SetConsoleOutputCP(CP_UTF8);
  LogInit(L"capture_test.log", true);

  if (argc >= 3 && std::wstring(argv[1]) == L"--stress") {
    // Reads config.ini in a tight loop while another process rewrites it, comparing the old
    // key-by-key INI API with the snapshot parser. Positions are expected to stay constant.
    const int n = _wtoi(argv[2]);
    const std::wstring path = ConfigPath();
    Config ref;
    LoadConfig(path, ref);
    int oldBad = 0, newBad = 0, newSkipped = 0;
    for (int i = 0; i < n; ++i) {
      // Old method: section list + one key, each call reopens the file.
      wchar_t names[4096];
      DWORD len = GetPrivateProfileSectionNamesW(names, 4096, path.c_str());
      int count = 0;
      for (const wchar_t* p = names; p < names + len && *p; p += wcslen(p) + 1) count += _wcsnicmp(p, L"Panel", 5) == 0;
      wchar_t z[64] = L"";
      GetPrivateProfileStringW(L"Panel1", L"Z", L"", z, 64, path.c_str());
      if (count != (int)ref.panels.size() || wcstof(z, nullptr) != ref.panels[0].z) ++oldBad;
      // New method
      Config c;
      if (!LoadConfig(path, c)) { ++newSkipped; continue; }
      bool bad = c.panels.size() != ref.panels.size();
      for (size_t k = 0; !bad && k < c.panels.size(); ++k)
        bad = c.panels[k].x != ref.panels[k].x || c.panels[k].y != ref.panels[k].y || c.panels[k].z != ref.panels[k].z;
      if (bad && newBad < 5) {
        WIN32_FILE_ATTRIBUTE_DATA a{};
        GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &a);
        printf("  bad read: panels=%zu (expected %zu), file size now=%lu\n", c.panels.size(), ref.panels.size(),
               a.nFileSizeLow);
        for (size_t k = 0; k < c.panels.size() && k < ref.panels.size(); ++k)
          printf("    [%s] got (%.3f %.3f %.3f) expected (%.3f %.3f %.3f)\n", Narrow(c.panels[k].section).c_str(),
                 c.panels[k].x, c.panels[k].y, c.panels[k].z, ref.panels[k].x, ref.panels[k].y, ref.panels[k].z);
      }
      newBad += bad;
    }
    printf("reads=%d  old API wrong results=%d  new parser wrong results=%d (skipped safely: %d)\n", n, oldBad, newBad,
           newSkipped);
    return 0;
  }

  if (argc >= 2 && std::wstring(argv[1]) == L"--config") {
    // capture_test --config [game.exe]: what the layer would load inside that game
    const std::wstring exe = argc >= 3 ? argv[2] : L"iRacingSim64DX11.exe";
    Config cfg;
    if (!LoadActiveConfig(exe, cfg)) {
      printf("FAIL: could not read %s\n", Narrow(ConfigPath()).c_str());
      return 1;
    }
    printf("%s: RecenterAll=%d\n", Narrow(ConfigPath()).c_str(), cfg.recenterAllSeq);
    printf("profiles:");
    for (auto& n : ListProfiles()) printf(" \"%s\"", Narrow(n).c_str());
    printf("\nfor %s -> %s%s, %zu panel(s)\n", Narrow(exe).c_str(),
           cfg.profile.empty() ? "default (config.ini)" : ("profile \"" + Narrow(cfg.profile) + "\"").c_str(),
           cfg.pinned ? " [pinned]" : "", cfg.panels.size());
    for (auto& p : cfg.panels) {
      printf("  [%s] window=\"%s\" process=\"%s\" monitor=\"%s\" enabled=%d pos=(%.3f %.3f %.3f) yaw=%.1f pitch=%.1f "
             "width=%.3f opacity=%.2f chroma=%d key=(%.2f %.2f %.2f) tol=%.2f fps=%d recenter=%d\n",
             Narrow(p.section).c_str(), Narrow(p.windowTitle).c_str(), Narrow(p.processName).c_str(), Narrow(p.monitor).c_str(),
             p.enabled, p.x, p.y, p.z, p.yawDeg, p.pitchDeg, p.widthM, p.opacity, p.chromaKey,
             p.keyColor[0], p.keyColor[1], p.keyColor[2], p.keyTolerance, p.maxFps, p.recenterSeq);
      if (!p.camera.empty())
        printf("      camera=\"%s\" %dx%d@%d\n", Narrow(p.camera).c_str(), p.cameraWidth, p.cameraHeight, p.cameraFps);
      if (p.crop[0] || p.crop[1] || p.crop[2] || p.crop[3] || p.mirror || p.flip || p.showWhen)
        printf("      crop=(%.2f %.2f %.2f %.2f) mirror=%d flip=%d showWhen=%d lookDown=%.0f\n", p.crop[0], p.crop[1],
               p.crop[2], p.crop[3], p.mirror, p.flip, p.showWhen, p.lookDownDeg);
      if (p.wheelFollow)
        printf("      wheel: pivot=(%.4f %.4f) range=%.0f invert=%d delay=%.0f ms\n", p.wheelPivot[0], p.wheelPivot[1],
               p.wheelRange, p.wheelInvert, p.wheelDelayMs);
      if (p.savedAnchor.valid) {
        printf("      saved recenter [%s]: %s space, pos=(%.3f %.3f %.3f) yaw=%.3f rad\n",
               Narrow(p.anchorKey).c_str(), p.savedAnchor.stage ? "stage" : "local", p.savedAnchor.x, p.savedAnchor.y,
               p.savedAnchor.z, p.savedAnchor.yaw);
      }
    }
    return 0;
  }

  if (argc >= 2 && std::wstring(argv[1]) == L"--cameras") {
    for (auto& c : ListCameras()) printf("  %s\n", Narrow(c.name).c_str());
    return 0;
  }

  if (argc < 2 || std::wstring(argv[1]) == L"--list") {
    printf("Monitors:\n");
    for (auto& m : ListMonitors())
      printf("  %-20s %ldx%ld%s\n", Narrow(m.device).c_str(), m.rect.right - m.rect.left, m.rect.bottom - m.rect.top,
             m.primary ? "  [primary]" : "");
    printf("Windows:\n");
    for (auto& w : ListWindows()) {
      RECT r{};
      GetWindowRect(w.hwnd, &r);
      printf("  %-60s %ldx%ld%s\n", Narrow(w.title).c_str(), r.right - r.left, r.bottom - r.top,
             IsIconic(w.hwnd) ? "  [minimized]" : (IsOverlayWindow(w.hwnd) ? "  [overlay]" : ""));
    }
    if (argc < 2) printf("\nUsage: capture_test \"<title part>\" [out.bmp] [--chroma #RRGGBB] [--kind overlay|window] [--monitor \\\\.\\DISPLAY1] [--alpha] [--d3d12]\n");
    return 0;
  }

  std::wstring title = argv[1];
  std::wstring camera;
  int first = 2;
  if (title == L"--camera" && argc >= 3) {
    camera = argv[2];
    first = 3;
  }
  std::wstring out = L"capture.bmp";
  BlitParams bp;
  int kind = kAnyWindow;
  std::wstring monitor;
  bool useD3D12 = false;
  UINT camW = 1280, camH = 720;
  int camFps = 60;
  float crop[4] = {0, 0, 0, 0};
  bool quick = false;
  std::wstring snapshot;  // camera: also save a picture the way the layer does for the crop editor
  bool wheel = false;     // --wheel: crop and polygon as a panel that turns with the wheel
  float wheelDeg = 0, pivot[2] = {-1, -1};
  for (int i = first; i < argc; ++i) {
    std::wstring a = argv[i];
    if (a == L"--size" && i + 1 < argc) {
      swscanf_s(argv[++i], L"%ux%u", &camW, &camH);
    } else if (a == L"--fps" && i + 1 < argc) {
      camFps = _wtoi(argv[++i]);
    } else if (a == L"--crop" && i + 1 < argc) {
      swscanf_s(argv[++i], L"%f,%f,%f,%f", &crop[0], &crop[1], &crop[2], &crop[3]);
      for (float& c : crop) c /= 100.0f;
    } else if (a == L"--mask" && i + 1 < argc) {
      // polygon "x,y;x,y;..." in 0..1 of the source; outside becomes transparent
      std::wstring m = argv[++i];
      size_t pos = 0;
      while (pos < m.size() && bp.maskCount < BlitParams::kMaxMaskPoints) {
        size_t end = m.find(L';', pos);
        if (end == std::wstring::npos) end = m.size();
        if (swscanf_s(m.substr(pos, end - pos).c_str(), L"%f,%f", &bp.mask[bp.maskCount * 2], &bp.mask[bp.maskCount * 2 + 1]) == 2)
          ++bp.maskCount;
        pos = end + 1;
      }
    } else if (a == L"--feather" && i + 1 < argc) {
      bp.maskFeather = (float)_wtof(argv[++i]);
    } else if (a == L"--wheel" && i + 1 < argc) {
      wheel = true;
      wheelDeg = (float)_wtof(argv[++i]);
    } else if (a == L"--pivot" && i + 1 < argc) {
      swscanf_s(argv[++i], L"%f,%f", &pivot[0], &pivot[1]);
    } else if (a == L"--snapshot" && i + 1 < argc) {
      snapshot = argv[++i];
    } else if (a == L"--quick") {
      quick = true;  // camera: skip the 3 s frame rate measurement
    } else if (a == L"--mirror") {
      bp.mirrorX = true;
    } else if (a == L"--flip") {
      bp.flipY = true;
    } else if (a == L"--chroma" && i + 1 < argc) {
      std::wstring c = argv[++i];
      unsigned long rgb = wcstoul(c.c_str() + (c[0] == L'#' ? 1 : 0), nullptr, 16);
      bp.chromaKey = true;
      bp.keyColor[0] = ((rgb >> 16) & 0xFF) / 255.0f;
      bp.keyColor[1] = ((rgb >> 8) & 0xFF) / 255.0f;
      bp.keyColor[2] = (rgb & 0xFF) / 255.0f;
    } else if (a == L"--monitor" && i + 1 < argc) {
      monitor = argv[++i];
    } else if (a == L"--kind" && i + 1 < argc) {
      std::wstring k = argv[++i];
      kind = k == L"overlay" ? kOverlayWindow : (k == L"window" ? kNormalWindow : kAnyWindow);
    } else if (a == L"--d3d12") {
      useD3D12 = true;
    } else if (a == L"--alpha") {
      bp.useSourceAlpha = true;  // keep the window's own transparency, like UseWindowAlpha=1
    } else if (a == L"--border" && i + 1 < argc) {
      bp.borderPx = _wtoi(argv[++i]);
    } else {
      out = a;
    }
  }

  if (useD3D12) return RunD3D12(title, out, bp, kind, monitor);

  ComPtr<ID3D11Device> device;
  ComPtr<ID3D11DeviceContext> ctx;
  HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
                                 D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
                                 &device, nullptr, &ctx);
  if (FAILED(hr)) {
    printf("D3D11CreateDevice failed 0x%08X\n", (unsigned)hr);
    return 1;
  }

  std::unique_ptr<FrameSource> source;
  if (!camera.empty())
    source = std::make_unique<CameraCapture>(device.Get(), camera, camW, camH, camFps, 0);
  else
    source = std::make_unique<WindowCapture>(device.Get(), title, L"", 0, false, kind, monitor);
  FrameSource& cap = *source;
  bool got = false;
  LARGE_INTEGER f0, f1, qf;
  QueryPerformanceFrequency(&qf);
  QueryPerformanceCounter(&f0);
  for (int i = 0; i < 160 && !got; ++i) {  // up to ~8 s (search/start run on a worker thread)
    got = cap.Update();
    if (!got) Sleep(50);
  }
  if (!got) {
    printf("FAIL: no frame captured for \"%s\"%s\n", Narrow(camera.empty() ? title : camera).c_str(),
           cap.IsBusy() ? " (camera in use by another program)" : "");
    return 2;
  }
  if (!camera.empty() && !snapshot.empty()) {
    DeleteFileW(snapshot.c_str());
    cap.RequestSnapshot(snapshot);
    int waited = 0;
    while (GetFileAttributesW(snapshot.c_str()) == INVALID_FILE_ATTRIBUTES && waited < 3000) {
      cap.Update();
      Sleep(10);
      waited += 10;
    }
    printf("Snapshot: %s after %d ms\n", GetFileAttributesW(snapshot.c_str()) != INVALID_FILE_ATTRIBUTES ? "written" : "MISSING", waited);
  }
  if (!camera.empty() && !quick) {
    QueryPerformanceCounter(&f1);
    printf("Camera: first frame after %.0f ms, %ux%u\n", (f1.QuadPart - f0.QuadPart) * 1000.0 / qf.QuadPart,
           cap.Width(), cap.Height());
    int updates = 0;
    for (int i = 0; i < 300; ++i) {  // 3 s, like a render loop at 100 Hz
      updates += cap.Update();
      Sleep(10);
    }
    printf("Camera: %d new frames in 3 s seen by the render loop, worker measures %d fps\n", updates,
           cap.MeasuredFps());
  }
  UINT w = cap.Width(), h = cap.Height();
  bp.srcSize[0] = (float)w;
  bp.srcSize[1] = (float)h;
  if (wheel && bp.maskCount >= 3) {  // same geometry as the layer (src/crop.h)
    PanelConfig pc;
    pc.mask.assign(bp.mask, bp.mask + bp.maskCount * 2);
    pc.wheelFollow = true;
    pc.wheelPivot[0] = pivot[0];
    pc.wheelPivot[1] = pivot[1];
    EffectiveCrop(pc, w, h, crop);
    RotateMask(pc, wheelDeg, w, h, bp.mask);
    printf("Wheel %.1f deg: crop %.4f %.4f %.4f %.4f\n", wheelDeg, crop[0], crop[1], crop[2], crop[3]);
  }
  bp.uvRect[0] = crop[0];
  bp.uvRect[1] = crop[1];
  bp.uvRect[2] = 1.0f - crop[0] - crop[2];
  bp.uvRect[3] = 1.0f - crop[1] - crop[3];
  w = std::max<UINT>(16, (UINT)(w * bp.uvRect[2] + 0.5f));
  h = std::max<UINT>(16, (UINT)(h * bp.uvRect[3] + 0.5f));

  Blitter blitter;
  if (!blitter.Init(device.Get())) {
    printf("FAIL: blitter init\n");
    return 3;
  }

  D3D11_TEXTURE2D_DESC td{};
  td.Width = w;
  td.Height = h;
  td.MipLevels = 1;
  td.ArraySize = 1;
  td.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
  td.SampleDesc.Count = 1;
  td.Usage = D3D11_USAGE_DEFAULT;
  td.BindFlags = D3D11_BIND_RENDER_TARGET;
  ComPtr<ID3D11Texture2D> target;
  ComPtr<ID3D11RenderTargetView> rtv;
  ComPtr<ID3D11ShaderResourceView> srv;
  device->CreateTexture2D(&td, nullptr, &target);
  device->CreateRenderTargetView(target.Get(), nullptr, &rtv);
  if (FAILED(device->CreateShaderResourceView(cap.Texture(), nullptr, &srv))) {
    printf("FAIL: SRV on shared texture\n");
    return 4;
  }

  if (!cap.BeginRead()) {
    printf("FAIL: keyed mutex\n");
    return 5;
  }
  blitter.Draw(ctx.Get(), srv.Get(), rtv.Get(), w, h, bp);
  cap.EndRead();

  td.Usage = D3D11_USAGE_STAGING;
  td.BindFlags = 0;
  td.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
  ComPtr<ID3D11Texture2D> staging;
  device->CreateTexture2D(&td, nullptr, &staging);
  ctx->CopyResource(staging.Get(), target.Get());
  D3D11_MAPPED_SUBRESOURCE map;
  if (FAILED(ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &map))) {
    printf("FAIL: map\n");
    return 6;
  }
  bool ok = WriteBmp(out, (const uint8_t*)map.pData, map.RowPitch, w, h);
  ctx->Unmap(staging.Get(), 0);

  printf("%s: %ux%u -> %s\n", ok ? "OK" : "FAIL writing file", w, h, Narrow(out).c_str());
  return ok ? 0 : 7;
}
