using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeepTranslation.Services;

namespace DeepTranslation.Models;

public class AppSettings
{
    /// <summary>설정 창 언어: "en" | "ko".</summary>
    public string UiLanguage { get; set; } = "en";

    /// <summary>번역 엔진 모드: "Embedded"(내장 llama.cpp) 또는 "LmStudio"(외부 OpenAI 호환 서버).</summary>
    public string EngineMode { get; set; } = "Embedded";

    /// <summary>내장 엔진에서 사용할 모델의 카탈로그 Id (ModelCatalog 참조). "custom"이면 CustomModelPath 사용.</summary>
    public string EmbeddedModelId { get; set; } = ModelCatalog.DefaultId;

    /// <summary>
    /// 교체·제거로 자동 이전되기 전의 모델 Id (예: "hy-mt2-7b"). 비어 있으면 이전이 없었다.
    /// 설정 창은 이 값이 있고 후속 모델 파일이 아직 없을 때 교체 안내를 보인다. 후속 모델을 받거나 다른 모델로 저장하면 지운다.
    /// </summary>
    public string ReplacedModelId { get; set; } = "";

    /// <summary>
    /// 모델 이름에 따른 자동 설정(ModelProfile: 샘플링·프롬프트 방식)을 쓸지 여부. 설정 창에는 노출하지 않는다 (settings.json에서만 바꾼다).
    /// false이면 Temperature 설정만 보내고 나머지는 서버 기본값을 쓴다. Qwen3.5 생각 끄기(엔진 기동 인자)는 이 값과 무관하다.
    /// </summary>
    public bool UseModelProfile { get; set; } = true;

    /// <summary>내장 엔진으로 직접 실행할 GGUF 파일 경로 (LM Studio 등에서 받은 모델 재사용).</summary>
    public string CustomModelPath { get; set; } = "";

    /// <summary>설치한 llama.cpp 릴리스 태그 (예: "b10123"). 비어 있으면 앱에 고정된 기본 버전.</summary>
    public string LlamaVersion { get; set; } = "";

    /// <summary>내장 엔진 유휴 언로드 대기 시간(분). 0이면 언로드하지 않음.</summary>
    public int IdleUnloadMinutes { get; set; } = 5;

    /// <summary>내장 엔진 컨텍스트 길이(토큰). 원문 길이 안내의 기준으로도 쓰인다.</summary>
    public int ContextSize { get; set; } = 8192;

    public string ServerUrl { get; set; } = "http://localhost:1234";

    /// <summary>외부 서버가 인증을 요구할 때만 사용 (Bearer 토큰). 비어 있으면 헤더를 보내지 않는다.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>비어 있으면 서버에 로드된 첫 번째 모델을 자동 사용.</summary>
    public string Model { get; set; } = "";

    public string TargetLanguage { get; set; } = "한국어";

    /// <summary>원문이 이미 한국어일 때 대신 번역할 언어.</summary>
    public string KoreanSourceTarget { get; set; } = "영어";

    public bool HotkeyEnabled { get; set; } = true;

    /// <summary>번역 단축키 조합 (예: "Ctrl+C", "Alt+Q", "F9").</summary>
    public string HotkeyGesture { get; set; } = "Ctrl+C";

    /// <summary>true면 짧은 간격으로 두 번 눌러야 발동. Ctrl+C 조합은 항상 두 번 누르기.</summary>
    public bool HotkeyDoublePress { get; set; } = true;

    /// <summary>팝업 테마: "System"(Windows 설정 따름) | "Light" | "Dark".</summary>
    public string Theme { get; set; } = "System";

    /// <summary>시작 시 하루 한 번 GitHub Releases에서 새 버전을 확인할지 여부.</summary>
    public bool AutoUpdateCheck { get; set; } = true;

    /// <summary>마지막 업데이트 확인 시각(UTC) — 과도한 API 호출을 막는다.</summary>
    public DateTime LastUpdateCheckUtc { get; set; } = DateTime.MinValue;

    public bool RunAtStartup { get; set; } = false;
    public bool PopupNearCursor { get; set; } = true;
    public bool CloseOnFocusLoss { get; set; } = true;
    public double Temperature { get; set; } = 0.2;
    public int DoublePressWindowMs { get; set; } = 500;

    /// <summary>자동 모드에서 마지막으로 성공한 모델. 재시작 직후에도 바로 이 모델부터 시도한다.</summary>
    public string LastWorkingModel { get; set; } = "";

    /// <summary>사용자 용어집. 한 줄에 하나씩 "원어 = 번역어" 형식으로 시스템 프롬프트에 주입된다.</summary>
    public string Glossary { get; set; } = "";

    [JsonIgnore]
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DeepTranslation", "settings.json");

    /// <summary>카탈로그에서 빠져 후속 모델로 옮기는 내장 모델 Id (v1.1.3: Hy-MT2 → Hy-MT3, 이후 EXAONE·HyperCLOVA X 제거).
    /// 남은 파일 정리 목록은 ModelCatalog.Retired에 있다.</summary>
    private static readonly Dictionary<string, string> ReplacedModelIds = new()
    {
        ["hy-mt2-7b"] = "hy-mt3-7b",
        ["hy-mt2-1.8b"] = "hy-mt3-1.8b",
        // 비상업 라이선스라 목록에서 뺐다. 저사양 PC용 소형 모델이었으므로 같은 급의 Apache-2.0 번역 전용 모델로 옮긴다.
        ["exaone-3.5-2.4b"] = "hy-mt3-1.8b",
        // 소형 모델인 HyperCLOVA X SEED 1.5B도 목록에서 뺐다. 같은 급의 Hy-MT3 1.8B로 옮긴다.
        ["hyperclovax-seed-1.5b"] = "hy-mt3-1.8b",
    };

    /// <summary>교체된 모델 Id면 후속 모델 Id를, 아니면 그대로 돌려준다.</summary>
    internal static string ReplacementModelId(string id) =>
        ReplacedModelIds.TryGetValue(id, out var next) ? next : id;

    /// <summary>첫 실행 시 시스템 UI 언어에 따라 기본 언어를 정한다 (한국어면 "ko", 그 외 "en").</summary>
    internal static string DefaultUiLanguage() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ko", StringComparison.OrdinalIgnoreCase)
            ? "ko" : "en";

    public static AppSettings Load()
    {
        // 설정 파일이 없을 때(첫 실행)만 시스템 UI 언어로 초기화한다
        if (!File.Exists(FilePath))
            return new AppSettings { UiLanguage = DefaultUiLanguage() };

        try
        {
            return FromJson(File.ReadAllText(FilePath));
        }
        catch
        {
            // 손상된 설정 파일은 기본값으로 대체
        }
        return new AppSettings { UiLanguage = DefaultUiLanguage() };
    }

    /// <summary>설정 JSON을 읽고 카탈로그에서 빠진 모델 Id를 후속 모델로 옮긴다 (Load와 자체 검사 공용). JSON이 깨졌으면 예외.</summary>
    internal static AppSettings FromJson(string json)
    {
        var s = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings { UiLanguage = DefaultUiLanguage() };
        // 이전 버전에서 고른 모델이 카탈로그에서 빠졌으면 후속 모델로 옮긴다 (설정 창이 기본 모델로 되돌리지 않게).
        // 옮긴 사실은 ReplacedModelId에 남겨 설정 창이 새 파일을 받으라고 안내하게 한다.
        string next = ReplacementModelId(s.EmbeddedModelId);
        if (next != s.EmbeddedModelId)
        {
            s.ReplacedModelId = s.EmbeddedModelId;
            s.EmbeddedModelId = next;
        }
        return s;
    }

    /// <summary>
    /// 화면 렌더(--render-ui) 전용: true이면 Save()가 아무것도 쓰지 않는다 (가짜 설정이 사용자 settings.json을 덮지 않게).
    /// 제품 경로에서는 항상 false다. 설정 파일 키나 환경 변수로는 바꿀 수 없다.
    /// </summary>
    internal static bool SaveDisabled { get; set; }

    public void Save()
    {
        if (SaveDisabled) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 저장 실패는 치명적이지 않음
        }
    }
}
