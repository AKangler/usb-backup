namespace UsbBackup.Engine;

/// <summary>
/// 폴더/파일 제외 규칙(Blacklist)과 확장자 분류(Whitelist)를 한곳에서 판단합니다.
/// 스캐너는 이 클래스에 "들어가도 되나?", "백업 대상인가?"만 묻습니다.
/// </summary>
public sealed class PathFilter
{
    // 확장자(소문자) → 분류 폴더명
    private readonly Dictionary<string, string> _extToCategory = new(StringComparer.OrdinalIgnoreCase);

    // 제외 폴더 이름 집합 (대소문자 무시)
    private readonly HashSet<string> _excludedDirNames;

    // 통째로 제외할 절대 경로들 (백업 폴더, 실행 파일 폴더 등). 끝에 '\' 를 붙여 접두어 비교
    private readonly List<string> _excludedRoots = new();

    private readonly string[] _excludedPrefixes;

    // (v2.0.0) 설치 프로그램 폴더 건너뛰기 설정
    private readonly bool _skipPrograms;
    private readonly string[] _programRootKeywords;
    private readonly string[] _programDirNames;

    // Windows 파일 특성 값: OneDrive 등 "클라우드 전용(온라인 전용)" 파일.
    // 이 파일을 읽으면 인터넷에서 강제로 다운로드가 시작되므로 건너뜁니다.
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;

    public PathFilter(BackupConfig cfg)
    {
        // EnabledCategories 가 지정되면 그 분류만 백업 (GUI 분류 체크박스)
        var enabled = cfg.EnabledCategories.Length == 0
            ? null
            : new HashSet<string>(cfg.EnabledCategories, StringComparer.OrdinalIgnoreCase);

        foreach (var (category, exts) in cfg.Categories)
        {
            if (enabled is not null && !enabled.Contains(category)) continue;
            foreach (var ext in exts)
                _extToCategory[ext.StartsWith('.') ? ext : "." + ext] = category;
        }

        _excludedDirNames = new HashSet<string>(cfg.ExcludedDirNames, StringComparer.OrdinalIgnoreCase);
        _excludedPrefixes = cfg.ExcludedFilePrefixes;
        _skipPrograms = cfg.SkipProgramFolders;
        _programRootKeywords = cfg.ProgramRootKeywords ?? [];
        _programDirNames = cfg.ProgramDirNames ?? [];
        // (v2.1.0) 사원 정리 학습으로 고른 제외 폴더
        foreach (var f in cfg.ExcludedFolders ?? [])
            if (!string.IsNullOrWhiteSpace(f)) { try { AddExcludedRoot(f.Trim()); } catch { } }
    }

    /// <summary>(v2.0.0) 프로그램 폴더 건너뛰기가 켜져 있는지</summary>
    public bool SkipProgramFolders => _skipPrograms;

    /// <summary>
    /// (v2.0.0) 경로 이름만 보고 상용 프로그램 폴더 안인지 (C:\Autodesk\…, D:\SketchUp 2023\…, …\steamapps\…).
    /// 꺼져 있으면 항상 null. 기존 백업 정리·복원에서도 씀 (폴더가 지금 없어도 판단 가능)
    /// </summary>
    public string? ProgramPathReason(string fullPath, bool isDirectory) =>
        _skipPrograms ? ProgramFolders.ReasonFromPath(fullPath, isDirectory, _programRootKeywords, _programDirNames) : null;

    /// <summary>
    /// (v2.0.0) 폴더 안 파일 구성(.dll·제거 프로그램 등)으로 설치 폴더인지. 꺼져 있으면 null.
    /// 스캐너가 폴더 내용을 읽은 직후 호출 → 맞으면 그 폴더의 파일과 하위 폴더를 모두 건너뜀
    /// </summary>
    public string? ProgramContentReason(DirectoryInfo dir, IEnumerable<FileSystemInfo> entries) =>
        _skipPrograms && !ProgramFolders.IsProtectedUserFolder(dir.FullName)
            ? ProgramFolders.ReasonFromFiles(entries.OfType<FileInfo>().Select(f => f.Name)) : null;

    /// <summary>특정 절대 경로(및 그 하위)를 스캔에서 제외합니다.</summary>
    public void AddExcludedRoot(string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.EndsWith(Path.DirectorySeparatorChar)) full += Path.DirectorySeparatorChar;
        _excludedRoots.Add(full);
    }

    /// <summary>해당 폴더 안으로 들어가지 말아야 하면 true.</summary>
    public bool IsExcludedDirectory(DirectoryInfo dir)
    {
        // 1) 이름 기반 제외 (Windows, AppData, Program Files ...)
        if (_excludedDirNames.Contains(dir.Name)) return true;

        // 1-1) (v2.0.0) 이름으로 아는 상용 프로그램·게임 폴더 (C:\Autodesk, D:\SketchUp 2023, steamapps)
        if (ProgramPathReason(dir.FullName, isDirectory: true) is not null) return true;

        var attr = dir.Attributes;

        // 2) 정션/심볼릭 링크: "내 문서 → Documents" 같은 링크를 따라가면 무한 루프·중복이 생김
        if (attr.HasFlag(FileAttributes.ReparsePoint)) return true;

        // 3) 숨김 + 시스템 폴더는 사용자 데이터가 아님
        if (attr.HasFlag(FileAttributes.Hidden) && attr.HasFlag(FileAttributes.System)) return true;

        // 4) 숨김 폴더(.cache, .vscode 등 이름이 '.' 으로 시작하는 폴더 포함)
        if (attr.HasFlag(FileAttributes.Hidden) || dir.Name.StartsWith('.')) return true;

        // 5) 백업 폴더 자신 등 명시적으로 제외한 경로
        return IsUnderExcludedRoot(dir.FullName + Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// 백업 대상 파일이면 true 와 함께 분류 폴더명을 돌려줍니다.
    /// </summary>
    public bool TryGetCategory(FileInfo file, out string category)
    {
        category = string.Empty;

        // 확장자 화이트리스트에 없으면 대상 아님
        if (!_extToCategory.TryGetValue(file.Extension, out var cat)) return false;

        // 오피스/한글 임시파일 (~$견적서.xlsx, ~견적서.hwp)
        foreach (var p in _excludedPrefixes)
            if (file.Name.StartsWith(p, StringComparison.Ordinal)) return false;

        var attr = file.Attributes;
        // 숨김/시스템/임시 파일, 클라우드 전용(미다운로드) 파일 제외
        if (attr.HasFlag(FileAttributes.Hidden) || attr.HasFlag(FileAttributes.System) ||
            attr.HasFlag(FileAttributes.Temporary) || attr.HasFlag(FileAttributes.Offline) ||
            (attr & (RecallOnDataAccess | RecallOnOpen)) != 0)
            return false;

        if (IsUnderExcludedRoot(file.FullName)) return false;

        category = cat;
        return true;
    }

    private bool IsUnderExcludedRoot(string fullPath)
    {
        foreach (var root in _excludedRoots)
            if (fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
