// The lens of the Liquid Glass theme: the picture behind the pages, bent along the rounded edge of every card, frosted in
// its middle and lit from the top left. A browser can only do this live with a filter that reads the screen back in every
// frame, which a slow phone's GPU can't keep up with. What is behind the cards stands still, so it is worked out here once
// per card, on the CPU, and drawn on one canvas per page that moves with it: a swipe costs no more than a picture does.
// It is worked out again when the page's layout, the screen or the picture behind it changes, and only while nothing
// moves. Without it (safe graphics, e-ink, shadows off, album art colours, a page's own picture) theme-liquid-glass.css draws the cards.
// Chromium 80 like the rest of the panel.

import { paintScene, ambientColour } from './liquid-glass-scene.js';

const RIM = 22;          // CSS px of the edge that bends the picture
const BEND = 40;         // how far in from the very edge the picture there comes from, CSS px
const DISPERSION = 0.09; // blue bends more than red
const MAX_LIGHT = 0.095; // the brightest the middle may be (relative luminance), so --dim stays at 4.5:1
const TINT = [8, 11, 22]; // the colour of the glass
const BLUR_STEP = 6;     // the frosted copy has one pixel for this many CSS px
const BUDGET_MS = 9;     // work per turn before the panel gets a break
const CARDS = '.w.card:not([data-widget-surface="flat"]):not([data-widget-surface="borderless"])'
  + ':not([data-widget-surface="glass"]):not(.w-shortcuts):not(.w-processes):not(.w-quotas):not(.w-note):not(.w-image)'
  + ':not(.w-discord-bar):not(.bare-html)';

let pager = null, back = null, backKey = '', timer = 0, run = 0, movedAt = 0;
let pageWatch = null, sizeWatch = null, rootWatch = null, wallWatched = null;
let sized = new WeakSet(); // the cards sizeWatch follows
const drawn = new Map(); // page -> what its canvas was drawn from

const canvasOf = (w, h) => { const c = document.createElement('canvas'); c.width = w; c.height = h; return c; };
// A canvas whose pixels are read is kept in memory, not on the GPU: reading it back from there takes a phone most of a second.
const penOf = (c) => c.getContext('2d', { willReadFrequently: true });
const lin = new Float32Array(256);
for (let i = 0; i < 256; i++) { const v = i / 255; lin[i] = v <= 0.04045 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); }

const clearQuery = window.matchMedia ? window.matchMedia('(prefers-reduced-transparency: reduce)') : null;
const lightOf = (r, g, b) => 0.2126 * lin[r] + 0.7152 * lin[g] + 0.0722 * lin[b];

// A phone with little memory or few cores gets one pixel per CSS px: the picture is soft there, the light on the rim not.
function scaleFor() {
  const small = (navigator.deviceMemory && navigator.deviceMemory <= 2) || (navigator.hardwareConcurrency || 8) <= 4;
  return Math.min(window.devicePixelRatio || 1, small ? 1 : 1.5);
}

function usable() {
  const b = document.body.classList;
  return !document.documentElement.classList.contains('safe-gfx') && !b.contains('e-ink') && !b.contains('album-tint-on')
    && !b.contains('card-edit') && !b.contains('no-shadows')
    && !(clearQuery && clearQuery.matches);
}

// ---------- what is behind the glass ----------

/** The wallpaper as style.css draws it: its crop and zoom, its blur, and the shade over it. Exported for the test. */
export function paintWallpaper(c, w, h, img, el) {
  const s = getComputedStyle(el), g = c.getContext('2d');
  const read = (name, or) => { const v = parseFloat(s.getPropertyValue(name)); return Number.isFinite(v) ? v : or; };
  const crop = (s.getPropertyValue('--wp-crop') || '50% 50%').trim().split(/\s+/).map((v) => parseFloat(v) / 100);
  const zoom = read('--wp-zoom', 1), blur = read('--wp-blur', 0), dim = read('--wp-dim', 0.45);
  const W = w + 4 * blur, H = h + 4 * blur; // it reaches past the screen by twice the blur
  const cover = Math.max(W / img.naturalWidth, H / img.naturalHeight);
  const iw = img.naturalWidth * cover, ih = img.naturalHeight * cover;
  const x = (W - iw) * crop[0], y = (H - ih) * crop[1], ox = W * crop[0], oy = H * crop[1];
  const k = c.width / w;
  g.fillStyle = getComputedStyle(document.body).backgroundColor; g.fillRect(0, 0, c.width, c.height); // a picture can be clear in places
  // blurred by making it small and large again: a step of twice the radius spreads an edge as far as blur() does
  const soft = blur > 1 ? canvasOf(Math.max(8, Math.round(w / (2 * blur))), Math.max(8, Math.round(h / (2 * blur)))) : c;
  const p = soft.getContext('2d');
  p.imageSmoothingQuality = 'high';
  p.setTransform(soft.width / w, 0, 0, soft.height / h, 0, 0);
  p.drawImage(img, ox + (x - ox) * zoom - 2 * blur, oy + (y - oy) * zoom - 2 * blur, iw * zoom, ih * zoom);
  if (soft !== c) { g.imageSmoothingQuality = 'high'; g.drawImage(soft, 0, 0, c.width, c.height); }
  g.setTransform(k, 0, 0, k, 0, 0);
  g.fillStyle = `rgba(0, 0, 0, ${dim})`; g.fillRect(0, 0, w, h);
}

let picture = null; // the wallpaper on screen, for drawing it: { url, img }
/** The picture of the wallpaper, or null while it loads. It comes from the browser's cache: it is on screen already. */
function pictureOf(el) {
  const m = /url\("?([^")]+)"?\)/.exec(el.style.backgroundImage || '');
  if (!m) return null;
  if (!picture || picture.url !== m[1]) {
    const img = new Image();
    picture = { url: m[1], img };
    img.onload = () => plan();
    img.src = m[1];
  }
  return picture.img.complete && picture.img.naturalWidth ? picture.img : null;
}

/** A box blur, three times over, of the small copy. */
function soften(data, w, h, r) {
  const px = data.data, tmp = new Float32Array(Math.max(w, h) * 3);
  const line = (start, step, n) => {
    for (let c = 0; c < 3; c++) {
      let sum = 0;
      for (let i = -r; i <= r; i++) sum += px[start + Math.min(n - 1, Math.max(0, i)) * step + c];
      for (let i = 0; i < n; i++) {
        tmp[i] = sum / (2 * r + 1);
        sum += px[start + Math.min(n - 1, i + r + 1) * step + c] - px[start + Math.max(0, i - r) * step + c];
      }
      for (let i = 0; i < n; i++) px[start + i * step + c] = tmp[i];
    }
  };
  for (let pass = 0; pass < 3; pass++) {
    for (let y = 0; y < h; y++) line(y * w * 4, 4, w);
    for (let x = 0; x < w; x++) line(x * 4, w * 4, h);
  }
}

const rest = () => new Promise((done) => setTimeout(done, 0));

/** The picture behind the pages at the lens's scale, and its frosted copy. Null when something changed meanwhile or there is
 * no memory for it. Its steps take a slow phone tens of ms each, so the panel gets a turn between them. */
async function backdrop(mine) {
  const w = window.innerWidth, h = window.innerHeight, k = scaleFor();
  const colour = ambientColour();
  const wall = document.body.classList.contains('has-wallpaper') ? document.getElementById('wallpaper') : null;
  const key = [w, h, k, wall ? wall.style.cssText : colour].join('|');
  if (back && key === backKey) return back;
  const img = wall && pictureOf(wall);
  if (wall && !img) return null; // the picture's load draws it
  const paint = (c) => { if (wall) paintWallpaper(c, w, h, img, wall); else paintScene(c, w, h, colour); };
  const small = canvasOf(Math.max(8, Math.round(w / BLUR_STEP)), Math.max(8, Math.round(h / BLUR_STEP)));
  // the rim's copy, at two thirds of the size: bent and stretched, a sharper one shows its pixels
  const rim = canvasOf(Math.round(w * k / 1.5), Math.round(h * k / 1.5));
  try {
    const g = penOf(small), q = penOf(rim);
    paint(small);
    const soft = g.getImageData(0, 0, small.width, small.height);
    soften(soft, small.width, small.height, 1);
    g.putImageData(soft, 0, 0);
    await rest();
    paint(rim);
    const sharp = q.getImageData(0, 0, rim.width, rim.height);
    await rest();
    if (mine !== run || !pager) return null;
    back = { w, h, k, key, small, soft, sharp };
  } catch (e) { return null; } // no memory for it: the cards keep the plain glass
  backKey = key;
  return back;
}

// ---------- one card ----------

/** How dark the glass over this part has to be: the tint that brings its brightest spot down to MAX_LIGHT. */
function tintFor(b, x, y, w, h) {
  const { soft } = b, kx = soft.width / b.w, ky = soft.height / b.h, d = soft.data;
  const x1 = Math.min(soft.width, Math.ceil((x + w) * kx)), y1 = Math.min(soft.height, Math.ceil((y + h) * ky));
  let top = -1, spot = 0;
  for (let j = Math.max(0, Math.floor(y * ky)); j < y1; j++) {
    for (let i = Math.max(0, Math.floor(x * kx)); i < x1; i++) {
      const p = (j * soft.width + i) * 4;
      const light = lightOf(d[p], d[p + 1], d[p + 2]);
      if (light > top) { top = light; spot = p; }
    }
  }
  // tried on that spot, as the tint is a colour of its own and not black
  for (let t = 0.05; t < 0.9; t += 0.01) {
    if (lightOf(...TINT.map((v, i) => Math.ceil(d[spot + i] * (1 - t) + v * t))) <= MAX_LIGHT) return t;
  }
  return 0.9;
}

const round = (g, x, y, w, h, r) => {
  g.beginPath(); g.moveTo(x + r, y);
  g.arcTo(x + w, y, x + w, y + h, r); g.arcTo(x + w, y + h, x, y + h, r); g.arcTo(x, y + h, x, y, r); g.arcTo(x, y, x + w, y, r);
  g.closePath();
};

/** Draws one card's glass, shadow and rim. Exported for the test. */
export async function drawCard(g, b, card, turn) {
  // ox, oy: where the page starts on the screen, as the picture behind it is the screen's (a docked page bar moves the pages)
  const { x, y, w, h, r, ox = 0, oy = 0, shadow = true, fill = 1 } = card, k = b.k, tint = tintFor(b, x + ox, y + oy, w, h);
  // the shadow it casts, the frosted middle and its tint
  g.setTransform(k, 0, 0, k, 0, 0);
  g.save();
  if (shadow) { g.shadowColor = 'rgba(0, 0, 0, .42)'; g.shadowBlur = 16 * k; g.shadowOffsetY = 5 * k; }
  g.fillStyle = '#0a0e1a'; round(g, x + 0.5, y + 0.5, w - 1, h - 1, r); g.fill();
  g.restore();
  if (fill < 1) { // seen through: nothing of the shadow's own shape may stay under the glass
    g.save(); g.globalCompositeOperation = 'destination-out'; round(g, x, y, w, h, r); g.fill(); g.restore();
  }
  g.save();
  round(g, x, y, w, h, r); g.clip();
  g.globalAlpha = fill;
  g.imageSmoothingQuality = 'high';
  g.drawImage(b.small, -ox, -oy, b.w, b.h);
  g.globalAlpha = 1; g.globalCompositeOperation = 'source-atop'; // the tint colours the picture and leaves its fill as it is
  g.fillStyle = `rgba(${TINT.join()}, ${tint})`; g.fillRect(x, y, w, h);
  g.restore();

  // the rim: every pixel shows the picture from further in, the more the closer it is to the edge
  const rim = Math.min(RIM, w * 0.3, h * 0.3), bend = BEND * rim / RIM;
  const pw = Math.ceil(w * k), ph = Math.ceil(h * k), out = g.createImageData(pw, ph), o = out.data;
  const { data: src, width: sw, height: sh } = b.sharp;
  const hx = w / 2, hy = h / 2, keep = 1 - tint;
  const fx = sw / b.w, fy = sh / b.h;
  // one channel of the picture at a place between its pixels
  const at = (px, py, channel) => {
    const u = Math.min(sw - 1.001, Math.max(0, px * fx - 0.5)), v = Math.min(sh - 1.001, Math.max(0, py * fy - 0.5));
    const iu = u | 0, iv = v | 0, du = u - iu, dv = v - iv, q = (iv * sw + iu) * 4 + channel, n = q + sw * 4;
    return (src[q] * (1 - du) + src[q + 4] * du) * (1 - dv) + (src[n] * (1 - du) + src[n + 4] * du) * dv;
  };
  const row = (j) => {
    const cy = (j + 0.5) / k - hy, inRow = Math.abs(cy) < hy - Math.max(rim, r);
    for (let i = 0; i < pw; i++) {
      const cx = (i + 0.5) / k - hx;
      if (inRow && Math.abs(cx) < hx - rim) { i = Math.max(i, Math.floor((hx + hx - rim) * k) - 1); if (i >= pw) break; continue; }
      // the distance to the edge of the rounded card, and the way out to it
      const qx = Math.abs(cx) - hx + r, qy = Math.abs(cy) - hy + r;
      let depth, nx, ny;
      if (qx > 0 && qy > 0) { const l = Math.sqrt(qx * qx + qy * qy); depth = r - l; nx = qx / l; ny = qy / l; }
      else if (qx > qy) { depth = r - qx; nx = 1; ny = 0; }
      else { depth = r - qy; nx = 0; ny = 1; }
      if (depth <= -0.5 / k || depth >= rim) continue;
      if (cx < 0) nx = -nx;
      if (cy < 0) ny = -ny;
      const t = Math.max(0, depth) / rim, curve = 1 - t;
      const push = bend * curve * curve * curve;
      const px = x + ox + hx + cx, py = y + oy + hy + cy;
      const red = at(px - nx * push * (1 - DISPERSION), py - ny * push * (1 - DISPERSION), 0);
      const mid = at(px - nx * push, py - ny * push, 1);
      const blu = at(px - nx * push * (1 + DISPERSION), py - ny * push * (1 + DISPERSION), 2);
      // light from the top left runs along the edge facing it, and through the glass to the one across
      const facing = -(nx * 0.55 + ny * 0.835);
      const line = Math.max(0, 1 - Math.abs(depth - 0.9) / 1.1);
      const glow = curve * curve * curve * curve * curve;
      const light = line * (0.20 + 0.72 * (facing > 0 ? facing * facing : 0.62 * facing * facing)) + glow * 0.10 * Math.abs(facing);
      const add = 255 * light, p = (j * pw + i) * 4;
      o[p] = red * keep + TINT[0] * tint + add;
      o[p + 1] = mid * keep + TINT[1] * tint + add;
      o[p + 2] = blu * keep + TINT[2] * tint + add;
      const fade = t < 0.55 ? 1 : 1 - (t - 0.55) / 0.45;
      o[p + 3] = 255 * fade * Math.min(1, Math.max(0, depth * k + 0.5));
    }
  };
  for (let j = 0; j < ph; j++) { row(j); if (j % 8 === 7 && !(await turn())) return false; }
  const tile = canvasOf(pw, ph);
  tile.getContext('2d').putImageData(out, 0, 0);
  g.setTransform(1, 0, 0, 1, 0, 0);
  g.drawImage(tile, Math.round(x * k), Math.round(y * k));
  return true;
}

// ---------- the pages ----------

function cardsOf(page) {
  // pixel shift moves the grid, and the canvas with it (theme-liquid-glass-lens.css): the places without it
  const grid = page.querySelector(':scope > .grid'), moved = grid ? getComputedStyle(grid).transform : 'none';
  const by = moved === 'none' ? { e: 0, f: 0 } : new DOMMatrix(moved);
  const o = page.getBoundingClientRect(), out = [], ox = pager.offsetLeft, oy = pager.offsetTop;
  for (const el of page.querySelectorAll(CARDS)) {
    const b = el.getBoundingClientRect();
    if (b.width < 24 || b.height < 24) continue;
    const s = getComputedStyle(el), fill = parseFloat(s.getPropertyValue('--tile-fill'));
    const r = Math.min(parseFloat(s.borderTopLeftRadius) || 0, b.width / 2, b.height / 2);
    out.push({ el, x: b.left - o.left - by.e, y: b.top - o.top - by.f, w: b.width, h: b.height, r: Math.max(1, r), ox, oy, shadow: el.dataset.widgetShadow !== 'false', fill: Number.isFinite(fill) ? Math.min(1, Math.max(0, fill)) : 1 });
  }
  return out;
}

function clear(page) {
  drawn.delete(page);
  page.classList.remove('lg-lens-on');
  const c = page.querySelector(':scope > .lg-lens');
  if (c) c.remove();
}

/** The page on screen first, then the ones beside it; the rest give their canvases back. */
function near() {
  const pages = [...pager.children].filter((p) => p.classList.contains('page'));
  const down = document.body.classList.contains('pages-vertical');
  const w = (down ? pager.clientHeight : pager.clientWidth) || 1, x = down ? pager.scrollTop : pager.scrollLeft;
  const far = (p) => (p.classList.contains('sub-page') ? (p.classList.contains('sub-on') ? 0 : 9) : Math.abs((down ? p.offsetTop : p.offsetLeft) - x) / w);
  const keep = pages.filter((p) => far(p) < 1.5 && !p.classList.contains('later') && !p.querySelector(':scope > .page-bg'));
  for (const p of [...drawn.keys()]) if (!keep.includes(p)) clear(p);
  return keep.sort((a, b) => far(a) - far(b));
}

async function draw() {
  const mine = ++run;
  const b = await backdrop(mine);
  if (mine !== run || !pager) return;
  if (!b) { for (const p of [...drawn.keys()]) clear(p); return; }
  for (const page of near()) {
    const cards = cardsOf(page);
    const key = b.key + cards.map((c) => [c.x, c.y, c.w, c.h, c.r, c.ox, c.oy, +c.shadow, c.fill * 100].map((v) => Math.round(v * 2)).join()).join(';');
    if (drawn.get(page) === key) continue;
    const next = canvasOf(Math.round(b.w * b.k), Math.round(b.h * b.k)), g = next.getContext('2d');
    if (!g) return;
    next.className = 'lg-lens'; next.setAttribute('aria-hidden', 'true');
    let since = performance.now();
    // gives the panel a break when this turn is over; false when something changed meanwhile, and that run draws it
    const turn = async () => {
      if (performance.now() - since < BUDGET_MS) return true;
      await rest();
      since = performance.now();
      return mine === run && pager !== null;
    };
    for (const card of cards) if (!(await drawCard(g, b, card, turn)) || !(await turn())) return;
    if (shifting()) { plan(); return; } // it began while this was drawn
    const old = page.querySelector(':scope > .lg-lens');
    if (old) old.replaceWith(next); else page.prepend(next);
    drawn.set(page, key);
    page.classList.add('lg-lens-on');
  }
}

/** Whether a pixel shift is under way. A canvas put in now would start where the cards only arrive two seconds later. */
function shifting() {
  const grid = document.body.classList.contains('shifted-grid') && pager.querySelector(':scope > .page > .grid');
  if (!grid) return false;
  const now = getComputedStyle(grid).transform, at = now === 'none' ? { e: 0, f: 0 } : new DOMMatrix(now);
  const to = (name) => parseFloat(document.documentElement.style.getPropertyValue(name)) || 0;
  return Math.abs(at.e - to('--shift-x')) > 0.05 || Math.abs(at.f - to('--shift-y')) > 0.05;
}

/** Draws what changed once nothing has moved for a moment. main.js calls it when it moves or adds cards. */
export function plan() {
  if (!pager) return;
  clearTimeout(timer);
  timer = setTimeout(() => {
    if (!pager) return;
    if (performance.now() - movedAt < 200) { plan(); return; }
    watch();
    if (usable()) {
      if (shifting()) { run++; plan(); } else draw();
      return;
    }
    run++;
    for (const p of [...drawn.keys()]) clear(p);
    back = null; backKey = '';
  }, 60);
}

const onScroll = () => { movedAt = performance.now(); run++; plan(); };

/** Follows the pages there are now: their turn to be drawn, a sub page opening, cards that change size or go away. */
function watch() {
  const wall = document.getElementById('wallpaper');
  if (wall && wall !== wallWatched) rootWatch.observe(wall, { attributes: true, attributeFilter: ['style'] }); // its picture, dim, blur or crop
  wallWatched = wall;
  // once each: observing a card again reports it again, and that would plan the next look
  if (sizeWatch) for (const el of pager.querySelectorAll('.w')) if (!sized.has(el)) { sized.add(el); sizeWatch.observe(el); }
  for (const page of pager.children) {
    if (page.lgWatched) continue;
    page.lgWatched = true;
    pageWatch.observe(page, { attributes: true, attributeFilter: ['class'] });
  }
}

/** Whether the theme's lens is switched on, also before it has drawn anything. */
export const lensOn = () => pager !== null;

export function setLiquidGlassLens(on) {
  if (on === (pager !== null)) { if (on) plan(); return; }
  if (on) {
    pager = document.getElementById('pager');
    if (!pager) return;
    pageWatch = new MutationObserver((list) => {
      // its own class on a page is no news
      if (list.some((m) => m.type === 'childList' || (m.target.classList.contains('page') && drawn.has(m.target) !== m.target.classList.contains('lg-lens-on')) || !drawn.has(m.target) || m.target.classList.contains('sub-page'))) plan();
    });
    pageWatch.observe(pager, { childList: true });
    sizeWatch = window.ResizeObserver ? new ResizeObserver(plan) : null;
    rootWatch = new MutationObserver(plan);
    rootWatch.observe(document.documentElement, { attributes: true, attributeFilter: ['class', 'style'] });
    rootWatch.observe(document.body, { attributes: true, attributeFilter: ['class'], childList: true });
    pager.addEventListener('scroll', onScroll, { passive: true });
    window.addEventListener('resize', plan);
    if (clearQuery && clearQuery.addEventListener) clearQuery.addEventListener('change', plan);
    plan();
    return;
  }
  clearTimeout(timer);
  run++;
  pager.removeEventListener('scroll', onScroll);
  window.removeEventListener('resize', plan);
  if (clearQuery && clearQuery.removeEventListener) clearQuery.removeEventListener('change', plan);
  pageWatch.disconnect(); rootWatch.disconnect();
  if (sizeWatch) sizeWatch.disconnect();
  sized = new WeakSet();
  for (const p of [...drawn.keys()]) clear(p);
  for (const p of pager.children) p.lgWatched = false;
  pager = back = pageWatch = sizeWatch = rootWatch = null;
  backKey = '';
  picture = wallWatched = null;
}
