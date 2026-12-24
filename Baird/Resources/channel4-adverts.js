// Installed only on the on-demand document. Media events don't bubble, so use capture
// to catch new clips even when the player replaces or reuses its advert element.
(findVideos, retryMs, limit) => {
    const attempts = new WeakMap();
    function check() {
        const { v, ad } = findVideos();
        if (!ad || !Number.isFinite(v.duration) || !Number.isFinite(ad.duration)
            || ad.duration <= 0 || ad.duration >= v.duration || ad.seeking) return;

        const now = performance.now();
        let clip = attempts.get(ad);
        if (!clip || clip.src !== ad.currentSrc) {
            clip = { src: ad.currentSrc, count: 0, next: 0, until: 0 };
            attempts.set(ad, clip);
        }
        if (clip.count >= limit || now < clip.next || ad.currentTime >= ad.duration - 0.1) return;
        clip.count++;
        clip.next = now + retryMs;
        try {
            ad.currentTime = ad.duration;
            // Keep the last programme frame during the seek. If it stalls, show the player again.
            clip.until = now + 1000;
        } catch (_) { /* The media source may have changed during the seek. */ }
    }
    for (const event of ['play', 'loadedmetadata', 'playing', 'durationchange']) {
        document.addEventListener(event, e => { if (e.target instanceof HTMLVideoElement) check(); }, true);
    }
    document.addEventListener('ended', e => attempts.delete(e.target), true);
    return { check, skipping(video) {
        const clip = attempts.get(video);
        return clip && clip.src === video.currentSrc && performance.now() < clip.until;
    } };
}
