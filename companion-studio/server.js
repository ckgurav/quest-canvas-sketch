const http = require('http');
const fs = require('fs');
const path = require('path');
const os = require('os');
const dgram = require('dgram');
const crypto = require('crypto');
const { execFile } = require('child_process');

const PORT = Number(process.env.PORT || 8787);
const UDP_DISCOVERY_PORT = Number(process.env.UDP_PORT || 41234);
const PUBLIC_DIR = path.join(__dirname, 'public');
const STORAGE_DIR = path.join(__dirname, 'storage');
const INDEX_FILE = path.join(STORAGE_DIR, 'index.json');

fs.mkdirSync(STORAGE_DIR, { recursive: true });

function loadIndex() {
  try {
    if (fs.existsSync(INDEX_FILE)) {
      return JSON.parse(fs.readFileSync(INDEX_FILE, 'utf8'));
    }
  } catch (err) {
    console.error('Failed to read index.json, starting fresh:', err.message);
  }
  return { latestId: null, revision: 0, sketches: [] };
}

function saveIndex(index) {
  fs.writeFileSync(INDEX_FILE, JSON.stringify(index, null, 2), 'utf8');
}

let store = loadIndex();

function computeBroadcastAddress(ip, netmask) {
  if (!ip || !netmask) return null;
  const ipParts = ip.split('.').map(Number);
  const maskParts = netmask.split('.').map(Number);
  if (ipParts.length !== 4 || maskParts.length !== 4) return null;
  if (maskParts.every((m) => m === 255)) return null; // Point-to-point VPN tunnel
  const bcast = ipParts.map((octet, i) => (octet | (~maskParts[i] & 255)));
  return bcast.join('.');
}

function isRealWifiInterface(name, net) {
  if (/^(utun|tun|tap|ppp|ipsec|gif|stf|lo|llw|awdl|bridge)/i.test(name)) {
    return false;
  }
  if (net.netmask === '255.255.255.255') {
    return false; // Point-to-point VPN interface
  }
  return true;
}

function getLanAddresses() {
  const interfaces = os.networkInterfaces();
  const wifiList = [];
  const fallbackList = [];

  for (const name of Object.keys(interfaces)) {
    for (const net of interfaces[name] || []) {
      if (net.family === 'IPv4' && !net.internal) {
        const entry = {
          name,
          address: net.address,
          netmask: net.netmask,
          broadcast: computeBroadcastAddress(net.address, net.netmask)
        };
        if (isRealWifiInterface(name, net)) {
          // Prioritize en0 (macOS Wi-Fi) first
          if (name === 'en0') wifiList.unshift(entry);
          else wifiList.push(entry);
        } else {
          fallbackList.push(entry);
        }
      }
    }
  }
  return [...wifiList, ...fallbackList];
}

// Optional USB ADB push bridge: if Quest 3S happens to be plugged in via USB-C and VPN blocks Wi-Fi, push directly too!
function tryAdbPushSketch(localSketchPngPath, metaRecord) {
  const adbCandidates = ['/opt/homebrew/bin/adb', '/usr/local/bin/adb', 'adb'];
  const adbBin = adbCandidates.find((p) => p === 'adb' || fs.existsSync(p));
  if (!adbBin) return;

  const remoteDir = '/sdcard/Android/data/com.canvastrace.quest3s/files/Sketches';
  const remotePng = `${remoteDir}/companion_live.png`;
  const remoteMeta = `${remoteDir}/companion_live.json`;
  const localMetaTmp = path.join(os.tmpdir(), 'companion_live.json');

  try {
    fs.writeFileSync(localMetaTmp, JSON.stringify(metaRecord, null, 2), 'utf8');
  } catch (_) {
    return;
  }

  execFile(adbBin, ['shell', `mkdir -p ${remoteDir}`], { timeout: 3000 }, (err) => {
    if (err) return;
    execFile(adbBin, ['push', localSketchPngPath, remotePng], { timeout: 6000 }, () => {
      execFile(adbBin, ['push', localMetaTmp, remoteMeta], { timeout: 3000 }, () => {});
    });
  });
}

function decodeDataUrl(dataUrl) {
  const match = /^data:image\/(png|jpeg|jpg|webp);base64,(.+)$/i.exec(dataUrl || '');
  if (!match) {
    throw new Error('Invalid image data URL');
  }
  return {
    ext: match[1].toLowerCase() === 'jpg' ? 'jpeg' : match[1].toLowerCase(),
    buffer: Buffer.from(match[2], 'base64')
  };
}

function sendJson(res, statusCode, payload) {
  const body = JSON.stringify(payload);
  res.writeHead(statusCode, {
    'Content-Type': 'application/json; charset=utf-8',
    'Access-Control-Allow-Origin': '*',
    'Access-Control-Allow-Methods': 'GET, POST, DELETE, OPTIONS',
    'Access-Control-Allow-Headers': 'Content-Type',
    'Cache-Control': 'no-store'
  });
  res.end(body);
}

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.webp': 'image/webp',
  '.svg': 'image/svg+xml'
};

function serveFile(res, filePath) {
  if (!fs.existsSync(filePath) || fs.statSync(filePath).isDirectory()) {
    sendJson(res, 404, { error: 'File not found' });
    return;
  }
  const ext = path.extname(filePath).toLowerCase();
  const mime = MIME_TYPES[ext] || 'application/octet-stream';
  res.writeHead(200, {
    'Content-Type': mime,
    'Access-Control-Allow-Origin': '*',
    'Cache-Control': 'no-store'
  });
  fs.createReadStream(filePath).pipe(res);
}

function enrichSketch(item, reqHost) {
  if (!item) return null;
  const lan = getLanAddresses();
  const fallbackHost = lan.length > 0 ? `${lan[0].address}:${PORT}` : `localhost:${PORT}`;
  const cleanHost = reqHost && !reqHost.startsWith('localhost') && !reqHost.startsWith('127.') ? reqHost : fallbackHost;
  const baseUrl = `http://${cleanHost}`;
  return {
    ...item,
    sketchUrl: `${baseUrl}/storage/${item.id}/sketch.png`,
    referenceUrl: item.hasReference ? `${baseUrl}/storage/${item.id}/reference.png` : null
  };
}

function readJsonBody(req, maxBytes = 35 * 1024 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let total = 0;
    req.on('data', (chunk) => {
      total += chunk.length;
      if (total > maxBytes) {
        reject(new Error('Payload too large (max 35MB)'));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => {
      try {
        const raw = Buffer.concat(chunks).toString('utf8');
        resolve(JSON.parse(raw || '{}'));
      } catch (err) {
        reject(new Error('Invalid JSON payload'));
      }
    });
    req.on('error', reject);
  });
}

let udpSocket = null;
function startUdpDiscovery() {
  try {
    udpSocket = dgram.createSocket({ type: 'udp4', reuseAddr: true });
    udpSocket.on('error', (err) => {
      console.warn('UDP discovery disabled:', err.message);
    });
    udpSocket.on('message', (msg, rinfo) => {
      const text = msg.toString('utf8').trim();
      if (text === 'CANVASTRACE_DISCOVER') {
        const reply = JSON.stringify({
          service: 'CanvasTraceCompanion',
          hostname: os.hostname(),
          httpPort: PORT,
          revision: store.revision,
          latestId: store.latestId
        });
        udpSocket.send(Buffer.from(reply), rinfo.port, rinfo.address);
      }
    });
    udpSocket.bind(UDP_DISCOVERY_PORT, () => {
      try {
        udpSocket.setBroadcast(true);
      } catch (_) {}
      // Periodic LAN subnet beacon every 2.5s so Quest finds this Mac even with VPN active!
      setInterval(broadcastUpdatePing, 2500).unref();
    });
  } catch (err) {
    console.warn('Could not start UDP discovery socket:', err.message);
  }
}

function broadcastUpdatePing() {
  if (!udpSocket) return;
  const payload = Buffer.from(
    JSON.stringify({
      service: 'CanvasTraceCompanion',
      event: 'SKETCH_BEACON',
      hostname: os.hostname(),
      httpPort: PORT,
      revision: store.revision,
      latestId: store.latestId
    })
  );
  const targets = new Set(['255.255.255.255']);
  for (const net of getLanAddresses()) {
    if (net.broadcast) targets.add(net.broadcast);
  }
  for (const addr of targets) {
    try {
      udpSocket.send(payload, UDP_DISCOVERY_PORT, addr);
    } catch (_) {}
  }
}

const server = http.createServer(async (req, res) => {
  if (req.method === 'OPTIONS') {
    res.writeHead(204, {
      'Access-Control-Allow-Origin': '*',
      'Access-Control-Allow-Methods': 'GET, POST, DELETE, OPTIONS',
      'Access-Control-Allow-Headers': 'Content-Type'
    });
    res.end();
    return;
  }

  const parsedUrl = new URL(req.url, `http://${req.headers.host || `localhost:${PORT}`}`);
  const pathname = parsedUrl.pathname;
  const reqHost = req.headers.host || `localhost:${PORT}`;

  try {
    if (req.method === 'GET' && pathname === '/api/status') {
      const lan = getLanAddresses();
      const latest = store.sketches.find((s) => s.id === store.latestId) || store.sketches[0] || null;
      sendJson(res, 200, {
        ok: true,
        service: 'CanvasTraceCompanion',
        hostname: os.hostname(),
        port: PORT,
        udpDiscoveryPort: UDP_DISCOVERY_PORT,
        lanAddresses: lan,
        revision: store.revision,
        sketchCount: store.sketches.length,
        latest: enrichSketch(latest, reqHost)
      });
      return;
    }

    if (req.method === 'GET' && pathname === '/api/sketches') {
      sendJson(res, 200, {
        revision: store.revision,
        latestId: store.latestId,
        sketches: store.sketches.map((s) => enrichSketch(s, reqHost))
      });
      return;
    }

    if (req.method === 'GET' && pathname === '/api/latest') {
      const latest = store.sketches.find((s) => s.id === store.latestId) || store.sketches[0] || null;
      if (!latest) {
        sendJson(res, 404, { error: 'No sketches pushed yet' });
        return;
      }
      sendJson(res, 200, {
        revision: store.revision,
        sketch: enrichSketch(latest, reqHost)
      });
      return;
    }

    if (req.method === 'POST' && pathname === '/api/sketches') {
      const body = await readJsonBody(req);
      if (!body.sketchDataUrl) {
        sendJson(res, 400, { error: 'sketchDataUrl is required' });
        return;
      }

      const id = crypto.randomBytes(4).toString('hex');
      const itemDir = path.join(STORAGE_DIR, id);
      fs.mkdirSync(itemDir, { recursive: true });

      const sketchDecoded = decodeDataUrl(body.sketchDataUrl);
      const sketchPngPath = path.join(itemDir, 'sketch.png');
      fs.writeFileSync(sketchPngPath, sketchDecoded.buffer);

      let hasReference = false;
      if (body.referenceDataUrl) {
        const refDecoded = decodeDataUrl(body.referenceDataUrl);
        fs.writeFileSync(path.join(itemDir, 'reference.png'), refDecoded.buffer);
        hasReference = true;
      }

      const width = Number(body.width) || 1024;
      const height = Number(body.height) || 1024;
      const record = {
        id,
        title: String(body.title || 'Untitled Canvas Sketch').slice(0, 80),
        width,
        height,
        aspectRatio: Number((width / height).toFixed(4)),
        hasReference,
        settings: body.settings || {},
        revision: store.revision + 1,
        createdAt: new Date().toISOString()
      };

      fs.writeFileSync(path.join(itemDir, 'meta.json'), JSON.stringify(record, null, 2), 'utf8');

      store.sketches.unshift(record);
      if (store.sketches.length > 30) {
        const removed = store.sketches.splice(30);
        for (const old of removed) {
          fs.rmSync(path.join(STORAGE_DIR, old.id), { recursive: true, force: true });
        }
      }
      store.latestId = id;
      store.revision += 1;
      saveIndex(store);
      broadcastUpdatePing();
      tryAdbPushSketch(sketchPngPath, record);

      sendJson(res, 201, {
        ok: true,
        revision: store.revision,
        sketch: enrichSketch(record, reqHost)
      });
      return;
    }

    if (req.method === 'POST' && pathname.startsWith('/api/sketches/') && pathname.endsWith('/activate')) {
      const id = pathname.split('/')[3];
      const target = store.sketches.find((s) => s.id === id);
      if (!target) {
        sendJson(res, 404, { error: 'Sketch not found' });
        return;
      }
      store.latestId = id;
      store.revision += 1;
      target.revision = store.revision;
      saveIndex(store);
      broadcastUpdatePing();
      tryAdbPushSketch(path.join(STORAGE_DIR, id, 'sketch.png'), target);

      sendJson(res, 200, {
        ok: true,
        revision: store.revision,
        sketch: enrichSketch(target, reqHost)
      });
      return;
    }

    if (req.method === 'DELETE' && pathname.startsWith('/api/sketches/')) {
      const id = pathname.split('/')[3];
      const idx = store.sketches.findIndex((s) => s.id === id);
      if (idx === -1) {
        sendJson(res, 404, { error: 'Sketch not found' });
        return;
      }
      store.sketches.splice(idx, 1);
      fs.rmSync(path.join(STORAGE_DIR, id), { recursive: true, force: true });
      if (store.latestId === id) {
        store.latestId = store.sketches[0] ? store.sketches[0].id : null;
      }
      store.revision += 1;
      saveIndex(store);
      broadcastUpdatePing();
      sendJson(res, 200, { ok: true, revision: store.revision, latestId: store.latestId });
      return;
    }

    if (req.method === 'GET' && pathname.startsWith('/storage/')) {
      const rel = pathname.replace(/^\/storage\//, '');
      const safePath = path.normalize(path.join(STORAGE_DIR, rel));
      if (!safePath.startsWith(STORAGE_DIR)) {
        sendJson(res, 403, { error: 'Forbidden' });
        return;
      }
      serveFile(res, safePath);
      return;
    }

    const assetRel = pathname === '/' ? 'index.html' : pathname.replace(/^\/+/, '');
    const safePublicPath = path.normalize(path.join(PUBLIC_DIR, assetRel));
    if (!safePublicPath.startsWith(PUBLIC_DIR)) {
      sendJson(res, 403, { error: 'Forbidden' });
      return;
    }
    serveFile(res, safePublicPath);
  } catch (err) {
    console.error('Request error:', err);
    sendJson(res, 500, { error: err.message || 'Internal Server Error' });
  }
});

if (require.main === module) {
  startUdpDiscovery();
  server.listen(PORT, '0.0.0.0', () => {
    const lan = getLanAddresses();
    console.log('\n========================================================');
    console.log('  CanvasTrace Companion Studio & Quest 3S Sync Server');
    console.log('========================================================');
    console.log(`  Local Studio:   http://localhost:${PORT}`);
    for (const item of lan) {
      console.log(`  Wi-Fi / Quest:  http://${item.address}:${PORT}  (${item.name})`);
    }
    console.log(`  UDP Discovery:  Port ${UDP_DISCOVERY_PORT} (subnet beacon active)`);
    console.log('========================================================\n');
  });
}

module.exports = { server, getLanAddresses };
