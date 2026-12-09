# Provider assets: where each came from

Personal, non-commercial project; the services' own assets are bundled (see spec, Licensing). Fetched 2026-12-08.
Bundled under `Baird/Assets/`, exposed via `Baird.NewUi.Theme.ProviderAssets`.

## Logos (`Providers/<key>.png`)
Copied unchanged from `logo-<key>.png` in this directory (300x300) for netflix, disney, iplayer, itvx, channel4, prime.

## Wordmarks (`Providers/<key>-wordmark.png`, transparent, 160 px tall)
Rasterised with `rsvg-convert -h 160` from Wikimedia SVGs (disney: `-w 804`, its opening size, 804x437; itvx: `-w 596`, 596x201). None bundled for iplayer, channel4.
- netflix: https://commons.wikimedia.org/wiki/Special:FilePath/Netflix_2015_logo.svg
- prime: https://commons.wikimedia.org/wiki/Special:FilePath/Prime_Video_logo_(2024).svg (blue "prime video" with smile)
- itvx: https://en.wikipedia.org/wiki/Special:FilePath/ITVX_logo.svg
  (sha256 952bfe73…8038; lime #DEEB52, used unchanged). Re-rasterised at `-w 596` (596x201) on 2026-12-09 for the
  cinematic opening, which shows it 596 px wide, as the mockup does at 1080p (the `-h 160` raster was reproduced
  byte-for-byte from the same SVG first, to confirm the recipe). The space header still shows it at its fixed height.
- disney: https://commons.wikimedia.org/wiki/File:Disney%2B_logo.svg (original https://upload.wikimedia.org/wikipedia/commons/3/3e/Disney%2B_logo.svg,
  1041x565, sha256 ad0ea07c…6140; Commons lists it as public domain, by Disney Enterprises). The original is dark blue with a
  blue gradient arc; for the dark ground every colour was set to white and the arc gradient's last `stop-opacity="0"` to 1
  (`sed -E 's/#[0-9a-fA-F]{6}/#ffffff/g; s/stop-opacity="0"/stop-opacity="1"/'`) before rasterising (fetched 2026-12-08;
  re-rasterised at `-w 804` on 2026-12-09 for the cinematic opening, which shows it 804 px wide, as the mockup does at 1080p).
  Used by the space header and the Disney+ opening (also as its black silhouette's mask).
  - `disney-wordmark-glow.png` (868x501): the opening's soft glow round the silver wordmark (the mockup's CSS
    `drop-shadow(0 0 8px rgba(200,250,255,.6))` at 2x), made once with PIL: the wordmark's alpha, padded 32 px each side,
    Gaussian-blurred (radius 8), scaled by 0.6, as the alpha of a (200, 250, 255) fill.

## Fonts (`Fonts/Providers/`)
All fetched as woff/woff2 from the services' own sites and converted to TTF/OTF with fontTools (brotli); no outline changes.
- Netflix Sans (Regular, Bold; Medium and Black as separate families "Netflix Sans Medium"/"Netflix Sans Black"):
  https://assets.nflxext.com/ffe/siteui/fonts/netflix-sans/v3/NetflixSans_W_{Rg,Md,Bd,Blk}.woff2.
  The name table was stripped in the web font, so family/style names were rewritten so Avalonia can find them.
- BBC Reith Sans (Regular, Bold): https://static.files.bbci.co.uk/fonts/reith/2.610/BBCReithSans_W_{Rg,Bd}.woff2.
  Name table stripped too; names rewritten.
- Amazon Ember (Regular, Bold): https://m.media-amazon.com/images/I/5167G3DwWTL.woff2 and .../51J9qU3t-IL.woff2 (from primevideo.com CSS).
- Inspire (Disney+'s typeface; Regular TTF, Bold is CFF so saved as .otf):
  https://static-assets.bamgrid.com/fonts/inspire/Inspire-{Regular,Bold}.*.woff2 (from disneyplus.com).

### Fallbacks used
- ITVX: itv.com / itvx.com were unreachable from here (connection reset), so no ITV font; uses Instrument Sans.
- Channel 4: its font host (fonts.channel4.com) returned Access Denied to a plain request; not worked around;
  uses Instrument Sans.

## Sounds (`Sounds/`)
- netflix-tadum.wav: https://www.myinstants.com/media/sounds/netflix-tudum-mfc.mp3, converted with
  `ffmpeg -ar 48000 -ac 2` to WAV. 2026-12-08: trimmed from 3.60 s to 2.80 s with a 0.35 s raised-cosine fade-out
  (Python `wave`, 16-bit stereo 48 kHz) so it is audible (above -50 dBFS RMS, 25 ms windows) until ~2.725 s, matching the N
  opening (2.75 s). Beats: "ta" onset ~0.39 s, "dum" ~0.54 s, then a swell peaking ~2.2–2.5 s. Copied to the output directory as Content (not an Avalonia resource) so `pw-play` can open it.
  2026-12-09 (cinematic openings): re-cut to 0–2.8 s with a 0.3 s fade-out, the Netflix opening's length.
  2026-12-09 (longer openings): replaced with a cut of the Netflix ident 6Jg_rkKtJgo, 0–4.0 s with a 0.5 s fade-out
  (48 kHz stereo 16-bit), the opening's new length; its swell decays naturally, audible (as above) to ~3.4 s.
- opening-disney.wav, opening-itvx.wav, opening-channel4.wav, opening-prime.wav (2026-12-09): cut with ffmpeg from the
  YouTube idents used as the cinematic openings' references (personal project), 20 ms fade-in, fade-out of the given
  length, 48 kHz stereo 16-bit WAV, each as long as its opening:
  - disney: Disney+ EWxFJlPN8Iw, from 0.75 s for 3.5 s (0.6 s fade-out).
  - itvx: ITVX iL6Os0J5oV8, from 0.45 s for 3.0 s (0.6 s fade-out).
  - channel4: All 4 SyVglkHmAJA, from 1.3 s for 3.2 s (0.5 s fade-out).
  - prime: Prime Video QJNynN61wHA, from 1.2 s for 3.4 s (0.6 s fade-out).
  2026-12-09 (longer openings, at the real idents' own pace): re-cut from the same clips, 48 kHz stereo 16-bit, each as
  long as its opening: disney from 0.75 s for 4.9 s (0.5 s fade-out); itvx 0–4.1 s (0.4 s); channel4 0–4.8 s (0.4 s);
  prime 0–5.2 s (0.5 s). Each is audible into its opening's last 0.7 s, never past its end.
  BBC iPlayer has none (its 2022 ident, G2230WJxX24, is silent). See `../2026-12-09-cinematic-openings-design.md` (Sources).
