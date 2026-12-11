#pragma once
// Which part of a source a panel shows, and the polygon crop of camera panels (also when it turns
// with the steering wheel). Shared by the layer and tools/capture_test.
#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cstring>
#include <vector>

#include "config.h"

namespace wp {

// Center the polygon turns around, in 0..1 of the source: the configured pivot, else the
// polygon's center (average of its points).
inline void WheelPivotOf(const PanelConfig& c, float& px, float& py) {
  if (c.wheelPivot[0] >= 0 && c.wheelPivot[1] >= 0) {
    px = c.wheelPivot[0];
    py = c.wheelPivot[1];
    return;
  }
  px = py = 0.5f;
  const size_t n = c.mask.size() / 2;
  if (n == 0) return;
  float sx = 0, sy = 0;
  for (size_t i = 0; i < n; ++i) {
    sx += c.mask[i * 2];
    sy += c.mask[i * 2 + 1];
  }
  px = sx / n;
  py = sy / n;
}

// Crop for a box in source pixels: whole pixels, at least 16 px, inside the source.
inline void CropFromBox(float l, float t, float r, float b, UINT w, UINT h, float crop[4]) {
  const float fw = (float)w, fh = (float)h;
  l = std::max(0.0f, std::floor(l));
  t = std::max(0.0f, std::floor(t));
  r = std::min(fw, std::ceil(r));
  b = std::min(fh, std::ceil(b));
  if (r - l < 16) r = std::min(fw, l + 16);
  if (b - t < 16) b = std::min(fh, t + 16);
  crop[0] = l / fw;
  crop[1] = t / fh;
  crop[2] = (fw - r) / fw;
  crop[3] = (fh - b) / fh;
}

// The polygon's bounding box (plus 2 px for the anti-aliased edge).
inline void PolygonCrop(const PanelConfig& c, UINT w, UINT h, float crop[4]) {
  float x0 = 1, y0 = 1, x1 = 0, y1 = 0;
  for (size_t i = 0; i + 1 < c.mask.size(); i += 2) {
    x0 = std::min(x0, c.mask[i]);
    x1 = std::max(x1, c.mask[i]);
    y0 = std::min(y0, c.mask[i + 1]);
    y1 = std::max(y1, c.mask[i + 1]);
  }
  CropFromBox(x0 * w - 2, y0 * h - 2, x1 * w + 2, y1 * h + 2, w, h, crop);
}

// Turning with the wheel: the square around the circle the polygon sweeps around the pivot, so the
// panel keeps its size while the wheel turns.
inline void WheelCrop(const PanelConfig& c, UINT w, UINT h, float crop[4]) {
  float px, py;
  WheelPivotOf(c, px, py);
  const float cx = px * w, cy = py * h;
  float r2 = 0;
  for (size_t i = 0; i + 1 < c.mask.size(); i += 2) {
    const float dx = c.mask[i] * w - cx, dy = c.mask[i + 1] * h - cy;
    r2 = std::max(r2, dx * dx + dy * dy);
  }
  const float r = std::sqrt(r2) + 2;
  CropFromBox(cx - r, cy - r, cx + r, cy + r, w, h, crop);
}

// Part of the source to show: the polygon's box (or the circle it sweeps with the wheel) when there
// is a polygon, else the crop edges. Always on whole source pixels, so each panel pixel is exactly
// one source pixel.
inline void EffectiveCrop(const PanelConfig& c, UINT w, UINT h, float crop[4]) {
  if (c.mask.size() < 6 || !w || !h) {
    memcpy(crop, c.crop, sizeof(c.crop));
    if (w && h) {
      crop[0] = std::round(crop[0] * w) / w;
      crop[2] = std::round(crop[2] * w) / w;
      crop[1] = std::round(crop[1] * h) / h;
      crop[3] = std::round(crop[3] * h) / h;
    }
    return;
  }
  if (c.wheelFollow) WheelCrop(c, w, h, crop);
  else PolygonCrop(c, w, h, crop);
}

// Wheel angle in degrees for an axis position (-1..1). Positive turns clockwise in the image.
inline float WheelDegrees(const PanelConfig& c, float pos) {
  return pos * c.wheelRange * 0.5f * (c.wheelInvert ? -1.0f : 1.0f);
}

// The polygon turned by deg around the pivot, in source pixels (the image is not square).
// out: room for mask.size() floats.
inline void RotateMask(const PanelConfig& c, float deg, UINT w, UINT h, float* out) {
  float px, py;
  WheelPivotOf(c, px, py);
  const float cx = px * w, cy = py * h;
  const float a = deg * 3.14159265f / 180.0f, cs = std::cos(a), sn = std::sin(a);
  for (size_t i = 0; i + 1 < c.mask.size(); i += 2) {
    const float dx = c.mask[i] * w - cx, dy = c.mask[i + 1] * h - cy;
    out[i] = (cx + dx * cs - dy * sn) / w;
    out[i + 1] = (cy + dx * sn + dy * cs) / h;
  }
}

}  // namespace wp
