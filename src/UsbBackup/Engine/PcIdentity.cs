using System.Text;
using System.Text.Json;

namespace UsbBackup.Engine;

/// <summary>
/// 백업한 PC·사용자 정보 (v1.9.0). 백업 폴더 맨 위에 pc_identity.json 으로 저장합니다.
/// 윈도우를 포맷·재설치한 뒤 USB 에서 프로그램을 실행하면 이 정보로 '백업된 사용자 목록'을 보여 주고,
/// 고른 사용자의 PC 이름·계정 이름을 되살리거나(선택) 그 사용자 폴더로 복원합니다.
///   - 비밀번호·SID·이메일 같은 비밀·개인 식별값은 저장하지 않음 (이름·경로·계정 종류만)
///   - 백업할 때마다 갱신, NAS 업로드 때 NAS 사원 폴더에도 복사
/// </summary>
public sealed class PcIdentity
{
    public const string FileName = "pc_identity.json";

    public int Schema { get; set; } = 1;
    /// <summary>컴퓨터 이름 (예: JF-600S)</summary>
    public string PcName { get; set; } = "";
    /// <summary>Windows 로그인 이름 (예: hong)</summary>
    public string UserName { get; set; } = "";
    /// <summary>도메인 또는 PC 이름 (로컬 계정이면 PC 이름과 같음)</summary>
    public string UserDomain { get; set; } = "";
    /// <summary>사용자 폴더 (예: C:\Users\hong)</summary>
    public string ProfilePath { get; set; } = "";
    /// <summary>사원 이름 (프로그램 설정의 사원 이름)</summary>
    public string EmployeeName { get; set; } = "";
    /// <summary>계정 종류: Local(로컬) / Microsoft(Microsoft 계정) / Domain(회사 도메인) / Unknown</summary>
    public string AccountType { get; set; } = "Unknown";
    /// <summary>계정이 관리자 그룹이었는지 (복원 때 '관리자 그룹 추가' 기본값으로만 사용)</summary>
    public bool WasAdmin { get; set; }
    public string OsDescription { get; set; } = "";
    public DateTime BackupTime { get; set; }
    public string AppVersion { get; set; } = "";

    /// <summary>로컬 계정인지 (Microsoft·도메인 계정은 이 프로그램이 만들 수 없음)</summary>
    public bool IsLocal => AccountType == "Local";

    public string AccountLabel => AccountType switch
    {
        "Local" => "로컬 계정",
        "Microsoft" => "Microsoft 계정",
        "Domain" => $"도메인 계정({UserDomain})",
        _ => "계정 종류 모름",
    };

    /// <summary>화면·목록 표시용 한 줄</summary>
    public string Summary => $"{(EmployeeName.Length > 0 ? EmployeeName + " · " : "")}사용자 {UserName} · PC {PcName} · {AccountLabel}";

    /// <summary>
    /// 지금 PC·사용자 정보 수집 (Environment 만 사용 → 테스트 가능).
    /// accountType·isAdmin 은 Windows 전용 판정이라 호출하는 쪽(Platform)에서 넘겨줌
    /// </summary>
    public static PcIdentity Capture(BackupConfig cfg, string accountType, bool isAdmin, string appVersion)
    {
        var domain = Environment.UserDomainName;
        return new PcIdentity
        {
            PcName = Environment.MachineName,
            UserName = Environment.UserName,
            UserDomain = domain,
            ProfilePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            EmployeeName = cfg.EmployeeName.Trim(),
            AccountType = accountType,
            WasAdmin = isAdmin,
            OsDescription = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            BackupTime = DateTime.Now,
            AppVersion = appVersion,
        };
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글 그대로
    };

    /// <summary>백업 폴더에 저장 (ipDISK 대응 교체 방식). 실패해도 백업은 계속 (경고만)</summary>
    public bool TrySave(string backupRoot, Action<string> log)
    {
        try
        {
            Directory.CreateDirectory(backupRoot);
            var path = Path.Combine(backupRoot, FileName);
            var tmp = path + ".tmp";
            if (File.Exists(tmp)) File.Delete(tmp);
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
            FileOps.ReplaceFile(tmp, path);
            return true;
        }
        catch (Exception ex)
        {
            log($"[주의] PC·사용자 정보({FileName}) 저장 실패: {ex.Message}");
            return false;
        }
    }

    /// <summary>백업 폴더에서 읽기. 없거나 깨졌으면 null (v1.8 이하 백업)</summary>
    public static PcIdentity? Load(string? backupRoot)
    {
        if (string.IsNullOrWhiteSpace(backupRoot)) return null;
        try
        {
            var path = Path.Combine(backupRoot, FileName);
            FileOps.RecoverReplaced(path);
            if (!File.Exists(path)) return null;
            var id = JsonSerializer.Deserialize<PcIdentity>(File.ReadAllText(path, Encoding.UTF8), Json);
            return id is { UserName.Length: > 0 } ? id : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// 정보 파일이 없는 옛 백업(v1.8 이하)용 추정: PC 이름 = 폴더 이름, 사용자 폴더 = 백업 기록에서 가장 많이 나온 C:\Users\이름
    /// </summary>
    public static PcIdentity? Guess(string backupRoot)
    {
        var prof = UserPathMap.DetectFromIndex(backupRoot).Select(x => x.Profile).FirstOrDefault();
        if (prof is null) return null;
        return new PcIdentity
        {
            PcName = Path.GetFileName(backupRoot.TrimEnd('\\', '/')),
            UserName = prof.Split('\\').Last(),
            ProfilePath = prof,
            AccountType = "Unknown",
            BackupTime = File.GetLastWriteTime(Path.Combine(backupRoot, BackupEngine.IndexFileName)),
            AppVersion = "(추정: 정보 파일 없음)",
        };
    }

    /// <summary>정보 파일이 있으면 그것, 없으면 추정값</summary>
    public static PcIdentity? LoadOrGuess(string backupRoot) => Load(backupRoot) ?? Guess(backupRoot);

    /// <summary>NAS 업로드 때 함께 복사 (스테이징 → NAS 사원 폴더)</summary>
    public static void CopyToNas(string stagingRoot, string nasRoot, Action<string> log)
    {
        var id = Load(stagingRoot);
        if (id is not null && !id.TrySave(nasRoot, log)) log("[주의] NAS 에 PC·사용자 정보를 올리지 못했습니다.");
    }
}
