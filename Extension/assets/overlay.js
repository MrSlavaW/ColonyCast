// ColonyCast overlay wiring: toggle button + Votes/Store tabs.
// Poll and store rendering live in assets/cc-ui.js (shared with the panel).
(function () {
  var win = document.getElementById('ccWindow');
  var toggleBtn = document.getElementById('toggleBtn');
  var tabVotes = document.getElementById('tabVotes');
  var tabStore = document.getElementById('tabStore');
  var tabColonists = document.getElementById('tabColonists');
  var votesView = document.getElementById('votesView');
  var storeView = document.getElementById('storeView');
  var colonistsView = document.getElementById('colonistsView');
  var adminView = document.getElementById('adminView');
  var adminBtn = document.getElementById('adminBtn');
  var titleEl = document.getElementById('windowTitle');
  var headerBalance = document.getElementById('headerBalance');
  var purchaseLimitInfo = document.getElementById('purchaseLimitInfo');
  var balanceEl = document.getElementById('storeBalance');

  function setBalanceDisplay(n) {
    ColonyCastUI.setBalanceText(headerBalance, n);
    ColonyCastUI.setBalanceText(balanceEl, n);
  }

  function authFetch(path, options) { return window.ColonyCast.authFetch(path, options); }
  function ready() { return window.ColonyCast && window.ColonyCast.state.ready; }

  // Presence ping: lets the mod's manual-bind picker list viewers who
  // actually opened this menu (server tags it with the current stream session).
  function pingPresence() {
    if (!ready()) return;
    authFetch('/twitch/presence', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ displayName: window.ColonyCast.state.displayName })
    }).catch(function () { /* presence is best-effort */ });
  }

  function openWindow() {
    win.hidden = false;
    pingPresence();
    polls.load();
    store.load();
  }
  function closeWindow() { win.hidden = true; }

  toggleBtn.addEventListener('click', function () {
    if (win.hidden) openWindow(); else closeWindow();
  });
  win.addEventListener('dblclick', function (e) {
    e.preventDefault();
    e.stopPropagation();
  });
  toggleBtn.addEventListener('dblclick', function (e) {
    e.preventDefault();
    e.stopPropagation();
  });
  function showTab(which) {
    var votes = which === 'votes';
    var storeTab = which === 'store';
    var colonists = which === 'colonists';
    var admin = which === 'admin';
    votesView.hidden = !votes;
    storeView.hidden = !storeTab;
    colonistsView.hidden = !colonists;
    adminView.hidden = !admin;
    tabVotes.classList.toggle('active', votes);
    tabStore.classList.toggle('active', storeTab);
    if (tabColonists) tabColonists.classList.toggle('active', colonists);
    if (adminBtn) adminBtn.classList.toggle('active', admin);
    titleEl.textContent = votes ? 'Viewer Voting'
      : colonists ? 'Colonists'
      : admin ? 'Administration' : 'Silver Store';
    headerBalance.hidden = !storeTab;
    if (purchaseLimitInfo) purchaseLimitInfo.hidden = !storeTab || !purchaseLimitInfo.textContent;
    if (storeTab) store.load();
    if (colonists) colonistsWidget.load();
    if (admin) {
      loadAdmin();
      if (!adminStatusTimer) {
        adminStatusTimer = setInterval(function () {
          if (!adminView.hidden) loadAdminStatus();
        }, 5000);
      }
    }
  }
  tabVotes.addEventListener('click', function () { showTab('votes'); });
  tabStore.addEventListener('click', function () { showTab('store'); });
  if (tabColonists) tabColonists.addEventListener('click', function () { showTab('colonists'); });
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
    limitEl: document.getElementById('purchaseLimitInfo'),
    onBalance: setBalanceDisplay,
    onFilterStateChange: function (active) { filterBtn.classList.toggle('has-filter', active); }
  });

  var colonistsWidget = ColonyCastUI.createColonists({
    containerEl: document.getElementById('colonistsContent'),
    onData: function (data) {
      // Whole-section hide: the Colonists tab disappears for everyone
      // (broadcaster included) while the section is turned off in Administration.
      if (!tabColonists || !data) return;
      var hiddenFromMe = !data.publicRoster;
      tabColonists.style.display = hiddenFromMe ? 'none' : '';
      if (hiddenFromMe && !colonistsView.hidden) showTab('votes');
    }
  });

  // ---- Administration (privileged roles only; server enforces too) ----
  var adminCommands = [];
  var adminCommandsLoaded = false;
  var adminPollId = null;
  var adminPairSecret = null;
  var adminStatusTimer = null;
  var adminStatusEl = document.getElementById('adminPollStatus');
  var adminCloseBtn = document.getElementById('adminCloseBtn');
  var adminCancelBtn = document.getElementById('adminCancelBtn');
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

  function loadAdmin() {
    loadAdminStatus();
    var rosterBlock = document.getElementById('adminRosterBlock');
    var rosterCheckbox = document.getElementById('adminRosterVisible');
    var rosterIsBroadcaster = window.ColonyCast.state.role === 'broadcaster';
    rosterBlock.style.display = rosterIsBroadcaster ? '' : 'none';
    if (rosterIsBroadcaster && ready()) {
      authFetch('/twitch/colonists')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) { rosterCheckbox.checked = !!data.publicRoster; })
        .catch(function () { /* keep last known state */ });
    }
    var pairingBlock = document.getElementById('adminPairingBlock');
    var isBroadcaster = window.ColonyCast.state.role === 'broadcaster';
    pairingBlock.style.display = isBroadcaster ? '' : 'none';
    if (isBroadcaster) {
      authFetch('/twitch/pairing')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) {
          // Secret is never rendered anywhere; the Copy button uses the stored value.
          adminPairSecret = data.modSecret;
          document.getElementById('adminServerUrl').textContent = data.serverUrl;
        })
        .catch(function (err) {
          document.getElementById('adminServerUrl').textContent = 'Failed to load: ' + err.message;
        });
    }
    if (!adminCommandsLoaded) {
      adminCommandsLoaded = true;
      adminForm.loadCommands();
    }
  }

  // Full poll creator (same component as the Live page): search rows,
  // favourites, duration incl. custom, mode, min threshold, tie behavior.
  var adminForm = ColonyCastUI.createPollForm({
    rowsEl: document.getElementById('adminOptionRows'),
    favChipsEl: document.getElementById('adminFavChips'),
    addBtnEl: document.getElementById('adminAddOptionBtn'),
    questionEl: document.getElementById('adminQuestion'),
    durationSelEl: document.getElementById('adminDurationSel'),
    durationCustomEl: document.getElementById('adminDurationCustom'),
    minVotesEl: document.getElementById('adminMinVotes'),
    tieSelEl: document.getElementById('adminTieSel'),
    modeName: 'adminMode',
    pickerPosition: 'overlay',
    pickerRightOffset: 584,
    createBtnEl: document.getElementById('adminCreateBtn'),
    statusEl: adminMsgEl,
    onCreated: function (poll) {
      adminPollId = poll.id;
      loadAdminStatus();
      polls.load();
    }
  });

  document.getElementById('adminRosterVisible').addEventListener('change', function () {
    var checkbox = this;
    var msgEl = document.getElementById('adminRosterMsg');
    if (!ready()) return;
    authFetch('/twitch/colonists/settings', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ publicRoster: checkbox.checked })
    })
      .then(function (r) {
        return r.json().then(function (d) { return { ok: r.ok, d: d }; });
      })
      .then(function (res) {
        if (!res.ok) throw new Error(res.d.error || 'save failed');
        msgEl.textContent = checkbox.checked ? 'Colonists section is visible to viewers.' : 'Colonists section is hidden from viewers.';
        colonistsWidget.load();
      })
      .catch(function (err) {
        checkbox.checked = !checkbox.checked; // revert to server state
        msgEl.textContent = 'Failed to save: ' + err.message;
      });
  });

  document.getElementById('adminCopyBtn').addEventListener('click', function () {
    if (adminPairSecret && navigator.clipboard) navigator.clipboard.writeText(adminPairSecret);
  });

  // Pairing section starts collapsed; only broadcaster sees it at all (loadAdmin hides it otherwise).
  document.getElementById('adminPairToggle').addEventListener('click', function () {
    var content = document.getElementById('adminPairContent');
    content.hidden = !content.hidden;
    this.textContent = content.hidden ? 'Show' : 'Hide';
    this.setAttribute('aria-expanded', String(!content.hidden));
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
      if (data.type === 'raffle' || data.type === 'raffle_closed') colonistsWidget.load();
    });
  }

  var check = setInterval(function () {
    if (window.ColonyCast && window.ColonyCast.state.ready) {
      clearInterval(check);
      polls.start(5000);
      store.start(15000);
      colonistsWidget.start(15000);
    }
  }, 300);
  setTimeout(function () { clearInterval(check); }, 15000);
})();
