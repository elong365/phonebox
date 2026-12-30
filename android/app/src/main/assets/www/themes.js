// The panel's themes, in the order Settings lists them. This is the one list: the panel, the Settings page, the agent
// (Catalog.cs) and tools/check-release.py read it. What stands between the outer brackets must stay plain JSON.
//   id           the value of display.theme, and data-theme on <html> and <body>
//   label        the key of its name, translated in every language
//   css          its own style sheets, linked in index.html
//   accent       its accent colour while the one in Settings is left at the stock teal
//   base         it is drawn with the rules of that theme; data-palette then carries its own id
//   lightSide    it has a dark and a light side, chosen with display.themeMode
//   pagerFadeMs  how long its CSS fades the pages, where that is not 320 ms
window.PhoneBoxThemes = [
  { "id": "default", "label": "s.display.theme.default" },
  { "id": "amoled", "label": "s.display.theme.amoled" },
  { "id": "midnight", "label": "s.display.theme.midnight" },
  { "id": "warm", "label": "s.display.theme.warm" },
  { "id": "graphite", "label": "s.display.theme.graphite" },
  { "id": "white", "label": "s.display.theme.white" },
  { "id": "instrument", "label": "s.display.theme.instrument", "css": ["theme-instrument.css"], "accent": "255, 106, 43", "pagerFadeMs": 180 },
  { "id": "terminal", "label": "s.display.theme.terminal", "css": ["theme-terminal.css"], "accent": "51, 255, 102" },
  { "id": "neumorphism", "label": "s.display.theme.neumorphism", "css": ["theme-neumorphism.css"] },
  { "id": "depth", "label": "s.display.theme.depth", "css": ["theme-depth.css"] },
  { "id": "liquid-glass", "label": "s.display.theme.liquidGlass", "css": ["theme-liquid-glass.css", "theme-liquid-glass-scene.css", "theme-liquid-glass-lens.css"], "accent": "56, 152, 255" },
  { "id": "umber", "label": "s.display.theme.umber", "accent": "214, 160, 110" },
  { "id": "slate", "label": "s.display.theme.slate", "accent": "122, 162, 196" },
  { "id": "paper", "label": "s.display.theme.paper", "base": "white", "accent": "15, 118, 110" },
  { "id": "tiles", "label": "s.display.theme.tiles", "css": ["theme-tiles.css"], "lightSide": true }
];
