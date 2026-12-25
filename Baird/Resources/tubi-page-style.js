/**
 * Injected into a Tubi film or episode page when Baird draws the HUD itself (Baird's transparent window is on top and keeps keyboard
 * focus). The page then shows only the video: every other element is made invisible (Tubi's controls, header, the rest of the
 * page), the page's scrollbar and the pointer are hidden, and the video that plays fills the window.
 *
 * Measured on the Pi (2026-12-25): the programme is one blob: video on the page. Should an advert ever play in another video element,
 * the video that is playing is the one marked (every 250 ms) and shown. visibility, not display: the page stays laid out, so the
 * player keeps working.
 */
(function() {
    if (window.__bairdTubiStyle) return true;
    window.__bairdTubiStyle = true;

    const styleEl = document.createElement('style');
    styleEl.id = 'baird-page-style';
    styleEl.textContent = [
        '* { cursor: none !important; }',
        'html, body { background: #000 !important; overflow: hidden !important; scrollbar-width: none !important; }',
        '::-webkit-scrollbar { display: none !important; }',
        'body * { visibility: hidden !important; }',
        'video.baird-tubi-video { visibility: visible !important; position: fixed !important; left: 0 !important; top: 0 !important;',
        '  width: 100vw !important; height: 100vh !important; object-fit: contain !important; z-index: 2147483647 !important;',
        '  background: #000 !important; transform: none !important; }',
    ].join('\n');
    document.head.appendChild(styleEl);

    const mark = () => {
        const vids = [...document.querySelectorAll('video')];
        const live = vids.filter((v) => v.readyState > 0 && v.currentSrc && !v.ended);
        const shown = live.find((v) => !v.paused) || live.find((v) => v.currentSrc.startsWith('blob:')) || live[0] || null;
        vids.forEach((v) => v.classList.toggle('baird-tubi-video', v === shown));
    };
    mark();
    window.__bairdTubiStyleTimer = setInterval(mark, 250);
    console.log('[Baird] Tubi page style applied.');
    return true;
})();
