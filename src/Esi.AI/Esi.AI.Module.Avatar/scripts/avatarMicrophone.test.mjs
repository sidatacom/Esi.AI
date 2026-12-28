import assert from "node:assert/strict";
import test from "node:test";
import { start, stop } from "../wwwroot/js/avatarMicrophone.js";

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

test("microphone start forwards exact PCM16 chunks and stop releases resources", async () => {
    const originalAudioContext = globalThis.AudioContext;
    const originalAudioWorkletNode = globalThis.AudioWorkletNode;
    const originalNavigatorDescriptor = Object.getOwnPropertyDescriptor(globalThis, "navigator");
    const track = { stopCount: 0, stop() { this.stopCount++; } };
    const stream = { getTracks: () => [track] };
    const calls = [];
    const dotNetReference = {};
    dotNetReference.invokeMethodAsync = async (name, pcm) => calls.push([name, pcm]);
    globalThis.AudioContext = FakeAudioContext;
    globalThis.AudioWorkletNode = FakeAudioWorkletNode;
    Object.defineProperty(globalThis, "navigator", {
        configurable: true,
        value: {
        mediaDevices: {
            getUserMedia: async () => stream
        }
        }
    });

    try {
        await start(16000, 3200, dotNetReference);
        const context = FakeAudioContext.instances.at(-1);
        const node = FakeAudioWorkletNode.instances.at(-1);

        assert.equal(context.resumed, true);
        assert.equal(node.name, "avatar-microphone-processor");
        assert.equal(node.options.processorOptions.chunkSamples, 1600);
        const pcm = new ArrayBuffer(3200);
        node.port.onmessage({ data: pcm });
        await new Promise((resolve) => setTimeout(resolve, 0));

        assert.equal(calls.length, 1);
        assert.equal(calls[0][0], "OnMicrophoneChunkAsync");
        assert.equal(calls[0][1].byteLength, 3200);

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
