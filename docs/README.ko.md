# Deep Translation

> 매번 파파고, 구글번역기 띄우긴 귀찮고, 유명한 AI 번역기는 느려서 만들었습니다.

[English](../README.md) | **한국어**

[![Latest release](https://img.shields.io/github/v/release/Kyounghun384929/deep-translation)](https://github.com/Kyounghun384929/deep-translation/releases/latest)
[![License: Apache-2.0](https://img.shields.io/badge/License-Apache--2.0-blue.svg)](../LICENSE)

## 소개

- 텍스트를 선택하고 **Ctrl+C, C**(빠르게 두 번)를 누르면 번역 팝업이 뜨는 Windows 트레이 번역기입니다.
- 번역은 PC 안의 로컬 LLM이 합니다. 내장 엔진을 쓰면 원문이 PC 밖으로 나가지 않습니다.
- 기본은 **모든 언어 → 한국어**이고, 원문이 한국어면 **영어**로 번역합니다. 팝업에서 바로 바꿀 수 있습니다.
- 결과가 실시간으로 나오고, 원문을 고치면 자동으로 다시 번역합니다.
- 단축키 변경, 용어집, 라이트·다크 테마를 지원합니다.

<p align="center">
  <img src="translation.ko.png" alt="Deep Translation 번역 팝업: 영어 원문을 한국어로 번역한 화면과 다시 번역·복사 버튼" width="460">
  <img src="settings.ko.png" alt="Deep Translation 설정 창의 번역 엔진 탭: 내장 엔진 모델 목록과 다운로드 상태" width="480">
</p>

## 모델

- 설정에서 모델을 하나 골라 한 번만 내려받으면 됩니다. 모두 4비트(Q4_K_M) GGUF 파일입니다.
- 모르겠으면 기본 모델 **Qwen3.5 4B**를 쓰세요. RAM이 8 GB 이하이거나 GPU가 없으면 가장 가벼운 **Hy-MT3 1.8B**부터 시작하세요.

| 모델 | 다운로드 | 실행 메모리 (추정) | 특징 |
|---|---|---|---|
| [**Qwen3.5 4B**](https://huggingface.co/Qwen/Qwen3.5-4B) (기본) | 2.6 GB | 약 4 GB | 범용, 201개 언어·방언 |
| [**Hy-MT3 7B**](https://huggingface.co/tencent/Hy-MT3-7B) | 4.8 GB | 약 6.5 GB | 번역 전용, 102개 언어. 가장 큼 |
| [**Hy-MT3 1.8B**](https://huggingface.co/tencent/Hy-MT3-1.8B) | 1.3 GB | 약 2 GB | 번역 전용, 102개 언어. 가장 가벼움 |
| [**Qwen3 4B Instruct (2507)**](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507) | 2.3 GB | 약 4 GB | 범용, 이전 세대 Qwen |
| [**Gemma 4 E4B**](https://huggingface.co/google/gemma-4-E4B-it) | 4.6 GB | 약 6.5 GB | Google 범용, 140개 이상 언어 |

- 실행 메모리는 직접 측정하지 않은 추정값(기본 컨텍스트 8K 기준)입니다. 지원 언어 수는 각 모델 카드의 표기입니다.
- 모든 모델은 Apache-2.0입니다. LM Studio 등에서 받아 둔 `.gguf`는 **내 GGUF 파일**로 골라 바로 쓸 수 있습니다.

## 사용법

1. **설치**: [Releases](https://github.com/Kyounghun384929/deep-translation/releases/latest)에서 `DeepTranslation-Setup-<버전>.exe`를 받아 실행합니다. 설치 없이 쓰려면 `DeepTranslation.exe`를 실행하세요.
2. **모델 받기**: 받아 둔 모델이 없으면 설정 창이 열립니다. **번역 엔진**에서 모델을 고르고 **다운로드**를 누르세요.
3. **번역**: 번역할 텍스트를 선택하고 **Ctrl+C, C**를 누르세요.

- **SmartScreen 경고**: 코드 서명이 없어 경고가 뜰 수 있습니다. **추가 정보 → 실행**을 누르세요.
- **대상 언어 바꾸기**: 팝업의 **번역 →** 드롭다운을 쓰세요. 기본 언어는 **설정 → 번역**에서 정합니다.
- **다시 번역**: 원문을 고치면 자동으로 다시 번역합니다. **다시 번역** 버튼이나 **Ctrl+Enter**는 캐시를 무시하고 새로 번역합니다.
- **복사·닫기**: **복사** 버튼으로 복사하고 **Esc**로 닫습니다. **📌**로 창을 고정할 수 있습니다.
- **직접 입력**: 트레이 아이콘을 더블클릭하면 번역 창이 열립니다.
- **용어집**: **설정 → 번역 → 용어집**에 한 줄에 하나씩 `원어 = 번역어`를 적으세요.
- **단축키 변경**: **설정 → 단축키**에서 바꿉니다. **두 번 눌러 실행** 여부도 고를 수 있습니다.

## 기타

<details>
<summary>시스템 요구 사항</summary>

- Windows 10/11 x64가 필요합니다. 작은 모델은 RAM 8 GB, 디스크 2 GB면 쓸 수 있습니다.
- GPU가 없어도 CPU로 동작하지만 느립니다. Vulkan 지원 GPU(VRAM 6 GB 이상)를 권장합니다.
- 7B 같은 큰 모델은 RAM 16 GB와 디스크 6 GB 이상을 권장합니다.

</details>

<details>
<summary>설치와 제거</summary>

- 릴리스에는 설치 프로그램, 단일 `DeepTranslation.exe`, `SHA256SUMS.txt`, `LICENSE`, `THIRD-PARTY-NOTICES.txt`가 올라갑니다.
- 설치 프로그램은 한국어·영어를 지원하고, Windows 시작 시 자동 실행은 기본으로 꺼져 있습니다.
- 제거할 때 설정·모델 데이터를 지울지 묻고, 기본 선택은 **유지**입니다. 앱이 실행 중이면 제거가 막히니 트레이 아이콘에서 먼저 **종료**하세요.
- 조용한 제거(`/SILENT`)는 데이터를 유지하고, 앱이 실행 중이면 중단됩니다.

</details>

<details>
<summary>엔진과 설정</summary>

- 첫 번역 때 내장 엔진(`llama.cpp`, 약 33 MB)을 자동으로 받습니다. Vulkan GPU로 먼저 실행하고 실패하면 CPU로 전환합니다.
- GPU 드라이버를 업데이트했다면 **설정 → 번역 엔진**에서 **GPU 다시 시도**를 누르세요. CPU로 전환된 상태에서만 보입니다.
- **엔진 업데이트 확인**으로 엔진을 올리고 **기본 버전으로 되돌리기**로 되돌립니다. **컨텍스트 길이**(4K–32K, 기본 8K)도 같은 화면에서 바꿉니다.
- 쓰지 않으면 기본 5분 뒤 엔진을 내려 RAM과 VRAM을 비웁니다. 번역 중에는 내리지 않습니다.
- 화면 언어는 처음에 Windows 표시 언어를 따릅니다. **설정 → 일반**에서 언어, 테마, 창 위치, 자동 실행, 업데이트 확인을 바꿉니다.
- 앱 업데이트는 하루 1회 자동으로 확인합니다. 트레이 우클릭 → **앱 업데이트 확인**으로 직접 확인할 수도 있습니다.
- Windows 스마트 앱 컨트롤이 켜진 PC에서는 서명된 `Ollama` 엔진을 자동으로 받습니다(약 1.4 GB 다운로드, 설치 후 약 119 MB). 이 경우 `ollama create`로 모델을 등록하므로 디스크 공간이 더 들 수 있습니다.

</details>

<details>
<summary>모델 다운로드와 관리</summary>

- 모델은 Hugging Face의 고정된 커밋에서 받고 SHA-256을 검증합니다. 맞지 않으면 파일을 지우고 앱 업데이트를 안내합니다.
- 받다 만 파일은 **이어서 다운로드**로 이어받습니다. 다운로드 전에 디스크 여유 공간(필요량 + 500 MB)과 RAM을 확인합니다.
- GGUF는 Qwen·Gemma는 unsloth가 변환한 파일을, Hy-MT3는 Tencent가 직접 배포한 파일을 씁니다. 원본 라이선스는 각 모델 카드에서 확인하세요.
- 모델 이름에 맞춰 샘플링과 프롬프트를 자동으로 맞춥니다. 끄려면 `settings.json`에 `"UseModelProfile": false`를 추가하세요.
- 이전 버전의 EXAONE 3.5 2.4B나 HyperCLOVA X SEED 1.5B를 쓰던 설정은 Hy-MT3 1.8B로 자동 전환됩니다. 받아 둔 파일은 **내 GGUF 파일**로 계속 쓸 수 있고, 설정 창의 **삭제** 버튼으로 지울 수 있습니다.
- **내 GGUF 파일**은 **설정 → 번역 엔진**에서 고르고 **찾아보기…**로 지정합니다. 앱은 이 파일을 삭제하지 않습니다.

</details>

<details>
<summary>외부 서버 (LM Studio 등)</summary>

- **설정 → 번역 엔진**에서 **외부 서버**를 고르면 OpenAI 호환 서버를 쓸 수 있습니다. 검증한 것은 LM Studio뿐이고, Ollama·`llama-server`·vLLM 프리셋은 검증하지 않았습니다.
- LM Studio는 Developer 탭에서 서버를 켠 뒤 **LM Studio** 프리셋이나 **자동 찾기**를 누르세요. 인증이 필요하면 **API 키 (선택)** 칸에 입력합니다.
- 모델을 자동으로 두면 마지막으로 성공한 모델부터 시도합니다. LM Studio는 내린 모델도 목록에 남기니, 이전 모델이 계속 쓰이면 모델 칸에 직접 지정하세요.

</details>

<details>
<summary>문제 해결</summary>

- **호박색 경고**: 출력 한도에 걸리거나 연결이 끊겨 번역이 불완전하다는 뜻이며, 이 결과는 캐시되지 않습니다. **다시 번역**을 누르거나 원문을 나눠 번역하고, 긴 글이면 **컨텍스트 길이**를 늘리세요.
- **"내장 번역 엔진을 시작하지 못했습니다."**: 대개 메모리 부족입니다. 더 작은 모델을 고르세요.
- **"번역 서버에 연결할 수 없습니다"**: 외부 서버가 켜져 있는지, 주소와 API 키가 맞는지 확인하세요.
- **번역이 느림**: 첫 번역은 모델을 올리는 시간이 걸립니다. 계속 느리면 더 작은 모델이나 GPU를 쓰세요.
- **Ctrl+C, C가 안 됨**: 관리자 권한으로 실행 중인 창에서는 전역 단축키가 동작하지 않습니다.
- **데이터 위치**: 설정은 `%APPDATA%\DeepTranslation\settings.json`, 모델은 `%LOCALAPPDATA%\DeepTranslation\models`, 엔진은 `%LOCALAPPDATA%\DeepTranslation\llama`입니다.

</details>

<details>
<summary>개인정보와 보안</summary>

- 내장 엔진은 원문을 PC 안에서만 처리합니다. 외부 서버 모드에서는 원문이 지정한 그 서버로 전송됩니다.
- 앱이 접속하는 곳은 `huggingface.co`(모델)와 `github.com`·`api.github.com`(엔진, 업데이트)뿐입니다. 사용 통계는 수집하지 않습니다.
- 앱 업데이트, 엔진, 모델은 SHA-256 검증을 통과해야 설치합니다. 코드 서명이 없고, 이미 설치된 파일은 다시 검증하지 않으며, GitHub 계정이나 릴리스 빌드 탈취는 막지 못합니다.
- 외부 서버의 API 키는 `settings.json`에 평문으로 저장됩니다.

</details>

<details>
<summary>개발</summary>

- 빌드는 .NET 8 SDK와 Inno Setup 6이 필요합니다. 저장소 루트에서 `powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Installer`를 실행하면 `dist/`에 결과가 생깁니다.
- `DeepTranslation.exe --selftest --no-llm`은 모델 없이 순수 로직을 검사합니다. 설정과 모델 폴더를 읽기만 하고, 릴리스 CI도 이 검사를 실행합니다.
- `DeepTranslation.exe --render-ui <폴더>`는 창 없이 설정 창과 팝업의 여러 상태를 PNG로 그립니다. 이 문서의 스크린샷이 그렇게 만든 이미지이며, 팝업의 번역문은 예시 문구입니다.

</details>

## 라이선스와 문의

- 이 앱은 **Apache License 2.0**입니다([LICENSE](../LICENSE), [NOTICE](../NOTICE)). 구성요소와 모델은 각자의 라이선스를 따르며, 자세한 내용은 [THIRD-PARTY-NOTICES.txt](../THIRD-PARTY-NOTICES.txt)에 있습니다.
- 버그 제보와 문의는 [GitHub Issues](https://github.com/Kyounghun384929/deep-translation/issues)에 남겨 주세요.
