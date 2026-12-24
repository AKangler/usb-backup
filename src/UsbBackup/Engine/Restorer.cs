using System.Text;

namespace UsbBackup.Engine;

/// <summary>복원 선택값</summary>
public sealed class RestoreOptions
{
    /// <summary>복원 원본: 1차 백업 폴더(F:\PC_Backup\PC) 또는 NAS 사원 폴더(Z:\…\이름\PC). backup_index.csv 가 있어야 함</summary>
    public required string BackupRoot { get; init; }

    /// <summary>복원 위치. null/빈 값이면 원래 위치(C:\Users\…)로, 지정하면 그 폴더 아래에 원래 경로 구조로 (C\Users\…)</summary>
    public string? TargetFolder { get; init; }

    /// <summary>복원할 분류 (비우면 전체). 예: excel, hangul</summary>
    public string[] Categories { get; init; } = [];

    /// <summary>원본 수정일 기준 기간 (포함). null 이면 제한 없음</summary>
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }

    /// <summary>기타설정(브라우저 즐겨찾기 등)도 복원할지. 지정 폴더 복원일 때만 (원래 위치에 덮어쓰면 실행 중 프로그램 설정이 깨질 수 있음)</summary>
    public bool IncludeExtras { get; init; }

    /// <summary>true 면 복사하지 않고 건수만 계산 (미리보기)</summary>
    public bool DryRun { get; init; }

    public int Retries { get; init; } = 2;

    /// <summary>
    /// (v1.8.0) 원래 위치 복원 때 옛 사용자 폴더 → 현재 사용자 폴더 (예: C:\Users\홍길동 → C:\Users\D).
    /// null 이면 경로 그대로. 지정 폴더 복원에는 쓰지 않음(원래 경로 구조 그대로 보존)
    /// </summary>
    public PathMapping? UserMap { get; init; }

    /// <summary>
    /// (v2.0.0) 설치 프로그램 폴더 파일은 복원하지 않음 (기본 켬). 예전 버전이 C:\Autodesk 같은 곳에서 백업한
    /// 프로그램 그림·설명서를 되살리지 않고, 복원 위치가 지금 설치된 프로그램 폴더(.dll 등이 있음)여도 건너뜀
    /// </summary>
    public bool SkipProgramFiles { get; init; } = true;

    /// <summary>(v2.0.0) 프로그램 폴더 이름 규칙 (null 이면 기본값). 설정 파일 값을 넘김</summary>
    public string[]? ProgramRootKeywords { get; init; }
    public string[]? ProgramDirNames { get; init; }

    /// <summary>(v2.1.0) 지능형 규칙(빈 파일·작은 그림·웹페이지 저장 폴더·캐시·임시 이름)에 걸리는 예전 백업은 복원하지 않음. null 이면 기본 규칙</summary>
    public string[]? SmartRules { get; init; }
    public bool SkipSmartJunk { get; init; } = true;
}

/// <summary>복원 결과</summary>
public sealed class RestoreResult
{
    public int Selected, Restored, SkippedExists, MissingBackup, Failed, Filtered;
    /// <summary>(v1.8.0) 사용자 경로를 바꿔 복원(예정)한 건수</summary>
    public int Remapped;
    /// <summary>(v2.0.0) 프로그램 폴더 파일이라 복원하지 않은 건수</summary>
    public int SkippedProgram;
    /// <summary>(v2.1.0) 불필요 파일 규칙에 걸려 복원하지 않은 건수</summary>
    public int SkippedJunk;
    public long Bytes;
    public string? ReportPath;
}

/// <summary>
/// 복원 (v1.5.0). backup_index.csv(원본경로 ↔ 백업경로)를 이용해 백업 파일을 원래 위치 또는 지정 폴더로 되돌립니다.
///   - 이미 같은 이름 파일이 있으면 절대 덮어쓰지 않고 '건너뜀'으로 기록
///   - 결과는 restore_날짜.csv 에 한 줄씩 기록 (결과, 백업 파일, 복원 위치, 크기, 사유)
///   - 백업 폴더는 읽기만 합니다 (보고서만 logs 폴더에 씀, 실패하면 복원 위치·문서 폴더에)
/// </summary>
public static class Restorer
{
    public static RestoreResult Run(RestoreOptions o, Action<string> log, CancellationToken ct,
                                    Action<int, int, string, RestoreResult>? progress = null)
    {
        var r = new RestoreResult();
        var indexPath = Path.Combine(o.BackupRoot, BackupEngine.IndexFileName);
        if (!File.Exists(indexPath))
            throw new FileNotFoundException($"복원할 백업 기록(backup_index.csv)이 없습니다: {o.BackupRoot}");

        bool toOriginal = string.IsNullOrWhiteSpace(o.TargetFolder);
        var index = BackupIndex.Load(indexPath, log);
        var cats = new HashSet<string>(o.Categories.Where(c => c.Length > 0), StringComparer.OrdinalIgnoreCase);

        // 선택 조건 적용
        var items = new List<IndexEntry>();
        foreach (var e in index.Entries.Values)
        {
            var cat = CategoryOf(e.BackupRelPath);
            var mtime = e.SourceMtimeUtc.ToLocalTime().Date;
            if ((cats.Count > 0 && !cats.Contains(cat)) ||
                (o.From is { } f && mtime < f.Date) || (o.To is { } t && mtime > t.Date))
            { r.Filtered++; continue; }
            items.Add(e);
        }
        r.Selected = items.Count;
        log($"복원 대상 {items.Count:N0}건 (조건 밖 {r.Filtered:N0}건) → {(toOriginal ? "원래 위치" : o.TargetFolder)}");
        var map = toOriginal ? o.UserMap : null;
        if (map is not null) log($"사용자 경로 바꾸기: {map}");
        else if (o.UserMap is not null) log("[안내] 지정 폴더 복원이라 사용자 경로 바꾸기는 쓰지 않습니다 (원래 경로 구조 그대로).");

        var rows = new List<string>();
        int done = 0;
        var defaults = new BackupConfig();
        var progRoots = o.ProgramRootKeywords ?? defaults.ProgramRootKeywords;
        var progNames = o.ProgramDirNames ?? defaults.ProgramDirNames;
        var progDirCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var smart = new SmartFilter(new BackupConfig { SmartRules = o.SmartRules ?? defaults.SmartRules, TinyImageBytes = defaults.TinyImageBytes });
        foreach (var e in items.OrderBy(e => e.SourcePath, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            done++;
            progress?.Invoke(done, items.Count, e.BackupRelPath, r);
            var src = Path.Combine(o.BackupRoot, e.BackupRelPath);
            var dest = toOriginal ? UserPathMap.MapPath(e.SourcePath, map) : Path.Combine(o.TargetFolder!, MapToFolder(e.SourcePath));
            bool remapped = toOriginal && !string.Equals(dest, e.SourcePath, StringComparison.Ordinal);
            var why = remapped ? $"사용자 경로 바꿈 (원래 {e.SourcePath})" : "";

            // (v2.0.0) 프로그램 폴더 파일은 되살리지 않음 (원래 경로 이름 또는 복원 위치가 설치 폴더)
            if (o.SkipProgramFiles)
            {
                var prog = ProgramFolders.ReasonFromPath(e.SourcePath, false, progRoots, progNames);
                if (prog is null && toOriginal)
                {
                    // 복원 위치의 폴더와 그 위 폴더들(드라이브 루트 제외) 중 지금 설치 폴더인 곳이 있으면 건너뜀
                    for (var dd = Path.GetDirectoryName(dest); !string.IsNullOrEmpty(dd) && Path.GetDirectoryName(dd) is not null; dd = Path.GetDirectoryName(dd))
                    {
                        if (!progDirCache.TryGetValue(dd, out var pw)) progDirCache[dd] = pw = ProgramFolders.ReasonFromDirectory(dd);
                        if (pw is not null) { prog = $"{pw}: {dd}"; break; }
                    }
                }
                if (prog is not null) { r.SkippedProgram++; rows.Add(Row("프로그램제외", e.BackupRelPath, dest, e.Size, prog)); continue; }
            }

            // (v2.1.0) 불필요 파일 (예전 버전이 백업한 빈 파일·작은 그림·캐시 등)
            if (o.SkipSmartJunk && smart.EntryReason(e.SourcePath, e.Size, _ => false) is { } junk)
            { r.SkippedJunk++; rows.Add(Row("불필요제외", e.BackupRelPath, dest, e.Size, junk)); continue; }

            if (!File.Exists(src)) { r.MissingBackup++; rows.Add(Row("백업파일없음", e.BackupRelPath, dest, 0, "백업 폴더에서 지워졌거나 아직 업로드 전")); continue; }
            if (File.Exists(dest)) { r.SkippedExists++; rows.Add(Row("건너뜀", e.BackupRelPath, dest, e.Size, "같은 이름 파일이 이미 있음(덮어쓰지 않음)")); continue; }
            if (toOriginal && !RootExists(dest)) { r.Failed++; rows.Add(Row("실패", e.BackupRelPath, dest, 0, "원래 드라이브가 이 PC 에 없음 → 지정 폴더로 복원하세요")); continue; }
            // (v1.8.0) 새 PC 에 없는 사용자 폴더(C:\Users\옛사용자)를 새로 만들지 않음 → 사용자 경로 바꾸기를 켜야 함
            if (toOriginal && UserPathMap.ProfileOf(dest) is { } prof && !ProfileExists(prof))
            {
                r.Failed++;
                rows.Add(Row("실패", e.BackupRelPath, dest, 0, $"사용자 폴더 {prof} 가 이 PC 에 없음 → '옛 사용자 → 현재 사용자 바꾸기'를 켜거나 지정 폴더로 복원하세요"));
                continue;
            }
            if (remapped) r.Remapped++;

            if (o.DryRun) { r.Restored++; r.Bytes += e.Size; rows.Add(Row("복원예정", e.BackupRelPath, dest, e.Size, why)); continue; }
            try
            {
                FileOps.SafeCopy(src, dest, overwriteDest: false, o.Retries, log, ct);
                r.Restored++;
                r.Bytes += new FileInfo(dest).Length;
                rows.Add(Row("복원", e.BackupRelPath, dest, e.Size, why));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 복사 도중 누군가 같은 이름 파일을 만든 경우도 여기서 실패 처리(덮어쓰지 않음)
                r.Failed++;
                rows.Add(Row("실패", e.BackupRelPath, dest, 0, ex.Message));
                log($"  [복원 실패] {e.BackupRelPath}: {ex.Message}");
            }
        }

        // 기타설정: 지정 폴더 복원일 때만 '기타설정' 폴더째 복사 (인증서 포함 여부는 원본 폴더에 있는 그대로)
        var extraRoot = Path.Combine(o.BackupRoot, ExtraBackup.FolderName);
        if (o.IncludeExtras && Directory.Exists(extraRoot))
        {
            if (toOriginal)
                log("[안내] 기타설정(즐겨찾기 등)은 원래 위치로 되돌리지 않습니다. 지정 폴더로 복원한 뒤 필요한 파일만 옮기세요.");
            else
            {
                foreach (var f in Directory.EnumerateFiles(extraRoot, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(o.BackupRoot, f);
                    var dest = Path.Combine(o.TargetFolder!, rel);
                    if (File.Exists(dest)) { r.SkippedExists++; rows.Add(Row("건너뜀", rel, dest, 0, "이미 있음")); continue; }
                    if (o.DryRun) { r.Restored++; rows.Add(Row("복원예정", rel, dest, new FileInfo(f).Length, "기타설정")); continue; }
                    try
                    {
                        FileOps.SafeCopy(f, dest, overwriteDest: false, o.Retries, log, ct);
                        r.Restored++; r.Bytes += new FileInfo(dest).Length;
                        rows.Add(Row("복원", rel, dest, new FileInfo(dest).Length, "기타설정"));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { r.Failed++; rows.Add(Row("실패", rel, dest, 0, ex.Message)); }
                }
            }
        }

        r.ReportPath = SaveReport(o, rows, r, log);
        return r;
    }

    /// <summary>백업 상대경로의 첫 폴더 = 분류 (excel\2026\12\a.xlsx → excel)</summary>
    public static string CategoryOf(string rel) => rel.Split('\\', '/')[0];

    /// <summary>
    /// 원본 절대경로 → 지정 폴더 안 상대경로. 드라이브 문자를 폴더로 바꿔 같은 이름 파일이 섞이지 않게 함.
    ///   C:\Users\홍길동\Desktop\a.xlsx → C\Users\홍길동\Desktop\a.xlsx
    ///   \\서버\공유\a.xlsx            → UNC\서버\공유\a.xlsx
    /// </summary>
    public static string MapToFolder(string sourcePath)
    {
        if (sourcePath.StartsWith(@"\\")) return Path.Combine("UNC", sourcePath.TrimStart('\\'));
        if (sourcePath.Length >= 2 && sourcePath[1] == ':')
            return Path.Combine(sourcePath[..1].ToUpperInvariant(), sourcePath[2..].TrimStart('\\', '/'));
        return sourcePath.TrimStart('/', '\\');
    }

    /// <summary>사용자 폴더 존재 확인 (테스트에서 바꿔 끼움)</summary>
    public static Func<string, bool> ProfileExists { get; set; } = Directory.Exists;

    private static bool RootExists(string path)
    {
        try { var root = Path.GetPathRoot(path); return !string.IsNullOrEmpty(root) && Directory.Exists(root); }
        catch { return false; }
    }

    private static string Row(string result, string rel, string dest, long size, string note) =>
        string.Join(',', BackupIndex.Csv(result), BackupIndex.Csv(rel), BackupIndex.Csv(dest), size, BackupIndex.Csv(note));

    private static string? SaveReport(RestoreOptions o, List<string> rows, RestoreResult r, Action<string> log)
    {
        var name = $"restore_{DateTime.Now:yyyyMMdd_HHmmss}{(o.DryRun ? "_preview" : "")}.csv";
        // 보고서 위치: 백업 폴더\logs → 복원 폴더 → 문서 폴더 순서로 쓸 수 있는 곳
        var candidates = new List<string> { Path.Combine(o.BackupRoot, "logs") };
        if (!string.IsNullOrWhiteSpace(o.TargetFolder)) candidates.Add(o.TargetFolder!);
        candidates.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        foreach (var dir in candidates.Where(d => d.Length > 0))
        {
            try
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, name);
                using var w = new StreamWriter(path, false, new UTF8Encoding(true));
                w.WriteLine("결과,백업파일,복원위치,크기,사유");
                foreach (var line in rows) w.WriteLine(line);
                w.WriteLine(string.Join(',', "요약", "", "", r.Bytes,
                    BackupIndex.Csv($"선택 {r.Selected} / 복원 {r.Restored} (사용자 경로 바꿈 {r.Remapped}) / 이미있음 {r.SkippedExists} / 프로그램제외 {r.SkippedProgram} / 불필요제외 {r.SkippedJunk} / 백업없음 {r.MissingBackup} / 실패 {r.Failed}")));
                return path;
            }
            catch { /* 다음 후보 */ }
        }
        log("[주의] 복원 결과 보고서를 저장할 곳이 없습니다.");
        return null;
    }
}
