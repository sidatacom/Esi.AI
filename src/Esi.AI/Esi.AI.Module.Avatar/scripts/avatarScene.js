// References: https://threejs.org/docs/pages/GLTFLoader.html
// References: https://threejs.org/docs/pages/PerspectiveCamera.html
// References: https://threejs.org/docs/pages/Box3.html
import {
    AmbientLight,
    AnimationMixer,
    Box3,
    Color,
    DirectionalLight,
    PerspectiveCamera,
    Scene,
    Vector3,
    WebGLRenderer
} from "three";
import { GLTFLoader } from "three/addons/loaders/GLTFLoader.js";
import { MeshoptDecoder } from "three/addons/libs/meshopt_decoder.module.js";

const scenes = new Map();
const visemeIds = Object.freeze([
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
]);
const morphTargetAliases = Object.freeze({
    viseme_sil: [],
    viseme_PP: ["viseme_PP", "viseme_MBP"],
    viseme_FF: ["viseme_FF", "viseme_FV"],
    viseme_TH: ["viseme_TH"],
    viseme_DD: ["viseme_DD", "viseme_TDN"],
    viseme_kk: ["viseme_kk", "viseme_KG"],
    viseme_CH: ["viseme_CH", "viseme_CHSH"],
    viseme_SS: ["viseme_SS", "viseme_SZ"],
    viseme_nn: ["viseme_nn", "viseme_L"],
    viseme_RR: ["viseme_RR", "viseme_R"],
    viseme_aa: ["viseme_aa", "vowel_AA", "vowel_AH"],
    viseme_E: ["viseme_E", "vowel_EH", "vowel_AE"],
    viseme_I: ["viseme_I", "vowel_IH", "vowel_EE"],
    viseme_O: ["viseme_O", "vowel_OH"],
    viseme_U: ["viseme_U", "vowel_OO", "viseme_WQ"]
});
const speakingFrameIntervalMilliseconds = 1000 / 30;
const idleFrameIntervalMilliseconds = 1000 / 12;
const audioLeadSeconds = 0.02;

function getModelUrl(modelPath) {
    if (typeof modelPath !== "string" || !modelPath.trim()) {
        throw new Error("A local GLB model path is required.");
    }

    const modelUrl = new URL(modelPath, document.baseURI);
    if (modelUrl.origin !== globalThis.location.origin
        || !modelUrl.pathname.toLowerCase().endsWith(".glb")
        || modelUrl.search
        || modelUrl.hash) {
        throw new Error("The avatar model must be a same-origin GLB file without query parameters.");
    }

    return modelUrl;
}

export function findVisemeMorphs(model) {
    const morphs = new Map(visemeIds.map((id) => [id, []]));
    model.traverse((mesh) => {
        if (!mesh.isMesh || !mesh.morphTargetDictionary || !mesh.morphTargetInfluences) {
            return;
        }

        for (const [name, index] of Object.entries(mesh.morphTargetDictionary)) {
            const canonicalName = visemeIds.find((id) =>
                morphTargetAliases[id].some((alias) =>
                    alias.toLowerCase() === name.toLowerCase()));
            if (canonicalName) {
                morphs.get(canonicalName).push({
                    influences: mesh.morphTargetInfluences,
                    index
                });
            }
        }
    });

    const missing = visemeIds.filter((id) =>
        id !== "viseme_sil" && morphs.get(id).length === 0);
    if (missing.length > 0) {
        throw new Error(`The avatar model is missing Oculus viseme morph targets: ${missing.join(", ")}.`);
    }

    return Object.fromEntries(morphs);
}

function fitCamera(state) {
    const verticalHalfFov = state.camera.fov * Math.PI / 360;
    const horizontalHalfFov = Math.atan(Math.tan(verticalHalfFov) * state.camera.aspect);
    const frameHeight = state.modelSize.y * 0.46;
    const frameWidth = state.modelSize.x * 0.68;
    const verticalDistance = frameHeight * 0.5 / Math.tan(verticalHalfFov);
    const horizontalDistance = frameWidth * 0.5 / Math.tan(horizontalHalfFov);
    const halfDepth = state.modelSize.z * 0.25;
    const distance = Math.max(verticalDistance, horizontalDistance) + halfDepth;
    const receptionFramingOffset = state.modelSize.y * 0.27;

    state.camera.position.set(
        state.modelCenter.x,
        state.modelCenter.y + receptionFramingOffset,
        state.modelCenter.z + distance * 1.12);
    state.camera.lookAt(
        state.modelCenter.x,
        state.modelCenter.y + receptionFramingOffset,
        state.modelCenter.z);
}

function resize(state) {
    const width = state.canvas.clientWidth;
    const height = state.canvas.clientHeight;
    if (width === 0 || height === 0) {
        return;
    }

    state.renderer.setSize(width, height, false);
    state.camera.aspect = width / height;
    state.camera.updateProjectionMatrix();
    fitCamera(state);
    if (state.animationFrame === null) {
        state.renderer.render(state.scene, state.camera);
    }
}

export function renderWhileSpeaking(state, time) {
    state.animationFrame = requestAnimationFrame((nextTime) =>
        renderWhileSpeaking(state, nextTime));
    const interval = state.playback
        ? speakingFrameIntervalMilliseconds
        : idleFrameIntervalMilliseconds;
    if (time - state.lastRenderTime < interval) {
        return;
    }

    state.lastRenderTime = time;
    const animationDeltaSeconds = state.lastAnimationTime === null
        ? 0
        : Math.min((time - state.lastAnimationTime) / 1000, 0.1);
    state.lastAnimationTime = time;
    state.animationMixer?.update(animationDeltaSeconds);
    if (!state.playback) {
        state.renderer.render(state.scene, state.camera);
        return;
    }

    const playbackTime = state.audioContext.currentTime - state.playback.startTime;
    if (playbackTime < 0) {
        applyVisemeWeights(state, createNeutralWeights());
        state.renderer.render(state.scene, state.camera);
        return;
    }

    const weights = calculateVisemeWeightsAtTime(
        state.playback.frames,
        playbackTime * 1000);
    applyVisemeWeights(state, weights);
    state.renderer.render(state.scene, state.camera);
}

export function isPlaybackGenerationCurrent(lastGeneration, generation) {
    return generation >= lastGeneration;
}

function createNeutralWeights() {
    const weights = new Array(visemeIds.length).fill(0);
    weights[0] = 1;
    return weights;
}

function validateFrames(frames, audioDurationMilliseconds) {
    if (!Array.isArray(frames) || frames.length === 0) {
        throw new Error("The audio chunk does not contain viseme frames.");
    }
    if (!Number.isFinite(audioDurationMilliseconds) || audioDurationMilliseconds <= 0) {
        throw new Error("The audio chunk does not contain a valid duration.");
    }

    let expectedOffset = 0;
    for (const frame of frames) {
        if (!frame
            || frame.offsetMilliseconds !== expectedOffset
            || !Number.isFinite(frame.durationMilliseconds)
            || frame.durationMilliseconds <= 0
            || !Array.isArray(frame.weights)
            || frame.weights.length !== visemeIds.length
            || frame.weights.some((weight) => !Number.isFinite(weight) || weight < 0 || weight > 1)) {
            throw new Error("The viseme frames are invalid, overlapping, or missing channels.");
        }

        const totalWeight = frame.weights.reduce((sum, weight) => sum + weight, 0);
        if (Math.abs(totalWeight - 1) > 0.01) {
            throw new Error("Each viseme frame must contain normalized weights.");
        }

        expectedOffset += frame.durationMilliseconds;
    }

    if (Math.abs(expectedOffset - audioDurationMilliseconds) > 1) {
        throw new Error("The viseme frames do not cover the complete audio chunk.");
    }
}

export function calculateVisemeWeightsAtTime(frames, playbackMilliseconds) {
    if (playbackMilliseconds < 0) {
        return createNeutralWeights();
    }

    for (let index = frames.length - 1; index >= 0; index--) {
        const frame = frames[index];
        if (frame.offsetMilliseconds <= playbackMilliseconds) {
            const progress = Math.min(
                1,
                Math.max(0, (playbackMilliseconds - frame.offsetMilliseconds) / frame.durationMilliseconds));
            const nextWeights = frames[index + 1]?.weights ?? createNeutralWeights();
            return frame.weights.map((weight, weightIndex) =>
                weight * (1 - progress) + nextWeights[weightIndex] * progress);
        }
    }

    return frames[0].weights.map((weight) => weight);
}

export function applyVisemeWeights(state, weights) {
    if (!state.visemeMorphs
        || weights.length !== visemeIds.length
        || visemeIds.some((id) => !Array.isArray(state.visemeMorphs[id]))) {
        throw new Error("Cannot apply viseme weights to an incomplete avatar model.");
    }

    visemeIds.forEach((id, channelIndex) => {
        for (const morph of state.visemeMorphs[id]) {
            morph.influences[morph.index] = weights[channelIndex];
        }
    });
}

function resetMouth(state) {
    applyVisemeWeights(state, createNeutralWeights());
}

export function findIdleClip(animations) {
    return animations.find((animation) =>
        animation.name === "idle" &&
        animation.duration > 0 &&
        animation.tracks.length > 0) ?? null;
}

export async function initialize(canvasId, modelPath) {
    const canvas = document.getElementById(canvasId);
    if (!(canvas instanceof HTMLCanvasElement)) {
        throw new Error("The avatar canvas is not available.");
    }

    const modelUrl = getModelUrl(modelPath);
    let renderer;
    let scene;
    let resizeObserver;
    try {
        renderer = new WebGLRenderer({
            canvas,
            alpha: false,
            antialias: false,
            powerPreference: "low-power",
            preserveDrawingBuffer: false
        });
        renderer.setPixelRatio(Math.min(globalThis.devicePixelRatio || 1, 1.25));
        scene = new Scene();
        scene.background = new Color(0xeaf5fa);

        const camera = new PerspectiveCamera(30, 1, 0.1, 100);

        scene.add(new AmbientLight(0xffffff, 1.5));
        const keyLight = new DirectionalLight(0xffffff, 2);
        keyLight.position.set(-0.4, 1.8, 2.5);
        scene.add(keyLight);

        const gltf = await new GLTFLoader()
            .setMeshoptDecoder(MeshoptDecoder)
            .loadAsync(modelUrl.href);
        const model = gltf.scene;
        scene.add(model);
        model.updateMatrixWorld(true);
        const bounds = new Box3().setFromObject(model);
        const size = bounds.getSize(new Vector3());
        const center = bounds.getCenter(new Vector3());
        if (!Number.isFinite(size.y) || size.y <= 0) {
            throw new Error("The GLB file does not contain a renderable model.");
        }

        const modelScale = 1.7 / size.y;
        model.scale.setScalar(modelScale);
        model.position.set(-center.x * modelScale, -bounds.min.y * modelScale, -center.z * modelScale);
        model.updateMatrixWorld(true);
        const fittedBounds = new Box3().setFromObject(model);
        const modelSize = fittedBounds.getSize(new Vector3());
        const modelCenter = fittedBounds.getCenter(new Vector3());
        const idleClip = findIdleClip(gltf.animations);
        const animationMixer = idleClip ? new AnimationMixer(model) : null;
        animationMixer?.clipAction(idleClip).play();

        const state = {
            canvas,
            renderer,
            scene,
            camera,
            modelSize,
            modelCenter,
            speaking: false,
            visemeMorphs: findVisemeMorphs(model),
            animationMixer,
            resizeObserver: null,
            animationFrame: null,
            lastRenderTime: 0,
            lastAnimationTime: null,
            audioContext: null,
            playback: null,
            playbackToken: 0,
            lastGeneration: 0
        };
        resizeObserver = new ResizeObserver(() => resize(state));
        state.resizeObserver = resizeObserver;
        resizeObserver.observe(canvas);
        resize(state);
        scenes.set(canvasId, state);
        state.animationFrame = requestAnimationFrame((time) =>
            renderWhileSpeaking(state, time));

        return true;
    } catch (error) {
        resizeObserver?.disconnect();
        scene?.traverse((object) => {
            if (object.geometry) {
                object.geometry.dispose();
            }
            if (object.material) {
                const materials = Array.isArray(object.material) ? object.material : [object.material];
                for (const material of materials) {
                    material.map?.dispose();
                    material.normalMap?.dispose();
                    material.emissiveMap?.dispose();
                    material.dispose();
                }
            }
        });
        renderer?.dispose();
        throw error;
    }
}

export async function playAudioWithVisemes(
    canvasId,
    wavBytes,
    audioDurationMilliseconds,
    frames,
    generation) {
    const state = scenes.get(canvasId);
    if (!state) {
        throw new Error("The avatar scene is not initialized.");
    }

    if (!(Number.isSafeInteger(generation) && generation > 0)) {
        throw new Error("The audio generation must be a positive integer.");
    }
    if (!isPlaybackGenerationCurrent(state.lastGeneration, generation)) {
        return false;
    }

    validateFrames(frames, audioDurationMilliseconds);
    stopAudio(canvasId);
    state.lastGeneration = generation;
    const playbackToken = ++state.playbackToken;
    state.audioContext ??= new AudioContext();
    await state.audioContext.resume();

    const encodedAudio = wavBytes instanceof ArrayBuffer
        ? wavBytes
        : new Uint8Array(wavBytes).buffer;
    const audioBuffer = await state.audioContext.decodeAudioData(encodedAudio);
    if (state.playbackToken !== playbackToken || state.lastGeneration !== generation) {
        return false;
    }

    const source = state.audioContext.createBufferSource();
    source.buffer = audioBuffer;
    source.connect(state.audioContext.destination);
    const playback = {
        source,
        startTime: state.audioContext.currentTime + audioLeadSeconds,
        frames,
        generation,
        resolve: null
    };
    state.playback = playback;
    state.speaking = true;
    return await new Promise((resolve) => {
        playback.resolve = resolve;
        source.onended = () => {
            if (state.playback === playback && state.lastGeneration === generation) {
                resetPlayback(state, true);
                state.animationFrame = requestAnimationFrame((time) =>
                    renderWhileSpeaking(state, time));
            } else {
                resolve(false);
            }
        };
        source.start(playback.startTime);
        if (state.animationFrame === null) {
            state.animationFrame = requestAnimationFrame((time) => renderWhileSpeaking(state, time));
        }
    });
}

export function updateVisemeFrames(canvasId, frames) {
    const state = scenes.get(canvasId);
    if (!state ||
        !state.playback ||
        !Array.isArray(frames) ||
        frames.length === 0) {
        return false;
    }

    return replacePlaybackFrames(state, frames);
}

export function replacePlaybackFrames(state, frames) {
    if (!state.playback || !Array.isArray(frames) || frames.length === 0) {
        return false;
    }
    const duration = state.playback.frames.at(-1).offsetMilliseconds +
        state.playback.frames.at(-1).durationMilliseconds;
    validateFrames(frames, duration);
    state.playback.frames = frames;
    return true;
}

export function stopAudio(canvasId, generation = null) {
    const state = scenes.get(canvasId);
    if (!state || (generation !== null && state.lastGeneration !== generation)) {
        return false;
    }

    resetPlayback(state);
    state.playbackToken++;
    if (state.animationFrame === null) {
        state.animationFrame = requestAnimationFrame((time) =>
            renderWhileSpeaking(state, time));
    }
    return true;
}

export async function unlockAudio(canvasId) {
    const state = scenes.get(canvasId);
    if (!state) {
        throw new Error("The avatar scene is not initialized.");
    }

    state.audioContext ??= new AudioContext();
    await state.audioContext.resume();
}

export function setSpeaking(isSpeaking) {
    if (Boolean(isSpeaking)) {
        return;
    }

    for (const state of scenes.values()) {
        resetPlayback(state);
    }
}

function resetPlayback(state, completed = false) {
    const playback = state.playback;
    state.playback = null;
    state.speaking = false;
    if (playback?.source) {
        playback.source.onended = null;
        try {
            playback.source.stop();
        } catch (error) {
            if (error.name !== "InvalidStateError") {
                throw error;
            }
        }
    }

    if (state.animationFrame !== null) {
        cancelAnimationFrame(state.animationFrame);
        state.animationFrame = null;
    }

    resetMouth(state);
    state.renderer.render(state.scene, state.camera);
    playback?.resolve?.(completed);
}

export function dispose(canvasId) {
    const state = scenes.get(canvasId);
    if (!state) {
        return;
    }

    resetPlayback(state);
    state.playbackToken++;
    state.audioContext?.close();
    state.animationMixer?.stopAllAction();

    state.resizeObserver.disconnect();
    state.scene.traverse((object) => {
        if (object.geometry) {
            object.geometry.dispose();
        }

        if (object.material) {
            const materials = Array.isArray(object.material) ? object.material : [object.material];
            for (const material of materials) {
                material.map?.dispose();
                material.normalMap?.dispose();
                material.emissiveMap?.dispose();
                material.dispose();
            }
        }
    });
    state.renderer.dispose();
    scenes.delete(canvasId);
}
