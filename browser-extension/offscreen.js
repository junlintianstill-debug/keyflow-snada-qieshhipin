// KeyFlow MV3 keepalive.  This extension document is not a tab and is not throttled like hidden page
// timers.  Sending an extension message every second resets the service worker's 30-second idle timer,
// so the bridge remains reachable even when the music page's own heartbeat is throttled or frozen.
(function () {
  'use strict';
  var port = null;
  var retry = null;
  function schedule(ms) {
    if (retry) return;
    retry = setTimeout(function () { retry = null; connect(); }, ms);
  }
  function connect() {
    try {
      port = chrome.runtime.connect({ name: 'keyflow-keepalive' });
      port.onMessage.addListener(function () { });
      port.onDisconnect.addListener(function () {
        try { void chrome.runtime.lastError; } catch (e) { }
        port = null;
        schedule(250);
      });
    } catch (e) { port = null; schedule(500); }
  }
  connect();
  setInterval(function () {
    try {
      if (!port) connect();
      else port.postMessage({ type: 'tick', t: Date.now() });
    } catch (e) { port = null; schedule(250); }
  }, 1000);
})();
