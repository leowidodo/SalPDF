// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later
// The download button on Windows, search in the list of guides, and the player of a guide's film. The same film as in the application
// (src/SalPDF.UI/Guide): whole pictures, the parts that changed, and the way of the mouse.
'use strict';
const plain = s => s.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '');

// Windows: the Microsoft Store, which shows no SmartScreen warning and updates SalPDF by itself; other systems: GitHub.
const get = document.querySelector('[data-windows]');
if (get && /Windows NT/.test(navigator.userAgent)) get.href = get.dataset.windows;

const box = document.querySelector('input[type=search]');
if (box) {
  const items = [...document.querySelectorAll('[data-s]')];
  const texts = items.map(i => plain(i.dataset.s));
  const none = document.querySelector('.none');
  const find = () => {
    const words = plain(box.value).split(/\s+/).filter(Boolean);
    items.forEach((item, i) => { item.hidden = !words.every(w => texts[i].includes(w)); });
    document.querySelectorAll('.chapter').forEach(c => { c.hidden = !c.querySelector('[data-s]:not([hidden])'); });
    none.hidden = items.some(i => !i.hidden);
  };
  box.addEventListener('input', find);
  find(); // the browser may bring back what was typed
}

const side = document.querySelector('.side details');
if (side && matchMedia('(max-width:860px)').matches) side.open = false;

const host = document.querySelector('.film');
if (host) (async () => {
  const film = JSON.parse(document.getElementById('film').textContent);
  const { w, h, folder, frames, steps, length } = film; // frame: [step, start, length, x, y, press, file, left, top]
  const canvas = document.createElement('canvas');
  const caption = host.querySelector('.bar p'), play = host.querySelector('.play'), dots = [...host.querySelectorAll('.dots button')];
  const captions = [...document.querySelectorAll('.step>p span:last-child')].map(s => s.innerHTML);
  canvas.width = w; canvas.height = h;
  canvas.setAttribute('role', 'img');
  canvas.setAttribute('aria-label', document.querySelector('h1').textContent);
  const show = canvas.getContext('2d');
  const back = document.createElement('canvas');
  back.width = w; back.height = h;
  const page = back.getContext('2d');
  const pictures = new Map();
  for (const f of frames) if (f[6] && !pictures.has(f[6])) {
    const image = new Image();
    image.src = folder + f[6];
    pictures.set(f[6], image);
  }
  const ready = f => !f[6] || pictures.get(f[6]).complete;
  const mouse = new Path2D('M0,0 V26 L6.5,20 L11,30.5 L16,28.4 L11.5,18.2 H20 Z');
  let time = 0, drawn = -1, step = -1, playing = false, last = 0, seen = true;
  const at = t => { let i = 0; while (i + 1 < frames.length && frames[i + 1][1] <= t) i++; return i; };

  /** Puts the pictures up to frame n on each other; false while one of them is still on its way. */
  function build(n) {
    let from = n < drawn ? 0 : drawn + 1;
    for (let i = from; i <= n; i++) {
      if (!ready(frames[i])) return false;
      const f = frames[i];
      if (f[6] && pictures.get(f[6]).naturalWidth) page.drawImage(pictures.get(f[6]), f[7], f[8]);
      drawn = i;
    }
    return true;
  }

  function draw() {
    const n = at(time);
    if (!build(n)) return false;
    show.drawImage(back, 0, 0);
    const f = frames[n];
    if (f[3] >= 0) {
      const before = n && frames[n - 1][3] >= 0 ? frames[n - 1] : f;
      let part = Math.min(1, (time - f[1]) / Math.min(f[2], 0.7));
      if (!f[6]) part = part * part * (3 - 2 * part);
      const x = before[3] + (f[3] - before[3]) * part, y = before[4] + (f[4] - before[4]) * part;
      for (let i = n; i >= 0 && time - frames[i][1] < 0.55; i--) if (frames[i][5]) {
        const t = (time - frames[i][1]) / 0.55;
        show.beginPath();
        show.arc(frames[i][3], frames[i][4], 10 + 26 * t, 0, 7);
        show.strokeStyle = `rgba(224,49,49,${1 - t})`;
        show.lineWidth = 5;
        show.stroke();
        break;
      }
      show.save();
      show.translate(x, y);
      show.fillStyle = '#000'; show.fill(mouse);
      show.strokeStyle = '#fff'; show.lineWidth = 1.6; show.stroke(mouse);
      show.restore();
    }
    if (f[0] !== step) {
      step = f[0];
      caption.innerHTML = `<span>${step + 1}. ${captions[step]}</span>`;
      dots.forEach((d, i) => i === step ? d.setAttribute('aria-current', 'step') : d.removeAttribute('aria-current'));
    }
    return true;
  }

  function tick(now) {
    if (!playing || !seen) return;
    const passed = Math.min(0.25, (now - last) / 1000);
    last = now;
    const before = time;
    time = time + passed >= length ? 0 : time + passed;
    if (!draw()) time = before; // waits for the pictures
    requestAnimationFrame(tick);
  }

  function run(on) {
    if (on && !playing) { playing = true; last = performance.now(); requestAnimationFrame(tick); }
    playing = on;
    play.innerHTML = on ? '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="3" stroke-linecap="round"><path d="M8 5v14M16 5v14"/></svg>'
      : '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M7 4l13 8-13 8z"/></svg>';
    play.setAttribute('aria-label', on ? play.dataset.pause : play.dataset.play);
  }

  await Promise.race([pictures.get(frames[0][6]).decode().catch(() => { }), new Promise(r => setTimeout(r, 8000))]);
  host.querySelector('img').replaceWith(canvas);
  draw();
  host.querySelector('.bar').hidden = false;
  play.onclick = canvas.onclick = () => run(!playing);
  dots.forEach((d, i) => {
    d.onclick = () => {
      time = steps[i];
      const wait = () => { if (!draw() && !playing) setTimeout(wait, 100); };
      wait();
    };
  });
  // Out of sight the film stands still; whoever asked for less motion starts it by hand.
  new IntersectionObserver(([e]) => {
    const was = seen;
    seen = e.isIntersecting;
    if (seen && !was && playing) { last = performance.now(); requestAnimationFrame(tick); }
  }).observe(canvas);
  run(!matchMedia('(prefers-reduced-motion: reduce)').matches);
})();
