(function () {
  const MAX_WORKING_DIM = 1600;

  const els = {
    fileInput: document.getElementById('fileInput'),
    sampleBtn: document.getElementById('sampleBtn'),
    sketchTitle: document.getElementById('sketchTitle'),
    aspectSelect: document.getElementById('aspectSelect'),
    noiseSmoothing: document.getElementById('noiseSmoothing'),
    noiseSmoothingVal: document.getElementById('noiseSmoothingVal'),
    detailLevel: document.getElementById('detailLevel'),
    detailLevelVal: document.getElementById('detailLevelVal'),
    speckleCleanup: document.getElementById('speckleCleanup'),
    speckleCleanupVal: document.getElementById('speckleCleanupVal'),
    lineWeight: document.getElementById('lineWeight'),
    lineWeightVal: document.getElementById('lineWeightVal'),
    contrast: document.getElementById('contrast'),
    contrastVal: document.getElementById('contrastVal'),
    gridSelect: document.getElementById('gridSelect'),
    flipHorizontal: document.getElementById('flipHorizontal'),
    previewCanvas: document.getElementById('previewCanvas'),
    canvasViewport: document.getElementById('canvasViewport'),
    eraserToggleBtn: document.getElementById('eraserToggleBtn'),
    eraserSizeWrap: document.getElementById('eraserSizeWrap'),
    eraserSize: document.getElementById('eraserSize'),
    resetMaskBtn: document.getElementById('resetMaskBtn'),
    downloadPngBtn: document.getElementById('downloadPngBtn'),
    pushToQuestBtn: document.getElementById('pushToQuestBtn'),
    statusToast: document.getElementById('statusToast'),
    serverEndpointText: document.getElementById('serverEndpointText'),
    questSyncIp: document.getElementById('questSyncIp'),
    sketchCountBadge: document.getElementById('sketchCountBadge'),
    sketchList: document.getElementById('sketchList')
  };

  const state = {
    sourceImage: null,
    mode: 'contour',
    lineColor: '#00f0ff',
    eraserActive: false,
    isPaintingMask: false,
    peekReference: false
  };

  // Offscreen canvases for clean crop, eraser mask, and transparent export
  const sourceCanvas = document.createElement('canvas');
  const sourceCtx = sourceCanvas.getContext('2d', { willReadFrequently: true });

  const maskCanvas = document.createElement('canvas');
  const maskCtx = maskCanvas.getContext('2d', { willReadFrequently: true });

  const exportCanvas = document.createElement('canvas');
  const exportCtx = exportCanvas.getContext('2d');

  const previewCtx = els.previewCanvas.getContext('2d');

  function showToast(msg, isError = false) {
    els.statusToast.hidden = false;
    els.statusToast.textContent = msg;
    els.statusToast.style.borderColor = isError ? '#ff4d6d' : 'rgba(16, 232, 120, 0.45)';
    els.statusToast.style.color = isError ? '#ffb3c1' : '#a9ffd4';
    clearTimeout(showToast._timer);
    showToast._timer = setTimeout(() => {
      els.statusToast.hidden = true;
    }, 4500);
  }

  function getSettings() {
    return {
      mode: state.mode,
      noiseSmoothing: Number(els.noiseSmoothing.value),
      detailLevel: Number(els.detailLevel.value),
      speckleCleanup: Number(els.speckleCleanup.value),
      lineWeight: Number(els.lineWeight.value),
      contrast: Number(els.contrast.value),
      lineColor: state.lineColor,
      gridMode: els.gridSelect.value,
      flipHorizontal: els.flipHorizontal.checked,
      aspect: els.aspectSelect.value
    };
  }

  function prepareSourceBuffer() {
    if (!state.sourceImage) return;
    const imgW = state.sourceImage.naturalWidth || state.sourceImage.width;
    const imgH = state.sourceImage.naturalHeight || state.sourceImage.height;

    let cropX = 0;
    let cropY = 0;
    let cropW = imgW;
    let cropH = imgH;

    const aspectVal = els.aspectSelect.value;
    if (aspectVal !== 'original') {
      const targetRatio = Number(aspectVal);
      const currentRatio = imgW / imgH;
      if (currentRatio > targetRatio) {
        cropW = Math.round(imgH * targetRatio);
        cropX = Math.round((imgW - cropW) / 2);
      } else {
        cropH = Math.round(imgW / targetRatio);
        cropY = Math.round((imgH - cropH) / 2);
      }
    }

    const scale = Math.min(1, MAX_WORKING_DIM / Math.max(cropW, cropH));
    const outW = Math.max(64, Math.round(cropW * scale));
    const outH = Math.max(64, Math.round(cropH * scale));

    const dimsChanged = sourceCanvas.width !== outW || sourceCanvas.height !== outH;
    sourceCanvas.width = outW;
    sourceCanvas.height = outH;
    exportCanvas.width = outW;
    exportCanvas.height = outH;
    els.previewCanvas.width = outW;
    els.previewCanvas.height = outH;

    if (dimsChanged) {
      maskCanvas.width = outW;
      maskCanvas.height = outH;
      maskCtx.clearRect(0, 0, outW, outH);
    }

    sourceCtx.save();
    sourceCtx.clearRect(0, 0, outW, outH);
    if (els.flipHorizontal.checked) {
      sourceCtx.translate(outW, 0);
      sourceCtx.scale(-1, 1);
    }
    sourceCtx.drawImage(state.sourceImage, cropX, cropY, cropW, cropH, 0, 0, outW, outH);
    sourceCtx.restore();
  }

  let renderQueued = false;
  function scheduleRender() {
    if (renderQueued) return;
    renderQueued = true;
    requestAnimationFrame(() => {
      renderQueued = false;
      renderSketch();
    });
  }

  function renderSketch() {
    if (!state.sourceImage) return;
    const width = sourceCanvas.width;
    const height = sourceCanvas.height;
    const settings = getSettings();

    const srcData = sourceCtx.getImageData(0, 0, width, height);
    const maskData = maskCtx.getImageData(0, 0, width, height).data;

    const sketchImageData = window.SketchEngine.processImageToSketch(srcData, settings, maskData);

    exportCtx.clearRect(0, 0, width, height);
    exportCtx.putImageData(sketchImageData, 0, 0);

    if (settings.gridMode === 'frame_only') {
      const rgb = window.SketchEngine.hexToRgb(settings.lineColor);
      exportCtx.save();
      exportCtx.strokeStyle = `rgba(${rgb.r}, ${rgb.g}, ${rgb.b}, 0.72)`;
      exportCtx.lineWidth = 1.25;
      exportCtx.strokeRect(0.5, 0.5, width - 1, height - 1);
      exportCtx.restore();
    } else if (settings.gridMode !== 'none') {
      window.SketchEngine.drawGridOverlay(exportCtx, width, height, settings.gridMode, settings.lineColor);
    }

    previewCtx.clearRect(0, 0, width, height);
    if (state.peekReference) {
      previewCtx.globalAlpha = 0.85;
      previewCtx.drawImage(sourceCanvas, 0, 0);
      previewCtx.globalAlpha = 1.0;
    }
    previewCtx.drawImage(exportCanvas, 0, 0);
  }

  // Generate a rich painter's still life (vase, pear, drapery, noisy wallpaper texture) to demo noise removal!
  function loadGeneratedStillLife() {
    const c = document.createElement('canvas');
    c.width = 900;
    c.height = 1125; // 4:5 classic 16x20 canvas ratio
    const ctx = c.getContext('2d');

    // Background wall with subtle noisy grain (simulates camera/wallpaper noise that should smooth out!)
    const bgGrad = ctx.createLinearGradient(0, 0, 900, 1125);
    bgGrad.addColorStop(0, '#d8d2c7');
    bgGrad.addColorStop(1, '#9e9589');
    ctx.fillStyle = bgGrad;
    ctx.fillRect(0, 0, 900, 1125);

    for (let i = 0; i < 18000; i++) {
      const x = Math.random() * 900;
      const y = Math.random() * 1125;
      const v = 130 + Math.random() * 70;
      ctx.fillStyle = `rgba(${v},${v - 5},${v - 10},0.22)`;
      ctx.fillRect(x, y, 2, 2);
    }

    // Table plane
    ctx.fillStyle = '#6f5b49';
    ctx.beginPath();
    ctx.moveTo(0, 770);
    ctx.lineTo(900, 735);
    ctx.lineTo(900, 1125);
    ctx.lineTo(0, 1125);
    ctx.closePath();
    ctx.fill();

    // Cast shadows
    ctx.fillStyle = 'rgba(28, 22, 18, 0.55)';
    ctx.beginPath();
    ctx.ellipse(460, 825, 220, 42, -0.05, 0, Math.PI * 2);
    ctx.fill();

    // Ceramic Pitcher / Vase
    const vaseGrad = ctx.createLinearGradient(250, 280, 560, 800);
    vaseGrad.addColorStop(0, '#fdfbf7');
    vaseGrad.addColorStop(0.55, '#cfc8bc');
    vaseGrad.addColorStop(1, '#534d46');
    ctx.fillStyle = vaseGrad;
    ctx.beginPath();
    ctx.moveTo(355, 280);
    ctx.lineTo(475, 280);
    ctx.bezierCurveTo(465, 360, 575, 450, 560, 620);
    ctx.bezierCurveTo(548, 745, 490, 815, 415, 815);
    ctx.bezierCurveTo(340, 815, 282, 745, 270, 620);
    ctx.bezierCurveTo(255, 450, 365, 360, 355, 280);
    ctx.closePath();
    ctx.fill();

    // Vase lip ellipse & handle
    ctx.fillStyle = '#47413b';
    ctx.beginPath();
    ctx.ellipse(415, 280, 60, 16, 0, 0, Math.PI * 2);
    ctx.fill();

    ctx.strokeStyle = '#ece6dc';
    ctx.lineWidth = 22;
    ctx.beginPath();
    ctx.moveTo(470, 315);
    ctx.bezierCurveTo(605, 310, 620, 500, 540, 545);
    ctx.stroke();

    // Foreground Pear
    const pearGrad = ctx.createRadialGradient(595, 745, 18, 625, 790, 95);
    pearGrad.addColorStop(0, '#f3df7d');
    pearGrad.addColorStop(0.7, '#9ea844');
    pearGrad.addColorStop(1, '#4b5320');
    ctx.fillStyle = pearGrad;
    ctx.beginPath();
    ctx.moveTo(620, 680);
    ctx.bezierCurveTo(655, 680, 660, 730, 690, 775);
    ctx.bezierCurveTo(715, 825, 675, 875, 620, 875);
    ctx.bezierCurveTo(565, 875, 530, 825, 555, 775);
    ctx.bezierCurveTo(580, 730, 585, 680, 620, 680);
    ctx.closePath();
    ctx.fill();

    // Stem
    ctx.strokeStyle = '#3c2b1e';
    ctx.lineWidth = 7;
    ctx.beginPath();
    ctx.moveTo(620, 682);
    ctx.quadraticCurveTo(632, 650, 648, 642);
    ctx.stroke();

    // Apple on left
    const appleGrad = ctx.createRadialGradient(225, 780, 12, 245, 805, 75);
    appleGrad.addColorStop(0, '#f07b65');
    appleGrad.addColorStop(0.7, '#a82c26');
    appleGrad.addColorStop(1, '#4a1210');
    ctx.fillStyle = appleGrad;
    ctx.beginPath();
    ctx.arc(245, 810, 68, 0, Math.PI * 2);
    ctx.fill();

    const img = new Image();
    img.onload = () => {
      state.sourceImage = img;
      els.sketchTitle.value = 'Still Life Pitcher & Pear (16x20)';
      prepareSourceBuffer();
      scheduleRender();
    };
    img.src = c.toDataURL('image/jpeg', 0.92);
  }

  // Wire UI Events
  els.fileInput.addEventListener('change', (e) => {
    const file = e.target.files && e.target.files[0];
    if (!file) return;
    const reader = new FileReader();
    reader.onload = (ev) => {
      const img = new Image();
      img.onload = () => {
        state.sourceImage = img;
        const baseName = file.name.replace(/\.[^.]+$/, '');
        els.sketchTitle.value = baseName || 'Canvas Study';
        prepareSourceBuffer();
        scheduleRender();
      };
      img.src = ev.target.result;
    };
    reader.readAsDataURL(file);
  });

  els.sampleBtn.addEventListener('click', loadGeneratedStillLife);

  els.aspectSelect.addEventListener('change', () => {
    prepareSourceBuffer();
    scheduleRender();
  });

  els.flipHorizontal.addEventListener('change', () => {
    prepareSourceBuffer();
    scheduleRender();
  });

  document.querySelectorAll('.seg-btn').forEach((btn) => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.seg-btn').forEach((b) => b.classList.remove('active'));
      btn.classList.add('active');
      state.mode = btn.dataset.mode;
      scheduleRender();
    });
  });

  const sliderBindings = [
    ['noiseSmoothing', 'noiseSmoothingVal', (v) => Number(v).toFixed(1)],
    ['detailLevel', 'detailLevelVal', (v) => `${v}%`],
    ['speckleCleanup', 'speckleCleanupVal', (v) => `${v} ${Number(v) === 1 ? 'pass' : 'passes'}`],
    ['lineWeight', 'lineWeightVal', (v) => `${Number(v).toFixed(2)} px${Number(v) < 1 ? ' (Hairline)' : ''}`],
    ['contrast', 'contrastVal', (v) => `${Number(v).toFixed(2)}×`]
  ];

  for (const [inputId, labelId, fmt] of sliderBindings) {
    els[inputId].addEventListener('input', () => {
      els[labelId].textContent = fmt(els[inputId].value);
      scheduleRender();
    });
  }

  els.gridSelect.addEventListener('change', scheduleRender);

  document.querySelectorAll('.swatch').forEach((sw) => {
    sw.addEventListener('click', () => {
      document.querySelectorAll('.swatch').forEach((s) => s.classList.remove('active'));
      sw.classList.add('active');
      state.lineColor = sw.dataset.color;
      scheduleRender();
    });
  });

  // Surface background switcher + Hold to Peek original reference
  document.querySelectorAll('.bg-chip').forEach((chip) => {
    const bg = chip.dataset.bg;
    if (bg === 'compare-ref') {
      const startPeek = () => {
        state.peekReference = true;
        scheduleRender();
      };
      const stopPeek = () => {
        state.peekReference = false;
        scheduleRender();
      };
      chip.addEventListener('mousedown', startPeek);
      chip.addEventListener('mouseup', stopPeek);
      chip.addEventListener('mouseleave', stopPeek);
      chip.addEventListener('touchstart', (e) => {
        e.preventDefault();
        startPeek();
      });
      chip.addEventListener('touchend', stopPeek);
    } else {
      chip.addEventListener('click', () => {
        document.querySelectorAll('.bg-chip').forEach((c) => {
          if (c.dataset.bg !== 'compare-ref') c.classList.remove('active');
        });
        chip.classList.add('active');
        els.canvasViewport.className = `canvas-viewport surface-${bg}`;
      });
    }
  });

  // Touch-up Eraser on Preview Canvas
  els.eraserToggleBtn.addEventListener('click', () => {
    state.eraserActive = !state.eraserActive;
    els.eraserToggleBtn.classList.toggle('active', state.eraserActive);
    els.eraserToggleBtn.textContent = state.eraserActive ? 'Touch-up Eraser: ON' : 'Touch-up Eraser: Off';
    els.eraserSizeWrap.hidden = !state.eraserActive;
    els.previewCanvas.classList.toggle('eraser-cursor', state.eraserActive);
  });

  els.resetMaskBtn.addEventListener('click', () => {
    maskCtx.clearRect(0, 0, maskCanvas.width, maskCanvas.height);
    scheduleRender();
  });

  function paintEraserAtEvent(e) {
    if (!state.eraserActive || !state.isPaintingMask) return;
    const rect = els.previewCanvas.getBoundingClientRect();
    const clientX = e.touches ? e.touches[0].clientX : e.clientX;
    const clientY = e.touches ? e.touches[0].clientY : e.clientY;
    const x = ((clientX - rect.left) / rect.width) * maskCanvas.width;
    const y = ((clientY - rect.top) / rect.height) * maskCanvas.height;
    const r = Number(els.eraserSize.value);

    maskCtx.fillStyle = 'rgba(255,255,255,1)';
    maskCtx.beginPath();
    maskCtx.arc(x, y, r, 0, Math.PI * 2);
    maskCtx.fill();
    scheduleRender();
  }

  els.previewCanvas.addEventListener('mousedown', (e) => {
    if (!state.eraserActive) return;
    state.isPaintingMask = true;
    paintEraserAtEvent(e);
  });
  window.addEventListener('mousemove', paintEraserAtEvent);
  window.addEventListener('mouseup', () => {
    state.isPaintingMask = false;
  });

  els.previewCanvas.addEventListener('touchstart', (e) => {
    if (!state.eraserActive) return;
    e.preventDefault();
    state.isPaintingMask = true;
    paintEraserAtEvent(e);
  });
  els.previewCanvas.addEventListener('touchmove', (e) => {
    if (!state.eraserActive) return;
    e.preventDefault();
    paintEraserAtEvent(e);
  });
  window.addEventListener('touchend', () => {
    state.isPaintingMask = false;
  });

  // Download transparent PNG directly
  els.downloadPngBtn.addEventListener('click', () => {
    const url = exportCanvas.toDataURL('image/png');
    const a = document.createElement('a');
    const slug = (els.sketchTitle.value || 'canvas-sketch').toLowerCase().replace(/[^a-z0-9]+/g, '-');
    a.href = url;
    a.download = `${slug}-quest3s.png`;
    a.click();
    showToast('Downloaded transparent sketch PNG ready for Quest 3S!');
  });

  // Push to Quest Sync Server
  els.pushToQuestBtn.addEventListener('click', async () => {
    try {
      els.pushToQuestBtn.disabled = true;
      els.pushToQuestBtn.textContent = 'Sending to Quest 3S...';
      const payload = {
        title: els.sketchTitle.value || 'Canvas Study',
        width: exportCanvas.width,
        height: exportCanvas.height,
        settings: getSettings(),
        sketchDataUrl: exportCanvas.toDataURL('image/png'),
        referenceDataUrl: sourceCanvas.toDataURL('image/jpeg', 0.85)
      };

      const res = await fetch('/api/sketches', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(payload)
      });
      const data = await res.json();
      if (!res.ok) throw new Error(data.error || 'Failed to sync');
      showToast(`Synced "${data.sketch.title}"! Ready to pull & lock in Quest 3S.`);
      await refreshServerQueue();
    } catch (err) {
      showToast(err.message, true);
    } finally {
      els.pushToQuestBtn.disabled = false;
      els.pushToQuestBtn.textContent = 'Send to Meta Quest 3S';
    }
  });

  async function refreshServerQueue() {
    try {
      const [statusRes, listRes] = await Promise.all([fetch('/api/status'), fetch('/api/sketches')]);
      const status = await statusRes.json();
      const list = await listRes.json();

      const primaryLan =
        status.lanAddresses && status.lanAddresses.length > 0
          ? `http://${status.lanAddresses[0].address}:${status.port}`
          : window.location.origin;

      els.serverEndpointText.textContent = `Quest Sync URL: ${primaryLan}`;
      els.questSyncIp.textContent = primaryLan;
      els.sketchCountBadge.textContent = String(list.sketches.length);

      if (!list.sketches.length) {
        els.sketchList.innerHTML =
          '<p class="empty-state">No sketches pushed yet. Click "Send to Meta Quest 3S" to queue one.</p>';
        return;
      }

      els.sketchList.innerHTML = '';
      for (const item of list.sketches) {
        const isLatest = item.id === list.latestId;
        const card = document.createElement('div');
        card.className = `sketch-card${isLatest ? ' active-latest' : ''}`;
        card.innerHTML = `
          <img class="sketch-thumb" src="${item.sketchUrl}" alt="${item.title}" />
          <div class="sketch-meta">
            <h4>${item.title} ${isLatest ? '• Active' : ''}</h4>
            <p>${item.width}×${item.height}px</p>
            <div class="card-actions">
              ${
                !isLatest
                  ? `<button class="btn btn-secondary btn-sm" data-activate="${item.id}">Set Active</button>`
                  : ''
              }
              <button class="btn btn-ghost btn-sm" data-delete="${item.id}">Delete</button>
            </div>
          </div>
        `;
        els.sketchList.appendChild(card);
      }

      els.sketchList.querySelectorAll('[data-activate]').forEach((btn) => {
        btn.addEventListener('click', async () => {
          await fetch(`/api/sketches/${btn.dataset.activate}/activate`, { method: 'POST' });
          await refreshServerQueue();
          showToast('Updated active Quest 3S sketch!');
        });
      });

      els.sketchList.querySelectorAll('[data-delete]').forEach((btn) => {
        btn.addEventListener('click', async () => {
          await fetch(`/api/sketches/${btn.dataset.delete}`, { method: 'DELETE' });
          await refreshServerQueue();
        });
      });
    } catch (_) {
      els.serverEndpointText.textContent = 'Offline / Local Mode';
    }
  }

  loadGeneratedStillLife();
  refreshServerQueue();
})();
