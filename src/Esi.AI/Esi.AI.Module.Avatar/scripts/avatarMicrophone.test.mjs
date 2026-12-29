import assert from "node:assert/strict";
import test from "node:test";
import {
    getPreferredSystemPrompt,
    setMuted,
    getPreferredDefaultLocale,
    getPreferredModelConfigurationId,
    getPreferredSynthesisSettings,
    setPreferredModelConfigurationId,
    setPreferredDefaultLocale,
    setPreferredSynthesisSettings,
    start,
    stop
} from "../wwwroot/js/avatarMicrophone.js";

class FakeAudioContext {
    static instances = [];

    constructor(options) {
        this.sampleRate = options.sampleRate;
        this.audioWorklet = { addModule: async () => {} };
        this.resumed = false;
        this.closed = false;
        FakeAudioContext.instances.push(this);
    }

    async resume() {
        this.resumed = true;
    }

    createMediaStreamSource() {
        return {
            connect() {},
            disconnect() {}
        };
    }

    async close() {
        this.closed = true;
    }
}

class FakeAudioWorkletNode {
    static instances = [];

    constructor(audioContext, name, options) {
        this.audioContext = audioContext;
        this.name = name;
        this.options = options;
        this.port = {
            closed: false,
            onmessage: null,
            close: () => {
                this.port.closed = true;
            }
        };
        this.disconnected = false;
        FakeAudioWorkletNode.instances.push(this);
    }

    disconnect() {
        this.disconnected = true;
    }
}

function withLocalStorage(action) {
    const originalDescriptor = Object.getOwnPropertyDescriptor(globalThis, "localStorage");
    const values = new Map();
    Object.defineProperty(globalThis, "localStorage", {
        configurable: true,
        value: {
            getItem: (key) => values.get(key) ?? null,
            setItem: (key, value) => values.set(key, value),
            removeItem: (key) => values.delete(key)
        }
    });

    try {
        action(values);
    } finally {
        if (originalDescriptor) {
            Object.defineProperty(globalThis, "localStorage", originalDescriptor);
        } else {
            delete globalThis.localStorage;
        }
    }
}

test("synthesis settings persist every Supertonic control", () => withLocalStorage(() => {
    setPreferredSynthesisSettings({
        speakerId: 3,
        lengthScale: 1.08,
        noiseScale: 0.42,
        noiseWScale: 0.25,
        normalizeAudio: false,
        volume: 0.9,
        sentenceSilence: 0.15,
        inferenceSteps: 10
    });
    assert.deepEqual(getPreferredSynthesisSettings(), {
        speakerId: 3,
        lengthScale: 1.08,
        noiseScale: 0.42,
        noiseWScale: 0.25,
        normalizeAudio: false,
        volume: 0.9,
        sentenceSilence: 0.15,
        inferenceSteps: 10
    });
}));

test("model configuration id persists for Avatar loading", () => withLocalStorage(() => {
    const configurationId = "6e17d85b-2e91-4074-995f-28acca4a8fb1";
    setPreferredModelConfigurationId(configurationId);
    assert.equal(getPreferredModelConfigurationId(), configurationId);
}));

test("default locale starts German and persists another locale", () => withLocalStorage(() => {
    assert.equal(getPreferredDefaultLocale(), "de-DE");
    setPreferredDefaultLocale("en-GB");
    assert.equal(getPreferredDefaultLocale(), "en-GB");
}));

test("default system prompt contains the complete reception triage flow", () => withLocalStorage(() => {
    const prompt = getPreferredSystemPrompt();
    assert.match(prompt, /Version 1/);
    assert.match(prompt, /Version 2/);
    assert.match(prompt, /Version 3/);
    assert.match(prompt, /Erzaehle nur eine der drei Versionen/);
}));

test("legacy default system prompt is migrated without overwriting custom roles", () => withLocalStorage((values) => {
    values.set(
        "esi-ai.avatar.systemPrompt",
        "Du bist der freundliche digitale Empfangsassistent von Esi.AI. Begruessen Sie Gaeste knapp, professionell und hilfsbereit.");
    assert.match(getPreferredSystemPrompt(), /Version 1/);

    values.set("esi-ai.avatar.systemPrompt", "Mein bewusst angepasster Empfang.");
    assert.equal(getPreferredSystemPrompt(), "Mein bewusst angepasster Empfang.");
}));

test("microphone start forwards exact PCM16 chunks and live levels, then releases resources", async () => {
    const originalAudioContext = globalThis.AudioContext;
    const originalAudioWorkletNode = globalThis.AudioWorkletNode;
    const originalNavigatorDescriptor = Object.getOwnPropertyDescriptor(globalThis, "navigator");
    const track = { stopCount: 0, stop() { this.stopCount++; } };
    const stream = { getTracks: () => [track] };
    const calls = [];
    let requestedConstraints = null;
    const dotNetReference = {};
    dotNetReference.invokeMethodAsync = async (name, ...args) => calls.push([name, ...args]);
    globalThis.AudioContext = FakeAudioContext;
    globalThis.AudioWorkletNode = FakeAudioWorkletNode;
    Object.defineProperty(globalThis, "navigator", {
        configurable: true,
        value: {
        mediaDevices: {
            getUserMedia: async (constraints) => {
                requestedConstraints = constraints;
                return stream;
            }
        }
        }
    });

    try {
        await start(16000, 3200, dotNetReference, "rdp-microphone");
        const context = FakeAudioContext.instances.at(-1);
        const node = FakeAudioWorkletNode.instances.at(-1);

        assert.equal(context.resumed, true);
        assert.equal(node.name, "avatar-microphone-processor");
        assert.equal(node.options.processorOptions.chunkSamples, 1600);
        assert.equal(requestedConstraints.audio.deviceId.exact, "rdp-microphone");
        assert.equal(requestedConstraints.audio.echoCancellation, true);
        assert.equal(requestedConstraints.audio.noiseSuppression, false);
        assert.equal(requestedConstraints.audio.autoGainControl, false);
        const pcm = new ArrayBuffer(3200);
        node.port.onmessage({ data: { pcm, rms: 0.25, peak: 0.75 } });
        await new Promise((resolve) => setTimeout(resolve, 0));

        assert.equal(calls.length, 2);
        assert.equal(calls[0][0], "OnMicrophoneLevelAsync");
        assert.equal(calls[0][1], 0.25);
        assert.equal(calls[0][2], 0.75);
        assert.equal(calls[1][0], "OnMicrophoneChunkAsync");
        assert.equal(calls[1][1].byteLength, 3200);

        setMuted(dotNetReference, true);
        const mutedPcm = new ArrayBuffer(3200);
        node.port.onmessage({ data: { pcm: mutedPcm, rms: 0.1, peak: 0.2 } });
        await new Promise((resolve) => setTimeout(resolve, 0));
        assert.equal(calls.filter((call) => call[0] === "OnMicrophoneChunkAsync").length, 1);

        node.port.onmessage({ data: { pcm: mutedPcm, rms: 0.3, peak: 0.8 } });
        await new Promise((resolve) => setTimeout(resolve, 0));
        assert.equal(calls.filter((call) => call[0] === "OnMicrophoneChunkAsync").length, 2);

        await stop(dotNetReference);
        assert.equal(track.stopCount, 1);
        assert.equal(node.disconnected, true);
        assert.equal(node.port.closed, true);
        assert.equal(context.closed, true);
    } finally {
        globalThis.AudioContext = originalAudioContext;
        globalThis.AudioWorkletNode = originalAudioWorkletNode;
        if (originalNavigatorDescriptor) {
            Object.defineProperty(globalThis, "navigator", originalNavigatorDescriptor);
        } else {
            delete globalThis.navigator;
        }
        FakeAudioContext.instances = [];
        FakeAudioWorkletNode.instances = [];
    }
});
