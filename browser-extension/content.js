/* KeyFlow Web Bridge content script. No network access except loopback 127.0.0.1:17890. */
(function () {
  'use strict';
  // The background may programmatically inject this file into tabs that were already open
  // when the extension was loaded/reloaded.  Never attach a second port/timer to one frame.
  if (window.__keyflowContentV23) return;
  window.__keyflowContentV23 = true;
  var BRIDGE = 'http://127.0.0.1:17890';
var lastId = 0;
var IS_TOP_FRAME = false; try { IS_TOP_FRAME = window.top === window.self; } catch (e) { }
var TOP_TOKEN = '';
try { TOP_TOKEN = sessionStorage.getItem('__keyflow_tab_token') || ''; if (!TOP_TOKEN) { TOP_TOKEN = 't' + Date.now().toString(36) + Math.random().toString(36).slice(2, 10); sessionStorage.setItem('__keyflow_tab_token', TOP_TOKEN); } } catch (e) { TOP_TOKEN = 't' + Math.random().toString(36).slice(2, 12); }
var TAB_TOKEN = TOP_TOKEN;
if (!IS_TOP_FRAME) { var fh = 0; try { var fs = (location.origin + location.pathname); for (var fi = 0; fi < fs.length; fi++) fh = ((fh * 31) + fs.charCodeAt(fi)) >>> 0; } catch (e) { } TAB_TOKEN = TOP_TOKEN + '-f' + fh.toString(36); }
  var timer = null;

  function norm(s) { return (s || '').replace(/\s+/g, ' ').trim(); }
  function key(s) { return norm(s).toLowerCase().replace(/[\s\-_|·•:：,，.。!！?？"'“”‘’《》\[\]【】()（）]/g, ''); }
  function visible(el) {
    if (!el || !el.getBoundingClientRect) return false;
    var r = el.getBoundingClientRect();
    if (r.width < 2 || r.height < 2) return false;
    var st = getComputedStyle(el);
    return st.display !== 'none' && st.visibility !== 'hidden' && parseFloat(st.opacity || '1') > 0.05;
  }
  function enabled(el) {
    return !el.disabled && el.getAttribute('aria-disabled') !== 'true' && !/(^|[\s_-])disabled([\s_-]|$)/i.test((el.className || '').toString());
  }
  function mediaList() {
    var all = Array.prototype.slice.call(document.querySelectorAll('audio,video'));
    return all.filter(function (m) { return m.currentSrc || m.src || m.srcObject || m.readyState > 0; });
  }
  function playingMedia() {
    var ms = mediaList();
    return ms.find(function (m) { return !m.paused && !m.ended && m.readyState >= 2; }) || ms.find(function (m) { return !m.paused && !m.ended; }) || null;
  }
  function pageTitle() { try { return window.top.document.title || document.title || ''; } catch (e) { return document.title || ''; } }
  function mediaCapable() { return mediaList().length > 0 || !!document.querySelector('.aplayer,.dplayer,.video-js,.plyr,[class*="player-container"],[class*="video-player"]'); }
  function labelOf(el) {
    return norm(el.getAttribute('aria-label') || el.getAttribute('title') || el.value || el.innerText || el.textContent || '');
  }
  var NEXT = /^(下一首|下一集|下一期|下一曲|下一段|下一个视频|下一个音频|下一条|下一话|下一节|下一部|下一首歌曲|下一曲目|下一|next(\s+(track|video|episode|song|item))?|skip\s+(forward|next)|nexttrack|nextvideo|nextepisode)$/i;
  var PREV = /^(上一首|上一集|上一期|上一曲|上一段|上一个视频|上一个音频|上一条|上一话|上一节|上一部|上一首歌曲|上一曲目|上一|previous(\s+(track|video|episode|song|item))?|prev(ious)?|last\s+(track|song)|skip\s+(back(ward)?|previous)|previoustrack|prevvideo|previousepisode)$/i;
  var BAD = /(下一页|下一步|下个月|上一次登录|上一条评论|下一篇|cookie|advert|广告)/i;
  function scoreControl(el, wantNext) {
    var raw = labelOf(el);
    if (!raw || raw.length > 36 || BAD.test(raw)) return 0;
    var k = key(raw);
    var rx = wantNext ? NEXT : PREV;
    if (rx.test(raw.trim()) || rx.test(k)) return 100;
    var strong = wantNext ? /(下一首|下一集|下一曲|下一期|下一段|next\s+(track|video|episode|song)|skip\s+next|nexttrack)/i
                           : /(上一首|上一集|上一曲|上一期|上一段|previous\s+(track|video|episode|song)|skip\s+(previous|back)|previoustrack)/i;
    if (strong.test(raw)) return 80;
    return 0;
  }
  function clickEl(el) {
    try { el.scrollIntoView({ block: 'center', inline: 'nearest' }); } catch (e) { }
    try { el.click(); return true; } catch (e) { }
    try {
      ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click'].forEach(function (t) {
        el.dispatchEvent(new MouseEvent(t, { bubbles: true, cancelable: true, view: window }));
      });
      return true;
    } catch (e) { return false; }
  }
  function findByControls(wantNext) {
    var nodes = document.querySelectorAll('button,a,[role="button"],[role="link"],[role="menuitem"],input[type="button"],input[type="submit"],[title],[aria-label],[data-action],[data-testid]');
    var best = null, bestScore = 0;
    for (var i = 0; i < nodes.length; i++) {
      var el = nodes[i];
      if (!visible(el) || !enabled(el)) continue;
      var s = scoreControl(el, wantNext);
      if (s > bestScore) { best = el; bestScore = s; }
    }
    if (best) { var label = labelOf(best); if (clickEl(best)) return { ok: true, detail: (wantNext ? 'next-control:' : 'prev-control:') + label.slice(0, 50) }; }
    return null;
  }
  function childItems(container) {
    var kids = Array.prototype.slice.call(container.children || []);
    if (kids.length < 2) return [];
    return kids.filter(function (el) { return visible(el) && norm(el.innerText || el.textContent || '').length >= 2; });
  }
  function looksClickable(el) {
    var tag = el.tagName;
    if (tag === 'A' || tag === 'BUTTON' || el.onclick || el.getAttribute('role') === 'button' || el.hasAttribute('tabindex')) return true;
    try { return getComputedStyle(el).cursor === 'pointer'; } catch (e) { return false; }
  }
  function activeMarker(el) {
    var sig = ((el.className || '') + ' ' + (el.id || '') + ' ' + (el.getAttribute('data-state') || '') + ' ' + (el.getAttribute('data-selected') || '')).toString();
    var s = sig.toLowerCase();
    if (el.getAttribute('aria-current') === 'true' || el.getAttribute('aria-selected') === 'true' || el.getAttribute('aria-current') === 'page') return true;
    if (/(^|[\s_-])(active|current|playing|selected|is-active|on-air|now-playing|nowplaying|list-light|list-current|list-active)([\s_-]|$)/i.test(s)) return true;
    if (el.querySelector && el.querySelector('audio,video') && playingMedia()) return true;
    return false;
  }
  function mediaLikeList(container) {
    var sig = ((container.className || '') + ' ' + (container.id || '') + ' ' + (container.getAttribute('role') || '')).toString().toLowerCase();
    return /aplayer|playlist|play-list|tracklist|track-list|songlist|song-list|music-list|audio-list|episode-list|video-list|listbox|tablist|收藏|合集|播放列表/.test(sig);
  }
  function findByPlaylist(wantNext) {
    var containers = document.querySelectorAll('ul,ol,[role="list"],[role="listbox"],[role="tablist"],table,tbody');
    var best = null, bestScore = 0;
    for (var ci = 0; ci < containers.length; ci++) {
      if (!visible(containers[ci])) continue;
      var kids = childItems(containers[ci]);
      if (kids.length < 2) continue;
      var activeIdx = -1, activeCount = 0;
      for (var i = 0; i < kids.length; i++) if (activeMarker(kids[i])) { activeIdx = i; activeCount++; }
      if (activeCount !== 1) continue;
      var strongActive = /(list-light|list-current|list-active|is-playing|now-playing|nowplaying|playing|current-track)/i.test((kids[activeIdx].className || '').toString());
      if (!strongActive && !mediaLikeList(containers[ci])) continue;
      var targetIdx = activeIdx + (wantNext ? 1 : -1);
      if (targetIdx < 0 || targetIdx >= kids.length) continue;
      var score = Math.min(kids.length, 50);
      if (looksClickable(kids[targetIdx]) || looksClickable(kids[activeIdx])) score += 30;
      if (score > bestScore) { bestScore = score; best = { from: kids[activeIdx], to: kids[targetIdx], count: kids.length, index: activeIdx }; }
    }
    if (best) {
      var candidate = best.to.querySelector('a,button,[role="button"],input') || best.to;
      if (clickEl(candidate)) return { ok: true, detail: (wantNext ? 'next-playlist-item ' : 'prev-playlist-item ') + (best.index + (wantNext ? 2 : 0)) + '/' + best.count + ' ' + norm(best.to.innerText).slice(0, 36) };
    }
    return null;
  }
  function samePage(href) {
    try {
      var a = new URL(href, location.href), b = new URL(location.href);
      return a.origin === b.origin && a.pathname === b.pathname && a.search === b.search;
    } catch (e) { return true; }
  }
  function recommendationTarget(el) {
    if (!el || !visible(el) || !enabled(el)) return null;
    var a = el.tagName === 'A' ? el : (el.closest ? el.closest('a[href]') : null) || el.querySelector('a[href]');
    if (!a || !visible(a)) return null;
    var href = a.href || '';
    if (!/^https?:\/\//i.test(href) || samePage(href)) return null;
    // Author/channel/profile links appear inside recommendation cards but are not videos.
    if (/space\.bilibili\.com|\/space\/|\/user\/|\/member\/|\/channel\/|\/profile\b|\/author\b|\/up\/|\/@[^\/]+/i.test(href)) return null;
    var r = a.getBoundingClientRect();
    // Recommendations live in the right-hand column. This avoids the main navigation bar.
    if (r.left < window.innerWidth * 0.42 || r.height < 12 || r.width < 30) return null;
    var label = labelOf(a);
    if (label.length < 3) { var card = a.closest('li,[class*="card"],[class*="item"],ytd-compact-video-renderer'); if (card) label = norm(card.innerText).slice(0, 60); }
    if (label.length < 3) return null;
    // Sponsored cards must never become the "next video".
    var cardEl = a.closest('li,[class*="card"],[class*="item"],[class*="ad-"],[class*="advert"],[class*="sponsor"],ytd-compact-video-renderer,ytd-ad-slot-renderer');
    var cardText = (label + ' ' + (cardEl ? ((cardEl.className || '') + ' ' + (cardEl.innerText || '')) : '')).slice(0, 500);
    if (/广告|广告推广|赞助|推广|sponsored|advert|ads?\s*by|skip\s*ad|ad-report|bili-ad|商业推广/i.test(cardText)) return null;
    if (/频道|channel|订阅|subscribe|登录|sign in|share|分享|comment|评论/i.test(label) && label.length < 16) return null;
    return { a: a, label: label.slice(0, 60), href: href };
  }
  function findByRecommendation() {
    // Ordered from specific video-site recommendation containers to generic right-column lists.
    var selectors = [
      'ytd-watch-next-secondary-results-renderer a#video-title-link',
      'ytd-compact-video-renderer a#video-title-link',
      'ytd-watch-next-secondary-results-renderer a#video-title',
      '.recommend-list-v1 .video-page-card-small a[href*="/video/"]',
      '#related .video-page-card-small a[href*="/video/"]',
      '.recommend-list-v1 .video-page-card-small a.title',
      '#related .video-page-card-small a.title',
      '.video-page-card-small a[href*="/video/"]',
      '#related .video-page-card-small a.title', '.recommend-list-v1 a.title',
      '.video-page-card-small a.title', '[class*="video-card"] a.title',
      '.video-page-card-small a[href*="/video/"]', '[class*="recommend"] a.title',
      '[id*="recommend"] a[href*="/video/"]', '[class*="related"] a[href*="/video/"]',
      '[class*="watch-next"] a[href*="/video/"]',
      '#related a[href*="/video/"]', '#recommend a[href*="/video/"]', '#recommendation a[href*="/video/"]',
      '[class*="side-bar"] a[href]', '[class*="sidebar"] a[href]', 'aside a[href]',
      '[class*="right"] [class*="item"] a[href]', '[class*="right"] [class*="card"] a[href]'
    ];
    var tried = [];
    for (var s = 0; s < selectors.length; s++) {
      var nodes;
      try { nodes = document.querySelectorAll(selectors[s]); } catch (e) { continue; }
      for (var i = 0; i < nodes.length; i++) {
        var hit = recommendationTarget(nodes[i]);
        if (!hit) continue;
        if (tried.indexOf(hit.href) >= 0) continue;
        tried.push(hit.href);
        // Navigate THIS tab. A synthetic click can open a new tab or be swallowed by SPA handlers,
        // while scrollIntoView would look like an unexplained page jump.
        try { window.location.href = hit.href; return { ok: true, detail: (tried.length === 1 ? 'next-recommendation-first:' : 'next-recommendation:' + tried.length + ':') + hit.label + ' -> ' + hit.href.slice(0, 180) }; } catch (e) { }
        break;
      }
      if (tried.length > 0) return null;
    }
    // Last-resort structural scan: the first video-like link in the right half of the page.
    var all = Array.from(document.querySelectorAll('a[href]'));
    var ranked = [];
    for (var j = 0; j < all.length; j++) {
      var h = recommendationTarget(all[j]);
      if (!h) continue;
      var near = all[j].closest('li,article,[class*="card"],[class*="item"],[class*="video"],[class*="recommend"],[class*="related"]');
      var side = !!all[j].closest('aside,[class*="side"],[class*="right"],[class*="recommend"],[class*="related"]');
      if (!near && !side && !/\/video|\/watch|\/play|\/v\/|bvid|episode|\/ep\//i.test(h.href)) continue;
      ranked.push(h);
    }
    if (ranked.length > 0) { try { window.location.href = ranked[0].href; return { ok: true, detail: 'next-recommendation-generic:' + ranked[0].label + ' -> ' + ranked[0].href.slice(0, 180) }; } catch (e) { } }
    return null;
  }
  function tryKeyboard(action) {
    var right = action === 'next';
    var k = right ? 'ArrowRight' : 'ArrowLeft';
    var code = right ? 39 : 37;
    var ev = new KeyboardEvent('keydown', { key: k, code: k, keyCode: code, which: code, bubbles: true, cancelable: true });
    var target = document.activeElement || document.body;
    target.dispatchEvent(ev);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: k, code: k, keyCode: code, which: code, bubbles: true, cancelable: true }));
    return { ok: true, detail: 'dispatched-' + k };
  }
  function togglePlayback() {
    var m = playingMedia() || mediaList()[0] || null;
    if (m) {
      try {
        if (m.paused || m.ended) { var p = m.play(); if (p && p.catch) p.catch(function () { }); }
        else m.pause();
        return { ok: true, detail: (m.paused ? 'play' : 'pause') + '-' + m.tagName.toLowerCase() };
      } catch (e) { }
    }
    // Common player components expose an icon-only play/pause button without accessible text.
    var special = document.querySelector('.aplayer-play,.aplayer-pause,.dplayer-play-icon,.plyr__control--overlaid,[class*="play-pause"],[class*="playpause"]');
    if (special && visible(special)) { if (clickEl(special)) return { ok: true, detail: 'toggle-player-control:' + special.className.toString().slice(0, 50) }; }
    var nodes = document.querySelectorAll('button,[role="button"],input[type="button"],[title],[aria-label]');
    for (var i = 0; i < nodes.length; i++) {
      var el = nodes[i]; var label = labelOf(el);
      if (!visible(el) || !enabled(el) || label.length > 20) continue;
      if (/^(播放|暂停|继续播放|播放\/暂停|暂停\/播放|play|pause|play\/pause|pause\/play|play or pause|toggle playback)$/i.test(label.trim())) {
        if (clickEl(el)) return { ok: true, detail: 'toggle-control:' + label };
      }
    }
    var ev = new KeyboardEvent('keydown', { key: ' ', code: 'Space', keyCode: 32, which: 32, bubbles: true, cancelable: true });
    (document.activeElement || document.body).dispatchEvent(ev);
    return { ok: true, detail: 'dispatched-Space' };
  }
  function perform(action) {
    var wantNext = action === 'next';
    try {
      if (action === 'toggle') return togglePlayback();
      var r = findByControls(wantNext);
      if (r) return r;
      r = findByPlaylist(wantNext);
      if (r) return r;
      if (wantNext) {
        r = findByRecommendation();
        if (r) return r;
      } else {
        // With no playlist/previous control, "previous" means leaving this video page.
        history.back();
        return { ok: true, detail: 'history-back' };
      }
      // Multiple real media elements on one page: cycle them directly.
      var ms = mediaList();
      if (ms.length > 1) {
        var active = playingMedia() || ms[0];
        var idx = ms.indexOf(active);
        var ni = (idx + (wantNext ? 1 : -1) + ms.length) % ms.length;
        try { ms[idx].pause(); } catch (e) { }
        try { ms[ni].currentTime = 0; var p = ms[ni].play(); if (p && p.catch) p.catch(function () { }); } catch (e) { }
        return { ok: true, detail: 'media-element ' + (ni + 1) + '/' + ms.length };
      }
      return tryKeyboard(action);
    } catch (e) { return { ok: false, detail: String(e && e.message || e) }; }
  }
  var port = null;
  var reconnectTimer = null;
  function scheduleReconnect(ms) {
    if (reconnectTimer) return;
    reconnectTimer = setTimeout(function () { reconnectTimer = null; connectBridge(); }, ms);
  }
  function sendAck(result) {
    if (!port) return;
    try { port.postMessage({ type: 'ack', token: TAB_TOKEN, id: lastId, ok: !!result.ok, detail: result.detail || '' }); } catch (e) { }
  }
  function connectBridge() {
    if (port) return;
    var p = null;
    try {
      p = chrome.runtime.connect({ name: 'keyflow-tab' });
      port = p;
      p.onMessage.addListener(function (j) {
        if (!j || !j.action || j.id === lastId) return;
        lastId = j.id;
        var result;
        try { result = perform(j.action); } catch (e) { result = { ok: false, detail: String(e && e.message || e) }; }
        // Acknowledge immediately: setTimeout is throttled in hidden tabs and never fires in a frozen one.
        sendAck(result);
      });
      p.onDisconnect.addListener(function () {
        try { void chrome.runtime.lastError; } catch (e) { }
        if (port !== p) return;
        port = null;
        scheduleReconnect(400);
      });
    } catch (e) {
      if (port === p) port = null;
      scheduleReconnect(900);
      return;
    }
    beat();
  }
  // Heartbeat refreshes this frame's snapshot. Keeping the service worker alive is the offscreen
  // document's job, so a throttled page timer can no longer make the whole bridge unreachable.
  function postState() {
    if (!port) return false;
    try {
      var title = pageTitle();
      var playing = !!playingMedia();
      var capable = !!title && mediaCapable();
      window.__keyflowDebug = { title: title, playing: playing, capable: capable, mediaCount: mediaList().length, href: location.href, token: TAB_TOKEN };
      port.postMessage({ type: 'state', token: TAB_TOKEN, title: title, playing: playing, capable: capable, top: IS_TOP_FRAME, href: location.href });
      return true;
    } catch (e) {
      try { window.__keyflowError = String(e && e.stack || e); } catch (x) { }
      return false;
    }
  }
  function beat() {
    if (!port) return;
    if (!postState()) {
      port = null;
      scheduleReconnect(300);
      return;
    }
    timer = setTimeout(beat, 900);
  }
  // The background worker pokes tabs when it (re)starts, so recovery does not depend on this page's
  // reconnect timer firing on time.
  try {
    chrome.runtime.onMessage.addListener(function (msg) {
      if (!msg || msg.type !== 'keyflow-poke') return;
      if (!port) connectBridge(); else postState();
    });
    document.addEventListener('visibilitychange', function () { if (!document.hidden) postState(); });
    window.addEventListener('pageshow', function () { postState(); });
    window.addEventListener('focus', function () { postState(); });
  } catch (e) { }
  connectBridge();
})();
