/*
 * Kavanii website chat widget. Plain JavaScript, no build step, no dependencies.
 *
 * Add to a page:
 *   <script src="https://<back office>/widget/chat-widget.js" data-api="https://<back office>" defer></script>
 *
 * Whether it shows, its title, colour, greeting and corner come from the Back Office (Support > Website chat) each
 * time a page loads. Optional attributes override them on one page: data-title, data-colour, data-greeting,
 * data-position (right or left).
 * The visitor gives their name and email first, then sees the welcome with buttons for common questions (also set in
 * the Back Office); picking one, or typing their own, starts the chat.
 * It talks only to <data-api>/api/public/chat. The chat token is kept in sessionStorage for this tab, so a page refresh
 * keeps the chat; closing the tab forgets it. Everything shown is set with textContent (never as HTML).
 *
 * Visits (only when the Back Office turns website tracking on): pages seen, time on the page and chat or booking clicks
 * go to <data-api>/api/public/visits. No cookies and no fingerprinting: a random visit key lives in sessionStorage for
 * this tab (a new one after 30 minutes idle). A random visitor key is kept in localStorage only if the visitor ticks
 * "Remember me", and never when the browser sends Global Privacy Control or Do Not Track.
 */
(function () {
  'use strict';
  if (window.KavaniiChatWidget) return;

  var script = document.currentScript || document.querySelector('script[src*="chat-widget.js"]');
  var api = ((script && script.getAttribute('data-api')) || '').replace(/\/+$/, '');
  function attr(name) { return (script && script.getAttribute(name)) || null; }
  var title = attr('data-title') || "Let's Talk Kavanii";
  var colour = attr('data-colour') || '#0f6e6e';
  var greeting = attr('data-greeting') ||
    'Ask us anything about Kavanii. Our assistant answers first, and a person from Kavanii support can take over.';
  var side = attr('data-position') === 'left' ? 'left' : 'right';
  var storeKey = 'kavanii-chat-token';
  var welcome = 'Hi! Welcome to Kavanii. How can I help you today?';
  var quickReplies = [];
  var visitor = null; // name, email and opt-in from the first form, until the chat starts
  var warning = "Please don't share patient details (names, Medicare numbers or health information) in this chat.";

  var token = null;
  var lastId = 0;
  var pollTimer = null;
  var state = null;
  var seen = {};
  var tracking = false;
  var privacyUrl = null;
  var aiOverseas = false;
  var consentShown = false;

  function readToken() {
    try { return window.sessionStorage.getItem(storeKey); } catch (e) { return null; }
  }
  function saveToken(value) {
    try {
      if (value) window.sessionStorage.setItem(storeKey, value);
      else window.sessionStorage.removeItem(storeKey);
    } catch (e) { /* private mode: the chat lasts until the page closes */ }
  }

  function call(method, path, body) {
    var headers = { 'X-Requested-With': 'backoffice' };
    if (body !== undefined) headers['Content-Type'] = 'application/json';
    if (token) headers.Authorization = 'Bearer ' + token;
    return fetch(api + '/api/public/chat' + path, {
      method: method,
      headers: headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      credentials: 'omit',
      mode: 'cors',
    }).then(function (r) {
      return r.text().then(function (text) {
        var data = null;
        try { data = text ? JSON.parse(text) : null; } catch (e) { data = null; }
        if (!r.ok) {
          var err = new Error((data && (data.message || data.title)) ||
            (r.status === 429 ? 'Too many messages in a short time. Wait a minute and try again.' : 'Something went wrong. Please try again.'));
          err.status = r.status;
          throw err;
        }
        return data;
      });
    });
  }

  // ---------- Visits ----------

  var visitStore = 'kavanii-visit';
  var visitorStore = 'kavanii-visitor';
  var idleMs = 30 * 60 * 1000;
  var queue = [];
  var memoryVisit = null;
  var lastPage = null;
  var firstPage = true;

  /** The browser asked not to be tracked: Global Privacy Control or Do Not Track. */
  function optedOut() {
    return navigator.globalPrivacyControl === true || navigator.doNotTrack === '1' || window.doNotTrack === '1';
  }

  function randomKey() {
    var bytes = new Uint8Array(18);
    (window.crypto || window.msCrypto).getRandomValues(bytes);
    var text = '';
    for (var i = 0; i < bytes.length; i++) text += String.fromCharCode(bytes[i]);
    return btoa(text).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  }

  /** This tab's visit key; a new visit starts after 30 minutes without activity. */
  function visitKey() {
    var now = Date.now();
    try {
      var saved = JSON.parse(window.sessionStorage.getItem(visitStore) || 'null');
      if (!saved || !saved.key || now - saved.at > idleMs) saved = { key: randomKey(), at: now };
      saved.at = now;
      window.sessionStorage.setItem(visitStore, JSON.stringify(saved));
      return saved.key;
    } catch (e) {
      return memoryVisit || (memoryVisit = randomKey());
    }
  }

  /** The "remember me" key, only after the visitor chose it (and never with GPC or Do Not Track). */
  function visitorKey() {
    if (optedOut()) return null;
    try { return window.localStorage.getItem(visitorStore); } catch (e) { return null; }
  }

  function timeZone() {
    try { return Intl.DateTimeFormat().resolvedOptions().timeZone || null; } catch (e) { return null; }
  }

  function track(kind, extra) {
    if (!tracking) return;
    var e = { kind: kind };
    if (extra) Object.keys(extra).forEach(function (k) { e[k] = extra[k]; });
    queue.push(e);
    if (kind !== 'engaged' && kind !== 'page_view') flush(false);
  }

  /** Sends what's waiting. text/plain JSON, so the browser needs no extra permission check (and beacons work). */
  function flush(leaving) {
    if (!tracking || !queue.length) return;
    var body = JSON.stringify({ session: visitKey(), visitor: visitorKey(), timeZone: timeZone(), events: queue.splice(0, 25) });
    var url = api + '/api/public/visits/events';
    if (leaving && navigator.sendBeacon) {
      try { if (navigator.sendBeacon(url, new Blob([body], { type: 'text/plain' }))) return; } catch (e) { /* fall through */ }
    }
    try {
      fetch(url, { method: 'POST', body: body, headers: { 'Content-Type': 'text/plain' }, credentials: 'omit', mode: 'cors', keepalive: true })
        .catch(function () { /* counting a visit never gets in the way */ });
    } catch (e) { /* old browser */ }
  }

  function pageView() {
    var here = location.pathname + location.search;
    if (here === lastPage) return;
    lastPage = here;
    track('page_view', { url: location.href, referrer: firstPage ? (document.referrer || null) : null, title: document.title || null });
    firstPage = false;
  }

  function startTracking() {
    if (!tracking) return;
    pageView();
    // Pages that change without reloading (single-page sites).
    ['pushState', 'replaceState'].forEach(function (name) {
      var original = history[name];
      if (typeof original !== 'function') return;
      history[name] = function () {
        var result = original.apply(this, arguments);
        setTimeout(pageView, 0);
        return result;
      };
    });
    window.addEventListener('popstate', function () { setTimeout(pageView, 0); });
    // Time on the page: 15 seconds at a time while the page is in front.
    window.setInterval(function () {
      if (document.hidden || (document.hasFocus && !document.hasFocus())) return;
      track('engaged', { value: 15 });
      flush(false);
    }, 15000);
    document.addEventListener('visibilitychange', function () { if (document.hidden) flush(true); });
    window.addEventListener('pagehide', function () { flush(true); });
    // Clicks on a link Kavanii sent in the chat, or a booking (Calendly) link on the page. Only the address is sent; the
    // Back Office counts it only when it's the sales booking link.
    document.addEventListener('click', function (e) {
      var a = e.target && e.target.closest ? e.target.closest('a[href^="https://"]') : null;
      if (!a) return;
      var inChat = panel && panel.contains(a) && !a.closest('.kvw-customer');
      if (inChat || /(^|\.)calendly\.com$/i.test(a.hostname)) { track('booking_click', { url: a.href }); flush(true); }
    }, true);
  }

  function remember(on) {
    var key = null;
    try {
      if (on) {
        key = window.localStorage.getItem(visitorStore) || randomKey();
        window.localStorage.setItem(visitorStore, key);
      } else {
        key = window.localStorage.getItem(visitorStore);
        window.localStorage.removeItem(visitorStore);
      }
    } catch (e) { return; }
    if (!key) return;
    fetch(api + '/api/public/visits/consent', {
      method: 'POST', body: JSON.stringify({ session: visitKey(), visitor: key, remember: on }),
      headers: { 'Content-Type': 'text/plain' }, credentials: 'omit', mode: 'cors',
    }).catch(function () { /* tried */ });
  }

  // ---------- Elements ----------

  function el(tag, attrs, text) {
    var node = document.createElement(tag);
    if (attrs) Object.keys(attrs).forEach(function (k) { node.setAttribute(k, attrs[k]); });
    if (text !== undefined) node.textContent = text;
    return node;
  }

  function styles() { return (
    // A few resets so the website's own styles don't leak in.
    '.kvw-panel,.kvw-panel *,.kvw-launch{box-sizing:border-box;letter-spacing:normal;text-transform:none}' +
    '.kvw-panel p{margin:0}.kvw-sr{position:absolute!important;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0);white-space:nowrap}' +
    '.kvw-launch{position:fixed;right:20px;bottom:20px;z-index:2147483000;border:0;border-radius:24px;padding:12px 18px;' +
    'display:flex;align-items:center;gap:8px;font:600 15px system-ui,sans-serif;color:#fff;cursor:pointer;' +
    'box-shadow:0 4px 14px rgba(0,0,0,.2);transition:transform .15s}.kvw-launch:hover{transform:translateY(-2px)}' +
    '.kvw-launch svg{width:18px;height:18px;flex:none}' +
    '.kvw-panel{position:fixed;right:20px;bottom:76px;z-index:2147483000;width:min(360px,calc(100vw - 32px));' +
    'height:min(540px,calc(100vh - 110px));display:flex;flex-direction:column;background:#fff;color:#1c2526;' +
    'border-radius:14px;box-shadow:0 8px 30px rgba(0,0,0,.25);font:14px/1.45 system-ui,sans-serif;overflow:hidden}' +
    // The first screens are only as tall as they need to be; the conversation gets the full height.
    '.kvw-panel.kvw-compact{height:auto;max-height:min(640px,calc(100vh - 110px))}.kvw-compact .kvw-body{flex:0 1 auto}' +
    '.kvw-body:empty{display:none}' +
    '.kvw-panel[hidden]{display:none}.kvw-head{display:flex;justify-content:space-between;align-items:center;padding:12px 14px;color:#fff}' +
    '.kvw-brand{display:flex;align-items:center;gap:8px;min-width:0}.kvw-logo{height:24px;width:auto;display:block}' +
    '.kvw-quick{display:flex;flex-wrap:wrap;gap:6px;align-self:stretch}' +
    '.kvw-quick button{font:600 13px system-ui,sans-serif;background:#fff;border:1.5px solid;border-radius:18px;padding:7px 12px;' +
    'cursor:pointer;text-align:left;transition:background .15s,color .15s}' +
    '.kvw-quick button:hover:not([disabled]),.kvw-quick button:focus-visible{background:var(--kvw-c);color:#fff!important}' +
    '.kvw-quick button[disabled]{opacity:.6;cursor:default}.kvw-quick-label{width:100%;font-size:12px;color:#4a5657}' +
    '.kvw-typing{align-self:flex-start;background:#f1f3f3;border-radius:14px 14px 14px 4px;padding:11px 13px;display:flex;gap:4px}' +
    '.kvw-typing span{width:7px;height:7px;border-radius:50%;background:#7a8687;animation:kvw-blink 1.2s infinite both}' +
    '.kvw-typing span:nth-child(2){animation-delay:.2s}.kvw-typing span:nth-child(3){animation-delay:.4s}' +
    '@keyframes kvw-blink{0%,80%,100%{opacity:.25}40%{opacity:1}}' +
    '@media (prefers-reduced-motion:reduce){.kvw-typing span{animation:none}.kvw-launch{transition:none}}' +
    '.kvw-linkchip{display:inline-block;margin-top:4px;padding:4px 10px;border-radius:14px;background:#fff;border:1px solid #c9d3d4;' +
    'color:inherit;text-decoration:none!important;font-weight:600;font-size:13px;word-break:normal!important}' +
    '.kvw-head h2{margin:0;font-size:16px;color:#fff}.kvw-x{background:none;border:0;color:#fff;font-size:22px;cursor:pointer;line-height:1;padding:0 2px}' +
    '.kvw-warn{margin:0;padding:6px 14px;background:#fff4e5;color:#6b4100;font-size:12px}' +
    '.kvw-body{flex:1;overflow:auto;padding:12px 14px;display:flex;flex-direction:column;gap:8px}' +
    '.kvw-msg{max-width:85%;padding:8px 11px;border-radius:14px;white-space:pre-wrap;word-wrap:break-word}' +
    '.kvw-msg a{color:inherit;text-decoration:underline;word-break:break-all}' +
    '.kvw-msg small{display:block;font-size:11px;opacity:.75;margin-bottom:2px}' +
    '.kvw-next{margin-top:-6px}' +
    '.kvw-quick button.kvw-more{border-style:dashed;font-weight:500}' +
    '.kvw-customer{align-self:flex-end;color:#fff;border-bottom-right-radius:4px}' +
    '.kvw-support{align-self:flex-start;background:#f1f3f3;border-bottom-left-radius:4px}' +
    '.kvw-system{align-self:center;background:#fdf1e8;font-size:13px;max-width:95%}' +
    '.kvw-form{display:flex;flex-direction:column;gap:8px;padding:12px 14px;border-top:1px solid #e3e3e3}' +
    '.kvw-compact .kvw-body:empty+div .kvw-form{border-top:0}.kvw-intro{font-size:15px;margin-bottom:2px!important}' +
    '.kvw-form label{font-size:13px;font-weight:600}.kvw-form input,.kvw-form textarea{font:inherit;padding:7px 8px;border:1px solid #b9c2c3;border-radius:6px;width:100%;box-sizing:border-box}' +
    '.kvw-row{display:flex;gap:8px;flex-wrap:wrap}.kvw-btn{border:0;border-radius:6px;padding:8px 12px;font:600 14px system-ui,sans-serif;cursor:pointer;color:#fff}' +
    '.kvw-btn.kvw-plain{background:#eef0f0;color:#1c2526}.kvw-btn[disabled]{opacity:.6;cursor:default}' +
    '.kvw-err{color:#a4161a;font-size:13px;margin:0}.kvw-stars{display:flex;gap:4px}.kvw-stars button{font-size:22px;background:none;border:0;cursor:pointer;color:#c9a100}' +
    '.kvw-panel :focus-visible{outline:2px solid ' + colour + ';outline-offset:2px}' +
    '.kvw-headlinks{display:flex;gap:10px;align-items:center}.kvw-link{background:none;border:0;color:#fff;cursor:pointer;font:13px system-ui,sans-serif;text-decoration:underline;padding:0}' +
    '.kvw-privacy{padding:10px 14px;background:#f4f7f7;border-bottom:1px solid #e3e3e3;font-size:13px}.kvw-privacy[hidden]{display:none}.kvw-privacy p{margin:0 0 6px}' +
    '.kvw-check{display:flex;gap:6px;align-items:flex-start;font-size:13px;font-weight:400!important}.kvw-check input{width:auto!important;margin-top:3px}' +
    '.kvw-card{align-self:stretch;border:1px solid #d6e4e4;background:#f6fbfb;border-radius:10px;padding:10px;display:flex;flex-direction:column;gap:6px;font-size:13px}' +
    '.kvw-card input[type=tel]{font:inherit;padding:6px 8px;border:1px solid #b9c2c3;border-radius:6px}.kvw-muted{font-size:12px;color:#4a5657}' +
    // Calendly's booking window goes above the chat.
    '.calendly-overlay{z-index:2147483600!important}'
  ).replace(/right:20px/g, side + ':20px'); }

  var launch, panel, body, footer, errorLine;

  function build() {
    var style = el('style');
    style.textContent = styles();
    document.head.appendChild(style);

    launch = el('button', { type: 'button', class: 'kvw-launch', 'aria-expanded': 'false', 'aria-controls': 'kvw-panel' });
    launch.appendChild(chatIcon());
    launch.appendChild(document.createTextNode(title));
    launch.style.background = colour;
    launch.addEventListener('click', toggle);

    panel = el('section', { id: 'kvw-panel', class: 'kvw-panel', role: 'dialog', 'aria-label': title });
    panel.style.setProperty('--kvw-c', colour);
    panel.hidden = true;
    var head = el('div', { class: 'kvw-head' });
    head.style.background = colour;
    var brand = el('div', { class: 'kvw-brand' });
    var logo = el('img', { class: 'kvw-logo', src: api + '/widget/kavanii-logo-white.png', alt: '' });
    logo.addEventListener('error', function () {
      logo.remove();
      brand.querySelector('h2').className = ''; // no logo: show the title instead
    });
    brand.appendChild(logo);
    // The logo says who it is; the title stays for screen readers.
    brand.appendChild(el('h2', { class: 'kvw-sr' }, title));
    head.appendChild(brand);
    var links = el('div', { class: 'kvw-headlinks' });
    var privacyButton = el('button', { type: 'button', class: 'kvw-link', 'aria-expanded': 'false', 'aria-controls': 'kvw-privacy' }, 'Privacy');
    links.appendChild(privacyButton);
    var close = el('button', { type: 'button', class: 'kvw-x', 'aria-label': 'Close the chat window' }, '×');
    close.addEventListener('click', toggle);
    links.appendChild(close);
    head.appendChild(links);
    panel.appendChild(head);
    var privacy = privacyPanel();
    privacyButton.addEventListener('click', function () {
      privacy.hidden = !privacy.hidden;
      privacyButton.setAttribute('aria-expanded', privacy.hidden ? 'false' : 'true');
    });
    panel.appendChild(privacy);
    panel.appendChild(el('p', { class: 'kvw-warn', role: 'note' }, warning));
    body = el('div', { class: 'kvw-body', 'aria-live': 'polite', tabindex: '0', 'aria-label': 'Chat messages' });
    panel.appendChild(body);
    footer = el('div');
    panel.appendChild(footer);
    document.body.appendChild(panel);
    document.body.appendChild(launch);
  }

  /** What we collect and why, the "remember me" choice, and the privacy policy. */
  function privacyPanel() {
    var box = el('div', { id: 'kvw-privacy', class: 'kvw-privacy' });
    box.hidden = true;
    box.appendChild(el('p', null, 'Chats are kept by Kavanii in Australia so we can help you and follow up. ' +
      (aiOverseas ? 'Our assistant uses AI from OpenAI, which reads messages in the United States to answer and summarise them. ' : '') +
      'Please don\'t share patient details.'));
    if (tracking) {
      box.appendChild(el('p', null, 'To improve this website we count the pages you visit and roughly where you are (from your ' +
        'internet address, which we don\'t keep). No cookies, no advertising trackers, and nothing is shared with ad platforms.'));
      if (optedOut()) {
        box.appendChild(el('p', null, 'Your browser asks sites not to track you, so we won\'t remember you between visits.'));
      } else {
        var label = el('label', { class: 'kvw-check' });
        var box1 = el('input', { type: 'checkbox' });
        try { box1.checked = !!window.localStorage.getItem(visitorStore); } catch (e) { box1.checked = false; }
        box1.addEventListener('change', function () { remember(box1.checked); });
        label.appendChild(box1);
        label.appendChild(document.createTextNode('Remember me on this device, so Kavanii knows when I come back (optional).'));
        box.appendChild(label);
      }
    }
    if (privacyUrl) {
      var p = el('p');
      p.appendChild(el('a', { href: privacyUrl, target: '_blank', rel: 'noopener noreferrer' }, 'Read our privacy policy'));
      box.appendChild(p);
    }
    return box;
  }

  /** A small speech-bubble icon for the button. */
  function chatIcon() {
    var ns = 'http://www.w3.org/2000/svg';
    var svg = document.createElementNS(ns, 'svg');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('aria-hidden', 'true');
    var path = document.createElementNS(ns, 'path');
    path.setAttribute('fill', 'currentColor');
    path.setAttribute('d', 'M4 3h16a2 2 0 0 1 2 2v11a2 2 0 0 1-2 2H9l-5 4v-4H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2zm3 6.5a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3zm5 0a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3zm5 0a1.5 1.5 0 1 0 0 3 1.5 1.5 0 0 0 0-3z');
    svg.appendChild(path);
    return svg;
  }

  function toggle() {
    var open = panel.hidden;
    panel.hidden = !open;
    launch.setAttribute('aria-expanded', open ? 'true' : 'false');
    if (open) track('chat_open');
    if (open) {
      var first = panel.querySelector('input,textarea');
      if (first) first.focus();
    }
  }

  function button(text, primary, onClick) {
    var b = el('button', { type: 'button', class: 'kvw-btn' + (primary ? '' : ' kvw-plain') }, text);
    if (primary) b.style.background = colour;
    b.addEventListener('click', onClick);
    return b;
  }

  function showError(message) {
    if (!errorLine) return;
    errorLine.textContent = message || '';
  }

  // ---------- Screens ----------

  function startForm() {
    panel.classList.add('kvw-compact');
    footer.textContent = '';
    body.textContent = '';
    var form = el('form', { class: 'kvw-form', novalidate: '' });
    form.appendChild(el('p', { class: 'kvw-intro' }, greeting));
    var name = el('input', { id: 'kvw-name', autocomplete: 'name', maxlength: '100', required: '' });
    var email = el('input', { id: 'kvw-email', type: 'email', autocomplete: 'email', maxlength: '256', required: '' });
    form.appendChild(el('label', { for: 'kvw-name' }, 'Your name'));
    form.appendChild(name);
    form.appendChild(el('label', { for: 'kvw-email' }, 'Email (so we can reply if the chat drops out)'));
    form.appendChild(email);
    var optIn = el('input', { type: 'checkbox', id: 'kvw-optin' });
    var optLabel = el('label', { class: 'kvw-check', for: 'kvw-optin' });
    optLabel.appendChild(optIn);
    optLabel.appendChild(document.createTextNode('Email me Kavanii news and offers (optional, unsubscribe any time).'));
    form.appendChild(optLabel);
    if (privacyUrl) {
      var notice = el('p', { class: 'kvw-muted' }, 'We use your details to answer you. ');
      notice.appendChild(el('a', { href: privacyUrl, target: '_blank', rel: 'noopener noreferrer' }, 'Privacy policy'));
      form.appendChild(notice);
    }
    errorLine = el('p', { class: 'kvw-err', role: 'alert' });
    form.appendChild(errorLine);
    var submit = el('button', { type: 'submit', class: 'kvw-btn' }, 'Continue');
    submit.style.background = colour;
    form.appendChild(submit);
    if (visitor) {
      name.value = visitor.name;
      email.value = visitor.email;
      optIn.checked = visitor.optIn;
    }
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      showError('');
      if (!name.value.trim() || !email.value.trim()) {
        showError('Please fill in your name and email.');
        return;
      }
      if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(email.value.trim())) {
        showError('Please check your email address.');
        return;
      }
      visitor = { name: name.value.trim(), email: email.value.trim(), optIn: optIn.checked };
      welcomeScreen();
    });
    footer.appendChild(form);
  }

  /** After name and email: the welcome, buttons for common questions, and a box for their own. */
  function welcomeScreen() {
    panel.classList.add('kvw-compact');
    footer.textContent = '';
    body.textContent = '';
    var hello = el('div', { class: 'kvw-msg kvw-support kvw-welcome' });
    hello.appendChild(el('small', null, 'Kavanii'));
    hello.appendChild(document.createTextNode(welcome));
    body.appendChild(hello);
    var buttons = [];
    if (quickReplies.length) {
      body.appendChild(chips(quickReplies, null, function (text) { startChat(text, buttons, true); }, buttons));
    }
    var form = el('form', { class: 'kvw-form' });
    var text = el('textarea', { id: 'kvw-question', rows: '2', maxlength: '2000', 'aria-label': 'Your question',
      placeholder: 'Or type your own question' });
    form.appendChild(text);
    errorLine = el('p', { class: 'kvw-err', role: 'alert' });
    form.appendChild(errorLine);
    var row = el('div', { class: 'kvw-row' });
    var send = el('button', { type: 'submit', class: 'kvw-btn' }, 'Send');
    send.style.background = colour;
    buttons.push(send);
    row.appendChild(send);
    row.appendChild(button('Edit my details', false, startForm));
    form.appendChild(row);
    text.addEventListener('keydown', function (e) {
      if (e.key === 'Enter' && !e.shiftKey) {
        e.preventDefault();
        form.requestSubmit ? form.requestSubmit() : send.click();
      }
    });
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      if (!text.value.trim()) { showError('Choose a question above or type your own.'); return; }
      startChat(text.value.trim(), buttons);
    });
    footer.appendChild(form);
    body.scrollTop = 0;
  }

  /** Starts the chat with the visitor's first question (typed, or a welcome button). */
  function startChat(question, buttons, quick) {
    if (!visitor) { startForm(); return; }
    showError('');
    buttons.forEach(function (b) { b.disabled = true; });
    // Show their question straight away, then "typing" while Kavanii answers.
    var chipsShown = body.querySelector('.kvw-quick');
    if (chipsShown) chipsShown.remove();
    var pending = el('div', { class: 'kvw-msg kvw-customer' });
    pending.style.background = colour;
    pending.appendChild(el('small', null, 'You'));
    pending.appendChild(document.createTextNode(question));
    body.appendChild(pending);
    typing(true);
    call('POST', '/start', {
      name: visitor.name, email: visitor.email, question: question,
      visit: tracking ? visitKey() : null, marketingEmail: visitor.optIn, quickReply: quick === true,
    })
      .then(function (r) {
        typing(false);
        pending.remove();
        track('chat_start');
        consentShown = visitor.optIn;
        visitor = null;
        token = r.token;
        saveToken(token);
        // The welcome stays as the start of the conversation; its buttons go.
        var quick = body.querySelector('.kvw-quick');
        if (quick) quick.remove();
        seen = {};
        lastId = 0;
        render(r.chat);
        chatForm();
        startPolling();
      })
      .catch(function (err) {
        typing(false);
        pending.remove();
        if (chipsShown) body.appendChild(chipsShown);
        showError(err.message);
        buttons.forEach(function (b) { b.disabled = false; });
      });
  }

  /** Buttons for common questions. used: labels already picked (left out). */
  function chips(labels, used, onPick, collect) {
    var quick = el('div', { class: 'kvw-quick', role: 'group', 'aria-label': 'Choose a question' });
    if (used) quick.appendChild(el('span', { class: 'kvw-quick-label' }, 'You can also ask about:'));
    labels.forEach(function (text) {
      if (used && used[text.toLowerCase()]) return;
      var b = el('button', { type: 'button' }, text);
      b.style.borderColor = colour;
      b.style.color = colour;
      b.addEventListener('click', function () { onPick(text); });
      if (collect) collect.push(b);
      quick.appendChild(b);
    });
    return quick;
  }

  /** The "Kavanii is typing" dots at the bottom of the conversation. */
  function typing(on) {
    var dots = body.querySelector('.kvw-typing');
    if (!on) { if (dots) dots.remove(); return; }
    if (dots) return;
    dots = el('div', { class: 'kvw-typing', role: 'status', 'aria-label': 'Kavanii is typing' });
    dots.appendChild(el('span'));
    dots.appendChild(el('span'));
    dots.appendChild(el('span'));
    body.appendChild(dots);
    body.scrollTop = body.scrollHeight;
  }

  /** A button picked later in the chat: sent like a message, and its action runs. */
  function sendQuick(text) {
    var quick = body.querySelector('.kvw-quick');
    if (quick) quick.remove();
    send(text, true);
  }

  /** Sends a message (typed, or a button), with "typing" until the reply arrives. */
  function send(value, quick) {
    showError('');
    // Their message shows straight away, then "typing" while Kavanii answers.
    var pending = bubble('kvw-customer', 'You');
    pending.appendChild(document.createTextNode(value));
    place(pending);
    typing(true);
    return call('POST', '/messages', { text: value, quickReply: quick === true })
      .then(function (r) {
        typing(false);
        pending.remove();
        if (r.masked) showError('We removed something that looked like a Medicare number. ' + warning);
        addMessage(r.message);
        render(r.chat);
        return true;
      })
      .catch(function (err) { typing(false); pending.remove(); showError(err.message); return false; });
  }

  /** After the assistant answers, offer the buttons not picked yet (only while the assistant has the chat). */
  function offerChips(chat) {
    var existing = body.querySelector('.kvw-quick');
    var last = body.lastElementChild;
    var bubbles = body.querySelectorAll('.kvw-msg');
    var lastBubble = bubbles.length ? bubbles[bubbles.length - 1] : null;
    var answers = chat.suggestions || [];
    var show = (answers.length || quickReplies.length) && chat.withAssistant && chat.state !== 'ended' &&
      lastBubble && !lastBubble.classList.contains('kvw-customer') && !body.querySelector('.kvw-typing');
    if (!show) { if (existing) existing.remove(); return; }
    var key = answers.join('|') + '#' + bubbles.length;
    if (existing && existing === last && existing.getAttribute('data-key') === key) return;
    if (existing) existing.remove();
    var quick;
    if (answers.length) {
      // Answers to the question just asked: tap one instead of typing it.
      quick = chips(answers, null, sendTyped);
      quick.setAttribute('aria-label', 'Choose an answer');
      if (quickReplies.length) quick.appendChild(moreTopics(quick));
    } else {
      var used = {};
      body.querySelectorAll('.kvw-customer').forEach(function (m) {
        used[(m.lastChild && m.lastChild.textContent || '').trim().toLowerCase()] = true;
      });
      if (quickReplies.every(function (q) { return used[q.toLowerCase()]; })) return;
      var asking = /\?\s*$/.test(lastBubble.textContent || '');
      if (asking) {
        // A question is open: the topics wait behind one small button so the answer comes first.
        quick = el('div', { class: 'kvw-quick', role: 'group', 'aria-label': 'Choose a question' });
        quick.appendChild(moreTopics(quick));
      } else {
        quick = chips(quickReplies, used, sendQuick);
      }
    }
    quick.setAttribute('data-key', key);
    body.appendChild(quick);
    body.scrollTop = body.scrollHeight;
  }

  /** "More topics": swaps itself for the topic buttons not picked yet. */
  function moreTopics(quick) {
    var more = el('button', { type: 'button', class: 'kvw-more' }, 'More topics \u25BE');
    more.addEventListener('click', function () {
      var used = {};
      body.querySelectorAll('.kvw-customer').forEach(function (m) {
        used[(m.lastChild && m.lastChild.textContent || '').trim().toLowerCase()] = true;
      });
      var topics = chips(quickReplies, used, sendQuick);
      more.remove();
      Array.prototype.slice.call(topics.querySelectorAll('button')).forEach(function (b) { quick.appendChild(b); });
      body.scrollTop = body.scrollHeight;
    });
    return more;
  }

  /** An answer button: sent exactly as if they'd typed it. */
  function sendTyped(text) {
    var quick = body.querySelector('.kvw-quick');
    if (quick) quick.remove();
    send(text, false);
  }

  function chatForm() {
    panel.classList.remove('kvw-compact');
    footer.textContent = '';
    var form = el('form', { class: 'kvw-form' });
    var text = el('textarea', { id: 'kvw-text', rows: '2', maxlength: '2000', 'aria-label': 'Your message',
      placeholder: 'Type your message' });
    form.appendChild(text);
    errorLine = el('p', { class: 'kvw-err', role: 'alert' });
    form.appendChild(errorLine);
    var row = el('div', { class: 'kvw-row' });
    var sendButton = el('button', { type: 'submit', class: 'kvw-btn' }, 'Send');
    sendButton.style.background = colour;
    row.appendChild(sendButton);
    var person = button('Talk to a person', false, function () {
      person.disabled = true;
      call('POST', '/person').then(render).catch(function (err) { showError(err.message); });
    });
    person.setAttribute('data-kvw-person', '');
    row.appendChild(person);
    row.appendChild(button('End chat', false, function () {
      track('chat_end');
      call('POST', '/end').then(function (chat) { render(chat); }).catch(function (err) { showError(err.message); });
    }));
    form.appendChild(row);
    text.addEventListener('keydown', function (e) {
      if (e.key === 'Enter' && !e.shiftKey) {
        e.preventDefault();
        form.requestSubmit ? form.requestSubmit() : sendButton.click();
      }
    });
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      var value = text.value.trim();
      if (!value) return;
      sendButton.disabled = true;
      var quick = body.querySelector('.kvw-quick');
      if (quick) quick.remove();
      send(value, false)
        .then(function (ok) { if (ok) text.value = ''; sendButton.disabled = false; text.focus(); });
    });
    footer.appendChild(form);
  }

  function ratingForm(chat) {
    panel.classList.remove('kvw-compact');
    footer.textContent = '';
    var form = el('div', { class: 'kvw-form' });
    if (chat.rating) {
      form.appendChild(el('p', null, 'Thanks for your rating (' + chat.rating + ' out of 5).'));
    } else if (chat.canRate) {
      form.appendChild(el('p', null, 'How did we go? Choose 1 to 5 stars.'));
      var stars = el('div', { class: 'kvw-stars', role: 'group', 'aria-label': 'Rating' });
      var comment = el('textarea', { rows: '2', maxlength: '1000', 'aria-label': 'Comment (optional)', placeholder: 'Comment (optional)' });
      [1, 2, 3, 4, 5].forEach(function (n) {
        var star = el('button', { type: 'button', 'aria-label': n + ' out of 5' }, '★');
        star.addEventListener('click', function () {
          call('POST', '/rating', { score: n, comment: comment.value.trim() || null })
            .then(ratingForm)
            .catch(function (err) { showError(err.message); });
        });
        stars.appendChild(star);
      });
      form.appendChild(stars);
      form.appendChild(comment);
    }
    errorLine = el('p', { class: 'kvw-err', role: 'alert' });
    form.appendChild(errorLine);
    form.appendChild(button('Start a new chat', true, function () {
      stopPolling();
      token = null;
      saveToken(null);
      startForm();
    }));
    footer.appendChild(form);
  }

  // ---------- Messages ----------

  function addMessage(m) {
    if (!m || seen[m.id]) return;
    seen[m.id] = true;
    if (m.id > lastId) lastId = m.id;
    var kind = m.from === 'customer' ? 'kvw-customer' : m.from === 'support' ? 'kvw-support' : 'kvw-system';
    var node = bubble(kind, m.from === 'customer' ? 'You' : m.author);
    if (m.from === 'customer') node.appendChild(document.createTextNode(m.text));
    else appendLinked(node, m.text || '');
    (m.attachments || []).forEach(function (a) {
      var link = el('button', { type: 'button', class: 'kvw-btn kvw-plain' }, a.fileName);
      link.addEventListener('click', function () { download(a); });
      node.appendChild(el('br'));
      node.appendChild(link);
    });
    place(node);
  }

  /** A message bubble. The author's name shows only when the one before isn't from them too. */
  function bubble(kind, author) {
    var node = el('div', { class: 'kvw-msg ' + kind, 'data-author': author });
    if (kind === 'kvw-customer') node.style.background = colour;
    var bubbles = body.querySelectorAll('.kvw-msg');
    var before = bubbles.length ? bubbles[bubbles.length - 1] : null;
    if (before && before.getAttribute('data-author') === author && before === lastBefore()) node.classList.add('kvw-next');
    else node.appendChild(el('small', null, author));
    return node;
  }

  /** The last thing in the conversation, ignoring the typing dots and buttons. */
  function lastBefore() {
    var n = body.lastElementChild;
    while (n && (n.classList.contains('kvw-typing') || n.classList.contains('kvw-quick'))) n = n.previousElementSibling;
    return n;
  }

  /** Adds a bubble above the typing dots and buttons, and scrolls to it. */
  function place(node) {
    var after = body.querySelector('.kvw-typing') || body.querySelector('.kvw-quick');
    body.insertBefore(node, after || null);
    body.scrollTop = body.scrollHeight;
  }

  // https addresses from Kavanii (a help article, the sales booking link) become links. Built as elements, never HTML.
  function appendLinked(node, text) {
    var pattern = /https:\/\/[^\s<>"']+/g;
    var at = 0;
    var match;
    while ((match = pattern.exec(text)) !== null) {
      var url = match[0].replace(/[.,;:!?)\]]+$/, '');
      if (match.index > at) node.appendChild(document.createTextNode(text.slice(at, match.index)));
      var link = el('a', { href: url, target: '_blank', rel: 'noopener noreferrer', class: 'kvw-linkchip' },
        isCalendly(url) ? '\uD83D\uDCC5 Book a time' : linkLabel(url));
      if (isCalendly(url)) link.addEventListener('click', openBooking);
      node.appendChild(link);
      at = match.index + url.length;
      pattern.lastIndex = at;
    }
    if (at < text.length) node.appendChild(document.createTextNode(text.slice(at)));
  }

  /** "kavanii.com.au/pricing ↗" rather than the whole address. */
  function linkLabel(url) {
    try {
      var u = new URL(url);
      var path = (u.pathname === '/' ? '' : u.pathname.replace(/\/$/, '')) + (u.hash || '');
      return u.hostname.replace(/^www\./, '') + path + ' \u2197';
    } catch (e) { return url; }
  }

  // ---------- Booking (Calendly) ----------

  function isCalendly(url) {
    try { return /(^|\.)calendly\.com$/i.test(new URL(url).hostname); } catch (e) { return false; }
  }

  // Calendly's own script is loaded only when a visitor clicks "Book a time", so nobody else's code runs on the page
  // (or learns about the visit) before then. If it can't load, the link opens in a new tab as usual.
  var calendly = null;
  function loadCalendly() {
    if (window.Calendly && window.Calendly.initPopupWidget) return Promise.resolve(window.Calendly);
    if (calendly) return calendly;
    calendly = new Promise(function (resolve, reject) {
      var css = el('link', { rel: 'stylesheet', href: 'https://assets.calendly.com/assets/external/widget.css' });
      document.head.appendChild(css);
      var js = el('script', { src: 'https://assets.calendly.com/assets/external/widget.js', async: '' });
      var timer = setTimeout(function () { reject(new Error('timeout')); }, 4000);
      js.onload = function () {
        clearTimeout(timer);
        if (window.Calendly && window.Calendly.initPopupWidget) resolve(window.Calendly); else reject(new Error('no Calendly'));
      };
      js.onerror = function () { clearTimeout(timer); reject(new Error('blocked')); };
      document.head.appendChild(js);
    });
    calendly.catch(function () { calendly = null; });
    return calendly;
  }

  function openBooking(e) {
    var url = e.currentTarget.href;
    e.preventDefault();
    loadCalendly()
      .then(function (c) { c.initPopupWidget({ url: url }); })
      .catch(function () { window.open(url, '_blank', 'noopener'); });
  }

  function download(a) {
    fetch(api + '/api/public/chat/attachments/' + encodeURIComponent(a.id), {
      headers: { Authorization: 'Bearer ' + token },
      credentials: 'omit',
    })
      .then(function (r) {
        if (!r.ok) throw new Error("That file couldn't be downloaded.");
        return r.blob();
      })
      .then(function (blob) {
        var url = URL.createObjectURL(blob);
        var link = el('a', { href: url, download: a.fileName });
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(function () { URL.revokeObjectURL(url); }, 10000);
      })
      .catch(function (err) { showError(err.message); });
  }

  /** "Stay in touch": optional marketing email and SMS, offered once in a sales chat. Nothing is ticked for them. */
  function consentCard() {
    consentShown = true;
    var card = el('div', { class: 'kvw-card', role: 'group', 'aria-label': 'Stay in touch' });
    card.appendChild(el('strong', null, 'Stay in touch? (optional)'));
    card.appendChild(el('span', null, 'Kavanii can send you news and offers. Choose what suits you; you can stop any time.'));
    var emailLabel = el('label', { class: 'kvw-check' });
    var emailBox = el('input', { type: 'checkbox' });
    emailLabel.appendChild(emailBox);
    emailLabel.appendChild(document.createTextNode('By email'));
    card.appendChild(emailLabel);
    var smsLabel = el('label', { class: 'kvw-check' });
    var smsBox = el('input', { type: 'checkbox' });
    smsLabel.appendChild(smsBox);
    smsLabel.appendChild(document.createTextNode('By text message'));
    card.appendChild(smsLabel);
    var mobile = el('input', { type: 'tel', autocomplete: 'tel', maxlength: '20', 'aria-label': 'Mobile number', placeholder: 'Mobile number' });
    mobile.hidden = true;
    smsBox.addEventListener('change', function () { mobile.hidden = !smsBox.checked; if (smsBox.checked) mobile.focus(); });
    card.appendChild(mobile);
    var row = el('div', { class: 'kvw-row' });
    function send(email, sms) {
      call('POST', '/consent', { email: email, sms: sms, mobile: sms ? mobile.value.trim() : null })
        .then(function () {
          card.textContent = '';
          card.appendChild(el('span', null, email || sms ? 'Thanks, we\'ll keep in touch.' : 'No problem, we won\'t send you marketing.'));
        })
        .catch(function (err) { showError(err.message); });
    }
    row.appendChild(button('Save', true, function () { send(emailBox.checked, smsBox.checked); }));
    row.appendChild(button('No thanks', false, function () { send(false, false); }));
    card.appendChild(row);
    body.appendChild(card);
    body.scrollTop = body.scrollHeight;
  }

  function render(chat) {
    if (!chat) return;
    (chat.messages || []).forEach(addMessage);
    if (chat.offerConsent && !consentShown && chat.state !== 'ended') consentCard();
    offerChips(chat);
    var before = state;
    state = chat.state;
    var person = footer.querySelector('[data-kvw-person]');
    if (person) person.disabled = !chat.withAssistant;
    if (chat.state === 'ended') {
      stopPolling();
      if (before !== 'ended' || !footer.querySelector('.kvw-stars')) ratingForm(chat);
    }
  }

  // ---------- Polling ----------

  function poll() {
    if (!token) return;
    call('GET', '/messages?after=' + lastId)
      .then(render)
      .catch(function (err) {
        if (err.status === 401) {
          stopPolling();
          token = null;
          saveToken(null);
          startForm();
          showError('That chat has finished. Start a new one any time.');
        }
      });
  }

  function startPolling() {
    stopPolling();
    pollTimer = window.setInterval(function () {
      if (!document.hidden) poll();
    }, 3000);
  }

  function stopPolling() {
    if (pollTimer) window.clearInterval(pollTimer);
    pollTimer = null;
  }

  /** The Back Office's settings for the chat; a page's own data- attributes win. Older servers have none. */
  function loadSettings() {
    return fetch(api + '/api/public/chat/config', {
      headers: { 'X-Requested-With': 'backoffice' }, credentials: 'omit', mode: 'cors',
    })
      .then(function (r) { return r.ok ? r.json() : null; })
      .catch(function () { return null; })
      .then(function (c) {
        if (!c) return true;
        if (!attr('data-title') && c.title) title = c.title;
        if (!attr('data-colour') && /^#[0-9a-fA-F]{6}$/.test(c.colour || '')) colour = c.colour;
        if (!attr('data-greeting') && c.greeting) greeting = c.greeting;
        if (c.welcome) welcome = c.welcome;
        if (Array.isArray(c.quickReplies)) quickReplies = c.quickReplies.filter(function (q) { return typeof q === 'string' && q; }).slice(0, 8);
        if (!attr('data-position') && c.position) side = c.position === 'left' ? 'left' : 'right';
        tracking = c.tracking === true;
        privacyUrl = /^https:\/\//.test(c.privacyUrl || '') ? c.privacyUrl : null;
        aiOverseas = c.aiOverseas === true;
        return c.enabled !== false;
      });
  }

  function init() {
    if (!api) {
      if (window.console) console.warn('Kavanii chat widget: set data-api on the script tag.');
      return;
    }
    loadSettings().then(function (on) {
      startTracking();
      if (on) show();
    });
  }

  function show() {
    build();
    token = readToken();
    if (token) {
      chatForm();
      call('GET', '/messages')
        .then(function (chat) {
          render(chat);
          if (chat.state !== 'ended') startPolling();
        })
        .catch(function () {
          token = null;
          saveToken(null);
          startForm();
        });
    } else {
      startForm();
    }
  }

  window.KavaniiChatWidget = { open: function () { if (panel && panel.hidden) toggle(); } };
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', init);
  else init();
})();
