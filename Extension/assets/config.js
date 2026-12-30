(function () {
  var urlEl = document.getElementById('serverUrl');
  var copyBtn = document.getElementById('copyBtn');
  var currentSecret = null;

  function loadPairing() {
    if (!window.ColonyCast || !window.ColonyCast.state.token) return;
    window.ColonyCast.authFetch('/twitch/pairing')
      .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
      .then(function (data) {
        // Never render the secret itself; the Copy button puts it on the clipboard.
        currentSecret = data.modSecret;
        urlEl.textContent = data.serverUrl;
      })
      .catch(function (err) {
        urlEl.textContent = 'Failed to load pairing: ' + err.message;
      });
  }

  copyBtn.addEventListener('click', function () {
    if (!currentSecret) return;
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(currentSecret);
    }
  });

  var cpStatusEl = document.getElementById('cpStatus');
  var cpConnectBtn = document.getElementById('cpConnectBtn');
  var cpDisconnectBtn = document.getElementById('cpDisconnectBtn');

  function refreshCpStatus() {
    if (!window.ColonyCast || !window.ColonyCast.state.token) return;
    window.ColonyCast.authFetch('/twitch/channel-points/rewards')
      .then(function (r) { return r.json(); })
      .then(function (d) {
        cpStatusEl.textContent = d.connected
          ? 'Connected — redemptions will be sent into the game.'
          : 'Not connected yet.';
        cpConnectBtn.disabled = !!d.connected;
        cpDisconnectBtn.disabled = !d.connected;
      })
      .catch(function (err) { cpStatusEl.textContent = 'Status check failed: ' + err.message; });
  }

  cpConnectBtn.addEventListener('click', function () {
    window.ColonyCast.authFetch('/twitch/channelpoints/connect-link')
      .then(function (r) { return r.json(); })
      .then(function (d) {
        if (!d.url) throw new Error(d.message || d.error || 'no connect link');
        var target = d.url.startsWith('http') ? d.url
          : window.COLONYCAST_EBS_BASE + d.url;
        window.open(target, '_blank');
      })
      .catch(function (err) { cpStatusEl.textContent = 'Connect failed: ' + err.message; });
  });

  cpDisconnectBtn.addEventListener('click', function () {
    window.ColonyCast.authFetch('/twitch/channelpoints/disconnect', { method: 'POST' })
      .then(function () { refreshCpStatus(); })
      .catch(function (err) { cpStatusEl.textContent = 'Disconnect failed: ' + err.message; });
  });

  var orig = window.ColonyCast && window.ColonyCast.refreshWhoAmI;
  // Re-run pairing load once authorized (extension.js calls refreshWhoAmI on auth).
  var check = setInterval(function () {
    if (window.ColonyCast && window.ColonyCast.state.ready) {
      clearInterval(check);
      loadPairing();
      refreshCpStatus();
    }
  }, 300);
  setTimeout(function () { clearInterval(check); }, 15000);
  if (orig) window.ColonyCast.refreshWhoAmI = function () { orig(); loadPairing(); };
})();
