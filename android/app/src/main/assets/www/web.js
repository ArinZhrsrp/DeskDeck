// DeskDeck in a phone's browser (Safari, Chrome), without the app: the agent serves this panel at https://<computer>:8776/app/.
// The phone pairs here with the PIN shown on the computer, keeps the phone key in this browser, and sends it on every
// request (the app does that itself, so inside the Android and iOS apps this file does nothing).
// On an iPhone, a page added to the Home Screen keeps its own storage, apart from Safari: pair from the Home Screen icon.
(function () {
  'use strict';
  if (location.protocol !== 'https:' || location.pathname.indexOf('/app/') !== 0) return;

  var KEY = 'deskdeck.token';
  function load() { try { return localStorage.getItem(KEY); } catch (_) { return null; } }
  function save(t) { try { if (t) localStorage.setItem(KEY, t); else localStorage.removeItem(KEY); } catch (_) {} }
  var token = load();

  // ---------------------------------------------------------------- HMAC-SHA256 (the PIN proof; no crypto.subtle needed)
  var K = [0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98, 0x12835b01,
    0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174, 0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f,
    0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85, 0xa2bfe8a1, 0xa81a664b, 0xc24b8b70,
    0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070, 0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a,
    0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2];
  function sha256(bytes) {
    var h = [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19];
    var len = bytes.length, padded = new Uint8Array(((len + 9 + 63) >> 6) << 6);
    padded.set(bytes); padded[len] = 0x80;
    var bits = len * 8, n = padded.length;
    padded[n - 4] = bits >>> 24; padded[n - 3] = bits >>> 16; padded[n - 2] = bits >>> 8; padded[n - 1] = bits;
    padded[n - 5] = Math.floor(bits / 0x100000000);
    var w = new Array(64);
    for (var off = 0; off < n; off += 64) {
      for (var i = 0; i < 16; i++) w[i] = (padded[off + 4 * i] << 24) | (padded[off + 4 * i + 1] << 16) | (padded[off + 4 * i + 2] << 8) | padded[off + 4 * i + 3];
      for (i = 16; i < 64; i++) {
        var a = w[i - 15], b = w[i - 2];
        var s0 = ((a >>> 7) | (a << 25)) ^ ((a >>> 18) | (a << 14)) ^ (a >>> 3);
        var s1 = ((b >>> 17) | (b << 15)) ^ ((b >>> 19) | (b << 13)) ^ (b >>> 10);
        w[i] = (w[i - 16] + s0 + w[i - 7] + s1) | 0;
      }
      var A = h[0], B = h[1], C = h[2], D = h[3], E = h[4], F = h[5], G = h[6], H = h[7];
      for (i = 0; i < 64; i++) {
        var S1 = ((E >>> 6) | (E << 26)) ^ ((E >>> 11) | (E << 21)) ^ ((E >>> 25) | (E << 7));
        var t1 = (H + S1 + ((E & F) ^ (~E & G)) + K[i] + w[i]) | 0;
        var S0 = ((A >>> 2) | (A << 30)) ^ ((A >>> 13) | (A << 19)) ^ ((A >>> 22) | (A << 10));
        var t2 = (S0 + ((A & B) ^ (A & C) ^ (B & C))) | 0;
        H = G; G = F; F = E; E = (D + t1) | 0; D = C; C = B; B = A; A = (t1 + t2) | 0;
      }
      h[0] = (h[0] + A) | 0; h[1] = (h[1] + B) | 0; h[2] = (h[2] + C) | 0; h[3] = (h[3] + D) | 0;
      h[4] = (h[4] + E) | 0; h[5] = (h[5] + F) | 0; h[6] = (h[6] + G) | 0; h[7] = (h[7] + H) | 0;
    }
    var out = new Uint8Array(32);
    for (i = 0; i < 8; i++) { out[4 * i] = h[i] >>> 24; out[4 * i + 1] = h[i] >>> 16; out[4 * i + 2] = h[i] >>> 8; out[4 * i + 3] = h[i]; }
    return out;
  }
  function utf8(s) { return new TextEncoder().encode(s); }
  function hmac(key, msg) {
    if (key.length > 64) key = sha256(key);
    var k = new Uint8Array(64); k.set(key);
    var inner = new Uint8Array(64 + msg.length), outer = new Uint8Array(96);
    for (var i = 0; i < 64; i++) { inner[i] = k[i] ^ 0x36; outer[i] = k[i] ^ 0x5c; }
    inner.set(msg, 64); outer.set(sha256(inner), 64);
    return Array.prototype.map.call(sha256(outer), function (b) { return ('0' + b.toString(16)).slice(-2); }).join('');
  }
  // the same proof as the apps: HMAC-SHA256 keyed with the PIN over the computer's certificate fingerprint
  function proof(pin, fp) { return hmac(utf8(pin), utf8(fp.toLowerCase())); }

  // ---------------------------------------------------------------- what panel.js uses
  window.DeskDeckWeb = {
    headers: function () { return { 'X-PhoneBox-Panel': '1', 'Authorization': 'Bearer ' + token }; },
    paired: function () { return !!token; },
    // the computer refused the key (every phone forgotten, or a new install): pair again
    refused: function () { if (token) { save(null); token = null; showPairing('Komputer tak kenal telefon ni lagi. Pair semula.'); } },
    proof: proof,
  };

  // ---------------------------------------------------------------- pairing screen
  var ios = /iP(hone|ad|od)/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
  var standalone = navigator.standalone === true || (window.matchMedia && window.matchMedia('(display-mode: standalone)').matches);

  function el(tag, cls, text) { var e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }

  function showPairing(note) {
    if (document.getElementById('webpair')) return;
    var box = el('div', 'webpair'); box.id = 'webpair';
    var card = el('div', 'webpair-card');
    card.appendChild(el('h1', null, 'DeskDeck'));
    var who = el('p', 'webpair-who', 'Mencari komputer…');
    card.appendChild(who);
    if (note) card.appendChild(el('p', 'webpair-note', note));

    if (ios && !standalone) {
      var tip = el('div', 'webpair-tip');
      tip.appendChild(el('b', null, 'Buka macam app: '));
      tip.appendChild(document.createTextNode('tekan Share (kotak dengan anak panah) › Add to Home Screen, kemudian buka DeskDeck dari Home Screen dan pair di sana. Pair di sini cuma untuk Safari.'));
      card.appendChild(tip);
    }

    var steps = el('p', 'webpair-steps', 'Di komputer, buka page DeskDeck dan tekan "Pair dengan PIN". Taip PIN tu di sini:');
    card.appendChild(steps);
    var form = el('form', 'webpair-form');
    var input = el('input'); input.type = 'text'; input.inputMode = 'numeric'; input.autocomplete = 'one-time-code';
    input.maxLength = 6; input.placeholder = '••••••'; input.setAttribute('aria-label', 'PIN 6 digit');
    var button = el('button', null, 'Pair'); button.type = 'submit'; button.disabled = true;
    form.appendChild(input); form.appendChild(button);
    card.appendChild(form);
    var status = el('p', 'webpair-status'); status.setAttribute('role', 'status');
    card.appendChild(status);
    var check = el('p', 'webpair-check');
    card.appendChild(check);
    box.appendChild(card);
    document.body.appendChild(box);

    var hello = null;
    fetch('/api/pair/hello', { cache: 'no-store' }).then(function (r) { return r.json(); }).then(function (h) {
      hello = h;
      who.textContent = 'Komputer: ' + h.pc;
      check.textContent = 'Kod semakan: ' + h.check + ' (mesti sama dengan page DeskDeck di komputer)';
      button.disabled = input.value.length !== 6;
    }).catch(function () { who.textContent = 'Tak dapat sambung ke komputer. Pastikan Wi-Fi sama.'; });

    input.addEventListener('input', function () {
      input.value = input.value.replace(/\D/g, '').slice(0, 6);
      button.disabled = !hello || input.value.length !== 6;
    });
    form.addEventListener('submit', function (ev) {
      ev.preventDefault();
      if (!hello || input.value.length !== 6) return;
      button.disabled = true; status.textContent = 'Pairing…';
      fetch('/api/pair/claim', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-PhoneBox-Model': ios ? 'iPhone (browser)' : 'Browser' },
        body: JSON.stringify({ proof: proof(input.value, hello.fingerprint) }) })
        .then(function (r) { if (r.status === 403) throw new Error('pin'); if (!r.ok) throw new Error('HTTP ' + r.status); return r.json(); })
        .then(function (j) { token = j.token; save(token); location.reload(); })
        .catch(function (e) {
          button.disabled = false;
          status.textContent = e.message === 'pin' ? 'PIN salah atau dah tamat. PIN cuma sah 2 minit; minta PIN baru di komputer.' : 'Tak berjaya (' + e.message + ').';
        });
    });
    setTimeout(function () { input.focus(); }, 300);
  }

  if (!token) document.addEventListener('DOMContentLoaded', function () { showPairing(); });
})();
