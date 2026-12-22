import assert from "node:assert/strict";
import test from "node:test";
import { renderWhileSpeaking } from "./avatarScene.js";

test("speech animation moves the jaw when reduced motion is preferred", () => {
    const originalRequestAnimationFrame = globalThis.requestAnimationFrame;
    const frames = [];
    globalThis.requestAnimationFrame = (callback) => {
        frames.push(callback);
        return frames.length;
    };

    try {
        const influences = [0];
        let renderCount = 0;
        const state = {
            speaking: true,
            reduceMotion: true,
            animationFrame: null,
            lastRenderTime: 0,
            mouthMorph: { influences, index: 0 },
            renderer: { render: () => renderCount++ },
            scene: {},
            camera: {}
        };

        renderWhileSpeaking(state, 100);

        assert.equal(frames.length, 1);
        assert.ok(influences[0] > 0);
        assert.equal(renderCount, 1);
    } finally {
        if (originalRequestAnimationFrame === undefined) {
            delete globalThis.requestAnimationFrame;
        } else {
            globalThis.requestAnimationFrame = originalRequestAnimationFrame;
        }
    }
});
