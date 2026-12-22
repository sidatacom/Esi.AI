// References: https://threejs.org/docs/pages/GLTFLoader.html
// References: https://threejs.org/docs/pages/PerspectiveCamera.html
// References: https://threejs.org/docs/pages/Box3.html
import {
    AmbientLight,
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

function findMouthMorph(model) {
    const acceptedNames = ["jawopen", "viseme_aa", "mouthopen"];
    let mouthMorph;
    model.traverse((mesh) => {
        if (mouthMorph || !mesh.isMesh || !mesh.morphTargetDictionary || !mesh.morphTargetInfluences) {
            return;
        }

        for (const [name, index] of Object.entries(mesh.morphTargetDictionary)) {
            if (acceptedNames.includes(name.toLowerCase())) {
                mouthMorph = { influences: mesh.morphTargetInfluences, index };
                break;
            }
        }
    });

    return mouthMorph ?? null;
}

function fitCamera(state) {
    const verticalHalfFov = state.camera.fov * Math.PI / 360;
    const horizontalHalfFov = Math.atan(Math.tan(verticalHalfFov) * state.camera.aspect);
    const halfDepth = state.modelSize.z * 0.5;
    const verticalDistance = state.modelSize.y * 0.5 / Math.tan(verticalHalfFov);
    const horizontalDistance = state.modelSize.x * 0.5 / Math.tan(horizontalHalfFov);
    const distance = Math.max(verticalDistance, horizontalDistance) + halfDepth;

    state.camera.position.set(
        state.modelCenter.x,
        state.modelCenter.y,
        state.modelCenter.z + distance * 1.12);
    state.camera.lookAt(state.modelCenter);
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
    if (!state.speaking) {
        state.animationFrame = null;
        return;
    }

    state.animationFrame = requestAnimationFrame((nextTime) => renderWhileSpeaking(state, nextTime));
    if (time - state.lastRenderTime < 1000 / 30) {
        return;
    }

    state.lastRenderTime = time;
    if (state.mouthMorph) {
        state.mouthMorph.influences[state.mouthMorph.index] = 0.2 + Math.abs(Math.sin(time * 0.012)) * 0.35;
    }

    state.renderer.render(state.scene, state.camera);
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

        const state = {
            canvas,
            renderer,
            scene,
            camera,
            modelSize,
            modelCenter,
            speaking: false,
            mouthMorph: findMouthMorph(model),
            resizeObserver: null,
            animationFrame: null,
            lastRenderTime: 0
        };
        resizeObserver = new ResizeObserver(() => resize(state));
        state.resizeObserver = resizeObserver;
        resizeObserver.observe(canvas);
        resize(state);
        scenes.set(canvasId, state);

        return Boolean(state.mouthMorph);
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

export function setSpeaking(isSpeaking) {
    for (const state of scenes.values()) {
        state.speaking = Boolean(isSpeaking);
        if (state.speaking && state.animationFrame === null) {
            state.animationFrame = requestAnimationFrame((time) => renderWhileSpeaking(state, time));
        } else if (!state.speaking && state.animationFrame !== null) {
            cancelAnimationFrame(state.animationFrame);
            state.animationFrame = null;
            if (state.mouthMorph) {
                state.mouthMorph.influences[state.mouthMorph.index] = 0;
            }

            state.renderer.render(state.scene, state.camera);
        }
    }
}

export function dispose(canvasId) {
    const state = scenes.get(canvasId);
    if (!state) {
        return;
    }

    if (state.animationFrame !== null) {
        cancelAnimationFrame(state.animationFrame);
    }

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
