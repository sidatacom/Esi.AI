const activeSessions = new Map();

export async function start(sampleRate, maximumChunkBytes, dotNetReference) {
    if (activeSessions.has(dotNetReference)) {
        throw new Error("The avatar microphone is already active.");
    }
    if (!Number.isInteger(sampleRate) || sampleRate !== 16000) {
        throw new Error("The avatar microphone requires 16 kHz mono PCM16.");
    }
    if (!Number.isInteger(maximumChunkBytes) || maximumChunkBytes <= 0 || maximumChunkBytes % 2 !== 0) {
        throw new Error("The avatar microphone chunk limit is invalid.");
    }

    const stream = await navigator.mediaDevices.getUserMedia({
        audio: {
            channelCount: 1,
            echoCancellation: true,
            noiseSuppression: true,
            autoGainControl: true
        },
        video: false
    });
    const audioContext = new AudioContext({ sampleRate });
    await audioContext.resume();
    if (audioContext.sampleRate !== sampleRate) {
        stream.getTracks().forEach((track) => track.stop());
        await audioContext.close();
        throw new Error(`The browser did not provide the required ${sampleRate} Hz audio context.`);
    }

    const workletUrl = new URL(
        "./avatarMicrophone.worklet.js",
        import.meta.url);
    await audioContext.audioWorklet.addModule(workletUrl);
    const processor = new AudioWorkletNode(
        audioContext,
        "avatar-microphone-processor",
        {
            numberOfInputs: 1,
            numberOfOutputs: 0,
            processorOptions: {
                chunkSamples: Math.floor(sampleRate / 10),
                maximumChunkBytes
            }
        });
    const source = audioContext.createMediaStreamSource(stream);
    source.connect(processor);
    let queue = Promise.resolve();
    let stopped = false;
    processor.port.onmessage = (event) => {
        if (stopped || !(event.data instanceof ArrayBuffer)) {
            return;
        }

        const pcm = new Uint8Array(event.data);
        queue = queue
            .then(() => {
                if (!stopped) {
                    return dotNetReference.invokeMethodAsync("OnMicrophoneChunkAsync", pcm);
                }
            })
            .catch(async (error) => {
                stopped = true;
                try {
                    await dotNetReference.invokeMethodAsync(
                        "OnMicrophoneErrorAsync",
                        error instanceof Error ? error.message : String(error));
                } catch (reportError) {
                    console.error("Could not report avatar microphone failure.", reportError);
                }
            });
    };
    activeSessions.set(dotNetReference, {
        audioContext,
        processor,
        source,
        stream,
        stop() {
            stopped = true;
            processor.port.close();
            processor.disconnect();
            source.disconnect();
            stream.getTracks().forEach((track) => track.stop());
            return audioContext.close();
        }
    });
}

export async function stop(dotNetReference) {
    const session = activeSessions.get(dotNetReference);
    if (!session) {
        return;
    }

    activeSessions.delete(dotNetReference);
    await session.stop();
}
