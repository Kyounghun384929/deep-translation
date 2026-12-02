using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepTranslation.Models;

public class AppSettings
{
    /// <summary>설정 창 언어: "en" | "ko".</summary>
    public string UiLanguage { get; set; } = "en";

    /// <summary>번역 엔진 모드: "Embedded"(내장 llama.cpp) 또는 "LmStudio"(외부 OpenAI 호환 서버).</summary>
    public string EngineMode { get; set; } = "Embedded";

    /// <summary>내장 엔진에서 사용할 모델의 카탈로그 Id (ModelCatalog 참조). "custom"이면 CustomModelPath 사용.</summary>
    public string EmbeddedModelId { get; set; } = "qwen3.5-4b";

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

    /// <summary>카탈로그에서 후속 모델로 교체된 내장 모델 Id (v1.1.3: Hy-MT2 → Hy-MT3).</summary>
    private static readonly Dictionary<string, string> ReplacedModelIds = new()
    {
        ["hy-mt2-7b"] = "hy-mt3-7b",
        ["hy-mt2-1.8b"] = "hy-mt3-1.8b",
    };

    /// <summary>교체된 모델 Id면 후속 모델 Id를, 아니면 그대로 돌려준다.</summary>
    internal static string ReplacementModelId(string id) =>
        ReplacedModelIds.TryGetValue(id, out var next) ? next : id;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
                // 이전 버전에서 고른 모델이 카탈로그에서 빠졌으면 후속 모델로 옮긴다 (설정 창이 기본 모델로 되돌리지 않게)
                s.EmbeddedModelId = ReplacementModelId(s.EmbeddedModelId);
                return s;
            }
        }
        catch
        {
            // 손상된 설정 파일은 기본값으로 대체
        }
        return new AppSettings();
    }

    public void Save()
    {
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
