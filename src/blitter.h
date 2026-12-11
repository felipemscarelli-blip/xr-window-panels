#pragma once
#include <d3d11.h>
#include <wrl/client.h>

namespace wp {

struct BlitParams {
  float opacity = 1.0f;
  bool useSourceAlpha = false;
  bool chromaKey = false;
  float keyColor[3] = {0, 0, 0};
  float keyTolerance = 0.1f;
  bool srgbTarget = false;  // target is an *_SRGB format: convert to linear in the shader
  int borderPx = 0;         // >0 draws a highlight border of this many pixels
  float uvRect[4] = {0, 0, 1, 1};  // part of the source to show (crop): x, y, width, height in 0..1
  bool mirrorX = false;            // flip left/right
  bool flipY = false;              // flip up/down
  // Polygon mask (camera crop): points x0,y0,x1,y1,... in 0..1 of the whole source; outside is
  // transparent. maskFeather: soft edge width in source pixels (0 = sharp, 1-pixel anti-aliased).
  static constexpr int kMaxMaskPoints = 32;
  int maskCount = 0;
  float mask[kMaxMaskPoints * 2] = {};
  float maskFeather = 0;
  float srcSize[2] = {1, 1};  // source size in pixels (mask edges are measured in pixels)
};

// Draws a texture into a render target with opacity / chroma key, writing
// premultiplied alpha. The caller is responsible for saving/restoring context state.
class Blitter {
 public:
  bool Init(ID3D11Device* device);
  void Draw(ID3D11DeviceContext* ctx, ID3D11ShaderResourceView* src, ID3D11RenderTargetView* dst,
            UINT width, UINT height, const BlitParams& p);

 private:
  Microsoft::WRL::ComPtr<ID3D11VertexShader> m_vs;
  Microsoft::WRL::ComPtr<ID3D11PixelShader> m_ps;
  Microsoft::WRL::ComPtr<ID3D11SamplerState> m_sampler;
  Microsoft::WRL::ComPtr<ID3D11Buffer> m_cb;
  Microsoft::WRL::ComPtr<ID3D11RasterizerState> m_rs;
};

}  // namespace wp
