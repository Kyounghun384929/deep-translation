namespace DeepTranslation.Services;

/// <summary>
/// 모델별 번역 생성 설정 (샘플링·프롬프트 방식). 모델 이름으로 자동 선택하며 설정 창에는 읽기 전용 한 줄로만 보인다.
/// 판별 이름: 내장 엔진(카탈로그·사용자 GGUF, llama.cpp·Ollama 공통)은 GGUF 파일 이름 전체(ModelInfo.ProfileName),
/// 외부 서버는 서버의 모델명. Qwen3.5 생각 끄기(EmbeddedEngine)도 같은 이름으로 이 함수(For)가 판별한다.
/// 값은 각 모델 카드의 권장값에서 출발한다. 번역 전용 모델(Hy-MT)은 카드 값을 그대로 쓰고,
/// 범용 모델은 카드의 top_k/top_p를 쓰되 온도만 번역용으로 낮춘다 — 낮은 온도가 번역 품질에 유리하다
/// (Peng et al. 2023, arXiv:2303.13780). null 항목은 요청에 넣지 않아 서버 기본값을 따른다.
/// settings.json의 UseModelProfile이 false이면 샘플링·프롬프트 프로필을 쓰지 않는다 (TranslationService).
/// </summary>
public sealed record ModelProfile(double Temperature, double? TopP = null, int? TopK = null, double? MinP = null,
    double? RepeatPenalty = null, bool UserTurnPrompt = false, string Family = "", bool ThinkingOff = false)
{
    // Hy-MT3 카드(1.8B·7B): temperature 0.7, top_p 0.6, top_k 20, repetition_penalty 1.05, 기본 system_prompt 없음.
    // 지시는 사용자 턴의 공식 템플릿으로 보낸다 (Hy-MT2·HY-MT1.5도 같은 값·템플릿).
    private static readonly ModelProfile HyMt = new(0.7, 0.6, 20, 0, 1.05, UserTurnPrompt: true, Family: "Hy-MT");

    // Qwen3.5·Qwen3-Instruct 카드(비사고 모드): top_p 0.8, top_k 20, min_p 0.
    // presence_penalty는 카드가 "언어 섞임" 위험을 경고하므로 번역에서는 쓰지 않는다.
    private static readonly ModelProfile Qwen = new(0.2, 0.8, 20, 0, Family: "Qwen");

    // Qwen3.5는 thinking이 기본 켜져 있어 llama-server 기동 시 꺼야 즉답한다 (샘플링 값은 Qwen과 같다)
    private static readonly ModelProfile Qwen35 = Qwen with { Family = "Qwen3.5", ThinkingOff = true };

    // Gemma 4 카드: top_p 0.95, top_k 64 (온도 1.0은 범용 대화용).
    private static readonly ModelProfile Gemma = new(0.2, 0.95, 64, 0, Family: "Gemma");

    /// <summary>
    /// 판별용 이름: 소문자로 바꾸고 영문·숫자·'.' 이외의 문자는 '-'로 바꾼다 (사용자 GGUF Id와 같은 규칙, 길이는 자르지 않는다).
    /// 그래서 "Hy_MT", "Hy MT", "hy-mt"가 같게 판별된다.
    /// </summary>
    internal static string NormalizeName(string name) =>
        new(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c == '.' ? c : '-').ToArray());

    /// <summary>모델 이름에 맞는 프로필 (부분 문자열 판별). 모르는 모델(목록에서 뺀 EXAONE·HyperCLOVA X 포함)은 null.</summary>
    public static ModelProfile? For(string model)
    {
        string m = NormalizeName(model);
        if (m.Contains("hy-mt") || m.Contains("hunyuan-mt")) return HyMt;
        if (m.Contains("gemma")) return Gemma;
        if (m.Contains("qwen3.5")) return Qwen35;
        if (m.Contains("qwen")) return Qwen;
        return null;
    }
}
