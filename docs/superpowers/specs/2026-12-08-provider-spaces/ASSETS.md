# Provider assets: where each came from

Personal, non-commercial project; the services' own assets are bundled (see spec, Licensing). Fetched 2026-12-08.
Bundled under `Baird/Assets/`, exposed via `Baird.NewUi.Theme.ProviderAssets`.

## Logos (`Providers/<key>.png`)
Copied unchanged from `logo-<key>.png` in this directory (300x300) for netflix, disney, iplayer, itvx, channel4, prime.

## Wordmarks (`Providers/<key>-wordmark.png`, transparent, 160 px tall)
Rasterised with `rsvg-convert -h 160` from Wikimedia SVGs. None bundled for disney, iplayer, channel4.
- netflix: https://commons.wikimedia.org/wiki/Special:FilePath/Netflix_2015_logo.svg
- prime: https://commons.wikimedia.org/wiki/Special:FilePath/Prime_Video_logo_(2024).svg (blue "prime video" with smile)
- itvx: https://en.wikipedia.org/wiki/Special:FilePath/ITVX_logo.svg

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
  `ffmpeg -ar 48000 -ac 2` to WAV. Copied to the output directory as Content (not an Avalonia resource) so `pw-play` can open it.
  No opening sounds sourced for the other services.
