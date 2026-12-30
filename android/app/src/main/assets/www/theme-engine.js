// Colours worked out from one accent (the Tiles theme). Chromium 80 has no oklch() and no color-mix(), so the sums are
// done here and handed to CSS as plain colours. Adapted from an MIT-licensed theme engine: THIRD-PARTY-NOTICES.txt.
const rgb = (hex) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
const linear = (v) => ((v /= 255) <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4);
const toHex = (parts) => '#' + parts.map((v) => Math.round(Math.min(255, Math.max(0, v))).toString(16).padStart(2, '0')).join('');

function toLab(hex) {
  const [r, g, b] = rgb(hex).map(linear);
  const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
  const m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
  const s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
  return [
    0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s,
    1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s,
    0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s,
  ];
}

function fromLab([l, a, b]) {
  const x = (l + 0.3963377774 * a + 0.2158037573 * b) ** 3;
  const y = (l - 0.1055613458 * a - 0.0638541728 * b) ** 3;
  const z = (l - 0.0894841775 * a - 1.291485548 * b) ** 3;
  return toHex([
    4.0767416621 * x - 3.3077115913 * y + 0.2309699292 * z,
    -1.2684380046 * x + 2.6097574011 * y - 0.3413193965 * z,
    -0.0041960863 * x - 0.7034186147 * y + 1.707614701 * z,
  ].map((v) => 255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * v ** (1 / 2.4) - 0.055)));
}

/** The same hue with a new lightness and chroma: to(l, c) gives [l, c]. */
export function shift(hex, to) {
  const [l, a, b] = toLab(hex), hue = Math.atan2(b, a);
  const [nl, nc] = to(l, Math.hypot(a, b));
  return fromLab([nl, nc * Math.cos(hue), nc * Math.sin(hue)]);
}

/** a moved towards b by part (0 to 1), in sRGB. */
export const mix = (a, b, part) => { const to = rgb(b); return toHex(rgb(a).map((v, i) => v + (to[i] - v) * part)); };
/** The same in OKLab, as color-mix(in oklab) does it. */
export const blend = (a, b, part) => { const to = toLab(b); return fromLab(toLab(a).map((v, i) => v + (to[i] - v) * part)); };

const luminance = (hex) => rgb(hex).reduce((sum, v, i) => sum + linear(v) * [0.2126, 0.7152, 0.0722][i], 0);
/** WCAG contrast ratio of two colours. */
export function contrast(a, b) {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

/** `from` moved towards `to`, just far enough. */
export function push(from, to, enough) {
  for (let i = 0; i < 20; i++) {
    const color = mix(from, to, i / 20);
    if (enough(color)) return color;
  }
  return to;
}

const TEXT = '#ebe5e2', QUIET = '#aba19b', ON_ACCENT = '#f1e7e4';
/** The accent of the Tiles theme while the user has not picked one. */
export const TILES_ACCENT = '#2f6b4a';

/** Every colour of the Tiles theme from one accent. Text keeps 7:1 on a tile, the second text and the accent 4.5:1. */
export function tilesPalette(source, light = false) {
  if (light) return lightTiles(source);
  // held dark enough to carry light text, whatever was picked
  const accent = shift(source, (l, c) => [Math.min(0.42, Math.max(0.3, l)), Math.min(c, 0.14)]);
  const tile = blend('#19191b', accent, 0.09), raise = blend('#242426', accent, 0.11);
  const reads = (ratio) => (color) => contrast(color, tile) >= ratio && contrast(color, raise) >= ratio;
  return {
    accent,
    accentHi: push(shift(accent, (l, c) => [l + 0.33, c + 0.03]), '#ffffff', reads(4.5)),
    onAccent: push(ON_ACCENT, '#ffffff', (color) => contrast(color, accent) >= 4.5),
    ground: blend('#050506', accent, 0.08),
    tile,
    raise,
    line: blend('#323235', accent, 0.16),
    level: push(shift(accent, (l, c) => [l + 0.18, c + 0.02]), '#ffffff', (color) => contrast(color, tile) >= 3),
    text: push(TEXT, '#ffffff', reads(7)),
    muted: push(QUIET, TEXT, reads(4.5)),
    dim: push(mix(QUIET, tile, 0.25), TEXT, reads(4.5)),
  };
}

function lightTiles(source) {
  const accent = shift(source, (l, c) => [Math.min(0.54, Math.max(0.46, l)), Math.min(c + 0.04, 0.17)]);
  const tile = blend('#fbf9f7', accent, 0.02), raise = blend('#f1edea', accent, 0.05);
  const reads = (ratio) => (color) => contrast(color, tile) >= ratio && contrast(color, raise) >= ratio;
  return {
    light: true,
    accent: push(accent, '#000000', (color) => contrast('#ffffff', color) >= 4.5),
    accentHi: push(shift(accent, (l, c) => [l - 0.07, c + 0.02]), '#000000', reads(4.5)),
    onAccent: '#ffffff',
    ground: blend('#e9e5e1', accent, 0.04),
    tile,
    raise,
    line: blend('#cbc5bf', accent, 0.08),
    level: push(accent, '#000000', (color) => contrast(color, tile) >= 3),
    text: push('#221d1b', '#000000', reads(7)),
    muted: push('#524a45', '#000000', reads(4.5)),
    dim: push('#6f665f', '#000000', reads(4.5)),
  };
}

const RAD = Math.PI / 180;
/** Whether the sun is up at a place, worked out here: no request, and right in the polar summer and winter too. */
export function sunIsUp(ms, lat, lon) {
  const days = ms / 86400000 - 10957.5; // since noon on 1 January 2000
  const g = (357.529 + 0.98560028 * days) * RAD;
  const long = (280.459 + 0.98564736 * days + 1.915 * Math.sin(g) + 0.02 * Math.sin(2 * g)) * RAD, tilt = 23.439 * RAD;
  const dec = Math.asin(Math.sin(tilt) * Math.sin(long)), ascension = Math.atan2(Math.cos(tilt) * Math.sin(long), Math.cos(long));
  const hour = ((18.697374558 + 24.06570982441908 * days) * 15 + lon) * RAD - ascension;
  const height = Math.asin(Math.sin(lat * RAD) * Math.sin(dec) + Math.cos(lat * RAD) * Math.cos(dec) * Math.cos(hour));
  return height > -0.833 * RAD; // the upper edge of the sun, bent over the horizon by the air
}

/** A key's own colour as the colour of its icon on a tile: the same hue, calm enough to sit beside the others. */
export function tileInk(color, palette) {
  if (!/^#[0-9a-f]{6}$/i.test(color || '')) return palette.text;
  return push(shift(color, (l, c) => (palette.light ? [0.5, Math.min(c, 0.14)] : [0.8, Math.min(c, 0.11)])), palette.light ? '#000000' : '#ffffff', (ink) => contrast(ink, palette.tile) >= 4.5 && contrast(ink, palette.raise) >= 4.5);
}

const NAMES = {
  '--bg': 'ground', '--card-hi': 'raise', '--line': 'line', '--text': 'text', '--muted': 'muted', '--dim': 'dim',
  '--tl-accent': 'accent', '--tl-on-accent': 'onAccent', '--tl-level': 'level',
};

/** Puts the palette on `el` as the panel's own colour variables, or takes it off again (palette null). */
export function wearPalette(el, palette) {
  for (const name of Object.keys(NAMES)) {
    if (palette) el.style.setProperty(name, palette[NAMES[name]]); else el.style.removeProperty(name);
  }
  if (palette) el.style.setProperty('--card-rgb', rgb(palette.tile).join(', ')); else el.style.removeProperty('--card-rgb');
}
