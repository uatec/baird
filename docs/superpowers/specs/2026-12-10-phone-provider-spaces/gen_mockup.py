"""Builds mockup.html: provider spaces on the phone remote (throwaway design artefact).
Usage: python3 -I gen_mockup.py <repo_root> <out.html>"""
import base64, sys, os

root, out = sys.argv[1], sys.argv[2]
A = os.path.join(root, "Baird/Assets")

def uri(path, mime):
    with open(path, "rb") as f:
        return f"data:{mime};base64," + base64.b64encode(f.read()).decode()

logo = {k: uri(f"{A}/Providers/{k}.png", "image/png") for k in ["netflix", "disney", "iplayer", "itvx", "channel4", "prime"]}
nfmark = uri(f"{A}/Providers/netflix-wordmark.png", "image/png")
dmark = uri(f"{A}/Providers/disney-wordmark.png", "image/png")
nf_b = uri(f"{A}/Fonts/Providers/NetflixSans-Bold.ttf", "font/ttf")
nf_m = uri(f"{A}/Fonts/Providers/NetflixSans-Medium.ttf", "font/ttf")
nf_k = uri(f"{A}/Fonts/Providers/NetflixSans-Black.ttf", "font/ttf")
ins_r = uri(f"{A}/Fonts/Providers/Inspire-Regular.ttf", "font/ttf")
ins_b = uri(f"{A}/Fonts/Providers/Inspire-Bold.otf", "font/otf")

T = "https://image.tmdb.org/t/p/"
nf_hero = T + "w780/u2K2hyUSds4KzOegsC8Eon9oNf2.jpg"
nf_top = [T + "w342/" + p for p in ["lP4zwr0F7hWTbAFltfoFTc2AxRG.jpg", "pHNhUwSXuDQ9jPZOCb8SgJaQZsc.jpg", "vUUqzWa2LnHIVqkaKVlVGkVcZIW.jpg", "k0kMdO52LpC5JWgd0uWEH7gqcCe.jpg", "4wKhTVw8aGq5AZMa0Q1spERdi7n.jpg"]]
nf_cw = [(T + "w500/" + p, n, w) for p, n, w in [("6iNWfGVCEfASDdlNb05TP5nG0ll.jpg", "The Rookie", 35), ("tsRy63Mu5cu8etL1X7ZLyf7UP1M.jpg", "Breaking Bad", 70), ("bY2J2Jq8rSrKm5xCFtzYzqFh44o.jpg", "The Office", 12)]]
d_hero = T + "w780/jIArNHIekrCSVgdMbKPAXpPY03Y.jpg"
d_cw = [(T + "w500/" + p, w) for p, w in [("A4NwkQXTXElE5iAsne5RpvS8R2Z.jpg", 40), ("5G4Bnc4Q0YUK1bwLEUYmIsmm2Ib.jpg", 65), ("nO7EzksrBzlNpAg5rgv8HzaBIkx.jpg", 15)]]
d_pop = [T + "w500/" + p for p in ["959IFVeGqz2M6qGvQ1RxN2r6Mq6.jpg", "yYpQV25I7XB6S0POJOScPjxYWV5.jpg", "bY2J2Jq8rSrKm5xCFtzYzqFh44o.jpg"]]
home_cw = [(T + "w500/" + p, n) for p, n in [("q8fmM50In8xGVW0iYoENPa71kAA.jpg", "Top of the Pops"), ("8VWgyQjExeMgeg6Qzv6agduMU1A.jpg", "Doctor Who"), ("v38qp4bySLTXYu3MF8r5GD51FN3.jpg", "One Piece")]]

def tabs(on):
    items = [("⌂", "Home"), ("⌕", "Search"), ("▦", "Guide"), ("◎", "Remote"), ("⚙", "Settings")]
    return '<div class="tabs">' + "".join(f'<div class="{"on" if n == on else ""}"><b>{i}</b>{n}</div>' for i, n in items) + "</div>"

# ---------- 1. phone Home with the Apps row
apps = "".join(f'<div class="app"><img src="{logo[k]}"><span>{n}</span></div>' for k, n in
               [("netflix", "Netflix"), ("disney", "Disney+"), ("iplayer", "iPlayer"), ("itvx", "ITVX"), ("channel4", "Channel 4"), ("prime", "Prime Video")])
home = f'''<div class="phone home"><div class="status">9:41</div><div class="pane">
<h1>Home</h1>
<div class="rowt">Apps</div><div class="apps">{apps}</div>
<div class="rowt">Continue watching</div><div class="strip">{"".join(f'<div class="land" style="background-image:url({u})"><span>{n}</span><i style="width:{30+i*20}%"></i></div>' for i,(u,n) in enumerate(home_cw))}</div>
<div class="rowt">On now</div><div class="strip">{"".join(f'<div class="land dim"><span>{n}</span></div>' for n in ["BBC One · Pointless", "ITV1 · The Chase", "Channel 4 · Countdown"])}</div>
</div>{tabs("Home")}</div>'''

# ---------- 2. Netflix space
nf_rows = "".join(f'<div class="t10"><b>{i+1}</b><div style="background-image:url({u})"></div></div>' for i, u in enumerate(nf_top))
nf = f'''<div class="phone nf"><div class="status">9:41</div><div class="pane">
<div class="nfbar"><span class="back">‹</span><img src="{nfmark}"><span class="srch">⌕</span></div>
<div class="nfpills"><span>TV Shows</span><span>Films</span><span>My List</span><span>Categories ▾</span></div>
<div class="nfhero" style="background-image:url({nf_hero})"><div class="nfgrad"></div>
<div class="nfmeta">Gritty · Drama · Crime</div>
<div class="nfbtns"><span class="play">▶ Play</span><span class="list">＋ My List</span></div></div>
<div class="nfrow">Continue Watching</div>
<div class="strip">{"".join(f'<div class="nfcw" style="background-image:url({u})"><i style="width:{w}%"></i><em>{n}</em></div>' for u,n,w in nf_cw)}</div>
<div class="nfrow">Top 10 TV Shows in the U.K. Today</div>
<div class="strip t10s">{nf_rows}</div>
</div>{tabs("Home")}</div>'''

# ---------- 3. Disney+ space
brands = "".join(f'<div class="brand"><span>{b}</span></div>' for b in ["Disney", "Pixar", "Marvel", "Star Wars", "Nat Geo", "Star"])
dn = f'''<div class="phone dn"><div class="status">9:41</div><div class="pane">
<div class="dnbar"><span class="back">‹</span><img src="{dmark}"><span class="srch">⌕</span></div>
<div class="dnhero" style="background-image:url({d_hero})"><div class="dngrad"></div><div class="dndots"><i class="on"></i><i></i><i></i></div></div>
<div class="brands">{brands}</div>
<div class="dnrow">Continue Watching</div>
<div class="strip">{"".join(f'<div class="dncw" style="background-image:url({u})"><i style="width:{w}%"></i></div>' for u,w in d_cw)}</div>
<div class="dnrow">Popular on Disney+</div>
<div class="strip">{"".join(f'<div class="dncw" style="background-image:url({u})"></div>' for u in d_pop)}</div>
</div><div class="dnmenu"><span class="on">Home</span><span>Series</span><span>Films</span><span>Watchlist</span></div>{tabs("Home")}</div>'''

# ---------- 4. Netflix title page
title = f'''<div class="phone nf"><div class="status">9:41</div><div class="pane" style="padding:0">
<div class="tphero" style="background-image:url({nf_top[1]})"><span class="back tb">‹ Netflix</span><div class="nfgrad"></div></div>
<div class="tpbody">
<div class="tpname">Wednesday</div>
<div class="tpfacts"><b>2022</b> · 12 · 2 Seasons · <span class="hd">HD</span></div>
<div class="play wide">▶ Play S1:E4 on TV</div>
<div class="alt">Request… <small>downloads it to Jellyfin</small></div>
<div class="alt">Play from Jellyfin <small>S1 in your library</small></div>
<p class="tpsyn">Smart, sarcastic and a little dead inside, Wednesday Addams investigates a murder spree while making new friends — and foes — at Nevermore Academy.</p>
<div class="tpacts"><span>＋<br>My List</span><span>👍<br>Rate</span><span>ⓘ<br>Info</span></div>
<div class="seasons"><span class="on">Season 1</span><span>Season 2</span></div>
<div class="ep"><div style="background-image:url({nf_hero})"></div><div><b>1. Wednesday's Child Is Full of Woe</b><small>59m</small></div></div>
<div class="ep"><div style="background-image:url({nf_cw[0][0]})"></div><div><b>2. Woe Is the Loneliest Number</b><small>48m</small></div></div>
</div></div>{tabs("Home")}</div>'''

html = f'''<!DOCTYPE html><html><head><meta charset="utf-8"><title>Phone: provider spaces</title><style>
@font-face{{font-family:NS;src:url({nf_m});font-weight:500}}
@font-face{{font-family:NS;src:url({nf_b});font-weight:700}}
@font-face{{font-family:NS;src:url({nf_k});font-weight:900}}
@font-face{{font-family:INS;src:url({ins_r});font-weight:400}}
@font-face{{font-family:INS;src:url({ins_b});font-weight:700}}
body{{margin:0;background:#2a2a30;color:#eee;font:14px -apple-system,system-ui,sans-serif;padding:20px}}
h2{{margin:0 0 4px}} p.lead{{margin:0 0 18px;color:#bbb;max-width:1300px}}
.wall{{display:flex;gap:26px;flex-wrap:wrap}}
.cap{{width:360px;margin-top:8px;color:#ccc;font-size:13px;line-height:1.4}}
.phone{{width:360px;height:760px;border-radius:44px;border:10px solid #111;position:relative;overflow:hidden;background:#0a0a0c;box-shadow:0 10px 40px #0008}}
.status{{position:absolute;top:0;left:0;right:0;height:34px;padding:10px 26px;font-weight:600;font-size:13px;z-index:5}}
.pane{{position:absolute;inset:34px 0 64px 0;overflow:hidden;padding:0 14px}}
.tabs{{position:absolute;left:0;right:0;bottom:0;height:64px;display:flex;border-top:1px solid #222;background:#0d0d10}}
.tabs div{{flex:1;text-align:center;color:#8a8a92;font-size:10px;padding-top:6px}} .tabs b{{display:block;font-size:19px;font-weight:400}} .tabs .on{{color:#fff;font-weight:600}}
.strip{{display:flex;gap:8px;overflow:hidden}}
/* home */
.home h1{{font-size:24px;margin:6px 2px 10px}} .rowt{{font-weight:700;margin:14px 2px 8px}}
.apps{{display:flex;gap:12px;overflow:hidden}} .app{{flex:0 0 62px;text-align:center;font-size:11px;color:#ccc}}
.app img{{width:62px;height:62px;border-radius:50%;display:block;margin-bottom:5px;box-shadow:0 0 0 2px #ffffff14}}
.land{{flex:0 0 150px;height:86px;border-radius:10px;background:#222 center/cover;position:relative}}
.land span{{position:absolute;left:8px;bottom:9px;font-size:12px;font-weight:600;text-shadow:0 1px 3px #000}}
.land i{{position:absolute;left:0;bottom:0;height:3px;background:#e5e5e5}} .land.dim{{background:#1c1c22}}
/* netflix */
.nf .pane,.nf{{background:#000;font-family:NS}}
.nfbar{{display:flex;align-items:center;height:40px}} .nfbar img{{height:22px;margin-left:6px}} .back{{font-size:28px;line-height:1;color:#fff}}
.srch{{margin-left:auto;font-size:20px}}
.nfpills{{display:flex;gap:7px;margin:4px 0 12px}} .nfpills span{{border:1px solid #ffffff70;border-radius:16px;padding:5px 11px;font-size:12.5px;font-weight:500}}
.nfhero{{height:400px;border-radius:12px;background:#222 center/cover;position:relative;overflow:hidden;box-shadow:0 0 0 1px #ffffff1a}}
.nfgrad{{position:absolute;inset:0;background:linear-gradient(180deg,#0000 45%,#000d 85%)}}
.nfmeta{{position:absolute;left:0;right:0;bottom:62px;text-align:center;font-size:12.5px;font-weight:500}}
.nfbtns{{position:absolute;left:14px;right:14px;bottom:14px;display:flex;gap:10px}}
.play{{flex:1;background:#fff;color:#000;border-radius:5px;text-align:center;padding:9px 0;font-weight:700}}
.list{{flex:1;background:#6d6d6eb3;color:#fff;border-radius:5px;text-align:center;padding:9px 0;font-weight:700}}
.nfrow{{font-weight:700;font-size:16px;margin:18px 0 8px}}
.nfcw{{flex:0 0 112px;height:160px;border-radius:5px;background:#222 center/cover;position:relative}}
.nfcw i{{position:absolute;left:6px;bottom:24px;height:3px;background:#e50914;max-width:100px}} .nfcw em{{position:absolute;left:0;right:0;bottom:0;height:20px;background:#181818;font-style:normal;font-size:11px;padding:3px 6px}}
.t10s .t10{{flex:0 0 150px;display:flex;align-items:flex-end}} .t10 b{{font-family:NS;font-weight:900;font-size:110px;line-height:.8;color:#000;-webkit-text-stroke:2px #8c8c8c;margin-right:-8px}}
.t10 div{{flex:0 0 100px;height:150px;border-radius:4px;background:#222 center/cover}}
/* disney */
.dn,.dn .pane{{background:radial-gradient(120% 60% at 50% 0,#1a2a6c 0,#0b1130 45%,#040714 80%);font-family:INS}}
.dn .pane{{background:transparent;inset:34px 0 112px 0}}
.dnbar{{display:flex;align-items:center;height:44px;justify-content:center;position:relative}} .dnbar img{{height:34px}} .dnbar .back{{position:absolute;left:0}} .dnbar .srch{{position:absolute;right:0}}
.dnhero{{height:180px;border-radius:8px;background:#222 center/cover;position:relative;margin-top:6px}}
.dngrad{{position:absolute;inset:0;border-radius:8px;background:linear-gradient(90deg,#040714cc,#0000 60%)}}
.dndots{{position:absolute;bottom:-14px;left:0;right:0;text-align:center}} .dndots i{{display:inline-block;width:6px;height:6px;border-radius:3px;background:#ffffff55;margin:0 3px}} .dndots .on{{background:#fff;width:16px}}
.brands{{display:grid;grid-template-columns:repeat(3,1fr);gap:9px;margin:28px 0 6px}}
.brand{{height:56px;border-radius:8px;border:2px solid #ffffff22;background:linear-gradient(160deg,#30355a,#171b33);display:flex;align-items:center;justify-content:center;font-weight:700;font-size:15px;box-shadow:0 8px 14px #0007}}
.dnrow{{font-weight:700;font-size:15px;margin:16px 0 8px}}
.dncw{{flex:0 0 150px;height:86px;border-radius:6px;background:#222 center/cover;position:relative;box-shadow:0 0 0 2px #ffffff10}}
.dncw i{{position:absolute;left:8px;bottom:6px;height:3px;border-radius:2px;background:#fff;max-width:130px}}
.dnmenu{{position:absolute;left:0;right:0;bottom:64px;height:48px;display:flex;justify-content:space-around;align-items:center;background:#040714;border-top:1px solid #ffffff14;font-family:INS;font-size:13px;color:#cacaca}} .dnmenu .on{{color:#fff;font-weight:700;border-bottom:2px solid #fff;padding-bottom:2px}}
/* title page */
.tphero{{height:230px;background:#222 center 20%/cover;position:relative}} .tb{{position:absolute;top:6px;left:12px;font-size:16px;z-index:2;text-shadow:0 1px 4px #000}}
.tpbody{{padding:0 14px;margin-top:-30px;position:relative}}
.tpname{{font-weight:900;font-size:30px;letter-spacing:.5px}} .tpfacts{{color:#bcbcbc;font-size:12.5px;margin:4px 0 12px}} .tpfacts b{{color:#46d369}} .hd{{border:1px solid #888;border-radius:3px;padding:0 3px;font-size:10px}}
.play.wide{{display:block;margin-bottom:8px}}
.alt{{background:#262626;border-radius:5px;padding:9px 12px;margin-bottom:6px;font-weight:700;font-size:13.5px}} .alt small{{font-weight:500;color:#aaa;margin-left:6px}}
.tpsyn{{font-size:12.5px;line-height:1.45;color:#ddd;margin:8px 0}}
.tpacts{{display:flex;gap:30px;font-size:11px;color:#aaa;text-align:center;margin:6px 4px 12px}} .tpacts span{{line-height:1.6}}
.seasons{{display:flex;gap:16px;font-weight:700;font-size:13px;border-top:1px solid #333;padding-top:10px;margin-bottom:10px;color:#888}} .seasons .on{{color:#fff;border-top:3px solid #e50914;margin-top:-12px;padding-top:9px}}
.ep{{display:flex;gap:10px;margin-bottom:10px;font-size:12.5px}} .ep>div:first-child{{flex:0 0 120px;height:68px;border-radius:4px;background:#222 center/cover}} .ep small{{display:block;color:#999;margin-top:4px}}
</style></head><body>
<h2>Provider spaces on the phone</h2>
<p class="lead">Browse on the phone, play on the TV. Real logos and fonts; artwork as on the TV. Netflix and Disney+ shown; the other four follow their TV skins the same way.</p>
<div class="wall">
<div>{home}<div class="cap"><b>1 · Phone Home.</b> The Apps row (hidden on the phone today) at the top: tap a logo to open that service.</div></div>
<div>{nf}<div class="cap"><b>2 · Netflix.</b> Netflix's phone layout: wordmark, pill menu (TV Shows · Films · My List · Categories), one tall hero card, Continue Watching, Top 10. Opens with a short logo flourish, no sound. ‹ goes back to Home.</div></div>
<div>{dn}<div class="cap"><b>3 · Disney+.</b> The navy glow, the wide banner (its dots really page through titles here), brand tiles, and Disney+'s own menu bar (Home · Series · Films · Watchlist) above Baird's tabs.</div></div>
<div>{title}<div class="cap"><b>4 · A title inside Netflix.</b> The phone's title page in Netflix's style. Play sends it to the TV; Request and other play options sit underneath as alternatives. With nothing to play, Request is the only button.</div></div>
</div></body></html>'''
open(out, "w").write(html)
print("wrote", out, len(html) // 1024, "KB")
