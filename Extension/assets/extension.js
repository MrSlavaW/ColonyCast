// ColonyCast extension shared client code.
// In production the extension assets are hosted by Twitch CDN and this constant
// must point at the public EBS origin. During local testing the EBS server
// serves these files itself, so same-origin relative calls are used.
window.COLONYCAST_EBS_BASE = window.COLONYCAST_EBS_BASE || (
  location.hostname.indexOf('ext-twitch.tv') >= 0 ? 'https://oracle-vps.tail116b91.ts.net' : ''
);

(function () {
  var state = { token: null, channelId: null, userId: null, role: null, ready: false };

  function el(id) { return document.getElementById(id); }

  function setStatus(text, ok) {
    var s = el('status');
    if (!s) return;
    s.textContent = text;
    s.className = 'status ' + (ok ? 'ok' : 'warn');
  }

  function authFetch(path, options) {
    options = options || {};
    options.headers = Object.assign({}, options.headers, {
      'Authorization': 'Bearer ' + state.token
    });
    return fetch(window.COLONYCAST_EBS_BASE + path, options);
  }

  function updateIdShareBtn(hasUserId) {
    var btn = el('idShareBtn');
    if (!btn) return;
    var canRequest = typeof Twitch !== 'undefined' && Twitch.ext && Twitch.ext.actions && typeof Twitch.ext.actions.requestIdShare === 'function';
    var linked = !!hasUserId;
    try { if (Twitch.ext.viewer && Twitch.ext.viewer.isLinked) linked = true; } catch (e) {}
    btn.hidden = !canRequest || linked;
  }

  var idBtn = el('idShareBtn');
  if (idBtn) {
    idBtn.addEventListener('click', function () {
      try {
        if (Twitch && Twitch.ext && Twitch.ext.actions && typeof Twitch.ext.actions.requestIdShare === 'function') {
          Twitch.ext.actions.requestIdShare();
        }
      } catch (e) { console.log('[ColonyCast] requestIdShare failed:', e); }
    });
  }

  function refreshWhoAmI() {
    if (!state.token) return;
    authFetch('/twitch/whoami')
      .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
      .then(function (data) {
        state.userId = data.opaque_user_id || data.user_id;
        state.realUserId = data.user_id || null;
        state.role = data.role;
        updateIdShareBtn(data.user_id);
        setStatus('Connected to ColonyCast backend (role: ' + state.role + ')', true);
        if (el('whoami')) el('whoami').textContent = JSON.stringify(data, null, 2);
      })
      .catch(function (err) {
        setStatus('Backend auth failed: ' + err.message + ' (is the EBS running and TWITCH_EXT_SECRET set?)', false);
      });
  }

  console.log('[ColonyCast] panel script loaded. Twitch helper present:', typeof Twitch !== 'undefined' && !!Twitch.ext);

  if (typeof Twitch === 'undefined' || !Twitch.ext) {
    setStatus('Open this page from the Twitch channel (Extension Helper not found).', false);
    return;
  }

  // Current Extension Helper API name is onAuthorized (older helper used onAuthorize).
  var registerAuth = (Twitch.ext.onAuthorized || Twitch.ext.onAuthorize || function () {
    setStatus('Extension Helper has no onAuthorized/onAuthorize callback.', false);
  }).bind(Twitch.ext);
  function captureViewer() {
    try {
      var v = Twitch.ext.viewer;
      if (v && v.login) state.displayName = v.login;
      updateIdShareBtn(v && v.isLinked);
    } catch (e) { /* viewer identity may be unavailable without Identity Link */ }
  }

  registerAuth(function (auth) {
    console.log('[ColonyCast] onAuthorized fired, channelId:', auth.channelId);
    captureViewer();
    state.token = auth.token;
    state.channelId = auth.channelId;
    state.ready = true;
    if (el('channel')) el('channel').textContent = auth.channelId;
    refreshWhoAmI();
  });

  setTimeout(function () {
    if (!state.ready) {
      setStatus('Twitch authorization timed out: Extension Helper never called onAuthorized. Open DevTools Console on this page for details.', false);
    }
  }, 6000);

  Twitch.ext.onContext(function (context) {
    if (context.channelId && el('channel')) el('channel').textContent = context.channelId;
  });

  // PubSub broadcast subscription (server pushes poll/store events).
  // Pages register handlers via ColonyCast.onBroadcast(fn); polling remains as fallback.
  if (typeof Twitch.ext.onViewerLoaded === 'function') {
    try { Twitch.ext.onViewerLoaded(function () { captureViewer(); }); } catch (e) {}
  }

  state.broadcastHandlers = [];
  function onBroadcast(fn) { if (typeof fn === 'function') state.broadcastHandlers.push(fn); }
  if (typeof Twitch.ext.listen === 'function') {
    try {
      Twitch.ext.listen('broadcast', function (target, content) {
        var data = content;
        try { data = JSON.parse(content); } catch (e) { /* keep raw string */ }
        state.broadcastHandlers.forEach(function (h) { h(data, target); });
      });
    } catch (err) {
      console.log('[ColonyCast] broadcast subscription unavailable:', err);
    }
  }

  window.ColonyCast = { state: state, authFetch: authFetch, setStatus: setStatus, refreshWhoAmI: refreshWhoAmI, onBroadcast: onBroadcast };
})();
