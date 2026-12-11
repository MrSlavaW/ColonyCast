// ColonyCast shared UI components: polls + loyalty store.
// Used by both the overlay view (mode "grid") and the panel view (mode "list").
// Auth/state come from assets/extension.js (window.ColonyCast).
window.ColonyCastUI = (function () {
  var CATEGORY_PRIORITY = ['Colonists', 'Event', 'Item', 'Gear', 'Apparel', 'Orbital', 'Weather', 'Health effect'];

  function ready() { return window.ColonyCast && window.ColonyCast.state.ready; }
  function authFetch(path, options) { return window.ColonyCast.authFetch(path, options); }

  function silverIconEl() {
    var img = document.createElement('img');
    img.src = 'assets/silver.svg';
    img.className = 'silver-icon';
    img.alt = 'silver';
    return img;
  }

  function setBalanceText(el, n) {
    if (!el) return;
    el.innerHTML = '';
    el.appendChild(silverIconEl());
    el.appendChild(document.createTextNode(String(n)));
  }

  // Funnel button toggles a filter panel (category chips + affordable toggle).
  function installFilterToggle(btn, panel) {
    if (!btn || !panel) return;
    btn.addEventListener('click', function () {
      panel.hidden = !panel.hidden;
      btn.setAttribute('aria-expanded', String(!panel.hidden));
    });
  }

  function sortCategories(cats) {
    return cats.slice().sort(function (a, b) {
      var ia = CATEGORY_PRIORITY.indexOf(a), ib = CATEGORY_PRIORITY.indexOf(b);
      if (ia === -1) ia = 999;
      if (ib === -1) ib = 999;
      return ia !== ib ? ia - ib : a.localeCompare(b);
    });
  }

  // ---- Polls widget ---------------------------------------------------------
  // opts: containerEl (shown/hidden with poll), emptyEl (optional, shown when no poll),
  //       questionEl, optionsEl, metaEl, lastResultEl (optional)
  function createPolls(opts) {
    var currentMode = 'votes';
    var wager = 10;
    var wagerRow = null;
    var wagerInput = null;

    function scoreOf(poll, opt) { return poll.mode === 'silver' ? (opt.silver || 0) : opt.votes; }

    function ensureWagerRow() {
      if (wagerRow) return wagerRow;
      wagerRow = document.createElement('div');
      wagerRow.className = 'poll-wager';
      wagerRow.appendChild(document.createTextNode('Your silver wager: '));
      wagerInput = document.createElement('input');
      wagerInput.type = 'number';
      wagerInput.min = '1';
      wagerInput.value = String(wager);
      wagerInput.style.width = '80px';
      wagerInput.addEventListener('input', function () {
        var v = parseInt(wagerInput.value || '1', 10);
        wager = isNaN(v) || v < 1 ? 1 : v;
      });
      wagerRow.appendChild(wagerInput);
      wagerRow.appendChild(document.createTextNode(' — click an option to pour silver on it.'));
      if (opts.optionsEl.parentNode) opts.optionsEl.parentNode.insertBefore(wagerRow, opts.optionsEl);
      return wagerRow;
    }

    function render(poll) {
      if (!poll) {
        if (opts.emptyEl) opts.emptyEl.hidden = false;
        if (opts.containerEl) opts.containerEl.hidden = true;
        if (wagerRow) wagerRow.style.display = 'none';
        currentMode = 'votes';
        return;
      }
      currentMode = poll.mode === 'silver' ? 'silver' : 'votes';
      if (opts.emptyEl) opts.emptyEl.hidden = true;
      if (opts.containerEl) opts.containerEl.hidden = false;
      if (currentMode === 'silver') {
        ensureWagerRow();
        wagerRow.style.display = '';
      } else if (wagerRow) {
        wagerRow.style.display = 'none';
      }
      opts.questionEl.textContent = poll.question;
      opts.optionsEl.innerHTML = '';
      var total = poll.options.reduce(function (s, o) { return s + scoreOf(poll, o); }, 0);
      poll.options.forEach(function (opt, i) {
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'poll-option';
        var score = scoreOf(poll, opt);
        var pct = total > 0 ? Math.round(100 * score / total) : 0;
        if (currentMode === 'silver') {
          btn.appendChild(document.createTextNode(opt.label + ' — '));
          btn.appendChild(silverIconEl());
          btn.appendChild(document.createTextNode(' ' + score + ' (' + pct + '%) · ' + opt.votes + ' voters'));
        } else {
          btn.textContent = opt.label + ' — ' + opt.votes + ' (' + pct + '%)';
        }
        var bar = document.createElement('div');
        bar.className = 'poll-bar';
        var fill = document.createElement('div');
        fill.className = 'poll-bar-fill';
        fill.style.width = pct + '%';
        bar.appendChild(fill);
        btn.appendChild(bar);
        btn.addEventListener('click', function () { vote(i); });
        opts.optionsEl.appendChild(btn);
      });
      if (opts.metaEl) {
        opts.metaEl.textContent = currentMode === 'silver'
          ? total + ' silver poured.'
          : total + ' vote(s). Click an option to vote.';
      }
      if (poll.timeLeftSeconds != null && opts.metaEl) {
        opts.metaEl.textContent += ' Ends in ' + poll.timeLeftSeconds + 's.';
      }
    }

    function renderLastResult(res) {
      if (!opts.lastResultEl || !res) return;
      opts.lastResultEl.hidden = false;
      var outcome;
      if (res.cancelled) outcome = 'cancelled by moderator';
      else if (res.winnerLabel) outcome = res.winnerLabel + (res.tie ? ' (tie)' : '');
      else if (res.tie) outcome = 'tie — no winner';
      else if (res.quorumMet === false) outcome = 'not enough votes';
      else if (res.totalVotes === 0) outcome = 'no votes';
      else outcome = 'no winner';
      if (res.enqueuedCount > 1) outcome += ' · ' + res.enqueuedCount + ' options sent';
      opts.lastResultEl.textContent = 'Last result: ' + res.question + ' → ' + outcome +
        ' (' + res.winnerVotes + '/' + res.totalVotes + ' votes)';
    }

    function vote(index) {
      if (!ready()) return;
      authFetch('/twitch/polls/current')
        .then(function (r) { return r.json(); })
        .then(function (data) {
          if (!data.poll) return null;
          return authFetch('/twitch/polls/' + data.poll.id + '/vote', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ optionIndex: index, amount: wager })
          }).then(function (r) { return r.json(); });
        })
        .then(function (data) {
          if (data && data.poll) render(data.poll);
          if (data && data.balance != null && opts.onBalance) opts.onBalance(data.balance);
        })
        .catch(function (err) { console.log('[ColonyCast] vote failed', err); });
    }

    function load() {
      if (!ready()) return Promise.resolve();
      return authFetch('/twitch/polls/current')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) {
          render(data.poll);
          renderLastResult(data.lastResult);
        })
        .catch(function (err) { console.log('[ColonyCast] poll load failed', err); });
    }

    return {
      load: load,
      start: function (intervalMs) {
        load();
        if (intervalMs) setInterval(load, intervalMs);
      }
    };
  }

  // ---- Store widget ---------------------------------------------------------
  // opts: groupsEl, filterEl (optional), chipsEl (optional), affordableEl (optional checkbox),
  //       mode: "grid" (overlay cards) | "list" (panel rows), onBalance(balance)
  function createStore(opts) {
    var balance = 0;
    var allItems = [];
    var activeCategory = null; // null = All
    var cooldownUntil = {};    // actionHash -> ts ms

    function onBalance() { if (opts.onBalance) opts.onBalance(balance); }

    function buildChips() {
      if (!opts.chipsEl) return;
      opts.chipsEl.innerHTML = '';
      var cats = [];
      allItems.forEach(function (i) {
        var c = i.category || 'Other';
        if (cats.indexOf(c) < 0) cats.push(c);
      });
      var all = document.createElement('button');
      all.type = 'button';
      all.className = 'chip' + (!activeCategory ? ' active' : '');
      all.textContent = 'All';
      all.addEventListener('click', function () { activeCategory = null; buildChips(); render(); notifyFilterState(); });
      opts.chipsEl.appendChild(all);
      sortCategories(cats).forEach(function (cat) {
        var chip = document.createElement('button');
        chip.type = 'button';
        chip.className = 'chip' + (activeCategory === cat ? ' active' : '');
        chip.textContent = cat;
        chip.addEventListener('click', function () { activeCategory = cat; buildChips(); render(); notifyFilterState(); });
        opts.chipsEl.appendChild(chip);
      });
    }

    function visibleItems() {
      var q = opts.filterEl ? (opts.filterEl.value || '').trim().toLowerCase() : '';
      var affordableOnly = opts.affordableEl && opts.affordableEl.checked;
      return allItems.filter(function (i) {
        if (activeCategory && (i.category || 'Other') !== activeCategory) return false;
        if (affordableOnly && balance < i.costSilverStore) return false;
        if (!q) return true;
        return (i.name || '').toLowerCase().indexOf(q) >= 0 || (i.category || '').toLowerCase().indexOf(q) >= 0;
      });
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
          onBalance();
          load();
        } else if (res.status === 429) {
          cooldownUntil[item.actionHash] = Date.now() + (res.data.retryAfterMs || 1000);
          if (refreshBtn) refreshBtn();
          setTimeout(function () { if (refreshBtn) refreshBtn(); }, (res.data.retryAfterMs || 1000) + 50);
        } else {
          console.log('[ColonyCast] buy failed', res.status, res.data);
          load();
        }
      }).catch(function (err) { console.log('[ColonyCast] buy failed', err); });
    }

    // Grid card (overlay)
    function itemCard(item) {
      var card = document.createElement('div');
      card.className = 'item-card';

      var name = document.createElement('div');
      name.className = 'item-name';
      name.textContent = item.name;
      card.appendChild(name);

      var qtyVal = 1;
      var costRow = document.createElement('div');
      costRow.className = 'item-cost';
      costRow.appendChild(silverIconEl());
      costRow.appendChild(document.createTextNode(' ' + item.costSilverStore));
      card.appendChild(costRow);

      var qtyRow = document.createElement('div');
      qtyRow.className = 'qty-row';
      var minus = document.createElement('button');
      minus.type = 'button'; minus.className = 'qty-btn'; minus.textContent = '−';
      var qtySpan = document.createElement('span');
      qtySpan.className = 'qty-val';
      qtySpan.textContent = '1';
      var plus = document.createElement('button');
      plus.type = 'button'; plus.className = 'qty-btn'; plus.textContent = '+';
      qtyRow.appendChild(minus);
      qtyRow.appendChild(qtySpan);
      qtyRow.appendChild(plus);
      card.appendChild(qtyRow);

      var btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'buy-btn';
      function refreshBtn() {
        var total = item.costSilverStore * qtyVal;
        var cooling = Date.now() < (cooldownUntil[item.actionHash] || 0);
        btn.innerHTML = '';
        if (cooling) {
          btn.textContent = 'Cooldown…';
        } else {
          btn.appendChild(silverIconEl());
          btn.appendChild(document.createTextNode(String(total)));
        }
        btn.disabled = cooling || balance < total;
      }
      minus.addEventListener('click', function () {
        qtyVal = Math.max(1, qtyVal - 1); qtySpan.textContent = String(qtyVal); refreshBtn();
      });
      plus.addEventListener('click', function () {
        qtyVal = Math.min(10, qtyVal + 1); qtySpan.textContent = String(qtyVal); refreshBtn();
      });
      btn.addEventListener('click', function () { buy(item, qtyVal, refreshBtn); });
      card.appendChild(btn);
      refreshBtn();
      return card;
    }

    // List row (panel)
    function itemRow(item) {
      var row = document.createElement('div');
      row.style.margin = '6px 0';
      var label = document.createElement('span');
      label.appendChild(document.createTextNode((item.category ? item.category + ': ' : '') + item.name + ' — '));
      label.appendChild(silverIconEl());
      label.appendChild(document.createTextNode(' ' + item.costSilverStore + ' '));
      row.appendChild(label);
      var btn = document.createElement('button');
      btn.type = 'button';
      btn.textContent = 'Buy';
      function refreshBtn() {
        var cooling = Date.now() < (cooldownUntil[item.actionHash] || 0);
        btn.disabled = cooling || balance < item.costSilverStore;
      }
      btn.addEventListener('click', function () { buy(item, 1, refreshBtn); });
      row.appendChild(btn);
      refreshBtn();
      return row;
    }

    function render() {
      var items = visibleItems();
      opts.groupsEl.innerHTML = '';
      if (opts.mode === 'grid') {
        var byCat = {};
        items.forEach(function (i) {
          var cat = i.category || 'Other';
          (byCat[cat] = byCat[cat] || []).push(i);
        });
        sortCategories(Object.keys(byCat)).forEach(function (cat) {
          var h = document.createElement('div');
          h.className = 'store-category';
          h.textContent = cat;
          opts.groupsEl.appendChild(h);
          var grid = document.createElement('div');
          grid.className = 'store-grid';
          byCat[cat].forEach(function (item) { grid.appendChild(itemCard(item)); });
          opts.groupsEl.appendChild(grid);
        });
      } else {
        items.forEach(function (item) { opts.groupsEl.appendChild(itemRow(item)); });
      }
      if (items.length === 0) {
        opts.groupsEl.innerHTML = '<div class="muted">No items match. Is the mod connected?</div>';
      }
    }

    function load() {
      if (!ready()) return Promise.resolve();
      return authFetch('/twitch/store?limit=2000')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) {
          balance = data.balance;
          allItems = data.items;
          onBalance();
          buildChips();
          render();
        })
        .catch(function (err) { console.log('[ColonyCast] store load failed', err); });
    }

    function loadBalance() {
      if (!ready()) return;
      authFetch('/twitch/balance')
        .then(function (r) { return r.ok ? r.json() : null; })
        .then(function (data) {
          if (!data) return;
          balance = data.balance;
          onBalance();
          render();
        })
        .catch(function () { /* keep last known balance */ });
    }

    if (opts.filterEl) {
      var t = null;
      opts.filterEl.addEventListener('input', function () {
        clearTimeout(t);
        t = setTimeout(render, 200);
      });
    }
    if (opts.affordableEl) {
      opts.affordableEl.addEventListener('change', function () { render(); notifyFilterState(); });
    }

    function notifyFilterState() {
      if (!opts.onFilterStateChange) return;
      var active = !!activeCategory || !!(opts.affordableEl && opts.affordableEl.checked);
      opts.onFilterStateChange(active);
    }

    return {
      load: load,
      loadBalance: loadBalance,
      start: function (balanceIntervalMs) {
        load();
        if (balanceIntervalMs) setInterval(loadBalance, balanceIntervalMs);
      },
      getBalance: function () { return balance; }
    };
  }

  return {
    silverIconEl: silverIconEl,
    setBalanceText: setBalanceText,
    installFilterToggle: installFilterToggle,
    createPolls: createPolls,
    createStore: createStore
  };
})();
