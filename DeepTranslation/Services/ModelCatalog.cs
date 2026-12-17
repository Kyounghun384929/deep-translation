using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using DeepTranslation.Models;

namespace DeepTranslation.Services;

/// <summary>내장 번역 엔진에서 선택할 수 있는 GGUF 모델의 정적 카탈로그.</summary>
public static class ModelCatalog
{
    /// <summary>카탈로그 항목. Id는 llama-server의 모델 별칭(-a)으로도 사용된다.
    /// FileName이 절대 경로면 사용자 GGUF(크기 검증 없음, SizeBytes=0).
    /// Tag: 용도 배지 키(model.tag.*). Sha256: 다운로드 후 검증할 해시(사용자 GGUF는 빈 값).
    /// RunGb: 실행에 필요한 대략의 메모리(GB). Source: GGUF 파일을 올린 곳. SourceIsMaker: 모델 제작사가 직접 올렸는지.</summary>
    public sealed record ModelInfo(string Id, string DisplayName, string FileName,
        string Url, long SizeBytes, string LicenseKey, string Tag = "",
        string Sha256 = "", double RunGb = 0, string Source = "", bool SourceIsMaker = false)
    {
        public string FilePath => Path.IsPathRooted(FileName) ? FileName : Path.Combine(ModelsDir, FileName);

        /// <summary>중단된 다운로드 조각 (ModelDownloader가 쓰는 이름).</summary>
        public string PartPath => FilePath + ".part";

        /// <summary>
        /// 자동 설정(ModelProfile)과 Qwen3.5 생각 끄기를 판별하는 이름: GGUF 파일 이름 전체.
        /// 사용자 GGUF의 Id는 40자로 잘릴 수 있으므로 Id 대신 이 이름을 쓴다.
        /// </summary>
        public string ProfileName => Path.GetFileName(FilePath);

        /// <summary>파일이 존재하고 크기가 정확히 일치하면 다운로드 완료로 본다 (사용자 GGUF는 존재만 확인).
        /// 해시는 다운로드 직후에만 검증하고, 여기서는 다시 계산하지 않는다.</summary>
        public bool IsDownloaded => File.Exists(FilePath) && (SizeBytes == 0 || new FileInfo(FilePath).Length == SizeBytes);

        /// <summary>사용자가 지정한 외부 GGUF인지 — 앱 소유 파일이 아니므로 삭제하지 않는다.</summary>
        public bool IsCustom => SizeBytes == 0;

        /// <summary>중단된 다운로드로 받아 둔 크기(바이트). 없으면 0. 사용자 GGUF는 항상 0.</summary>
        public long PartialBytes => !IsCustom && File.Exists(PartPath) ? new FileInfo(PartPath).Length : 0;

        /// <summary>끝까지 받는 데 필요한 디스크 공간: 남은 크기 + 여유분. 이미 다 받은 조각(검증만 남음)이면 0.</summary>
        public long RequiredDiskBytes
        {
            get
            {
                long remaining = Math.Max(0, SizeBytes - PartialBytes);
                return remaining > 0 ? remaining + DiskMarginBytes : 0;
            }
        }

        /// <summary>UI 표시용 크기 (예: "2.5 GB").</summary>
        public string SizeText => GbText(SizeBytes > 0 ? SizeBytes : File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0);
    }

    /// <summary>설정의 EmbeddedModelId가 이 값이면 CustomModelPath의 GGUF를 쓴다.</summary>
    public const string CustomId = "custom";

    /// <summary>기본 모델 Id (설정 기본값). 모델 줄에 '권장' 표시가 붙는다.</summary>
    public const string DefaultId = "qwen3.5-4b";

    /// <summary>다운로드 전에 남겨 둘 디스크 여유분 (500 MB).</summary>
    public const long DiskMarginBytes = 500L * 1024 * 1024;

    /// <summary>화면 표시용 크기. 2^30으로 나눈 "GB" (Windows 탐색기와 같은 표기).</summary>
    public static string GbText(long bytes) => $"{bytes / 1073741824.0:0.0} GB";

    /// <summary>설정이 가리키는 내장 모델. 사용자 GGUF가 비어 있거나 알 수 없는 Id면 null.</summary>
    public static ModelInfo? Resolve(AppSettings s) =>
        s.EmbeddedModelId == CustomId ? Custom(s.CustomModelPath) : Find(s.EmbeddedModelId);

    /// <summary>
    /// 사용자 GGUF 항목. Id에 파일 이름(Hy-MT·Qwen3.5 판별용)과 경로·크기 해시(파일 교체 시 재기동·Ollama 재등록용)를 넣는다.
    /// Ollama 모델명에도 쓰이므로 소문자·숫자·'.'·'-'만 남긴다.
    /// </summary>
    public static ModelInfo? Custom(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        long size = File.Exists(path) ? new FileInfo(path).Length : 0;
        string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{path.ToLowerInvariant()}|{size}")))[..8];
        var stem = new string(Path.GetFileNameWithoutExtension(path).ToLowerInvariant()
            .Select(c => char.IsAsciiLetterOrDigit(c) || c == '.' ? c : '-').ToArray()).Trim('-', '.');
        if (stem.Length > 40) stem = stem[..40];
        return new ModelInfo($"custom-{stem}-{hash.ToLowerInvariant()}", Path.GetFileName(path), path, "", 0, "license.custom");
    }

    /// <summary>모델 파일 저장 폴더 (%LOCALAPPDATA%\DeepTranslation\models).</summary>
    public static string ModelsDir => ModelsDirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeepTranslation", "models");

    /// <summary>
    /// 화면 렌더(--render-ui)·자체 검사 전용: 사용자의 모델 폴더 대신 쓸 임시 폴더. 제품 경로에서는 항상 null이다.
    /// 설정 파일 키나 환경 변수로는 바꿀 수 없다 (코드에서만 설정).
    /// </summary>
    internal static string? ModelsDirOverride { get; set; }

    // 주소는 저장소 커밋에 고정한다 (resolve/<커밋>/<파일>). 원격 파일이 바뀌어도 같은 파일을 받고, 아래 크기·해시와 맞는다.
    // 커밋: https://huggingface.co/api/models/<저장소>/revision/main 의 "sha" (2026-12-17 조회).
    // 크기·SHA-256: 그 커밋의 LFS 포인터 https://huggingface.co/<저장소>/raw/<커밋>/<파일> 의 "size"·"oid sha256:".
    // 모델을 바꾸거나 올릴 때는 주소·크기·해시를 함께 갱신한다.
    // RunGb: README 표("RAM/VRAM while running") 기준, 직접 측정한 값 아님 (모델 파일 + 기본 8K 컨텍스트).
    public static readonly IReadOnlyList<ModelInfo> All = new[]
    {
        new ModelInfo("qwen3.5-4b", "Qwen3.5 4B",
            "Qwen3.5-4B-Q4_K_M.gguf",
            "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/e87f176479d0855a907a41277aca2f8ee7a09523/Qwen3.5-4B-Q4_K_M.gguf",
            2740937888, "license.apache", "general",
            Sha256: "00fe7986ff5f6b463e62455821146049db6f9313603938a70800d1fb69ef11a4", RunGb: 4, Source: "unsloth"),
        // Hy-MT3는 Hy-MT2와 구조·토크나이저·chat template이 같다 (hunyuan-dense). 이전 Id는 AppSettings에서 옮긴다.
        new ModelInfo("hy-mt3-7b", "Hy-MT3 7B",
            "Hy-MT3-7B-Q4_K_M.gguf",
            "https://huggingface.co/tencent/Hy-MT3-7B-GGUF/resolve/4447cb3fa166b0a9b7219fe942a7fa979ac46423/Hy-MT3-7B-Q4_K_M.gguf",
            5145531232, "license.apache", "mt",
            Sha256: "e08a5098918c6615e1a84fbe714637237bfdc832e17761bdde4bb65878eb17c9", RunGb: 6.5, Source: "Tencent", SourceIsMaker: true),
        // 7B와 같은 hunyuan-dense 구조 — 번역 전용 모델 중 메모리가 가장 적다 (실행 약 2GB)
        new ModelInfo("hy-mt3-1.8b", "Hy-MT3 1.8B",
            "Hy-MT3-1.8B-Q4_K_M.gguf",
            "https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF/resolve/02969629feae5b30a9c084179517a5de188f8862/Hy-MT3-1.8B-Q4_K_M.gguf",
            1348432160, "license.apache", "mt",
            Sha256: "bae6e591103654ff43ef0de7d1492f6e6df1f955505f6bb2cc52e86fc399a942", RunGb: 2, Source: "Tencent", SourceIsMaker: true),
        new ModelInfo("qwen3-4b-instruct-2507", "Qwen3 4B Instruct",
            "Qwen3-4B-Instruct-2507-Q4_K_M.gguf",
            "https://huggingface.co/unsloth/Qwen3-4B-Instruct-2507-GGUF/resolve/a06e946bb6b655725eafa393f4a9745d460374c9/Qwen3-4B-Instruct-2507-Q4_K_M.gguf",
            2497281120, "license.apache", "general",
            Sha256: "3605803b982cb64aead44f6c1b2ae36e3acdb41d8e46c8a94c6533bc4c67e597", RunGb: 4, Source: "unsloth"),
        new ModelInfo("gemma-4-e4b-it", "Gemma 4 E4B",
            "gemma-4-E4B-it-Q4_K_M.gguf",
            "https://huggingface.co/unsloth/gemma-4-E4B-it-GGUF/resolve/bfc15c382204943c3a8fff0c750b94ae2364d7a3/gemma-4-E4B-it-Q4_K_M.gguf",
            4977171584, "license.apache", "general",
            Sha256: "85a896a047553e842f25297ee5b031d64ff30147d9c4af17b1e4b394cd1fab87", RunGb: 6.5, Source: "unsloth"),
    };

    public static ModelInfo? Find(string id) => All.FirstOrDefault(m => m.Id == id);

    /// <summary>카탈로그에서 빠진 옛 모델. 교체 안내의 이전 이름과 남은 파일 정리에 쓴다 (후속 모델은 AppSettings.ReplacementModelId).
    /// Removed: 새 버전으로 교체된 것이 아니라 목록에서 뺀 모델 — 설정 창이 "교체" 대신 "목록에서 빠짐" 안내를 쓴다.</summary>
    public sealed record RetiredModel(string Id, string DisplayName, string FileName, bool Removed = false);

    /// <summary>
    /// 정리 대상은 이 목록의 정확한 파일 이름(과 그 .part)뿐이다.
    /// 모델 폴더의 다른 .gguf는 사용자가 직접 넣은 파일일 수 있으므로 절대 건드리지 않는다.
    /// </summary>
    public static readonly IReadOnlyList<RetiredModel> Retired = new[]
    {
        new RetiredModel("hy-mt2-7b", "Hy-MT2 7B", "Hy-MT2-7B-Q4_K_M.gguf"),       // v1.1.3: Hy-MT3 7B로 교체
        new RetiredModel("hy-mt2-1.8b", "Hy-MT2 1.8B", "Hy-MT2-1.8B-Q4_K_M.gguf"), // v1.1.3: Hy-MT3 1.8B로 교체
        new RetiredModel("exaone-3.5-2.4b", "EXAONE 3.5 2.4B", "EXAONE-3.5-2.4B-Instruct-Q4_K_M.gguf", Removed: true), // 비상업 라이선스로 목록에서 제거
        new RetiredModel("hyperclovax-seed-1.5b", "HyperCLOVA X SEED 1.5B", "hyperclovax-seed-text-instruct-1.5b-q4_k_m.gguf", Removed: true), // 목록에서 제거
    };

    /// <summary>
    /// dir에서 퇴역 모델 파일(Retired의 정확한 이름과 그 .part)을 찾는다.
    /// keepPaths(사용자 GGUF 경로)가 가리키는 파일은 결과에서 뺀다 — 사용자가 그 파일을 직접 고른 경우다.
    /// </summary>
    public static List<FileInfo> FindRetiredFiles(string dir, IEnumerable<string> keepPaths)
    {
        var result = new List<FileInfo>();
        if (!Directory.Exists(dir)) return result;

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in keepPaths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            try { keep.Add(Path.GetFullPath(p)); } catch { } // 잘못된 경로는 어떤 파일도 가리키지 않는다
        }

        foreach (var r in Retired)
            foreach (string name in new[] { r.FileName, r.FileName + ".part" })
            {
                string path = Path.GetFullPath(Path.Combine(dir, name));
                if (File.Exists(path) && !keep.Contains(path)) result.Add(new FileInfo(path));
            }
        return result;
    }

    /// <summary>모델 폴더가 있는 드라이브의 (이름, 여유 바이트). 이름은 "C:" 형식(끝의 '\' 제외). 알 수 없으면 null — 호출부는 공간 검사를 건너뛴다.</summary>
    public static (string Drive, long FreeBytes)? ModelsDriveFreeSpace()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(ModelsDir)!);
            return (drive.Name.TrimEnd('\\'), drive.AvailableFreeSpace);
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    /// <summary>
    /// PC의 물리 메모리(바이트). 읽지 못하면 0.
    /// GC.GetGCMemoryInfo().TotalAvailableMemoryBytes는 "GC가 쓸 수 있는 한도"라서 작업 개체(job)·컨테이너·GCHeapHardLimit 제한을 따른다.
    /// 모델 메모리 경고는 그런 제한과 무관한 물리 RAM과 비교해야 하므로 GlobalMemoryStatusEx를 쓴다.
    /// </summary>
    public static long TotalPhysicalMemoryBytes()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.TotalPhys : 0;
    }
}
