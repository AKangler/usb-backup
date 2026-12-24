using System.Text;
using System.Text.Json;

namespace UsbBackup.Engine;

/// <summary>새 PC 자동 복원에서 계정을 맞추는 방법</summary>
public enum AccountAction
{
    /// <summary>지금 로그인한 계정 이름이 백업 때와 같음 → 할 일 없음</summary>
    Same,
    /// <summary>지금 로컬 계정의 이름을 백업 때 이름으로 바꿈 (비밀번호·사용자 폴더 그대로, 바로 복원 가능)</summary>
    RenameCurrent,
    /// <summary>백업 때 이름으로 로컬 계정을 새로 만듦 → 재부팅 후 그 계정으로 로그인하면 자동으로 이어서 복원</summary>
    CreateNew,
    /// <summary>백업 때 이름의 계정이 이미 이 PC 에 있음 → 그 계정으로 로그인하면 자동으로 이어서 복원</summary>
    LoginExisting,
    /// <summary>계정을 되살릴 수 없음 (Microsoft·도메인 계정 등) → 지금 계정 폴더로 경로를 바꿔 복원</summary>
    KeepCurrent,
}

/// <summary>
/// 새 PC 자동 복원 계획 (v2.0.0). 아무것도 바꾸지 않고 '무엇을 할지'만 계산합니다 (화면 확인창·테스트용).
/// </summary>
public sealed class AutoRestorePlan
{
    public required PcIdentity Backup { get; init; }
    public required string CurrentPc { get; init; }
    public required string CurrentUser { get; init; }
    public bool IsAdmin { get; init; }

    /// <summary>PC 이름을 백업 때 이름으로 바꿀지</summary>
    public bool RenamePc { get; init; }
    /// <summary>PC 이름을 못 바꾸는 이유 (같음이면 null)</summary>
    public string? PcNote { get; init; }

    public AccountAction Account { get; init; }
    public string? AccountNote { get; init; }

    /// <summary>시스템 변경(관리자 권한 필요)이 있는지</summary>
    public bool NeedsSystemChange => RenamePc || Account is AccountAction.RenameCurrent or AccountAction.CreateNew;
    /// <summary>임시 비밀번호가 필요한지 (계정 새로 만들 때만)</summary>
    public bool NeedsPassword => Account == AccountAction.CreateNew;
    /// <summary>복원을 지금 바로 할 수 있는지 (아니면 재부팅·로그인 후 자동으로 이어서)</summary>
    public bool RestoreNow => Account is AccountAction.Same or AccountAction.RenameCurrent or AccountAction.KeepCurrent;
    /// <summary>재부팅이 필요한지 (PC 이름·계정 이름은 재부팅·다시 로그인해야 화면에 반영)</summary>
    public bool NeedsReboot => RenamePc || Account is AccountAction.RenameCurrent or AccountAction.CreateNew or AccountAction.LoginExisting;
    /// <summary>실행할 수 없는 이유 (관리자 아님 등). null 이면 실행 가능</summary>
    public string? Blocked { get; init; }

    /// <summary>PcSetup 에 넘길 선택값</summary>
    public PcSetupOptions ToSetupOptions(bool addToAdmins, bool dryRun) => new()
    {
        RenamePc = RenamePc,
        CreateUser = Account == AccountAction.CreateNew,
        RenameCurrentUser = Account == AccountAction.RenameCurrent,
        AddToAdmins = addToAdmins,
        DryRun = dryRun,
    };

    /// <summary>확인창에 보여 줄 단계 설명</summary>
    public List<string> Describe(bool restoreDev)
    {
        var id = Backup;
        var l = new List<string>();
        int n = 1;
        if (RenamePc) l.Add($"{n++}. PC 이름 바꾸기: {CurrentPc} → {id.PcName} (재부팅 후 적용)");
        else if (PcNote is not null) l.Add($"   (PC 이름: {PcNote})");
        switch (Account)
        {
            case AccountAction.RenameCurrent:
                l.Add($"{n++}. 지금 계정 이름 바꾸기: {CurrentUser} → {id.UserName} (비밀번호·사용자 폴더는 그대로, 다음 로그인부터 새 이름)"); break;
            case AccountAction.CreateNew:
                l.Add($"{n++}. 로컬 계정 {id.UserName} 만들기 (임시 비밀번호, 첫 로그인 때 새 비밀번호로 바꿈)"); break;
            case AccountAction.LoginExisting:
                l.Add($"   (계정 {id.UserName} 은 이 PC 에 이미 있음 → 그 계정으로 로그인하면 이어서 복원)"); break;
            case AccountAction.KeepCurrent:
                l.Add($"   (계정: {AccountNote})"); break;
        }
        var what = "파일 복원(원래 위치, 기존 파일 덮어쓰지 않음)" + (restoreDev ? " + 개발환경 설정 파일(VS Code·Git·PowerShell·터미널)" : "");
        if (RestoreNow)
        {
            var who = Account == AccountAction.Same ? CurrentUser : Account == AccountAction.RenameCurrent ? $"{CurrentUser}(→{id.UserName})" : CurrentUser;
            l.Add($"{n++}. 지금 바로 {what} → {who} 사용자 폴더");
            if (NeedsReboot) l.Add($"{n++}. 재부팅 (PC·계정 이름 반영)");
        }
        else
        {
            l.Add($"{n++}. 자동 이어하기 등록 (재부팅 뒤 {id.UserName} 로 로그인하면 프로그램이 스스로 실행)");
            l.Add($"{n++}. 재부팅 → {id.UserName} 로 로그인 → {what} (USB 는 꽂아 두세요)");
        }
        return l;
    }
}

/// <summary>
/// 새 PC 자동 복원 (v2.0.0) — 사용자 요청: 윈도우를 다시 설치하면서 PC 이름·계정 이름을 다르게 입력했어도
/// 복원할 때 원래 PC 이름과 계정으로 모두 자동으로 되살리기.
///   ① PC 이름이 다르면 백업 때 이름으로 바꿈
///   ② 계정 이름이 다르면: 지금 계정이 로컬 계정이면 '이름만 바꾸기'(기본, 한 번에 끝남) 또는 '같은 이름 계정 새로 만들기'(선택,
///      사용자 폴더 경로까지 같게) → 새 계정이면 그 계정으로 처음 로그인할 때 프로그램이 자동으로 이어서 복원
///   ③ 파일(원래 위치, 사용자 경로 자동 변경, 덮어쓰기 없음) + 개발환경 설정 파일 복원
/// 시스템 변경은 PcSetup 이 하고(확인창·되돌리기 기록), 이 클래스는 계획과 '이어하기 정보' 파일만 다룹니다.
/// </summary>
public static class AutoRestore
{
    /// <summary>자동 이어하기 때 복원할 개발환경 항목 (파일만, 명령 실행·비밀·환경변수 제외)</summary>
    public static readonly string[] SafeDevItems = ["VSCode", "Git", "PowerShell", "Terminal"];

    /// <summary>
    /// 계획 세우기. currentAccountType: 지금 계정 종류(Local/Microsoft/Domain/Unknown),
    /// preferCreate: 로컬 계정이어도 이름 바꾸기 대신 새 계정 만들기, userExists: 계정 존재 확인(테스트에서 바꿔 끼움)
    /// </summary>
    public static AutoRestorePlan Plan(PcIdentity id, string currentPc, string currentUser, string currentAccountType,
                                       bool isAdmin, bool preferCreate, Func<string, bool> userExists)
    {
        // ① PC 이름
        bool samePc = string.Equals(id.PcName, currentPc, StringComparison.OrdinalIgnoreCase);
        string? pcErr = samePc ? null : PcSetup.ValidatePcName(id.PcName);
        bool renamePc = !samePc && pcErr is null;
        string? pcNote = samePc ? null : pcErr is not null ? $"백업 때 이름 '{id.PcName}' 은 쓸 수 없어 그대로 둠 ({pcErr})" : null;

        // ② 계정
        AccountAction acc;
        string? accNote = null;
        bool sameUser = string.Equals(id.UserName, currentUser, StringComparison.OrdinalIgnoreCase);
        // v1.8 이하 백업(추정값, 종류 모름)은 로컬 계정으로 보고 진행 (계정 이름 규칙에 맞을 때만)
        bool backupLocal = id.IsLocal || id.AccountType == "Unknown";
        var nameErr = PcSetup.ValidateUserName(id.UserName);
        bool exists = false;
        if (!sameUser && backupLocal && nameErr is null) { try { exists = userExists(id.UserName); } catch { } }

        if (sameUser) acc = AccountAction.Same;
        else if (!backupLocal)
        { acc = AccountAction.KeepCurrent; accNote = $"백업 계정이 {id.AccountLabel}이라 이 프로그램이 되살릴 수 없음 → 지금 계정({currentUser}) 폴더로 경로를 바꿔 복원"; }
        else if (nameErr is not null)
        { acc = AccountAction.KeepCurrent; accNote = $"백업 계정 이름을 쓸 수 없음({nameErr}) → 지금 계정 폴더로 복원"; }
        else if (exists) acc = AccountAction.LoginExisting;
        else if (!preferCreate && currentAccountType == "Local") acc = AccountAction.RenameCurrent;
        else
        {
            acc = AccountAction.CreateNew;
            if (currentAccountType != "Local" && !preferCreate)
                accNote = $"지금 계정({currentUser})은 {(currentAccountType == "Microsoft" ? "Microsoft 계정" : "로컬 계정이 아니어서")} 이름을 바꿀 수 없어 새 로컬 계정을 만듭니다";
        }

        var plan = new AutoRestorePlan
        {
            Backup = id, CurrentPc = currentPc, CurrentUser = currentUser, IsAdmin = isAdmin,
            RenamePc = renamePc, PcNote = pcNote, Account = acc, AccountNote = accNote,
        };
        return plan.NeedsSystemChange && !isAdmin
            ? new AutoRestorePlan
            {
                Backup = id, CurrentPc = currentPc, CurrentUser = currentUser, IsAdmin = false,
                RenamePc = renamePc, PcNote = pcNote, Account = acc, AccountNote = accNote,
                Blocked = "PC 이름·계정을 바꾸려면 관리자 권한이 필요합니다 (exe 를 마우스 오른쪽 → 관리자 권한으로 실행)",
            }
            : plan;
    }
}

/// <summary>
/// 자동 이어하기 정보 (v2.0.0). C:\ProgramData\UsbBackup\resume_restore.json 에 저장.
/// 새 계정으로 처음 로그인했을 때 프로그램이 이 파일을 읽어 어느 백업을 어느 사용자에게 복원할지 압니다.
/// 비밀번호는 저장하지 않습니다. 복원이 끝나거나 사용자가 취소하면 지웁니다.
/// </summary>
public sealed class ResumeInfo
{
    public const string FileName = "resume_restore.json";

    public int Schema { get; set; } = 1;
    /// <summary>복원받을 계정 이름 (이 계정으로 로그인했을 때만 이어서 복원)</summary>
    public string TargetUser { get; set; } = "";
    /// <summary>백업 폴더 전체 경로 (등록할 때 위치, 예: E:\PC_Backup\JF-600S)</summary>
    public string BackupPath { get; set; } = "";
    /// <summary>드라이브 문자를 뺀 경로 (예: PC_Backup\JF-600S) → USB 드라이브 문자가 바뀌어도 찾기</summary>
    public string DriveRelPath { get; set; } = "";
    public bool SourceIsNas { get; set; }
    /// <summary>백업 때 PC 이름 (표시용)</summary>
    public string BackupPc { get; set; } = "";
    /// <summary>개발환경 설정 파일도 복원할지</summary>
    public bool RestoreDev { get; set; } = true;
    public DateTime CreatedAt { get; set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static ResumeInfo Create(string targetUser, string backupPath, bool sourceIsNas, string backupPc, bool restoreDev)
    {
        var root = Path.GetPathRoot(backupPath) ?? "";
        var rel = root.Length > 0 && backupPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? backupPath[root.Length..] : backupPath;
        return new ResumeInfo
        {
            TargetUser = targetUser, BackupPath = backupPath, DriveRelPath = rel.Trim('\\', '/'),
            SourceIsNas = sourceIsNas, BackupPc = backupPc, RestoreDev = restoreDev, CreatedAt = DateTime.Now,
        };
    }

    public void Save(string dir)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, FileName);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
        FileOps.ReplaceFile(tmp, path);
    }

    public static ResumeInfo? Load(string dir)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            FileOps.RecoverReplaced(path);
            if (!File.Exists(path)) return null;
            var r = JsonSerializer.Deserialize<ResumeInfo>(File.ReadAllText(path, Encoding.UTF8), Json);
            return r is { TargetUser.Length: > 0, BackupPath.Length: > 0 } ? r : null;
        }
        catch { return null; }
    }

    public static void Delete(string dir)
    {
        try { File.Delete(Path.Combine(dir, FileName)); } catch { }
    }

    /// <summary>이 계정이 복원받을 계정인지</summary>
    public bool IsFor(string userName) => string.Equals(TargetUser, userName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 백업 폴더 찾기: 등록 때 경로 → (USB 문자가 바뀌었으면) 다른 드라이브의 같은 경로. backup_index.csv 가 있어야 인정.
    /// driveRoots: 찾아볼 드라이브 루트 목록 (테스트에서 바꿔 끼움)
    /// </summary>
    public string? Locate(IEnumerable<string> driveRoots)
    {
        static bool Ok(string p) => File.Exists(Path.Combine(p, BackupEngine.IndexFileName));
        if (Ok(BackupPath)) return BackupPath;
        if (SourceIsNas || DriveRelPath.Length == 0) return null;
        foreach (var d in driveRoots)
        {
            var p = Path.Combine(d, DriveRelPath.Replace('\\', Path.DirectorySeparatorChar));
            if (Ok(p)) return p;
        }
        return null;
    }
}
