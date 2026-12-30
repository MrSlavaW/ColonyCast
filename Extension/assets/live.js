(function () {
  var createdPollId = null;
  var stateEl = document.getElementById('pollState');
  var closeBtn = document.getElementById('closeBtn');
  var cancelBtn = document.getElementById('cancelBtn');

  function log(text) { stateEl.textContent = text; }

  var form = ColonyCastUI.createPollForm({
    rowsEl: document.getElementById('optionRows'),
    favChipsEl: document.getElementById('favChips'),
    addBtnEl: document.getElementById('addOptionBtn'),
    questionEl: document.getElementById('question'),
    durationSelEl: document.getElementById('durationSel'),
    durationCustomEl: document.getElementById('durationCustom'),
    minVotesEl: document.getElementById('minVotes'),
    tieSelEl: document.getElementById('tieSel'),
    modeName: 'pollMode',
    pickerPosition: 'page',
    pickerRightOffset: 24,
    createBtnEl: document.getElementById('createBtn'),
    statusEl: stateEl,
    onCreated: function (poll) {
      createdPollId = poll.id;
      closeBtn.disabled = false;
      cancelBtn.disabled = false;
    }
  });

  function finishPoll(path) {
    if (!createdPollId) return;
    window.ColonyCast.authFetch('/twitch/polls/' + createdPollId + path, { method: 'POST' })
      .then(function (r) { return r.json().then(function (d) { return { ok: r.ok, d: d }; }); })
      .then(function (res) {
        if (!res.ok) { log('Failed: ' + (res.d.error || '')); return; }
        var r = res.d.result;
        var outcome = r.cancelled ? 'cancelled'
          : r.winnerLabel ? r.winnerLabel + (r.tie ? ' (tie)' : '')
          : r.tie ? 'tie — no winner'
          : r.quorumMet === false ? 'not enough votes/ silver'
          : 'no winner';
        log('Result: ' + outcome + ' (' + r.winnerVotes + '/' + r.totalVotes + ')' +
          (r.enqueued ? ' — sent to the game.' : ' — nothing sent.'));
        closeBtn.disabled = true;
        cancelBtn.disabled = true;
      })
      .catch(function (err) { log('Failed: ' + err.message); });
  }

  closeBtn.addEventListener('click', function () { finishPoll('/close'); });
  cancelBtn.addEventListener('click', function () { finishPoll('/cancel'); });

  var cpStatusEl = document.getElementById('cpStatus');
  var cpConnectBtn = document.getElementById('cpConnectBtn');
  var cpDisconnectBtn = document.getElementById('cpDisconnectBtn');

  function refreshCpStatus() {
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

  var cpMappingsEl = document.getElementById('cpMappings');
  var cpCommandSel = document.getElementById('cpCommandSel');

  function refreshCpMappings() {
    window.ColonyCast.authFetch('/twitch/channel-points/rewards')
      .then(function (r) { return r.json(); })
      .then(function (d) {
        var rows = (d.rewards || []).map(function (m) {
          return (m.rewardId || 'title: ' + m.title) + '  →  ' + m.actionHash + ' x' + m.amount;
        });
        cpMappingsEl.textContent = rows.length ? rows.join('\n')
          : 'No mappings yet. For a first test: reward title "Test" → command "Channel Points Test" x1.';
      })
      .catch(function (err) { cpMappingsEl.textContent = 'Mappings load failed: ' + err.message; });
  }

  function loadCpCommands() {
    window.ColonyCast.authFetch('/twitch/commands')
      .then(function (r) { return r.json(); })
      .then(function (d) {
        cpCommandSel.innerHTML = '';
        (d.commands || []).forEach(function (c) {
          var opt = document.createElement('option');
          opt.value = c.actionHash;
          opt.textContent = (c.category ? c.category + ': ' : '') + (c.name || c.actionHash);
          if (c.name === 'Channel Points Test') opt.selected = true;
          cpCommandSel.appendChild(opt);
        });
        cpMappingsEl.textContent = cpMappingsEl.textContent === '—' ? 'Loaded ' + (d.commands || []).length + ' commands.' : cpMappingsEl.textContent;
      })
      .catch(function (err) { cpMappingsEl.textContent = 'Commands load failed: ' + err.message; });
  }

  document.getElementById('cpSaveBtn').addEventListener('click', function () {
    var body = {
      rewardId: document.getElementById('cpRewardId').value.trim(),
      title: document.getElementById('cpRewardTitle').value.trim(),
      actionHash: cpCommandSel.value,
      amount: parseInt(document.getElementById('cpAmount').value, 10) || 1
    };
    window.ColonyCast.authFetch('/twitch/channel-points/rewards', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body)
    })
      .then(function (r) { return r.json().then(function (d) { return { ok: r.ok, d: d }; }); })
      .then(function (res) {
        if (!res.ok) throw new Error(res.d.message || res.d.error || 'save failed');
        refreshCpMappings();
      })
      .catch(function (err) { cpMappingsEl.textContent = 'Save failed: ' + err.message; });
  });

  var check = setInterval(function () {
    if (window.ColonyCast && window.ColonyCast.state.ready) {
      clearInterval(check);
      form.loadCommands();
      refreshCpStatus();
      loadCpCommands();
      refreshCpMappings();
    }
  }, 300);
  setTimeout(function () { clearInterval(check); }, 15000);
})();
