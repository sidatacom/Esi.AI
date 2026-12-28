class AvatarMicrophoneProcessor extends AudioWorkletProcessor {
    constructor(options) {
        super();
        this.chunkSamples = Math.max(1, Number(options.processorOptions?.chunkSamples) || 1600);
        this.maximumChunkBytes = Math.max(2, Number(options.processorOptions?.maximumChunkBytes) || 3200);
        this.buffer = new Float32Array(this.chunkSamples);
        this.offset = 0;
    }

    process(inputs) {
        const input = inputs[0]?.[0];
        if (!input) {
            return true;
        }

        for (let index = 0; index < input.length; index++) {
            this.buffer[this.offset++] = input[index];
            if (this.offset < this.chunkSamples) {
                continue;
            }

            const pcmBytes = this.buffer.length * 2;
            if (pcmBytes <= this.maximumChunkBytes) {
                const output = new ArrayBuffer(pcmBytes);
                const pcm16 = new DataView(output);
                let sumSquares = 0;
                let peak = 0;
                for (let sample = 0; sample < this.buffer.length; sample++) {
                    const value = Math.max(-1, Math.min(1, this.buffer[sample]));
                    sumSquares += value * value;
                    peak = Math.max(peak, Math.abs(value));
                    pcm16.setInt16(
                        sample * 2,
                        value < 0 ? value * 32768 : value * 32767,
                        true);
                }
                const rms = Math.sqrt(sumSquares / this.buffer.length);
                this.port.postMessage({
                    pcm: output,
                    rms,
                    peak
                }, [output]);
            }

            this.offset = 0;
        }

        return true;
    }
}

registerProcessor("avatar-microphone-processor", AvatarMicrophoneProcessor);
