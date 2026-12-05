/* ExamShield candidate client.
   Login -> My tests -> test player (header bar, question, bottom navigation bar,
   table of contents, flagging, submission page). Answers autosave to the server
   and are kept on this device while the connection is down. */

const API = '/api/candidate';
const $app = document.getElementById('app');
const $toasts = document.getElementById('toasts');
const desktop = window.webkit?.messageHandlers?.examshieldLocal;
const deviceKey = desktop ? desktop.postMessage({ operation: 'device' }).catch(() => null) : Promise.resolve(null);
const localFile = (operation, attemptId, snapshot) => desktop?.postMessage({ operation, attemptId, snapshot });

/* ------------------------------------------------------------------ helpers */
function h(tag, attrs = {}, ...kids) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v == null || v === false) continue;
    if (k === 'class') el.className = v;
    else if (k === 'html') el.innerHTML = v;
    else if (k.startsWith('on') && typeof v === 'function') el.addEventListener(k.slice(2), v);
    else el.setAttribute(k, v === true ? '' : v);
  }
  for (const kid of kids.flat()) if (kid != null && kid !== false) el.append(kid instanceof Node ? kid : document.createTextNode(String(kid)));
  return el;
}
const svg = (name) => h('span', { class: 'ic-wrap', html: ICONS[name], 'aria-hidden': 'true', style: 'display:contents' });
const ICONS = {
  shield: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M12 3 4 6v6c0 4.4 3.4 8.4 8 9 4.6-.6 8-4.6 8-9V6l-8-3z"/><path d="m8.5 12 2.5 2.5 4.5-5"/></svg>',
  clock: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/></svg>',
  bell: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 16V11a6 6 0 1 1 12 0v5l2 2H4l2-2z"/><path d="M10 20a2 2 0 0 0 4 0"/></svg>',
  more: '<svg viewBox="0 0 24 24" fill="currentColor"><circle cx="12" cy="5" r="2"/><circle cx="12" cy="12" r="2"/><circle cx="12" cy="19" r="2"/></svg>',
  flag: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M6 3h12v18l-6-4.5L6 21V3z"/></svg>',
  menu: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 6h16M4 12h16M4 18h16"/></svg>',
  info: '<svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="12" cy="12" r="9"/><path d="M12 11v6M12 7.5v.5"/></svg>',
  send: '<svg class="ic" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M21 3 3 10.5l7 2.5 2.5 7L21 3z"/><path d="m10 13 4-4"/></svg>',
  left: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="m15 5-7 7 7 7"/></svg>',
  right: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="m9 5 7 7-7 7"/></svg>',
  check: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><path d="m7.5 12.5 3 3 6-6.5"/></svg>',
  expand: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5"/></svg>',
  undo: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9 14 4 9l5-5"/><path d="M4 9h10a6 6 0 0 1 0 12h-3"/></svg>',
  redo: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="m15 14 5-5-5-5"/><path d="M20 9H10a6 6 0 0 0 0 12h3"/></svg>',
  history: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5M12 7v5l3 2"/></svg>',
  ol: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M10 6h11M10 12h11M10 18h11M4 6h1v4M4 10h2M6 18H4c0-1 2-2 2-3s-1-1.5-2-1"/></svg>',
  ul: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M9 6h12M9 12h12M9 18h12"/><circle cx="4" cy="6" r="1"/><circle cx="4" cy="12" r="1"/><circle cx="4" cy="18" r="1"/></svg>',
  clear: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 4h13M12 4 8 20M4 20l16-16"/></svg>',
  fullscreen: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" stroke-linecap="round"><rect x="3" y="4" width="18" height="14" rx="2"/><path d="M8 21h8M8 9V7h2M16 9V7h-2M8 13v2h2M16 13v2h-2"/></svg>',
};
const pad = (n) => String(n).padStart(2, '0');
const fmtClock = (ms) => { const d = new Date(ms); return pad(d.getHours()) + ':' + pad(d.getMinutes()); };
const fmtDay = (ms) => new Date(ms).toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' });
function fmtLeft(ms) {
  const s = Math.max(0, Math.ceil(ms / 1000));
  const hh = Math.floor(s / 3600), mm = Math.floor((s % 3600) / 60), ss = s % 60;
  return pad(hh) + ':' + pad(mm) + ':' + pad(ss);
}
function toast(text, kind = '', ms = 4500) {
  const t = h('div', { class: 'toast ' + kind }, text);
  $toasts.append(t);
  setTimeout(() => t.remove(), ms);
}
const store = {
  get(k, d) { try { const v = localStorage.getItem('es:' + k); return v == null ? d : JSON.parse(v); } catch { return d; } },
  set(k, v) { try { localStorage.setItem('es:' + k, JSON.stringify(v)); return true; } catch { return false; } },
  del(k) { try { localStorage.removeItem('es:' + k); } catch { /* ignore */ } },
};
async function api(method, path, body) {
  const token = await deviceKey;
  const controller = new AbortController();
  const timeout = setTimeout(() => controller.abort(), 9_000);
  try {
    const res = await fetch(API + path, {
      method, credentials: 'same-origin', cache: 'no-store', signal: controller.signal,
      headers: { 'content-type': 'application/json', 'X-ExamShield-Client': 'candidate', ...(token ? { 'X-ExamShield-Device': token } : {}) },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    let data = null; try { data = await res.json(); } catch { /* empty body */ }
    return { ok: res.ok, status: res.status, data };
  } finally { clearTimeout(timeout); }
}

function asResponses(records) {
  return Object.entries(records).map(([questionId, answer]) => ({
    questionId, selected: answer.selected || [], text: answer.text ?? null,
    flagged: !!answer.flagged, clientVersion: answer.version
  }));
}

async function recoverFinalized(attemptId) {
  if (!attemptId) return;
  const native = await localFile('read', attemptId)?.catch(() => null);
  const pending = { ...store.get('q:' + attemptId, {}) };
  for (const id of native?.pending || []) {
    const answer = native.answers?.[id];
    if (answer && (!pending[id] || pending[id].version < answer.version)) pending[id] = answer;
  }
  const responses = asResponses(pending);
  if (!responses.length) {
    if (native) void localFile('clear', attemptId)?.catch(() => {});
    return;
  }
  const saved = await api('POST', '/attempts/' + attemptId + '/recovery', { responses }).catch(() => null);
  if (saved?.ok) {
    await localFile('clear', attemptId)?.catch(() => {});
    store.del('q:' + attemptId);
    toast('Your offline work was delivered separately for staff review.', '', 8000);
  }
}
function modal(title, body, actions, { onClose } = {}) {
  const box = h('div', { class: 'modal', role: 'dialog', 'aria-modal': 'true', 'aria-label': title }, h('h2', {}, title), body, h('div', { class: 'actions' }, actions));
  const scrim = h('div', { class: 'scrim' }, box);
  const close = () => { scrim.remove(); document.removeEventListener('keydown', esc); onClose && onClose(); };
  const esc = (e) => { if (e.key === 'Escape') close(); };
  document.addEventListener('keydown', esc);
  document.body.append(scrim);
  setTimeout(() => (box.querySelector('input, .btn-primary, button') || box).focus(), 30);
  return close;
}
/* Only simple formatting survives into the editor. */
const ALLOWED = new Set(['P', 'BR', 'B', 'STRONG', 'I', 'EM', 'U', 'SUB', 'SUP', 'OL', 'UL', 'LI', 'H1', 'H2', 'H3', 'DIV', 'SPAN', 'FONT']);
function sanitize(html) {
  const doc = new DOMParser().parseFromString(html || '', 'text/html');
  for (const element of [...doc.body.querySelectorAll('*')].reverse()) {
    if (!ALLOWED.has(element.tagName)) {
      if (['SCRIPT', 'STYLE', 'TEMPLATE', 'IFRAME', 'OBJECT', 'SVG', 'MATH'].includes(element.tagName.toUpperCase())) element.remove();
      else element.replaceWith(...element.childNodes);
      continue;
    }
    for (const attribute of [...element.attributes]) {
      if (element.tagName !== 'FONT' || attribute.name !== 'size' || !/^[2-5]$/.test(attribute.value)) element.removeAttribute(attribute.name);
    }
  }
  return doc.body.innerHTML;
}
const plain = html => new DOMParser().parseFromString(html || '', 'text/html').body.textContent.trim();
const wordCount = (text) => (text.trim().match(/\S+/g) || []).length;

/* ------------------------------------------------------------------ preferences */
const prefs = store.get('prefs', { size: 'medium', contrast: 'normal', hideTime: false });
function applyPrefs() {
  const c = document.documentElement.classList;
  c.remove('text-small', 'text-large', 'text-xlarge', 'contrast-dark', 'contrast-yellow');
  if (prefs.size !== 'medium') c.add('text-' + prefs.size);
  if (prefs.contrast !== 'normal') c.add('contrast-' + prefs.contrast);
  store.set('prefs', prefs);
}
applyPrefs();

/* ------------------------------------------------------------------ routing */
let current = null;               // the active screen (has .destroy)
function go(hash) { if (location.hash !== hash) location.hash = hash; else route(); }
window.addEventListener('hashchange', route);
let routeSeq = 0;
async function route() {
  const seq = ++routeSeq;
  if (current && current.destroy) current.destroy();
  current = null;
  $app.innerHTML = '';
  const me = await api('GET', '/me').catch(() => null);
  window.__esLive = !!(me && me.ok);
  if (seq !== routeSeq) return;
  if (!me) { $app.append(h('div', { class: 'login-wrap' }, h('div', { class: 'login' }, h('p', {}, 'Cannot reach the exam server. Check your connection and reload the page.'), h('button', { class: 'btn btn-primary', onclick: () => route() }, 'Try again')))); return; }
  if (me.status === 401) { current = Login(); return; }
  if (!me.ok) { toast('Could not load your session.', 'bad'); current = Login(); return; }
  if (!me.data.identityVerified) { current = CheckIn(me.data); return; }
  const m = location.hash.match(/^#\/test\/([0-9a-f-]{36})$/);
  const res = location.hash.match(/^#\/result\/([0-9a-f-]{36})$/);
  current = m ? await Player(me.data, m[1]) : res ? await ResultPage(me.data, res[1]) : await Dashboard(me.data);
}

/* ------------------------------------------------------------------ login */
function Login() {
  const num = h('input', { class: 'input', id: 'num', autocomplete: 'username', required: true });
  const pin = h('input', { class: 'input', id: 'pin', type: 'password', autocomplete: 'current-password', required: true });
  const err = h('div', { class: 'form-error', role: 'alert' });
  const btn = h('button', { class: 'btn btn-primary', type: 'submit' }, 'Log in');
  const form = h('form', { class: 'login' },
    h('div', { class: 'brand' }, svg('shield'), 'ExamShield'),
    h('h1', {}, 'Log in to your test'),
    h('p', { class: 'lead' }, 'You’ll need a camera and microphone. A live photo of your face and a short voice check are taken before the test.'),
    h('div', { class: 'field' }, h('label', { for: 'num' }, 'Username or candidate number'), num),
    h('div', { class: 'field' }, h('label', { for: 'pin' }, 'Password or PIN'), pin),
    err, btn,
    h('small', {}, 'Staff sign in at ', h('a', { href: '/login' }, 'the staff portal'), '. ', desktop ? '' : h('a', { href: '/download/' }, 'Download the Student app'), desktop ? '' : '.'));
  form.addEventListener('submit', async (e) => {
    e.preventDefault(); err.textContent = ''; btn.disabled = true;
    try {
      const r = await api('POST', '/login', { number: num.value, pin: pin.value });
      if (r.ok) { go('#/'); return; }
      err.textContent = (r.data && r.data.error) || (r.status === 429 ? 'Too many attempts. Try again in a minute.' : 'Could not log in.');
    } catch { err.textContent = 'Cannot reach the exam server.'; }
    btn.disabled = false; pin.value = ''; pin.focus();
  });
  $app.append(h('div', { class: 'login-wrap' }, form));
  setTimeout(() => num.focus(), 30);
  return {};
}

function CheckIn(me) {
  let stream, cardImage, destroyed = false;
  const stopMedia = () => { stream?.getTracks().forEach(track => track.stop()); stream = null; };
  const panel = h('section', { class: 'login check-in' });
  $app.append(h('main', { class: 'login-wrap' }, panel));
  const acquire = async constraints => {
    if (!navigator.mediaDevices?.getUserMedia) throw new Error('Camera and microphone access requires a secure connection.');
    const acquired = await navigator.mediaDevices.getUserMedia(constraints);
    if (destroyed) { acquired.getTracks().forEach(track => track.stop()); throw new Error(); }
    stream = acquired;
    return acquired;
  };
  const screen = (step, title, copy, ...controls) => {
    panel.replaceChildren(
      h('div', { class: 'brand' }, svg('shield'), 'ExamShield'),
      h('p', { class: 'hint' }, me.name + ' · Step ' + step + ' of 3'),
      h('h1', {}, title), h('p', { class: 'lead' }, copy), ...controls,
      h('button', { class: 'btn', onclick: logout }, 'Log out'));
  };

  function cardStep() {
    const video = h('video', { class: 'card-preview', autoplay: true, muted: true, playsinline: true, hidden: true, 'aria-label': 'Live camera preview' });
    video.muted = true;
    const status = h('p', { class: 'form-error', role: 'status' });
    const button = h('button', { class: 'btn btn-primary' }, 'Enable camera');
    button.onclick = async () => {
      status.textContent = '';
      if (!stream) {
        button.disabled = true;
        try {
          video.srcObject = await acquire({ video: { width: { ideal: 1280 }, facingMode: 'user' }, audio: false });
          video.hidden = false;
          await video.play();
          button.textContent = 'Take photo';
        } catch {
          stopMedia();
          status.textContent = 'Camera unavailable. Allow access in your device or browser settings, then retry.';
        } finally { button.disabled = false; }
        return;
      }
      if (!video.videoWidth) { status.textContent = 'Wait for the camera preview, then try again.'; return; }
      const canvas = h('canvas', { width: Math.min(1280, video.videoWidth) });
      canvas.height = Math.round(video.videoHeight * canvas.width / video.videoWidth);
      canvas.getContext('2d').drawImage(video, 0, 0, canvas.width, canvas.height);
      cardImage = canvas.toDataURL('image/jpeg', 0.82);
      if (desktop && /ExamShieldStudent\/1\.[3-9]\b/.test(navigator.userAgent)) {
        button.disabled = true;
        const faces = await desktop.postMessage({ operation: 'faceCount', photo: cardImage }).catch(() => null);
        if (destroyed) return;
        button.disabled = false;
        if (faces !== 1) {
          cardImage = null;
          status.textContent = faces === null ? 'Could not check the photo. Please try again.' : 'Position one face in good light and take the photo again.';
          return;
        }
      }
      {   // a real, lit, in-focus camera picture: not blank, black, covered or a flat colour
        const px = canvas.getContext('2d').getImageData(0, 0, canvas.width, canvas.height).data;
        let sum = 0, sq = 0, n = 0;
        for (let i = 0; i < px.length; i += 16) { const l = 0.299 * px[i] + 0.587 * px[i + 1] + 0.114 * px[i + 2]; sum += l; sq += l * l; n++; }
        const mean = sum / n, sd = Math.sqrt(Math.max(0, sq / n - mean * mean));
        if (mean < 35 || mean > 235 || sd < 18) {
          cardImage = null;
          status.textContent = mean < 35 ? 'The picture is too dark. Turn on a light and face the camera.' : mean > 235 ? 'The picture is too bright. Move away from direct light.' : 'The camera picture is blank or covered. Show your face clearly.';
          return;
        }
      }
      if (!(desktop && /ExamShieldStudent\/1\.[3-9]\b/.test(navigator.userAgent)) && 'FaceDetector' in window) {
        try {   // browsers that ship the Shape Detection API: require exactly one face
          const faces = await new window.FaceDetector({ fastMode: true, maxDetectedFaces: 3 }).detect(canvas);
          if (destroyed) return;
          if (faces.length !== 1) { cardImage = null; status.textContent = 'Position one face in good light and take the photo again.'; return; }
        } catch { /* detector unavailable: the invigilator still reviews the photo */ }
      }
      stopMedia();
      video.srcObject = null;
      const image = h('img', { class: 'card-preview', src: cardImage, alt: 'Captured face photo preview' });
      screen(2, 'Confirm your photo', 'Make sure your whole face is visible and well lit.', image,
        h('button', { class: 'btn btn-primary', onclick: voiceStep }, 'Use this photo'),
        h('button', { class: 'btn', onclick: cardStep }, 'Retake photo'));
    };
    cardImage = null;
    screen(2, 'Take a live photo of your face', 'Look at the camera in a well-lit room. The server keeps a fingerprint of the photo for this check, not the image itself.', video, status, button);
  }

  function voiceStep() {
    const { minRms, minActiveMs, windowMs } = me.microphoneCheck;
    const status = h('p', { class: 'hint', role: 'status' });
    const meter = h('meter', { min: '0', max: '1', value: '0', 'aria-label': 'Microphone level' });
    const button = h('button', { class: 'btn btn-primary' }, 'Check microphone');
    button.onclick = async () => {
      button.disabled = true;
      status.textContent = 'Starting the microphone…';
      let context;
      let timeout;
      try {
        context = new (window.AudioContext || window.webkitAudioContext)();
        const started = context.resume();
        const audio = await acquire({
          audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: true },
          video: false
        });
        const lowCut = context.createBiquadFilter();
        lowCut.type = 'highpass';
        lowCut.frequency.value = 110;
        const analyser = context.createAnalyser();
        analyser.fftSize = 4096;
        context.createMediaStreamSource(audio).connect(lowCut).connect(analyser);
        const muted = context.createGain();
        muted.gain.value = 0;
        analyser.connect(muted).connect(context.destination);
        await Promise.race([
          started,
          new Promise((_, reject) => { timeout = setTimeout(() => reject(new Error('Audio engine unavailable')), 6000); })
        ]);
        const values = new Float32Array(analyser.fftSize);
        const sampleMs = 50;
        const maxSampleMs = Math.min(sampleMs, analyser.fftSize / context.sampleRate * 1000);
        let lastSample = performance.now();
        const deadline = lastSample + windowMs;
        let peak = 0, activeMs = 0;
        status.textContent = 'Speak now. Say a short sentence at your usual volume and pace.';
        while (!destroyed && lastSample < deadline && activeMs < minActiveMs) {
          await new Promise(resolve => setTimeout(resolve, sampleMs));
          const sampledAt = Math.min(performance.now(), deadline);
          analyser.getFloatTimeDomainData(values);
          const rms = Math.sqrt(values.reduce((sum, value) => sum + value * value, 0) / values.length);
          meter.value = Math.min(1, Math.sqrt(rms / 0.04));
          peak = Math.max(peak, rms);
          if (rms >= minRms) activeMs += Math.min(sampledAt - lastSample, maxSampleMs);
          lastSample = sampledAt;
        }
        stopMedia();
        if (destroyed) return;
        if (activeMs < minActiveMs) { status.textContent = 'The microphone picked up too little sound. Try again and say a short sentence at your usual pace.'; return; }
        status.textContent = 'Saving your check-in…';
        const result = await api('POST', '/identity', { cardImage, voicePeak: peak, voiceDurationMs: Math.round(activeMs) });
        if (result.ok) { cardImage = null; go('#/'); return; }
        status.textContent = result.data?.error || 'Could not save your check-in. Try again.';
      } catch {
        if (!destroyed) status.textContent = 'Could not complete the check. Confirm microphone permission and your internet connection, then retry.';
      } finally {
        clearTimeout(timeout);
        stopMedia();
        if (context) context.close().catch(() => {});
        meter.value = 0;
        button.disabled = false;
      }
    };
    screen(3, 'Check your microphone', 'Speak a few words in any language at your usual volume and pace. Only sound-level measurements are sent.', meter, status, button,
      h('button', { class: 'btn', onclick: () => { if (!button.disabled) cardStep(); } }, 'Back to photo'));
  }
  cardStep();
  return { destroy() { destroyed = true; stopMedia(); cardImage = null; } };
}

async function logout() { window.__esLive = false; await api('POST', '/logout').catch(() => {}); try { window.webkit.messageHandlers.examshield.postMessage({ logout: true }); } catch { /* not in the desktop app */ } if (location.hash && location.hash !== '#') location.hash = ''; else route(); }

function changePassword() {
  const field = (label, mode) => {
    const input = h('input', { class: 'input', type: 'password', autocomplete: mode, maxlength: '256' });
    return { input, label: h('label', { class: 'field' }, label, input) };
  };
  const current = field('Current password', 'current-password');
  const next = field('New password', 'new-password');
  const repeat = field('Repeat new password', 'new-password');
  const feedback = h('p', { class: 'form-error', role: 'alert' });
  const save = h('button', { class: 'btn btn-primary', onclick: async () => {
    if (next.input.value !== repeat.input.value) { feedback.textContent = 'The new passwords do not match.'; return; }
    save.disabled = true;
    const result = await api('POST', '/password', { current: current.input.value, newPassword: next.input.value }).catch(() => null);
    if (result?.ok) { close(); toast('Password updated. Sign in again.'); route(); return; }
    feedback.textContent = result?.data?.error || 'Could not change your password. Try again.';
    save.disabled = false;
  } }, 'Save password');
  const close = modal('Change password', h('div', {}, h('p', {}, 'Use at least 16 characters for the new password.'), current.label, next.label, repeat.label, feedback),
    [h('button', { class: 'btn', onclick: () => close() }, 'Cancel'), save]);
}

/* ------------------------------------------------------------------ dashboard */
const STATE_LABEL = { locked: 'Locked', open: 'Open', inprogress: 'In progress', submitted: 'Submitted', upcoming: 'Not open yet', closed: 'Closed', missed: 'Closed' };
const resultPercent = (score, total) => total > 0 ? Math.round(10000 * score / total) / 100 : 0;
async function Dashboard(me) {
  let offset = 0, tests = [], tick, poll, cancelWait, disposed = false;
  const banner = store.get('banner', null); store.del('banner');
  const list = h('div', {}, h('div', { class: 'spinner' }));
  const top = h('header', { class: 'topbar' },
    h('div', { class: 'who' }, h('span', { class: 'brand' }, svg('shield'), 'ExamShield')),
    h('div', { class: 'title' }, ''),
    h('div', { class: 'right' }, h('span', { class: 'save-state' }, me.name + ' · ' + me.number), h('button', { class: 'btn', onclick: changePassword }, 'Change password'), h('button', { class: 'btn', onclick: logout }, 'Log out')));
  const page = h('main', { class: 'dash' }, h('div', { class: 'dash-inner' },
    banner ? h('div', { class: 'banner ok', role: 'status' }, svg('check'), h('div', {}, h('b', {}, banner.title), h('div', {}, banner.body))) : null,
    h('h1', {}, 'My tests'), h('p', { class: 'sub' }, 'Tests you are registered for. A test can be started when it opens.'), list));
  $app.append(top, page);

  const now = () => Date.now() + offset;
  const load = async () => {
    const r = await api('GET', '/tests').catch(() => null);
    if (!r) { toast('Cannot reach the exam server', 'bad'); return; }
    if (disposed) return;
    if (r.status === 401 || r.status === 428) { route(); return; }
    if (!r.ok) { toast('Could not load your tests.', 'bad'); return; }
    offset = r.data.serverNowMs - Date.now();
    tests = r.data.tests; render();
    for (const test of tests) {
      if (test.receiptCode && ['closed', 'submitted'].includes(test.state)) void recoverFinalized(test.attemptId);
    }
  };
  const start = async (t) => {
    const begin = async (code) => {
      const r = await api('POST', '/tests/' + t.examId + '/start', { accessCode: code || null, requestAgain: Boolean(code) }).catch(() => null);
      if (!r) return 'Cannot reach the exam server. Try again.';
      if (r.status === 202 || r.status === 423) { cancelWait?.(); cancelWait = waitForApproval(t, code, r.status === 202); return true; }
      if (r.ok) { go('#/test/' + r.data.attemptId); return true; }
      return (r.data && r.data.error) || 'Could not start the test.';
    };
    if (t.state === 'open') {
      const input = h('input', { class: 'input', autocomplete: 'off', 'aria-label': 'Test code' });
      const err = h('div', { class: 'form-error', role: 'alert' });
      const ok = h('button', { class: 'btn btn-primary' }, 'Request permission to start');
      const close = modal('Enter the test code', h('div', {}, h('p', {}, 'The invigilator will give you a code to start ' + t.title + '.'), input, h('div', { style: 'height:10px' }), err),
        [h('button', { class: 'btn', onclick: () => close() }, 'Cancel'), ok]);
      const submit = async () => { ok.disabled = true; const res = await begin(input.value); if (res === true) close(); else { err.textContent = res; ok.disabled = false; input.select(); } };
      ok.addEventListener('click', submit);
      input.addEventListener('keydown', (e) => { if (e.key === 'Enter' && !ok.disabled) submit(); });
      return;
    }
    const res = await begin(); if (res !== true) toast(res, 'bad');
  };
  const card = (t) => {
    const when = h('div', { class: 'when' });
    const actions = h('div', { class: 'actions' }, when);
    const upd = () => {
      const left = t.startsAtMs - now();
      if (t.state === 'upcoming') { when.textContent = left > 0 ? 'Opens in ' + fmtLeft(left) : 'Opening…'; if (left <= 0) load(); }
      else if (t.state === 'submitted') when.textContent = 'Submitted · final';
      else if (['open', 'inprogress', 'locked'].includes(t.state)) when.textContent = 'Closes ' + fmtClock(t.deadlineMs) + ' · ' + fmtLeft(t.deadlineMs - now()) + ' left';
      else when.textContent = 'Closed ' + fmtDay(t.deadlineMs) + ' ' + fmtClock(t.deadlineMs);
    };
    t._upd = upd; upd();
    if (t.state === 'open') actions.prepend(h('button', { class: 'btn btn-primary', onclick: () => start(t) }, 'Select test'));
    if (t.state === 'inprogress') actions.prepend(h('button', { class: 'btn btn-primary', onclick: () => start(t) }, 'Continue test'));
    if (t.state === 'locked') actions.prepend(h('button', { class: 'btn', onclick: () => start(t) }, 'Check again'));
    if (t.resultsReleased) actions.prepend(h('button', { class: 'btn btn-primary', onclick: () => go('#/result/' + t.attemptId) }, 'View result'));
    if (t.receiptCode) actions.prepend(h('button', { class: 'btn', onclick: () => showReceipt(t.attemptId) }, 'Submission receipt'));
    if (t.state === 'submitted' && !t.resultsReleased) {
      actions.prepend(h('button', { class: 'btn', onclick: async event => {
        const button = event.currentTarget;
        button.disabled = true;
        const result = await api('POST', '/tests/' + t.examId + '/reopen').catch(() => null);
        if (result?.ok) { button.textContent = 'Reopen requested'; toast('Your request was sent to the invigilator.'); }
        else { button.disabled = false; toast(result?.data?.error || 'Could not send the reopen request.', 'bad'); }
      } }, 'Request to reopen'));
    }
    if (t.state === 'upcoming') actions.prepend(h('button', { class: 'btn', disabled: true }, 'Start test'));
    const meta = h('div', { class: 'meta' },
      t.code ? h('span', {}, t.code) : null, h('span', {}, fmtDay(t.startsAtMs) + ', ' + fmtClock(t.startsAtMs) + '–' + fmtClock(t.deadlineMs)),
      h('span', {}, t.durationMinutes + ' min' + (t.extraMinutes ? ' + ' + t.extraMinutes + ' min extra time' : '')),
      h('span', {}, t.questionCount + ' questions'));
    const extra = t.state === 'submitted' || (t.state === 'closed' && t.submittedMs)
      ? h('div', { class: 'receipt' }, 'Submitted ' + fmtDay(t.submittedMs) + ' ' + fmtClock(t.submittedMs) + ' · Receipt ' + t.receiptCode)
      : null;
    const result = t.resultsReleased && t.score != null
      ? h('div', { class: 'receipt' }, h('b', {}, 'Result: ' + t.score + ' / ' + t.totalMarks + ' · ' + resultPercent(t.score, t.totalMarks) + '%'))
      : t.receiptCode ? h('div', { class: 'receipt' }, 'Result awaiting release') : null;
    const lockedNote = t.state === 'locked' ? h('div', { class: 'receipt', style: 'color:var(--bad)' }, 'This test is locked because you logged out or opened it somewhere else. Ask the invigilator to let you continue.') : null;
    return h('article', { class: 'test-card' }, h('div', {}, h('h3', {}, t.title, h('span', { class: 'status ' + t.state }, STATE_LABEL[t.state])), meta, extra, result, lockedNote), actions);
  };
  const render = () => {
    list.innerHTML = '';
    const groups = [['Active tests', (t) => ['open', 'inprogress', 'locked'].includes(t.state)], ['Upcoming', (t) => t.state === 'upcoming'], ['Released results', (t) => t.resultsReleased], ['Past attempts and closed tests', (t) => !t.resultsReleased && ['submitted', 'closed', 'missed'].includes(t.state)]];
    let any = false;
    groups.forEach(([label, f]) => {
      const items = tests.filter(f); if (!items.length) return; any = true;
      list.append(h('h2', {}, label), ...items.map(card));
    });
    if (!any) list.append(h('div', { class: 'empty' }, 'You are not registered for any tests.'));
  };
  await load();
  if (!disposed && banner?.receiptAttemptId) void showReceipt(banner.receiptAttemptId);
  tick = setInterval(() => tests.forEach((t) => t._upd && t._upd()), 1000);
  poll = setInterval(load, 20000);
  return { reload: load, destroy() { disposed = true; clearInterval(tick); clearInterval(poll); cancelWait?.(); } };
}

/* ------------------------------------------------------------------ locked test: wait for approval */
function waitForApproval(t, code, newStart) {
  const status = h('p', { class: 'hint' }, 'Checking every few seconds…');
  const box = h('div', { class: 'lock', role: 'alertdialog', 'aria-modal': 'true' }, h('div', { class: 'box' },
    h('span', { html: ICONS.shield }), h('h2', {}, 'Waiting for the invigilator'),
    h('p', {}, newStart ? 'Your request for ' + t.title + ' was sent. Wait for the invigilator. The test opens after approval.' :
      t.title + ' is locked. Ask the invigilator to let you continue. Your saved answers are safe, and the time keeps running.'),
    status, h('button', { class: 'btn', onclick: () => stop() }, 'Back to My tests')));
  document.body.append(box);
  let stopped = false, checking = false;
  const poll = setInterval(async () => {
    if (checking) return;
    checking = true;
    const r = await api('POST', '/tests/' + t.examId + '/start', { accessCode: code || null }).catch(() => null);
    checking = false;
    if (stopped) return;
    if (r?.status === 200) { stop(); go('#/test/' + r.data.attemptId); }
    else if (r && ![202, 423].includes(r.status)) { status.textContent = r.data?.rejected ? 'Start request declined. ' + r.data.error : r.data?.error || 'The test can no longer be continued.'; clearInterval(poll); }
    else if (!r) status.textContent = 'Connection lost. Retrying…';
    else status.textContent = 'Waiting for approval…';
  }, 3000);
  const stop = () => { stopped = true; clearInterval(poll); box.remove(); };
  return stop;
}

async function showReceipt(id) {
  const response = await api('GET', '/attempts/' + id + '/receipt').catch(() => null);
  if (!response?.ok) { toast('The receipt is not available yet. Try again from My tests.', 'bad'); return; }
  const receipt = response.data;
  const attempted = receipt.questions.filter(question => question.answered).length;
  const body = h('div', {},
    h('p', {}, receipt.title + ' · Receipt ' + receipt.code + ' · ' + fmtClock(receipt.submittedMs)),
    h('p', {}, attempted + ' of ' + receipt.questions.length + ' questions attempted'),
    h('ul', { class: 'receipt-questions' }, receipt.questions.map(question => h('li', {},
      'Question ' + question.number + ' · ' + (question.answered ? 'Attempted' : 'Not attempted') + (question.bookmarked ? ' · Bookmarked' : '')))));
  const close = modal('Test submitted', body, [h('button', { class: 'btn btn-primary', onclick: () => close() }, 'Done')]);
}

/* ------------------------------------------------------------------ released result */
async function ResultPage(me, attemptId) {
  const r = await api('GET', '/attempts/' + attemptId + '/result').catch(() => null);
  const top = h('header', { class: 'topbar' },
    h('div', { class: 'who' }, h('span', { class: 'brand' }, svg('shield'), 'ExamShield')), h('div', { class: 'title' }, ''),
    h('div', { class: 'right' }, h('span', { class: 'save-state' }, me.name + ' · ' + me.number), h('button', { class: 'btn', onclick: () => go('#/') }, 'My tests')));
  const inner = h('div', { class: 'dash-inner' });
  $app.append(top, h('main', { class: 'dash' }, inner));
  if (!r || !r.ok) { inner.append(h('div', { class: 'empty' }, 'The result for this test is not available yet.')); return {}; }
  const R = r.data;
  const pct = resultPercent(R.score, R.total);
  inner.append(
    h('h1', {}, R.title),
    h('p', { class: 'sub' }, R.code + (R.submittedMs ? ' · submitted ' + fmtDay(R.submittedMs) + ' ' + fmtClock(R.submittedMs) : '') + (R.receiptCode ? ' · receipt ' + R.receiptCode : '')),
    h('div', { class: 'result-total' }, h('div', {}, h('span', {}, 'Your score'), h('b', {}, String(R.score) + ' / ' + R.total)), h('div', { class: 'result-bar', 'aria-hidden': 'true' }, h('i', { style: 'width:' + pct + '%' })), h('span', { class: 'pct', 'aria-label': 'Percentage' }, pct + '%')),
    h('h2', {}, 'Question-by-question marks'),
    ...R.items.map((it) => {
      const full = it.awarded >= it.marks, none = it.awarded <= 0;
      return h('section', { class: 'result-item' },
        h('div', { class: 'ri-head' }, h('h3', {}, 'Question ' + it.number), h('span', { class: 'ri-score ' + (full ? 'full' : none ? 'none' : 'part') }, it.awarded + ' / ' + it.marks)),
        h('p', { class: 'stem' }, it.stem),
        !it.lines && ['SingleChoice', 'MultipleChoice', 'TrueFalse'].includes(it.type)
          ? h('div', { class: 'ri-compare one' },
              h('div', { class: 'ri-col ' + (full ? 'ok' : none ? 'bad' : '') }, h('span', {}, 'Your answer · ' + (full ? 'marked correct ✓' : none ? 'marked incorrect ✗' : 'partly correct')), h('div', {}, it.yourAnswer || h('i', { class: 'hint' }, 'No answer'))))
          : it.lines && it.lines.length
            ? h('div', { class: 'ri-lines' },
                h('div', { class: 'ri-lines-head' }, h('span', {}, 'Your answer'), h('span', {}, 'Examiner feedback')),
                ...it.lines.map((ln) => h('div', { class: 'ri-line ' + (ln.kind || '') },
                  h('div', { class: 'ri-line-text' }, ln.text),
                  h('div', { class: 'ri-line-note' }, ln.kind ? (ln.kind === 'correct' ? '✓ ' : ln.kind === 'wrong' ? '✗ ' : '') + (ln.comment || (ln.kind === 'correct' ? 'Correct' : ln.kind === 'wrong' ? 'Incorrect' : '')) : 'No comment'))))
            : h('div', { class: 'ri-row' }, h('span', {}, 'Your answer'), h('div', {}, it.yourAnswer || h('i', { class: 'hint' }, 'No answer'))),
        it.comment ? h('div', { class: 'ri-row' }, h('span', {}, 'Overall comment'), h('div', {}, it.comment)) : null);
    }));
  return {};
}

/* ------------------------------------------------------------------ test player */
async function Player(me, attemptId) {
  $app.append(h('div', { class: 'spinner' }));
  const r = await api('GET', '/attempts/' + attemptId).catch(() => null);
  $app.innerHTML = '';
  if (r && r.status === 423) { toast('This test is locked. Ask the invigilator to let you continue.', 'bad', 8000); go('#/'); return {}; }
  if (!r || !r.ok) { toast('That test could not be opened.', 'bad'); go('#/'); return {}; }
  const V = r.data;
  if (V.status !== 'inprogress') { go('#/'); return {}; }
  let managed = false;
  if (desktop) {
    try { managed = (await desktop.postMessage({ operation: 'assessment' })) === 'managed'; }
    catch {
      toast('macOS could not start the required assessment session. Ask the invigilator for help.', 'bad', 10000);
      go('#/');
      return {};
    }
  }

  const QKEY = 'q:' + attemptId;
  const Q = V.questions;
  const N = Q.length;
  let offset = V.serverNowMs - Date.now();
  let deadline = V.deadlineMs;
  let idx = store.get('pos:' + attemptId, -1);
  if (idx > N) idx = -1;
  let maxVisited = Math.max(idx, store.get('max:' + attemptId, -1));
  const resp = {};
  V.responses.forEach((x) => { resp[x.questionId] = { selected: x.selected, text: x.text, flagged: x.flagged, version: x.clientVersion ?? x.updatedMs }; });
  // unsent edits from an earlier page load (offline) win if newer
  const pending = store.get(QKEY, {});
  const native = await localFile('read', attemptId)?.catch(() => null);
  for (const id of native?.pending || []) {
    const answer = native.answers?.[id];
    if (answer && (!pending[id] || pending[id].version < answer.version)) pending[id] = answer;
  }
  const questionIds = new Set(Q.map(q => q.id));
  const dirty = new Set();
  Object.entries(pending).forEach(([qid, answer]) => {
    if (!questionIds.has(qid) || (resp[qid] && answer.version <= resp[qid].version)) return;
    resp[qid] = answer;
    dirty.add(qid);
  });
  let inflight = false, online = navigator.onLine, retryMs = 2000, saveTimer = null, finished = false, expired = false;
  let msgs = [], unread = 0, lastMsgMs = store.get('msg:' + attemptId, 0), events = [];
  const warned = new Set();
  const internalClip = { text: '' };

  /* ---- header ---- */
  const conn = h('span', { class: 'conn', title: 'Connection' });
  const saveState = h('span', { class: 'save-state', 'aria-live': 'polite' });
  const tLeft = h('span', { class: 't' });
  const timer = h('button', { class: 'timer' + (prefs.hideTime ? ' hidden-time' : ''), title: 'Show or hide the time', 'aria-label': 'Time left' }, svg('clock'), tLeft);
  timer.addEventListener('click', () => { prefs.hideTime = !prefs.hideTime; applyPrefs(); timer.classList.toggle('hidden-time', prefs.hideTime); });
  const badge = h('span', { class: 'badge', hidden: true });
  const bell = h('button', { class: 'icon-btn', 'aria-label': 'Messages' }, svg('bell'), badge);
  const moreBtn = h('button', { class: 'icon-btn', 'aria-label': 'Options', 'aria-haspopup': 'true' }, svg('more'));
  const top = h('header', { class: 'topbar' },
    h('div', { class: 'who' }, conn, h('span', {}, 'Candidate ' + V.candidateNumber)),
    h('div', { class: 'title' }, V.title),
    h('div', { class: 'right' }, saveState, timer, bell, moreBtn));

  /* ---- options menu ---- */
  let menu = null;
  const closeMenu = () => { if (menu) { menu.remove(); menu = null; } };
  const seg = (label, key, values) => [h('div', { class: 'label' }, label), h('div', { class: 'seg' }, values.map(([v, t]) => {
    const b = h('button', { 'aria-pressed': String(prefs[key] === v) }, t);
    b.addEventListener('click', () => { prefs[key] = v; applyPrefs(); closeMenu(); });
    return b;
  }))];
  moreBtn.addEventListener('click', (e) => {
    e.stopPropagation();
    if (menu) { closeMenu(); return; }
    menu = h('div', { class: 'menu', role: 'menu' },
      h('button', { role: 'menuitem', onclick: () => { closeMenu(); show(N); } }, 'Go to submission page'),
      h('button', { role: 'menuitem', onclick: () => { closeMenu(); toggleToc(true); } }, 'Table of contents'),
      h('button', { role: 'menuitem', onclick: () => {
        closeMenu();
        log('assistance', 'Candidate asked to speak with the invigilator.');
        void heartbeat();
        toast('Help request queued for the invigilator.');
      } }, 'Ask the invigilator for help'),
      h('hr'),
      ...seg('Text size', 'size', [['small', 'Small'], ['medium', 'Medium'], ['large', 'Large'], ['xlarge', 'X-large']]),
      ...seg('Contrast', 'contrast', [['normal', 'Normal'], ['dark', 'White on black'], ['yellow', 'Yellow on black']]),
      h('hr'),
      h('button', { role: 'menuitem', onclick: () => { closeMenu(); leave(); } }, 'Back to My tests'));
    document.body.append(menu);
  });
  document.addEventListener('click', closeMenu);

  /* ---- main + nav ---- */
  const main = h('main', { class: 'player-main', id: 'main', tabindex: '-1' });
  const cells = h('div', { class: 'cells', role: 'navigation', 'aria-label': 'Questions' });
  const prev = h('button', { 'aria-label': 'Previous' }, svg('left'));
  const next = h('button', { 'aria-label': 'Next' }, svg('right'));
  const tocBtn = h('button', { class: 'side-btn', 'aria-label': 'Table of contents', 'aria-expanded': 'false' }, svg('menu'));
  const nav = h('nav', { class: 'navbar' }, tocBtn, cells, h('div', { class: 'arrows' }, prev, next));
  const toc = h('aside', { class: 'toc', 'aria-label': 'Table of contents' });
  $app.append(top, main, toc, nav);

  const isAnswered = (q) => {
    const a = resp[q.id]; if (!a) return false;
    if (['SingleChoice', 'MultipleChoice', 'TrueFalse'].includes(q.type)) return (a.selected || []).length > 0;
    return plain(a.text).length > 0;
  };
  const canGo = (i) => V.allowBackNavigation || i >= idx || i === N;
  const firstWords = (q) => plain(q.stem).split(/\s+/).slice(0, 9).join(' ') + (plain(q.stem).split(/\s+/).length > 9 ? '…' : '');

  function renderNav() {
    cells.innerHTML = '';
    const info = h('button', { class: 'cell info' + (idx === -1 ? ' current' : ''), 'aria-label': 'Introduction', disabled: !canGo(-1) }, svg('info'));
    info.addEventListener('click', () => show(-1));
    cells.append(info);
    Q.forEach((q, i) => {
      const a = resp[q.id];
      const c = h('button', { class: 'cell' + (isAnswered(q) ? ' answered' : '') + (i === idx ? ' current' : ''), 'aria-label': 'Question ' + (i + 1) + (isAnswered(q) ? ', answered' : ', not answered') + (a && a.flagged ? ', flagged' : ''), 'aria-current': i === idx ? 'step' : null, disabled: !canGo(i) },
        a && a.flagged ? h('span', { class: 'flag' }, svg('flag')) : null, String(i + 1));
      c.addEventListener('click', () => show(i));
      cells.append(c);
    });
    const sub = h('button', { class: 'cell sub' + (idx === N ? ' current' : ''), 'aria-label': 'Submission page' }, svg('send'));
    sub.addEventListener('click', () => show(N));
    cells.append(sub);
    prev.disabled = idx <= -1 || !V.allowBackNavigation;
    next.disabled = idx >= N;
    const cur = cells.querySelector('.current'); if (cur) cur.scrollIntoView({ block: 'nearest', inline: 'nearest' });
    renderToc();
  }
  function renderToc() {
    toc.innerHTML = '';
    toc.append(h('h2', {}, V.title));
    const intro = h('button', { class: idx === -1 ? 'current' : '' }, h('span', { class: 'n' }, 'i'), h('span', { class: 't' }, 'Introduction'), h('span'));
    intro.addEventListener('click', () => { show(-1); toggleToc(false); });
    toc.append(intro);
    Q.forEach((q, i) => {
      const a = resp[q.id];
      const b = h('button', { class: i === idx ? 'current' : '', disabled: !canGo(i) }, h('span', { class: 'n' + (isAnswered(q) ? ' done' : '') }, String(i + 1)), h('span', { class: 't' }, firstWords(q)), a && a.flagged ? svg('flag') : h('span'));
      b.addEventListener('click', () => { show(i); toggleToc(false); });
      toc.append(b);
    });
    const s = h('button', { class: idx === N ? 'current' : '' }, h('span', { class: 'n' }, '✓'), h('span', { class: 't' }, 'Submit'), h('span'));
    s.addEventListener('click', () => { show(N); toggleToc(false); });
    toc.append(s);
  }
  function toggleToc(open) {
    const o = open ?? !toc.classList.contains('open');
    toc.classList.toggle('open', o); tocBtn.setAttribute('aria-expanded', String(o));
  }
  tocBtn.addEventListener('click', (e) => { e.stopPropagation(); toggleToc(); });
  prev.addEventListener('click', () => show(idx - 1));
  next.addEventListener('click', () => show(idx + 1));

  /* ---- answering ---- */
  function setAnswer(q, patch) {
    if (finished || expired) return;
    const a = resp[q.id] || { selected: [], text: null, flagged: false, version: 0 };
    resp[q.id] = { ...a, ...patch, version: Math.max(Date.now() + offset, (a.version || 0) + 1) };
    dirty.add(q.id); persist();
    clearTimeout(saveTimer); saveTimer = setTimeout(flush, patch.text !== undefined ? 900 : 250);
    setSaveState(); renderNavLight();
  }
  // a cheaper nav refresh while typing
  let navT; const renderNavLight = () => { clearTimeout(navT); navT = setTimeout(renderNav, 250); };
  let diskReady = false, storageOK = true, backupQueue = Promise.resolve();
  function persist() {
    const out = {};
    dirty.forEach(id => { out[id] = resp[id]; });
    storageOK = store.set(QKEY, out);
    if (desktop) {
      const snapshot = { format: 1, attemptId, savedAt: new Date().toISOString(), answers: { ...resp }, pending: [...dirty] };
      backupQueue = backupQueue.then(async () => {
        diskReady = await localFile('write', attemptId, snapshot).catch(() => false);
        setSaveState();
      });
    }
  }
  function setSaveState() {
    const state = !online ? 'offline' : dirty.size || inflight ? 'saving' : 'saved';
    conn.className = 'conn ' + (state === 'saved' ? '' : state);
    top.classList.toggle('offline', !online);
    const local = diskReady ? 'JSON copy on this Mac' : storageOK ? 'Device copy' : 'Local copy unavailable';
    saveState.textContent = state === 'offline' ? 'Offline · ' + local
      : state === 'saving' ? local + ' · syncing…' : 'Saved to server' + (diskReady ? ' · JSON copy on this Mac' : '');
  }
  async function flush() {
    if (inflight || !dirty.size || finished) { setSaveState(); return; }
    inflight = true; setSaveState();
    const batch = asResponses(Object.fromEntries([...dirty].slice(0, 80).map(id => [id, resp[id]])));
    try {
      const res = await api('PUT', '/attempts/' + attemptId + '/responses', { responses: batch });
      if (res.ok) {
        const saved = new Set(res.data.saved);
        batch.forEach(b => { if (saved.has(b.questionId) && resp[b.questionId].version === b.clientVersion) dirty.delete(b.questionId); });
        persist(); online = true; retryMs = 2000;
        if (dirty.size) setTimeout(flush, 200);
      } else if (res.status === 409) { await recoverFinalized(attemptId); closedByServer(res.data && res.data.error); }
      else if (res.status === 423) { lockedByServer(); }
      else if (res.status === 401) { toast('You were logged out. Log in again to continue; your answers are kept on this device.', 'bad', 8000); route(); }
      else throw new Error('save failed');
    } catch {
      if (online) { online = false; events.push({ type: 'offline', detail: 'Answers could not be saved; kept on the device.', atMs: Date.now() + offset }); }
      setTimeout(flush, retryMs); retryMs = Math.min(15000, retryMs * 1.6);
    }
    inflight = false; setSaveState();
  }
  const onOnline = () => { online = true; flush(); setSaveState(); };
  const onOffline = () => { online = false; setSaveState(); };
  window.addEventListener('online', onOnline);
  window.addEventListener('offline', onOffline);

  /* ---- pages ---- */
  function show(i) {
    if (finished || expired || i < -1 || i > N || !canGo(i)) return;
    if (current && current._editorCleanup) current._editorCleanup();
    idx = i; maxVisited = Math.max(maxVisited, i);
    store.set('pos:' + attemptId, idx); store.set('max:' + attemptId, maxVisited);
    main.innerHTML = '';
    main.scrollTop = 0;
    const page = h('div', { class: 'page' });
    if (i === -1) page.append(...introPage());
    else if (i === N) page.append(...submitPage());
    else page.append(...questionPage(Q[i]));
    main.append(page);
    renderNav();
    main.focus({ preventScroll: true });
  }

  function introPage() {
    const marks = Q.reduce((s, q) => s + q.marks, 0);
    return [h('div', { class: 'intro' },
      h('h1', {}, V.title),
      h('div', { class: 'facts' }, h('span', {}, 'Code ', h('b', {}, V.code)), h('span', {}, h('b', {}, String(N)), ' questions'), h('span', {}, h('b', {}, String(marks)), ' points'),
        h('span', {}, 'Closes at ', h('b', {}, fmtClock(deadline)))),
      h('h2', {}, 'Instructions'),
      h('p', { class: 'instructions' }, V.instructions),
      h('p', { class: 'instructions' }, V.allowBackNavigation
        ? 'Use the numbers in the bar at the bottom, or the arrows, to move between questions.' + (V.allowFlagging ? ' Use Bookmark below a question to mark it for review.' : '')
        : 'In this test you can only move forward. You cannot go back to a question once you have left it.'),
      h('div', { style: 'margin-top:28px' }, h('button', { class: 'btn btn-primary', onclick: () => show(0) }, 'Start', svg('right'))))];
  }

  function questionPage(q) {
    const a = resp[q.id] || {};
    const flag = V.allowFlagging ? h('button', { class: 'flag-btn', 'aria-pressed': String(!!a.flagged), title: 'Bookmark for review' }, svg('flag'), a.flagged ? 'Bookmarked' : 'Bookmark') : null;
    if (flag) flag.addEventListener('click', () => {
      const on = !(resp[q.id] && resp[q.id].flagged);
      setAnswer(q, { flagged: on });
      flag.setAttribute('aria-pressed', String(on)); flag.lastChild.textContent = on ? 'Bookmarked' : 'Bookmark';
    });
    const head = h('div', { class: 'q-head' }, h('h1', {}, 'Question ' + q.number, h('span', { class: 'pts' }, '(' + q.marks + (q.marks === 1 ? ' point)' : ' points)'))));
    const stem = h('div', { class: 'stem question-stem' }, q.stem);
    return [head, stem, answerArea(q, a), flag ? h('div', { class: 'question-footer' }, flag) : null].filter(Boolean);
  }

  function answerArea(q, a) {
    if (q.type === 'SingleChoice' || q.type === 'TrueFalse' || q.type === 'MultipleChoice') {
      const multi = q.type === 'MultipleChoice';
      const set = h('fieldset', { class: 'choices' }, h('legend', { class: 'prompt' }, multi ? 'Select one or more alternatives:' : 'Select one alternative:'));
      q.options.forEach((o, k) => {
        const checked = (a.selected || []).includes(o.id);
        const input = h('input', { type: multi ? 'checkbox' : 'radio', name: 'q-' + q.id, value: o.id, checked });
        const row = h('label', { class: 'choice' + (checked ? ' on' : '') }, input, h('span', { class: 'letter' }, String.fromCharCode(65 + k)), h('span', {}, o.text));
        input.addEventListener('change', () => {
          const sel = [...set.querySelectorAll('input')].filter((x) => x.checked).map((x) => x.value);
          set.querySelectorAll('.choice').forEach((r) => r.classList.toggle('on', r.querySelector('input').checked));
          setAnswer(q, { selected: sel });
        });
        set.append(row);
      });
      return set;
    }
    if (q.type === 'Numeric') {
      const input = h('input', { class: 'input num-input', inputmode: 'decimal', autocomplete: 'off', value: a.text || '', 'aria-label': 'Your answer' });
      const hint = h('div', { class: 'hint' }, 'Enter a number. Use a point for decimals, for example 3.5');
      input.addEventListener('input', () => {
        const v = input.value.trim(); const okNum = v === '' || /^-?\d+([.,]\d+)?$/.test(v);
        hint.className = 'hint' + (okNum ? '' : ' bad'); hint.textContent = okNum ? 'Enter a number. Use a point for decimals, for example 3.5' : 'This is not a number.';
        setAnswer(q, { text: v });
      });
      return h('div', {}, h('p', { class: 'prompt' }, 'Your answer:'), input, hint);
    }
    return essayEditor(q, a);
  }

  /* ---- essay editor: toolbar, word count, backup snapshots, full screen ---- */
  function essayEditor(q, a) {
    const area = h('div', { class: 'ed-area' + (q.type === 'ShortAnswer' ? ' ed-short' : ''), contenteditable: 'true', role: 'textbox', 'aria-multiline': 'true', 'aria-label': 'Your answer', spellcheck: 'true', 'data-placeholder': 'Write your answer here' });
    if (q.type === 'ShortAnswer' && !/^<(p|div|b|strong|font|i|em|u|sub|sup|span|ol|ul|h[1-3]|br)\b/i.test(a.text || '')) area.textContent = a.text || '';
    else area.innerHTML = sanitize(a.text || '');
    const words = h('span', {}, 'Words: 0');
    const updWords = () => { words.textContent = 'Words: ' + wordCount(area.innerText || ''); };
    updWords();
    const ed = h('div', { class: 'editor' });
    const tb = h('div', { class: 'toolbar', role: 'toolbar', 'aria-label': 'Text formatting' });
    const cmd = (c, v = null) => { area.focus(); document.execCommand(c, false, v); onEdit(); syncTb(); };
    const btn = (label, icon, c, title) => { const b = h('button', { type: 'button', title, 'aria-label': title, 'data-cmd': c || '' }, icon ? svg(icon) : label); b.addEventListener('mousedown', (e) => e.preventDefault()); return b; };
    const fmt = h('select', { 'aria-label': 'Paragraph format' }, ['Normal', 'Heading 1', 'Heading 2', 'Heading 3'].map((t, i) => h('option', { value: i ? 'h' + i : 'p' }, t)));
    fmt.addEventListener('change', () => cmd('formatBlock', fmt.value));
    const size = h('select', { 'aria-label': 'Answer text size' }, ['Small', 'Normal size', 'Large', 'Extra large'].map((label, i) => h('option', { value: i + 2, selected: i === 1 }, label)));
    let sizeSelection;
    size.addEventListener('mousedown', () => { const selection = getSelection(); sizeSelection = selection.rangeCount && area.contains(selection.anchorNode) ? selection.getRangeAt(0).cloneRange() : null; });
    size.addEventListener('change', () => {
      area.focus();
      if (sizeSelection) { const selection = getSelection(); selection.removeAllRanges(); selection.addRange(sizeSelection); }
      sizeSelection = null;
      cmd('styleWithCSS', false);
      cmd('fontSize', size.value);
    });
    const parts = [fmt, size, h('span', { class: 'sep' })];
    [['B', 'bold', 'Bold (Ctrl+B)'], ['I', 'italic', 'Italic (Ctrl+I)'], ['U', 'underline', 'Underline (Ctrl+U)']].forEach(([l, c, t]) => { const b = btn(l, null, c, t); b.style.fontWeight = c === 'bold' ? '700' : ''; b.style.fontStyle = c === 'italic' ? 'italic' : ''; b.style.textDecoration = c === 'underline' ? 'underline' : ''; b.addEventListener('click', () => cmd(c)); parts.push(b); });
    const sub = btn('x₂', null, 'subscript', 'Subscript'); sub.addEventListener('click', () => cmd('subscript'));
    const sup = btn('x²', null, 'superscript', 'Superscript'); sup.addEventListener('click', () => cmd('superscript'));
    const rf = btn('', 'clear', '', 'Remove format'); rf.addEventListener('click', () => { cmd('removeFormat'); cmd('formatBlock', 'p'); });
    parts.push(sub, sup, rf, h('span', { class: 'sep' }));
    const un = btn('', 'undo', '', 'Undo (Ctrl+Z)'); un.addEventListener('click', () => cmd('undo'));
    const re = btn('', 'redo', '', 'Redo (Ctrl+Y)'); re.addEventListener('click', () => cmd('redo'));
    const snapBtn = btn('', 'history', '', 'Temporary backup snapshots');
    parts.push(un, re, snapBtn, h('span', { class: 'sep' }));
    const ol = btn('', 'ol', 'insertOrderedList', 'Numbered list'); ol.addEventListener('click', () => cmd('insertOrderedList'));
    const ul = btn('', 'ul', 'insertUnorderedList', 'Bulleted list'); ul.addEventListener('click', () => cmd('insertUnorderedList'));
    const om = btn('Ω', null, '', 'Special characters');
    parts.push(ol, ul, om, h('span', { class: 'sep' }));
    const fs = btn('', 'expand', '', 'Full screen editor'); fs.addEventListener('click', () => { ed.classList.toggle('full'); area.focus(); });
    parts.push(fs);
    tb.append(...parts);
    let pop = null;
    const closePop = () => { if (pop) { pop.remove(); pop = null; } };
    const CHARS = 'αβγδεθλμπσΣΩωφ∞≈≠≤≥±×÷√∑∫∂∆∇→←↔⇒⇔∈∉⊂⊆∪∩∀∃¬∧∨°′″△□○◇∠⊥∥€£¥§©®™½¼¾²³'.split('');
    om.addEventListener('click', (e) => {
      e.stopPropagation(); if (pop) { closePop(); return; }
      pop = h('div', { class: 'pop chars', style: 'left:' + om.offsetLeft + 'px' }, CHARS.map((c) => { const b = h('button', { type: 'button', title: c }, c); b.addEventListener('mousedown', (ev) => ev.preventDefault()); b.addEventListener('click', () => { cmd('insertText', c); closePop(); }); return b; }));
      tb.append(pop);
    });
    snapBtn.addEventListener('click', async (e) => {
      e.stopPropagation(); if (pop) { closePop(); return; }
      pop = h('div', { class: 'pop snaps', style: 'left:' + snapBtn.offsetLeft + 'px' }, h('div', { class: 'spinner', style: 'margin:10px auto' }));
      tb.append(pop);
      const res = await api('GET', '/attempts/' + attemptId + '/snapshots/' + q.id).catch(() => null);
      if (!pop) return;
      pop.innerHTML = '';
      const list = res && res.ok ? res.data : [];
      pop.append(h('p', { class: 'hint', style: 'margin:0 0 6px' }, 'A backup of this answer is kept every 15 minutes. Choose one to restore it.'));
      if (!list.length) pop.append(h('p', { class: 'hint' }, 'No snapshots yet.'));
      list.forEach((s) => {
        const b = h('button', { type: 'button' }, fmtClock(s.atMs) + ' · ' + wordCount(plain(s.text)) + ' words', h('small', {}, plain(s.text).slice(0, 80) || '(empty)'));
        b.addEventListener('click', () => {
          closePop();
          const close = modal('Restore this snapshot?', h('p', {}, 'Your current answer will be replaced by the version from ' + fmtClock(s.atMs) + '.'),
            [h('button', { class: 'btn', onclick: () => close() }, 'Cancel'), h('button', { class: 'btn btn-primary', onclick: () => { area.innerHTML = sanitize(s.text); onEdit(); close(); } }, 'Restore')]);
        });
        pop.append(b);
      });
    });
    document.addEventListener('click', closePop);
    const syncTb = () => {
      tb.querySelectorAll('[data-cmd]').forEach((b) => { const c = b.dataset.cmd; if (c) { try { b.classList.toggle('on', document.queryCommandState(c)); } catch { /* ignore */ } } });
      try { const v = (document.queryCommandValue('formatBlock') || 'p').toLowerCase(); fmt.value = ['h1', 'h2', 'h3'].includes(v) ? v : 'p'; } catch { /* ignore */ }
    };
    const onEdit = () => { updWords(); setAnswer(q, { text: '<div>' + sanitize(area.innerHTML) + '</div>' }); };
    area.addEventListener('input', onEdit);
    area.addEventListener('keyup', syncTb); area.addEventListener('mouseup', syncTb);
    const spelling = window.webkit?.messageHandlers?.examshieldSpelling;
    if (spelling && document.caretRangeFromPoint) {
      area.addEventListener('click', async event => {
        if (finished || expired || !getSelection().isCollapsed) return;
        const caret = document.caretRangeFromPoint(event.clientX, event.clientY);
        const node = caret?.startContainer;
        if (!node || node.nodeType !== Node.TEXT_NODE || !area.contains(node)) return;
        const original = node.data;
        const match = Array.from(original.matchAll(/\p{L}[\p{L}\p{M}'’]*/gu))
          .find(word => caret.startOffset >= word.index && caret.startOffset < word.index + word[0].length);
        if (!match) return;
        const word = match[0];
        const guesses = await spelling.postMessage(word).catch(() => []);
        if (!guesses.length || !area.contains(node) || node.data !== original || !ed.isConnected || finished || expired) return;
        closePop();
        pop = h('div', { class: 'pop spelling', 'aria-label': 'Spelling suggestions' }, guesses.slice(0, 3).map(guess =>
          h('button', { type: 'button', onclick: () => {
            if (node.data !== original || !area.contains(node)) { closePop(); return; }
            const range = document.createRange();
            range.setStart(node, match.index);
            range.setEnd(node, match.index + word.length);
            area.focus();
            const selection = getSelection();
            selection.removeAllRanges();
            selection.addRange(range);
            cmd('insertText', guess);
            closePop();
          } }, guess)));
        tb.append(pop);
      });
    }
    // 15-minute backup snapshots while this answer is open
    let lastSnap = a.text || '';
    const snapTimer = setInterval(() => {
      const t = sanitize(area.innerHTML);
      if (t !== lastSnap && plain(t)) { lastSnap = t; api('POST', '/attempts/' + attemptId + '/snapshots', { questionId: q.id, text: t }).catch(() => {}); }
    }, 15 * 60 * 1000);
    if (current) current._editorCleanup = () => { clearInterval(snapTimer); document.removeEventListener('click', closePop); };
    ed.append(tb, area, h('div', { class: 'ed-foot' }, words, h('span', {}, 'Answers save automatically')));
    return ed;
  }

  /* ---- submission page ---- */
  function submitPage() {
    const notAttempted = Q.filter((q) => !isAnswered(q));
    const flagged = Q.filter((q) => resp[q.id] && resp[q.id].flagged);
    let tab = 'all';
    const list = h('ul', { class: 'q-list' });
    const tabs = h('div', { class: 'tabs', role: 'tablist' });
    const draw = () => {
      tabs.innerHTML = '';
      [['all', 'All questions (' + N + ')'], ['not', 'Not attempted (' + notAttempted.length + ')'], ['flag', 'Flagged (' + flagged.length + ')']].forEach(([k, t]) => {
        if (k === 'flag' && !V.allowFlagging) return;
        const b = h('button', { role: 'tab', 'aria-selected': String(tab === k) }, t);
        b.addEventListener('click', () => { tab = k; draw(); });
        tabs.append(b);
      });
      list.innerHTML = '';
      const items = tab === 'all' ? Q : tab === 'not' ? notAttempted : flagged;
      if (!items.length) list.append(h('li', { class: 'hint', style: 'padding:14px 6px' }, tab === 'not' ? 'Every question has an answer.' : 'No flagged questions.'));
      items.forEach((q) => {
        const b = h('button', { disabled: !canGo(Q.indexOf(q)) }, h('span', { class: 'n' }, String(q.number)), h('span', { class: 't' }, firstWords(q)),
          h('span', { class: 's' + (isAnswered(q) ? ' done' : '') }, isAnswered(q) ? 'Answered' : 'Not attempted'), h('span', { class: 'f' }, resp[q.id] && resp[q.id].flagged ? svg('flag') : ''));
        b.addEventListener('click', () => show(Q.indexOf(q)));
        list.append(h('li', {}, b));
      });
    };
    draw();
    const submitBtn = h('button', { class: 'btn btn-primary' }, svg('send'), 'Submit test');
    submitBtn.addEventListener('click', () => confirmSubmit(notAttempted.length));
    return [
      h('div', { class: 'submit-top' },
        h('div', {}, h('p', { class: 'big' }, 'When the test closes, your answers will be ', h('b', {}, 'automatically submitted.')),
          h('p', { class: 'hint' }, notAttempted.length ? 'You have ' + notAttempted.length + ' unattempted question' + (notAttempted.length === 1 ? '' : 's') + '.' : 'You have answered every question.'),
          h('p', { class: 'hint' }, 'Submitting is final: after you submit you cannot change your answers or return to the test.')),
        submitBtn),
      tabs, list];
  }

  async function confirmSubmit(unattempted) {
    const go2 = h('button', { class: 'btn btn-primary' }, 'Submit');
    const close = modal('Submit your answers?',
      h('div', {}, unattempted ? h('p', {}, h('b', {}, 'You have ' + unattempted + ' unattempted question' + (unattempted === 1 ? '' : 's') + '.')) : null,
        h('p', {}, 'Your answers will be submitted and the test will close. You cannot return to it or change your answers afterwards.')),
      [h('button', { class: 'btn', onclick: () => close() }, 'Cancel'), go2]);
    go2.addEventListener('click', async () => {
      go2.disabled = true; go2.textContent = 'Submitting…';
      clearTimeout(saveTimer);
      while (inflight && !expired && !finished) await new Promise(resolve => setTimeout(resolve, 100));
      await flush();
      if (expired || finished) { close(); return; }
      if (dirty.size) { close(); toast('Some answers are not saved yet because the connection is down. Try again when you are back online.', 'bad', 8000); return; }
      const res = await api('POST', '/attempts/' + attemptId + '/submit').catch(() => null);
      close();
      if (!res || !res.ok) { toast('Could not submit. Check the connection and try again.', 'bad'); return; }
      done({ title: 'Your answers have been submitted', body: V.title + ' · receipt ' + res.data.receiptCode + ' · ' + fmtClock(res.data.submittedMs) + '.' });
    });
  }

  function done(banner) {
    finished = true;
    if (!dirty.size) {
      store.del(QKEY);
      void backupQueue.then(() => localFile('clear', attemptId)?.catch(() => {}));
    }
    if (banner) store.set('banner', { ...banner, receiptAttemptId: attemptId });
    if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    go('#/');
  }
  function leave() { flush(); if (document.fullscreenElement) document.exitFullscreen().catch(() => {}); finished = true; go('#/'); }
  function lockedByServer() {
    if (finished) return;
    finished = true;
    lockScreen('Your test is locked', 'You logged out or opened this test somewhere else. Your saved answers are safe. Ask the invigilator to let you continue.', 'Go to My tests', () => go('#/'));
  }
  function closedByServer(reason) {
    if (finished) return;
    finished = true;
    main.replaceChildren();
    lockScreen('Your test has been submitted', reason || 'Your saved answers have been submitted.', 'View submission receipt', () =>
      done({ title: 'Your answers have been submitted', body: V.title }));
  }

  /* ---- timer, heartbeat, messages ---- */
  function lockScreen(title, text, button, action) {
    const old = document.querySelector('.lock'); if (old) old.remove();
    const btn = h('button', { class: 'btn btn-primary' }, button);
    const el = h('div', { class: 'lock', role: 'alertdialog', 'aria-modal': 'true' }, h('div', { class: 'box' }, h('span', { html: ICONS.shield }), h('h2', {}, title), h('p', {}, text), btn));
    btn.addEventListener('click', () => { el.remove(); action(); });
    document.body.append(el);
    setTimeout(() => btn.focus(), 30);
    return el;
  }
  const tick = setInterval(() => {
    const left = deadline - (Date.now() + offset);
    tLeft.textContent = fmtLeft(left);
    timer.classList.toggle('low', left < 5 * 60000);
    timer.setAttribute('aria-label', 'Time left ' + fmtLeft(left));
    [[15, '15 minutes left'], [5, '5 minutes left. Remember to check your answers.'], [1, '1 minute left']].forEach(([m, t]) => {
      if (left <= m * 60000 && left > (m * 60000 - 15000) && !warned.has(m)) { warned.add(m); toast(t, 'warn', 8000); }
    });
    if (left <= 0 && !finished) {
      if (expired) return;
      expired = true;
      document.querySelectorAll('.scrim').forEach(element => element.remove());
      main.replaceChildren();
      nav.hidden = true;
      main.inert = true;
      flush();
      lockScreen('Time is up', 'The test has closed. The server will submit your saved answers automatically.', 'Go to My tests', () => go('#/'));
    }
  }, 250);

  async function heartbeat() {
    const sending = events.splice(0, events.length);
    const res = await api('POST', '/attempts/' + attemptId + '/heartbeat', { events: sending, sinceMs: lastMsgMs }).catch(() => null);
    if (res && res.status === 423) { lockedByServer(); return; }
    if (!res || !res.ok) { if (res && res.status === 401) route(); else { events.unshift(...sending); online = false; setSaveState(); } return; }
    if (!online) { online = true; events.push({ type: 'online', detail: 'Connection restored.', atMs: Date.now() + offset }); flush(); }
    offset = res.data.serverNowMs - Date.now();
    if (res.data.deadlineMs !== deadline) {
      if (res.data.deadlineMs > deadline) toast('Your time has been extended. The test now closes at ' + fmtClock(res.data.deadlineMs) + '.', '', 8000);
      deadline = res.data.deadlineMs;
    }
    if (res.data.status !== 'inprogress') { await recoverFinalized(attemptId); closedByServer('Your test was submitted.'); return; }
    if (res.data.messages.length) {
      msgs.push(...res.data.messages); unread += res.data.messages.length;
      lastMsgMs = res.data.messages[res.data.messages.length - 1].atMs; store.set('msg:' + attemptId, lastMsgMs);
      badge.hidden = false; badge.textContent = String(unread);
      const m = res.data.messages[res.data.messages.length - 1];
      modal('Message from the invigilator', h('div', {}, h('p', { style: 'white-space:pre-wrap;color:var(--ink)' }, m.body), h('small', { class: 'hint' }, m.author + ' · ' + fmtClock(m.atMs))),
        [h('button', { class: 'btn btn-primary', onclick: (e) => e.target.closest('.scrim').remove() }, 'OK')]);
    }
    setSaveState();
  }
  bell.addEventListener('click', () => {
    unread = 0; badge.hidden = true;
    modal('Messages', h('div', { class: 'msg-list' }, msgs.length ? [...msgs].reverse().map((m) => h('div', { class: 'msg' }, h('div', { style: 'white-space:pre-wrap' }, m.body), h('small', {}, m.author + ' · ' + fmtClock(m.atMs)))) : h('p', {}, 'No messages from the invigilator.')),
      [h('button', { class: 'btn btn-primary', onclick: (e) => e.target.closest('.scrim').remove() }, 'Close')]);
  });
  const hb = setInterval(heartbeat, 10000);
  heartbeat();

  /* ---- exam security: full screen, focus, clipboard, shortcuts ---- */
  let lastLogged = {};
  const log = (type, detail) => {
    const t = Date.now();
    if (lastLogged[type] && t - lastLogged[type] < 3000) return;
    lastLogged[type] = t;
    events.push({ type, detail, atMs: t + offset });
  };
  let fsLock = null;
  const needFs = () => V.requireFullscreen && !managed && !finished && !document.fullscreenElement && document.fullscreenEnabled !== false;
  function askFullscreen(first) {
    if (fsLock) return;
    fsLock = lockScreen(first ? 'This test runs in full screen' : 'You left full screen',
      first ? 'The test opens in full screen. Leaving full screen or switching to another window is recorded and reported to the invigilator.'
        : 'Leaving full screen has been recorded. Return to full screen to continue your test.',
      first ? 'Enter full screen and start' : 'Return to full screen',
      async () => { fsLock = null; try { await document.documentElement.requestFullscreen({ navigationUI: 'hide' }); } catch { toast('Your browser blocked full screen. Press F11 or allow full screen.', 'bad'); } });
  }
  const onFs = () => { if (needFs()) { log('fullscreen-exit', 'Candidate left full screen.'); askFullscreen(false); } };
  const onVis = () => { if (document.hidden && !finished) log('tab-hidden', 'The test page was hidden (another tab or window, or minimised).'); };
  const onBlur = () => { if (!finished && !document.hidden) log('focus-lost', 'The test window lost focus.'); };
  const onCopy = (e) => {
    if (!V.blockClipboard) return;
    const inEditor = e.target.closest && e.target.closest('.ed-area, .short-input, .num-input');
    if (inEditor) { internalClip.text = String(window.getSelection() || ''); return; }
    e.preventDefault(); log('clipboard', 'Copying from the question text is blocked.'); toast('Copying is not allowed in this test.', 'warn', 2500);
  };
  const onPaste = (e) => {
    if (!V.blockClipboard) return;
    const text = (e.clipboardData && e.clipboardData.getData('text/plain')) || '';
    if (text && text === internalClip.text) return;                       // moving your own text is fine
    e.preventDefault(); log('clipboard', 'Pasting text from outside the test is blocked.'); toast('Pasting from outside the test is not allowed.', 'warn', 2500);
  };
  const onMenu = (e) => { if (!e.target.closest('.ed-area, .short-input, .num-input, input')) { e.preventDefault(); log('context-menu', 'Right-click menu blocked.'); } };
  const onKey = (e) => {
    const k = e.key.toLowerCase();
    if (e.key === 'F12' || ((e.ctrlKey || e.metaKey) && e.shiftKey && ['i', 'j', 'c'].includes(k)) || ((e.ctrlKey || e.metaKey) && ['u', 'p', 's'].includes(k) && !e.target.closest('.ed-area'))) {
      e.preventDefault(); log('devtools-key', 'Blocked shortcut: ' + (e.ctrlKey ? 'Ctrl+' : e.metaKey ? 'Cmd+' : '') + (e.shiftKey ? 'Shift+' : '') + e.key);
    }
    if (e.key === 'Escape') { toggleToc(false); closeMenu(); }
  };
  const onUnload = (e) => { if (dirty.size && !finished) { e.preventDefault(); e.returnValue = ''; } };
  document.addEventListener('fullscreenchange', onFs);
  document.addEventListener('visibilitychange', onVis);
  window.addEventListener('blur', onBlur);
  document.addEventListener('copy', onCopy); document.addEventListener('cut', onCopy);
  document.addEventListener('paste', onPaste, true);
  document.addEventListener('contextmenu', onMenu);
  document.addEventListener('keydown', onKey);
  window.addEventListener('beforeunload', onUnload);
  const onAssessmentInterruption = () => {
    persist();
    log('focus-lost', 'macOS interrupted the managed assessment session.');
    void heartbeat();
    finished = true;
    main.replaceChildren();
    nav.hidden = true;
    lockScreen('Assessment session interrupted', 'Your local work is saved. Return to your tests and check with the invigilator before continuing.', 'Go to My tests', () => go('#/'));
  };
  window.addEventListener('examshield-assessment-interrupted', onAssessmentInterruption);

  /* ---- microphone: sustained noise or speech during the test is reported to the invigilator ---- */
  let micStop = () => {};
  (async () => {
    if (!navigator.mediaDevices?.getUserMedia) return;
    let stream;
    try { stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false } }); }
    catch { log('mic-unavailable', 'The microphone could not be used during the test.'); return; }
    if (finished) { stream.getTracks().forEach((t) => t.stop()); return; }
    const ctx = new (window.AudioContext || window.webkitAudioContext)();
    const analyser = ctx.createAnalyser(); analyser.fftSize = 1024;
    ctx.createMediaStreamSource(stream).connect(analyser);
    const buf = new Float32Array(analyser.fftSize);
    let loudSince = 0, lastReport = 0, peak = 0;
    const NOISE_RMS = 0.06, NOISE_MS = 4000, QUIET_BETWEEN_MS = 30000;
    const timer = setInterval(() => {
      if (finished) { micStop(); return; }
      analyser.getFloatTimeDomainData(buf);
      let sum = 0; for (const v of buf) sum += v * v;
      const rms = Math.sqrt(sum / buf.length);
      const t = Date.now();
      if (rms >= NOISE_RMS) { loudSince ||= t; peak = Math.max(peak, rms); }
      else { loudSince = 0; peak = 0; }
      if (loudSince && t - loudSince >= NOISE_MS && t - lastReport >= QUIET_BETWEEN_MS) {
        lastReport = t;
        events.push({ type: 'noise', detail: 'Sustained noise or speech near the computer for ' + Math.round((t - loudSince) / 1000) + ' s (level ' + peak.toFixed(2) + ').', atMs: t + offset });
        loudSince = t;
      }
    }, 250);
    stream.getAudioTracks()[0]?.addEventListener('ended', () => { log('mic-unavailable', 'The microphone stopped during the test.'); });
    micStop = () => { clearInterval(timer); stream.getTracks().forEach((t) => t.stop()); ctx.close().catch(() => {}); micStop = () => {}; };
    if (finished) micStop();
  })();

  const self = {
    destroy() {
      micStop(); clearInterval(tick); clearInterval(hb); clearTimeout(saveTimer);
      if (self._editorCleanup) self._editorCleanup();
      document.removeEventListener('fullscreenchange', onFs); document.removeEventListener('visibilitychange', onVis);
      window.removeEventListener('blur', onBlur); document.removeEventListener('copy', onCopy); document.removeEventListener('cut', onCopy);
      window.removeEventListener('online', onOnline); window.removeEventListener('offline', onOffline);
      window.removeEventListener('examshield-assessment-interrupted', onAssessmentInterruption);
      document.removeEventListener('paste', onPaste, true); document.removeEventListener('contextmenu', onMenu);
      document.removeEventListener('keydown', onKey); window.removeEventListener('beforeunload', onUnload); document.removeEventListener('click', closeMenu);
      closeMenu(); document.querySelectorAll('.lock, .scrim').forEach((x) => x.remove());
    },
  };
  current = self;                      // so the editor can register its cleanup
  show(idx);
  setSaveState();
  if (dirty.size) flush();
  if (needFs()) askFullscreen(true);
  return self;
}

route();

/* ---- Live view: an invigilator or administrator can watch this camera and hear this microphone ----
   The student agreed to camera and microphone checks when signing in. A red badge is shown whenever someone is watching. */
(() => {
  const ICE = { iceServers: [{ urls: 'stun:stun.l.google.com:19302' }] };
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const active = new Set();
  let wait = 4000;
  async function respond(sid, viewer) {
    let stream;
    try { stream = await navigator.mediaDevices.getUserMedia({ video: true, audio: true }); }
    catch { await api('POST', '/live/' + sid + '/signal', { type: 'decline' }); return; }
    const pc = new RTCPeerConnection(ICE);
    stream.getTracks().forEach((t) => pc.addTrack(t, stream));
    pc.onicecandidate = (e) => { if (e.candidate) api('POST', '/live/' + sid + '/signal', { type: 'ice', data: JSON.stringify(e.candidate) }).catch(() => {}); };
    await pc.setLocalDescription(await pc.createOffer());
    await api('POST', '/live/' + sid + '/signal', { type: 'offer', data: JSON.stringify(pc.localDescription) });
    const badge = document.createElement('div');
    badge.className = 'live-badge';
    badge.textContent = '● Live proctoring: ' + viewer + ' is watching';
    badge.style.cssText = 'position:fixed;z-index:99999;left:16px;bottom:16px;padding:6px 12px;border-radius:999px;background:#b91c1c;color:#fff;font:600 12px system-ui';
    document.body.appendChild(badge);
    let since = 0, remote = false; const started = Date.now();
    try {
      while (Date.now() - started < 4 * 3600_000) {
        const st = await api('GET', '/live/' + sid + '?since=' + since).catch(() => null);
        if (!st || !st.ok || st.data.ended) break;
        if (st.data.answer && !remote) { remote = true; await pc.setRemoteDescription(JSON.parse(st.data.answer)); }
        if (remote) for (const c of st.data.ice) { try { await pc.addIceCandidate(JSON.parse(c)); } catch { /* late */ } }
        since = st.data.next;
        if (pc.connectionState === 'failed' || (!remote && Date.now() - started > 60000)) break;
        await sleep(1000);
      }
    } finally { stream.getTracks().forEach((t) => t.stop()); try { pc.close(); } catch { /* closed */ } badge.remove(); }
  }
  async function poll() {
    let next = wait;
    if (!window.__esLive) { setTimeout(poll, 3000); return; }
    try {
      const r = await api('GET', '/live/inbox');
      if (r.status === 401) next = 15000;
      else if (r.ok) { next = 4000; for (const s of r.data || []) if (!active.has(s.sessionId)) { active.add(s.sessionId); respond(s.sessionId, s.viewer).finally(() => active.delete(s.sessionId)); } }
    } catch { next = 8000; }
    wait = next; setTimeout(poll, next);
  }
  setTimeout(poll, 2500);
})();
