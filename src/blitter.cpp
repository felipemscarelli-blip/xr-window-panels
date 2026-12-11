#include "blitter.h"

#include "log.h"

#include <d3dcompiler.h>

#include <algorithm>
#include <cstring>

using Microsoft::WRL::ComPtr;

namespace wp {

static const char kShader[] = R"(
Texture2D src : register(t0);
SamplerState smp : register(s0);
cbuffer Params : register(b0) {
  float3 keyColor; float keyTolerance;
  float opacity; float chromaKey; float srgbTarget; float useSourceAlpha;
  float2 border; float2 pad;  // border thickness in UV units (0 = none)
  float4 uvRect;              // crop: source x, y, width, height
  float2 flip; float2 pad2;   // mirror x, flip y
  float4 maskInfo;            // point count, feather (px), source width, source height
  float4 maskPts[16];         // up to 32 points, two per float4, 0..1 of the source
};

float2 MaskPoint(int i) {
  float4 v = maskPts[i / 2];
  return (i % 2 == 0 ? v.xy : v.zw) * maskInfo.zw;
}

// 1 inside the polygon, 0 outside, with an anti-aliased (or feathered) edge. p in source pixels.
float MaskAlpha(float2 p) {
  int n = (int)maskInfo.x;
  if (n < 3) return 1;
  bool inside = false;
  float dmin = 1e9;
  float2 a = MaskPoint(n - 1);
  [loop] for (int i = 0; i < 32; i++) {
    if (i >= n) break;
    float2 b = MaskPoint(i);
    if (((a.y > p.y) != (b.y > p.y)) && (p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x)) inside = !inside;
    float2 ab = b - a;
    float t = saturate(dot(p - a, ab) / max(dot(ab, ab), 1e-6));
    dmin = min(dmin, length(p - a - ab * t));
    a = b;
  }
  float sd = inside ? dmin : -dmin;
  return maskInfo.y > 0 ? saturate(sd / maskInfo.y) : saturate(sd + 0.5);
}
struct VSOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };

VSOut VSMain(uint id : SV_VertexID) {
  VSOut o;
  o.uv = float2((id << 1) & 2, id & 2);
  o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
  return o;
}

float3 ToLinear(float3 c) {
  return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4);
}

float4 PSMain(VSOut i) : SV_Target {
  if (border.x > 0 && (any(i.uv < border) || any(i.uv > 1 - border))) {
    return float4(1.0, 0.75, 0.0, 1.0);  // highlight (amber), opaque
  }
  float2 uv = i.uv;
  if (flip.x > 0.5) uv.x = 1 - uv.x;
  if (flip.y > 0.5) uv.y = 1 - uv.y;
  float2 suv = uvRect.xy + uv * uvRect.zw;
  float4 c = src.Sample(smp, suv);
  float a = opacity * MaskAlpha(suv * maskInfo.zw);
  if (useSourceAlpha > 0.5) a *= c.a;
  if (chromaKey > 0.5) {
    float d = distance(c.rgb, keyColor);
    a *= saturate((d - keyTolerance) / max(keyTolerance * 0.5, 0.001));
  }
  float3 rgb = srgbTarget > 0.5 ? ToLinear(c.rgb) : c.rgb;
  return float4(rgb * a, a);
}
)";

struct alignas(16) CBData {
  float keyColor[3];
  float keyTolerance;
  float opacity;
  float chromaKey;
  float srgbTarget;
  float useSourceAlpha;
  float border[2];
  float pad[2];
  float uvRect[4];
  float flip[2];
  float pad2[2];
  float maskInfo[4];
  float maskPts[BlitParams::kMaxMaskPoints * 2];
};
static_assert(sizeof(CBData) % 16 == 0);

static ComPtr<ID3DBlob> Compile(const char* entry, const char* target) {
  ComPtr<ID3DBlob> code, errors;
  HRESULT hr = D3DCompile(kShader, strlen(kShader), "blit", nullptr, nullptr, entry, target,
                          D3DCOMPILE_OPTIMIZATION_LEVEL3, 0, &code, &errors);
  if (FAILED(hr)) {
    Log("Shader compile failed (%s): %s", entry,
        errors ? (const char*)errors->GetBufferPointer() : "?");
    return nullptr;
  }
  return code;
}

bool Blitter::Init(ID3D11Device* device) {
  auto vs = Compile("VSMain", "vs_4_0");
  auto ps = Compile("PSMain", "ps_4_0");
  if (!vs || !ps) return false;
  if (FAILED(device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), nullptr, &m_vs)))
    return false;
  if (FAILED(device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), nullptr, &m_ps)))
    return false;

  D3D11_SAMPLER_DESC sd{};
  sd.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
  sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
  sd.MaxLOD = D3D11_FLOAT32_MAX;
  if (FAILED(device->CreateSamplerState(&sd, &m_sampler))) return false;

  D3D11_BUFFER_DESC bd{};
  bd.ByteWidth = sizeof(CBData);
  bd.Usage = D3D11_USAGE_DEFAULT;
  bd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
  if (FAILED(device->CreateBuffer(&bd, nullptr, &m_cb))) return false;

  D3D11_RASTERIZER_DESC rd{};
  rd.FillMode = D3D11_FILL_SOLID;
  rd.CullMode = D3D11_CULL_NONE;
  rd.DepthClipEnable = TRUE;
  if (FAILED(device->CreateRasterizerState(&rd, &m_rs))) return false;
  return true;
}

void Blitter::Draw(ID3D11DeviceContext* ctx, ID3D11ShaderResourceView* src,
                   ID3D11RenderTargetView* dst, UINT width, UINT height, const BlitParams& p) {
  CBData cb{};
  memcpy(cb.keyColor, p.keyColor, sizeof(cb.keyColor));
  cb.keyTolerance = p.keyTolerance;
  cb.opacity = p.opacity;
  cb.chromaKey = p.chromaKey ? 1.0f : 0.0f;
  cb.srgbTarget = p.srgbTarget ? 1.0f : 0.0f;
  cb.useSourceAlpha = p.useSourceAlpha ? 1.0f : 0.0f;
  if (p.borderPx > 0 && width > 0 && height > 0) {
    cb.border[0] = (float)p.borderPx / (float)width;
    cb.border[1] = (float)p.borderPx / (float)height;
  }
  memcpy(cb.uvRect, p.uvRect, sizeof(cb.uvRect));
  cb.flip[0] = p.mirrorX ? 1.0f : 0.0f;
  cb.flip[1] = p.flipY ? 1.0f : 0.0f;
  cb.maskInfo[0] = (float)std::min(p.maskCount, BlitParams::kMaxMaskPoints);
  cb.maskInfo[1] = p.maskFeather;
  cb.maskInfo[2] = p.srcSize[0];
  cb.maskInfo[3] = p.srcSize[1];
  memcpy(cb.maskPts, p.mask, sizeof(cb.maskPts));
  ctx->UpdateSubresource(m_cb.Get(), 0, nullptr, &cb, 0, 0);

  D3D11_VIEWPORT vp{0, 0, (float)width, (float)height, 0, 1};
  ctx->OMSetRenderTargets(1, &dst, nullptr);
  ctx->OMSetBlendState(nullptr, nullptr, 0xFFFFFFFF);
  ctx->OMSetDepthStencilState(nullptr, 0);
  ctx->RSSetViewports(1, &vp);
  ctx->RSSetState(m_rs.Get());
  ctx->IASetInputLayout(nullptr);
  ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
  ctx->VSSetShader(m_vs.Get(), nullptr, 0);
  ctx->PSSetShader(m_ps.Get(), nullptr, 0);
  ctx->PSSetShaderResources(0, 1, &src);
  ctx->PSSetSamplers(0, 1, m_sampler.GetAddressOf());
  ctx->PSSetConstantBuffers(0, 1, m_cb.GetAddressOf());
  ctx->Draw(3, 0);

  ID3D11ShaderResourceView* nullSrv = nullptr;
  ctx->PSSetShaderResources(0, 1, &nullSrv);
  ctx->OMSetRenderTargets(0, nullptr, nullptr);
}

}  // namespace wp
