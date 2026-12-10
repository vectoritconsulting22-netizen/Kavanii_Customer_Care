/*
 * Kavanii website chat widget. Plain JavaScript, no build step, no dependencies.
 *
 * Add to a page:
 *   <script src="https://<back office>/widget/chat-widget.js" data-api="https://<back office>" defer></script>
 *
 * Whether it shows, its title, colour, greeting and corner come from the Back Office (Support > Website chat) each
 * time a page loads. Optional attributes override them on one page: data-title, data-colour, data-greeting,
 * data-position (right or left).
 * It talks only to <data-api>/api/public/chat. The chat token is kept in sessionStorage for this tab, so a page refresh
 * keeps the chat; closing the tab forgets it. Everything shown is set with textContent (never as HTML).
 */
(function () {
  'use strict';
  if (window.KavaniiChatWidget) return;

  var script = document.currentScript || document.querySelector('script[src*="chat-widget.js"]');
  var api = ((script && script.getAttribute('data-api')) || '').replace(/\/+$/, '');
  function attr(name) { return (script && script.getAttribute(name)) || null; }
  var title = attr('data-title') || 'Chat with Kavanii';
  var colour = attr('data-colour') || '#0f6e6e';
  var greeting = attr('data-greeting') ||
    'Ask us anything about Kavanii. Our assistant answers first, and a person from Kavanii support can take over.';
  var side = attr('data-position') === 'left' ? 'left' : 'right';
  var storeKey = 'kavanii-chat-token';
  var warning = "Please don't share patient details (names, Medicare numbers or health information) in this chat.";

  var token = null;
  var lastId = 0;
  var pollTimer = null;
  var state = null;
  var seen = {};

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

  // ---------- Elements ----------

  function el(tag, attrs, text) {
    var node = document.createElement(tag);
    if (attrs) Object.keys(attrs).forEach(function (k) { node.setAttribute(k, attrs[k]); });
    if (text !== undefined) node.textContent = text;
    return node;
  }

  function styles() { return (
    '.kvw-launch{position:fixed;right:20px;bottom:20px;z-index:2147483000;border:0;border-radius:24px;padding:12px 18px;' +
    'font:600 15px system-ui,sans-serif;color:#fff;cursor:pointer;box-shadow:0 4px 14px rgba(0,0,0,.2)}' +
    '.kvw-panel{position:fixed;right:20px;bottom:76px;z-index:2147483000;width:min(360px,calc(100vw - 32px));' +
    'height:min(540px,calc(100vh - 110px));display:flex;flex-direction:column;background:#fff;color:#1c2526;' +
    'border-radius:12px;box-shadow:0 8px 30px rgba(0,0,0,.25);font:14px/1.45 system-ui,sans-serif;overflow:hidden}' +
    '.kvw-panel[hidden]{display:none}.kvw-head{display:flex;justify-content:space-between;align-items:center;padding:12px 14px;color:#fff}' +
    '.kvw-head h2{margin:0;font-size:16px}.kvw-x{background:none;border:0;color:#fff;font-size:20px;cursor:pointer;line-height:1}' +
    '.kvw-warn{margin:0;padding:8px 14px;background:#fff4e5;color:#6b4100;font-size:13px}' +
    '.kvw-body{flex:1;overflow:auto;padding:12px 14px;display:flex;flex-direction:column;gap:8px}' +
    '.kvw-msg{max-width:85%;padding:8px 10px;border-radius:10px;white-space:pre-wrap;word-wrap:break-word}' +
    '.kvw-msg a{color:inherit;text-decoration:underline;word-break:break-all}' +
    '.kvw-msg small{display:block;font-size:11px;opacity:.75;margin-bottom:2px}' +
    '.kvw-customer{align-self:flex-end;background:#e6f2f2}.kvw-support{align-self:flex-start;background:#f1f1f1}' +
    '.kvw-system{align-self:center;background:#fdf1e8;font-size:13px;max-width:95%}' +
    '.kvw-form{display:flex;flex-direction:column;gap:8px;padding:12px 14px;border-top:1px solid #e3e3e3}' +
    '.kvw-form label{font-size:13px;font-weight:600}.kvw-form input,.kvw-form textarea{font:inherit;padding:7px 8px;border:1px solid #b9c2c3;border-radius:6px;width:100%;box-sizing:border-box}' +
    '.kvw-row{display:flex;gap:8px;flex-wrap:wrap}.kvw-btn{border:0;border-radius:6px;padding:8px 12px;font:600 14px system-ui,sans-serif;cursor:pointer;color:#fff}' +
    '.kvw-btn.kvw-plain{background:#eef0f0;color:#1c2526}.kvw-btn[disabled]{opacity:.6;cursor:default}' +
    '.kvw-err{color:#a4161a;font-size:13px;margin:0}.kvw-stars{display:flex;gap:4px}.kvw-stars button{font-size:22px;background:none;border:0;cursor:pointer;color:#c9a100}' +
    '.kvw-panel :focus-visible{outline:2px solid ' + colour + ';outline-offset:2px}'
  ).replace(/right:20px/g, side + ':20px'); }

  var launch, panel, body, footer, errorLine;

  function build() {
    var style = el('style');
    style.textContent = styles();
    document.head.appendChild(style);

    launch = el('button', { type: 'button', class: 'kvw-launch', 'aria-expanded': 'false', 'aria-controls': 'kvw-panel' }, title);
    launch.style.background = colour;
    launch.addEventListener('click', toggle);

    panel = el('section', { id: 'kvw-panel', class: 'kvw-panel', role: 'dialog', 'aria-label': title });
    panel.hidden = true;
    var head = el('div', { class: 'kvw-head' });
    head.style.background = colour;
    head.appendChild(el('h2', null, title));
    var close = el('button', { type: 'button', class: 'kvw-x', 'aria-label': 'Close the chat window' }, '×');
    close.addEventListener('click', toggle);
    head.appendChild(close);
    panel.appendChild(head);
    panel.appendChild(el('p', { class: 'kvw-warn', role: 'note' }, warning));
    body = el('div', { class: 'kvw-body', 'aria-live': 'polite', tabindex: '0', 'aria-label': 'Chat messages' });
    panel.appendChild(body);
    footer = el('div');
    panel.appendChild(footer);
    document.body.appendChild(panel);
    document.body.appendChild(launch);
  }

  function toggle() {
    var open = panel.hidden;
    panel.hidden = !open;
    launch.setAttribute('aria-expanded', open ? 'true' : 'false');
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
    footer.textContent = '';
    body.textContent = '';
    body.appendChild(el('p', null, greeting));
    var form = el('form', { class: 'kvw-form', novalidate: '' });
    var name = el('input', { id: 'kvw-name', autocomplete: 'name', maxlength: '100', required: '' });
    var email = el('input', { id: 'kvw-email', type: 'email', autocomplete: 'email', maxlength: '256', required: '' });
    var question = el('textarea', { id: 'kvw-question', rows: '3', maxlength: '2000', required: '' });
    form.appendChild(el('label', { for: 'kvw-name' }, 'Your name'));
    form.appendChild(name);
    form.appendChild(el('label', { for: 'kvw-email' }, 'Email (in case the chat drops)'));
    form.appendChild(email);
    form.appendChild(el('label', { for: 'kvw-question' }, 'Your question'));
    form.appendChild(question);
    errorLine = el('p', { class: 'kvw-err', role: 'alert' });
    form.appendChild(errorLine);
    var submit = el('button', { type: 'submit', class: 'kvw-btn' }, 'Start chat');
    submit.style.background = colour;
    form.appendChild(submit);
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      showError('');
      if (!name.value.trim() || !email.value.trim() || !question.value.trim()) {
        showError('Please fill in your name, email and question.');
        return;
      }
      submit.disabled = true;
      call('POST', '/start', { name: name.value.trim(), email: email.value.trim(), question: question.value.trim() })
        .then(function (r) {
          token = r.token;
          saveToken(token);
          body.textContent = '';
          seen = {};
          lastId = 0;
          render(r.chat);
          chatForm();
          startPolling();
        })
        .catch(function (err) { showError(err.message); })
        .then(function () { submit.disabled = false; });
    });
    footer.appendChild(form);
  }

  function chatForm() {
    footer.textContent = '';
    var form = el('form', { class: 'kvw-form' });
    var text = el('textarea', { id: 'kvw-text', rows: '2', maxlength: '2000', 'aria-label': 'Your message' });
    form.appendChild(text);
    errorLine = el('p', { class: 'kvw-err', role: 'alert' });
    form.appendChild(errorLine);
    var row = el('div', { class: 'kvw-row' });
    var send = el('button', { type: 'submit', class: 'kvw-btn' }, 'Send');
    send.style.background = colour;
    row.appendChild(send);
    var person = button('Talk to a person', false, function () {
      person.disabled = true;
      call('POST', '/person').then(render).catch(function (err) { showError(err.message); });
    });
    person.setAttribute('data-kvw-person', '');
    row.appendChild(person);
    row.appendChild(button('End chat', false, function () {
      call('POST', '/end').then(function (chat) { render(chat); }).catch(function (err) { showError(err.message); });
    }));
    form.appendChild(row);
    text.addEventListener('keydown', function (e) {
      if (e.key === 'Enter' && !e.shiftKey) {
        e.preventDefault();
        form.requestSubmit ? form.requestSubmit() : send.click();
      }
    });
    form.addEventListener('submit', function (e) {
      e.preventDefault();
      var value = text.value.trim();
      if (!value) return;
      send.disabled = true;
      showError('');
      call('POST', '/messages', { text: value })
        .then(function (r) {
          text.value = '';
          if (r.masked) showError('We removed something that looked like a Medicare number. ' + warning);
          addMessage(r.message);
          render(r.chat);
        })
        .catch(function (err) { showError(err.message); })
        .then(function () { send.disabled = false; text.focus(); });
    });
    footer.appendChild(form);
  }

  function ratingForm(chat) {
    footer.textContent = '';
    var form = el('div', { class: 'kvw-form' });
    if (chat.rating) {
      form.appendChild(el('p', null, 'Thanks for your rating (' + chat.rating + ' out of 5).'));
    } else if (chat.canRate) {
      form.appendChild(el('p', null, 'How did we do? Choose 1 to 5 stars.'));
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
    var node = el('div', { class: 'kvw-msg ' + kind });
    node.appendChild(el('small', null, m.from === 'customer' ? 'You' : m.author));
    if (m.from === 'customer') node.appendChild(document.createTextNode(m.text));
    else appendLinked(node, m.text || '');
    (m.attachments || []).forEach(function (a) {
      var link = el('button', { type: 'button', class: 'kvw-btn kvw-plain' }, a.fileName);
      link.addEventListener('click', function () { download(a); });
      node.appendChild(el('br'));
      node.appendChild(link);
    });
    body.appendChild(node);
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
      var link = el('a', { href: url, target: '_blank', rel: 'noopener noreferrer' }, url);
      node.appendChild(link);
      at = match.index + url.length;
      pattern.lastIndex = at;
    }
    if (at < text.length) node.appendChild(document.createTextNode(text.slice(at)));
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

  function render(chat) {
    if (!chat) return;
    (chat.messages || []).forEach(addMessage);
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
        if (!attr('data-position') && c.position) side = c.position === 'left' ? 'left' : 'right';
        return c.enabled !== false;
      });
  }

  function init() {
    if (!api) {
      if (window.console) console.warn('Kavanii chat widget: set data-api on the script tag.');
      return;
    }
    loadSettings().then(function (on) { if (on) show(); });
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
