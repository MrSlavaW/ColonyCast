// ColonyCast overlay view: toggle button over the video + anchored window
// with Votes and Store tabs (mirrors the original RimConnect overlay layout).
(function () {
  var win = document.getElementById('ccWindow');
  var toggleBtn = document.getElementById('toggleBtn');
  var closeBtn = document.getElementById('closeBtn');
  var tabVotes = document.getElementById('tabVotes');
  var tabStore = document.getElementById('tabStore');
  var votesView = document.getElementById('votesView');
  var storeView = document.getElementById('storeView');
  var titleEl = document.getElementById('windowTitle');
  var headerBalance = document.getElementById('headerBalance');
  var pollEmpty = document.getElementById('pollEmpty');
  var pollBody = document.getElementById('pollBody');
  var pollQuestion = document.getElementById('pollQuestion');
  var pollOptions = document.getElementById('pollOptions');
  var pollMeta = document.getElementById('pollMeta');
  var lastResultEl = document.getElementById('lastResult');
  var filterEl = document.getElementById('storeFilter');
  var groupsEl = document.getElementById('storeGroups');
  var balanceEl = document.getElementById('storeBalance');
  var storeMsg = document.getElementById('storeMsg');

  var balance = 0;
  var allItems = [];
  var cooldownUntil = {}; // actionHash -> timestamp ms
  var pollTimer = null;
  var balanceTimer = null;

  function openWindow() {
    win.hidden = false;
    loadPoll();
    loadStore();
    if (!pollTimer) pollTimer = setInterval(loadPoll, 5000);
    if (!balanceTimer) balanceTimer = setInterval(loadBalance, 15000);
  }
  function closeWindow() { win.hidden = true; }

  toggleBtn.addEventListener('click', function () {
    if (win.hidden) openWindow(); else closeWindow();
  });
  closeBtn.addEventListener('click', closeWindow);

  function showTab(which) {
    var votes = which === 'votes';
    votesView.hidden = !votes;
    storeView.hidden = votes;
    tabVotes.classList.toggle('active', votes);
    tabStore.classList.toggle('active', !votes);
    titleEl.textContent = votes ? 'Viewer Voting' : 'Silver Store';
    headerBalance.hidden = votes;
    if (!votes) loadStore();
  }
  tabVotes.addEventListener('click', function () { showTab('votes'); });
  tabStore.addEventListener('click', function () { showTab('store'); });

  function silverIconEl() {
    var img = document.createElement('img');
    img.src = 'assets/silver.svg';
    img.className = 'silver-icon';
    img.alt = 'silver';
    return img;
  }

  function setBalanceDisplay(n) {
    [headerBalance, balanceEl].forEach(function (el) {
      if (!el) return;
      el.innerHTML = '';
      el.appendChild(silverIconEl());
      el.appendChild(document.createTextNode(String(n)));
    });
  }

  function ready() { return window.ColonyCast && window.ColonyCast.state.ready; }
  function authFetch(path, options) { return window.ColonyCast.authFetch(path, options); }

  // ---- Polls ----
  function loadPoll() {
    if (!ready()) return;
    authFetch('/twitch/polls/current')
      .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
      .then(function (data) {
        renderPoll(data.poll);
        if (data.lastResult) {
          lastResultEl.hidden = false;
          lastResultEl.textContent = 'Last result: ' + data.lastResult.question + ' → ' +
            data.lastResult.winnerLabel + ' (' + data.lastResult.winnerVotes + '/' + data.lastResult.totalVotes + ' votes)';
        }
      })
      .catch(function (err) { console.log('[ColonyCast overlay] poll load failed', err); });
  }

  function renderPoll(poll) {
    if (!poll) {
      pollEmpty.hidden = false;
      pollBody.hidden = true;
      return;
    }
    pollEmpty.hidden = true;
    pollBody.hidden = false;
    pollQuestion.textContent = poll.question;
    pollOptions.innerHTML = '';
    var total = poll.options.reduce(function (s, o) { return s + o.votes; }, 0);
    poll.options.forEach(function (opt, i) {
      var btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'poll-option';
      var pct = total > 0 ? Math.round(100 * opt.votes / total) : 0;
      btn.textContent = opt.label + ' — ' + opt.votes + ' (' + pct + '%)';
      var bar = document.createElement('div');
      bar.className = 'poll-bar';
      var fill = document.createElement('div');
      fill.className = 'poll-bar-fill';
      fill.style.width = pct + '%';
      bar.appendChild(fill);
      btn.appendChild(bar);
      btn.addEventListener('click', function () { vote(i); });
      pollOptions.appendChild(btn);
    });
    pollMeta.textContent = total + ' vote(s)';
  }

  function vote(index) {
    authFetch('/twitch/polls/current')
      .then(function (r) { return r.json(); })
      .then(function (data) {
        if (!data.poll) return null;
        return authFetch('/twitch/polls/' + data.poll.id + '/vote', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ optionIndex: index })
        }).then(function (r) { return r.json(); });
      })
      .then(function (data) { if (data && data.poll) renderPoll(data.poll); })
      .catch(function (err) { console.log('[ColonyCast overlay] vote failed', err); });
  }

  // ---- Store ----
  function loadBalance() {
    if (!ready()) return;
    authFetch('/twitch/balance')
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (data) {
        if (!data) return;
        balance = data.balance;
        setBalanceDisplay(balance);
        renderGroups();
      })
      .catch(function () { /* keep last known balance */ });
  }

  function loadStore() {
    if (!ready()) return;
    authFetch('/twitch/store?limit=2000')
      .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
      .then(function (data) {
        balance = data.balance;
        allItems = data.items;
        setBalanceDisplay(balance);
        renderGroups();
      })
      .catch(function (err) {
        storeMsg.textContent = 'Store failed to load: ' + err.message;
      });
  }

  function visibleItems() {
    var q = (filterEl.value || '').trim().toLowerCase();
    if (!q) return allItems;
    return allItems.filter(function (i) {
      return (i.name || '').toLowerCase().indexOf(q) >= 0 || (i.category || '').toLowerCase().indexOf(q) >= 0;
    });
  }

  function renderGroups() {
    var items = visibleItems();
    groupsEl.innerHTML = '';
    var byCat = {};
    items.forEach(function (i) {
      var cat = i.category || 'Other';
      (byCat[cat] = byCat[cat] || []).push(i);
    });
    // Original starts with Colonists; keep important storefront categories first.
    var catOrder = ['Colonists', 'Event', 'Item', 'Gear', 'Apparel', 'Orbital', 'Weather', 'Health effect'];
    Object.keys(byCat).sort(function (a, b) {
      var ia = catOrder.indexOf(a), ib = catOrder.indexOf(b);
      if (ia === -1) ia = 999;
      if (ib === -1) ib = 999;
      return ia !== ib ? ia - ib : a.localeCompare(b);
    }).forEach(function (cat) {
      var h = document.createElement('div');
      h.className = 'store-category';
      h.textContent = cat;
      groupsEl.appendChild(h);
      var grid = document.createElement('div');
      grid.className = 'store-grid';
      byCat[cat].forEach(function (item) { grid.appendChild(itemCard(item)); });
      groupsEl.appendChild(grid);
    });
    if (items.length === 0) {
      groupsEl.innerHTML = '<div class="muted">No items match. Is the mod connected?</div>';
    }
  }

  function itemCard(item) {
    var card = document.createElement('div');
    card.className = 'item-card';

    var name = document.createElement('div');
    name.className = 'item-name';
    name.textContent = item.name;
    card.appendChild(name);

    var costRow = document.createElement('div');
    costRow.className = 'item-cost';
    var qty = document.createElement('input');
    qty.type = 'number';
    qty.min = '1';
    qty.max = '10';
    qty.value = '1';
    costRow.appendChild(silverIconEl());
    costRow.appendChild(document.createTextNode(' ' + item.costSilverStore + '  x '));
    costRow.appendChild(qty);
    card.appendChild(costRow);

    var btn = document.createElement('button');
    btn.type = 'button';
    btn.className = 'buy-btn';

    function refreshBtn() {
      var amount = Math.max(1, Math.min(10, parseInt(qty.value || '1', 10) || 1));
      var total = item.costSilverStore * amount;
      var until = cooldownUntil[item.actionHash] || 0;
      var cooling = Date.now() < until;
      btn.innerHTML = '';
      if (cooling) {
        btn.textContent = 'Cooldown…';
      } else {
        btn.appendChild(silverIconEl());
        btn.appendChild(document.createTextNode(String(total)));
      }
      btn.disabled = cooling || balance < total;
    }
    qty.addEventListener('input', refreshBtn);
    btn.addEventListener('click', function () {
      var amount = Math.max(1, Math.min(10, parseInt(qty.value || '1', 10) || 1));
      buy(item, amount, refreshBtn);
    });
    card.appendChild(btn);
    refreshBtn();
    card._refreshBtn = refreshBtn;
    return card;
  }

  function buy(item, amount, refreshBtn) {
    authFetch('/twitch/store/buy', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ actionHash: item.actionHash, amount: amount })
    }).then(function (r) {
      return r.json().then(function (data) { return { ok: r.ok, status: r.status, data: data }; });
    }).then(function (res) {
      if (res.ok) {
        balance = res.data.balance;
        setBalanceDisplay(balance);
        storeMsg.textContent = 'Bought ' + item.name + ' x' + amount + '.';
        loadStore();
      } else if (res.status === 429) {
        cooldownUntil[item.actionHash] = Date.now() + (res.data.retryAfterMs || 1000);
        storeMsg.textContent = item.name + ' is on cooldown.';
        if (refreshBtn) refreshBtn();
        setTimeout(refreshBtn, res.data.retryAfterMs || 1000);
      } else {
        storeMsg.textContent = 'Buy failed: ' + (res.data.message || res.data.error || res.status);
        loadStore();
      }
    }).catch(function (err) {
      storeMsg.textContent = 'Buy failed: ' + err.message;
    });
  }

  var filterTimer = null;
  filterEl.addEventListener('input', function () {
    clearTimeout(filterTimer);
    filterTimer = setTimeout(renderGroups, 200);
  });

  // Start timers once authorized (same pattern as panel/live pages).
  var check = setInterval(function () {
    if (ready()) {
      clearInterval(check);
      loadPoll();
      loadStore();
    }
  }, 300);
  setTimeout(function () { clearInterval(check); }, 15000);
})();
