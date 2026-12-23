// Isolated, headless regression for the KeyFlow web bridge.
// It uses a temporary Edge profile and a mock bridge on an ephemeral loopback port.
// It never connects to the real KeyFlow process, the user's Edge profile or any remote site.
import { spawn, execFileSync } from 'node:child_process';
import { once } from 'node:events';
import fs from 'node:fs';
import http from 'node:http';
import net from 'node:net';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const project = path.resolve(here, '..');
// The installed Edge 152 build refuses multi-tab headless runs on this machine; a local
// Chromium 137 is available for isolated regression.  The extension itself is Chromium MV3
// and uses no Edge-only API, so the same background/content scripts are exercised here.
const edge = process.env.KEYFLOW_TEST_BROWSER || 'C:\\Users\\Dell\\AppData\\Local\\Google\\Chrome\\Application\\chrome.exe';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function freePort() {
  const s = net.createServer();
  s.listen(0, '127.0.0.1');
  await once(s, 'listening');
  const p = s.address().port;
  s.close();
  return p;
}

function pageHtml(title, kind) {
  const other = kind === 'target' ? 'decoy' : 'target';
  return [
    '<!doctype html><html><head><meta charset="utf-8"><title>' + title + '</title></head><body>',
    '<div class="video-js" style="width:320px;height:180px;background:#123"></div>',
    '<button id="next" aria-label="下一首" style="font-size:24px">下一首</button>',
    '<div id="count">0</div>',
    '<script>window.__clicks=0;document.getElementById("next").addEventListener("click",function(){window.__clicks++;document.getElementById("count").textContent=String(window.__clicks);',
    kind === 'target' ? 'document.title=window.__clicks===1?"BOUND_TARGET_NEXT":"BOUND_TARGET_FINAL";' : 'document.title="CURRENT_VIDEO_CLICKED_"+window.__clicks;',
    '});</script>',
    '<a href="/' + other + '">other</a>',
    '</body></html>',
  ].join('');
}

async function main() {
  if (!fs.existsSync(edge)) throw new Error('Edge not found');
  const bridgePort = await freePort();
  const pagePort = await freePort();
  const bridge = 'http://127.0.0.1:' + bridgePort;
  const pages = 'http://127.0.0.1:' + pagePort;
  const state = { pending: null, delivered: false, polls: [], acks: [], pollByTitle: new Map(), pollByToken: new Map() };
  let nextId = 1;

  const server = http.createServer(async (req, res) => {
    const url = new URL(req.url, pages);
    if (url.pathname === '/target') { res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }); res.end(pageHtml('BOUND_TARGET', 'target')); return; }
    if (url.pathname === '/decoy') { res.writeHead(200, { 'content-type': 'text/html; charset=utf-8' }); res.end(pageHtml('CURRENT_VIDEO', 'decoy')); return; }
    if (url.pathname === '/bridge/poll') {
      const q = Object.fromEntries(url.searchParams.entries());
      state.polls.push(q);
      if (q.title) state.pollByTitle.set(q.title, q);
      if (q.tab) state.pollByToken.set(q.tab, q);
      let action = null;
      const p = state.pending;
      if (p && !state.delivered && q.media === '1') {
        let same = false;
        if (p.tab) same = q.tab === p.tab;
        else if (p.title) same = (q.title || '') === p.title;
        else if (p.contains) same = (q.title || '').includes(p.contains);
        if (same) { state.delivered = true; action = { action: p.action, id: p.id }; }
      }
      res.writeHead(200, { 'content-type': 'application/json', 'access-control-allow-origin': '*', 'cache-control': 'no-store' });
      res.end(JSON.stringify({ action: action && action.action, id: action && action.id }));
      return;
    }
    if (url.pathname === '/bridge/ack') {
      const q = Object.fromEntries(url.searchParams.entries());
      state.acks.push({ id: Number(q.id), ok: q.ok === '1', detail: q.detail || '' });
      res.writeHead(200, { 'content-type': 'application/json', 'access-control-allow-origin': '*' });
      res.end('{"ok":true}');
      return;
    }
    res.writeHead(404); res.end('not found');
  });
  await new Promise((resolve) => server.listen(pagePort, '127.0.0.1', resolve));

  // A loopback mock of the extension's own bridge protocol.  Only the port is rewritten;
  // the actual production extension files in the project are never modified by the test.
  const mockBridge = http.createServer((req, res) => {
    res.setHeader('access-control-allow-origin', '*');
    res.setHeader('content-type', 'application/json; charset=utf-8');
    res.setHeader('cache-control', 'no-store');
    if (req.url.startsWith('/poll')) {
      const url = new URL(req.url, bridge);
      const q = Object.fromEntries(url.searchParams.entries());
      state.polls.push(q);
      if (q.title) state.pollByTitle.set(q.title, q);
      if (q.tab) state.pollByToken.set(q.tab, q);
      let action = null;
      const p = state.pending;
      if (p && !state.delivered && q.media === '1') {
        let same = false;
        if (p.tab) same = q.tab === p.tab;
        else if (p.title) same = (q.title || '') === p.title;
        if (same) { state.delivered = true; action = { action: p.action, id: p.id }; }
      }
      res.end(JSON.stringify({ action: action && action.action, id: action && action.id }));
      return;
    }
    if (req.url.startsWith('/ack')) {
      const q = Object.fromEntries(new URL(req.url, bridge).searchParams.entries());
      state.acks.push({ id: Number(q.id), ok: q.ok === '1', detail: q.detail || '' });
      res.end('{"ok":true}');
      return;
    }
    res.end('{"ok":false}');
  });
  await new Promise((resolve) => mockBridge.listen(bridgePort, '127.0.0.1', resolve));
  // The page server branch /bridge/* is only kept as a harmless fallback; extension always targets mockBridge.

  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'keyflow-regression-'));
  const extDir = path.join(tmp, 'extension');
  const profile = path.join(tmp, 'profile');
  fs.cpSync(path.join(project, 'browser-extension'), extDir, { recursive: true });
  for (const rel of ['background.js', 'content.js']) {
    const f = path.join(extDir, rel);
    const src = fs.readFileSync(f, 'utf8');
    if (!src.includes('17890')) throw new Error('Port marker missing in ' + rel);
    fs.writeFileSync(f, src.replaceAll('17890', String(bridgePort)), 'utf8');
  }
  const manifest = JSON.parse(fs.readFileSync(path.join(extDir, 'manifest.json'), 'utf8'));
  let child = null;
  let childErr = '';
  try {
    const args = [
      '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--disable-background-networking',
      '--user-data-dir=' + profile, '--remote-debugging-port=0',
      '--disable-extensions-except=' + extDir, '--load-extension=' + extDir,
      'about:blank',
    ];
    child = spawn(edge, args, { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
    child.stderr.on('data', (d) => { childErr += d.toString(); });
    const portFile = path.join(profile, 'DevToolsActivePort');
    let debugPort = null;
    for (let i = 0; i < 100 && !debugPort; i++) {
      await sleep(150);
      if (fs.existsSync(portFile)) debugPort = Number(fs.readFileSync(portFile, 'utf8').split(/\r?\n/)[0]) || null;
    }
    if (!debugPort) throw new Error('Headless Chromium did not expose DevTools; stderr=' + childErr.slice(0, 1600));

    async function targets() { return await (await fetch('http://127.0.0.1:' + debugPort + '/json/list')).json(); }
    // Headless Chromium accepts only one initial target on its command line.  Create both
    // test tabs over the browser's own loopback DevTools endpoint after startup.
    for (const part of ['/target', '/decoy']) {
      const r = await fetch('http://127.0.0.1:' + debugPort + '/json/new?' + encodeURIComponent(pages + part), { method: 'PUT' });
      if (!r.ok) throw new Error('Could not open headless test tab ' + part + ': HTTP ' + r.status);
    }
    await sleep(500);
    async function evalOn(part, expression) {
      const t = (await targets()).find((x) => x.type === 'page' && x.url.includes(part));
      if (!t) throw new Error('Page target missing: ' + part);
      const ws = new WebSocket(t.webSocketDebuggerUrl);
      await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });
      const value = await new Promise((resolve, reject) => {
        const id = Math.floor(Math.random() * 1e8);
        const timer = setTimeout(() => reject(new Error('CDP timeout')), 5000);
        ws.onmessage = (ev) => {
          const m = JSON.parse(ev.data);
          if (m.id === id) { clearTimeout(timer); resolve(m.result && m.result.result && m.result.result.value); }
        };
        ws.send(JSON.stringify({ id, method: 'Runtime.evaluate', params: { expression, returnByValue: true, awaitPromise: true } }));
      });
      ws.close();
      return value;
    }
    async function waitFor(fn, label, timeout = 12000) {
      const end = Date.now() + timeout;
      while (Date.now() < end) { const v = fn(); if (v) return v; await sleep(100); }
      throw new Error('Timeout waiting for ' + label + '; polls=' + state.polls.length + ' titles=' + [...state.pollByTitle.keys()].join('|') + ' acks=' + JSON.stringify(state.acks));
    }
    async function dispatch(id, action, matcher) {
      state.pending = { id, action, ...matcher }; state.delivered = false;
      const ack = await waitFor(() => state.acks.find((a) => a.id === id), 'ack ' + id);
      return ack;
    }

    await waitFor(() => state.pollByTitle.has('BOUND_TARGET') && state.pollByTitle.has('CURRENT_VIDEO'), 'both tabs polling');
    const targetToken = state.pollByTitle.get('BOUND_TARGET').tab;
    const decoyToken = state.pollByTitle.get('CURRENT_VIDEO').tab;
    if (!targetToken || !decoyToken || targetToken === decoyToken) throw new Error('Tab tokens are not distinct');
    const targetVisibilityBefore = await evalOn('/target', 'document.visibilityState');
    const decoyVisibilityBefore = await evalOn('/decoy', 'document.visibilityState');

    const ack1 = await dispatch(1, 'next', { title: 'BOUND_TARGET' });
    await sleep(400);
    const targetClicks1 = await evalOn('/target', 'window.__clicks');
    const decoyClicks1 = await evalOn('/decoy', 'window.__clicks');
    if (!ack1.ok || !/next-control/.test(ack1.detail)) throw new Error('First ack mismatch: ' + JSON.stringify(ack1));
    if (targetClicks1 !== 1 || decoyClicks1 !== 0) throw new Error('First dispatch hit wrong tab: ' + JSON.stringify({ targetClicks1, decoyClicks1 }));

    // The page changed its title as a real recommendation navigation would.  The stable tab
    // token must still route the second action to that same tab, not to the active decoy page.
    await waitFor(() => state.pollByTitle.has('BOUND_TARGET_NEXT'), 'target new title polling');
    if (state.pollByToken.get(targetToken).title !== 'BOUND_TARGET_NEXT') throw new Error('Canonical token title did not update');
    const ack2 = await dispatch(2, 'next', { tab: targetToken });
    await sleep(400);
    const targetClicks2 = await evalOn('/target', 'window.__clicks');
    const decoyClicks2 = await evalOn('/decoy', 'window.__clicks');
    if (!ack2.ok || targetClicks2 !== 2 || decoyClicks2 !== 0) throw new Error('Token-routed dispatch mismatch: ' + JSON.stringify({ ack2, targetClicks2, decoyClicks2 }));
    const result = {
      ok: true, extensionVersion: manifest.version, bridgePort, pagePort,
      tabs: { targetToken, decoyToken, targetVisibilityBefore, decoyVisibilityBefore },
      titleRoute: { ack: ack1, targetClicks: targetClicks1, decoyClicks: decoyClicks1 },
      tokenRouteAfterTitleChange: { ack: ack2, targetClicks: targetClicks2, decoyClicks: decoyClicks2 },
      pollsObserved: state.polls.length,
    };
    console.log(JSON.stringify(result, null, 2));
  } finally {
    if (child && child.pid) { try { execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' }); } catch (e) { } }
    await sleep(500);
    server.close(); mockBridge.close();
    try { fs.rmSync(tmp, { recursive: true, force: true, maxRetries: 8, retryDelay: 250 }); } catch (e) { }
  }
}

main().catch((e) => { console.error(e.stack || String(e)); process.exitCode = 1; });
