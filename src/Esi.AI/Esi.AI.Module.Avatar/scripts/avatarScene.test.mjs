import assert from "node:assert/strict";
import test from "node:test";
import {
    applyVisemeWeights,
    calculateVisemeWeightsAtTime,
    findIdleClip,
    findVisemeMorphs,
    isPlaybackGenerationCurrent,
    replacePlaybackFrames,
    renderWhileSpeaking
} from "./avatarScene.js";

const visemeIds = [
    "viseme_sil",
    "viseme_PP",
    "viseme_FF",
    "viseme_TH",
    "viseme_DD",
    "viseme_kk",
    "viseme_CH",
    "viseme_SS",
    "viseme_nn",
    "viseme_RR",
    "viseme_aa",
    "viseme_E",
    "viseme_I",
    "viseme_O",
    "viseme_U"
];

function createVisemeMorphs() {
    return Object.fromEntries(visemeIds.map((id) => [id, [{
        influences: [0],
        index: 0
    }]]));
}

test("calculateVisemeWeightsAtTime interpolates against playback time", () => {
    const frames = [
        {
            offsetMilliseconds: 0,
            durationMilliseconds: 100,
            weights: [0, 1, ...new Array(13).fill(0)]
        },
        {
            offsetMilliseconds: 100,
            durationMilliseconds: 100,
            weights: [0, 0, 1, ...new Array(12).fill(0)]
        }
    ];

    const weights = calculateVisemeWeightsAtTime(frames, 50);

    assert.equal(weights[1], 0.5);
    assert.equal(weights[2], 0.5);
});

test("calculateVisemeWeightsAtTime returns neutral before playback", () => {
    const frames = [{
        offsetMilliseconds: 0,
        durationMilliseconds: 100,
        weights: [0, 1, ...new Array(13).fill(0)]
    }];

    const weights = calculateVisemeWeightsAtTime(frames, -1);

    assert.equal(weights[0], 1);
    assert.equal(weights.slice(1).every((value) => value === 0), true);
});

test("applyVisemeWeights updates every mesh that owns a channel", () => {
    const influences = [0, 0];
    const secondInfluences = [0];
    const visemeMorphs = Object.fromEntries(visemeIds.map((id) => [id, [{
        influences,
        index: id === "viseme_PP" ? 1 : 0
    }]]));
    visemeMorphs.viseme_PP.push({
        influences: secondInfluences,
        index: 0
    });
    const weights = new Array(15).fill(0);
    weights[1] = 0.75;

    applyVisemeWeights({ visemeMorphs }, weights);

    assert.equal(influences[1], 0.75);
    assert.equal(secondInfluences[0], 0.75);
    assert.equal(influences[0], 0);
});

test("applyVisemeWeights rejects incomplete channel contracts", () => {
    assert.throws(
        () => applyVisemeWeights({ visemeMorphs: {} }, new Array(15).fill(0)),
        /Cannot apply viseme weights/);
});

test("findVisemeMorphs rejects a model without all Oculus channels", () => {
    const mesh = {
        isMesh: true,
        morphTargetDictionary: { viseme_PP: 0 },
        morphTargetInfluences: [0]
    };
    const model = { traverse: (callback) => callback(mesh) };

    assert.throws(
        () => findVisemeMorphs(model),
        /missing Oculus viseme morph targets/);
});

test("findVisemeMorphs accepts the explicit GNM morph mapping", () => {
    const names = [
        "viseme_MBP",
        "viseme_FV",
        "viseme_TH",
        "viseme_TDN",
        "viseme_KG",
        "viseme_CHSH",
        "viseme_SZ",
        "viseme_L",
        "viseme_R",
        "vowel_AA",
        "vowel_EH",
        "vowel_IH",
        "vowel_OH",
        "vowel_OO"
    ];
    const mesh = {
        isMesh: true,
        morphTargetDictionary: Object.fromEntries(names.map((name, index) => [name, index])),
        morphTargetInfluences: new Array(names.length).fill(0)
    };
    const model = { traverse: (callback) => callback(mesh) };

    const morphs = findVisemeMorphs(model);

    assert.equal(morphs.viseme_sil.length, 0);
    assert.equal(morphs.viseme_PP.length, 1);
    assert.equal(morphs.viseme_U.length, 1);
});

test("findVisemeMorphs accepts exact Rocketbox Oculus morph names", () => {
    const names = visemeIds.filter((name) => name !== "viseme_sil");
    const mesh = {
        isMesh: true,
        morphTargetDictionary: Object.fromEntries(names.map((name, index) => [name, index])),
        morphTargetInfluences: new Array(names.length).fill(0)
    };
    const model = { traverse: (callback) => callback(mesh) };

    const morphs = findVisemeMorphs(model);

    assert.equal(morphs.viseme_sil.length, 0);
    assert.equal(morphs.viseme_PP.length, 1);
    assert.equal(morphs.viseme_U.length, 1);
});

test("isPlaybackGenerationCurrent_ConsecutiveTurnsInSameLanguage_ReturnsTrue", () => {
    assert.equal(isPlaybackGenerationCurrent(1, 1), true);
});

test("isPlaybackGenerationCurrent_OlderLanguageGeneration_ReturnsFalse", () => {
    assert.equal(isPlaybackGenerationCurrent(2, 1), false);
});

test("replacePlaybackFrames replaces a neutral timeline during playback", () => {
    const state = {
        playback: {
            frames: [{
                offsetMilliseconds: 0,
                durationMilliseconds: 100,
                weights: [1, ...new Array(14).fill(0)]
            }]
        }
    };
    const replacement = [{
        offsetMilliseconds: 0,
        durationMilliseconds: 100,
        weights: [0, 1, ...new Array(13).fill(0)]
    }];

    assert.equal(replacePlaybackFrames(state, replacement), true);
    assert.equal(state.playback.frames[0].weights[1], 1);
});

test("findIdleClip accepts only a valid embedded idle animation", () => {
    const invalid = [
        { name: "idle", duration: 0, tracks: [{}] },
        { name: "walk", duration: 1, tracks: [{}] },
        { name: "idle", duration: 1, tracks: [] }
    ];
    const valid = { name: "idle", duration: 15.5, tracks: [{}, {}] };

    assert.equal(findIdleClip(invalid), null);
    assert.equal(findIdleClip([...invalid, valid]), valid);
});

test("renderWhileSpeaking applies frames from AudioContext time", () => {
    const originalRequestAnimationFrame = globalThis.requestAnimationFrame;
    globalThis.requestAnimationFrame = () => 1;
    const visemeMorphs = createVisemeMorphs();
    let renderCount = 0;
    const state = {
        playback: {
            startTime: 1,
            frames: [
                {
                    offsetMilliseconds: 0,
                    durationMilliseconds: 100,
                    weights: [0, 1, ...new Array(13).fill(0)]
                },
                {
                    offsetMilliseconds: 100,
                    durationMilliseconds: 100,
                    weights: [0, 0, 1, ...new Array(12).fill(0)]
                }
            ]
        },
        animationFrame: null,
        lastRenderTime: 0,
        audioContext: { currentTime: 1.05 },
        visemeMorphs,
        renderer: { render: () => renderCount++ },
        scene: {},
        camera: {}
    };

    try {
        renderWhileSpeaking(state, 100);

        assert.ok(Math.abs(visemeMorphs.viseme_PP[0].influences[0] - 0.5) < 1e-6);
        assert.ok(Math.abs(visemeMorphs.viseme_FF[0].influences[0] - 0.5) < 1e-6);
        assert.equal(renderCount, 1);
    } finally {
        if (originalRequestAnimationFrame === undefined) {
            delete globalThis.requestAnimationFrame;
        } else {
            globalThis.requestAnimationFrame = originalRequestAnimationFrame;
        }
    }
});
