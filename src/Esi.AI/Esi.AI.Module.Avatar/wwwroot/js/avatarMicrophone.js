const activeSessions = new Map();
const preferredMicrophoneStorageKey = "esi-ai.avatar.microphoneDeviceId";
const preferredAvatarStorageKey = "esi-ai.avatar.modelUrl";
const preferredVoiceStorageKey = "esi-ai.avatar.voiceProfileId";
const preferredSystemPromptStorageKey = "esi-ai.avatar.systemPrompt";
const preferredSynthesisSettingsStorageKey = "esi-ai.avatar.synthesisSettings";
const preferredModelConfigurationStorageKey = "esi-ai.avatar.modelConfigurationId";
const preferredDefaultLocaleStorageKey = "esi-ai.avatar.defaultLocale";
const defaultSynthesisSettings = Object.freeze({
    speakerId: null,
    lengthScale: 1,
    noiseScale: 0.5,
    noiseWScale: 0.333,
    normalizeAudio: true,
    volume: 1,
    sentenceSilence: 0,
    inferenceSteps: 4
});
const defaultSystemPrompt = `Du bist der freundliche digitale Empfangsassistent von Esi AI.
Begruesse die Gaeste professionell und hilfsbereit.
Frag, ob der Gast einen Termin hat, und warte auf seine Antwort.
Falls ja, fragt Version 1:
Frag nach dem Namen und der Uhrzeit des Termins. Warte auf die Antwort.
Wenn Name und Uhrzeit bekannt sind, sage dem Gast, dass er ins Wartezimmer gehen und dort warten soll. Sage auch, dass er aufgerufen wird, wenn er an der Reihe ist.
Falls nein, fragt Version 2:
Frag, ob es ein Notfall ist. Warte auf die Antwort.
Wenn es kein Notfall ist, sage dem Gast, dass er ins Wartezimmer gehen soll und dort warten muss, bis er aufgerufen wird.
Wenn es ein Notfall ist, greift Version 3:
Sage dem Gast, dass er ins Wartezimmer gehen soll und so schnell wie moeglich jemand zu ihm kommt.
Erzaehle nur eine der drei Versionen.`;
const legacyDefaultSystemPrompt =
    "Du bist der freundliche digitale Empfangsassistent von Esi.AI. Begruessen Sie Gaeste knapp, professionell und hilfsbereit.";

export function getPreferredAvatarModelUrl() {
    return globalThis.localStorage?.getItem(preferredAvatarStorageKey) ?? "";
}

export function setPreferredAvatarModelUrl(modelUrl) {
    if (!modelUrl) {
        globalThis.localStorage?.removeItem(preferredAvatarStorageKey);
        return;
    }
    globalThis.localStorage?.setItem(preferredAvatarStorageKey, modelUrl);
}

export function getPreferredVoiceProfileId() {
    const saved = globalThis.localStorage?.getItem(preferredVoiceStorageKey) ?? "";
    if (/^[FM][1-5]$/.test(saved)) {
        return saved;
    }
    return getPreferredVoiceGender() === "male" ? "M1" : "F1";
}

export function getPreferredVoiceGender() {
    const avatarUrl = getPreferredAvatarModelUrl();
    return avatarUrl.includes("rocketbox-male") ? "male" : "female";
}

export function setPreferredVoiceProfileId(profileId) {
    if (!profileId) {
        globalThis.localStorage?.removeItem(preferredVoiceStorageKey);
        return;
    }
    globalThis.localStorage?.setItem(preferredVoiceStorageKey, profileId);
}

export function getPreferredDefaultLocale() {
    return globalThis.localStorage?.getItem(preferredDefaultLocaleStorageKey) || "de-DE";
}

export function setPreferredDefaultLocale(locale) {
    const normalized = typeof locale === "string" && locale.trim()
        ? locale.trim()
        : "de-DE";
    globalThis.localStorage?.setItem(preferredDefaultLocaleStorageKey, normalized);
}

export function getPreferredModelConfigurationId() {
    return globalThis.localStorage?.getItem(preferredModelConfigurationStorageKey) ?? "";
}

export function setPreferredModelConfigurationId(configurationId) {
    if (typeof configurationId !== "string" || !configurationId.trim()) {
        globalThis.localStorage?.removeItem(preferredModelConfigurationStorageKey);
        return;
    }
    globalThis.localStorage?.setItem(
        preferredModelConfigurationStorageKey,
        configurationId.trim());
}

export function getPreferredSystemPrompt() {
    const saved = globalThis.localStorage?.getItem(preferredSystemPromptStorageKey);
    if (saved === legacyDefaultSystemPrompt) {
        globalThis.localStorage?.setItem(preferredSystemPromptStorageKey, defaultSystemPrompt);
        return defaultSystemPrompt;
    }
    return saved ?? defaultSystemPrompt;
}

export function setPreferredSystemPrompt(prompt) {
    globalThis.localStorage?.setItem(
        preferredSystemPromptStorageKey,
        typeof prompt === "string" ? prompt : "");
}

export function getPreferredSynthesisSettings() {
    const saved = globalThis.localStorage?.getItem(preferredSynthesisSettingsStorageKey);
    if (!saved) {
        return { ...defaultSynthesisSettings };
    }

    try {
        const parsed = JSON.parse(saved);
        return {
            speakerId: Number.isInteger(parsed.speakerId) && parsed.speakerId >= 0
                ? parsed.speakerId
                : null,
            lengthScale: Number.isFinite(parsed.lengthScale) ? parsed.lengthScale : 1,
            noiseScale: Number.isFinite(parsed.noiseScale) ? parsed.noiseScale : 0.5,
            noiseWScale: Number.isFinite(parsed.noiseWScale) ? parsed.noiseWScale : 0.333,
            normalizeAudio: parsed.normalizeAudio !== false,
            volume: Number.isFinite(parsed.volume) ? parsed.volume : 1,
            sentenceSilence: Number.isFinite(parsed.sentenceSilence)
                ? parsed.sentenceSilence
                : 0,
            inferenceSteps: Number.isInteger(parsed.inferenceSteps)
                ? parsed.inferenceSteps
                : 4
        };
    } catch {
        return { ...defaultSynthesisSettings };
    }
}

export function setPreferredSynthesisSettings(settings) {
    const normalized = {
        speakerId: Number.isInteger(settings?.speakerId) && settings.speakerId >= 0
            ? settings.speakerId
            : null,
        lengthScale: Number.isFinite(settings?.lengthScale) ? settings.lengthScale : 1,
        noiseScale: Number.isFinite(settings?.noiseScale) ? settings.noiseScale : 0.5,
        noiseWScale: Number.isFinite(settings?.noiseWScale) ? settings.noiseWScale : 0.333,
        normalizeAudio: settings?.normalizeAudio !== false,
        volume: Number.isFinite(settings?.volume) ? settings.volume : 1,
        sentenceSilence: Number.isFinite(settings?.sentenceSilence)
            ? settings.sentenceSilence
            : 0,
        inferenceSteps: Number.isInteger(settings?.inferenceSteps)
            ? settings.inferenceSteps
            : 4
    };
    globalThis.localStorage?.setItem(
        preferredSynthesisSettingsStorageKey,
        JSON.stringify(normalized));
}

export function getPreferredMicrophoneDeviceId() {
    return globalThis.localStorage?.getItem(preferredMicrophoneStorageKey) ?? "";
}

export function setPreferredMicrophoneDeviceId(deviceId) {
    if (typeof deviceId !== "string" || !deviceId.trim()) {
        globalThis.localStorage?.removeItem(preferredMicrophoneStorageKey);
        return;
    }
    globalThis.localStorage?.setItem(preferredMicrophoneStorageKey, deviceId.trim());
}

function mapMicrophoneDevices(devices) {
    const microphones = devices.filter((device) => device.kind === "audioinput");
    return microphones.map((device, index) => ({
        deviceId: device.deviceId,
        label: device.label?.trim() || `Mikrofon ${index + 1}`
    }));
}

export async function enumerateMicrophones() {
    if (!navigator.mediaDevices?.enumerateDevices) {
        throw new Error("Dieser Browser unterstützt keine Mikrofon-Geräteauflistung.");
    }
    return mapMicrophoneDevices(await navigator.mediaDevices.enumerateDevices());
}

export async function getAvailableVoiceProfiles() {
    const response = await fetch("./_content/Esi.AI.Module.Avatar/voice-profiles.json", {
        cache: "no-store"
    });
    if (!response.ok) {
        throw new Error(`Die Sprachprofil-Liste konnte nicht geladen werden (${response.status}).`);
    }
    return await response.json();
}

export async function refreshMicrophones() {
    if (!navigator.mediaDevices?.getUserMedia) {
        throw new Error("Dieser Browser unterstützt keinen Mikrofonzugriff.");
    }
    const stream = await navigator.mediaDevices.getUserMedia({ audio: true, video: false });
    stream.getTracks().forEach((track) => track.stop());
    return enumerateMicrophones();
}

export async function start(sampleRate, maximumChunkBytes, dotNetReference, microphoneDeviceId = "") {
    if (activeSessions.has(dotNetReference)) {
        throw new Error("The avatar microphone is already active.");
    }
    if (!Number.isInteger(sampleRate) || sampleRate !== 16000) {
        throw new Error("The avatar microphone requires 16 kHz mono PCM16.");
    }
    if (!Number.isInteger(maximumChunkBytes) || maximumChunkBytes <= 0 || maximumChunkBytes % 2 !== 0) {
        throw new Error("The avatar microphone chunk limit is invalid.");
    }

    const selectedDeviceId = typeof microphoneDeviceId === "string"
        ? microphoneDeviceId.trim()
        : "";
    const stream = await navigator.mediaDevices.getUserMedia({
        audio: {
            channelCount: 1,
            echoCancellation: true,
            noiseSuppression: false,
            autoGainControl: false,
            ...(selectedDeviceId ? { deviceId: { exact: selectedDeviceId } } : {})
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
        if (stopped || !(event.data?.pcm instanceof ArrayBuffer)) {
            return;
        }

        const pcm = new Uint8Array(event.data.pcm);
        const rms = Math.max(0, Math.min(1, Number(event.data.rms) || 0));
        const peak = Math.max(0, Math.min(1, Number(event.data.peak) || 0));
        const session = activeSessions.get(dotNetReference);
        queue = queue
            .then(() => {
                if (!stopped) {
                    const operations = [
                        dotNetReference.invokeMethodAsync("OnMicrophoneLevelAsync", rms, peak)
                    ];
                    if (!session?.muted || rms >= 0.25) {
                        operations.push(dotNetReference.invokeMethodAsync(
                            "OnMicrophoneChunkAsync",
                            pcm));
                    }
                    return Promise.all(operations);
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
        muted: false,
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

export function setMuted(dotNetReference, muted) {
    const session = activeSessions.get(dotNetReference);
    if (!session) {
        return;
    }
    session.muted = Boolean(muted);
}

export async function stop(dotNetReference) {
    const session = activeSessions.get(dotNetReference);
    if (!session) {
        return;
    }

    activeSessions.delete(dotNetReference);
    await session.stop();
}
