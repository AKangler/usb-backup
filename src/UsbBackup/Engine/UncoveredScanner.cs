using System.Text;

namespace UsbBackup.Engine;

/// <summary>확장자별 집계 (분류에 없는 파일)</summary>
public sealed class ExtStat
{
    public required string Ext { get; init; }          // ".dwg" (확장자 없으면 "(없음)")
    public int Count { get; set; }
    public long Bytes { get; set; }
    public bool Blocked { get; init; }                 // 설치 파일 등 분류에 추가할 수 없는 확장자
    public string SampleFolder { get; set; } = "";     // 가장 큰 파일이 있는 폴더 (어디서 나오는지 확인용)
    public long SampleSize { get; set; }
}

/// <summary>폴더별 집계 (분류에 없는 파일이 많은 폴더)</summary>
public sealed class DirStat
{
    public required string Folder { get; init; }
    public int Count { get; set; }
    public long Bytes { get; set; }
    public Dictionary<string, long> ExtBytes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string TopExts => string.Join(" ", ExtBytes.OrderByDescending(kv => kv.Value).Take(3).Select(kv => kv.Key));
}

/// <summary>점검 결과</summary>
public sealed class UncoveredReport
{
    public List<ExtStat> Extensions { get; } = new();   // 용량 큰 순
    public List<DirStat> Folders { get; } = new();      // 용량 큰 순 (상위 50)
    public int TotalFiles, BlockedFiles, CoveredFiles;
    /// <summary>(v2.0.0) 설치 프로그램 폴더라 점검에서 뺀 폴더 수</summary>
    public int ProgramDirs;
    public long TotalBytes, BlockedBytes;
}

/// <summary>
/// 백업 제외 파일 점검 (v1.5.0, 읽기 전용).
/// 백업과 같은 폴더 제외 규칙으로 드라이브를 훑어, '확장자 분류에 없어 백업되지 않는 파일'을 확장자·폴더별 용량 순위로 보여 줍니다.
/// 사용자는 이 목록을 보고 필요한 확장자를 분류에 추가합니다(AddExtension). 설치 파일 등은 추가할 수 없습니다.
/// </summary>
public static class UncoveredScanner
{
    /// <summary>
    /// 백업 대상으로 추가할 수 없는 확장자. 프로그램 설치 파일·디스크 이미지·시스템 파일은
    /// 용량만 크고 다시 받을 수 있으며 악성 코드 확산 위험이 있어 항상 제외합니다. (Downloads 의 .exe .msi .iso 포함)
    /// </summary>
    public static readonly HashSet<string> NeverBackup = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".msix", ".appx", ".iso", ".img", ".vhd", ".vhdx", ".dll", ".sys", ".cab",
        ".bat", ".cmd", ".ps1", ".vbs", ".js", ".scr", ".com", ".lnk", ".url", ".ini", ".tmp", ".log",
        ".partial", ".tmpcopy", ".crdownload", ".part",
    };

    public static UncoveredReport Scan(BackupConfig cfg, IEnumerable<string> roots, IEnumerable<string> excludedRoots,
                                       CancellationToken ct, Action<string>? progress = null)
    {
        // 분류(꺼진 분류 포함)에 들어 있는 확장자 = 백업 대상. 그 밖의 파일만 집계
        var covered = new HashSet<string>(cfg.Categories.Values.SelectMany(v => v).Select(e => e.StartsWith('.') ? e : "." + e),
                                          StringComparer.OrdinalIgnoreCase);
        // 폴더 제외 규칙은 백업과 동일 (Windows, AppData, 숨김 폴더 등)
        var filterCfg = new BackupConfig
        {
            ExcludedDirNames = cfg.ExcludedDirNames, ExcludedFilePrefixes = cfg.ExcludedFilePrefixes,
            // (v2.0.0) 설치 프로그램 폴더도 백업과 똑같이 건너뜀 (점검 결과에 프로그램 파일이 섞이지 않게)
            SkipProgramFolders = cfg.SkipProgramFolders, ProgramRootKeywords = cfg.ProgramRootKeywords, ProgramDirNames = cfg.ProgramDirNames,
        };
        var filter = new PathFilter(filterCfg);
        foreach (var x in excludedRoots) filter.AddExcludedRoot(x);

        var exts = new Dictionary<string, ExtStat>(StringComparer.OrdinalIgnoreCase);
        var dirs = new Dictionary<string, DirStat>(StringComparer.OrdinalIgnoreCase);
        var rep = new UncoveredReport();
        var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0 };

        foreach (var root in roots)
        {
            progress?.Invoke($"점검 중: {root}");
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                List<FileSystemInfo> entries;
                try { entries = dir.EnumerateFileSystemInfos("*", opts).ToList(); } catch { continue; }
                if (!string.Equals(dir.FullName.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                    && filter.ProgramContentReason(dir, entries) is not null) { rep.ProgramDirs++; continue; }
                foreach (var e in entries)
                {
                    if (e is DirectoryInfo sub)
                    {
                        bool excluded;
                        try { excluded = filter.IsExcludedDirectory(sub); } catch { excluded = true; }
                        if (!excluded) stack.Push(sub);
                        continue;
                    }
                    if (e is not FileInfo f) continue;
                    long len;
                    FileAttributes attr;
                    try { len = f.Length; attr = f.Attributes; } catch { continue; }
                    if (attr.HasFlag(FileAttributes.Hidden) || attr.HasFlag(FileAttributes.System)) continue;
                    if (cfg.ExcludedFilePrefixes.Any(p => f.Name.StartsWith(p, StringComparison.Ordinal))) continue;
                    if (covered.Contains(f.Extension)) { rep.CoveredFiles++; continue; }

                    var ext = string.IsNullOrEmpty(f.Extension) ? "(없음)" : f.Extension.ToLowerInvariant();
                    bool blocked = NeverBackup.Contains(ext);
                    rep.TotalFiles++; rep.TotalBytes += len;
                    if (blocked) { rep.BlockedFiles++; rep.BlockedBytes += len; }

                    if (!exts.TryGetValue(ext, out var es)) exts[ext] = es = new ExtStat { Ext = ext, Blocked = blocked };
                    es.Count++; es.Bytes += len;
                    if (len > es.SampleSize) { es.SampleSize = len; es.SampleFolder = f.DirectoryName ?? ""; }

                    var dn = f.DirectoryName ?? "";
                    if (!dirs.TryGetValue(dn, out var ds)) dirs[dn] = ds = new DirStat { Folder = dn };
                    ds.Count++; ds.Bytes += len;
                    ds.ExtBytes[ext] = ds.ExtBytes.GetValueOrDefault(ext) + len;
                }
            }
        }
        rep.Extensions.AddRange(exts.Values.OrderByDescending(x => x.Bytes));
        rep.Folders.AddRange(dirs.Values.OrderByDescending(x => x.Bytes).Take(50));
        return rep;
    }

    /// <summary>점검 결과 CSV 저장 (확장자 순위 + 폴더 순위). 반환: 파일 경로</summary>
    public static string SaveCsv(UncoveredReport rep, string dir)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"uncovered_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        using var w = new StreamWriter(path, false, new UTF8Encoding(true));
        w.WriteLine("구분,순위,확장자/폴더,파일수,용량(바이트),용량,비고");
        int i = 0;
        foreach (var e in rep.Extensions)
            w.WriteLine(string.Join(',', "확장자", ++i, BackupIndex.Csv(e.Ext), e.Count, e.Bytes, BackupIndex.Csv(Human(e.Bytes)),
                BackupIndex.Csv(e.Blocked ? "설치·시스템 파일(항상 제외)" : "가장 큰 파일 위치: " + e.SampleFolder)));
        i = 0;
        foreach (var d in rep.Folders)
            w.WriteLine(string.Join(',', "폴더", ++i, BackupIndex.Csv(d.Folder), d.Count, d.Bytes, BackupIndex.Csv(Human(d.Bytes)),
                BackupIndex.Csv("주요 확장자: " + d.TopExts)));
        w.WriteLine(string.Join(',', "요약", "", "분류 밖 전체", rep.TotalFiles, rep.TotalBytes, BackupIndex.Csv(Human(rep.TotalBytes)),
            BackupIndex.Csv($"그중 설치·시스템 파일 {rep.BlockedFiles}개 {Human(rep.BlockedBytes)} / 백업 대상 파일 {rep.CoveredFiles}개")));
        return path;
    }

    /// <summary>
    /// 확장자를 분류에 추가 (설정만 바꿈, 저장은 호출부). 정상이면 null, 아니면 이유.
    /// 이미 다른 분류에 있으면 거부(한 확장자는 한 분류에만).
    /// </summary>
    public static string? AddExtension(BackupConfig cfg, string ext, string category)
    {
        ext = ext.Trim().ToLowerInvariant();
        if (ext.Length < 2 || ext == "(없음)") return "확장자가 없는 파일은 분류에 추가할 수 없습니다.";
        if (!ext.StartsWith('.')) ext = "." + ext;
        if (NeverBackup.Contains(ext)) return $"{ext} 는 설치·시스템 파일이라 백업 대상에 추가할 수 없습니다.";
        var owner = cfg.Categories.FirstOrDefault(kv => kv.Value.Contains(ext, StringComparer.OrdinalIgnoreCase)).Key;
        if (owner is not null) return $"{ext} 는 이미 '{owner}' 분류에 있습니다.";
        category = category.Trim();
        if (category.Length == 0 || category.Contains('\\') || category.Contains('/'))
            return "분류 이름을 확인하세요 (빈 칸, \\, / 는 쓸 수 없습니다).";
        if (category.Equals(ExtraBackup.FolderName, StringComparison.OrdinalIgnoreCase) || category.Equals("logs", StringComparison.OrdinalIgnoreCase) ||
            category.Equals(BackupEngine.QuarantineFolder, StringComparison.OrdinalIgnoreCase) || category.Equals("인수인계", StringComparison.OrdinalIgnoreCase))
            return $"'{category}' 는 프로그램이 쓰는 폴더 이름이라 분류 이름으로 쓸 수 없습니다.";
        var err = BackupConfig.ValidateFolderName(category, "분류 이름") ?? BackupConfig.ValidateEmployeeName(category);
        if (err is not null) return err;
        cfg.Categories[category] = cfg.Categories.TryGetValue(category, out var list) ? [.. list, ext] : [ext];
        // 분류를 일부만 켜 둔 상태면 새 분류도 켜 줌
        if (cfg.EnabledCategories.Length > 0 && !cfg.EnabledCategories.Contains(category, StringComparer.OrdinalIgnoreCase))
            cfg.EnabledCategories = [.. cfg.EnabledCategories, category];
        return null;
    }

    private static string Human(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.00} GB"
        : b >= 1L << 20 ? $"{b / (double)(1L << 20):0.0} MB" : $"{b / 1024.0:0} KB";
}
