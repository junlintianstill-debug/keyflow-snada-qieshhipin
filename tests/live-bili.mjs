// Live acceptance: run the real extension (only bridge port rewritten in a temp copy) in an
// isolated headless Chrome profile against a real Bilibili video page, with a mock KeyFlow bridge.
// Usage: node tests/live-bili.mjs [startUrl] [previousUrl]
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
const chrome = process.env.KEYFLOW_TEST_BROWSER || 'C:\\Users\\Dell\\AppData\\Local\\Google\\Chrome\\Application\\chrome.exe';
const startUrl = process.argv[2] || 'https://www.bilibili.com/video/BV1Fz2GYfERD/';
const previousUrl = process.argv[3] || 'https://www.bilibili.com/video/BV1YA411k7nt/';
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function freePort() {
  const s = net.createServer();
  s.listen(0, '127.0.0.1');
  await once(s, 'listening');
  const p = s.address().port;
  s.close();
  return p;
}

async function main() {
  const bridgePort = await freePort();
  const bridge = 'http://127.0.0.1:' + bridgePort;
  const state = { polls: [], acks: [], pending: null, delivered: false, pollByTitle: new Map() };
  const mock = http.createServer((req, res) => {
    res.setHeader('access-control-allow-origin', '*');
    res.setHeader('content-type', 'application/json; charset=utf-8');
    res.setHeader('cache-control', 'no-store');
    const url = new URL(req.url, bridge);
    if (url.pathname === '/poll') {
      const q = Object.fromEntries(url.searchParams.entries());
      state.polls.push(q);
      if (q.title) state.pollByTitle.set(q.title, q);
      let action = null;
      const p = state.pending;
      if (p && !state.delivered && q.media === '1' && q.title) {
        state.delivered = true;
        action = { action: p.action, id: p.id };
      }
      res.end(JSON.stringify({ action: action && action.action, id: action && action.id }));
      return;
    }
    if (url.pathname === '/ack') {
      const q = Object.fromEntries(url.searchParams.entries());
      state.acks.push({ id: Number(q.id), ok: q.ok === '1', detail: q.detail || '' });
      res.end('{"ok":true}');
      return;
    }
    res.end('{"ok":false}');
  });
  await new Promise((resolve) => mock.listen(bridgePort, '127.0.0.1', resolve));

  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'keyflow-live-'));
  const extDir = path.join(tmp, 'extension');
  const profile = path.join(tmp, 'profile');
  fs.cpSync(path.join(project, 'browser-extension'), extDir, { recursive: true });
  for (const rel of ['background.js', 'content.js']) {
    const f = path.join(extDir, rel);
    fs.writeFileSync(f, fs.readFileSync(f, 'utf8').replaceAll('17890', String(bridgePort)), 'utf8');
  }
  let child = null;
  try {
    child = spawn(chrome, [
      '--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--disable-background-networking',
      '--autoplay-policy=no-user-gesture-required', '--lang=zh-CN', '--window-size=1365,900',
      '--user-data-dir=' + profile, '--remote-debugging-port=0',
      '--disable-extensions-except=' + extDir, '--load-extension=' + extDir,
      'about:blank',
    ], { stdio: ['ignore', 'ignore', 'pipe'], windowsHide: true });
    let childErr = '';
    child.stderr.on('data', (d) => { childErr += d.toString(); });
    const portFile = path.join(profile, 'DevToolsActivePort');
    let debugPort = null;
    for (let i = 0; i < 120 && !debugPort; i++) {
      await sleep(150);
      if (fs.existsSync(portFile)) debugPort = Number(fs.readFileSync(portFile, 'utf8').split(/\r?\n/)[0]) || null;
    }
    if (!debugPort) throw new Error('No DevTools: ' + childErr.slice(0, 1200));
    async function targets() { return await (await fetch('http://127.0.0.1:' + debugPort + '/json/list')).json(); }
    async function waitFor(fn, label, timeout = 45000) {
      const end = Date.now() + timeout;
      while (Date.now() < end) { const v = await fn(); if (v) return v; await sleep(200); }
      throw new Error('Timeout waiting for ' + label + '; titles=' + [...state.pollByTitle.keys()].join('|') + ' acks=' + JSON.stringify(state.acks) + ' err=' + childErr.slice(0, 500));
    }
    async function findPage() {
      const t = (await targets()).find((x) => x.type === 'page');
      return t || null;
    }
    let ws = null, seq = 0;
    async function attach() {
      const t = await waitFor(findPage, 'page target');
      ws = new WebSocket(t.webSocketDebuggerUrl);
      await new Promise((resolve, reject) => { ws.onopen = resolve; ws.onerror = reject; });
    }
    async function navigate(url) {
      if (!ws) await attach();
      const id = ++seq;
      await new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error('navigate timeout')), 15000);
        ws.onmessage = (ev) => { const m = JSON.parse(ev.data); if (m.id === id) { clearTimeout(timer); resolve(); } };
        ws.send(JSON.stringify({ id, method: 'Page.navigate', params: { url } }));
      });
    }
    async function evaluate(expression) {
      const id = ++seq;
      return await new Promise((resolve, reject) => {
        const timer = setTimeout(() => reject(new Error('eval timeout')), 15000);
        ws.onmessage = (ev) => { const m = JSON.parse(ev.data); if (m.id === id) { clearTimeout(timer); if (m.result && m.result.exceptionDetails) reject(new Error(JSON.stringify(m.result.exceptionDetails))); else resolve(m.result && m.result.result && m.result.result.value); } };
        ws.send(JSON.stringify({ id, method: 'Runtime.evaluate', params: { expression, returnByValue: true, awaitPromise: true } }));
      });
    }
    async function pollTitleIncludes(part, minLen = 5) {
      return [...state.pollByTitle.keys()].find((t) => t.includes(part) && t.length >= minLen) || null;
    }
    async function dispatch(id, action) {
      state.pending = { id, action }; state.delivered = false;
      return await waitFor(() => state.acks.find((a) => a.id === id), 'ack ' + id, 20000);
    }

    // Build history: previous -> start.
    await navigate(previousUrl);
    await waitFor(() => pollTitleIncludes('BV1YA411k7nt') || pollTitleIncludes('红色高跟鞋') || pollTitleIncludes('Hi-Res') || pollTitleIncludes('Hi-res'), 'previous page ready', 45000).catch(() => null);
    await sleep(2500);
    const prevTitle = await evaluate('document.title');
    const prevHref = await evaluate('location.href');
    await navigate(startUrl);
    const startTitle = await waitFor(async () => {
      const q = await pollTitleIncludes('还是分开') || await pollTitleIncludes('歌曲推荐');
      return q;
    }, 'start page polling', 45000);
    await sleep(800);
    const startHref = await evaluate('location.href');
    const domInfo = await evaluate(`(() => ({
      title: document.title, href: location.href,
      recCount: document.querySelectorAll('.recommend-list-v1 .video-page-card-small').length,
      firstRec: (() => { const c = document.querySelector('.recommend-list-v1 .video-page-card-small'); return c ? { title: (c.querySelector('a.title, p.title') || {}).textContent, href: (c.querySelector('a[href*="/video/"]') || {}).href, cls: c.className } : null; })(),
      controls: Array.from(document.querySelectorAll('button,a,[role="button"],[title],[aria-label]')).filter(e => /(下一首|下一集|下一曲|上一首|上一集|上一曲|next|prev)/i.test((e.getAttribute('aria-label')||e.getAttribute('title')||e.innerText||'').trim())).map(e => (e.getAttribute('aria-label')||e.getAttribute('title')||e.innerText||'').trim().slice(0,30)).slice(0,10)
    }))()`);
    const ackNext = await dispatch(1, 'next');
    await sleep(3500);
    const afterNextTitle = await evaluate('document.title');
    const afterNextHref = await evaluate('location.href');
    const ackPrev = await dispatch(2, 'prev');
    await sleep(3500);
    const afterPrevTitle = await evaluate('document.title');
    const afterPrevHref = await evaluate('location.href');
    const result = { ok: true, domInfo, prevTitle, prevHref, startTitle, startHref, ackNext, afterNextTitle, afterNextHref, ackPrev, afterPrevTitle, afterPrevHref };
    console.log(JSON.stringify(result, null, 2));
  } finally {
    if (child && child.pid) { try { execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' }); } catch (e) { } }
    await sleep(400);
    mock.close();
    try { fs.rmSync(tmp, { recursive: true, force: true, maxRetries: 8, retryDelay: 250 }); } catch (e) { }
  }
}
main().catch((e) => { console.error(e.stack || String(e)); process.exitCode = 1; });
