using System.Text;
using System.Text.RegularExpressions;

namespace UsbBackup.Engine;

/// <summary>백업 폴더 안에서 찾은 PC 별 백업 한 벌 (backup_index.csv 가 있는 폴더)</summary>
/// <param name="Path">백업 폴더 전체 경로 (예: F:\PC_Backup\JF-600S)</param>
/// <param name="Label">검색 시작 폴더 기준 상대 경로 = 보통 PC 이름 (예: JF-600S). 시작 폴더 자체면 "."</param>
/// <param name="LastBackup">backup_index.csv 마지막 수정 시각 (= 마지막 백업 시각에 가까움)</param>
public sealed record BackupSet(string Path, string Label, DateTime LastBackup)
{
    /// <summary>(v1.9.0) 백업 때 저장한 PC·사용자 정보 (없으면 옛 백업 → 추정값, 그것도 없으면 null)</summary>
    public PcIdentity? Identity { get; init; }

    /// <summary>화면 목록 표시용: "JF-600S   (마지막 백업 2026-12-06 18:02)" + 사용자 정보</summary>
    public string Display => $"{(Label == "." ? "(이 폴더)" : Label)}   (마지막 백업 {LastBackup:yyyy-MM-dd HH:mm})" +
                             (Identity is null ? "" : $"   {Identity.Summary}{(Identity.AppVersion.StartsWith("(추정") ? " (추정)" : "")}");

    /// <summary>폴더 이름(마지막 칸) = PC 이름</summary>
    public string PcName => Label == "." ? System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) : Label.Split('\\', '/').Last();
}

/// <summary>
/// 새 PC 복원 지원 (v1.8.0) ①: PC 이름이 바뀐 새 PC 에서도 옛 PC 의 백업을 고를 수 있게
/// 1차 백업(PC_Backup) 또는 NAS 사원 폴더 아래의 'PC 이름 폴더' 목록을 찾습니다.
///   - 이 PC 이름 폴더가 없어도(새 PC) 검색 시작 폴더(PC_Backup, NAS\사원이름)는 있으면 목록을 보여 줌
///   - 다른 사원 폴더까지 뒤지지 않도록 NAS 는 '사원이름' 폴더 아래만 찾음 (설정의 {NAME}\{PC} 기준)
///   - 읽기만 합니다
/// </summary>
public static class BackupSets
{
    /// <summary>searchRoot 자신과 그 아래 maxDepth 단계 폴더 중 backup_index.csv 가 있는 곳 (최근 백업 순)</summary>
    public static List<BackupSet> Find(string? searchRoot, int maxDepth = 2)
    {
        var list = new List<BackupSet>();
        if (string.IsNullOrWhiteSpace(searchRoot) || !Directory.Exists(searchRoot)) return list;
        void Walk(string dir, int depth)
        {
            var idx = Path.Combine(dir, BackupEngine.IndexFileName);
            if (File.Exists(idx))
            {
                var rel = Path.GetRelativePath(searchRoot, dir);
                list.Add(new BackupSet(dir, rel, File.GetLastWriteTime(idx)) { Identity = PcIdentity.LoadOrGuess(dir) });
                return; // 백업 폴더 안(분류 폴더 등)은 더 내려가지 않음
            }
            if (depth >= maxDepth) return;
            IEnumerable<string> subs;
            try { subs = Directory.EnumerateDirectories(dir).ToList(); } catch { return; }
            foreach (var s in subs)
            {
                var name = Path.GetFileName(s);
                // 프로그램이 쓰는 폴더·숨김 폴더는 건너뜀
                if (name.StartsWith('.') || name.StartsWith('_') || name is "logs" or "인수인계" or "UsbBackup") continue;
                Walk(s, depth + 1);
            }
        }
        Walk(Path.GetFullPath(searchRoot), 0);
        return list.OrderByDescending(s => s.LastBackup).ToList();
    }

    /// <summary>
    /// 폴더 템플릿에서 {PC} 가 들어간 칸 앞까지만 펼친 검색 시작 폴더.
    ///   "{PC}"         → baseDir                (PC_Backup 아래 PC 폴더들)
    ///   "{NAME}\{PC}"  → baseDir\사원이름        (내 이름 폴더 아래 PC 폴더들)
    ///   "{NAME}"       → baseDir\사원이름        ({PC} 가 없으면 전체 경로 = 한 벌)
    /// </summary>
    public static string SearchRootFor(string baseDir, string? subTemplate, BackupConfig cfg)
    {
        var parts = (subTemplate ?? "").Trim().Trim('\\', '/').Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var keep = parts.TakeWhile(p => !p.Contains("{PC}", StringComparison.OrdinalIgnoreCase)).Select(cfg.Expand).ToArray();
        return keep.Length == 0 ? baseDir : Path.Combine(new[] { baseDir }.Concat(keep).ToArray());
    }

    /// <summary>1차 백업 드라이브에서의 검색 시작 폴더 (예: F:\PC_Backup)</summary>
    public static string LocalSearchRoot(BackupConfig cfg, string driveRoot)
        => SearchRootFor(cfg.ResolvePaths(driveRoot).BaseDir, cfg.BackupSubFolder, cfg);

    /// <summary>NAS 의 검색 시작 폴더 (예: Z:\VOL1\DATA\홍길동)</summary>
    public static string NasSearchRoot(BackupConfig cfg)
        => SearchRootFor(BackupConfig.NormalizeNasPath(cfg.NasPath), cfg.NasSubFolder, cfg);

    /// <summary>목록에서 PC 이름(또는 상대 경로)이 같은 백업 찾기 (대소문자 무시)</summary>
    public static BackupSet? Pick(IEnumerable<BackupSet> sets, string pc)
        => sets.FirstOrDefault(s => s.Label.Equals(pc, StringComparison.OrdinalIgnoreCase))
           ?? sets.FirstOrDefault(s => s.PcName.Equals(pc, StringComparison.OrdinalIgnoreCase));
}

/// <summary>옛 사용자 폴더 → 새 사용자 폴더 (예: C:\Users\홍길동 → C:\Users\D)</summary>
public sealed record PathMapping(string OldProfile, string NewProfile)
{
    public override string ToString() => $"{OldProfile} → {NewProfile}";
}

/// <summary>
/// 새 PC 복원 지원 (v1.8.0) ②: 사용자 이름이 바뀐 PC 에서 옛 사용자 경로(C:\Users\옛사용자)를 현재 사용자 경로로 바꿉니다.
///   - 경로 하나 바꾸기(MapPath): 일반 복원의 '원래 위치'
///   - 글 안의 경로 바꾸기(ReplaceInText): VS Code settings.json, PowerShell 프로필, 환경변수 PATH 등
///     세 가지 표기를 모두 처리: C:\Users\a (일반) · C:\\Users\\a (JSON) · C:/Users/a (슬래시)
///   - 경계 검사: C:\Users\kim 은 C:\Users\kimchi 와 섞이지 않음
///   - 옛 사용자 찾기(Detect*): 백업 기록·설정 파일에서 가장 많이 나온 C:\Users\이름 을 고름
/// </summary>
public static class UserPathMap
{
    /// <summary>사용자 폴더가 아닌 공용 폴더 (옛 사용자 후보에서 제외)</summary>
    private static readonly HashSet<string> NotUsers = new(StringComparer.OrdinalIgnoreCase)
        { "Public", "Default", "Default User", "All Users", "defaultuser0", "WDAGUtilityAccount" };

    // C:\Users\이름 / C:\\Users\\이름 / C:/Users/이름 (이름에는 공백 가능, 경로 구분자·따옴표·; 앞까지)
    private static readonly Regex ProfileRx = new(
        @"(?<![\p{L}\p{N}])(?<drv>[A-Za-z]):(?<sep>\\\\|\\|/)Users\k<sep>(?<name>[^\\/""'`;:*?<>|\r\n\t,=]+?)(?=\\|/|""|'|`|;|,|\r|\n|\t|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>글 여러 개에서 사용자 폴더 후보와 나온 횟수 (많은 순). 결과는 "C:\Users\이름" 형식</summary>
    public static List<(string Profile, int Count)> Detect(IEnumerable<string> texts)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in texts)
        {
            if (string.IsNullOrEmpty(t)) continue;
            foreach (Match m in ProfileRx.Matches(t))
            {
                var name = m.Groups["name"].Value.Trim();
                if (name.Length == 0 || NotUsers.Contains(name) || name.Contains('%') || name.Contains('$')) continue;
                var p = $"{char.ToUpperInvariant(m.Groups["drv"].Value[0])}:\\Users\\{name}";
                counts[p] = counts.GetValueOrDefault(p) + 1;
            }
        }
        return counts.OrderByDescending(kv => kv.Value).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>일반 백업 기록(backup_index.csv)의 원본 경로에서 옛 사용자 폴더 후보</summary>
    public static List<(string Profile, int Count)> DetectFromIndex(string backupRoot)
    {
        var idx = Path.Combine(backupRoot, BackupEngine.IndexFileName);
        if (!File.Exists(idx)) return [];
        try { return Detect(BackupIndex.Load(idx, _ => { }).Entries.Values.Select(e => e.SourcePath)); }
        catch { return []; }
    }

    /// <summary>개발자 환경 백업(설정 파일·환경변수 CSV)에서 옛 사용자 폴더 후보. 비밀 폴더는 읽지 않음</summary>
    public static List<(string Profile, int Count)> DetectFromDevBackup(string backupRoot)
    {
        var dev = Path.Combine(backupRoot, ExtraBackup.FolderName, DevEnvBackup.FolderName);
        if (!Directory.Exists(dev)) return [];
        var secret = Path.Combine(dev, DevEnvBackup.SecretFolder) + Path.DirectorySeparatorChar;
        IEnumerable<string> Texts()
        {
            foreach (var f in Directory.EnumerateFiles(dev, "*", SearchOption.AllDirectories))
            {
                if (f.StartsWith(secret, StringComparison.OrdinalIgnoreCase)) continue;
                var t = TryReadText(f, out _);
                if (t is not null) yield return t;
            }
        }
        return Detect(Texts());
    }

    /// <summary>
    /// (v1.9.0) 옛 사용자 폴더 후보: 백업의 pc_identity.json 이 있으면 그 사용자 폴더를 맨 앞에,
    /// 그다음 백업 기록(dev=false) 또는 개발환경 설정(dev=true)에서 찾은 것
    /// </summary>
    public static List<(string Profile, int Count)> DetectFor(string backupRoot, bool dev)
    {
        var list = dev ? DetectFromDevBackup(backupRoot) : DetectFromIndex(backupRoot);
        var id = PcIdentity.Load(backupRoot);
        if (id is { ProfilePath.Length: > 0 })
        {
            list.RemoveAll(x => Same(x.Profile, id.ProfilePath));
            list.Insert(0, (id.ProfilePath, int.MaxValue));
        }
        return list;
    }

    /// <summary>후보 중 현재 사용자 폴더와 다른 첫 번째 (없으면 null = 바꿀 필요 없음)</summary>
    public static string? PickOld(List<(string Profile, int Count)> found, string currentProfile)
        => found.Select(f => f.Profile).FirstOrDefault(p => !Same(p, currentProfile));

    public static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>경로 하나: 옛 사용자 폴더로 시작하면 새 사용자 폴더로 바꿈 (아니면 그대로)</summary>
    public static string MapPath(string path, PathMapping? m)
    {
        if (m is null || string.IsNullOrEmpty(path)) return path;
        var old = m.OldProfile.TrimEnd('\\', '/');
        if (path.Equals(old, StringComparison.OrdinalIgnoreCase)) return m.NewProfile.TrimEnd('\\', '/');
        if (path.Length > old.Length && path.StartsWith(old, StringComparison.OrdinalIgnoreCase) && path[old.Length] is '\\' or '/')
            return m.NewProfile.TrimEnd('\\', '/') + path[old.Length..];
        return path;
    }

    /// <summary>
    /// 글 안의 옛 사용자 경로를 모두 바꿈. 반환: (바뀐 글, 바꾼 곳 수).
    /// 표기를 유지: JSON 의 C:\\Users\\a → C:\\Users\\b, C:/Users/a → C:/Users/b
    /// </summary>
    public static (string Text, int Count) ReplaceInText(string text, PathMapping? m)
    {
        if (m is null || string.IsNullOrEmpty(text)) return (text, 0);
        int count = 0;
        var oldP = m.OldProfile.TrimEnd('\\', '/');
        var newP = m.NewProfile.TrimEnd('\\', '/');
        // (옛 표기, 새 표기) 세 가지. 같은 글자가 되는 표기는 한 번만
        var forms = new List<(string Old, string New)>
        {
            (oldP.Replace("\\", "\\\\"), newP.Replace("\\", "\\\\")),
            (oldP, newP),
            (oldP.Replace('\\', '/'), newP.Replace('\\', '/')),
        }.DistinctBy(f => f.Old).ToList();
        foreach (var (o, n) in forms)
        {
            // 앞뒤 경계: 앞은 글자·숫자가 아니어야, 뒤는 이름에 쓰는 글자가 아니어야 (kim ≠ kimchi)
            var rx = new Regex(@"(?<![\p{L}\p{N}])" + Regex.Escape(o) + @"(?![\p{L}\p{N}._\-])",
                               RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            text = rx.Replace(text, _ => { count++; return n; });
        }
        return (text, count);
    }

    /// <summary>바꾸지 않고 옛 경로가 몇 곳 있는지만 셈 (미리보기 안내용)</summary>
    public static int CountIn(string text, string oldProfile)
        => ReplaceInText(text, new PathMapping(oldProfile, "\u0001")).Count;

    /// <summary>
    /// 경로가 X:\Users\이름\… 이면 그 사용자 폴더(X:\Users\이름), 아니면 null.
    /// 일반 복원에서 '이 PC 에 없는 사용자 폴더'를 새로 만들지 않기 위해 씀
    /// </summary>
    public static string? ProfileOf(string path)
    {
        var m = Regex.Match(path ?? "", @"^(?<p>[A-Za-z]:\\Users\\[^\\]+)(\\|$)", RegexOptions.IgnoreCase);
        return m.Success && !NotUsers.Contains(m.Groups["p"].Value.Split('\\').Last()) ? m.Groups["p"].Value : null;
    }

    /// <summary>
    /// 텍스트 파일이면 내용과 인코딩을 돌려줌 (아니면 null).
    /// BOM(UTF-8/UTF-16) 은 그대로 유지, BOM 없으면 UTF-8 로 엄격하게 읽고 깨지면(ANSI 등) null → 치환 안 함.
    /// 5MB 넘는 파일·NUL 글자가 있는 파일(이진 파일)은 null.
    /// </summary>
    public static string? TryReadText(string path, out Encoding? enc)
    {
        enc = null;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > 5 * 1024 * 1024) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            { enc = new UTF8Encoding(true); return new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3); }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            { enc = new UnicodeEncoding(false, true); return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2); }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            { enc = new UnicodeEncoding(true, true); return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2); }
            if (Array.IndexOf(bytes, (byte)0) >= 0) return null; // 이진 파일
            var s = new UTF8Encoding(false, true).GetString(bytes); // 잘못된 UTF-8 이면 예외 → null
            enc = new UTF8Encoding(false);
            return s;
        }
        catch { enc = null; return null; }
    }
}
