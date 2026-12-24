// Run with node --test Baird.Tests/Services/channel4-adverts.test.mjs
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const script = readFileSync(new URL('../../Baird/Resources/channel4-adverts.js', import.meta.url), 'utf8');

function player() {
    class Video {
        constructor(duration) { this.duration = duration; this.currentTime = 0; this.currentSrc = 'a'; }
    }
    const v = new Video(1200), ad = new Video(30);
    const handlers = {};
    let now = 0;
    const install = runInNewContext(script, {
        HTMLVideoElement: Video,
        performance: { now: () => now },
        document: { addEventListener(event, handler, capture) {
            assert.equal(capture, true);
            handlers[event] = handler;
        } },
    });
    const skipper = install(() => ({ v, ad }), 3000, 3);
    return { v, ad, skipper, fire: event => handlers[event]({ target: ad }), advance: ms => now += ms };
}

test('back-to-back clips in one video element skip before the next poll', () => {
    const { v, ad, skipper, fire } = player();
    fire('play');
    assert.equal(ad.currentTime, 30);
    assert.ok(skipper.skipping(ad));
    ad.currentSrc = 'b';
    ad.currentTime = 0;
    fire('loadedmetadata');
    assert.equal(ad.currentTime, 30);
    assert.equal(v.currentTime, 0);
});

test('a repeated event and the fallback poll share the retry budget', () => {
    const { ad, skipper, fire, advance } = player();
    for (let i = 0; i < 3; i++) {
        fire('playing');
        assert.equal(ad.currentTime, 30);
        ad.currentTime = 0;
        skipper.check();
        assert.equal(ad.currentTime, 0);
        advance(3000);
        assert.ok(!skipper.skipping(ad));
    }
    fire('playing');
    assert.equal(ad.currentTime, 0);
    fire('ended');
    fire('play');
    assert.equal(ad.currentTime, 30);
});

test('no seek until there is a distinct shorter video with a known duration', () => {
    const { v, ad, fire } = player();
    for (const length of [NaN, Infinity, 0, v.duration]) {
        ad.duration = length;
        fire('play');
        assert.equal(ad.currentTime, 0);
    }
    ad.duration = 15;
    fire('durationchange');
    assert.equal(ad.currentTime, 15);
});
