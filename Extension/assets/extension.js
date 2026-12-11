// ColonyCast extension shared client code.
// In production the extension assets are hosted by Twitch CDN and this constant
// must point at the public EBS origin. During local testing the EBS server
// serves these files itself, so same-origin relative calls are used.
window.COLONYCAST_EBS_BASE = window.COLONYCAST_EBS_BASE || '';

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

  function refreshWhoAmI() {
    if (!state.token) return;
    authFetch('/twitch/whoami')
      .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
      .then(function (data) {
        state.userId = data.opaque_user_id || data.user_id;
        state.role = data.role;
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
  registerAuth(function (auth) {
    console.log('[ColonyCast] onAuthorized fired, channelId:', auth.channelId);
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

  window.ColonyCast = { state: state, authFetch: authFetch, setStatus: setStatus, refreshWhoAmI: refreshWhoAmI };
})();
