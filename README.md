# Deep Translation

> Opening Papago or Google Translate every time is a hassle, and the well-known AI translators are slow, so I built this.

**English** | [한국어](docs/README.ko.md)

[![Latest release](https://img.shields.io/github/v/release/Kyounghun384929/deep-translation)](https://github.com/Kyounghun384929/deep-translation/releases/latest)
[![License: Apache-2.0](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](LICENSE)

## About

- A Windows tray translator: select text and press **Ctrl+C, C** (twice, quickly) to get a translation popup.
- A local LLM on your PC does the translating. With the built-in engine, your text never leaves your PC.
- The default is **any language → Korean**, and Korean text is translated to **English**. You can switch right in the popup.
- Results stream in real time, and editing the source text re-translates automatically.
- It supports a custom hotkey, a glossary, and light/dark themes.

<p align="center">
  <img src="docs/translation.png" alt="Deep Translation popup translating English source text into Korean, with Retranslate and Copy buttons" width="460">
  <img src="docs/settings.png" alt="Deep Translation Settings window on the Engine tab showing the built-in model list and download states" width="480">
</p>

## Models

- Pick a model in Settings and download it once. All models are 4-bit (Q4_K_M) GGUF files.
- If unsure, use the default **Qwen3.5 4B**. With 8 GB of RAM or less, or no GPU, start with the lightest one, **Hy-MT3 1.8B**.

| Model | Download | Running memory (est.) | Notes |
|---|---|---|---|
| [**Qwen3.5 4B**](https://huggingface.co/Qwen/Qwen3.5-4B) (default) | 2.6 GB | ~4 GB | General-purpose, 201 languages and dialects |
| [**Hy-MT3 7B**](https://huggingface.co/tencent/Hy-MT3-7B) | 4.8 GB | ~6.5 GB | Translation-only, 102 languages. Largest |
| [**Hy-MT3 1.8B**](https://huggingface.co/tencent/Hy-MT3-1.8B) | 1.3 GB | ~2 GB | Translation-only, 102 languages. Lightest |
| [**Qwen3 4B Instruct (2507)**](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507) | 2.3 GB | ~4 GB | General-purpose, previous-generation Qwen |
| [**Gemma 4 E4B**](https://huggingface.co/google/gemma-4-E4B-it) | 4.6 GB | ~6.5 GB | General-purpose by Google, over 140 languages |

- Running memory is an estimate (default 8K context), not a measured value. Language counts follow each model card.
- All models are Apache-2.0. A `.gguf` file you already have (for example from LM Studio) can be used as **My GGUF file**.

## Usage

1. **Install**: Download `DeepTranslation-Setup-<version>.exe` from [Releases](https://github.com/Kyounghun384929/deep-translation/releases/latest) and run it. For a no-install copy, run `DeepTranslation.exe`.
2. **Get a model**: Settings opens when no model is downloaded yet. Choose a model under **Engine** and click **Download**.
3. **Translate**: Select text and press **Ctrl+C, C**.

- **SmartScreen warning**: The binaries are not code-signed, so a warning may appear. Click **More info → Run anyway**.
- **Change target language**: Use the **Translation →** dropdown in the popup. Set the defaults in **Settings → Translation**.
- **Retranslate**: Editing the source text re-translates automatically. The **Retranslate** button or **Ctrl+Enter** ignores the cache and translates again.
- **Copy / close**: Use the **Copy** button, and close with **Esc**. **📌** pins the window.
- **Type text directly**: Double-click the tray icon to open the translation window.
- **Glossary**: Add one `source = target` per line in **Settings → Translation → Glossary**.
- **Change the hotkey**: Set it in **Settings → Hotkey**. You can also choose whether to press twice.

## More

<details>
<summary>System requirements</summary>

- Windows 10/11 x64 is required. Small models run with 8 GB of RAM and 2 GB of disk.
- It works without a GPU (on CPU) but slowly. A Vulkan-capable GPU with 6 GB+ VRAM is recommended.
- Large models such as 7B need 16 GB of RAM and 6 GB+ of disk to run comfortably.

</details>

<details>
<summary>Installing and uninstalling</summary>

- Each release has the installer, a single-file `DeepTranslation.exe`, `SHA256SUMS.txt`, `LICENSE`, and `THIRD-PARTY-NOTICES.txt`.
- The installer supports Korean and English, and **Start automatically with Windows** is off by default.
- Uninstalling asks whether to delete settings and models, and the default is **keep**. Uninstall is blocked while the app is running, so quit it from the tray icon first.
- Silent uninstall (`/SILENT`) keeps your data and aborts if the app is running.

</details>

<details>
<summary>Engine and settings</summary>

- The built-in engine (`llama.cpp`, about 33 MB) downloads on the first translation. It tries a Vulkan GPU first and falls back to CPU.
- After a GPU driver update, click **Retry GPU** in **Settings → Engine**. It only appears while running on CPU.
- **Check for engine updates** upgrades the engine, and **Revert to default version** goes back. **Context length** (4K–32K, default 8K) is set on the same screen.
- When idle, the engine unloads after 5 minutes by default to free RAM and VRAM. It never unloads during a translation.
- The UI language follows your Windows display language at first. Change language, theme, window position, startup, and update checks in **Settings → General**.
- The app checks for updates once a day. You can also use tray right-click → **Check for app updates**.
- On PCs with Windows Smart App Control, the app downloads the signed `Ollama` engine instead (about 1.4 GB, about 119 MB kept). It registers models with `ollama create`, so extra disk space may be needed.

</details>

<details>
<summary>Model downloads and management</summary>

- Models download from pinned Hugging Face commits and are verified by SHA-256. A mismatched file is deleted and an app update is suggested.
- A partial download can be continued with **Resume download**. Before downloading, the app checks free disk space (required + 500 MB) and RAM.
- Qwen and Gemma files are GGUF conversions by unsloth, and Hy-MT3 is published directly by Tencent. Check each model card for the original license.
- Sampling and prompt format are set automatically from the model name. To turn this off, add `"UseModelProfile": false` to `settings.json`.
- Users of EXAONE 3.5 2.4B or HyperCLOVA X SEED 1.5B from an earlier version are switched to Hy-MT3 1.8B automatically. Downloaded files can still be used as **My GGUF file**, or removed with the **Delete** button in Settings.
- Choose **My GGUF file** in **Settings → Engine** and click **Browse…**. The app never deletes that file.

</details>

<details>
<summary>External server (LM Studio and others)</summary>

- Choose **External server** in **Settings → Engine** to use an OpenAI-compatible server. Only LM Studio is verified; the Ollama, `llama-server`, and vLLM presets are not.
- For LM Studio, start its server from the Developer tab, then click the **LM Studio** preset or **Find automatically**. If authentication is required, enter the key in **API key (optional)**.
- With the model on auto, the app tries the last working model first. LM Studio keeps unloaded models in its list, so if an old model keeps being used, set the model explicitly.

</details>

<details>
<summary>Troubleshooting</summary>

- **Amber warning**: The translation is incomplete (output limit reached or connection dropped), and it is not cached. Click **Retranslate** or split the text, and raise **Context length** for long text.
- **"The built-in translation engine could not start."**: Usually out of memory. Pick a smaller model.
- **"Cannot connect to the translation server"**: Check that the external server is running and the address and API key are correct.
- **Slow translation**: The first translation loads the model. If it stays slow, use a smaller model or a GPU.
- **Ctrl+C, C does nothing**: Global hotkeys cannot reach windows running as administrator.
- **Data locations**: Settings are in `%APPDATA%\DeepTranslation\settings.json`, models in `%LOCALAPPDATA%\DeepTranslation\models`, and the engine in `%LOCALAPPDATA%\DeepTranslation\llama`.

</details>

<details>
<summary>Privacy and security</summary>

- The built-in engine processes your text only on your PC. In external server mode, your text is sent to the server you configure.
- The app connects only to `huggingface.co` (models) and `github.com` / `api.github.com` (engine and updates). It collects no usage statistics.
- App updates, engines, and models must pass SHA-256 verification before installing. There is no code signing, installed files are not re-verified, and a compromised GitHub account or release build would not be caught.
- External server API keys are stored in plain text in `settings.json`.

</details>

<details>
<summary>Development</summary>

- Building needs the .NET 8 SDK and Inno Setup 6. Run `powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Installer` from the repository root to write results to `dist/`.
- `DeepTranslation.exe --selftest --no-llm` checks pure logic without a model. It only reads your settings and model folder, and release CI runs it too.
- `DeepTranslation.exe --render-ui <folder>` draws Settings and popup states to PNG without opening windows. The screenshots here were made that way, and the popup text is sample text.

</details>

## License and contact

- This app is under the **Apache License 2.0** ([LICENSE](LICENSE), [NOTICE](NOTICE)). Components and models keep their own licenses, listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
- Report bugs or ask questions on [GitHub Issues](https://github.com/Kyounghun384929/deep-translation/issues).
