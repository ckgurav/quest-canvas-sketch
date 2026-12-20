/**
 * CanvasTrace Sketch Engine
 * Converts noisy reference photos into clean, transparent-background structural
 * line sketches ready for Meta Quest 3S passthrough projection onto physical canvas.
 */
(function (global) {
  function hexToRgb(hex) {
    const clean = (hex || '#00f0ff').replace('#', '');
    const num = parseInt(clean, 16);
    return {
      r: (num >> 16) & 255,
      g: (num >> 8) & 255,
      b: num & 255
    };
  }

  function buildGaussianKernel(sigma) {
    if (sigma <= 0.05) return new Float32Array([1]);
    const radius = Math.max(1, Math.min(18, Math.ceil(sigma * 2.6)));
    const size = radius * 2 + 1;
    const kernel = new Float32Array(size);
    const twoSigmaSq = 2 * sigma * sigma;
    let sum = 0;
    for (let i = -radius; i <= radius; i++) {
      const val = Math.exp(-(i * i) / twoSigmaSq);
      kernel[i + radius] = val;
      sum += val;
    }
    for (let i = 0; i < size; i++) {
      kernel[i] /= sum;
    }
    return kernel;
  }

  function gaussianBlurSeparable(src, width, height, sigma) {
    if (sigma <= 0.05) return new Float32Array(src);
    const kernel = buildGaussianKernel(sigma);
    const radius = (kernel.length - 1) >> 1;
    const temp = new Float32Array(width * height);
    const dst = new Float32Array(width * height);

    // Horizontal pass
    for (let y = 0; y < height; y++) {
      const rowOffset = y * width;
      for (let x = 0; x < width; x++) {
        let acc = 0;
        for (let k = -radius; k <= radius; k++) {
          const sx = Math.min(width - 1, Math.max(0, x + k));
          acc += src[rowOffset + sx] * kernel[k + radius];
        }
        temp[rowOffset + x] = acc;
      }
    }

    // Vertical pass
    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        let acc = 0;
        for (let k = -radius; k <= radius; k++) {
          const sy = Math.min(height - 1, Math.max(0, y + k));
          acc += temp[sy * width + x] * kernel[k + radius];
        }
        dst[y * width + x] = acc;
      }
    }
    return dst;
  }

  function extractLuminance(imageData, contrastBoost) {
    const { data, width, height } = imageData;
    const lum = new Float32Array(width * height);
    let minL = 255;
    let maxL = 0;

    for (let i = 0, p = 0; i < lum.length; i++, p += 4) {
      const a = data[p + 3] / 255;
      // Composite transparent source pixels against white
      const r = data[p] * a + 255 * (1 - a);
      const g = data[p + 1] * a + 255 * (1 - a);
      const b = data[p + 2] * a + 255 * (1 - a);
      const l = 0.299 * r + 0.587 * g + 0.114 * b;
      lum[i] = l;
      if (l < minL) minL = l;
      if (l > maxL) maxL = l;
    }

    const range = Math.max(1, maxL - minL);
    const factor = Math.max(0.5, contrastBoost || 1.0);
    for (let i = 0; i < lum.length; i++) {
      let norm = (lum[i] - minL) / range; // 0..1
      norm = (norm - 0.5) * factor + 0.5;
      lum[i] = Math.max(0, Math.min(1, norm));
    }
    return lum;
  }

  function computeCleanContours(lum, width, height, settings) {
    const smoothSigma = Number(settings.noiseSmoothing ?? 2.2);
    const blurred = gaussianBlurSeparable(lum, width, height, smoothSigma);

    const mag = new Float32Array(width * height);
    const dir = new Uint8Array(width * height); // quantized 0,1,2,3 directions for NMS
    let maxMag = 0.0001;

    for (let y = 1; y < height - 1; y++) {
      for (let x = 1; x < width - 1; x++) {
        const idx = y * width + x;
        const tl = blurred[(y - 1) * width + (x - 1)];
        const tc = blurred[(y - 1) * width + x];
        const tr = blurred[(y - 1) * width + (x + 1)];
        const ml = blurred[y * width + (x - 1)];
        const mr = blurred[y * width + (x + 1)];
        const bl = blurred[(y + 1) * width + (x - 1)];
        const bc = blurred[(y + 1) * width + x];
        const br = blurred[(y + 1) * width + (x + 1)];

        const gx = -tl + tr - 2 * ml + 2 * mr - bl + br;
        const gy = -tl - 2 * tc - tr + bl + 2 * bc + br;
        const m = Math.hypot(gx, gy);
        mag[idx] = m;
        if (m > maxMag) maxMag = m;

        let angle = (Math.atan2(gy, gx) * 180) / Math.PI;
        if (angle < 0) angle += 180;
        if (angle < 22.5 || angle >= 157.5) dir[idx] = 0;
        else if (angle < 67.5) dir[idx] = 1;
        else if (angle < 112.5) dir[idx] = 2;
        else dir[idx] = 3;
      }
    }

    // Non-maximum suppression keeps lines single-stroke and crisp before adjustable thickening
    const nms = new Float32Array(width * height);
    for (let y = 1; y < height - 1; y++) {
      for (let x = 1; x < width - 1; x++) {
        const idx = y * width + x;
        const m = mag[idx] / maxMag;
        let m1 = 0;
        let m2 = 0;
        const d = dir[idx];
        if (d === 0) {
          m1 = mag[idx - 1] / maxMag;
          m2 = mag[idx + 1] / maxMag;
        } else if (d === 1) {
          m1 = mag[(y - 1) * width + (x + 1)] / maxMag;
          m2 = mag[(y + 1) * width + (x - 1)] / maxMag;
        } else if (d === 2) {
          m1 = mag[(y - 1) * width + x] / maxMag;
          m2 = mag[(y + 1) * width + x] / maxMag;
        } else {
          m1 = mag[(y - 1) * width + (x - 1)] / maxMag;
          m2 = mag[(y + 1) * width + (x + 1)] / maxMag;
        }

        // Strict non-maximum suppression keeps ridge centers razor-thin (1px hairline) when lineWeight <= 1.0
        const strictNms = Number(settings.lineWeight ?? 0.65) <= 1.05;
        const isPeak = strictNms ? (m >= m1 && m >= m2) : (m >= m1 * 0.94 && m >= m2 * 0.94);
        nms[idx] = isPeak ? m : (strictNms ? 0 : m * 0.12);
      }
    }

    // Map Sensitivity (1..100) to threshold: higher detail = lower threshold
    const detail = Number(settings.detailLevel ?? 52); // 1..100
    const lowThresh = Math.max(0.03, 0.42 - (detail / 100) * 0.36);
    const highThresh = Math.min(0.95, lowThresh + 0.16);

    const strength = new Float32Array(width * height);
    for (let i = 0; i < nms.length; i++) {
      const v = nms[i];
      if (v <= lowThresh) {
        strength[i] = 0;
      } else if (v >= highThresh) {
        strength[i] = 1;
      } else {
        const t = (v - lowThresh) / (highThresh - lowThresh);
        strength[i] = t * t * (3 - 2 * t);
      }
    }
    return strength;
  }

  function computeXDoG(lum, width, height, settings) {
    const baseSigma = Math.max(0.6, Number(settings.noiseSmoothing ?? 2.0) * 0.75 + 0.5);
    const g1 = gaussianBlurSeparable(lum, width, height, baseSigma);
    const g2 = gaussianBlurSeparable(lum, width, height, baseSigma * 1.65);

    const detail = Number(settings.detailLevel ?? 52); // 1..100
    const p = 18 + (detail / 100) * 24; // sharpness gain
    const epsilon = 0.015 + ((100 - detail) / 100) * 0.08;
    const phi = 12.0;

    const strength = new Float32Array(width * height);
    for (let i = 0; i < lum.length; i++) {
      const diff = (1 + p) * g1[i] - p * g2[i];
      let edge = 0;
      if (diff < epsilon) {
        const dark = 1 + Math.tanh(phi * (diff - epsilon));
        edge = Math.max(0, Math.min(1, 1 - dark));
      }
      if (edge < 0.12) edge = 0;
      strength[i] = edge;
    }
    return strength;
  }

  function removeSpeckleNoise(strength, width, height, passes) {
    if (passes <= 0) return strength;
    let current = strength;
    for (let p = 0; p < passes; p++) {
      const next = new Float32Array(current);
      for (let y = 1; y < height - 1; y++) {
        for (let x = 1; x < width - 1; x++) {
          const idx = y * width + x;
          if (current[idx] <= 0.05) continue;
          let neighbors = 0;
          for (let dy = -1; dy <= 1; dy++) {
            for (let dx = -1; dx <= 1; dx++) {
              if (dx === 0 && dy === 0) continue;
              if (current[(y + dy) * width + (x + dx)] > 0.18) {
                neighbors++;
              }
            }
          }
          // Strip isolated speckles or single-pixel dust
          if (neighbors < 2) {
            next[idx] = 0;
          }
        }
      }
      current = next;
    }
    return current;
  }

  function adjustLineWeight(strength, width, height, lineWeight) {
    const w = Number(lineWeight ?? 0.65);

    // Sub-pixel / razor-hairline thinning (0.25 .. 1.0): sharpen ridge centers & strip soft halos
    if (w <= 1.0) {
      const gamma = 1.0 + (1.0 - w) * 3.4; // e.g. w=0.5 -> gamma=2.7
      const floorCutoff = (1.0 - w) * 0.36;
      const out = new Float32Array(width * height);

      for (let y = 1; y < height - 1; y++) {
        for (let x = 1; x < width - 1; x++) {
          const idx = y * width + x;
          let v = strength[idx];
          if (v <= floorCutoff) continue;

          // Suppress 2px stair-step doubles if an immediate neighbor is strictly stronger
          if (w < 0.85) {
            const l = strength[idx - 1];
            const r = strength[idx + 1];
            const u = strength[idx - width];
            const d = strength[idx + width];
            if ((l > v && l > 0.35 && r < v * 0.5) || (u > v && u > 0.35 && d < v * 0.5)) {
              v *= w;
            }
          }

          const norm = (v - floorCutoff) / Math.max(0.05, 1.0 - floorCutoff);
          out[idx] = Math.pow(Math.max(0, Math.min(1, norm)), gamma);
        }
      }
      return out;
    }

    const r = Math.max(0, Math.round(w - 1));
    if (r === 0) return strength;

    const temp = new Float32Array(width * height);
    const out = new Float32Array(width * height);

    for (let y = 0; y < height; y++) {
      const row = y * width;
      for (let x = 0; x < width; x++) {
        let maxV = 0;
        for (let k = -r; k <= r; k++) {
          const sx = Math.min(width - 1, Math.max(0, x + k));
          const v = strength[row + sx];
          if (v > maxV) maxV = v;
        }
        temp[row + x] = maxV;
      }
    }

    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        let maxV = 0;
        for (let k = -r; k <= r; k++) {
          const sy = Math.min(height - 1, Math.max(0, y + k));
          const v = temp[sy * width + x];
          if (v > maxV) maxV = v;
        }
        out[y * width + x] = maxV;
      }
    }
    return out;
  }

  function drawGridOverlay(ctx, width, height, gridMode, colorHex) {
    if (!gridMode || gridMode === 'none') return;
    const rgb = hexToRgb(colorHex);
    ctx.save();
    ctx.strokeStyle = `rgba(${rgb.r}, ${rgb.g}, ${rgb.b}, 0.32)`;
    ctx.lineWidth = 1;

    const divisions = gridMode === 'thirds' ? 3 : 4;
    ctx.beginPath();
    for (let i = 1; i < divisions; i++) {
      const x = (width * i) / divisions;
      const y = (height * i) / divisions;
      ctx.moveTo(x, 0);
      ctx.lineTo(x, height);
      ctx.moveTo(0, y);
      ctx.lineTo(width, y);
    }

    if (gridMode === 'quarters_diag') {
      ctx.moveTo(0, 0);
      ctx.lineTo(width, height);
      ctx.moveTo(width, 0);
      ctx.lineTo(0, height);
    }
    ctx.stroke();

    // Crisp 1px outer canvas boundary frame so aligning corners on Quest 3S doesn't hide canvas edges
    ctx.strokeStyle = `rgba(${rgb.r}, ${rgb.g}, ${rgb.b}, 0.68)`;
    ctx.lineWidth = 1.25;
    ctx.strokeRect(0.5, 0.5, width - 1, height - 1);
    ctx.restore();
  }

  function processImageToSketch(sourceImageData, settings, eraserMaskData) {
    const { width, height } = sourceImageData;
    const lum = extractLuminance(sourceImageData, Number(settings.contrast ?? 1.15));

    let strength =
      settings.mode === 'xdog'
        ? computeXDoG(lum, width, height, settings)
        : computeCleanContours(lum, width, height, settings);

    const cleanupPasses = Number(settings.speckleCleanup ?? 2);
    strength = removeSpeckleNoise(strength, width, height, cleanupPasses);

    strength = adjustLineWeight(strength, width, height, Number(settings.lineWeight ?? 0.65));

    const rgb = hexToRgb(settings.lineColor || '#00f0ff');
    const out = new ImageData(width, height);
    const dst = out.data;

    for (let i = 0, p = 0; i < strength.length; i++, p += 4) {
      let alpha = strength[i];
      if (eraserMaskData && eraserMaskData[p + 3] > 10) {
        alpha *= 1 - eraserMaskData[p + 3] / 255;
      }
      if (alpha < 0.04) {
        dst[p + 3] = 0;
      } else {
        dst[p] = rgb.r;
        dst[p + 1] = rgb.g;
        dst[p + 2] = rgb.b;
        dst[p + 3] = Math.min(255, Math.round(alpha * 255));
      }
    }

    return out;
  }

  global.SketchEngine = {
    processImageToSketch,
    drawGridOverlay,
    hexToRgb
  };
})(window);
