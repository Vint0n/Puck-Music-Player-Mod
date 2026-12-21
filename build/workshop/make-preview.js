// Draws the Steam Workshop preview image (1024x1024).
// Run: node build/workshop/make-preview.js  (needs Playwright and the Inter Display font)
// It writes preview-full.png; Steam caps previews at 1 MB, so reduce it to 256 colours
// before saving it as preview.png, e.g. with Pillow:
//   Image.open(p).convert('RGB').quantize(256, dither=Image.Dither.FLOYDSTEINBERG).save('preview.png')

const { chromium } = require('playwright');
const fs = require('fs');
const S = 1024, cx = 512, cy = 430, R = 232;
// radial spectrum bars
let bars = '';
const N = 96;
for (let i = 0; i < N; i++) {
  const a = (i / N) * Math.PI * 2 - Math.PI / 2;
  const t = i / N * Math.PI * 2;
  let v = 0.55 + 0.25*Math.sin(t*3+0.7) + 0.18*Math.sin(t*7+1.9) + 0.12*Math.sin(t*13+0.3) + 0.08*Math.sin(t*23+2.2);
  v = Math.max(0.12, Math.min(1, v));
  const r0 = R + 26, r1 = r0 + 18 + v * 92;
  const x0 = cx + Math.cos(a)*r0, y0 = cy + Math.sin(a)*r0, x1 = cx + Math.cos(a)*r1, y1 = cy + Math.sin(a)*r1;
  const op = (0.55 + 0.45*v).toFixed(2);
  bars += `<line x1="${x0.toFixed(1)}" y1="${y0.toFixed(1)}" x2="${x1.toFixed(1)}" y2="${y1.toFixed(1)}" stroke="url(#barg)" stroke-opacity="${op}"/>`;
}
// grooves
let grooves = '';
for (let r = 112; r < R - 22; r += 5) grooves += `<circle cx="${cx}" cy="${cy}" r="${r}" fill="none" stroke="#fff" stroke-opacity="${r % 3 ? 0.035 : 0.07}" stroke-width="1.2"/>`;
const html = `<!DOCTYPE html><html><head><style>
html,body{margin:0;width:${S}px;height:${S}px;overflow:hidden;background:#0a0c10}
.t{font-family:'Inter Display';}
</style></head><body>
<svg width="${S}" height="${S}" viewBox="0 0 ${S} ${S}" xmlns="http://www.w3.org/2000/svg">
<defs>
  <radialGradient id="bg" cx="50%" cy="40%" r="75%">
    <stop offset="0" stop-color="#16314f"/><stop offset="0.45" stop-color="#0f1a29"/><stop offset="1" stop-color="#07090d"/>
  </radialGradient>
  <linearGradient id="barg" gradientUnits="userSpaceOnUse" x1="0" y1="${cy-R-130}" x2="0" y2="${cy+R+130}">
    <stop offset="0" stop-color="#5FD3F3"/><stop offset="1" stop-color="#408CFF"/>
  </linearGradient>
  <radialGradient id="puck" cx="45%" cy="40%" r="65%">
    <stop offset="0" stop-color="#2a2e36"/><stop offset="0.7" stop-color="#15171c"/><stop offset="1" stop-color="#0b0c0f"/>
  </radialGradient>
  <linearGradient id="label" x1="0" y1="0" x2="1" y2="1">
    <stop offset="0" stop-color="#6aa8ff"/><stop offset="1" stop-color="#2c63d6"/>
  </linearGradient>
  <linearGradient id="sheen" x1="0" y1="0" x2="1" y2="1">
    <stop offset="0.25" stop-color="#fff" stop-opacity="0"/><stop offset="0.42" stop-color="#fff" stop-opacity="0.10"/>
    <stop offset="0.5" stop-color="#fff" stop-opacity="0"/><stop offset="0.72" stop-color="#fff" stop-opacity="0.05"/><stop offset="0.8" stop-color="#fff" stop-opacity="0"/>
  </linearGradient>
  <linearGradient id="title" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#ffffff"/><stop offset="1" stop-color="#cfe0ff"/></linearGradient>
  <filter id="glow" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="10"/></filter>
  <filter id="shadow" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="18"/></filter>
  <clipPath id="disc"><circle cx="${cx}" cy="${cy}" r="${R}"/></clipPath>
</defs>
<rect width="${S}" height="${S}" fill="url(#bg)"/>
<!-- rink markings -->
<g fill="none" opacity="0.5">
  <circle cx="${cx}" cy="${cy}" r="410" stroke="#E8483B" stroke-opacity="0.22" stroke-width="10"/>
  <line x1="0" y1="${cy}" x2="${S}" y2="${cy}" stroke="#E8483B" stroke-opacity="0.18" stroke-width="16"/>
  <line x1="0" y1="${cy}" x2="${S}" y2="${cy}" stroke="#fff" stroke-opacity="0.08" stroke-width="3" stroke-dasharray="22 18"/>
</g>
<!-- spectrum -->
<g stroke-width="9" stroke-linecap="round" filter="url(#glow)" opacity="0.7">${bars}</g>
<g stroke-width="9" stroke-linecap="round">${bars}</g>
<!-- puck shadow -->
<circle cx="${cx}" cy="${cy+16}" r="${R}" fill="#000" opacity="0.65" filter="url(#shadow)"/>
<!-- puck / record -->
<circle cx="${cx}" cy="${cy}" r="${R}" fill="url(#puck)"/>
<g clip-path="url(#disc)">${grooves}<rect x="${cx-R}" y="${cy-R}" width="${2*R}" height="${2*R}" fill="url(#sheen)"/></g>
<circle cx="${cx}" cy="${cy}" r="${R-7}" fill="none" stroke="#3a3f4a" stroke-width="12" stroke-dasharray="3 5"/>
<circle cx="${cx}" cy="${cy}" r="${R-1}" fill="none" stroke="#4a505c" stroke-width="2"/>
<!-- label -->
<circle cx="${cx}" cy="${cy}" r="104" fill="url(#label)"/>
<circle cx="${cx}" cy="${cy}" r="104" fill="none" stroke="#fff" stroke-opacity="0.25" stroke-width="2"/>
<circle cx="${cx}" cy="${cy}" r="88" fill="none" stroke="#fff" stroke-opacity="0.12" stroke-width="1.5"/>
<g fill="#fff">
  <ellipse cx="${cx-30}" cy="${cy+44}" rx="23" ry="16" transform="rotate(-22 ${cx-30} ${cy+44})"/>
  <ellipse cx="${cx+34}" cy="${cy+30}" rx="23" ry="16" transform="rotate(-22 ${cx+34} ${cy+30})"/>
  <rect x="${cx-14}" y="${cy-44}" width="9" height="${88}"/>
  <rect x="${cx+50}" y="${cy-58}" width="9" height="${88}"/>
  <polygon points="${cx-14},${cy-42} ${cx+59},${cy-60} ${cx+59},${cy-38} ${cx-14},${cy-20}"/>
</g>
<!-- title -->
<text class="t" x="${cx}" y="842" text-anchor="middle" font-weight="900" font-size="104" letter-spacing="-1" fill="url(#title)">MUSIC</text>
<text class="t" x="${cx}" y="946" text-anchor="middle" font-weight="900" font-size="104" letter-spacing="-1" fill="#408CFF">PLAYER</text>
</svg></body></html>`;
fs.writeFileSync(__dirname + '/preview.html', html);
(async () => {
  const b = await chromium.launch();
  const p = await b.newPage({ viewport: { width: S, height: S }, deviceScaleFactor: 1 });
  await p.goto('file://' + __dirname + '/preview.html');
  await p.screenshot({ path: __dirname + '/preview-full.png' });
  await b.close();
})();
