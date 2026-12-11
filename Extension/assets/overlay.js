// ColonyCast overlay wiring: toggle button + Votes/Store tabs.
// Poll and store rendering live in assets/cc-ui.js (shared with the panel).
(function () {
  var win = document.getElementById('ccWindow');
  var toggleBtn = document.getElementById('toggleBtn');
  var tabVotes = document.getElementById('tabVotes');
  var tabStore = document.getElementById('tabStore');
  var votesView = document.getElementById('votesView');
  var storeView = document.getElementById('storeView');
  var adminView = document.getElementById('adminView');
  var adminBtn = document.getElementById('adminBtn');
  var titleEl = document.getElementById('windowTitle');
  var headerBalance = document.getElementById('headerBalance');
  var balanceEl = document.getElementById('storeBalance');

  function setBalanceDisplay(n) {
    ColonyCastUI.setBalanceText(headerBalance, n);
    ColonyCastUI.setBalanceText(balanceEl, n);
  }

  function authFetch(path, options) { return window.ColonyCast.authFetch(path, options); }

  function openWindow() {
    win.hidden = false;
    polls.load();
    store.load();
  }
  function closeWindow() { win.hidden = true; }

  toggleBtn.addEventListener('click', function () {
    if (win.hidden) openWindow(); else closeWindow();
  });
  function showTab(which) {
    var votes = which === 'votes';
    var admin = which === 'admin';
    votesView.hidden = !votes;
    storeView.hidden = votes || admin;
    adminView.hidden = !admin;
    tabVotes.classList.toggle('active', votes);
    tabStore.classList.toggle('active', !votes && !admin);
    if (adminBtn) adminBtn.classList.toggle('active', admin);
    titleEl.textContent = votes ? 'Viewer Voting' : admin ? 'Administration' : 'Silver Store';
    headerBalance.hidden = votes || admin;
    if (which === 'store') store.load();
    if (admin) loadAdmin();
  }
  tabVotes.addEventListener('click', function () { showTab('votes'); });
  tabStore.addEventListener('click', function () { showTab('store'); });
  if (adminBtn) {
    adminBtn.addEventListener('click', function () {
      showTab(adminView.hidden ? 'admin' : 'votes');
    });
  }

  var polls = ColonyCastUI.createPolls({
    containerEl: document.getElementById('pollBody'),
    emptyEl: document.getElementById('pollEmpty'),
    questionEl: document.getElementById('pollQuestion'),
    optionsEl: document.getElementById('pollOptions'),
    metaEl: document.getElementById('pollMeta'),
    lastResultEl: document.getElementById('lastResult'),
    onBalance: setBalanceDisplay
  });

  var filterBtn = document.getElementById('storeFilterBtn');
  ColonyCastUI.installFilterToggle(filterBtn, document.getElementById('storeFilterPanel'));

  var store = ColonyCastUI.createStore({
    groupsEl: document.getElementById('storeGroups'),
    filterEl: document.getElementById('storeFilter'),
    chipsEl: document.getElementById('storeChips'),
    affordableEl: document.getElementById('storeAffordable'),
    mode: 'grid',
    onBalance: setBalanceDisplay,
    onFilterStateChange: function (active) { filterBtn.classList.toggle('has-filter', active); }
  });

  // ---- Administration (privileged roles only; server enforces too) ----
  var adminCommands = [];
  var adminCommandsLoaded = false;
  var adminPollId = null;
  var adminPairSecret = null;
  var adminStatusEl = document.getElementById('adminPollStatus');
  var adminCloseBtn = document.getElementById('adminCloseBtn');
  var adminCancelBtn = document.getElementById('adminCancelBtn');
  var adminOptionsEl = document.getElementById('adminOptions');
  var adminMsgEl = document.getElementById('adminCreateMsg');

  function isPrivilegedRole() {
    var role = window.ColonyCast && window.ColonyCast.state.role;
    return role === 'broadcaster' || role === 'moderator' || role === 'editor';
  }

  function loadAdminStatus() {
    if (!ready()) return;
    authFetch('/twitch/polls/current')
      .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
      .then(function (data) {
        if (data.poll) {
          adminPollId = data.poll.id;
          adminStatusEl.textContent = data.poll.question + ' (' + data.poll.mode + ')' +
            (data.poll.timeLeftSeconds != null ? ' — ends in ' + data.poll.timeLeftSeconds + 's' : ' — manual');
          adminCloseBtn.disabled = false;
          adminCancelBtn.disabled = false;
        } else {
          adminPollId = null;
          adminStatusEl.textContent = data.lastResult
            ? 'Last: ' + (data.lastResult.winnerLabel || data.lastResult.question)
            : 'No active poll.';
          adminCloseBtn.disabled = true;
          adminCancelBtn.disabled = true;
        }
      })
      .catch(function (err) { adminStatusEl.textContent = 'Status failed: ' + err.message; });
  }

  function addAdminOptionRow() {
    var rows = adminOptionsEl.querySelectorAll('.admin-opt-row');
    if (rows.length >= 6) return;
    var row = document.createElement('div');
    row.className = 'admin-opt-row';
    var sel = document.createElement('select');
    adminCommands.forEach(function (c) {
      var o = document.createElement('option');
      o.value = c.actionHash;
      o.textContent = (c.category ? c.category + ': ' : '') + c.name;
      sel.appendChild(o);
    });
    row.appendChild(sel);
    var rm = document.createElement('button');
    rm.type = 'button';
    rm.className = 'admin-btn ghost admin-opt-remove';
    rm.textContent = 'Remove';
    rm.addEventListener('click', function () { row.remove(); refreshAdminRemoveButtons(); });
    row.appendChild(rm);
    adminOptionsEl.appendChild(row);
    refreshAdminRemoveButtons();
  }

  function refreshAdminRemoveButtons() {
    var rows = adminOptionsEl.querySelectorAll('.admin-opt-row');
    rows.forEach(function (r) {
      r.querySelector('.admin-opt-remove').disabled = rows.length <= 2;
    });
  }

  function loadAdmin() {
    loadAdminStatus();
    var pairingBlock = document.getElementById('adminPairingBlock');
    var isBroadcaster = window.ColonyCast.state.role === 'broadcaster';
    pairingBlock.style.display = isBroadcaster ? '' : 'none';
    if (isBroadcaster) {
      authFetch('/twitch/pairing')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) {
          adminPairSecret = data.modSecret;
          document.getElementById('adminPairSecret').textContent = data.modSecret;
          document.getElementById('adminServerUrl').textContent = data.serverUrl;
        })
        .catch(function (err) {
          document.getElementById('adminPairSecret').textContent = 'Failed: ' + err.message;
        });
    }
    if (!adminCommandsLoaded) {
      authFetch('/twitch/commands')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) {
          adminCommands = data.commands;
          adminCommandsLoaded = true;
          while (adminOptionsEl.children.length < 2) addAdminOptionRow();
        })
        .catch(function (err) { adminMsgEl.textContent = 'Catalogue failed: ' + err.message; });
    }
  }

  document.getElementById('adminAddOptionBtn').addEventListener('click', addAdminOptionRow);
  document.getElementById('adminDurationSel').addEventListener('change', function () {
    var custom = this.value === 'custom';
    document.getElementById('adminDurationCustom').style.display = custom ? '' : 'none';
  });
  document.getElementById('adminCopyBtn').addEventListener('click', function () {
    if (adminPairSecret && navigator.clipboard) navigator.clipboard.writeText(adminPairSecret);
  });

  document.getElementById('adminCreateBtn').addEventListener('click', function () {
    var options = [];
    adminOptionsEl.querySelectorAll('select').forEach(function (sel) {
      if (sel.value) options.push({ label: sel.options[sel.selectedIndex].textContent, actionHash: sel.value });
    });
    if (options.length < 2) { adminMsgEl.textContent = 'Pick at least 2 options (load catalogue first).'; return; }
    var durationSel = document.getElementById('adminDurationSel');
    var duration;
    if (durationSel.value === 'custom') {
      duration = parseInt(document.getElementById('adminDurationCustom').value || '0', 10);
      if (!duration || duration < 1) { adminMsgEl.textContent = 'Enter custom duration seconds (1–3600).'; return; }
    } else {
      duration = parseInt(durationSel.value, 10) || 0;
    }
    var modeEl = document.querySelector('input[name="adminMode"]:checked');
    authFetch('/twitch/polls', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        question: document.getElementById('adminQuestion').value,
        options: options,
        durationSeconds: duration,
        mode: modeEl ? modeEl.value : 'votes'
      })
    }).then(function (r) { return r.json().then(function (d) { return { ok: r.ok, d: d }; }); })
      .then(function (res) {
        if (!res.ok) { adminMsgEl.textContent = 'Create failed: ' + (res.d.error || ''); return; }
        adminMsgEl.textContent = 'Poll open: ' + res.d.poll.question;
        loadAdminStatus();
        polls.load();
      })
      .catch(function (err) { adminMsgEl.textContent = 'Create failed: ' + err.message; });
  });

  function adminFinish(path) {
    var doFinish = function (pollId) {
      authFetch('/twitch/polls/' + pollId + path, { method: 'POST' })
        .then(function (r) { return r.json(); })
        .then(function (data) {
          if (data.result) {
            adminStatusEl.textContent = 'Finished: ' + (data.result.winnerLabel || (data.result.cancelled ? 'cancelled' : 'no winner'));
          }
          loadAdminStatus();
          polls.load();
        })
        .catch(function (err) { adminMsgEl.textContent = 'Failed: ' + err.message; });
    };
    if (adminPollId) { doFinish(adminPollId); return; }
    authFetch('/twitch/polls/current')
      .then(function (r) { return r.json(); })
      .then(function (data) { if (data.poll) doFinish(data.poll.id); });
  }
  adminCloseBtn.addEventListener('click', function () { adminFinish('/close'); });
  adminCancelBtn.addEventListener('click', function () { adminFinish('/cancel'); });

  // Reveal the shield button once we know the viewer's role.
  var roleWatch = setInterval(function () {
    if (window.ColonyCast && window.ColonyCast.state.role) {
      clearInterval(roleWatch);
      if (isPrivilegedRole() && adminBtn) adminBtn.hidden = false;
    }
  }, 300);
  setTimeout(function () { clearInterval(roleWatch); }, 15000);

  if (window.ColonyCast && window.ColonyCast.onBroadcast) {
    window.ColonyCast.onBroadcast(function (data) {
      if (!data || typeof data !== 'object') return;
      if (data.type === 'poll' || data.type === 'poll_vote' || data.type === 'poll_closed') polls.load();
      if (data.type === 'store_purchase') store.loadBalance();
    });
  }

  var check = setInterval(function () {
    if (window.ColonyCast && window.ColonyCast.state.ready) {
      clearInterval(check);
      polls.start(5000);
      store.start(15000);
    }
  }, 300);
  setTimeout(function () { clearInterval(check); }, 15000);
})();
