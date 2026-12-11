// ColonyCast overlay wiring: toggle button + Votes/Store tabs.
// Poll and store rendering live in assets/cc-ui.js (shared with the panel).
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
  var balanceEl = document.getElementById('storeBalance');

  function setBalanceDisplay(n) {
    ColonyCastUI.setBalanceText(headerBalance, n);
    ColonyCastUI.setBalanceText(balanceEl, n);
  }

  function openWindow() {
    win.hidden = false;
    polls.load();
    store.load();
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
    if (!votes) store.load();
  }
  tabVotes.addEventListener('click', function () { showTab('votes'); });
  tabStore.addEventListener('click', function () { showTab('store'); });

  var polls = ColonyCastUI.createPolls({
    containerEl: document.getElementById('pollBody'),
    emptyEl: document.getElementById('pollEmpty'),
    questionEl: document.getElementById('pollQuestion'),
    optionsEl: document.getElementById('pollOptions'),
    metaEl: document.getElementById('pollMeta'),
    lastResultEl: document.getElementById('lastResult')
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
