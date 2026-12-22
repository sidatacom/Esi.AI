// References: https://developer.mozilla.org/en-US/docs/Web/API/SpeechSynthesis
export function speak(text) {
    const spokenText = String(text ?? "").trim();
    if (!spokenText) {
        return false;
    }

    const voices = typeof window.speechSynthesis !== "undefined"
        ? window.speechSynthesis.getVoices()
        : [];

    if (voices.length > 0) {
        return speakWithBrowser(voices, spokenText);
    }

    return speakWithServer(spokenText);
}

function speakWithBrowser(voices, text) {
    if (typeof window.speechSynthesis === "undefined"
        || typeof SpeechSynthesisUtterance === "undefined"
        || !text) {
        return false;
    }

    const synthesis = window.speechSynthesis;
    synthesis.cancel();

    return new Promise((resolve) => {
        const utterance = new SpeechSynthesisUtterance(text);
        const germanVoice = voices.find((voice) => voice.lang.toLowerCase().startsWith("de"));
        let completed = false;

        const finish = (spoken) => {
            if (completed) {
                return;
            }

            completed = true;
            resolve(spoken);
        };

        if (germanVoice) {
            utterance.voice = germanVoice;
        }

        utterance.lang = "de-DE";
        utterance.rate = 0.95;
        utterance.onend = () => finish(true);
        utterance.onerror = () => finish(false);
        synthesis.speak(utterance);
    });
}

export function stop() {
    if (typeof window.speechSynthesis !== "undefined") {
        window.speechSynthesis.cancel();
    }

    if (activeFallbackAudio) {
        activeFallbackAudio.pause();
        activeFallbackAudio.src = "";
        activeFallbackAudio = null;
    }
}

let activeFallbackAudio = null;

async function speakWithServer(text) {
    let response;
    try {
        const url = `./api/Speech/Stream?text=${encodeURIComponent(text)}`;
        response = await fetch(url);
    }
    catch {
        return false;
    }

    if (!response.ok) {
        return false;
    }

    const blob = await response.blob();
    const url = URL.createObjectURL(blob);
    const audio = new Audio(url);
    activeFallbackAudio = audio;

    return new Promise((resolve) => {
        let completed = false;
        const finish = (spoken) => {
            if (completed) {
                return;
            }
            completed = true;
            URL.revokeObjectURL(url);
            if (activeFallbackAudio === audio) {
                activeFallbackAudio = null;
            }
            resolve(spoken);
        };

        audio.onended = () => finish(true);
        audio.onerror = () => finish(false);
        audio.play().catch(() => finish(false));
    });
}
