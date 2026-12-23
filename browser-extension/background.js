// KeyFlow MV3 background router.
//
// The service worker is not allowed to stay alive on its own, and timers inside a hidden/sleeping
// music tab can be throttled or frozen. Three rules keep the bridge usable after hours of idling:
//   1. offscreen.js sends a message every second, resetting the MV3 idle timer even when the page is quiet;
//   2. a top-level tab gets ONE canonical token per browser tab, remembered across origin changes
//      and worker restarts, so the native app's saved token does not go stale when sessionStorage rotates;
//   3. dead ports are never polled forever.  Only a real action wakes the owning tab, by reloading it
//      once the renderer is gone, then delivering the still-pending action to the new content script.
const BRIDGE = 'http://127.0.0.1:17890';
const OFFSCREEN_URL = 'offscreen.html';
const KEEPALIVE_PORT = 'keyflow-keepalive';
const STORE_KEY = 'keyflowIdentityV1';
const RELOAD_GRACE_MS = 1400;     // let an ordinary navigation install its new content script first
const UNACKED_MS = 2200;          // a live port that stays silent this long is treated as frozen
const RELOAD_COOLDOWN_MS = 4500;  // never hammer a tab that is still loading

const tabs = new Map();           // canonical token -> tab entry (top frame and media iframes)
const pending = new Map();        // canonical token -> { msg, port, sentAt, tries }
const deadPorts = new WeakSet();
let canonByTab = {};              // chrome tabId (string) -> canonical token
let canonByRaw = {};              // content-script raw token -> canonical token (survives restarts)
let storeReadyResolve;
const storeReady = new Promise(function (resolve) { storeReadyResolve = resolve; });
let busy = false;

try {
  chrome.storage.local.get([STORE_KEY], function (result) {
    try {
      void chrome.runtime.lastError;
      const saved = result && result[STORE_KEY];
      if (saved) {
        canonByTab = saved.byTab || {};
        canonByRaw = saved.byRaw || {};
      }
    } catch (e) { }
    storeReadyResolve();
  });
} catch (e) { storeReadyResolve(); }

function persistIdentity() {
  try {
    const data = {};
    data[STORE_KEY] = { byTab: canonByTab, byRaw: canonByRaw };
    chrome.storage.local.set(data, function () { try { void chrome.runtime.lastError; } catch (e) { } });
  } catch (e) { }
}

// ---------- keep this worker alive without help from the page ----------
let offscreenCreating = null;
function ensureOffscreen() {
  if (!chrome.offscreen || typeof chrome.offscreen.createDocument !== 'function') return Promise.resolve();
  if (offscreenCreating) return offscreenCreating;
  offscreenCreating = (async function () {
    try {
      if (chrome.runtime.getContexts) {
        const contexts = await chrome.runtime.getContexts({ contextTypes: ['OFFSCREEN_DOCUMENT'] });
        if (contexts && contexts.length) return;
      }
    } catch (e) { }
    let lastError = null;
    // WORKERS is the exact reason on current Chromium.  BLOBS is the fallback for older builds.
    for (const reason of ['WORKERS', 'BLOBS']) {
      try {
        await chrome.offscreen.createDocument({
          url: OFFSCREEN_URL,
          reasons: [reason],
          justification: 'Keeps the local KeyFlow media-control bridge responsive while the music tab is idle.'
        });
        return;
      } catch (e) { lastError = e; }
    }
    try { console.warn('KeyFlow offscreen unavailable: ' + String(lastError)); } catch (e) { }
  })().then(function () { offscreenCreating = null; }, function () { offscreenCreating = null; });
  return offscreenCreating;
}
ensureOffscreen();

// Loading/reloading an unpacked extension does not retroactively inject its declared content
// scripts into tabs that are already open.  Inject once into those tabs ourselves, so restoring
// the bridge takes effect immediately without refreshing or activating the user's music tab.
let injectingOpenTabs = false;
function injectIntoOpenTabs() {
  if (injectingOpenTabs || !chrome.scripting || !chrome.tabs) return;
  injectingOpenTabs = true;
  try {
    chrome.tabs.query({}, function (list) {
      try { void chrome.runtime.lastError; } catch (e) { }
      for (const tab of (list || [])) {
        if (tab.id == null || !/^https?:\/\//i.test(tab.url || '')) continue;
        try {
          chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ['content.js'] }, function () {
            try { void chrome.runtime.lastError; } catch (e) { }
          });
        } catch (e) { }
      }
      injectingOpenTabs = false;
    });
  } catch (e) { injectingOpenTabs = false; }
}
setTimeout(injectIntoOpenTabs, 80);

chrome.runtime.onMessage.addListener(function (msg) {
  // The offscreen document's periodic message is itself the keepalive.  Receiving it resets the idle timer.
  if (msg && msg.type === 'keyflow-keepalive') return;
});

// On a worker restart, ask every live content script to re-attach immediately.  This does not rely on
// the page's reconnect timer, which may be delayed by background-tab throttling.
function pokeTabs() {
  try {
    chrome.tabs.query({}, function (list) {
      try { void chrome.runtime.lastError; } catch (e) { }
      (list || []).forEach(function (tab) {
        if (tab.id == null) return;
        try {
          chrome.tabs.sendMessage(tab.id, { type: 'keyflow-poke' }, function () { try { void chrome.runtime.lastError; } catch (e) { } });
        } catch (e) { }
      });
    });
  } catch (e) { }
}
setTimeout(pokeTabs, 250);

// ---------- canonical tab identity ----------
function canonicalTopToken(raw, tabId) {
  const id = String(tabId);
  let key = canonByTab[id];
  let dirty = false;
  if (!key) {
    key = canonByRaw[raw] || raw;
    const occupant = tabs.get(key);
    // A duplicated tab inherits sessionStorage, including the raw token.  It is a different tab and
    // must not overwrite the original's entry.
    if (occupant && occupant.tabId != null && occupant.tabId !== tabId) key = raw + '~' + id;
    canonByTab[id] = key;
    dirty = true;
  }
  // Remember every raw token this tab has used.  After an origin change/restore the new document
  // presents a new raw token, which aliases back to the token KeyFlow originally saved.
  if (!canonByRaw[raw]) { canonByRaw[raw] = key; dirty = true; }
  if (dirty) persistIdentity();
  return key;
}

// ---------- ports ----------
chrome.runtime.onConnect.addListener(function (port) {
  if (port.name === KEEPALIVE_PORT) {
    port.onMessage.addListener(function () { });
    port.onDisconnect.addListener(function () { try { void chrome.runtime.lastError; } catch (e) { } });
    return;
  }
  if (port.name !== 'keyflow-tab') return;
  let portKey = null;
  port.onMessage.addListener(function (msg) {
    if (!msg || !msg.token) return;
    if (msg.type === 'state') {
      storeReady.then(function () { portKey = onState(port, msg); });
    } else if (msg.type === 'ack') {
      storeReady.then(function () { onAck(port, msg, portKey); });
    }
  });
  port.onDisconnect.addListener(function () {
    deadPorts.add(port);
    dropPort(port);
  });
});

function onState(port, msg) {
  const tabId = port.sender && port.sender.tab && port.sender.tab.id != null ? port.sender.tab.id : null;
  const top = msg.top === true;
  const raw = msg.token;
  // Only the top frame is the drag target.  Sub-frames keep their own raw token and never alias to
  // the tab's canonical token.
  const key = (top && tabId != null) ? canonicalTopToken(raw, tabId) : raw;
  const now = Date.now();
  let e = tabs.get(key);
  if (!e) {
    e = { key: key, tabId: tabId, port: null, raw: raw, title: '', playing: false, capable: false, url: '', lastSeen: 0, disconnectedAt: 0, lastWake: 0, top: top };
    tabs.set(key, e);
  }
  if (e.tabId == null && tabId != null) e.tabId = tabId;
  if (top) e.top = true;
  const newPort = e.port !== port;
  e.port = deadPorts.has(port) ? null : port;
  e.raw = raw;
  e.title = msg.title || '';
  e.playing = !!msg.playing;
  e.capable = !!msg.capable;
  e.url = msg.href || e.url || '';
  e.lastSeen = now;
  if (!e.port) e.disconnectedAt = now; else e.disconnectedAt = 0;
  if (e.port && newPort) {
    // The tab woke up/reloaded while KeyFlow was still waiting for an answer: hand the queued
    // action to the new document.  Its own lastId starts at zero, so the same id is processed anew.
    const q = pending.get(key);
    if (q && (msg.capable || e.capable)) deliver(e, q);
  }
  return key;
}

function dropPort(port) {
  for (const entry of Array.from(tabs.entries())) {
    const key = entry[0], e = entry[1];
    if (e.port !== port) continue;
    e.port = null;
    e.disconnectedAt = Date.now();
    // A dead iframe is noise; a dead top frame is kept as a cached target so a later action can wake it.
    if (!e.top) tabs.delete(key);
    break;
  }
}

function onAck(port, msg, portKey) {
  try {
    fetch(BRIDGE + '/ack?id=' + encodeURIComponent(msg.id) + '&ok=' + (msg.ok ? '1' : '0') + '&detail=' + encodeURIComponent(msg.detail || ''), { cache: 'no-store' }).catch(function () { });
  } catch (e) { }
  let key = portKey;
  if (!key) { for (const entry of tabs.entries()) if (entry[1].port === port) { key = entry[0]; break; } }
  const q = key ? pending.get(key) : null;
  if (q && q.msg.id === msg.id) pending.delete(key);
}

function deliver(e, q) {
  if (!e.port) return false;
  try {
    e.port.postMessage(q.msg);
    q.port = e.port;
    q.sentAt = Date.now();
    q.tries++;
    return true;
  } catch (x) {
    return false;
  }
}

// ---------- polling ----------
let cycleRunning = false;
async function cycle() {
  if (busy) return;
  busy = true;
  try {
    const now = Date.now();
    const list = Array.from(tabs.values()).sort(function (a, b) { return (b.top ? 1 : 0) - (a.top ? 1 : 0); });
    for (const e of list) {
      if (!tabs.has(e.key)) continue;
      const q = pending.get(e.key);
      if (!e.capable && !q) continue;
      if (q) ensureRendererAwake(e, q, now);
      const qs = '?title=' + encodeURIComponent(e.title) + '&playing=' + (e.playing ? '1' : '0') + '&media=' + (e.capable ? '1' : '0') + '&tab=' + encodeURIComponent(e.key) + '&url=' + encodeURIComponent(e.url || '');
      let j = null;
      try {
        const r = await fetch(BRIDGE + '/poll' + qs, { cache: 'no-store' });
        j = await r.json();
      } catch (x) { continue; }
      if (j && j.action && j.id) {
        let pq = pending.get(e.key);
        if (!pq || pq.msg.id !== j.id) { pq = { msg: j, port: null, sentAt: 0, tries: 0 }; pending.set(e.key, pq); }
        if (e.port) deliver(e, pq);
      }
    }
  } catch (e) { } finally { busy = false; }
}
cycleRunning = true;
setInterval(cycle, 160);

// A live, responding page acknowledges in milliseconds.  If it does not, or its port is gone because
// Edge discarded/froze the tab, reload that same tab.  Its canonical token is stable, so the queued
// action is delivered as soon as the fresh content script connects.
function ensureRendererAwake(e, q, now) {
  const onLivePort = !!e.port && q.port === e.port;
  if (onLivePort && now - q.sentAt < UNACKED_MS) return;
  if (!onLivePort && now - (e.disconnectedAt || now) < RELOAD_GRACE_MS) return;
  if (e.tabId == null) return;
  if (now - (e.lastWake || 0) < RELOAD_COOLDOWN_MS) return;
  e.lastWake = now;
  try { chrome.tabs.reload(e.tabId); } catch (x) { }
}

// ---------- tab lifecycle ----------
chrome.tabs.onRemoved.addListener(function (tabId) {
  const id = String(tabId);
  const canonical = canonByTab[id];
  for (const entry of Array.from(tabs.entries())) {
    if (entry[1].tabId === tabId) { tabs.delete(entry[0]); pending.delete(entry[0]); }
  }
  if (canonical) {
    delete canonByTab[id];
    for (const raw of Object.keys(canonByRaw)) if (canonByRaw[raw] === canonical) delete canonByRaw[raw];
    persistIdentity();
  }
});
