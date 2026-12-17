# Deep Translation

**English** | [한국어](docs/README.ko.md)

A Windows tray translator: select text anywhere and press **Ctrl+C, C** (twice, quickly) to see a translation popup powered by a local LLM on your PC.
With the built-in engine, your text never leaves your PC.

[![Latest release](https://img.shields.io/github/v/release/Kyounghun384929/deep-translation)](https://github.com/Kyounghun384929/deep-translation/releases/latest)
[![License: Apache-2.0](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](LICENSE)

<p align="center">
  <img src="docs/translation.png" alt="Deep Translation popup translating English source text into Korean, with Retranslate and Copy buttons" width="460">
  <img src="docs/settings.png" alt="Deep Translation Settings window on the Engine tab showing the built-in model list and download states" width="480">
</p>

- No extra software required. Download a model once from Settings.
- Default: **any language → Korean**; Korean source → **English** (switchable right in the popup).
- Streams output in real time. Edit the source text to re-translate automatically.
- Custom hotkey, glossary, light/dark/system theme, and optional Windows startup (off by default).
- Unloads the engine when idle (default 5 min) to free RAM/VRAM, and never unloads while a translation is running.
- Optional switch to an external OpenAI-compatible server (LM Studio, Ollama, llama.cpp, vLLM).

## Installation

Download the installer from [Releases](https://github.com/Kyounghun384929/deep-translation/releases/latest). Each release includes five files:

| File | Purpose |
|---|---|
| `DeepTranslation-Setup-<version>.exe` | Windows installer (recommended for most users) |
| `DeepTranslation.exe` | Portable single-file executable (no installation needed) |
| `SHA256SUMS.txt` | SHA-256 checksums for the release files |
| `LICENSE` | Application license text (Apache License 2.0) |
| `THIRD-PARTY-NOTICES.txt` | License notices for bundled/downloaded components and models |

- **SmartScreen warning**: The binaries are not code-signed. If Windows SmartScreen warns you, click **More info → Run anyway**.
- **Installer options**: Supports English and Korean (auto-selected from your Windows display language). **Start automatically with Windows** is **off by default**.
- **Uninstalling**: If the app is running, uninstallation is blocked until you quit it from the tray icon (**Exit**); silent uninstall (`/SILENT`) aborts if the app is running. Uninstalling asks whether to remove settings and downloaded models/engines, defaulting to **keep** (`/SILENT` also keeps data). Choosing to delete removes `%APPDATA%\DeepTranslation` and `%LOCALAPPDATA%\DeepTranslation`, while leaving any custom GGUF files outside those folders untouched.

### System requirements

| | Minimum | Recommended |
|---|---|---|
| OS | Windows 10/11 x64 | Windows 11 x64 |
| RAM | 8 GB (with a small model) | 16 GB |
| GPU | None (runs on CPU, slower) | Vulkan-capable GPU with 6 GB+ VRAM |
| Disk | 2 GB | 6 GB (room for a 7B model) |

If your PC has 8 GB of RAM or less, or has no GPU, start with the smallest model, **Hy-MT3 1.8B**. If available memory is too low, the engine fails to start (this guidance is based on size, not translation quality).

## Getting started

On first launch, the UI language follows your Windows display language (Korean on Korean Windows, English otherwise; changeable in **Settings → General**). If no model is downloaded yet, the Settings window opens automatically on the **Engine** tab (skipped when launched automatically at Windows startup).

1. In **Settings → Engine**, choose a model and click **Download** (default: Qwen3.5 4B, 2.6 GB).
2. Select text anywhere and press **Ctrl+C, C** (press Ctrl+C twice quickly).

On the first translation, the app automatically downloads the built-in `llama.cpp` engine (~33 MB). It tries Vulkan GPU first and falls back to CPU if GPU initialization fails. After a GPU driver update, click **Retry GPU** in **Settings → Engine** (shown when running on CPU fallback).

On PCs with Windows Smart App Control enabled, the app automatically downloads and uses the signed `Ollama` engine (~1.4 GB download, ~119 MB kept after setup).

## Usage

| Action | How |
|---|---|
| Translate selected text | Select text, press **Ctrl+C, C** (configurable in **Settings → Hotkey**, with **Press twice to trigger** option) |
| Change target language | **Translation →** dropdown in the popup (defaults in **Settings → Translation**) |
| Edit & re-translate | Edit the source text to re-translate automatically. Click **Retranslate** or press **Ctrl+Enter** to bypass cache |
| Copy result | **Copy** button |
| Pin / close popup | **📌** pins the window. **Esc** closes it; whether clicking outside also closes it is set in **Settings → General** |
| Type text directly | Double-click the tray icon, or tray right-click → **Open translation window** |
| Glossary | **Settings → Translation → Glossary**, one `source = target` per line |
| App updates | Checked once a day (on by default), or tray right-click → **Check for app updates** |

Right-clicking the tray icon opens **Open translation window**, **Check for app updates**, **Settings**, **Run at Windows startup**, and **Exit**. In **Settings → General**, you can configure **Language**, **Theme** (System / Light / Dark), **Show translation window near mouse cursor**, **Run at Windows startup**, and **Check for app updates daily**.

**Unload when idle** (**Settings → Engine**) defaults to 5 min (choices: Never / 3 / 5 / 10 min). The engine never unloads while a translation is in progress, and reloads automatically on the next translation.

## Models

All catalog models are 4-bit GGUF (`Q4_K_M`) files managed in **Settings → Engine**. Download sizes use binary GB (2^30 bytes, same as Windows Explorer). Running memory is an **estimate** (not a measured value) based on the default 8K context. Language counts reflect each model card's description.

| Model | Download | Running memory (est.) | Type & notes | License | GGUF source |
|---|---|---|---|---|---|
| **Qwen3.5 4B** (default, recommended) | 2.6 GB | ~4 GB | General-purpose. Supports 201 languages and dialects ([Qwen](https://huggingface.co/Qwen/Qwen3.5-4B) model card) | Apache-2.0 | unsloth (third-party conversion) |
| **Hy-MT3 7B** | 4.8 GB | ~6.5 GB | Translation-only, 102 languages ([Hy-MT3](https://huggingface.co/tencent/Hy-MT3-7B) model card). Largest in this list | Apache-2.0 | Tencent (published directly) |
| **Hy-MT3 1.8B** | 1.3 GB | ~2 GB | Translation-only, 102 languages ([Hy-MT3](https://huggingface.co/tencent/Hy-MT3-1.8B) model card). Lower memory use | Apache-2.0 | Tencent (published directly) |
| **Qwen3 4B Instruct (2507)** | 2.3 GB | ~4 GB | General-purpose, previous-generation Qwen ([Qwen](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507) model card) | Apache-2.0 | unsloth (third-party conversion) |
| **Gemma 4 E4B** | 4.6 GB | ~6.5 GB | General-purpose by Google, over 140 languages ([Gemma 4](https://huggingface.co/google/gemma-4-E4B-it) model card) | Apache-2.0 | unsloth (third-party conversion) |

Users who selected EXAONE 3.5 2.4B or HyperCLOVA X SEED 1.5B in an earlier version are automatically switched to **Hy-MT3 1.8B**, with a notice shown in Settings. Any previously downloaded file of those models can still be selected under **My GGUF file**.

### Model downloads and management

- **Pinned URLs and verification**: Models are downloaded from pinned Hugging Face commits and verified by SHA-256 on completion. Mismatched files are deleted and an app update is suggested.
- **Resume support**: Interrupted downloads remain as partial (`.part`) files and can be continued with **Resume download**.
- **Pre-download checks**: The app verifies free disk space (required space + 500 MB) before starting. If estimated running memory exceeds your PC's RAM, it warns you and lets you decide whether to continue.
- **Previous-version cleanup**: If model files from an earlier version (Hy-MT2, EXAONE, HyperCLOVA X) remain in the models folder, Settings shows a row with a **Delete** button to remove them after confirmation.
- **Auto settings**: Sampling parameters and prompt format are applied automatically from the model name (shown read-only in Settings, also applied to matching custom GGUF and external-server models). To disable this, add `"UseModelProfile": false` to `settings.json` (sends temperature only and uses server defaults for the rest; Qwen3.5 thinking-off still applies on llama.cpp).

### My GGUF file

If you already have a `.gguf` file (for example from LM Studio), choose **My GGUF file** in **Settings → Engine** and click **Browse…**. No extra download is needed, and the app never deletes your file. On the default `llama.cpp` path, the file runs directly with no copy; on the Smart App Control (Ollama) path, registering the model with `ollama create` may use extra disk space.

### Engine version and context length

The built-in engine is pinned to a tested default `llama.cpp` build. In **Settings → Engine**, **Check for engine updates** finds and installs the highest-numbered GitHub release with a Windows Vulkan build, and **Revert to default version** goes back to the default build. **Context length** (4K–32K, default 8K) is also configured here (not shown on the Ollama path).

## External server

Switch to **External server** in **Settings → Engine** to connect to your own OpenAI-compatible server.

- Only [LM Studio](https://lmstudio.ai/) has been verified: start its server from the Developer tab, then click the **LM Studio** preset or **Find automatically**. A trailing `/v1` in the address is supported.
- Presets for Ollama, `llama-server` (llama.cpp), and vLLM are included but unverified. If authentication is required, enter your key in **API key (optional)**.
- Leaving **Model** on auto tries the last working model, then the first models in the server's list (loaded models first). **Because LM Studio keeps unloaded models in its list, if the app appears to keep using a previous model after you switch models on the server, pick the model explicitly in the Model dropdown.**

## Troubleshooting and known behavior

| Issue / behavior | Explanation and what to do |
|---|---|
| Amber warning at bottom of popup (cut off / interrupted) | Shown when output hits a limit or the connection drops mid-response. The partial text is **not cached**. Click **Retranslate** or split the text into shorter parts. For long texts hitting the context limit, increase **Context length** (4K–32K) in Settings. |
| "The built-in translation engine could not start." | Usually out of memory. Pick a smaller model in **Settings → Engine**. |
| "Cannot connect to the translation server" | Verify the external server is running and check the address and API key. |
| Slow translation | The first translation loads the model into memory. If it stays slow, use a smaller model or a Vulkan-capable GPU. |
| Ctrl+C, C does nothing in some windows | Global hotkeys cannot reach windows running as administrator. |
| Windows Smart App Control enabled | Automatically uses the signed Ollama engine. Registering models with `ollama create` may use extra disk space. |

Data locations:
- Settings: `%APPDATA%\DeepTranslation\settings.json`
- Models: `%LOCALAPPDATA%\DeepTranslation\models`
- Engine: `%LOCALAPPDATA%\DeepTranslation\llama` (`ollama*` folders under Smart App Control)

## Privacy and security

- **Where your text goes**: With the built-in engine, source text is processed locally and never leaves your PC. **In external server mode, source text is sent to the server you configure** (if that server runs locally on your PC, the text stays on your PC).
- **Network hosts**: The app only connects to `huggingface.co` (model downloads) and `github.com` / `api.github.com` (engine downloads and app update checks/downloads). There is no analytics or telemetry server.

<details>
<summary>Integrity verification and security limitations</summary>

**What is verified**
- **App updates**: Downloaded installers are compared against `SHA256SUMS.txt` from the same GitHub release and executed only on a match. A missing checksum file, missing entry, or mismatch aborts installation.
- **Engine archives**: The pinned default `llama.cpp` and `Ollama` archives are verified against a SHA-256 hash and file size embedded in the app; other `llama.cpp` versions are verified against the GitHub API release digest before extraction.
- **Model files**: Downloaded from pinned Hugging Face commits and verified by SHA-256. Mismatched files are deleted and an app update is suggested.

**Limitations**
- Already installed engine and model files are not re-verified on later runs.
- Update checksum verification cannot protect against a compromised GitHub account or release build (because `SHA256SUMS.txt` comes from the same release).
- Executables and the installer are not code-signed.
- External server API keys are stored in **plain text** in `settings.json`.

</details>

## License

Deep Translation is licensed under the **Apache License 2.0** ([LICENSE](LICENSE), [NOTICE](NOTICE) — `Copyright 2026 Kyounghun384929`).

Components bundled or downloaded by the app (.NET runtime, `llama.cpp`, `Ollama`) and the models you download keep their own licenses; this app's Apache-2.0 license does not alter them. See [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) and the model table above for details.

For bug reports or questions, open an issue on [GitHub Issues](https://github.com/Kyounghun384929/deep-translation/issues).

## Development

<details>
<summary>Build, self-test, and screenshot rendering</summary>

- **Build**: Requires .NET 8 SDK (version selected by `global.json`) and Inno Setup 6. From the repository root, run:
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Installer
  ```
  Outputs are written to `dist/`.
- **Self-test**: `DeepTranslation.exe --selftest --no-llm` verifies pure logic without loading a model. It only reads user settings and model folders without writing to them, and runs in release CI (exit code `0` means pass).
- **UI rendering**: `DeepTranslation.exe --render-ui <folder>` renders Settings and popup states to PNG files without opening windows or touching user settings, model folders, or startup entries (exit codes `0`/`1`/`2`).
- The screenshots in this README (`docs/translation.png`, `docs/settings.png`) were generated by `--render-ui`, and the translated text shown in the popup is sample placeholder text rather than live model output.

</details>
