// DeskDeck panel. Runs inside the phone app's web view (Android and iOS share these files). Requests go to
// /agent/api/…, which the app forwards to the paired computer with its key; the X-PhoneBox-Panel header below is what
// the app's proxy requires before it forwards a request (kept from the PhoneBox shells DeskDeck builds on). Android POSTs carry no body, so every argument goes in the query string.
(function () {
  'use strict';
  var PANEL_HEADERS = { 'X-PhoneBox-Panel': '1' };
  var web = window.DeskDeckWeb || null;
  var $ = function (id) { return document.getElementById(id); };
  var el = function (tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };

  // ---------------------------------------------------------------- talking to the agent
  var lastOk = 0, failures = 0;
  function api(path, method, timeoutMs) {
    var ctl = typeof AbortController === 'function' ? new AbortController() : null;
    var timer = setTimeout(function () { if (ctl) ctl.abort(); }, timeoutMs || 6000);
    // in a phone's browser (web.js) the panel sends the phone key itself; inside the apps, the app adds it
    if (web && !web.paired()) return Promise.reject(new Error('not paired'));
    return fetch('/agent/api' + path, { method: method || 'GET', headers: web ? web.headers() : PANEL_HEADERS, cache: 'no-store', signal: ctl ? ctl.signal : undefined })
      .then(function (r) {
        if (web && (r.status === 401 || r.status === 403)) web.refused();
        if (!r.ok) throw new Error(r.status === 503 ? 'offline' : 'HTTP ' + r.status);
        lastOk = Date.now(); failures = 0; showConn();
        return r.json();
      })
      .catch(function (e) { failures++; showConn(); throw e; })
      .finally(function () { clearTimeout(timer); });
  }
  function showConn() {
    var c = $('conn'), t = $('connText');
    if (Date.now() - lastOk < 6000) { c.className = 'conn ok'; t.textContent = state && state.name ? state.name : 'Bersambung'; }
    else if (failures > 2) { c.className = 'conn bad'; t.textContent = canPair() ? 'Tak bersambung · tekan untuk pair' : 'Tak bersambung dengan komputer'; }
    else { c.className = 'conn'; t.textContent = 'Menyambung…'; }
    if (canPair()) c.classList.add('tappable');
  }
  // Android: the connection pill opens pairing with a PIN (iOS has it in the app's ⋯ menu)
  function canPair() { return !!(window.Android && window.Android.pairPin); }
  if (canPair()) {
    $('conn').addEventListener('click', function () { try { window.Android.pairPin(window.__phoneboxKey); } catch (_) {} });
  }
  var toastTimer;
  function toast(msg) { var t = $('toast'); t.textContent = msg; t.hidden = false; clearTimeout(toastTimer); toastTimer = setTimeout(function () { t.hidden = true; }, 3500); }
  function haptic() { try { if (window.Android && window.Android.haptic) window.Android.haptic(window.__phoneboxKey); } catch (_) {} }

  // ---------------------------------------------------------------- pages
  var pages = Array.prototype.slice.call(document.querySelectorAll('.page'));
  var pager = $('pager'), current = 0;
  pages.forEach(function (p, i) {
    var b = el('button', null, p.dataset.title); b.type = 'button';
    b.onclick = function () { pager.scrollTo({ left: i * pager.clientWidth, behavior: 'smooth' }); };
    $('dots').appendChild(b);
  });
  function markPage() {
    current = Math.round(pager.scrollLeft / Math.max(1, pager.clientWidth));
    Array.prototype.forEach.call($('dots').children, function (b, i) { if (i === current) b.setAttribute('aria-current', 'page'); else b.removeAttribute('aria-current'); });
    try { localStorage.setItem('deskdeck-page', String(current)); } catch (_) {}
    refreshVisible();
  }
  var scrollTimer;
  pager.addEventListener('scroll', function () { clearTimeout(scrollTimer); scrollTimer = setTimeout(markPage, 120); });
  window.addEventListener('resize', function () { pager.scrollLeft = current * pager.clientWidth; });
  try { var saved = parseInt(localStorage.getItem('deskdeck-page') || '0', 10); if (saved > 0 && saved < pages.length) { current = saved; requestAnimationFrame(function () { pager.scrollLeft = saved * pager.clientWidth; }); } } catch (_) {}

  function clock() { var d = new Date(); $('clock').textContent = d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }); }
  clock(); setInterval(clock, 10000);

  // ---------------------------------------------------------------- PC page
  var state = null, stateAt = 0, streaming = false;
  var fmtBytes = function (b) { return b >= 1073741824 ? (b / 1073741824).toFixed(1) + ' GB' : (b / 1048576).toFixed(0) + ' MB'; };
  var fmtRate = function (b) { return b >= 1048576 ? (b / 1048576).toFixed(1) + ' MB/s' : b >= 1024 ? (b / 1024).toFixed(0) + ' KB/s' : b + ' B/s'; };
  var fmtTime = function (ms) { var s = Math.max(0, Math.floor(ms / 1000)); return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0'); };
  function meter(id, pct, valueHtml, sub) {
    var m = $(id);
    m.querySelector('.m-value').innerHTML = valueHtml;
    m.querySelector('.m-sub').textContent = sub || '';
    var bar = m.querySelector('.m-bar i'); if (bar) bar.style.width = (pct == null ? 0 : Math.min(100, pct)) + '%';
  }
  var artKey = null;
  function applyState(s) {
    state = s; stateAt = Date.now(); lastOk = Date.now(); failures = 0; showConn();
    var p = s.pc || {};
    meter('m-cpu', p.cpuPercent, p.cpuPercent == null ? '—' : Math.round(p.cpuPercent) + '<small>%</small>', p.cpu);
    meter('m-gpu', p.gpuPercent, p.gpuPercent == null ? '—' : Math.round(p.gpuPercent) + '<small>%</small>', p.gpuPercent == null ? 'Tiada bacaan' : (p.gpu || ''));
    var memPct = p.memTotal ? 100 * p.memUsed / p.memTotal : null;
    meter('m-ram', memPct, memPct == null ? '—' : Math.round(memPct) + '<small>%</small>', p.memTotal ? fmtBytes(p.memUsed) + ' / ' + fmtBytes(p.memTotal) : '');
    meter('m-net', null, '↓ ' + fmtRate(p.netDownPerSec || 0).replace(' ', '<small> ') + '</small>', '↑ ' + fmtRate(p.netUpPerSec || 0));
    applyMedia(s.media || {});
  }
  var media = {};
  function applyMedia(m) {
    media = m;
    var has = !!m.title;
    $('source').textContent = has ? (m.app || 'Muzik') : 'Muzik';
    $('title').textContent = has ? m.title : 'Tiada yang dimainkan';
    $('artist').textContent = has ? [m.artist, m.album].filter(Boolean).join(' · ') : 'Mainkan lagu di komputer';
    $('play').textContent = m.playing ? '⏸' : '▶';
    $('play').setAttribute('aria-label', m.playing ? 'Jeda' : 'Main');
    if (m.artKey !== artKey) {
      artKey = m.artKey;
      var art = $('art');
      if (artKey && web) {
        // an image cannot carry the phone key: fetch it with the key and show it from memory
        var want = artKey;
        fetch('/agent/api/art?k=' + encodeURIComponent(want), { headers: web.headers() })
          .then(function (r) { if (!r.ok) throw new Error(); return r.blob(); })
          .then(function (b) { if (artKey !== want) return; var old = art.dataset.blob; if (old) URL.revokeObjectURL(old); art.dataset.blob = URL.createObjectURL(b); art.style.backgroundImage = 'url("' + art.dataset.blob + '")'; art.classList.add('has'); })
          .catch(function () { art.style.backgroundImage = ''; art.classList.remove('has'); });
      }
      else if (artKey) { art.style.backgroundImage = 'url("/agent/api/art?k=' + encodeURIComponent(artKey) + '")'; art.classList.add('has'); }
      else { art.style.backgroundImage = ''; art.classList.remove('has'); }
    }
    tickProgress();
  }
  function tickProgress() {
    var m = media, pos = m.positionMs || 0;
    if (m.playing && stateAt) pos += Date.now() - stateAt;
    pos = Math.min(pos, m.durationMs || pos);
    $('progress').style.width = m.durationMs ? (100 * pos / m.durationMs) + '%' : '0';
    $('pos').textContent = fmtTime(pos); $('dur').textContent = fmtTime(m.durationMs || 0);
  }
  setInterval(tickProgress, 1000);
  function mediaCommand(action) {
    haptic();
    api('/media/' + action, 'POST').then(function (r) { if (r && r.ok === false) toast(r.error || 'Tak dapat'); setTimeout(pollState, 400); })
      .catch(function () { toast('Tak dapat hantar arahan ke komputer'); });
  }
  $('play').onclick = function () { mediaCommand('playpause'); };
  $('prev').onclick = function () { mediaCommand('previous'); };
  $('next').onclick = function () { mediaCommand('next'); };

  // Android pushes a state every second through its stream; elsewhere (iOS) the panel asks for it
  window.onAgentStream = function (event, data) {
    if (event === 'open') { streaming = true; return; }
    if (event === 'close') { streaming = false; return; }
    if (event !== 'state') return;
    try { applyState(JSON.parse(data)); } catch (_) {}
  };
  var polling = false;
  function pollState() {
    if (polling) return; polling = true;
    api('/state').then(applyState, function () {}).finally(function () { polling = false; });
  }
  setInterval(function () { if (!document.hidden && !(streaming && Date.now() - stateAt < 3000)) pollState(); }, 1500);
  pollState();

  // ---------------------------------------------------------------- Windows page
  var short = function (n) { return n.length > 18 ? n.slice(0, 17) + '…' : n; };
  // the button points where the other monitor stands on the desk
  function towards(from, to) {
    var dx = (to.x + to.w / 2) - (from.x + from.w / 2), dy = (to.y + to.h / 2) - (from.y + from.h / 2);
    if (Math.abs(dx) >= Math.abs(dy)) return dx < 0 ? '← ' + short(to.name) : short(to.name) + ' →';
    return (dy < 0 ? '↑ ' : '↓ ') + short(to.name);
  }
  var winData = null, winKey = '', moving = false;
  function loadWindows() { return api('/windows').then(function (d) { winData = d; renderWindows(); }, function () {}); }
  function renderWindows() {
    var key = JSON.stringify([winData, moving]); if (key === winKey) return; winKey = key;
    var box = $('cols');
    var tops = {}; Array.prototype.forEach.call(box.querySelectorAll('.col'), function (c) { var l = c.querySelector('.list'); if (l) tops[c.dataset.id] = l.scrollTop; });
    box.replaceChildren();
    var d = winData;
    if (!d) { box.appendChild(el('div', 'empty', 'Memuatkan…')); return; }
    if (!d.available) { box.appendChild(el('div', 'empty', d.error || 'Tak tersedia')); return; }
    var displays = d.displays || [];
    if (displays.length < 2) { box.appendChild(el('div', 'empty', 'Sambung monitor kedua untuk pindah window antara monitor.')); return; }
    displays.forEach(function (disp) {
      var col = el('div', 'col'); col.dataset.id = disp.id;
      var head = el('div', 'col-head'); head.appendChild(el('b', null, disp.name)); head.appendChild(el('small', null, disp.w + '×' + disp.h)); col.appendChild(head);
      if (d.error) col.appendChild(el('div', 'notice', d.error));
      var list = el('div', 'list');
      var wins = (d.windows || []).filter(function (w) { return w.display === disp.id; });
      if (!wins.length) list.appendChild(el('div', 'empty', 'Tiada window'));
      wins.forEach(function (w) {
        var row = el('div', 'win'), info = el('span', 'win-info');
        info.appendChild(el('span', 'win-app', w.app)); if (w.title) info.appendChild(el('span', 'win-title', w.title));
        var acts = el('span', 'win-acts');
        displays.filter(function (o) { return o.id !== disp.id; }).forEach(function (o) {
          var b = el('button', null, towards(disp, o)); b.type = 'button'; b.disabled = moving;
          b.onclick = function () { moveWindow(w, o); };
          acts.appendChild(b);
        });
        row.appendChild(info); row.appendChild(acts); list.appendChild(row);
      });
      col.appendChild(list); box.appendChild(col);
      if (tops[disp.id]) list.scrollTop = tops[disp.id];
    });
  }
  function moveWindow(w, display) {
    if (moving) return; moving = true; haptic(); renderWindows();
    api('/windows/move?id=' + encodeURIComponent(w.id) + '&display=' + encodeURIComponent(display.id), 'POST', 15000)
      .then(function (r) { if (r && r.ok === false) toast(r.error || 'Tak dapat pindah window'); }, function () { toast('Tak dapat pindah window'); })
      .finally(function () { setTimeout(function () { loadWindows().finally(function () { moving = false; renderWindows(); }); }, 400); });
  }

  // ---------------------------------------------------------------- Tabs page
  var tabData = null, tabKey = '', showing = null;
  var host = function (u) { try { return new URL(u).hostname.replace(/^www\./, ''); } catch (_) { return ''; } };
  function loadTabs() { return api('/browser-tabs', 'GET', 10000).then(function (d) { tabData = d; renderTabs(); }, function () {}); }
  function renderTabs() {
    var key = JSON.stringify([tabData, showing]); if (key === tabKey) return; tabKey = key;
    var box = $('cards');
    var left = box.scrollLeft, tops = {};
    Array.prototype.forEach.call(box.querySelectorAll('.card'), function (c) { var l = c.querySelector('.list'); if (l) tops[c.dataset.id] = l.scrollTop; });
    box.replaceChildren();
    var d = tabData;
    if (!d) { box.appendChild(el('div', 'empty', 'Memuatkan…')); return; }
    if (!d.available) { box.appendChild(el('div', 'empty', d.error || 'Tak tersedia')); return; }
    if (!(d.windows || []).length) { box.appendChild(el('div', 'empty', 'Tiada window browser dibuka.')); return; }
    d.windows.forEach(function (w, n) {
      var card = el('div', 'card'); card.dataset.id = w.id;
      var head = el('div', 'card-head');
      head.appendChild(el('b', null, w.browser + ' · Window ' + (n + 1)));
      head.appendChild(el('small', null, [w.displayName, w.minimized ? 'minimize' : null, w.tabs.length + ' tab'].filter(Boolean).join(' · ')));
      card.appendChild(head);
      var list = el('div', 'list');
      w.tabs.forEach(function (t) {
        var row = el('div', 'tab' + (t.active ? ' active' : ''));
        row.appendChild(el('span', 'tab-title', t.title || t.url)); row.appendChild(el('span', 'tab-host', host(t.url)));
        if (showing === t.id) row.style.opacity = '.5';
        row.onclick = function () { showTab(w, t); };
        list.appendChild(row);
      });
      card.appendChild(list); box.appendChild(card);
      if (tops[w.id]) list.scrollTop = tops[w.id];
    });
    box.scrollLeft = left;
  }
  function showTab(w, t) {
    if (showing) return; showing = t.id; haptic(); renderTabs();
    var q = 'browser=' + encodeURIComponent(w.browser) + '&window=' + encodeURIComponent(w.id) + '&tab=' + encodeURIComponent(t.id);
    api('/browser-tabs/activate?' + q, 'POST', 10000)
      .then(function (r) { if (r && r.ok === false) toast(r.error || 'Tak dapat buka tab'); }, function () { toast('Tak dapat buka tab'); })
      .finally(function () { setTimeout(function () { loadTabs().finally(function () { showing = null; renderTabs(); }); }, 300); });
  }

  // only the page on screen asks for its list
  function refreshVisible() {
    if (document.hidden) return;
    if (current === 1 && !moving) loadWindows();
    if (current === 2 && !showing) loadTabs();
  }
  setInterval(function () { if (current === 1) refreshVisible(); }, 3000);
  setInterval(function () { if (current === 2) refreshVisible(); }, 5000);
  document.addEventListener('visibilitychange', function () { if (!document.hidden) { pollState(); refreshVisible(); } });
  markPage();
  // the other pages have their lists ready before the first swipe, instead of filling in after it
  setTimeout(function () { if (current !== 1) loadWindows(); if (current !== 2) loadTabs(); }, 800);
})();
