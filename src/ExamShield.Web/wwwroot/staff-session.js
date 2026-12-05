async function staffRequest(path, data) {
    return fetch('/api/staff/' + path, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-ExamShield-Client': 'staff' },
        body: JSON.stringify(data)
    });
}

window.examShieldDownloadWorkbook = function (base64) {
    const bytes = Uint8Array.from(atob(base64), value => value.charCodeAt(0));
    const url = URL.createObjectURL(new Blob([bytes], { type: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'ExamShield account login.xlsx';
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
};

document.addEventListener('submit', async event => {
    const form = event.target;
    if (form.id !== 'staff-sign-in') return;
    event.preventDefault();
    const button = form.querySelector('button[type=submit]');
    const error = form.querySelector('[role=alert]');
    button.disabled = true;
    error.textContent = '';
    try {
        const response = await staffRequest('login', Object.fromEntries(new FormData(form)));
        if (response.ok) {
            location.assign((await response.json()).home);
            return;
        }
        const body = await response.json().catch(() => ({}));
        error.textContent = body.error || (response.status === 429 ? 'Too many attempts. Try again in a minute.' : 'Sign-in failed.');
    } catch {
        error.textContent = 'Could not reach the server.';
    } finally {
        button.disabled = false;
    }
});

document.addEventListener('click', async event => {
    const button = event.target.closest('[data-staff-logout]');
    if (!button) return;
    button.disabled = true;
    try {
        const response = await staffRequest('logout', {});
        if (!response.ok && response.status !== 401) throw new Error();
        location.assign('/login');
    } catch {
        button.disabled = false;
        alert('Could not sign out. Check your connection and retry.');
    }
});

// The page is first drawn as plain HTML and then replaced when the live connection starts.
// Anything typed in that short window would disappear, so remember it and put it back.
(() => {
    const typed = {};
    let focused = null;
    document.addEventListener('input', event => {
        const field = event.target;
        if (field?.form?.id === 'staff-sign-in') typed[field.name] = field.value;
    });
    document.addEventListener('focusin', event => {
        if (event.target?.form?.id === 'staff-sign-in') focused = event.target.name;
    });
    new MutationObserver(() => {
        const form = document.getElementById('staff-sign-in');
        if (!form) return;
        for (const [name, value] of Object.entries(typed)) {
            const field = form.elements[name];
            if (field && !field.value && value) field.value = value;
        }
        if (focused && form.elements[focused] && document.activeElement !== form.elements[focused] && (!document.activeElement || document.activeElement === document.body))
            form.elements[focused].focus();
    }).observe(document.documentElement, { childList: true, subtree: true });
})();

/* ---- Live camera and microphone view (WebRTC; the server only relays the handshake) ---- */
(function () {
    const ICE = { iceServers: [{ urls: 'stun:stun.l.google.com:19302' }] };
    const call = async (method, path, body) => {
        const res = await fetch('/api/staff/live' + path, {
            method, credentials: 'same-origin', cache: 'no-store',
            headers: { 'Content-Type': 'application/json', 'X-ExamShield-Client': 'staff' },
            body: body === undefined ? undefined : JSON.stringify(body)
        });
        let data = null; try { data = await res.json(); } catch { /* empty */ }
        return { ok: res.ok, status: res.status, data };
    };
    const sleep = ms => new Promise(r => setTimeout(r, ms));

    /* viewer */
    let viewer = null;
    window.examShieldLive = {
        async start(kind, targetId, videoId, statusId) {
            this.stop();
            const video = document.getElementById(videoId), status = document.getElementById(statusId);
            const say = t => { if (status) status.textContent = t; };
            const req = await call('POST', '/request', { kind, targetId });
            if (!req.ok) { say(req.status === 403 ? 'You do not have access to view this person.' : 'Could not start the live view.'); return false; }
            const sid = req.data.sessionId;
            const pc = new RTCPeerConnection(ICE);
            const me = viewer = { sid, pc, stopped: false };
            pc.addTransceiver('video', { direction: 'recvonly' });
            pc.addTransceiver('audio', { direction: 'recvonly' });
            const stream = new MediaStream();
            pc.ontrack = e => { stream.addTrack(e.track); if (video) { video.srcObject = stream; video.play?.().catch(() => { }); } };
            pc.onicecandidate = e => { if (e.candidate) call('POST', `/${sid}/signal`, { type: 'ice', as: 'viewer', data: JSON.stringify(e.candidate) }); };
            pc.onconnectionstatechange = () => { if (pc.connectionState === 'connected') say('Live'); if (pc.connectionState === 'failed') say('Could not connect (network blocked). Try again.'); };
            say('Asking the device to share its camera and microphone…');
            let since = 0, answered = false;
            const started = Date.now();
            while (!me.stopped) {
                const st = await call('GET', `/${sid}?role=viewer&since=${since}`);
                if (!st.ok) { say('The live view ended.'); break; }
                const d = st.data;
                if (d.declined) { say('The person declined or has no camera available.'); break; }
                if (d.ended) { say('The live view ended.'); break; }
                if (d.offer && !answered) {
                    answered = true;
                    await pc.setRemoteDescription(JSON.parse(d.offer));
                    const answer = await pc.createAnswer();
                    await pc.setLocalDescription(answer);
                    await call('POST', `/${sid}/signal`, { type: 'answer', as: 'viewer', data: JSON.stringify(pc.localDescription) });
                    say('Connecting…');
                }
                if (answered) for (const c of d.ice) { try { await pc.addIceCandidate(JSON.parse(c)); } catch { /* late candidate */ } }
                since = d.next;
                if (!answered && Date.now() - started > 45000) { say('No response. The device may be offline or have no camera.'); break; }
                await sleep(900);
            }
            return true;
        },
        stop() {
            const v = viewer; viewer = null;
            if (!v) return;
            v.stopped = true;
            call('POST', `/${v.sid}/signal`, { type: 'end', as: 'viewer' }).catch(() => { });
            try { v.pc.close(); } catch { /* closed */ }
        }
    };

    /* target: staff members being viewed must allow it */
    const busy = new Set();
    let banner = null;
    function ask(viewerName) {
        return new Promise(resolve => {
            banner?.remove();
            banner = document.createElement('div');
            banner.setAttribute('role', 'alertdialog');
            banner.style.cssText = 'position:fixed;z-index:9999;right:20px;bottom:20px;max-width:360px;padding:16px 18px;border-radius:16px;background:#fff;box-shadow:0 12px 40px rgba(0,0,0,.25);font:14px system-ui;color:#1c2333';
            banner.innerHTML = '<strong></strong><p style="margin:6px 0 12px">wants to see your camera and hear your microphone.</p><button style="margin-right:8px;padding:8px 14px;border-radius:999px;border:0;background:#2563eb;color:#fff;font-weight:600">Allow</button><button style="padding:8px 14px;border-radius:999px;border:1px solid #ccd;background:#fff">Decline</button>';
            banner.querySelector('strong').textContent = viewerName;
            const [allow, decline] = banner.querySelectorAll('button');
            allow.onclick = () => { banner.remove(); resolve(true); };
            decline.onclick = () => { banner.remove(); resolve(false); };
            document.body.appendChild(banner);
        });
    }
    async function respond(sid, viewerName) {
        if (!(await ask(viewerName))) { await call('POST', `/${sid}/signal`, { type: 'decline', as: 'target' }); return; }
        let stream;
        try { stream = await navigator.mediaDevices.getUserMedia({ video: true, audio: true }); }
        catch { await call('POST', `/${sid}/signal`, { type: 'decline', as: 'target' }); return; }
        const pc = new RTCPeerConnection(ICE);
        stream.getTracks().forEach(t => pc.addTrack(t, stream));
        pc.onicecandidate = e => { if (e.candidate) call('POST', `/${sid}/signal`, { type: 'ice', as: 'target', data: JSON.stringify(e.candidate) }); };
        await pc.setLocalDescription(await pc.createOffer());
        await call('POST', `/${sid}/signal`, { type: 'offer', as: 'target', data: JSON.stringify(pc.localDescription) });
        let since = 0, remote = false; const started = Date.now();
        const note = document.createElement('div');
        note.textContent = '● ' + viewerName + ' is viewing your camera';
        note.style.cssText = 'position:fixed;z-index:9998;left:20px;bottom:20px;padding:8px 14px;border-radius:999px;background:#b91c1c;color:#fff;font:600 13px system-ui';
        document.body.appendChild(note);
        try {
            while (Date.now() - started < 3 * 3600_000) {
                const st = await call('GET', `/${sid}?role=target&since=${since}`);
                if (!st.ok || st.data.ended) break;
                if (st.data.answer && !remote) { remote = true; await pc.setRemoteDescription(JSON.parse(st.data.answer)); }
                if (remote) for (const c of st.data.ice) { try { await pc.addIceCandidate(JSON.parse(c)); } catch { /* late */ } }
                since = st.data.next;
                if (pc.connectionState === 'failed' || (!remote && Date.now() - started > 60000)) break;
                await sleep(1000);
            }
        } finally { stream.getTracks().forEach(t => t.stop()); try { pc.close(); } catch { /* closed */ } note.remove(); }
    }
    async function inbox() {
        if (!document.querySelector('[data-staff-logout]')) return;
        const r = await call('GET', '/inbox').catch(() => null);
        if (!r?.ok) return;
        for (const s of r.data) if (!busy.has(s.sessionId)) { busy.add(s.sessionId); respond(s.sessionId, s.viewer).finally(() => busy.delete(s.sessionId)); }
    }
    setInterval(inbox, 5000);
    setTimeout(inbox, 1500);
})();

/* ---- Administrator: open a staff account / return ---- */
window.examShieldOpenAccount = async function (id) {
    const res = await staffRequest('impersonate', { id });
    if (res.ok) location.assign((await res.json()).home); else alert('Could not open that account.');
};
document.addEventListener('click', async event => {
    if (!event.target.closest('[data-return-admin]')) return;
    const res = await staffRequest('impersonate/stop', {});
    location.assign(res.ok ? (await res.json()).home : '/login');
});
