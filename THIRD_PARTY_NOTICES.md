# Third-party notices

VoiceDive's optional local voiceprint feature uses the following open-source components.
They run entirely on the Mac and are only exercised after the user enrolls a voice.

## FluidAudio

- Project: https://github.com/FluidInference/FluidAudio
- Copyright: Fluid Inference and contributors
- License: Apache License 2.0
- Use here: on-device speaker-embedding inference and model download/loading

## CAM++ speaker-embedding model

- Upstream model: `iic/speech_campplus_sv_zh-cn_16k-common` by FunASR / ModelScope
- Source project: https://github.com/modelscope/FunASR
- Model license: Apache License 2.0
- Core ML conversion: FluidInference, `FluidInference/campplus-coreml`
- Use here: maps a short speech clip to a 192-dimensional speaker embedding used for local cosine-similarity comparison

The model weights are not bundled in this repository. FluidAudio downloads the converted model on first enrollment and caches it under `~/Library/Application Support/FluidAudio/Models`.
