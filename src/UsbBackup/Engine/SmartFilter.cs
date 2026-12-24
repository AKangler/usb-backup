using System.Security.Cryptography;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>
/// 지능형 백업 규칙 (v2.1.0). 사용자 요청: 임시 저장 파일이나 필요 없는 파일까지 백업되니 지능적으로 백업하고 싶음.
/// 확장자 분류(화이트리스트)를 통과한 파일 중에서도 '업무 데이터가 아닌 것'을 규칙으로 걸러 냅니다.
/// 규칙마다 켜고 끌 수 있고(설정 SmartRules), 미리보기·로그에 규칙별 제외 건수와 줄어든 용량을 보여 줍니다.
///   EmptyFiles     빈 파일 (0바이트)
///   TinyImages     아주 작은 그림 (기본 4KB 미만 아이콘·버튼 그림, 웹페이지·프로그램 부속)
///   WebPageFolders 웹페이지 저장 때 생기는 '이름_files' 폴더 (옆에 같은 이름 .htm/.html 이 있을 때만)
///   CacheFolders   썸네일·캐시·충돌 덤프 이름 폴더 (thumbnails, GPUCache, Code Cache, CachedData, Crashpad …)
///   TempNames      잠금·임시 이름 파일 (.~lock.*, 맥 '._' 부속 파일, ~WRL·~WRD 워드 임시)
///   중복 파일은 DuplicateMode: Report(알려 주기만, 기본) / Skip(하나만 백업) / Off
/// 기존 백업에 이미 들어간 해당 파일은 지우지 않고 다음 백업 때 삭제보관함으로 옮깁니다(보관 기간 안에 되살림 가능).
/// 외부 API·AI 는 쓰지 않습니다(파일이 회사 밖으로 나가지 않음).
/// </summary>
public sealed class SmartFilter
{
    public const string EmptyFiles = "EmptyFiles", TinyImages = "TinyImages", WebPageFolders = "WebPageFolders",
                        CacheFolders = "CacheFolders", TempNames = "TempNames";

    /// <summary>규칙 목록 (화면 체크박스 순서)</summary>
    public static readonly (string Key, string Label, string Tip)[] All =
    [
        (EmptyFiles, "빈 파일(0바이트)", "내용이 없는 파일"),
        (TinyImages, "아주 작은 그림", "아이콘·버튼 같은 작은 그림 (설정 TinyImageBytes, 기본 4KB 미만)"),
        (WebPageFolders, "웹페이지 저장 폴더", "웹페이지를 저장할 때 생기는 '이름_files' 폴더 (같은 이름 .htm/.html 이 옆에 있을 때만)"),
        (CacheFolders, "썸네일·캐시 폴더", "thumbnails, GPUCache, Code Cache, CachedData, Crashpad 같은 폴더"),
        (TempNames, "잠금·임시 이름 파일", ".~lock.*, 맥 '._' 부속 파일, ~WRL·~WRD 워드 임시 파일"),
    ];

    /// <summary>썸네일·캐시로 보는 폴더 이름 (대소문자 무시, 정확히 같을 때)</summary>
    public static readonly HashSet<string> CacheDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "thumbnails", ".thumbnails", "Thumbs", "thumbcache", "cache2", "GPUCache", "Code Cache", "CachedData", "ShaderCache",
        "Crashpad", "CrashDumps", "Crash Reports", "OneDriveTemp", "Temporary Files", "~tmp", "_temp", "WebCache",
    };

    private static readonly HashSet<string> SmallImageExts = new(StringComparer.OrdinalIgnoreCase)
    { ".png", ".gif", ".bmp", ".jpg", ".jpeg", ".webp", ".svg", ".ico" };

    private static readonly string[] WebSuffixes = ["_files", ".files", "_파일"];
    private static readonly string[] HtmlExts = [".htm", ".html", ".mht", ".mhtml"];

    private readonly HashSet<string> _on;
    private readonly long _tinyBytes;

    public SmartFilter(BackupConfig cfg)
    {
        _on = new HashSet<string>(cfg.SmartRules ?? [], StringComparer.OrdinalIgnoreCase);
        _tinyBytes = Math.Max(0, cfg.TinyImageBytes);
        DuplicateMode = (cfg.DuplicateMode ?? "Report").Trim() switch
        {
            var m when m.Equals("Skip", StringComparison.OrdinalIgnoreCase) => "Skip",
            var m when m.Equals("Off", StringComparison.OrdinalIgnoreCase) => "Off",
            _ => "Report",
        };
    }

    public bool On(string key) => _on.Contains(key);
    public bool AnyOn => _on.Count > 0;
    /// <summary>Report / Skip / Off</summary>
    public string DuplicateMode { get; }

    /// <summary>파일 이름·크기 규칙. 걸리면 이유, 아니면 null</summary>
    public string? FileReason(string name, long size)
    {
        if (On(EmptyFiles) && size == 0) return "빈 파일";
        if (On(TempNames) && (name.StartsWith(".~lock.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("._", StringComparison.Ordinal)
                              || name.StartsWith("~WRL", StringComparison.OrdinalIgnoreCase) || name.StartsWith("~WRD", StringComparison.OrdinalIgnoreCase)))
            return "잠금·임시 이름 파일";
        if (On(TinyImages) && size > 0 && size < _tinyBytes && SmallImageExts.Contains(Path.GetExtension(name)))
            return $"작은 그림({_tinyBytes / 1024}KB 미만)";
        return null;
    }

    /// <summary>
    /// 폴더 규칙. 걸리면 이유(그 폴더와 하위 전체를 건너뜀). siblingExists: 부모 폴더의 파일 존재 확인(웹페이지 짝 확인용)
    /// </summary>
    public string? DirReason(string dirFullPath, Func<string, bool> siblingExists)
    {
        var t = dirFullPath.TrimEnd('\\', '/');
        var name = t[(t.LastIndexOfAny(['\\', '/']) + 1)..];
        if (On(CacheFolders) && CacheDirNames.Contains(name)) return $"썸네일·캐시 폴더({name})";
        if (On(WebPageFolders))
            foreach (var suf in WebSuffixes)
                if (name.Length > suf.Length && name.EndsWith(suf, StringComparison.OrdinalIgnoreCase))
                {
                    var stem = t[..^suf.Length];
                    if (HtmlExts.Any(x => siblingExists(stem + x))) return "웹페이지 저장 폴더";
                }
        return null;
    }

    /// <summary>예전 백업 기록 한 줄이 규칙에 걸리는지 (원본 경로의 폴더들 + 파일 이름·크기)</summary>
    public string? EntryReason(string sourcePath, long size, Func<string, bool> fileExists)
    {
        var parts = sourcePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var sep = sourcePath.Contains('\\') ? "\\" : "/";
        // 폴더 조각을 하나씩 늘려 가며 검사 (드라이브 루트는 제외)
        var prefix = sourcePath.StartsWith('/') ? "/" : "";
        for (int i = 0; i < parts.Length - 1; i++)
        {
            prefix = i == 0 ? prefix + parts[0] : prefix + sep + parts[i];
            if (i == 0) continue;
            if (DirReason(prefix, fileExists) is { } why) return why;
        }
        return FileReason(parts.Length > 0 ? parts[^1] : sourcePath, size);
    }

    // ───────────── 중복 파일 ─────────────

    /// <summary>같은 크기 묶음에서 내용 해시가 같은 파일 묶음 찾기 (minSize 미만 파일은 보지 않음). 각 묶음은 경로 정렬</summary>
    public static List<List<FileInfo>> FindDuplicates(IEnumerable<FileInfo> files, long minSize, CancellationToken ct, Action<string>? progress = null)
    {
        var result = new List<List<FileInfo>>();
        static long Len(FileInfo f) { try { return f.Length; } catch { return -1; } }
        var bySize = files.Select(f => (F: f, L: Len(f))).Where(x => x.L >= minSize).GroupBy(x => x.L, x => x.F).Where(g => g.Count() > 1);
        foreach (var g in bySize)
        {
            var byHash = new Dictionary<string, List<FileInfo>>();
            foreach (var f in g)
            {
                ct.ThrowIfCancellationRequested();
                string h;
                try { h = Hash(f.FullName); } catch { continue; } // 잠긴 파일 등은 중복 판단에서 뺌
                if (!byHash.TryGetValue(h, out var l)) byHash[h] = l = new List<FileInfo>();
                l.Add(f);
            }
            foreach (var l in byHash.Values.Where(l => l.Count > 1))
                result.Add(l.OrderBy(x => x.FullName, StringComparer.OrdinalIgnoreCase).ToList());
            progress?.Invoke($"중복 확인 중 … {result.Count:N0}묶음");
        }
        return result;
    }

    private static string Hash(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>중복 보고서 CSV (묶음 번호, 남길 파일 여부, 경로, 크기)</summary>
    public static string? SaveDuplicateReport(List<List<FileInfo>> groups, Func<List<FileInfo>, FileInfo> keeper, string dir, Action<string> log)
    {
        if (groups.Count == 0) return null;
        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"duplicates_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            using var w = new StreamWriter(path, false, new UTF8Encoding(true));
            w.WriteLine("묶음,구분,원본경로,크기");
            int n = 0;
            foreach (var g in groups)
            {
                n++;
                var k = keeper(g);
                foreach (var f in g)
                    w.WriteLine(string.Join(',', n.ToString(), f == k ? "남김" : "중복", BackupIndex.Csv(f.FullName), f.Length.ToString()));
            }
            return path;
        }
        catch (Exception ex) { log($"[주의] 중복 보고서 저장 실패: {ex.Message}"); return null; }
    }
}
