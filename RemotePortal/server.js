const http = require('http');
const https = require('https');
const fs = require('fs');
const path = require('path');
const os = require('os');
const crypto = require('crypto');
const { spawn } = require('child_process');

const PORT = Number(process.env.PORT || 8798);
const HOST = process.env.HOST || '127.0.0.1';
const FLEET_HOST = process.env.FLEET_HOST || '127.0.0.1';
const FLEET_PORT = Number(process.env.FLEET_PORT || 48910);

const BASE_DIR = __dirname;
const PUBLIC_DIR = path.join(BASE_DIR, 'public');
const LOCAL_APPDATA_DIR = path.join(process.env.LOCALAPPDATA || os.tmpdir(), 'RobloxFleetManager');
const CONFIG_PATH = fs.existsSync(LOCAL_APPDATA_DIR)
  ? path.join(LOCAL_APPDATA_DIR, 'remote-portal.json')
  : path.join(BASE_DIR, 'remote-portal.json');
const FLEET_LOCAL_CONFIG = path.join(LOCAL_APPDATA_DIR, 'config.json');

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.webmanifest': 'application/manifest+json; charset=utf-8',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.svg': 'image/svg+xml',
  '.ico': 'image/x-icon'
};

function hashPassword(password, salt) {
  return crypto.scryptSync(String(password), String(salt), 64).toString('hex');
}

function loadOrCreatePortalConfig() {
  fs.mkdirSync(path.dirname(CONFIG_PATH), { recursive: true });
  if (fs.existsSync(CONFIG_PATH)) {
    try {
      const parsed = JSON.parse(fs.readFileSync(CONFIG_PATH, 'utf8'));
      if (parsed && parsed.passwordHash && parsed.passwordSalt && parsed.sessionSecret) {
        return parsed;
      }
    } catch { }
  }
  const initialPassword = crypto.randomBytes(6).toString('base64url');
  const salt = crypto.randomBytes(16).toString('hex');
  const cfg = {
    passwordSalt: salt,
    passwordHash: hashPassword(initialPassword, salt),
    sessionSecret: crypto.randomBytes(32).toString('hex'),
    initialPlaintextHint: initialPassword,
    createdUtc: new Date().toISOString()
  };
  fs.writeFileSync(CONFIG_PATH, JSON.stringify(cfg, null, 2), 'utf8');
  return cfg;
}

let portalConfig = loadOrCreatePortalConfig();
const loginAttempts = new Map();

function getClientIp(req) {
  const cf = req.headers['cf-connecting-ip'];
  if (typeof cf === 'string' && cf.trim()) return cf.trim();
  const xff = req.headers['x-forwarded-for'];
  if (typeof xff === 'string' && xff.trim()) return xff.split(',')[0].trim();
  return req.socket?.remoteAddress || 'unknown';
}

function checkRateLimit(ip) {
  const now = Date.now();
  const entry = loginAttempts.get(ip);
  if (!entry || now > entry.resetAt) return true;
  return entry.count < 12;
}

function recordFailedLogin(ip) {
  const now = Date.now();
  const entry = loginAttempts.get(ip);
  if (!entry || now > entry.resetAt) {
    loginAttempts.set(ip, { count: 1, resetAt: now + 5 * 60 * 1000 });
  } else {
    entry.count++;
  }
}

function parseCookies(req) {
  const out = {};
  const raw = req.headers.cookie || '';
  for (const part of raw.split(';')) {
    const idx = part.indexOf('=');
    if (idx <= 0) continue;
    out[part.slice(0, idx).trim()] = decodeURIComponent(part.slice(idx + 1).trim());
  }
  return out;
}

function signSessionToken(payloadObj) {
  const payloadB64 = Buffer.from(JSON.stringify(payloadObj)).toString('base64url');
  const sig = crypto.createHmac('sha256', portalConfig.sessionSecret).update(payloadB64).digest('base64url');
  return `${payloadB64}.${sig}`;
}

function verifySessionToken(token) {
  if (!token || typeof token !== 'string') return null;
  const dot = token.indexOf('.');
  if (dot <= 0) return null;
  const payloadB64 = token.slice(0, dot);
  const sig = token.slice(dot + 1);
  const expected = crypto.createHmac('sha256', portalConfig.sessionSecret).update(payloadB64).digest('base64url');
  try {
    const a = Buffer.from(sig);
    const b = Buffer.from(expected);
    if (a.length !== b.length || !crypto.timingSafeEqual(a, b)) return null;
    const parsed = JSON.parse(Buffer.from(payloadB64, 'base64url').toString('utf8'));
    if (!parsed || typeof parsed.exp !== 'number' || Date.now() > parsed.exp) return null;
    return parsed;
  } catch {
    return null;
  }
}

function isAuthenticated(req) {
  const cookies = parseCookies(req);
  if (verifySessionToken(cookies.rfm_session)) return true;
  const auth = req.headers.authorization || '';
  return auth.startsWith('Bearer ') && !!verifySessionToken(auth.slice(7).trim());
}

function isHttpsRequest(req) {
  return String(req.headers['x-forwarded-proto'] || '').toLowerCase() === 'https';
}

function sendJson(res, status, data, extraHeaders = {}) {
  const body = Buffer.from(JSON.stringify(data));
  res.writeHead(status, {
    'Content-Type': 'application/json; charset=utf-8',
    'Cache-Control': 'no-store',
    'Content-Length': body.length,
    ...extraHeaders
  });
  res.end(body);
}

function readBody(req, maxBytes = 1024 * 1024) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let len = 0;
    req.on('data', (c) => {
      len += c.length;
      if (len > maxBytes) { req.destroy(); reject(new Error('Body too large')); return; }
      chunks.push(c);
    });
    req.on('end', () => resolve(Buffer.concat(chunks)));
    req.on('error', reject);
  });
}

async function readJsonBody(req) {
  const buf = await readBody(req);
  if (!buf.length) return {};
  try { return JSON.parse(buf.toString('utf8')); } catch { return {}; }
}

function fleetRequest(method, fleetPath, jsonPayload = null, timeoutMs = 10000) {
  return new Promise((resolve) => {
    const bodyBuf = jsonPayload != null ? Buffer.from(JSON.stringify(jsonPayload), 'utf8') : null;
    const headers = bodyBuf ? { 'Content-Type': 'application/json', 'Content-Length': bodyBuf.length } : {};
    const req = http.request(
      { hostname: FLEET_HOST, port: FLEET_PORT, path: fleetPath, method, headers, timeout: timeoutMs },
      (resp) => {
        const chunks = [];
        resp.on('data', (c) => chunks.push(c));
        resp.on('end', () => resolve({ ok: true, status: resp.statusCode || 200, contentType: resp.headers['content-type'] || '', buffer: Buffer.concat(chunks) }));
      }
    );
    req.on('timeout', () => { req.destroy(); resolve({ ok: false, offline: true, status: 503, error: 'Fleet API timeout' }); });
    req.on('error', (err) => resolve({ ok: false, offline: true, status: 503, error: err.message }));
    if (bodyBuf) req.write(bodyBuf);
    req.end();
  });
}

async function fleetJson(method, fleetPath, jsonPayload = null, timeoutMs = 10000) {
  const r = await fleetRequest(method, fleetPath, jsonPayload, timeoutMs);
  if (!r.ok) return { online: false, status: r.status, data: null, error: r.error };
  try { return { online: true, status: r.status, data: JSON.parse(r.buffer.toString('utf8')) }; }
  catch { return { online: true, status: r.status, data: null }; }
}

function findNewestFleetExe() {
  const parentRoot = path.resolve(BASE_DIR, '..');
  const candidates = [
    process.env.FLEET_EXE_PATH || '',
    path.join(parentRoot, 'RobloxFleetManager.exe'),
    path.join(parentRoot, 'bin', 'Release', 'net10.0-windows', 'win-x64', 'RobloxFleetManager.exe'),
    path.join(parentRoot, 'bin', 'Release', 'net10.0-windows', 'RobloxFleetManager.exe'),
    path.join(parentRoot, 'bin', 'Debug', 'net10.0-windows', 'RobloxFleetManager.exe')
  ].filter(Boolean);

  let best = null;
  let bestMtime = 0;
  for (const c of candidates) {
    try {
      if (fs.existsSync(c)) {
        const st = fs.statSync(c);
        if (st.mtimeMs > bestMtime) { bestMtime = st.mtimeMs; best = c; }
      }
    } catch { }
  }
  return best;
}

function readOfflineConfigSummary() {
  try {
    if (!fs.existsSync(FLEET_LOCAL_CONFIG)) return null;
    const cfg = JSON.parse(fs.readFileSync(FLEET_LOCAL_CONFIG, 'utf8'));
    const accounts = Array.isArray(cfg.Accounts) ? cfg.Accounts.map((a) => ({
      accountId: a.Id,
      username: a.Username,
      displayName: a.DisplayName,
      alias: a.Alias,
      userId: a.UserId,
      groupName: a.GroupName || 'Default',
      enabled: a.Enabled !== false,
      autoStartOnLaunch: !!a.AutoStartOnLaunch,
      alwaysNormalMode: !!a.AlwaysNormalMode,
      autoRestart: a.AutoRestart !== false,
      targetPlaceId: a.TargetPlaceId || 0,
      executorMode: a.ExecutorMode === 1 ? 'CleanNeverTouch' : 'AllowExecutor',
      isClean: a.ExecutorMode === 1,
      hasCookie: !!a.EncryptedCookie,
      pid: 0,
      status: 'Stopped',
      statusDetail: 'Fleet Offline',
      placeId: 0,
      jobId: '',
      ramMb: 0,
      cpuPercent: 0,
      executorConnected: false,
      focused: false,
      normalWindow: false,
      uptime: '--'
    })) : [];
    return {
      defaultPlaceId: cfg.DefaultPlaceId || 0,
      savedPlaces: Array.isArray(cfg.SavedPlaces) ? cfg.SavedPlaces : [],
      groups: [...new Set(accounts.map((a) => a.groupName))].sort(),
      accounts
    };
  } catch {
    return null;
  }
}

function fetchHttpsJson(url) {
  return new Promise((resolve) => {
    const req = https.get(url, { headers: { 'User-Agent': 'RobloxFleetPortal/1.0' }, timeout: 8000 }, (resp) => {
      const chunks = [];
      resp.on('data', (c) => chunks.push(c));
      resp.on('end', () => {
        try { resolve({ status: resp.statusCode || 200, data: JSON.parse(Buffer.concat(chunks).toString('utf8')) }); }
        catch { resolve({ status: 502, data: null }); }
      });
    });
    req.on('timeout', () => { req.destroy(); resolve({ status: 504, data: null }); });
    req.on('error', () => resolve({ status: 502, data: null }));
  });
}

function serveStaticFile(res, filePath) {
  if (!fs.existsSync(filePath) || fs.statSync(filePath).isDirectory()) {
    res.writeHead(404);
    res.end('Not found');
    return;
  }
  const ext = path.extname(filePath).toLowerCase();
  const stat = fs.statSync(filePath);
  res.writeHead(200, {
    'Content-Type': MIME_TYPES[ext] || 'application/octet-stream',
    'Content-Length': stat.size,
    'Cache-Control': ext === '.html' || ext === '.js' || ext === '.css' ? 'no-cache' : 'public, max-age=3600'
  });
  fs.createReadStream(filePath).pipe(res);
}

const server = http.createServer(async (req, res) => {
  const reqUrl = new URL(req.url || '/', `http://${req.headers.host || 'localhost'}`);
  const pathname = reqUrl.pathname;
  const method = req.method || 'GET';

  try {
    if (pathname === '/api/auth/status' && method === 'GET') {
      return sendJson(res, 200, { authenticated: isAuthenticated(req) });
    }

    if (pathname === '/api/auth/login' && method === 'POST') {
      const ip = getClientIp(req);
      if (!checkRateLimit(ip)) {
        return sendJson(res, 429, { error: 'Too many login attempts. Please wait a few minutes.' });
      }
      const body = await readJsonBody(req);
      const pw = String(body.password || '');
      const candidateHash = hashPassword(pw, portalConfig.passwordSalt);
      if (!crypto.timingSafeEqual(Buffer.from(candidateHash), Buffer.from(portalConfig.passwordHash))) {
        recordFailedLogin(ip);
        return sendJson(res, 401, { error: 'Wrong password.' });
      }
      loginAttempts.delete(ip);
      if (portalConfig.initialPlaintextHint) {
        delete portalConfig.initialPlaintextHint;
        try { fs.writeFileSync(CONFIG_PATH, JSON.stringify(portalConfig, null, 2), 'utf8'); } catch { }
      }
      const token = signSessionToken({ iat: Date.now(), exp: Date.now() + 30 * 24 * 60 * 60 * 1000 });
      const flags = [`rfm_session=${encodeURIComponent(token)}`, 'Path=/', 'HttpOnly', 'SameSite=Lax', `Max-Age=${30 * 24 * 60 * 60}`];
      if (isHttpsRequest(req)) flags.push('Secure');
      return sendJson(res, 200, { ok: true }, { 'Set-Cookie': flags.join('; ') });
    }

    if (pathname === '/api/auth/logout' && method === 'POST') {
      return sendJson(res, 200, { ok: true }, { 'Set-Cookie': 'rfm_session=; Path=/; HttpOnly; Max-Age=0' });
    }

    const staticMap = {
      '/': 'index.html',
      '/index.html': 'index.html',
      '/styles.css': 'styles.css',
      '/app.js': 'app.js',
      '/manifest.webmanifest': 'manifest.webmanifest',
      '/sw.js': 'sw.js',
      '/icon.png': 'icon.png'
    };
    if (staticMap[pathname]) {
      return serveStaticFile(res, path.join(PUBLIC_DIR, staticMap[pathname]));
    }

    if (!isAuthenticated(req)) {
      return sendJson(res, 401, { error: 'Unauthorized' });
    }

    if (pathname === '/api/auth/change-password' && method === 'POST') {
      const body = await readJsonBody(req);
      const cur = String(body.currentPassword || '');
      const next = String(body.newPassword || '');
      if (next.length < 6) return sendJson(res, 400, { error: 'New password must be at least 6 characters.' });
      const curHash = hashPassword(cur, portalConfig.passwordSalt);
      if (!crypto.timingSafeEqual(Buffer.from(curHash), Buffer.from(portalConfig.passwordHash))) {
        return sendJson(res, 401, { error: 'Current password is incorrect.' });
      }
      const newSalt = crypto.randomBytes(16).toString('hex');
      portalConfig = {
        passwordSalt: newSalt,
        passwordHash: hashPassword(next, newSalt),
        sessionSecret: crypto.randomBytes(32).toString('hex'),
        updatedUtc: new Date().toISOString()
      };
      fs.writeFileSync(CONFIG_PATH, JSON.stringify(portalConfig, null, 2), 'utf8');
      const token = signSessionToken({ iat: Date.now(), exp: Date.now() + 30 * 24 * 60 * 60 * 1000 });
      const flags = [`rfm_session=${encodeURIComponent(token)}`, 'Path=/', 'HttpOnly', 'SameSite=Lax', `Max-Age=${30 * 24 * 60 * 60}`];
      if (isHttpsRequest(req)) flags.push('Secure');
      return sendJson(res, 200, { ok: true }, { 'Set-Cookie': flags.join('; ') });
    }

    if (pathname === '/api/host' && method === 'GET') {
      const status = await fleetJson('GET', '/api/status', null, 1500);
      const exePath = findNewestFleetExe();
      return sendJson(res, 200, {
        hostname: os.hostname(),
        uptimeSec: Math.round(os.uptime()),
        totalMemGb: Math.round((os.totalmem() / 1073741824) * 10) / 10,
        freeMemGb: Math.round((os.freemem() / 1073741824) * 10) / 10,
        fleetOnline: status.online,
        fleetStatus: status.data,
        fleetExeFound: !!exePath
      });
    }

    if (pathname === '/api/host/start-fleet' && method === 'POST') {
      const check = await fleetJson('GET', '/api/status', null, 900);
      if (check.online) return sendJson(res, 200, { ok: true, alreadyRunning: true });
      const exePath = findNewestFleetExe();
      if (!exePath) return sendJson(res, 404, { error: 'RobloxFleetManager.exe not found on host PC.' });
      const child = spawn(exePath, [], { cwd: path.dirname(exePath), detached: true, stdio: 'ignore', windowsHide: false });
      child.unref();
      return sendJson(res, 200, { ok: true, launched: exePath });
    }

    if (pathname === '/api/fleet/overview' && method === 'GET') {
      const [statusR, accR] = await Promise.all([
        fleetJson('GET', '/api/status', null, 2000),
        fleetJson('GET', '/api/accounts', null, 2500)
      ]);
      if (!statusR.online) {
        return sendJson(res, 200, { fleetOnline: false, status: null, accountsData: readOfflineConfigSummary() });
      }
      return sendJson(res, 200, { fleetOnline: true, status: statusR.data, accountsData: accR.data });
    }

    if (pathname === '/api/fleet/viewport' && method === 'GET') {
      const r = await fleetRequest('GET', `/api/viewport${reqUrl.search || ''}`, null, 4000);
      if (!r.ok || r.status >= 400) return sendJson(res, r.status || 503, { error: r.error || 'Viewport unavailable' });
      res.writeHead(200, { 'Content-Type': r.contentType || 'image/jpeg', 'Cache-Control': 'no-store, no-cache', 'Content-Length': r.buffer.length });
      return res.end(r.buffer);
    }

    const proxyRoutes = {
      'POST /api/fleet/launch': '/api/launch',
      'POST /api/fleet/stop': '/api/stop',
      'POST /api/fleet/restart': '/api/restart',
      'POST /api/fleet/focus': '/api/focus',
      'POST /api/fleet/normal': '/api/normal',
      'POST /api/fleet/execute': '/api/execute',
      'POST /api/fleet/input': '/api/input',
      'POST /api/fleet/scripts/save': '/api/scripts/save',
      'GET /api/fleet/scripts': '/api/scripts',
      'GET /api/fleet/scripts/read': `/api/scripts/read${reqUrl.search || ''}`,
      'GET /api/fleet/logs': '/api/logs'
    };
    const routeKey = `${method} ${pathname}`;
    if (proxyRoutes[routeKey]) {
      const payload = method === 'POST' ? await readJsonBody(req) : null;
      const r = await fleetJson(method, proxyRoutes[routeKey], payload, method === 'POST' ? 12000 : 5000);
      if (!r.online) return sendJson(res, 503, { error: 'RobloxFleetManager is not running on host PC.' });
      return sendJson(res, r.status, r.data || {});
    }

    if (pathname === '/api/roblox/search' && method === 'GET') {
      const q = (reqUrl.searchParams.get('q') || '').trim();
      if (!q) return sendJson(res, 200, { games: [] });
      const sid = crypto.randomUUID();
      const r = await fetchHttpsJson(`https://apis.roblox.com/search-api/omni-search?searchQuery=${encodeURIComponent(q)}&sessionId=${sid}&pageType=all`);
      const games = [];
      for (const group of (r.data?.searchResults || [])) {
        for (const item of (group.contents || [])) {
          if (item.contentType === 'Game' && item.rootPlaceId) {
            games.push({ universeId: item.universeId, placeId: item.rootPlaceId, name: item.name, playerCount: item.playerCount || 0 });
          }
          if (games.length >= 16) break;
        }
        if (games.length >= 16) break;
      }
      if (games.length > 0) {
        const uids = games.map((g) => g.universeId).filter(Boolean).join(',');
        if (uids) {
          const thumbs = await fetchHttpsJson(`https://thumbnails.roblox.com/v1/games/icons?universeIds=${uids}&size=150x150&format=Png&isCircular=false`);
          const iconMap = new Map((thumbs.data?.data || []).map((t) => [t.targetId, t.imageUrl]));
          for (const g of games) g.iconUrl = iconMap.get(g.universeId) || '';
        }
      }
      return sendJson(res, 200, { games });
    }

    return sendJson(res, 404, { error: 'Not found' });
  } catch (err) {
    return sendJson(res, 500, { error: err?.message || 'Internal error' });
  }
});

server.listen(PORT, HOST, () => {
  console.log(`Roblox Fleet Remote Portal listening on http://${HOST}:${PORT}`);
  if (portalConfig.initialPlaintextHint) {
    console.log(`Initial login password: ${portalConfig.initialPlaintextHint}`);
  }
  console.log(`Portal config stored at: ${CONFIG_PATH}`);
});
