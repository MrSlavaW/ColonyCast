// ColonyCast shared UI components: polls + loyalty store.
// Used by both the overlay view (mode "grid") and the panel view (mode "list").
// Auth/state come from assets/extension.js (window.ColonyCast).
window.ColonyCastUI = (function () {
  var CATEGORY_PRIORITY = ['Colonists', 'Event', 'Item', 'Gear', 'Apparel', 'Orbital', 'Weather', 'Health effect'];

  function ready() { return window.ColonyCast && window.ColonyCast.state.ready; }
  function authFetch(path, options) { return window.ColonyCast.authFetch(path, options); }

  // RimWorld def labels are lowercase ("bionic eye"); storefronts capitalize the first letter.
  function displayName(name) {
    if (!name) return name;
    return name.charAt(0).toUpperCase() + name.slice(1);
  }

  var FAVOURITES_KEY = 'cc-favourites';
  var FAVOURITES_FILTER = '__favourites__';
  function loadFavouriteHashes() {
    try {
      var arr = JSON.parse(localStorage.getItem(FAVOURITES_KEY) || '[]');
      var set = new Set();
      arr.forEach(function (f) { if (f && f.hash) set.add(f.hash); });
      return set;
    } catch (e) { return new Set(); }
  }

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
    var sessionActive = true;
    var wager = 10;
    var wagerRow = null;
    var wagerInput = null;
    var countdownEl = null;
    var endsAtMs = null;
    var reloadDoneFor = null;

    function scoreOf(poll, opt) { return (poll.mode === 'silver' || poll.mode === 'roulette') ? (opt.silver || 0) : opt.votes; }

    function ensureWagerRow() {
      if (wagerRow) return wagerRow;
      wagerRow = document.createElement('div');
      wagerRow.className = 'poll-wager';
      wagerRow.appendChild(silverIconEl());
      wagerRow.appendChild(document.createTextNode(' Your wager '));
      var minus = document.createElement('button');
      minus.type = 'button'; minus.className = 'qty-btn'; minus.textContent = '−';
      minus.addEventListener('click', function () {
        wager = Math.max(1, wager - 1); wagerInput.value = String(wager);
      });
      wagerRow.appendChild(minus);
      wagerInput = document.createElement('input');
      wagerInput.type = 'number';
      wagerInput.min = '1';
      wagerInput.value = String(wager);
      wagerInput.addEventListener('input', function () {
        var v = parseInt(wagerInput.value || '1', 10);
        wager = isNaN(v) || v < 1 ? 1 : v;
      });
      wagerRow.appendChild(wagerInput);
      var plus = document.createElement('button');
      plus.type = 'button'; plus.className = 'qty-btn'; plus.textContent = '+';
      plus.addEventListener('click', function () {
        wager += 1; wagerInput.value = String(wager);
      });
      wagerRow.appendChild(plus);
      wagerRow.appendChild(document.createTextNode(' per click on an option.'));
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
      currentMode = (poll.mode === 'silver' || poll.mode === 'roulette') ? 'silver' : 'votes';
      if (opts.emptyEl) opts.emptyEl.hidden = true;
      if (opts.containerEl) opts.containerEl.hidden = false;
      if (currentMode === 'silver' && sessionActive) {
        ensureWagerRow();
        wagerRow.style.display = '';
      } else if (wagerRow) {
        wagerRow.style.display = 'none';
      }
      opts.questionEl.textContent = poll.question;
      var modeBadge = document.createElement('span');
      modeBadge.className = 'poll-mode-badge';
      modeBadge.textContent = poll.mode === 'roulette' ? 'Roulette' : poll.mode === 'silver' ? 'Silver wager' : 'Votes';
      opts.questionEl.appendChild(document.createTextNode(' '));
      opts.questionEl.appendChild(modeBadge);
      opts.optionsEl.innerHTML = '';
      var total = poll.options.reduce(function (s, o) { return s + scoreOf(poll, o); }, 0);
      var maxScore = poll.options.reduce(function (m, o) { return Math.max(m, scoreOf(poll, o)); }, 0);
      poll.options.forEach(function (opt, i) {
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'poll-option';
        var score = scoreOf(poll, opt);
        var pct = total > 0 ? Math.round(100 * score / total) : 0;
        var isLeading = total > 0 && score === maxScore && score > 0;
        if (isLeading) btn.classList.add('leading');
        if (opt.myVote || opt.mySilver > 0) btn.classList.add('mine');

        var top = document.createElement('span');
        top.className = 'poll-opt-top';
        var label = document.createElement('span');
        label.className = 'poll-opt-label';
        label.textContent = displayName(opt.label);
        top.appendChild(label);
        var scoreEl = document.createElement('span');
        scoreEl.className = 'poll-opt-score';
        if (currentMode === 'silver') scoreEl.appendChild(silverIconEl());
        scoreEl.appendChild(document.createTextNode(score + ' · ' + pct + '%'));
        top.appendChild(scoreEl);
        btn.appendChild(top);

        var bar = document.createElement('span');
        bar.className = 'poll-bar';
        var fill = document.createElement('span');
        fill.className = 'poll-bar-fill';
        fill.style.width = pct + '%';
        bar.appendChild(fill);
        btn.appendChild(bar);

        var sub = document.createElement('span');
        sub.className = 'poll-opt-sub';
        var subText = opt.votes + (opt.votes === 1 ? ' voter' : ' voters');
        if (currentMode === 'silver' && opt.mySilver > 0) subText += ' · You poured ' + opt.mySilver;
        if (currentMode !== 'silver' && opt.myVote) subText += ' · Your vote';
        if (isLeading) subText += ' · Leading';
        sub.textContent = subText;
        btn.appendChild(sub);

        btn.disabled = !sessionActive;
        btn.addEventListener('click', function () { vote(i); });
        opts.optionsEl.appendChild(btn);
      });
      if (opts.metaEl) {
        opts.metaEl.textContent = currentMode === 'silver'
          ? total + ' silver poured.'
          : total + ' vote(s). Click an option to vote.';
        if (!sessionActive) opts.metaEl.textContent += ' Colony is offline.';
      }
      if (opts.metaEl) {
        endsAtMs = poll.endsAt ? Date.parse(poll.endsAt) : null;
        countdownEl = document.createElement('span');
        countdownEl.className = 'poll-countdown';
        opts.metaEl.appendChild(document.createTextNode(' '));
        opts.metaEl.appendChild(countdownEl);
        updateCountdown();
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
      if (res.refunded > 0) outcome += ' · ' + res.refunded + ' silver refunded';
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
            body: JSON.stringify({ optionIndex: index, amount: wager, displayName: window.ColonyCast.state.displayName })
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
          if (data.sessionActive !== undefined) sessionActive = !!data.sessionActive;
          render(data.poll);
          renderLastResult(data.lastResult);
        })
        .catch(function (err) { console.log('[ColonyCast] poll load failed', err); });
    }

    // Live countdown: ticks locally from the server-provided endsAt,
    // and reloads the poll once when it reaches zero (server auto-closes).
    function updateCountdown() {
      if (!countdownEl) return;
      if (!endsAtMs) { countdownEl.textContent = ''; return; }
      var left = Math.max(0, Math.ceil((endsAtMs - Date.now()) / 1000));
      countdownEl.textContent = 'Ends in ' + left + 's.';
      countdownEl.classList.toggle('urgent', left <= 10);
      if (left <= 0 && reloadDoneFor !== endsAtMs) {
        reloadDoneFor = endsAtMs;
        load();
      }
    }
    setInterval(updateCountdown, 250);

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
    var sessionActive = true;
    var allItems = [];
    var activeCategory = null; // null = All
    var cooldownUntil = {};    // actionHash -> ts ms
    var qtyByHash = {};        // actionHash -> chosen quantity (survives re-renders)
    var itemRefreshers = [];   // lightweight button refreshers for current DOM
    var QTY_MAX = 999;

    function getQty(hash) {
      var q = qtyByHash[hash];
      return (typeof q === 'number' && q >= 1) ? q : 1;
    }
    function setQty(hash, v) {
      v = Math.floor(Number(v));
      if (!isFinite(v)) v = 1;
      v = Math.min(QTY_MAX, Math.max(1, v));
      qtyByHash[hash] = v;
      return v;
    }

    // Shared quantity stepper with manual input (grid cards + panel rows).
    function createQtyControl(item, onChange, inline) {
      var wrap = document.createElement('div');
      wrap.className = 'qty-row' + (inline ? ' qty-row-inline' : '');
      var minus = document.createElement('button');
      minus.type = 'button'; minus.className = 'qty-btn'; minus.textContent = '−';
      var input = document.createElement('input');
      input.type = 'text'; input.inputMode = 'numeric'; input.autocomplete = 'off';
      input.className = 'qty-val qty-input';
      input.dataset.hash = item.actionHash;
      input.value = String(getQty(item.actionHash));
      input.setAttribute('aria-label', 'Quantity');
      var plus = document.createElement('button');
      plus.type = 'button'; plus.className = 'qty-btn'; plus.textContent = '+';
      wrap.appendChild(minus);
      wrap.appendChild(input);
      wrap.appendChild(plus);

      function apply(v) {
        var clamped = setQty(item.actionHash, v);
        input.value = String(clamped);
        onChange(clamped);
        return clamped;
      }
      minus.addEventListener('click', function () { apply(getQty(item.actionHash) - 1); });
      plus.addEventListener('click', function () { apply(getQty(item.actionHash) + 1); });
      input.addEventListener('input', function () {
        var digits = input.value.replace(/\D/g, '');
        if (!digits) return; // mid-typing empty: keep last committed qty
        var p = parseInt(digits, 10);
        if (p > QTY_MAX) { p = QTY_MAX; input.value = String(p); }
        setQty(item.actionHash, p);
        onChange(getQty(item.actionHash));
      });
      function commit() {
        var p = parseInt(input.value.replace(/\D/g, ''), 10);
        apply(isNaN(p) ? getQty(item.actionHash) : p);
      }
      input.addEventListener('change', commit);
      input.addEventListener('blur', commit);
      input.addEventListener('keydown', function (e) {
        if (e.key === 'Enter') { commit(); input.blur(); }
      });
      return wrap;
    }

    function onBalance() { if (opts.onBalance) opts.onBalance(balance); }

    // Per-stream purchase limit (0 = unlimited, server-enforced). Shown in the
    // host page via opts.limitEl only while the limit mode is enabled.
    var purchaseLimit = 0;
    var purchaseLimitMode = 'items'; // 'items' | 'drop'
    var purchasesRemaining = null;
    var LIMIT_ICON_ITEMS = '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="vertical-align:-2px;margin-right:4px"><path d="M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z"/><polyline points="3.27 6.96 12 12.01 20.73 6.96"/><line x1="12" y1="22.08" x2="12" y2="12"/></svg>';
    var LIMIT_ICON_DROP = '<svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" style="vertical-align:-2px;margin-right:4px"><path d="M12 3v12"/><polyline points="7 10 12 15 17 10"/><path d="M5 21h14"/></svg>';
    function updateLimitInfo(data) {
      if (!data) return;
      if (data.purchaseLimit !== undefined) purchaseLimit = data.purchaseLimit || 0;
      if (data.purchaseLimitMode !== undefined && data.purchaseLimitMode) purchaseLimitMode = data.purchaseLimitMode === 'drop' ? 'drop' : (data.purchaseLimitMode === 'off' ? 'off' : 'items');
      if (data.purchasesRemaining !== undefined) purchasesRemaining = data.purchasesRemaining;
      if (opts.limitEl) {
        if (purchaseLimitMode !== 'off' && purchasesRemaining != null) {
          var isDrop = purchaseLimitMode === 'drop';
          var icon = isDrop ? LIMIT_ICON_DROP : LIMIT_ICON_ITEMS;
          var label = isDrop ? 'drops' : 'items';
          opts.limitEl.innerHTML = icon + '<span>' + purchasesRemaining + '</span>';
          opts.limitEl.title = purchasesRemaining + ' ' + label + ' left' + (purchaseLimit > 0 ? ' (+' + purchaseLimit + ' / 10 min)' : '');
          opts.limitEl.hidden = false;
        } else {
          opts.limitEl.innerHTML = '';
          opts.limitEl.hidden = true;
        }
      }
    }
    function overLimit(qty) {
      if (purchasesRemaining == null || purchaseLimitMode === 'off') return false;
      var needed = purchaseLimitMode === 'drop' ? 1 : qty;
      return needed > purchasesRemaining;
    }

    var favHashes = loadFavouriteHashes();
    function isFav(hash) { return favHashes.has(hash); }
    function toggleFav(item) {
      var arr = [];
      try { arr = JSON.parse(localStorage.getItem(FAVOURITES_KEY) || '[]'); } catch (e) {}
      if (isFav(item.actionHash)) {
        arr = arr.filter(function (f) { return f.hash !== item.actionHash; });
      } else {
        arr.push({ hash: item.actionHash, name: item.name, category: item.category });
      }
      try { localStorage.setItem(FAVOURITES_KEY, JSON.stringify(arr)); } catch (e) {}
      favHashes = loadFavouriteHashes();
    }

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
      var favChip = document.createElement('button');
      favChip.type = 'button';
      favChip.className = 'chip' + (activeCategory === FAVOURITES_FILTER ? ' active' : '');
      var favCount = loadFavouriteHashes().size;
      favChip.textContent = '★ Favourites' + (favCount ? ' (' + favCount + ')' : '');
      favChip.addEventListener('click', function () { activeCategory = FAVOURITES_FILTER; buildChips(); render(); notifyFilterState(); });
      opts.chipsEl.appendChild(favChip);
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
      var favSet = activeCategory === FAVOURITES_FILTER ? loadFavouriteHashes() : null;
      return allItems.filter(function (i) {
        if (favSet && !favSet.has(i.actionHash)) return false;
        if (activeCategory && activeCategory !== FAVOURITES_FILTER && (i.category || 'Other') !== activeCategory) return false;
        if (affordableOnly && balance < i.costSilverStore) return false;
        if (!q) return true;
        return (i.name || '').toLowerCase().indexOf(q) >= 0 || (i.category || '').toLowerCase().indexOf(q) >= 0;
      });
    }

    function refreshAllButtons() {
      for (var i = 0; i < itemRefreshers.length; i++) itemRefreshers[i]();
    }

    function buy(item, amount, refreshBtn) {
      authFetch('/twitch/store/buy', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ actionHash: item.actionHash, amount: amount, displayName: window.ColonyCast.state.displayName })
      }).then(function (r) {
        return r.json().then(function (data) { return { ok: r.ok, status: r.status, data: data }; });
      }).then(function (res) {
        if (res.ok) {
          balance = res.data.balance;
          updateLimitInfo(res.data);
          onBalance();
          var cdMs = (res.data && (res.data.cooldownMs || res.data.retryAfterMs)) || 3000;
          cooldownUntil[item.actionHash] = Date.now() + cdMs;
          refreshAllButtons();
          setTimeout(function () { if (refreshBtn) refreshBtn(); }, cdMs + 50);
        } else if (res.status === 429) {
          var retryMs = (res.data && res.data.retryAfterMs) || 1000;
          cooldownUntil[item.actionHash] = Date.now() + retryMs;
          if (refreshBtn) refreshBtn();
          setTimeout(function () { if (refreshBtn) refreshBtn(); }, retryMs + 50);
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

      var star = document.createElement('button');
      star.type = 'button';
      star.className = 'fav-star-btn item-fav-star';
      star.textContent = isFav(item.actionHash) ? '★' : '☆';
      star.title = 'Toggle favourite';
      star.addEventListener('click', function () {
        toggleFav(item);
        star.textContent = isFav(item.actionHash) ? '★' : '☆';
        buildChips();
        if (activeCategory === FAVOURITES_FILTER) render();
      });
      card.appendChild(star);

      var name = document.createElement('div');
      name.className = 'item-name';
      name.textContent = displayName(item.name);
      card.appendChild(name);

      var costRow = document.createElement('div');
      costRow.className = 'item-cost';
      costRow.appendChild(silverIconEl());
      costRow.appendChild(document.createTextNode(' ' + item.costSilverStore));
      card.appendChild(costRow);

      var btn = document.createElement('button');
      btn.type = 'button';
      btn.className = 'buy-btn';
      function refreshBtn() {
        var total = item.costSilverStore * getQty(item.actionHash);
        var cooling = Date.now() < (cooldownUntil[item.actionHash] || 0);
        btn.innerHTML = '';
        if (cooling) {
          btn.textContent = 'Cooldown…';
        } else {
          btn.appendChild(silverIconEl());
          btn.appendChild(document.createTextNode(String(total)));
        }
        btn.disabled = cooling || !sessionActive || balance < total || overLimit(getQty(item.actionHash));
      }
      card.appendChild(createQtyControl(item, function () { refreshBtn(); }, false));
      btn.addEventListener('click', function () { buy(item, getQty(item.actionHash), refreshBtn); });
      card.appendChild(btn);
      itemRefreshers.push(refreshBtn);
      refreshBtn();
      return card;
    }

    // List row (panel)
    function itemRow(item) {
      var row = document.createElement('div');
      row.style.margin = '6px 0';
      var label = document.createElement('span');
      label.appendChild(document.createTextNode((item.category ? item.category + ': ' : '') + displayName(item.name) + ' — '));
      label.appendChild(silverIconEl());
      label.appendChild(document.createTextNode(' ' + item.costSilverStore + ' '));
      row.appendChild(label);
      var star = document.createElement('button');
      star.type = 'button';
      star.className = 'fav-star-btn';
      star.textContent = isFav(item.actionHash) ? '★' : '☆';
      star.title = 'Toggle favourite';
      star.addEventListener('click', function () {
        toggleFav(item);
        star.textContent = isFav(item.actionHash) ? '★' : '☆';
        buildChips();
        if (activeCategory === FAVOURITES_FILTER) render();
      });
      row.appendChild(star);
      row.appendChild(document.createTextNode(' '));
      var btn = document.createElement('button');
      btn.type = 'button';
      btn.textContent = 'Buy';
      function refreshBtn() {
        var cooling = Date.now() < (cooldownUntil[item.actionHash] || 0);
        btn.disabled = cooling || !sessionActive || balance < item.costSilverStore * getQty(item.actionHash) || overLimit(getQty(item.actionHash));
      }
      row.appendChild(createQtyControl(item, function () { refreshBtn(); }, true));
      btn.addEventListener('click', function () { buy(item, getQty(item.actionHash), refreshBtn); });
      row.appendChild(btn);
      itemRefreshers.push(refreshBtn);
      refreshBtn();
      return row;
    }

    function render() {
      // Preserve focus if the user is typing a quantity while a refresh hits.
      var activeQtyHash = null;
      var ae = document.activeElement;
      if (ae && ae.classList && ae.classList.contains('qty-input') && opts.groupsEl.contains(ae)) {
        activeQtyHash = ae.dataset.hash;
      }
      favHashes = loadFavouriteHashes();
      var items = visibleItems();
      itemRefreshers = [];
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
      if (activeQtyHash) {
        var inputs = opts.groupsEl.querySelectorAll('.qty-input');
        for (var i = 0; i < inputs.length; i++) {
          if (inputs[i].dataset.hash === activeQtyHash) {
            inputs[i].focus();
            try { inputs[i].setSelectionRange(inputs[i].value.length, inputs[i].value.length); } catch (e) {}
            break;
          }
        }
      }
    }

    function load() {
      if (!ready()) return Promise.resolve();
      return authFetch('/twitch/store?limit=2000')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) {
          if (data.sessionActive !== undefined) sessionActive = !!data.sessionActive;
          balance = data.balance;
          updateLimitInfo(data);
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
          if (data.sessionActive !== undefined) sessionActive = !!data.sessionActive;
          balance = data.balance;
          updateLimitInfo(data);
          onBalance();
          if (opts.affordableEl && opts.affordableEl.checked) {
            render();
          } else {
            refreshAllButtons();
          }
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

  // ---- Poll creator form (shared by Live page and overlay Administration) ----
  // Dynamic option rows with catalogue search, favourites (localStorage),
  // duration presets + custom seconds, votes/silver mode, tie behavior.
  function createPollForm(opts) {
    var MAX_OPTIONS = 6;
    var commands = [];
    var rows = [];
    var favourites = [];
    try { favourites = JSON.parse(localStorage.getItem('cc-favourites') || '[]'); } catch (e) { favourites = []; }

    function log(text) { if (opts.statusEl) opts.statusEl.textContent = text; }
    function saveFavourites() { try { localStorage.setItem('cc-favourites', JSON.stringify(favourites)); } catch (e) {} }
    function isFav(hash) { return favourites.some(function (f) { return f.hash === hash; }); }
    function toggleFav(cmd) {
      if (isFav(cmd.actionHash)) {
        favourites = favourites.filter(function (f) { return f.hash !== cmd.actionHash; });
      } else {
        favourites.push({ hash: cmd.actionHash, name: cmd.name, category: cmd.category });
      }
      saveFavourites();
      renderFavChips();
    }

    function renderFavChips() {
      if (!opts.favChipsEl) return; // chips row removed from forms; favourites live in the picker filter
      opts.favChipsEl.innerHTML = '';
      if (!favourites.length) return;
      var label = document.createElement('span');
      label.className = 'muted';
      label.textContent = 'Favourites:';
      opts.favChipsEl.appendChild(label);
      favourites.forEach(function (f) {
        var chip = document.createElement('button');
        chip.type = 'button';
        chip.className = 'chip';
        chip.textContent = displayName(f.name);
        chip.addEventListener('click', function () { applyCommand(f); });
        opts.favChipsEl.appendChild(chip);
      });
    }

    function applyCommand(fav) {
      var row = rows.find(function (r) { return !r.hash; });
      if (!row) {
        if (rows.length >= MAX_OPTIONS) { log('Maximum options reached.'); return; }
        rows.push({ hash: null, label: '' });
        row = rows[rows.length - 1];
      }
      row.hash = fav.hash || fav.actionHash;
      row.label = displayName(fav.name);
      renderRows();
    }

    function matchesFor(query) {
      var q = query.trim().toLowerCase();
      if (!q) return [];
      return commands.filter(function (c) {
        return (c.name || '').toLowerCase().indexOf(q) >= 0 || (c.category || '').toLowerCase().indexOf(q) >= 0;
      }).slice(0, 8);
    }

    function renderResults(container, query, row) {
      container.innerHTML = '';
      matchesFor(query).forEach(function (cmd) {
        var wrap = document.createElement('div');
        wrap.className = 'opt-result';
        var main = document.createElement('button');
        main.type = 'button';
        main.className = 'opt-main';
        var label = document.createElement('span');
        label.textContent = (cmd.category ? cmd.category + ': ' : '') + displayName(cmd.name);
        main.appendChild(label);
        main.addEventListener('click', function () {
          row.hash = cmd.actionHash;
          row.label = displayName(cmd.name);
          renderRows();
        });
        wrap.appendChild(main);
        var star = document.createElement('button');
        star.type = 'button';
        star.className = 'fav-star-btn';
        star.textContent = isFav(cmd.actionHash) ? '★' : '☆';
        star.title = 'Toggle favourite';
        star.addEventListener('click', function () {
          toggleFav(cmd);
          star.textContent = isFav(cmd.actionHash) ? '★' : '☆';
        });
        wrap.appendChild(star);
        container.appendChild(wrap);
      });
    }

    function renderRows() {
      opts.rowsEl.innerHTML = '';
      rows.forEach(function (row, idx) {
        var wrap = document.createElement('div');
        wrap.className = 'opt-row';
        var head = document.createElement('div');
        head.className = 'opt-head';
        var input = document.createElement('input');
        input.type = 'search';
        input.placeholder = 'Option ' + (idx + 1) + ' — search commands…';
        input.value = row.label || '';
        var resultsEl = document.createElement('div');
        resultsEl.className = 'opt-results';
        input.addEventListener('input', function () {
          row.label = input.value;
          renderResults(resultsEl, input.value, row);
          if (activeRowIdx === idx && pickerEl && !pickerEl.hidden) {
            pickerSearchEl.value = input.value;
            renderPickerList();
          }
        });
        input.addEventListener('focus', function () { openPicker(idx); });
        head.appendChild(input);
        var remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'remove-btn';
        remove.textContent = 'Remove';
        remove.disabled = rows.length <= 2;
        remove.addEventListener('click', function () {
          rows.splice(idx, 1);
          renderRows();
        });
        head.appendChild(remove);
        wrap.appendChild(head);
        wrap.appendChild(resultsEl);
        opts.rowsEl.appendChild(wrap);
      });
    }

    // ---- Side picker panel ----
    var pickerEl = null;
    var pickerListEl = null;
    var pickerSearchEl = null;
    var pickerTitleEl = null;
    var pickerChipsEl = null;
    var activeRowIdx = null;
    var pickerCategory = null;

    function ensurePicker() {
      if (pickerEl) return pickerEl;
      pickerEl = document.createElement('div');
      pickerEl.className = 'opt-picker ' + (opts.pickerPosition === 'overlay' ? 'overlay-pos' : 'page-pos');
      pickerEl.style.right = (opts.pickerRightOffset != null ? opts.pickerRightOffset : 24) + 'px';
      pickerEl.hidden = true;

      var head = document.createElement('div');
      head.className = 'cc-picker-head';
      pickerTitleEl = document.createElement('span');
      head.appendChild(pickerTitleEl);
      var closeBtn = document.createElement('button');
      closeBtn.type = 'button';
      closeBtn.className = 'cc-picker-close';
      closeBtn.innerHTML = '<svg viewBox="0 0 14 14" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M2 2l10 10M12 2L2 12"/></svg>';
      closeBtn.setAttribute('aria-label', 'Close picker');
      closeBtn.addEventListener('click', closePicker);
      head.appendChild(closeBtn);
      pickerEl.appendChild(head);

      pickerSearchEl = document.createElement('input');
      pickerSearchEl.type = 'search';
      pickerSearchEl.className = 'cc-picker-search';
      pickerSearchEl.placeholder = 'Search commands…';
      pickerSearchEl.addEventListener('input', renderPickerList);
      pickerEl.appendChild(pickerSearchEl);

      pickerChipsEl = document.createElement('div');
      pickerChipsEl.className = 'cc-chips cc-picker-chips';
      pickerEl.appendChild(pickerChipsEl);

      pickerListEl = document.createElement('div');
      pickerListEl.className = 'cc-picker-list';
      pickerEl.appendChild(pickerListEl);

      document.body.appendChild(pickerEl);
      document.addEventListener('keydown', function (e) {
        if (e.key === 'Escape') closePicker();
      });
      return pickerEl;
    }

    function buildPickerChips() {
      pickerChipsEl.innerHTML = '';
      var cats = [];
      commands.forEach(function (c) {
        var cat = c.category || 'Other';
        if (cats.indexOf(cat) < 0) cats.push(cat);
      });
      var mk = function (label, value) {
        var chip = document.createElement('button');
        chip.type = 'button';
        chip.className = 'chip' + (pickerCategory === value ? ' active' : '');
        chip.textContent = label;
        chip.addEventListener('click', function () {
          pickerCategory = value;
          buildPickerChips();
          renderPickerList();
        });
        pickerChipsEl.appendChild(chip);
      };
      mk('All', null);
      mk('★ Favourites', FAVOURITES_FILTER);
      sortCategories(cats).forEach(function (cat) { mk(cat, cat); });
    }

    function renderPickerList() {
      if (!pickerListEl) return;
      var q = (pickerSearchEl.value || '').trim().toLowerCase();
      var favSet = pickerCategory === FAVOURITES_FILTER ? loadFavouriteHashes() : null;
      var items = commands.filter(function (c) {
        if (favSet && !favSet.has(c.actionHash)) return false;
        if (pickerCategory && pickerCategory !== FAVOURITES_FILTER && (c.category || 'Other') !== pickerCategory) return false;
        if (!q) return true;
        return (c.name || '').toLowerCase().indexOf(q) >= 0 || (c.category || '').toLowerCase().indexOf(q) >= 0;
      });
      pickerListEl.innerHTML = '';
      if (!items.length) {
        pickerListEl.innerHTML = '<div class="muted">Nothing found. Is the mod connected?</div>';
        return;
      }
      // Group by category (priority order) so "All" shows every category section,
      // not just the first 80 alphabetically-sorted rows.
      var byCat = {};
      items.forEach(function (c) {
        var cat = c.category || 'Other';
        (byCat[cat] = byCat[cat] || []).push(c);
      });
      sortCategories(Object.keys(byCat)).forEach(function (cat) {
        var head = document.createElement('div');
        head.className = 'picker-cat-head';
        head.textContent = cat;
        pickerListEl.appendChild(head);
        byCat[cat].forEach(function (cmd) {
          var wrap = document.createElement('div');
          wrap.className = 'picker-item';
          var main = document.createElement('button');
          main.type = 'button';
          main.className = 'picker-main';
          main.addEventListener('click', function () { pickCommand(cmd); });
          var name = document.createElement('span');
          name.className = 'picker-name';
          name.textContent = displayName(cmd.name);
          main.appendChild(name);
          if (cmd.costSilverStore > 0) {
            var cost = document.createElement('span');
            cost.className = 'picker-cost';
            cost.appendChild(silverIconEl());
            cost.appendChild(document.createTextNode(String(cmd.costSilverStore)));
            main.appendChild(cost);
          }
          var cat = document.createElement('span');
          cat.className = 'picker-cat';
          cat.textContent = cmd.category || '';
          main.appendChild(cat);
          wrap.appendChild(main);
          var star = document.createElement('button');
          star.type = 'button';
          star.className = 'fav-star-btn';
          star.textContent = isFav(cmd.actionHash) ? '★' : '☆';
          star.title = 'Toggle favourite';
          star.addEventListener('click', function () {
            toggleFav(cmd);
            star.textContent = isFav(cmd.actionHash) ? '★' : '☆';
            // If we are viewing the Favourites filter, an unfavourited row should disappear.
            if (pickerCategory === FAVOURITES_FILTER) renderPickerList();
          });
          wrap.appendChild(star);
          pickerListEl.appendChild(wrap);
        });
      });
    }

    function pickCommand(cmd) {
      if (activeRowIdx == null || !rows[activeRowIdx]) return;
      rows[activeRowIdx].hash = cmd.actionHash;
      rows[activeRowIdx].label = displayName(cmd.name);
      var pickedIdx = activeRowIdx;
      closePicker();
      renderRows();
      // Focus the next empty option for fast keyboard flow.
      var inputs = opts.rowsEl.querySelectorAll('.opt-head input[type="search"]');
      for (var i = 0; i < inputs.length; i++) {
        if (i !== pickedIdx && !rows[i].hash) { inputs[i].focus(); break; }
      }
    }

    function openPicker(idx) {
      ensurePicker();
      activeRowIdx = idx;
      pickerTitleEl.textContent = 'Option ' + (idx + 1) + ' — choose a command';
      pickerSearchEl.value = rows[idx] ? (rows[idx].label || '') : '';
      pickerCategory = null;
      buildPickerChips();
      renderPickerList();
      pickerEl.hidden = false;
      void pickerEl.offsetWidth;
      pickerEl.classList.add('open');
    }

    function closePicker() {
      if (!pickerEl) return;
      pickerEl.classList.remove('open');
      pickerEl.hidden = true;
      activeRowIdx = null;
    }

    function loadCommands() {
      if (!ready()) return Promise.resolve();
      return authFetch('/twitch/commands')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) {
          commands = data.commands;
          if (rows.length === 0) rows = [{ hash: null, label: '' }, { hash: null, label: '' }];
          renderRows();
          renderFavChips();
          log(commands.length + ' commands in catalogue. Pick at least 2 options.');
        })
        .catch(function (err) { log('Failed to load catalogue: ' + err.message + ' (is the mod connected?)'); });
    }

    function selectedOptions() {
      return rows.filter(function (r) { return r.hash; })
        .map(function (r) { return { label: r.label, actionHash: r.hash }; });
    }

    function pollMode() {
      var sel = document.querySelector('input[name="' + opts.modeName + '"]:checked');
      return sel ? sel.value : 'votes';
    }

    // Roulette mode has no tie behavior (weighted draw instead) — disable the tie selector.
    if (opts.tieSelEl) {
      var syncTieDisabled = function () {
        var sel = document.querySelector('input[name="' + opts.modeName + '"]:checked');
        opts.tieSelEl.disabled = !!sel && sel.value === 'roulette';
      };
      document.querySelectorAll('input[name="' + opts.modeName + '"]').forEach(function (r) {
        r.addEventListener('change', syncTieDisabled);
      });
      syncTieDisabled();
    }

    if (opts.addBtnEl) {
      opts.addBtnEl.addEventListener('click', function () {
        if (rows.length >= MAX_OPTIONS) { log('Maximum ' + MAX_OPTIONS + ' options.'); return; }
        rows.push({ hash: null, label: '' });
        renderRows();
      });
    }
    if (opts.durationSelEl && opts.durationCustomEl) {
      opts.durationSelEl.addEventListener('change', function () {
        var custom = this.value === 'custom';
        opts.durationCustomEl.style.display = custom ? '' : 'none';
        if (custom) opts.durationCustomEl.focus();
      });
    }
    if (opts.createBtnEl) {
      opts.createBtnEl.addEventListener('click', function () {
        var options = selectedOptions();
        if (options.length < 2) { log('Pick at least 2 options (click a search result).'); return; }
        var duration;
        if (opts.durationSelEl.value === 'custom') {
          duration = parseInt(opts.durationCustomEl.value || '0', 10);
          if (!duration || duration < 1) { log('Enter a custom duration in seconds (1–3600).'); return; }
        } else {
          duration = parseInt(opts.durationSelEl.value, 10) || 0;
        }
        var minVotes = opts.minVotesEl ? (parseInt(opts.minVotesEl.value || '0', 10) || 0) : 0;
        var tieBehavior = opts.tieSelEl ? opts.tieSelEl.value : 'none';
        authFetch('/twitch/polls', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            question: opts.questionEl.value,
            options: options,
            durationSeconds: duration,
            minVotes: minVotes,
            mode: pollMode(),
            tieBehavior: tieBehavior
          })
        }).then(function (r) { return r.json().then(function (d) { return { ok: r.ok, d: d }; }); })
          .then(function (res) {
            if (!res.ok) { log('Create failed: ' + (res.d.error || res.d.message || '')); return; }
            log('Poll open (' + res.d.poll.mode + '): ' + res.d.poll.question +
              (res.d.poll.timeLeftSeconds != null ? ' Ends in ' + res.d.poll.timeLeftSeconds + 's.' : ''));
            if (opts.onCreated) opts.onCreated(res.d.poll);
          })
          .catch(function (err) { log('Create failed: ' + err.message); });
      });
    }

    return { loadCommands: loadCommands };
  }

  // ---- Colonists widget (shared by panel and overlay) -----------------------
  // Shows the viewer's bound colonist(s), active raffles with enter/leave,
  // the public roster and an archived (memorial) section.
  function createColonists(opts) {
    var countdownTimer = null;
    var archivedOpen = false;
    var sessionActive = true;
    var selectedThingId = null;
    var cardTab = 'main';
    var mainCardHeight = 0;
    var lastData = null;
    var profileCache = {};
    var profileFailed = {};

    function findScroller() {
      var el = opts.containerEl;
      while (el && el !== document.body) {
        if (el.scrollHeight > el.clientHeight && getComputedStyle(el).overflowY !== 'visible') return el;
        el = el.parentElement;
      }
      return null;
    }

    function statusText(s) { return s === 'alive' ? 'Alive' : s === 'dead' ? 'Dead' : 'Archived'; }

    function selectColonist(thingId) {
      if (thingId !== selectedThingId) { cardTab = 'main'; mainCardHeight = 0; }
      selectedThingId = thingId;
      if (thingId && !profileFailed[thingId]) fetchProfile(thingId); // always refresh on select
      if (lastData) render(lastData);
    }

    function fetchProfile(thingId) {
      authFetch('/twitch/colonists/' + encodeURIComponent(thingId) + '/profile')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (p) {
          profileCache[thingId] = p;
          if (selectedThingId === thingId && lastData) render(lastData);
        })
        .catch(function () {
          profileFailed[thingId] = true;
          if (selectedThingId === thingId && lastData) render(lastData);
        });
    }

    function pawnInitials(fullName) {
      var s = fullName || '?';
      var nick = s.match(/'([^']+)'/);
      var base = nick ? nick[1] : s;
      var words = base.trim().split(/\s+/).filter(Boolean);
      if (words.length >= 2) return (words[0][0] + words[words.length - 1][0]).toUpperCase();
      return (words[0] ? words[0].slice(0, 2) : '?').toUpperCase();
    }

    function avatarColor(thingId) {
      var palette = ['#7a5ea8', '#4a7a5e', '#8a6d3b', '#3e6b8a', '#8a4a56', '#5e7a8a', '#6b8a4a', '#8a7a3e'];
      var h = 0;
      var s = String(thingId || '');
      for (var i = 0; i < s.length; i++) h += s.charCodeAt(i);
      return palette[h % palette.length];
    }

    function flameSvg(major) {
      var size = major ? 15 : 11;
      var color = major ? '#ffb340' : '#e08a3c';
      return '<svg class="cc-flame" width="' + size + '" height="' + size + '" viewBox="0 0 24 24" aria-hidden="true"><path fill="' + color + '" d="M12 2c.8 3.2-1.4 4.6-2.6 6.2C8.1 9.9 7.3 11.1 7.3 13a4.7 4.7 0 0 0 9.4 0c0-1.7-.7-2.7-1.5-3.9-.3 1.1-.9 2-1.9 2.6.3-3.4-.2-6.2-1.3-9.7z"/></svg>';
    }

    var TAB_ICONS = {
      bio: '<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><circle cx="12" cy="8" r="3.6" fill="currentColor"/><path d="M4.5 20c1.2-3.6 4-5.4 7.5-5.4s6.3 1.8 7.5 5.4z" fill="currentColor"/></svg>',
      skills: '<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path fill="currentColor" d="M12 2.5l2.9 6.3 6.9.8-5.1 4.7 1.4 6.8L12 17.8l-6.1 3.3 1.4-6.8L2.2 9.6l6.9-.8z"/></svg>',
      health: '<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path fill="currentColor" d="M9 3h6v6h6v6h-6v6H9v-6H3V9h6z"/></svg>'
    };

    function flameSvg(major) {
      var size = major ? 15 : 11;
      var color = major ? '#ffb340' : '#e08a3c';
      return '<svg class="cc-flame" width="' + size + '" height="' + size + '" viewBox="0 0 24 24" aria-hidden="true"><path fill="' + color + '" d="M12 2c.8 3.2-1.4 4.6-2.6 6.2C8.1 9.9 7.3 11.1 7.3 13a4.7 4.7 0 0 0 9.4 0c0-1.7-.7-2.7-1.5-3.9-.3 1.1-.9 2-1.9 2.6.3-3.4-.2-6.2-1.3-9.7z"/></svg>';
    }

    var TAB_ICONS = {
      main: '<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><circle cx="12" cy="8" r="3.6" fill="currentColor"/><path d="M4.5 20c1.2-3.6 4-5.4 7.5-5.4s6.3 1.8 7.5 5.4z" fill="currentColor"/></svg>',
      health: '<svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true"><path fill="currentColor" d="M9 3h6v6h6v6h-6v6H9v-6H3V9h6z"/></svg>'
    };

    function appendDetailCard(data) {
      if (!selectedThingId) return;
      var pool = (data.mine || []).concat(data.publicRoster ? (data.all || []) : []);
      var c = null;
      for (var i = 0; i < pool.length; i++) if (pool[i].thingId === selectedThingId) { c = pool[i]; break; }
      if (!c) { selectedThingId = null; return; }

      var profile = profileCache[selectedThingId];
      if (!profile && !profileFailed[selectedThingId]) fetchProfile(selectedThingId);

      var wrap = document.createElement('div');
      wrap.className = 'cc-pawn-wrap';

      var card = document.createElement('div');
      card.className = 'cc-pawn-card';
      var main = document.createElement('div');
      main.className = 'cc-pawn-main';
      card.appendChild(main);
      wrap.appendChild(card);

      var head = document.createElement('div');
      head.className = 'cc-pawn-head';
      var avatar = document.createElement('div');
      avatar.className = 'cc-pawn-avatar';
      avatar.style.background = avatarColor(c.thingId);
      avatar.textContent = pawnInitials(c.name || c.thingId);
      head.appendChild(avatar);
      var headText = document.createElement('div');
      var nm = document.createElement('div');
      nm.className = 'cc-pawn-name';
      nm.textContent = displayName(c.name || c.thingId);
      headText.appendChild(nm);
      var sub = document.createElement('div');
      sub.className = 'cc-pawn-sub';
      sub.textContent = statusText(c.status) +
        (c.displayName ? ' · bound to ' + c.displayName : (c.userId || c.opaqueId ? ' · bound' : ' · not bound'));
      headText.appendChild(sub);
      head.appendChild(headText);
      main.appendChild(head);

      if (!profile && !profileFailed[selectedThingId]) {
        var loading = document.createElement('div');
        loading.className = 'muted';
        loading.textContent = 'Loading profile…';
        main.appendChild(loading);
      } else if (!profile) {
        var none = document.createElement('div');
        none.className = 'muted';
        none.textContent = 'Profile unavailable (not synced yet).';
        main.appendChild(none);
      } else if (cardTab === 'health') {
        if (profile.health) {
          var painPct = profile.health.painPct || 0;
          var painText = painPct <= 0 ? 'None'
            : painPct < 15 ? 'Little'
            : painPct < 40 ? 'Medium'
            : painPct < 80 ? 'Severe'
            : 'Extreme';
          var bleedText = (profile.health.bleedingPct || 0) + '%/d';
          if (profile.health.bleedTimeToDeath) bleedText += ' (' + profile.health.bleedTimeToDeath + ')';
          main.appendChild(pawnSection('Health', [
            ['Pain', painText],
            ['Bleeding', bleedText]
          ]));
          var capSec = pawnSection('Capacities', []);
          (profile.health.capacities || []).forEach(function (cap) {
            var pct = cap.pct != null ? cap.pct : 0;
            var row = document.createElement('div');
            row.className = 'cc-skill-row';
            var lab = document.createElement('span');
            lab.className = 'cc-skill-label';
            lab.textContent = displayName(cap.label || cap.defName || '');
            row.appendChild(lab);
            var bar = document.createElement('div');
            bar.className = 'cc-skill-bar';
            var fill = document.createElement('i');
            fill.style.width = Math.min(100, Math.max(0, pct)) + '%';
            fill.style.background = pct >= 90 ? '#7fae7a' : pct >= 50 ? '#c9a13b' : '#c9554a';
            bar.appendChild(fill);
            row.appendChild(bar);
            var lvl = document.createElement('span');
            lvl.className = 'cc-skill-level cc-cond-pct';
            lvl.textContent = pct + '%';
            row.appendChild(lvl);
            capSec.appendChild(row);
          });
          main.appendChild(capSec);

          var condSec = pawnSection('Conditions', []);
          condSec.classList.add('cc-health-section');
          var condList = document.createElement('div');
          condList.className = 'cc-health-conds';
          var conds = profile.health.conditions || [];
          if (!conds.length) {
            var none2 = document.createElement('div');
            none2.className = 'muted';
            none2.textContent = 'None';
            condList.appendChild(none2);
          } else {
            var tbl = document.createElement('table');
            tbl.className = 'cc-cond-table';
            var thead = document.createElement('thead');
            thead.innerHTML = '<tr><th>Part</th><th>Condition</th><th class="cc-cond-val-col">Status</th></tr>';
            tbl.appendChild(thead);
            var tbody = document.createElement('tbody');
            conds.forEach(function (x) {
              var tr = document.createElement('tr');
              var tdPart = document.createElement('td');
              tdPart.className = 'cc-cond-part';
              var partTxt = x.part ? (x.part.charAt(0).toUpperCase() + x.part.slice(1)) : 'Whole body';
              tdPart.textContent = partTxt;
              tdPart.title = partTxt;
              tr.appendChild(tdPart);

              var condText = x.label || '';
              var st = x.status || '';
              var parenMatch = condText.match(/^(.+?)\s*\(([^)]+)\)\s*$/);
              if (parenMatch) {
                condText = parenMatch[1].trim();
                if (!st) st = parenMatch[2].trim();
              }

              var tdLabel = document.createElement('td');
              tdLabel.className = 'cc-cond-label';
              tdLabel.textContent = condText;
              tdLabel.title = x.tooltip || x.label || '';
              tr.appendChild(tdLabel);

              var tdVal = document.createElement('td');
              tdVal.className = 'cc-cond-val';
              if (st) {
                var stSpan = document.createElement('span');
                var stLow = st.toLowerCase();
                stSpan.textContent = st.charAt(0).toUpperCase() + st.slice(1);
                if (stLow === 'bleeding' || stLow === 'severe' || stLow === 'extreme') {
                  stSpan.className = 'cc-cond-status-bleed';
                } else if (stLow === 'tended') {
                  stSpan.className = 'cc-cond-status-tended';
                } else if (stLow === 'trivial' || stLow === 'minor' || stLow === 'moderate') {
                  stSpan.className = 'cc-cond-status-warn';
                }
                tdVal.appendChild(stSpan);
              }
              tr.appendChild(tdVal);
              tbody.appendChild(tr);
            });
            tbl.appendChild(tbody);
            condList.appendChild(tbl);
          }
          condSec.appendChild(condList);
          main.appendChild(condSec);
        } else {
          var noHealth = document.createElement('div');
          noHealth.className = 'muted';
          noHealth.textContent = 'No health data.';
          main.appendChild(noHealth);
        }
      } else {
        main.appendChild(pawnSection('Bio', [
          ['Gender', profile.gender || '—'],
          ['Age', (profile.ageYears != null ? profile.ageYears + ' years' : '—')],
          ['Childhood', profile.backstoryChild || '—'],
          ['Adulthood', profile.backstoryAdulthood || '—']
        ]));
        if (profile.traits && profile.traits.length) {
          var traitsSec = pawnSection('Traits', []);
          var chips = document.createElement('div');
          chips.className = 'cc-pawn-chips';
          profile.traits.forEach(function (t) {
            var chip = document.createElement('span');
            chip.className = 'cc-pawn-chip';
            var label = typeof t === 'string' ? t : (t.label || '');
            var desc = typeof t === 'string' ? null : t.description;
            chip.textContent = label;
            chip.title = desc && desc !== label ? (label + ' — ' + desc) : label;
            chips.appendChild(chip);
          });
          traitsSec.appendChild(chips);
          main.appendChild(traitsSec);
        }
        var incapSec = pawnSection('Incapable of', []);
        if (profile.incapableOf && profile.incapableOf.length) {
          var incapChips = document.createElement('div');
          incapChips.className = 'cc-pawn-chips';
          profile.incapableOf.forEach(function (w) {
            var chip = document.createElement('span');
            chip.className = 'cc-pawn-chip cc-incap-chip';
            chip.textContent = w;
            incapChips.appendChild(chip);
          });
          incapSec.appendChild(incapChips);
        } else {
          var nothing = document.createElement('div');
          nothing.className = 'muted';
          nothing.textContent = 'Nothing';
          incapSec.appendChild(nothing);
        }
        main.appendChild(incapSec);
        if (profile.skills && profile.skills.length) {
          var skillsSec = pawnSection('Skills', []);
          profile.skills.forEach(function (s) {
            var row = document.createElement('div');
            row.className = 'cc-skill-row';
            var lab = document.createElement('span');
            lab.className = 'cc-skill-label';
            lab.textContent = displayName(s.label || s.defName || '');
            row.appendChild(lab);
            var flameSlot = document.createElement('span');
            flameSlot.className = 'cc-skill-flame';
            if (s.passion === 'major' || s.passion === 'minor') {
              flameSlot.innerHTML = flameSvg(s.passion === 'major');
              flameSlot.title = s.passion === 'major' ? 'Burning passion' : 'Passion';
            }
            row.appendChild(flameSlot);
            var bar = document.createElement('div');
            bar.className = 'cc-skill-bar';
            var fill = document.createElement('i');
            fill.style.width = Math.min(100, Math.max(0, (s.level || 0) * 5)) + '%';
            if (s.passion === 'major') fill.className = 'major';
            else if (s.passion === 'minor') fill.className = 'minor';
            bar.appendChild(fill);
            row.appendChild(bar);
            var lvl = document.createElement('span');
            lvl.className = 'cc-skill-level';
            lvl.textContent = String(s.level != null ? s.level : '—');
            row.appendChild(lvl);
            skillsSec.appendChild(row);
          });
          main.appendChild(skillsSec);
        }
      }

      // Detached switch strip between card and window: main view / health sub-tab / close.
      var strip = document.createElement('div');
      strip.className = 'cc-pawn-strip';
      [['main', 'Character'], ['health', 'Health']].forEach(function (tab) {
        var b = document.createElement('button');
        b.type = 'button';
        b.className = 'cc-pawn-tab' + (cardTab === tab[0] ? ' active' : '');
        b.innerHTML = TAB_ICONS[tab[0]];
        b.title = tab[1];
        b.addEventListener('click', function () {
          cardTab = tab[0];
          if (lastData) render(lastData);
        });
        strip.appendChild(b);
      });
      wrap.appendChild(strip);

      // Panel layout: card block above the list. Overlay CSS fixes the wrap left of the window.
      opts.containerEl.insertBefore(wrap, opts.containerEl.firstChild);

      // Health sub-tab mirrors the main card height (measured on main view).
      requestAnimationFrame(function () {
        try {
          if (cardTab === 'main' && card.offsetHeight > 0) mainCardHeight = card.offsetHeight;
          else if (cardTab === 'health' && mainCardHeight > 0) {
            card.style.height = mainCardHeight + 'px';
            card.scrollTop = 0; // keep header pinned after the resize reflow
          }
        } catch (e) {}
      });


      // Strip stays a compact block at the card top (CSS align-self:flex-start).
    }

    function pawnSection(title, rows) {
      var sec = document.createElement('div');
      sec.className = 'cc-pawn-section';
      var h = document.createElement('div');
      h.className = 'cc-pawn-sect-title';
      h.textContent = title;
      sec.appendChild(h);
      rows.forEach(function (r) {
        var line = document.createElement('div');
        line.className = 'cc-pawn-line';
        var k = document.createElement('span');
        k.className = 'cc-pawn-key';
        k.textContent = r[0];
        line.appendChild(k);
        var v = document.createElement('span');
        v.className = 'cc-pawn-val';
        v.textContent = String(r[1]);
        line.appendChild(v);
        sec.appendChild(line);
      });
      return sec;
    }

    function render(data) {
      lastData = data;
      if (data && data.sessionActive !== undefined) sessionActive = !!data.sessionActive;
      if (opts.onData) { try { opts.onData(data); } catch (e) {} }
      var prevMain = opts.containerEl.querySelector('.cc-pawn-main');
      var prevConds = opts.containerEl.querySelector('.cc-health-conds');
      var savedMainScroll = prevMain ? prevMain.scrollTop : 0;
      var savedCondsScroll = prevConds ? prevConds.scrollTop : 0;
      var root = opts.containerEl;
      var scroller = findScroller();
      var savedScrollTop = scroller ? scroller.scrollTop : 0;
      root.innerHTML = '';
      requestAnimationFrame(function () { if (scroller) scroller.scrollTop = savedScrollTop; });

      function sectionHead(text) {
        var h = document.createElement('div');
        h.className = 'cc-sect-head';
        h.textContent = text;
        root.appendChild(h);
      }
      function colonistRow(c, mine) {
        var row = document.createElement('div');
        row.className = 'cc-colonist-row cc-colonist-clickable' + (mine ? ' mine' : '') +
          (selectedThingId === c.thingId ? ' selected' : '');
        row.addEventListener('click', function () {
          selectColonist(selectedThingId === c.thingId ? null : c.thingId);
        });
        var name = document.createElement('span');
        name.className = 'cc-colonist-name';
        name.textContent = displayName(c.name || c.thingId);
        row.appendChild(name);
        var meta = document.createElement('span');
        meta.className = 'cc-colonist-meta';
        meta.textContent = statusText(c.status) +
          (c.displayName ? ' · ' + c.displayName : (c.userId || c.opaqueId ? ' · bound' : ' · not bound'));
        row.appendChild(meta);
        return row;
      }

      if (data.mine && data.mine.length) {
        sectionHead('My colonist' + (data.mine.length > 1 ? 's' : ''));
        data.mine.forEach(function (c) { root.appendChild(colonistRow(c, true)); });
      }

      (data.raffles || []).filter(function (r) { return r.status === 'open'; }).forEach(function (r) {
        var card = document.createElement('div');
        card.className = 'cc-raffle-card';
        var title = document.createElement('div');
        title.className = 'cc-raffle-title';
        title.textContent = 'Raffle: ' + displayName(r.pawnName || r.thingId);
        card.appendChild(title);
        var sub = document.createElement('div');
        sub.className = 'muted';
        sub.textContent = r.participants + (r.participants === 1 ? ' participant' : ' participants');
        if (r.endsAt) {
          sub.appendChild(document.createTextNode(' · '));
          var cd = document.createElement('span');
          cd.className = 'poll-countdown cc-raffle-countdown';
          cd.dataset.endsAt = r.endsAt;
          sub.appendChild(cd);
        }
        card.appendChild(sub);
        var btn = document.createElement('button');
        btn.type = 'button';
        btn.className = 'cc-action-btn';
        btn.disabled = !sessionActive;
        btn.textContent = r.joined ? 'Leave raffle' : 'Enter raffle';
        btn.addEventListener('click', function () {
          authFetch('/twitch/raffles/' + r.id + (r.joined ? '/leave' : '/enter'), {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ displayName: window.ColonyCast.state.displayName })
          })
            .then(function () { load(); })
            .catch(function (err) { console.log('[ColonyCast] raffle enter/leave failed', err); });
        });
        card.appendChild(btn);
        root.appendChild(card);
      });

      if (data.publicRoster) {
        var mineIds = new Set((data.mine || []).map(function (c) { return c.thingId; }));
        var aliveDead = (data.all || []).filter(function (c) { return c.status !== 'archived' && !mineIds.has(c.thingId); });
        var archived = (data.all || []).filter(function (c) { return c.status === 'archived' && !mineIds.has(c.thingId); });
        if (aliveDead.length) {
          sectionHead('Colonists');
          aliveDead.forEach(function (c) { root.appendChild(colonistRow(c, false)); });
        }
        if (archived.length) {
          var details = document.createElement('details');
          details.open = archivedOpen;
          details.addEventListener('toggle', function () { archivedOpen = details.open; });
          var summary = document.createElement('summary');
          summary.className = 'cc-sect-head';
          summary.textContent = 'Archived (' + archived.length + ')';
          details.appendChild(summary);
          archived.forEach(function (c) { details.appendChild(colonistRow(c, false)); });
          root.appendChild(details);
        }
      } else if (!data.mine || !data.mine.length) {
        var hidden = document.createElement('div');
        hidden.className = 'muted';
        hidden.textContent = 'Colonists section is hidden by the streamer.';
        root.appendChild(hidden);
      }

      if (!root.children.length) {
        root.innerHTML = '<div class="muted">No colonists yet.</div>';
      }
      appendDetailCard(data);
      var newMain = opts.containerEl.querySelector('.cc-pawn-main');
      var newConds = opts.containerEl.querySelector('.cc-health-conds');
      if (newMain && savedMainScroll) newMain.scrollTop = savedMainScroll;
      if (newConds && savedCondsScroll) newConds.scrollTop = savedCondsScroll;
      tickCountdowns();
    }

    function tickCountdowns() {
      var expired = false;
      opts.containerEl.querySelectorAll('.cc-raffle-countdown').forEach(function (el) {
        var ends = Date.parse(el.dataset.endsAt || '');
        if (isNaN(ends)) return;
        var left = Math.max(0, Math.ceil((ends - Date.now()) / 1000));
        el.textContent = 'Ends in ' + left + 's';
        el.classList.toggle('urgent', left <= 10);
        if (left <= 0) expired = true;
      });
      if (expired) load();
    }

    function load() {
      if (!ready()) return Promise.resolve();
      if (selectedThingId) {
        var curId = selectedThingId;
        authFetch('/twitch/colonists/' + encodeURIComponent(curId) + '/profile')
          .then(function (r) { return r.ok ? r.json() : null; })
          .then(function (p) {
            if (p && selectedThingId === curId) {
              profileCache[curId] = p;
              if (lastData) render(lastData);
            }
          })
          .catch(function () {});
      }
      return authFetch('/twitch/colonists')
        .then(function (r) { return r.ok ? r.json() : Promise.reject(new Error('EBS HTTP ' + r.status)); })
        .then(function (data) { render(data); })
        .catch(function (err) { console.log('[ColonyCast] colonists load failed', err); });
    }

    return {
      load: load,
      start: function (intervalMs) {
        load();
        if (!countdownTimer) countdownTimer = setInterval(tickCountdowns, 500);
        if (intervalMs) setInterval(load, intervalMs);
      }
    };
  }

  return {
    silverIconEl: silverIconEl,
    displayName: displayName,
    setBalanceText: setBalanceText,
    installFilterToggle: installFilterToggle,
    createPolls: createPolls,
    createStore: createStore,
    createPollForm: createPollForm,
    createColonists: createColonists
  };
})();
