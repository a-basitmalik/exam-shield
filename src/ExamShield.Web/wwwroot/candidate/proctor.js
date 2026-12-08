/* ExamShield on-device proctoring.
   Runs entirely on the student's computer: the camera and microphone are analysed locally and nothing is streamed.
   When something needs an invigilator's attention, a photo or a short voice clip is saved on the computer (encrypted
   by the Student app) and only a short alert goes to the server. Staff can then ask for the recording.

   Checks: one clear face at the start (its face fingerprint is the reference), another person in view, a different
   person at the computer, a mobile phone in view, eyes or head turned away for long periods, no face, and voices. */

let humanPromise = null;

/** Loads the vision models once (they are cached by the browser after the first download). */
export function loadDetector(opts) {
  humanPromise ||= (async () => {
    const { Human } = await import(opts.humanUrl);
    const human = new Human({
      modelBasePath: opts.modelBase, backend: 'webgl', debug: false, async: true, warmup: 'none',
      cacheSensitivity: 0, skipAllowed: false, cacheModels: true, filter: { enabled: false },
      face: {
        enabled: true,
        detector: { modelPath: 'blazeface.json', rotation: false, maxDetected: 4, minConfidence: 0.45, return: false },
        mesh: { enabled: true, modelPath: 'facemesh.json' },
        iris: { enabled: true, modelPath: 'iris.json' },
        description: { enabled: true, modelPath: 'faceres.json', minConfidence: 0.1 },
        emotion: { enabled: false }, antispoof: { enabled: false }, liveness: { enabled: false }, attention: { enabled: false }, gear: { enabled: false },
      },
      body: { enabled: false }, hand: { enabled: false }, gesture: { enabled: false }, segmentation: { enabled: false },
      object: { enabled: true, modelPath: 'centernet.json', minConfidence: 0.35, maxDetected: 10 },
    });
    try { await human.init(); } catch { human.config.backend = 'cpu'; await human.init(); }
    await human.load();
    return human;
  })().catch((e) => { humanPromise = null; throw e; });
  return humanPromise;
}

/** Checks the start photo: exactly one clear, frontal face. Returns its face fingerprint. */
export async function analysePhoto(canvas, opts) {
  const human = await loadDetector(opts);
  const res = await human.detect(canvas, { object: { enabled: false } });
  const faces = (res.face || []).filter((f) => f.score > 0.5);
  if (faces.length === 0) return { ok: false, message: 'No face was found. Face the camera in good light and take the photo again.' };
  if (faces.length > 1) return { ok: false, message: 'More than one face is in the picture. Only you should be in view.' };
  const f = faces[0];
  if ((f.boxRaw?.[2] || 0) < 0.14) return { ok: false, message: 'Move closer to the camera so your face fills more of the picture.' };
  if (Math.abs(f.rotation?.angle?.yaw || 0) > 0.45 || Math.abs(f.rotation?.angle?.pitch || 0) > 0.45) return { ok: false, message: 'Look straight at the camera and take the photo again.' };
  if (f.score < 0.7 || !f.embedding?.length) return { ok: false, message: 'The picture is not clear enough. Hold still in good light and try again.' };
  return { ok: true, embedding: Array.from(f.embedding), score: f.score };
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const blobToDataUrl = (blob) => new Promise((resolve, reject) => { const r = new FileReader(); r.onload = () => resolve(r.result); r.onerror = reject; r.readAsDataURL(blob); });

/**
 * Starts monitoring. `onAlert({ type, detail, evidence? })` is called for each finding; evidence is
 * `{ kind: 'photo'|'audio', contentType, data (data URL), bytes }`. Returns a function that stops everything.
 */
export async function startProctor({ opts, reference, onAlert, isFinished }) {
  let stopped = false;
  let videoStream = null, audioStream = null, video = null, audioCtx = null, recorder = null;
  const timers = [];
  const tracks = [];
  const stop = () => {
    stopped = true;
    timers.forEach((t) => clearTimeout(t));
    tracks.forEach((t) => { try { t.stop(); } catch { /* already stopped */ } });
    try { audioCtx?.close(); } catch { /* closed */ }
    try { recorder?.state === 'recording' && recorder.stop(); } catch { /* idle */ }
    video?.remove();
  };
  const done = () => stopped || isFinished?.();
  const alert = (a) => { if (!done()) { try { onAlert(a); } catch { /* the test closed */ } } };

  // ---- devices: camera and microphone if this computer has them
  try { videoStream = await navigator.mediaDevices.getUserMedia({ video: { width: { ideal: 640 }, height: { ideal: 480 }, facingMode: 'user' }, audio: false }); }
  catch { alert({ type: 'camera-unavailable', detail: 'The camera could not be used during the test, so camera checks are off.' }); }
  try { audioStream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: true }, video: false }); }
  catch { alert({ type: 'mic-unavailable', detail: 'The microphone could not be used during the test, so voice checks are off.' }); }
  [videoStream, audioStream].forEach((s) => s?.getTracks().forEach((t) => tracks.push(t)));
  if (done()) { stop(); return stop; }

  // ---- camera checks
  const photo = () => {
    if (!video?.videoWidth) return null;
    const c = document.createElement('canvas');
    c.width = Math.min(640, video.videoWidth); c.height = Math.round(video.videoHeight * c.width / video.videoWidth);
    c.getContext('2d').drawImage(video, 0, 0, c.width, c.height);
    const data = c.toDataURL('image/jpeg', 0.72);
    return { kind: 'photo', contentType: 'image/jpeg', data, bytes: Math.round((data.length - 23) * 3 / 4) };
  };
  if (videoStream) {
    video = document.createElement('video');
    video.muted = true; video.playsInline = true; video.autoplay = true; video.setAttribute('aria-hidden', 'true');
    video.style.cssText = 'position:fixed;width:2px;height:2px;opacity:0;pointer-events:none;left:-10px;top:-10px';
    document.body.appendChild(video);
    video.srcObject = videoStream;
    try { await video.play(); } catch { /* starts when ready */ }
    videoStream.getVideoTracks()[0]?.addEventListener('ended', () => alert({ type: 'camera-unavailable', detail: 'The camera stopped during the test.' }));
    (async () => {
      let human;
      try { human = await loadDetector(opts); }
      catch { alert({ type: 'camera-unavailable', detail: 'Camera checks could not start on this computer.' }); return; }
      const last = {};                                  // cooldown per alert type
      const cool = (type, ms) => { const t = Date.now(); if (last[type] && t - last[type] < ms) return false; last[type] = t; return true; };
      let ref = reference?.length ? reference : null;
      let multi = 0, noFace = 0, changed = 0, frame = 0;
      const phoneHits = [], away = [];
      let startPhotoSent = false;
      while (!done()) {
        await sleep(1500);
        if (done() || !video.videoWidth || document.hidden && frame % 4) { frame++; continue; }
        frame++;
        let res;
        try { res = await human.detect(video, { object: { enabled: frame % 2 === 0 } }); } catch { continue; }
        const faces = (res.face || []).filter((f) => f.score > 0.55);
        // start photo: kept on the computer so staff can compare later
        if (!startPhotoSent && faces.length === 1 && faces[0].score > 0.75) {
          startPhotoSent = true;
          if (!ref && faces[0].embedding?.length) ref = Array.from(faces[0].embedding);
          alert({ type: 'proctor-reference', detail: 'Photo of the student taken when the test started.', evidence: photo() });
        }
        // another person in view
        multi = faces.length >= 2 ? multi + 1 : 0;
        if (multi >= 2 && cool('person', 45000)) alert({ type: 'proctor-person', detail: faces.length + ' faces were in view of the camera.', evidence: photo() });
        // no face
        noFace = faces.length === 0 ? noFace + 1 : 0;
        if (noFace >= 8 && cool('noface', 90000)) alert({ type: 'proctor-noface', detail: 'No face was visible to the camera for about ' + Math.round(noFace * 1.5) + ' seconds.', evidence: photo() });
        // a different person at the computer
        if (ref && faces.length === 1 && faces[0].embedding?.length) {
          const sim = human.match.similarity(ref, Array.from(faces[0].embedding));
          changed = sim < 0.42 ? changed + 1 : 0;
          if (changed >= 3 && cool('changed', 90000)) alert({ type: 'proctor-face-changed', detail: 'The face at the computer does not match the start photo (match ' + Math.round(sim * 100) + '%).', evidence: photo() });
        }
        // mobile phone
        if (frame % 2 === 0) {
          const phone = (res.object || []).find((o) => o.label === 'cell phone' && o.score >= 0.4);
          phoneHits.push(!!phone); if (phoneHits.length > 3) phoneHits.shift();
          if (phoneHits.filter(Boolean).length >= 2 && cool('phone', 45000)) alert({ type: 'proctor-phone', detail: 'A mobile phone was seen by the camera' + (phone ? ' (' + Math.round(phone.score * 100) + '% sure).' : '.'), evidence: photo() });
        }
        // eyes or head turned away for long stretches
        if (faces.length === 1) {
          const r = faces[0].rotation;
          const turned = Math.abs(r?.angle?.yaw || 0) > 0.55 || Math.abs(r?.angle?.pitch || 0) > 0.45 || (r?.gaze?.strength || 0) > 0.55;
          away.push(turned); if (away.length > 10) away.shift();
          if (away.length >= 10 && away.filter(Boolean).length >= 7 && cool('gaze', 90000))
            alert({ type: 'proctor-gaze', detail: 'Eyes or head were turned away from the screen in ' + away.filter(Boolean).length + ' of the last 10 checks.', evidence: photo() });
        }
      }
    })();
  }

  // ---- voices: a short clip is recorded when speech is heard
  if (audioStream) {
    try {
      audioCtx = new (window.AudioContext || window.webkitAudioContext)();
      await audioCtx.resume().catch(() => {});
      const src = audioCtx.createMediaStreamSource(audioStream);
      const band = audioCtx.createBiquadFilter(); band.type = 'bandpass'; band.frequency.value = 1000; band.Q.value = 0.7;
      const analyser = audioCtx.createAnalyser(); analyser.fftSize = 2048;
      src.connect(band).connect(analyser);
      const buf = new Float32Array(analyser.fftSize);
      const types = ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4', 'audio/ogg'];
      const mime = window.MediaRecorder ? types.find((t) => MediaRecorder.isTypeSupported?.(t)) : null;
      let loudSince = 0, quietUntil = 0, recording = false;
      const record = (heardMs) => {
        if (!mime) { alert({ type: 'proctor-voice', detail: 'Voices or speech were heard near the computer for about ' + Math.round(heardMs / 1000) + ' seconds.' }); return; }
        recording = true;
        const chunks = [];
        recorder = new MediaRecorder(new MediaStream(audioStream.getAudioTracks()), { mimeType: mime, audioBitsPerSecond: 32000 });
        recorder.ondataavailable = (e) => { if (e.data?.size) chunks.push(e.data); };
        recorder.onstop = async () => {
          recording = false; quietUntil = Date.now() + 20000;
          const blob = new Blob(chunks, { type: mime.split(';')[0] });
          if (!blob.size) return;
          const data = await blobToDataUrl(blob).catch(() => null);
          alert({ type: 'proctor-voice', detail: 'Voices or speech were heard near the computer. A ' + Math.round(blob.size / 1024) + ' KB recording was saved on the computer.',
            evidence: data ? { kind: 'audio', contentType: mime.split(';')[0], data, bytes: blob.size } : undefined });
        };
        recorder.start();
        timers.push(setTimeout(() => { try { recorder.state === 'recording' && recorder.stop(); } catch { /* stopped */ } }, 12000));
      };
      const tick = () => {
        if (done()) { stop(); return; }
        analyser.getFloatTimeDomainData(buf);
        let sum = 0; for (const v of buf) sum += v * v;
        const rms = Math.sqrt(sum / buf.length), t = Date.now();
        if (rms >= 0.03) loudSince ||= t; else if (rms < 0.018) loudSince = 0;
        if (loudSince && !recording && t >= quietUntil && t - loudSince >= 1500) { record(t - loudSince); loudSince = 0; }
        timers.push(setTimeout(tick, 200));
      };
      tick();
    } catch { /* audio analysis unavailable */ }
  }
  return stop;
}
