"""Openings mockup (throwaway): six tightened, sound-timed provider openings to compare with the real idents."""
import base64, sys, os
C = sys.argv[1]
A = '/home/uatec/code/baird/Baird/Assets'

def uri(path, mime):
    return f"data:{mime};base64," + base64.b64encode(open(path, 'rb').read()).decode()

snd = {k: uri(f'{C}/snd-{k}.mp3', 'audio/mpeg') for k in ['netflix', 'disney', 'itvx', 'channel4', 'prime']}
img = {k: uri(f'{A}/Providers/{k}-wordmark.png', 'image/png') for k in ['disney', 'itvx', 'prime']}
reith = uri(f'{A}/Fonts/Providers/BBCReithSans-Bold.ttf', 'font/ttf')
ember = uri(f'{A}/Fonts/Providers/AmazonEmber-Bold.ttf', 'font/ttf')

STYLE = f"""
<style>
@font-face {{ font-family: Reith; src: url({reith}); font-weight: 700; }}
@font-face {{ font-family: Ember; src: url({ember}); font-weight: 700; }}
.op {{ margin: 8px 0 30px; }}
.op h3 {{ margin: 0 0 4px; }}
.op .why {{ font-size: 13px; opacity: .75; margin: 0 0 8px; }}
.stage {{ position: relative; width: 960px; height: 540px; overflow: hidden; border-radius: 10px; background: #000; box-shadow: 0 8px 30px rgba(0,0,0,.5); }}
.stage * {{ position: absolute; box-sizing: border-box; }}
.ctl {{ margin: 8px 0; display: flex; gap: 10px; align-items: center; }}
.ctl button {{ font-size: 14px; padding: 6px 16px; border-radius: 6px; border: 0; background: #e6e6e6; cursor: pointer; }}
.ref {{ width: 960px; margin-top: 6px; border-radius: 6px; opacity: .85; }}
.reflab {{ font-size: 12px; opacity: .6; margin-top: 6px; }}
</style>
"""

def stage(key, title, why, body, dur, ref):
    return f"""
<div class="op" id="op-{key}">
  <h3>{title} <span style="opacity:.55;font-weight:400">· {dur:.1f} s</span></h3>
  <p class="why">{why}</p>
  <div class="stage" id="st-{key}">{body}</div>
  <div class="ctl"><button onclick="play('{key}')">▶ Play</button><span style="font-size:12px;opacity:.6">with sound — turn your volume up</span></div>
  <div class="reflab">The real one, frame by frame (0.1 s apart):</div>
  <img class="ref" src="/files/ref-{key}.png">
</div>"""

# ---------- Netflix: ribbons build the N on the ta-dum, hold, dive into the stem, burst into light ribbons ----------
bars = ''.join(f'<div class="nb" style="left:{480 + (i - 20) * 11}px;top:-20px;width:{6 + (i * 7) % 18}px;height:580px;opacity:0;background:linear-gradient(180deg,transparent,{c} 15%,{c} 85%,transparent)"></div>'
               for i, c in enumerate(['#e50914', '#ff3d00', '#ff7a59', '#b81d24', '#ffb3c1', '#e50914', '#ff4d6d', '#ffd1dc', '#8b0000', '#ff9e80',
                                       '#e50914', '#5b8cff', '#1e6bff', '#9bc1ff', '#3a86ff', '#ff4d6d', '#e50914', '#7ab8ff', '#ff6f91', '#c9184a',
                                       '#e50914', '#4361ee', '#ffb3c1', '#ff3d00', '#4cc9f0', '#b81d24', '#ff7a59', '#3a0ca3', '#e50914', '#ffd1dc',
                                       '#ff4d6d', '#1e6bff', '#e50914', '#9bc1ff', '#ff9e80', '#c9184a', '#4cc9f0', '#e50914', '#ff6f91', '#7ab8ff']))
netflix_body = f"""
<div id="n-wrap" style="left:385px;top:120px;width:190px;height:300px;transform-origin:26px 150px">
  <div id="n-l" style="left:0;top:0;width:52px;height:300px;background:#b1060f;transform-origin:50% 100%"></div>
  <div id="n-r" style="left:138px;top:0;width:52px;height:300px;background:#b1060f;transform-origin:50% 0%"></div>
  <div id="n-d" style="left:0;top:0;width:190px;height:300px;background:#e50914;clip-path:polygon(0 0,52px 0,190px 300px,138px 300px);box-shadow:0 0 30px rgba(0,0,0,.8)"></div>
</div>{bars}<div id="n-end" style="left:466px;top:-20px;width:28px;height:580px;opacity:0;background:linear-gradient(180deg,transparent,#e50914 15%,#ff3b2f 50%,#e50914 85%,transparent)"></div>"""

# ---------- Disney+: a gold arc of light draws, a cyan glow bursts from the "+", teal haze, silver wordmark ----------
disney_body = f"""
<div id="d-haze" style="inset:0;opacity:0;background:radial-gradient(ellipse at 50% 120%,#3fb6c9 0%,#1b6f86 30%,#0b2c45 60%,#040714 100%)"></div>
<div id="d-glow" style="left:530px;top:170px;width:260px;height:260px;border-radius:50%;opacity:0;background:radial-gradient(circle,#c8fbff 0%,#4fe3f0 25%,rgba(30,160,190,.5) 50%,transparent 70%);filter:blur(6px)"></div>
<img id="d-word" src="{img['disney']}" style="left:279px;top:160px;width:402px;opacity:0;filter:brightness(0)">
<svg id="d-arc" style="left:0;top:0" width="960" height="540"><path d="M 372 238 Q 520 120 668 250" fill="none" stroke="#ffc46b" stroke-width="4" stroke-linecap="round" style="filter:drop-shadow(0 0 6px #ff9d2e)" pathLength="100" stroke-dasharray="100" stroke-dashoffset="100"/></svg>"""

# ---------- iPlayer (2022): BBC blocks slide in, turn pink, rotate into the play triangle, iPLAYER ----------
def blk(i, ch):
    return f'<div class="ib" id="ib{i}" style="left:{360 + i * 90}px;top:235px;width:70px;height:70px;background:#fff;border-radius:4px;display:flex;align-items:center;justify-content:center;font:700 44px Reith;color:#000;opacity:0">{ch}</div>'
iplayer_body = f"""
<div style="inset:0;background:radial-gradient(ellipse at 70% 30%,#3b1250 0%,#140b1f 45%,#0d0d0d 80%)"></div>
<div id="ip-glow" style="left:300px;top:150px;width:360px;height:240px;border-radius:50%;opacity:0;background:radial-gradient(circle,rgba(255,76,152,.45),transparent 70%)"></div>
{blk(0, 'B')}{blk(1, 'B')}{blk(2, 'C')}
<svg id="ip-tri" style="left:318px;top:215px;opacity:0;transform-origin:55px 55px" width="110" height="110"><defs><linearGradient id="ipg" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#ff4c98"/><stop offset="1" stop-color="#b94ff0"/></linearGradient></defs><path d="M22 14 L96 55 L22 96 Z" fill="url(#ipg)" stroke="url(#ipg)" stroke-width="14" stroke-linejoin="round"/></svg>
<div id="ip-word" style="left:450px;top:228px;font:700 76px Reith;letter-spacing:2px;color:#ff4c98;opacity:0">iPLAYER</div>"""

# ---------- ITVX: a twinkle, the X with chevrons flying in and pulsing, collapse, itvX ----------
def chev(i, side):
    x = 480 + side * (110 + i * 70)
    flip = '' if side > 0 else 'transform:scaleX(-1);'
    return f'<svg class="ic{side}" data-i="{i}" style="left:{x - 30}px;top:225px;opacity:0" width="60" height="90"><polyline points="12,8 48,45 12,82" fill="none" stroke="#deeb52" stroke-width="16" stroke-linecap="round" stroke-linejoin="round" style="{flip}transform-origin:30px 45px"/></svg>'
itvx_body = f"""
<div style="inset:0;background:radial-gradient(ellipse at 50% 50%,#12344a 0%,#0b2232 70%,#081a27 100%)"></div>
<div id="ix-tw" style="left:470px;top:260px;width:20px;height:20px;opacity:0;font:700 20px sans-serif;color:#deeb52;text-align:center;line-height:20px">×</div>
<svg id="ix-x" style="left:420px;top:210px;opacity:0;transform-origin:60px 60px" width="120" height="120"><path d="M20 20 L100 100 M100 20 L20 100" stroke="#deeb52" stroke-width="26" stroke-linecap="round"/></svg>
{''.join(chev(i, 1) + chev(i, -1) for i in range(4))}
<img id="ix-word" src="{img['itvx']}" style="left:331px;top:217px;width:298px;opacity:0">"""

# ---------- Channel 4: coloured blocks pop in one by one, then fly together into the green 4 ----------
# the 4 from blocks (positions in a 260x300 box at 350,120): stem, diagonal, crossbar, lower stem, two small offcuts
four = [  # (x, y, w, h, rot) final
    (150, 10, 46, 200, 0), (60, 30, 46, 170, 32), (20, 170, 220, 46, 0), (150, 216, 46, 80, 0), (240, 170, 36, 46, 0), (196, 10, 30, 46, 0)]
cols = ['#1f3a93', '#7b2cbf', '#f4c20d', '#8ecae6', '#e63946', '#2ec4b6']
start = [(80, 60, 25), (700, 80, -30), (120, 380, 40), (740, 360, -20), (430, 40, 60), (520, 420, -50)]
c4 = ''.join(f'<div class="cb" data-i="{i}" style="left:{350 + x}px;top:{120 + y}px;width:{w}px;height:{h}px;background:{cols[i]};opacity:0;box-shadow:6px 6px 0 rgba(0,0,0,.35)"></div>'
             for i, (x, y, w, h, r) in enumerate(four))
channel4_body = f'<div style="inset:0;background:#000"></div>{c4}'

# ---------- Prime: stepped blue arcs sweep in, fly through, the smile, cut to the wordmark ----------
arcs = ''.join(f'<svg class="pa" data-i="{i}" style="left:0;top:0;opacity:0;transform-origin:-200px -260px" width="960" height="540"><circle cx="-200" cy="-260" r="{560 + i * 70}" fill="none" stroke="url(#pg{i})" stroke-width="44"/><defs><linearGradient id="pg{i}" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#0a3fb8"/><stop offset=".6" stop-color="#1a7bff"/><stop offset="1" stop-color="#0b1f4d"/></linearGradient></defs></svg>' for i in range(6))
prime_body = f"""
<div style="inset:0;background:#000"></div>{arcs}
<div id="pr-field" style="inset:0;opacity:0;background:radial-gradient(ellipse at 40% 50%,#2d8cff 0%,#0a4fd6 45%,#031a52 100%)"></div>
<svg id="pr-smile" style="left:300px;top:200px;opacity:0;transform-origin:0 70px" width="380" height="160"><defs><linearGradient id="psg" x1="0" x2="1"><stop offset="0" stop-color="#0d5cff"/><stop offset="1" stop-color="#7ec3ff"/></linearGradient></defs><path d="M10 40 Q 170 140 330 60" fill="none" stroke="url(#psg)" stroke-width="26" stroke-linecap="round"/><path d="M300 30 L345 58 L300 92" fill="none" stroke="#7ec3ff" stroke-width="24" stroke-linecap="round" stroke-linejoin="round"/></svg>
<img id="pr-word" src="{img['prime']}" style="left:353px;top:230px;width:254px;opacity:0">"""

SCRIPT = """
<script>
const S = %SND%;
let audio = null;
const WARP = {
 netflix: [[0,0],[0.39,0.39],[1.7,1.8],[2.15,2.3],[2.75,3.6],[2.8,4.0]],
 disney: [[0,0],[1.5,1.9],[2.25,2.7],[2.6,3.25],[3.2,4.6],[3.5,4.9]],
 iplayer: [[0,0],[1.9,2.0],[2.35,2.9],[2.6,3.2]],
 itvx: [[0,0.1],[0.35,0.6],[0.38,0.9],[0.85,1.4],[1.6,2.2],[1.9,2.45],[1.95,2.5],[2.25,3.0],[2.7,3.8],[3.0,4.1]],
 channel4: [[0,0],[0.05,0.1],[1.6,3.0],[1.75,3.45],[2.2,3.85],[2.35,3.95],[2.9,4.5],[3.2,4.8]],
 prime: [[0,0],[1.0,1.4],[1.35,1.9],[1.9,2.9],[1.98,3.0],[3.1,4.9],[3.4,5.2]],
};
let CUR = null;
function W(t) { const a = WARP[CUR]; if (!a) return t; if (t <= a[0][0]) return a[0][1] + (t - a[0][0]);
 for (let i = 1; i < a.length; i++) if (t <= a[i][0]) { const [t0, f0] = a[i - 1], [t1, f1] = a[i]; return f0 + (t - t0) * (f1 - f0) / (t1 - t0); }
 const [tl, fl] = a[a.length - 1]; return fl + (t - tl); }
function A(el, frames, start, dur, easing, fill) { const s0 = W(start), s1 = W(start + dur); return el.animate(frames, { delay: s0 * 1000, duration: Math.max(1, (s1 - s0) * 1000), fill: fill || 'forwards', easing: easing || 'ease' }); }
function RAW(el, frames, start, dur, easing, fill) { return el.animate(frames, { delay: start * 1000, duration: dur * 1000, fill: fill || 'forwards', easing: easing || 'ease' }); }
const $ = (k, sel) => document.querySelector('#st-' + k + ' ' + sel);
const $$ = (k, sel) => [...document.querySelectorAll('#st-' + k + ' ' + sel)];
function reset(k) { document.getElementById('st-' + k).getAnimations({ subtree: true }).forEach(a => a.cancel()); }
const T = {
 netflix() {
  const k = 'netflix';
  A($(k, '#n-l'), [{ transform: 'scaleY(0)' }, { transform: 'scaleY(1)' }], 0.05, 0.16, 'cubic-bezier(.2,.8,.2,1)', 'both');
  A($(k, '#n-d'), [{ clipPath: 'polygon(0 0,52px 0,52px 0,0 0)' }, { clipPath: 'polygon(0 0,52px 0,190px 300px,138px 300px)' }], 0.15, 0.2, 'ease-out', 'both');
  A($(k, '#n-r'), [{ transform: 'scaleY(0)' }, { transform: 'scaleY(1)' }], 0.26, 0.13, 'cubic-bezier(.2,.8,.2,1)', 'both');
  A($(k, '#n-wrap'), [{ transform: 'scale(1)' }, { transform: 'scale(1.07)' }], 0.39, 1.31, 'linear');
  A($(k, '#n-wrap'), [{ transform: 'scale(1.07)', opacity: 1 }, { transform: 'translateX(69px) scale(14)', opacity: 1, offset: .85 }, { transform: 'translateX(69px) scaleX(4) scaleY(16)', opacity: 0 }], 1.7, 0.45, 'cubic-bezier(.6,0,.9,.6)');
  A($(k, '#n-d'), [{ opacity: 1 }, { opacity: 0 }], 1.72, 0.18);
  A($(k, '#n-r'), [{ opacity: 1 }, { opacity: 0 }], 1.72, 0.15);
  $$(k, '.nb').forEach((b, i) => {
   const dx = (i - 20) * (18 + (i % 5) * 6);
   A(b, [{ opacity: 0, transform: 'translateX(0) scaleX(.3)' }, { opacity: 1, transform: `translateX(${dx * .4}px) scaleX(1)`, offset: .3 }, { opacity: .9, transform: `translateX(${dx}px) scaleX(1.4)`, offset: .8 }, { opacity: 0, transform: `translateX(${dx * 1.3}px) scaleX(.6)` }], 2.05 + (i % 7) * 0.015, 0.7, 'ease-out');
  });
  RAW($(k, '#n-end'), [{ opacity: 0, transform: 'translateX(-60px) scaleX(.6)' }, { opacity: 1, transform: 'translateX(0) scaleX(1)', offset: .25 }, { opacity: 1, transform: 'translateX(260px) scaleX(2.2)', offset: .8 }, { opacity: 0, transform: 'translateX(420px) scaleX(3)' }], 3.45, 0.5, 'ease-in');
 },
 disney() {
  const k = 'disney', arc = $(k, '#d-arc path');
  A(arc, [{ strokeDashoffset: 100, opacity: 1 }, { strokeDashoffset: 0, opacity: 1 }], 0.1, 1.4, 'cubic-bezier(.4,0,.2,1)');
  A($(k, '#d-glow'), [{ opacity: 0, transform: 'scale(.2)' }, { opacity: 1, transform: 'scale(1.3)', offset: .45 }, { opacity: .55, transform: 'scale(1.6)' }], 1.45, 0.8, 'ease-out');
  A($(k, '#d-word'), [{ opacity: 0, filter: 'brightness(0)' }, { opacity: 1, filter: 'brightness(0)' }], 1.5, 0.35);
  A($(k, '#d-word'), [{ opacity: 1, filter: 'brightness(0)' }, { opacity: 1, filter: 'brightness(1.05) drop-shadow(0 0 8px rgba(200,250,255,.6))' }], 2.0, 0.6, 'ease-in-out');
  A($(k, '#d-haze'), [{ opacity: 0 }, { opacity: 1 }], 2.0, 0.7, 'ease-in-out');
  A(arc, [{ opacity: 1 }, { opacity: 0 }], 2.1, 0.5);
  A($(k, '#d-glow'), [{ opacity: .55 }, { opacity: 0 }], 2.3, 0.6);
  A(document.getElementById('st-disney'), [{ opacity: 1 }, { opacity: 0 }], 3.2, 0.3);
 },
 iplayer() {
  const k = 'iplayer';
  const tri = [[-60, -45, 20], [-60, 45, -25], [30, 0, 45]];
  $$(k, '.ib').forEach((b, i) => {
   A(b, [{ opacity: 0, transform: 'translateX(140px)' }, { opacity: 1, transform: 'translateX(0)' }], 0.05 + i * 0.12, 0.3, 'cubic-bezier(.2,.8,.2,1)', 'both');
   A(b, [{ background: '#fff', color: '#000' }, { background: '#ff4c98', color: 'rgba(0,0,0,0)' }], 0.75, 0.15);
   const [x, y, r] = tri[i], dx = 480 + x - (395 + i * 90), dy = y;
   A(b, [{ transform: 'translate(0,0) rotate(0) scale(1)' }, { transform: `translate(${dx}px,${dy}px) rotate(${r + 180}deg) scale(.55)` }], 0.9, 0.5, 'cubic-bezier(.5,0,.2,1)');
   A(b, [{ opacity: 1 }, { opacity: 0 }], 1.4, 0.2);
  });
  A($(k, '#ip-tri'), [{ opacity: 0, transform: 'translateX(120px) scale(.5) rotate(-30deg)' }, { opacity: 1, transform: 'translateX(0) scale(1) rotate(0)' }], 1.35, 0.35, 'cubic-bezier(.2,.8,.2,1)', 'both');
  A($(k, '#ip-word'), [{ opacity: 0, transform: 'translateX(-30px)' }, { opacity: 1, transform: 'translateX(0)' }], 1.55, 0.35, 'ease-out');
  A($(k, '#ip-glow'), [{ opacity: 0 }, { opacity: 1 }, { opacity: .6 }], 1.4, 0.8);
  A(document.getElementById('st-iplayer'), [{ opacity: 1 }, { opacity: 0 }], 2.35, 0.25);
 },
 itvx() {
  const k = 'itvx';
  A($(k, '#ix-tw'), [{ opacity: 0, transform: 'scale(0)' }, { opacity: 1, transform: 'scale(1.6)', offset: .5 }, { opacity: 0, transform: 'scale(.6)' }], 0.0, 0.35);
  A($(k, '#ix-x'), [{ opacity: 0, transform: 'scale(.4)' }, { opacity: 1, transform: 'scale(1.1)', offset: .7 }, { opacity: 1, transform: 'scale(1)' }], 0.38, 0.25, 'ease-out');
  for (const side of [1, -1]) $$(k, '.ic' + side).forEach(c => {
   const i = +c.dataset.i, from = side * 500;
   A(c, [{ opacity: 0, transform: `translateX(${from}px)` }, { opacity: 1, transform: 'translateX(0)' }], 0.4 + i * 0.07, 0.35, 'cubic-bezier(.2,.8,.2,1)', 'both');
   A(c, [{ opacity: 1 }, { opacity: .35 }, { opacity: 1 }], 0.85 + i * 0.05, 0.25, 'linear').effect.updateTiming({ iterations: 3 });
   A(c, [{ opacity: 1, transform: 'translateX(0)' }, { opacity: 0, transform: `translateX(${-side * (110 + i * 70)}px) scale(.4)` }], 1.6 + (3 - i) * 0.04, 0.3, 'cubic-bezier(.6,0,.9,.5)');
  });
  A($(k, '#ix-x'), [{ opacity: 1, transform: 'scale(1)' }, { opacity: 0, transform: 'translateX(110px) scale(.9)' }], 1.95, 0.3, 'ease-in-out');
  A($(k, '#ix-word'), [{ opacity: 0 }, { opacity: 1 }], 2.0, 0.35);
  A(document.getElementById('st-itvx'), [{ opacity: 1 }, { opacity: 0 }], 2.7, 0.3);
 },
 channel4() {
  const k = 'channel4', start = %C4START%;
  $$(k, '.cb').forEach(b => {
   const i = +b.dataset.i, [sx, sy, sr] = start[i];
   const x0 = sx - parseFloat(b.style.left), y0 = sy - parseFloat(b.style.top);
   const fin = b.dataset.rot || 0;
   A(b, [{ opacity: 0, transform: `translate(${x0}px,${y0}px) rotate(${sr}deg) scale(0)` }, { opacity: 1, transform: `translate(${x0}px,${y0}px) rotate(${sr}deg) scale(1.15)`, offset: .7 }, { opacity: 1, transform: `translate(${x0}px,${y0}px) rotate(${sr}deg) scale(1)` }], 0.05 + i * 0.26, 0.25, 'ease-out', 'both');
   A(b, [{ transform: `translate(${x0}px,${y0}px) rotate(${sr}deg)` }, { transform: `translate(0,0) rotate(${%ROT%[i]}deg)` }], 1.75 + i * 0.03, 0.45, 'cubic-bezier(.6,0,.2,1)');
   A(b, [{ background: getComputedStyle(b).backgroundColor }, { background: '#aaff89' }], 2.1, 0.25);
  });
  A(document.getElementById('st-channel4'), [{ opacity: 1 }, { opacity: 0 }], 2.9, 0.3);
 },
 prime() {
  const k = 'prime';
  $$(k, '.pa').forEach(a => {
   const i = +a.dataset.i;
   A(a, [{ opacity: 0, transform: 'rotate(-14deg)' }, { opacity: 1, transform: 'rotate(0deg)' }], 0.05 + i * 0.1, 0.8, 'cubic-bezier(.2,.8,.2,1)');
   A(a, [{ transform: 'rotate(0) scale(1)' }, { transform: 'rotate(4deg) scale(3.2)' }], 1.0, 0.35, 'cubic-bezier(.6,0,.9,.6)');
   A(a, [{ opacity: 1 }, { opacity: 0 }], 1.25, 0.1);
  });
  A($(k, '#pr-field'), [{ opacity: 0 }, { opacity: 1 }], 1.15, 0.25);
  A($(k, '#pr-smile'), [{ opacity: 0, transform: 'scaleX(.1)' }, { opacity: 1, transform: 'scaleX(1)' }], 1.35, 0.55, 'cubic-bezier(.2,.8,.2,1)');
  A($(k, '#pr-field'), [{ opacity: 1 }, { opacity: 0 }], 1.98, 0.04);
  A($(k, '#pr-smile'), [{ opacity: 1 }, { opacity: 0 }], 1.98, 0.04);
  A($(k, '#pr-word'), [{ opacity: 0 }, { opacity: 1 }], 2.0, 0.15);
  A(document.getElementById('st-prime'), [{ opacity: 1 }, { opacity: 0 }], 3.1, 0.3);
 },
};
function play(k) {
 CUR = k;
 document.querySelectorAll('.stage').forEach(s => { s.getAnimations({ subtree: true }).forEach(a => a.cancel()); });
 if (audio) { audio.pause(); audio = null; }
 T[k]();
 if (S[k]) { audio = new Audio(S[k]); audio.play().catch(() => {}); }
}
if (location.hash.length > 1) { const k = location.hash.slice(1); document.querySelectorAll('.op').forEach(o => { if (o.id !== 'op-' + k) o.style.display = 'none'; }); document.querySelectorAll('.ref,.reflab,h2,.subtitle,.options').forEach(e => e.style.display = 'none'); const [kk, at] = k.split('@'); if (at !== undefined) { document.querySelectorAll('.op').forEach(o => { o.style.display = o.id === 'op-' + kk ? '' : 'none'; }); CUR = kk; T[kk](); document.getAnimations().forEach(a => { a.pause(); a.currentTime = parseFloat(at) * 1000; }); } else setTimeout(() => play(k), 300); }
</script>"""

import json
rot = [r for (_, _, _, _, r) in four]
script = SCRIPT.replace('%SND%', json.dumps(snd)).replace('%C4START%', json.dumps([[350 + x - 350 + sx - x, sy, r] for (x, y, w, h, _), (sx, sy, r) in zip(four, start)])).replace('%ROT%', json.dumps(rot))
# the start positions are absolute stage coordinates; the blocks' own left/top are their final places
script = script.replace(json.dumps([[350 + x - 350 + sx - x, sy, r] for (x, y, w, h, _), (sx, sy, r) in zip(four, start)]), json.dumps([[sx, sy, r] for (sx, sy, r) in start]))

body = STYLE + """
<h2>The six openings, at the real idents' own pace</h2>
<p class="subtitle">Each follows the real ident's own timing (only its dead black lead-in trimmed): 3.2–5.2 s and drawn the way Baird can draw it on the Pi (flat shapes, gradients, simple 3D tricks). Press ▶ Play on each — sound on. The real one is underneath, frame by frame, to compare. iPlayer's real ident is silent.</p>
""" + stage('netflix', 'Netflix', 'Ribbons build the N on the "ta-dum", it holds and pushes in, the camera dives into the left stem, which bursts into red, pink and blue light ribbons.', netflix_body, 4.0, 'netflix') \
  + stage('disney', 'Disney+', 'A gold arc of light draws itself, a cyan glow bursts from the "+" (on the musical crescendo) and silhouettes the wordmark, then the teal haze rises and the wordmark turns silver.', disney_body, 4.9, 'disney') \
  + stage('iplayer', 'BBC iPlayer (2022)', 'The three BBC blocks slide in, turn pink, spin into the play triangle, and iPLAYER arrives beside it with a pink glow.', iplayer_body, 3.2, 'iplayer') \
  + stage('itvx', 'ITVX', 'A tiny × twinkles, the X lands as chevrons fly in from both sides and pulse with the whoosh, they collapse into the X, and itvX forms.', itvx_body, 4.1, 'itvx') \
  + stage('channel4', 'Channel 4', 'Coloured blocks pop in one by one, then fly together into the 4 and turn Channel 4 green (the 4-from-blocks motif of the All 4 ident, in the current green brand).', channel4_body, 4.8, 'channel4') \
  + stage('prime', 'Prime Video', 'Stepped blue arcs sweep in, the camera flies through into blue, the smile draws itself, then a cut to the prime video wordmark on black (on the sound\'s peak).', prime_body, 5.2, 'prime') \
  + """
<div class="options" style="margin-top:20px">
  <div class="option" data-choice="all-good" onclick="toggleSelect(this)"><div class="letter">A</div><div class="content"><h3>These are right — build them</h3><p>Then refine on the TV</p></div></div>
  <div class="option" data-choice="some-changes" onclick="toggleSelect(this)"><div class="letter">B</div><div class="content"><h3>Close, with changes</h3><p>Tell me which and what in the terminal</p></div></div>
</div>
""" + script
open(f'{C}/openings-long.html', 'w').write(body)
print('ok', len(body))
