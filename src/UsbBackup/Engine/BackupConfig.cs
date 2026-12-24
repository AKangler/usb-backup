using System.Text.Encodings.Web;
using System.Text.Json;

namespace UsbBackup.Engine;

/// <summary>
/// 백업 설정 모델.
/// - 코드 기본값만으로 바로 동작하며, 실행 파일 옆에 backup.config.json 이 있으면 덮어씁니다.
/// - UI(콘솔/WinForms/트레이)와 분리된 순수 데이터 객체라서, 나중에 중앙 대시보드에서
///   JSON 으로 내려받아 그대로 적용하는 구조로 확장할 수 있습니다.
/// </summary>
public sealed class BackupConfig
{
    /// <summary>백업 드라이브 자동 인식용 볼륨 라벨 (예: COMPANY_BACKUP)</summary>
    public string TargetVolumeLabel { get; set; } = "COMPANY_BACKUP";

    /// <summary>백업 드라이브 루트에 숨겨 두는 고유 식별 파일 이름</summary>
    public string TargetIdFileName { get; set; } = ".backup_target_id";

    /// <summary>
    /// 백업 드라이브 루트 기준 저장 폴더 (하위 폴더 포함 가능, 예: "PC_Backup", "백업\영업팀").
    /// 빈 문자열이면 드라이브 루트 바로 아래에 저장합니다.
    /// </summary>
    public string BackupFolderName { get; set; } = "PC_Backup";

    /// <summary>
    /// 저장 폴더 아래에 만들 하위 폴더명. 토큰 사용 가능:
    ///   {PC} = 컴퓨터 이름, {USER} = Windows 사용자 이름, {NAME} = 사원 이름(v1.4)
    /// 기본값 "{PC}" → 기존과 동일하게 PC_Backup\DESKTOP-1234\ 구조.
    /// 빈 문자열이면 하위 폴더 없이 저장 폴더에 바로 저장(PC 한 대 전용일 때).
    /// </summary>
    public string BackupSubFolder { get; set; } = "{PC}";

    // ───────── v1.4: 사원 / NAS / 일정 ─────────

    /// <summary>사원 이름. 처음 실행 때 GUI 가 물어보고 저장, 폴더명 토큰 {NAME} 으로 사용</summary>
    public string EmployeeName { get; set; } = "";

    /// <summary>
    /// (v1.9.0) 사원 이름을 입력·확인한 PC 이름. USB 를 다른 자리 PC 에 꽂으면 이 값과 달라지므로
    /// 화면이 사원 이름을 다시 확인합니다 (앞 자리 사원 이름으로 잘못 백업되는 것 방지)
    /// </summary>
    public string EmployeeNamePc { get; set; } = "";

    /// <summary>
    /// 백업 방식
    ///  - "Staging" : USB/외장(E: 등)에 1차 백업 → 사원이 정리 → [NAS 업로드] (기본, 기존 동작)
    ///  - "Nas"     : NAS 폴더로 바로 증분 백업 (삭제보관함 없음)
    /// </summary>
    public string BackupMode { get; set; } = "Staging";

    /// <summary>
    /// NAS 경로: 드라이브 문자(Z:\회사백업) 또는 UNC(\NAS\공유).
    /// 프로그램은 아이디·비밀번호를 저장하지 않습니다. Windows 에 이미 연결된 경로만 사용하므로
    /// ipTIME·QNAP·Synology(SMB 공유) 모두 같은 방식으로 동작합니다.
    /// </summary>
    public string NasPath { get; set; } = "";

    /// <summary>
    /// NAS 안의 사원 폴더명. 기본 "{NAME}\{PC}" = 사원이름\PC이름 (v1.4.1).
    /// 한 사원이 PC 두 대(노트북·사무실)를 쓰면 같은 폴더에 섞여 서로 덮어쓰거나 지우는 문제를 막기 위해
    /// PC 이름까지 나눕니다. 한 대만 쓰면 "{NAME}" 으로 바꿔도 됩니다(다른 PC 기록이 있으면 실행 거부).
    /// </summary>
    public string NasSubFolder { get; set; } = "{NAME}\\{PC}";

    /// <summary>
    /// Staging 모드에서 백업이 끝나면 자동으로 NAS 업로드까지 할지 (예약 실행 포함).
    /// v1.6.0 부터는 실행 단계(RunSteps)의 "Upload" 체크와 같은 값으로 저장됩니다(이전 버전 호환용).
    /// </summary>
    public bool AutoUploadAfterBackup { get; set; } = false;

    /// <summary>
    /// 실행 단계 (v1.6.0): [백업 시작]·예약 실행 때 체크된 단계만 순서대로 실행하고 나머지는 건너뜁니다.
    /// Backup=로컬(1차) 분류 백업, Extras=기타 항목, DevEnv=개발자 환경, Scan=제외 파일 점검,
    /// Upload=NAS 업로드, Verify=검증.
    /// null(이전 버전 설정 파일)이면 Backup·Extras + (AutoUploadAfterBackup 이면 Upload) 로 간주합니다.
    /// </summary>
    public string[]? RunSteps { get; set; }

    /// <summary>검증 단계에서 SHA-256 해시까지 비교할지 (false = 빠른 검증: 존재·크기만)</summary>
    public bool VerifyStepHash { get; set; } = false;

    /// <summary>
    /// 개발자 환경 항목 (v1.6.0). 저장 위치: 기타설정\개발환경
    /// Winget, VSCode, Git, PowerShell, Terminal, ToolLists(SDK·npm·pip 목록), EnvVars(환경변수, 비밀값은 가림),
    /// Ssh(.ssh 폴더)·DotEnv(.env 파일)는 비밀 항목이라 기본 꺼짐 + USB 전용(NAS 업로드·인수인계에서 항상 제외)
    /// </summary>
    public string[] DevItems { get; set; } = ["Winget", "VSCode", "Git", "PowerShell", "Terminal", "ToolLists", "EnvVars"];

    /// <summary>.env 파일을 찾을 개발 폴더 (DotEnv 항목을 켰을 때만 사용). {USERPROFILE} 토큰 사용 가능</summary>
    public string[] DevProjectRoots { get; set; } =
        ["C:\\dev", "{USERPROFILE}\\source\\repos", "{USERPROFILE}\\Projects", "{USERPROFILE}\\Documents\\GitHub", "D:\\dev"];

    /// <summary>실제로 실행할 단계 집합 (RunSteps 가 없으면 이전 버전 동작으로 계산)</summary>
    public HashSet<string> EffectiveSteps()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (RunSteps is null)
        {
            set.Add(StepKeys.Backup); set.Add(StepKeys.Extras);
            if (AutoUploadAfterBackup) set.Add(StepKeys.Upload);
        }
        else foreach (var k in RunSteps) if (StepKeys.IsValid(k)) set.Add(k);
        return set;
    }

    /// <summary>NAS 업로드 후 NAS 파일을 다시 읽어 해시 비교(복사 후 자동 검증)</summary>
    public bool VerifyAfterUpload { get; set; } = true;

    /// <summary>스테이징에서 사라진(정리·원본삭제) 파일을 NAS 에서도 지울지. 프로그램이 올린 파일만 지움</summary>
    public bool NasMirrorDeletes { get; set; } = true;

    /// <summary>백업 폴더에서 사원이 직접 지운 파일을 기억해 다시 백업하지 않을지 (사용자 제외 목록)</summary>
    public bool RememberUserDeletes { get; set; } = true;

    /// <summary>복사 실패(네트워크 끊김 등) 재시도 횟수. 잠긴 파일은 재시도 없이 건너뜀</summary>
    public int CopyRetries { get; set; } = 3;

    /// <summary>
    /// 예약 주기: "Weekdays"(평일, 기본) / "Daily"(매일) / "Weekly"(매주) / "Monthly"(매월)
    /// </summary>
    public string ScheduleFrequency { get; set; } = "Weekdays";

    /// <summary>매주 예약 요일 (MON, TUE, WED, THU, FRI, SAT, SUN)</summary>
    public string ScheduleWeekDay { get; set; } = "FRI";

    /// <summary>매월 예약 날짜 (1~28)</summary>
    public int ScheduleMonthDay { get; set; } = 1;

    /// <summary>
    /// 실행 중에만 쓰는 값(설정 파일에 저장 안 함): 변경 전 버전·원본 삭제 파일을 삭제보관함으로 옮길지.
    /// NAS 직접 모드에서는 false (영구 보관 불필요 → 바로 삭제)
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool QuarantineEnabled { get; set; } = true;

    /// <summary>폴더명 토큰({PC}, {USER}, {NAME})을 실제 값으로 치환</summary>
    public string Expand(string s) => ExpandTokens(s)
        .Replace("{NAME}", EmployeeName.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>{PC}, {USER} 만 치환 (사원 이름 없이)</summary>
    public static string ExpandTokens(string s) => s
        .Replace("{PC}", Environment.MachineName, StringComparison.OrdinalIgnoreCase)
        .Replace("{USER}", Environment.UserName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// NAS 경로 정리: "Z:" → "Z:\" (드라이브 문자만 쓰면 '현재 폴더' 기준 상대경로가 되는 Windows 특성 방지),
    /// 끝의 \ 정리, 앞뒤 공백·따옴표 제거
    /// </summary>
    public static string NormalizeNasPath(string p)
    {
        p = (p ?? "").Trim().Trim('"');
        if (p.Length == 2 && p[1] == ':') return p + "\\";
        if (p.Length > 3 && (p.EndsWith('\\') || p.EndsWith('/'))) p = p.TrimEnd('\\', '/');
        return p;
    }

    /// <summary>
    /// NAS 사원 폴더 최종 경로 (예: Z:\회사백업\홍길동\DESKTOP-1234).
    /// 드라이브만 지정해도(Z:) 사원 폴더를 자동으로 만들어 사용합니다.
    /// </summary>
    public string ResolveNasRoot()
    {
        var basePath = NormalizeNasPath(NasPath);
        var sub = Expand((NasSubFolder ?? "").Trim().Trim('\\', '/'));
        return sub.Length == 0 ? basePath : Path.Combine(basePath, sub);
    }

    /// <summary>NAS 설정 검사. 정상이면 null</summary>
    public string? ValidateNas()
    {
        if (string.IsNullOrWhiteSpace(NasPath)) return "NAS 경로가 비어 있습니다. 예: Z:\\회사백업 또는 \\\\NAS\\공유";
        var np = NormalizeNasPath(NasPath);
        bool unc = np.StartsWith(@"\\");
        if (unc && np.TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).Length < 2)
            return "UNC 경로는 \\\\서버\\공유폴더 까지 입력해야 합니다. (예: \\\\192.168.0.10\\backup)";
        bool rooted = unc || (np.Length >= 3 && np[1] == ':' && np[2] == '\\');
        if (!rooted) return "NAS 경로는 Z:\\폴더 또는 \\\\서버\\공유 형식이어야 합니다.";
        if (NasSubFolder.Contains("{NAME}", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(EmployeeName))
            return "사원 이름이 비어 있습니다. 사원 이름을 먼저 입력하세요.";
        return ValidateFolderName(NasSubFolder, "NAS 폴더명") ?? ValidateEmployeeName(EmployeeName);
    }

    /// <summary>
    /// (v2.0.0) 백업 이름 입력 칸에 미리 채울 값: 이 PC 의 지난 백업에 저장된 이름이 있으면 그것, 없으면 컴퓨터 이름.
    /// (사용자 요청: 이름을 물을 때 자동으로 백업하는 PC 의 컴퓨터 이름을 쓰고 계정은 자동으로 가져옴)
    /// </summary>
    public static string SuggestEmployeeName(string? savedName, string machineName) =>
        !string.IsNullOrWhiteSpace(savedName) ? savedName.Trim() : machineName;

    /// <summary>사원 이름 검사: 폴더명으로 쓸 수 없는 문자 금지. 정상이면 null</summary>
    public static string? ValidateEmployeeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Trim() is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') ||
            name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            return "사원 이름에 쓸 수 없는 문자가 있습니다: \\ / : * ? \" < > |";
        return CheckWindowsName(name.Trim(), "사원 이름");
    }

    // Windows 에서 폴더 이름으로 쓸 수 없는 예약어
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Windows 폴더명 규칙 검사: 끝이 마침표·공백이면 Windows 가 조용히 잘라 버려 경로가 어긋나고,
    /// CON/NUL 등 예약어는 폴더를 만들 수 없음
    /// </summary>
    private static string? CheckWindowsName(string part, string label)
    {
        if (part.EndsWith('.') || part.EndsWith(' '))
            return $"{label}의 끝에 마침표(.)나 공백을 둘 수 없습니다: '{part}'";
        if (Reserved.Contains(part) || Reserved.Contains(Path.GetFileNameWithoutExtension(part)))
            return $"{label}에 Windows 예약어({part})는 쓸 수 없습니다.";
        return null;
    }

    /// <summary>
    /// 폴더명 검사: 절대경로·상위폴더(..)·금지 문자( : * ? " &lt; &gt; | )가 있으면 오류 메시지를 돌려줍니다.
    /// 정상이면 null.
    /// </summary>
    public static string? ValidateFolderName(string name, string label)
    {
        if (string.IsNullOrWhiteSpace(name)) return null; // 비우는 것은 허용
        if (Path.IsPathRooted(name) || name.Contains(':'))
            return $"{label}에는 드라이브 문자 없이 폴더 이름만 입력하세요. (예: PC_Backup\\영업팀)";
        var parts = name.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.Trim() is "." or ".."))
            return $"{label}에 '.' 또는 '..' 은 쓸 수 없습니다.";
        // Windows 기준 금지 문자 (리눅스 테스트 환경에서도 같은 결과가 나오도록 직접 지정)
        char[] bad = [.. Path.GetInvalidFileNameChars(), ':', '*', '?', '"', '<', '>', '|'];
        if (parts.Any(p => p.IndexOfAny(bad) >= 0))
            return $"{label}에 쓸 수 없는 문자가 있습니다: \\ / : * ? \" < > |";
        foreach (var p in parts)
        {
            // 토큰({PC} 등)은 실제 값으로 바뀌므로 검사 대상에서 제외
            if (p.Contains('{')) continue;
            if (CheckWindowsName(p, label) is { } e) return e;
        }
        return null;
    }

    /// <summary>
    /// 최종 경로 계산 (CLI·GUI·예약 실행이 모두 이 메서드만 사용).
    ///   baseDir    = 드라이브루트\BackupFolderName         → 스캔 제외 대상
    ///   backupRoot = baseDir\BackupSubFolder(토큰 치환)   → 실제 분류 폴더·인덱스 위치
    /// </summary>
    public (string BaseDir, string BackupRoot) ResolvePaths(string driveRoot)
    {
        var baseDir = Path.Combine(driveRoot, (BackupFolderName ?? "").Trim().Trim('\\', '/'));
        var sub = Expand((BackupSubFolder ?? "").Trim().Trim('\\', '/'));
        var backupRoot = sub.Length == 0 ? baseDir : Path.Combine(baseDir, sub);
        return (Path.GetFullPath(baseDir), Path.GetFullPath(backupRoot));
    }

    /// <summary>삭제보관함 보관 일수 (지나면 영구 삭제)</summary>
    public int QuarantineDays { get; set; } = 30;

    /// <summary>
    /// 크기는 같은데 수정시간만 다른 경우 SHA-256 해시로 실제 내용 변경 여부를 확인할지 여부.
    /// 켜면 정확하지만 대용량 파일이 많을 때 느려집니다.
    /// </summary>
    public bool UseHashOnMismatch { get; set; } = false;

    /// <summary>이동식(USB) 드라이브도 스캔 대상에 포함할지 여부 (기본: 고정 디스크만)</summary>
    public bool IncludeRemovableDrives { get; set; } = false;

    /// <summary>실행 중에만 Windows Defender 예외 경로를 임시 등록할지 여부</summary>
    public bool AddDefenderExclusion { get; set; } = true;

    /// <summary>작업 스케줄러 예약 시각 (평일, HH:mm). GUI "예약 등록" 버튼이 사용</summary>
    public string[] ScheduleTimes { get; set; } = ["12:10", "17:50"];

    /// <summary>공간 부족 판단 시 남겨둘 최소 여유 공간(MB)</summary>
    public long FreeSpaceReserveMb { get; set; } = 512;

    /// <summary>
    /// 기타 항목 백업 (v1.5.0). 저장 위치: 백업폴더\기타설정\항목
    /// Bookmarks=브라우저 즐겨찾기(Chrome·Edge·Whale·Firefox, 비밀번호·쿠키·방문기록 제외), Favorites=Windows 즐겨찾기 폴더,
    /// StickyNotes=스티커 메모, Outlook=Outlook 데이터 파일(.pst/.ost), Programs=설치된 프로그램 목록(CSV),
    /// Certificates=공동·금융 인증서(NPKI). 인증서는 기본 꺼짐(유출 위험) — 켜도 NAS 에는 올리지 않습니다.
    /// </summary>
    public string[] ExtraItems { get; set; } = ["Bookmarks", "Favorites", "StickyNotes", "Outlook", "Programs"];

    /// <summary>
    /// 확장자 → 분류 폴더 매핑. 여기에 없는 확장자는 백업하지 않습니다(화이트리스트).
    /// 키: 분류 폴더명, 값: 확장자 목록(점 포함, 소문자)
    /// </summary>
    public Dictionary<string, string[]> Categories { get; set; } = new()
    {
        ["hangul"]     = [".hwp", ".hwpx", ".hwt"],
        ["excel"]      = [".xlsx", ".xls", ".xlsm", ".csv"],
        ["powerpoint"] = [".pptx", ".ppt", ".ppsx"],
        ["이미지"]     = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".svg"],
        ["포토샵"]     = [".psd", ".psb"],
        ["일러스트"]   = [".ai", ".eps"],
        ["pdf_docs"]   = [".pdf", ".docx", ".doc", ".txt"],
        ["archive"]    = [".zip", ".7z", ".alz"],
        ["영상"]       = [".mp4", ".mov", ".avi", ".mkv", ".mxf", ".wmv"],
        ["영상프로젝트"] = [".prproj", ".aep", ".drp", ".veg", ".fcpxml"],
    };

    /// <summary>
    /// 실제로 백업할 분류 이름 목록 (GUI 분류 체크박스와 연동).
    /// 비어 있으면 Categories 의 모든 분류를 백업합니다.
    /// </summary>
    public string[] EnabledCategories { get; set; } = [];

    /// <summary>
    /// 스캔할 드라이브 문자 목록 (예: ["C", "D"]). 비어 있으면 모든 고정 디스크 자동 선택.
    /// CLI 의 --drives C,D 또는 GUI 드라이브 체크박스가 이 값을 덮어씁니다.
    /// </summary>
    public string[] SourceDrives { get; set; } = [];

    /// <summary>
    /// 탐색에서 통째로 제외할 폴더 이름(대소문자 무시, 경로 어디에 있든 이름이 같으면 제외).
    /// 시스템/프로그램/캐시 폴더에 들어 있는 수만 개의 아이콘·도움말 이미지 유입을 막습니다.
    /// </summary>
    public string[] ExcludedDirNames { get; set; } =
    [
        // Windows 시스템 영역
        "Windows", "Program Files", "Program Files (x86)", "ProgramData",
        "$Recycle.Bin", "System Volume Information", "Recovery", "PerfLogs",
        "MSOCache", "$Windows.~BT", "$Windows.~WS", "$WinREAgent", "Config.Msi",
        "WindowsApps", "Boot", "EFI",
        // 사용자 프로필 내부의 앱 데이터·브라우저 캐시 (AppData 하나로 대부분 차단됨)
        "AppData", "Application Data", "Local Settings", "Temporary Internet Files",
        "INetCache", "Cache", "Caches", "Temp", "tmp",
        // 드라이버/개발 산출물 폴더
        "Intel", "AMD", "NVIDIA", "node_modules", ".git", ".svn", ".vs", "__pycache__",
        // 영상 편집 프로그램 캐시/렌더 임시 폴더 (용량만 크고 재생성 가능한 데이터)
        "Media Cache", "Media Cache Files", "Peak Files", "Render", "Renders",
        "CacheClip", "ProxyMedia", "Adobe Premiere Pro Video Previews", "Adobe Premiere Pro Audio Previews",
    ];

    /// <summary>
    /// (v2.0.0) 설치 프로그램 폴더 건너뛰기. 폴더 안에 .dll 같은 실행 부품·제거 프로그램이 있으면
    /// 그 폴더와 하위 폴더 전체를 백업하지 않습니다 (오토캐드·스케치업 등 Program Files 밖에 설치된 상용 프로그램 대책).
    /// 이미 백업된 그런 파일은 다음 백업 때 삭제보관함으로 옮깁니다(보관 기간 동안 되살릴 수 있음).
    /// </summary>
    public bool SkipProgramFolders { get; set; } = true;

    /// <summary>
    /// (v2.0.0) 드라이브 바로 아래 폴더 이름에 이 글자가 들어 있으면 상용 프로그램 폴더로 보고 제외 (대소문자 무시).
    /// 예: C:\Autodesk (오토캐드 설치 파일 압축 해제 폴더), D:\SketchUp 2023
    /// </summary>
    public string[] ProgramRootKeywords { get; set; } =
    [
        "Autodesk", "SketchUp", "Trimble", "Hnc", "Hancom", "Bentley", "Graphisoft", "SOLIDWORKS", "Rhino",
        "Steam", "Epic Games", "Riot Games", "XboxGames",
    ];

    /// <summary>(v2.0.0) 어느 위치에 있든 통째로 제외할 프로그램·게임 폴더 이름</summary>
    public string[] ProgramDirNames { get; set; } = ["steamapps", "SteamLibrary", "Epic Games", "Riot Games", "XboxGames"];

    // ───────── v2.1.0: 지능형 백업 · PC 상태 점검 ─────────

    /// <summary>
    /// (v2.1.0) 지능형 백업 규칙 (SmartFilter.All 의 Key). 빈 배열이면 끔.
    /// EmptyFiles=빈 파일, TinyImages=아주 작은 그림, WebPageFolders=웹페이지 저장 폴더, CacheFolders=썸네일·캐시 폴더, TempNames=잠금·임시 이름 파일
    /// </summary>
    public string[] SmartRules { get; set; } = [SmartFilter.EmptyFiles, SmartFilter.TinyImages, SmartFilter.WebPageFolders, SmartFilter.CacheFolders, SmartFilter.TempNames];

    /// <summary>(v2.1.0) '아주 작은 그림' 기준 바이트 (기본 4096 = 4KB 미만)</summary>
    public long TinyImageBytes { get; set; } = 4096;

    /// <summary>(v2.1.0) 중복 파일 처리: Report(알려 주기만, 기본) / Skip(하나만 백업) / Off(확인 안 함)</summary>
    public string DuplicateMode { get; set; } = "Report";

    /// <summary>(v2.1.0) 통째로 제외할 원본 폴더 (전체 경로). '사원 정리 학습' 제안에서 고르면 여기에 추가됨</summary>
    public string[] ExcludedFolders { get; set; } = [];

    /// <summary>(v2.1.0) 제외 제안에서 '아니요'를 고른 폴더 (다시 묻지 않음)</summary>
    public string[] IgnoredFolderSuggestions { get; set; } = [];

    /// <summary>(v2.1.0) 사원이 같은 원본 폴더의 파일을 이만큼 이상 정리(삭제)하면 그 폴더 제외를 제안</summary>
    public int SuggestExcludeAfter { get; set; } = 5;

    /// <summary>(v2.1.0) PC 점검 속도 측정 크기(MB). 0 이면 속도 측정 안 함 (예약 실행에서는 항상 건너뜀)</summary>
    public int HealthSpeedTestMb { get; set; } = 128;

    /// <summary>(v2.1.0) PC 점검에서 이벤트 로그를 볼 기간(일)</summary>
    public int HealthEventDays { get; set; } = 30;

    /// <summary>제외할 파일 이름 접두어 (오피스/한글 임시파일 ~$문서.docx, ~문서.hwp 등)</summary>
    public string[] ExcludedFilePrefixes { get; set; } = ["~"];

    /// <summary>JSON 직렬화 옵션: 한글을 \uXXXX 로 바꾸지 않고, 사람이 읽기 좋게 들여쓰기</summary>
    private static readonly JsonSerializerOptions SaveOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>현재 설정을 backup.config.json 으로 저장 (GUI "설정 저장" 버튼)</summary>
    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, SaveOptions), new System.Text.UTF8Encoding(false));
        FileOps.ReplaceFile(tmp, path);
    }

    /// <summary>
    /// 실행 파일 옆의 backup.config.json 을 읽어 설정을 만듭니다. 파일이 없거나 깨졌으면 기본값.
    /// </summary>
    public static BackupConfig Load(string path, Action<string>? log = null)
    {
        if (!File.Exists(path)) return new BackupConfig();
        try
        {
            var json = File.ReadAllText(path);
            var cfg = JsonSerializer.Deserialize<BackupConfig>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            log?.Invoke($"설정 파일 적용: {path}");
            return cfg ?? new BackupConfig();
        }
        catch (Exception ex)
        {
            log?.Invoke($"[경고] 설정 파일을 읽지 못해 기본값을 사용합니다: {ex.Message}");
            return new BackupConfig();
        }
    }
}
