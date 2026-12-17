using System.Diagnostics;
using System.Globalization;

namespace DeepTranslation.Services;

/// <summary>
/// --selftest --pairs에서 번역 한 쌍의 시간을 재는 기록기. 자체 검사가 TranslationService 콜백을 감싸서 쓰며,
/// 제품 경로(팝업·서비스)에는 선택 콜백(onRawDelta) 호출 한 줄만 있다. 모든 시각은 Stopwatch.GetTimestamp() 한 가지 기준이다.
/// 출력 단위는 "글자"다. SSE 청크 수는 토큰 수가 아니므로(한 청크에 토큰이 몇 개인지 알 수 없다) 토큰 처리량으로 쓰지 않는다.
/// </summary>
internal sealed class PairPerf
{
    private readonly long _start = Stopwatch.GetTimestamp();
    private long? _ready;       // 마지막 상태 알림 시각. 내장 엔진은 서버가 준비된 직후 "번역 중" 상태를 알린다 (외부 서버는 알리지 않는다)
    private long? _firstDelta;  // 필터를 거치기 전 첫 델타
    private long? _firstBody;   // 필터(생각 태그·언어 마커)를 통과한 첫 번역 본문
    private long? _end;

    /// <summary>TranslationService의 onStatus 자리에 넘긴다.</summary>
    public void OnStatus(string _) => _ready = Stopwatch.GetTimestamp();

    /// <summary>TranslationService의 onRawDelta 자리에 넘긴다.</summary>
    public void OnRawDelta(string _) => _firstDelta ??= Stopwatch.GetTimestamp();

    /// <summary>TranslationService의 onText 콜백을 감싼다 (본문이 처음 나타난 시각을 기록하고 원래 콜백을 부른다).</summary>
    public Action<string> WrapText(Action<string> inner) => text =>
    {
        if (text.Length > 0) _firstBody ??= Stopwatch.GetTimestamp();
        inner(text);
    };

    public void Finish() => _end = Stopwatch.GetTimestamp();

    /// <summary>측정값 한 줄. peakMb는 서버 프로세스의 최대 작업 집합(MB)이고, 읽지 못했으면 null("n/a").</summary>
    public string Format(int outChars, long? peakMb) =>
        Format(_start, _ready, _firstDelta, _firstBody, _end, outChars, Stopwatch.Frequency, peakMb);

    /// <summary>
    /// 시각(틱)과 출력 글자 수에서 보고 줄을 만든다 (순수 함수). 없는 시각은 "n/a".
    /// 초당 글자 수 = 출력 글자 수 ÷ (총시간 − 첫 델타까지의 시간). 첫 응답을 기다린 시간은 생성 속도에서 뺀다.
    /// </summary>
    internal static string Format(long start, long? ready, long? firstDelta, long? firstBody, long? end,
        int outChars, long frequency, long? peakMb)
    {
        var inv = CultureInfo.InvariantCulture;
        string Sec(long? t) => t is { } v ? ((double)(v - start) / frequency).ToString("0.00", inv) + "s" : "n/a";
        string rate = firstDelta is { } fd && end is { } e && e > fd
            ? (outChars / ((double)(e - fd) / frequency)).ToString("0.0", inv) + " chars/s"
            : "n/a";
        string peak = peakMb is { } mb ? mb.ToString(inv) + " MB" : "n/a";
        return $"engine-ready={Sec(ready)} first-delta={Sec(firstDelta)} first-body={Sec(firstBody)} total={Sec(end)} " +
               $"out={outChars.ToString(inv)} chars rate={rate} (chars, not tokens; first delta to end) server-peak-ws={peak}";
    }
}
