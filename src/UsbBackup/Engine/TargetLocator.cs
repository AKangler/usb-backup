namespace UsbBackup.Engine;

/// <summary>
/// 백업 드라이브 자동 인식.
/// PC마다 USB/외장하드의 드라이브 문자(E:, F: ...)가 달라지므로 문자 대신
///   1순위) 드라이브 루트의 고유 식별 파일(.backup_target_id)
///   2순위) 볼륨 라벨(COMPANY_BACKUP)
/// 로 백업 대상을 찾습니다.
/// </summary>
public static class TargetLocator
{
    /// <summary>준비된(읽기 가능한) 드라이브만 안전하게 나열</summary>
    public static IEnumerable<DriveInfo> ReadyDrives()
    {
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ready;
            try { ready = d.IsReady; } catch { ready = false; }
            if (ready) yield return d;
        }
    }

    /// <summary>루트에 식별 파일이 있는 드라이브인지</summary>
    public static bool HasIdFile(DriveInfo d, BackupConfig cfg)
    {
        try { return File.Exists(Path.Combine(d.RootDirectory.FullName, cfg.TargetIdFileName)); }
        catch { return false; }
    }

    private static string SafeLabel(DriveInfo d)
    {
        try { return d.VolumeLabel ?? string.Empty; } catch { return string.Empty; }
    }

    /// <summary>
    /// 백업 드라이브를 찾습니다.
    /// explicitRoot 가 주어지면(--target E:) 그 드라이브를 그대로 사용합니다.
    /// </summary>
    public static DriveInfo? Find(BackupConfig cfg, string? explicitRoot, Action<string> log)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            var d = new DriveInfo(explicitRoot);
            if (!d.IsReady) { log($"[오류] 지정한 드라이브 {explicitRoot} 를 사용할 수 없습니다."); return null; }
            return d;
        }

        var drives = ReadyDrives().ToList();

        // 1순위: 식별 파일
        var byId = drives.Where(d => HasIdFile(d, cfg)).ToList();
        // 2순위: 볼륨 라벨
        var byLabel = drives.Where(d => string.Equals(SafeLabel(d), cfg.TargetVolumeLabel,
                                                      StringComparison.OrdinalIgnoreCase)).ToList();

        var candidates = byId.Count > 0 ? byId : byLabel;
        if (candidates.Count == 0) return null;

        if (candidates.Count > 1)
            log($"[주의] 백업 드라이브 후보가 {candidates.Count}개입니다. 첫 번째({candidates[0].Name})를 사용합니다. " +
                "다른 드라이브를 쓰려면 --target X: 로 지정하세요.");

        return candidates[0];
    }

    /// <summary>
    /// 지정 드라이브를 백업 드라이브로 등록합니다(식별 파일 생성, 숨김 처리).
    /// 시스템 드라이브(C:)는 실수 방지를 위해 거부합니다.
    /// </summary>
    public static bool InitTarget(string root, BackupConfig cfg, Action<string> log)
    {
        var drive = new DriveInfo(root);
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        if (string.Equals(drive.RootDirectory.FullName, sysRoot, StringComparison.OrdinalIgnoreCase))
        {
            log($"[오류] 시스템 드라이브({sysRoot})는 백업 드라이브로 지정할 수 없습니다.");
            return false;
        }

        var idPath = Path.Combine(drive.RootDirectory.FullName, cfg.TargetIdFileName);
        if (File.Exists(idPath))
        {
            log($"이미 백업 드라이브로 등록되어 있습니다: {idPath}");
            return true;
        }

        // 고유 ID + 생성 정보 기록 → 나중에 중앙 대시보드에서 드라이브 단위로 식별할 때 사용 가능
        File.WriteAllText(idPath,
            $"id={Guid.NewGuid()}\ncreated={DateTime.Now:yyyy-MM-dd HH:mm:ss}\ncreatedOn={Environment.MachineName}\n");
        File.SetAttributes(idPath, FileAttributes.Hidden);
        log($"백업 드라이브로 등록했습니다: {drive.Name} (식별 파일 {cfg.TargetIdFileName})");
        return true;
    }

    /// <summary>
    /// 드라이브에서 기존 백업 폴더(backup_index.csv 가 있는 폴더)를 찾습니다. 루트부터 3단계 깊이까지.
    /// v1.0~ 으로 만든 F:\PC_Backup\PC이름 같은 폴더를 자동 인식해 "이어서 백업" 하도록 돕는 용도.
    /// 읽기만 하며 아무것도 바꾸지 않습니다.
    /// </summary>
    public static List<string> FindExistingBackups(string driveRoot)
    {
        var found = new List<string>();
        void Walk(string dir, int depth)
        {
            if (depth > 3 || found.Count >= 20) return;
            try
            {
                if (File.Exists(Path.Combine(dir, "backup_index.csv"))) { found.Add(dir); return; }
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (name.StartsWith('$') || name.StartsWith('.') || name == "_삭제보관함" ||
                        name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)) continue;
                    Walk(sub, depth + 1);
                }
            }
            catch { /* 권한 없는 폴더 무시 */ }
        }
        Walk(driveRoot, 0);
        return found;
    }

    /// <summary>
    /// 스캔 후보 드라이브: 백업 드라이브·식별 파일 보유 드라이브를 뺀 고정/이동식 디스크.
    /// GUI 의 "백업할 드라이브" 체크박스 목록에 그대로 쓰입니다.
    /// </summary>
    public static List<DriveInfo> CandidateSourceDrives(BackupConfig cfg, DriveInfo? target)
    {
        return ReadyDrives()
            .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Where(d => target is null || !string.Equals(d.Name, target.Name, StringComparison.OrdinalIgnoreCase))
            .Where(d => !HasIdFile(d, cfg))
            .ToList();
    }

    /// <summary>
    /// 실제 스캔할 드라이브.
    /// - cfg.SourceDrives 가 지정되면(--drives C,D / GUI 체크) 그 드라이브만
    /// - 비어 있으면 고정 디스크 전체(옵션 시 이동식 포함). 단 exe 가 있는 이동식(USB) 드라이브는 제외
    ///   (C: 에서 테스트 실행해도 C: 가 빠지지 않도록, exe 폴더 자체는 PathFilter 가 제외)
    /// </summary>
    public static List<DriveInfo> SourceDrives(BackupConfig cfg, DriveInfo? target, string exeDir)
    {
        var candidates = CandidateSourceDrives(cfg, target);

        if (cfg.SourceDrives.Length > 0)
        {
            // "C", "C:", "C:\" 어떤 형식으로 적어도 드라이브 문자 한 글자로 비교
            var wanted = new HashSet<char>(cfg.SourceDrives
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => char.ToUpperInvariant(s.Trim()[0])));
            return candidates.Where(d => wanted.Contains(char.ToUpperInvariant(d.Name[0]))).ToList();
        }

        var exeRoot = Path.GetPathRoot(exeDir) ?? string.Empty;
        return candidates
            .Where(d => d.DriveType == DriveType.Fixed ||
                        (cfg.IncludeRemovableDrives && d.DriveType == DriveType.Removable))
            .Where(d => d.DriveType != DriveType.Removable ||
                        !string.Equals(d.Name, exeRoot, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }
}
