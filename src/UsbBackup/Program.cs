using System.Runtime.InteropServices;
using System.Text;
using UsbBackup.App;
using UsbBackup.Engine;
using UsbBackup.Platform;

namespace UsbBackup;

/// <summary>
/// 진입점. 하나의 exe 로 두 가지 모드를 지원합니다.
///   - 인자 없이 실행(더블클릭)        → WPF 화면(GUI)
///   - 인자를 주고 실행(--yes 등)      → 기존 콘솔(CLI) 동작 (작업 스케줄러·배치용)
///
/// CLI 사용법:
///   UsbBackup.exe --yes                     자동 인식 후 백업, 끝나도 대기하지 않음
///   UsbBackup.exe --init [E:]               백업 드라이브 등록 (생략 시 exe 가 있는 드라이브)
///   UsbBackup.exe --target E:               백업 드라이브 직접 지정
///   UsbBackup.exe --drives C,D              스캔할 드라이브 지정 (기본: 모든 고정 디스크)
///   UsbBackup.exe --folder "백업\영업팀"   저장 폴더 지정 (드라이브 루트 기준)
///   UsbBackup.exe --folder "E:\백업\영업팀" 절대경로로 주면 백업 드라이브(E:)까지 함께 지정
///   UsbBackup.exe --subfolder "{PC}"         하위 폴더명 ({PC}, {USER} 토큰, none 이면 없음)
///   UsbBackup.exe --dry-run                 미리보기
///   UsbBackup.exe --verify                  백업 검증 (존재·크기·SHA-256 해시, 읽기 전용)
///   UsbBackup.exe --verify-quick            빠른 검증 (존재·크기만)
///   UsbBackup.exe --name 홍길동             사원 이름 지정 (폴더명 {NAME})
///   UsbBackup.exe --nas Z:\회사백업         NAS 경로 지정 (드라이브 문자 또는 \\NAS\공유)
///   UsbBackup.exe --upload                  백업 없이 스테이징 → NAS 업로드만
///   UsbBackup.exe --mode nas|staging        NAS 직접 백업 / USB 1차 백업(기본)
///   UsbBackup.exe --hash / --include-removable / --no-defender
///   UsbBackup.exe --gui                     인자가 있어도 GUI 로 실행
///   ── v1.5.0 ──
///   UsbBackup.exe --extra-items Bookmarks,Outlook   기타 항목 선택 (none 이면 끔)
///   UsbBackup.exe --restore [local|nas|폴더] [--restore-to D:\복원] [--categories excel,hangul]
///                 [--from 2026-01-01] [--to 2026-06-30] [--extras] [--dry-run]   복원 (덮어쓰기 없음)
///   UsbBackup.exe --scan-uncovered          백업 제외 파일 점검 (읽기 전용, CSV 보고서)
///   UsbBackup.exe --handover 자리명 [--items excel,기타설정\브라우저즐겨찾기] [--from-source nas|local]
///   ── v1.6.0 ──
///   UsbBackup.exe --steps backup,extras,devenv,scan,upload,verify   이번 실행 단계 지정 (기본: 설정의 RunSteps)
///   UsbBackup.exe --dev-items Winget,VSCode,Git,PowerShell,Terminal,ToolLists,EnvVars,Ssh,DotEnv (none=끔)
///   ── v1.7.0 ──
///   UsbBackup.exe --restore-dev [local|폴더] --restore-items VSCode,Git,PowerShell,Terminal,EnvVars,WingetImport,VSCodeExtensions,Ssh,DotEnv
///                 [--env JAVA_HOME,GOPATH] [--existing skip|backup] [--dry-run]    개발자 환경 선택 복원
///   ── v1.8.0 ──
///   UsbBackup.exe --list-backups [local|nas]          백업 안 PC 이름 폴더 목록
///   UsbBackup.exe --restore local --from-pc 옛PC이름 --map-user auto   새 PC 에서 옛 PC 백업을 현재 사용자 폴더로 복원
///   ── v1.9.0 ──
///   UsbBackup.exe --setup-pc local --from-pc 옛PC이름 --rename-pc --create-user [--admin-group] [--dry-run]   PC 이름·로컬 계정 되살리기
///   ── v2.0.0 ──
///   UsbBackup.exe --setup-pc local --from-pc 옛PC이름 --rename-pc --rename-user   지금 계정 이름을 백업 때 이름으로 바꾸기
///   UsbBackup.exe --resume-restore         (자동 실행용) 새 PC 자동 복원 이어하기 화면
///   ── v2.1.0 ──
///   UsbBackup.exe --health [--no-speed]     PC 상태 점검 / --steps health,backup 로 백업 전에 점검
/// 종료 코드: 0 성공 / 1 일부 실패 / 2 백업 드라이브 없음 / 3 공간 부족·쓰기 불가·설정 오류 / 4 취소 / 5 다른 작업 실행 중
/// </summary>
internal static class Program
{
    // GUI 용 WinExe 는 콘솔 창이 없으므로, CLI 모드에서는 콘솔을 붙이거나 새로 만듭니다.
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] private static extern bool AllocConsole();
    private const int ATTACH_PARENT_PROCESS = -1;

    [STAThread] // WPF 는 STA 스레드에서만 동작
    private static int Main(string[] args)
    {
        // (v2.0.0) 새 PC 자동 이어하기: 로그인 때 작업 스케줄러가 이 인자로 실행 → 화면을 띄우고 복원을 이어서 함
        if (args.Any(a => a.Equals(ResumeHelper.ResumeArg, StringComparison.OrdinalIgnoreCase)))
        {
            var app = new System.Windows.Application();
            return app.Run(new Gui.MainWindow { ResumeMode = true });
        }

        var opt = CliOptions.Parse(args);

        if (args.Length == 0 || opt.Gui)
        {
            var app = new System.Windows.Application();
            return app.Run(new Gui.MainWindow());
        }

        // CLI 모드: 부모 콘솔(cmd/PowerShell)에 붙고, 없으면(탐색기·관리자 승격) 새 콘솔 생성.
        // --yes(예약 실행)일 때 부모 콘솔이 없으면 창을 띄우지 않고 로그 파일만 남깁니다.
        if (!AttachConsole(ATTACH_PARENT_PROCESS) && !opt.NoPause)
            AllocConsole();
        try { Console.OutputEncoding = Encoding.UTF8; } catch { /* 콘솔 없음 */ }

        int code;
        try { code = RunCli(opt); }
        catch (Exception ex) { Console.WriteLine($"[치명적 오류] {ex}"); code = 1; }

        if (!opt.NoPause)
        {
            Console.WriteLine();
            Console.WriteLine("아무 키나 누르면 종료합니다...");
            try { Console.ReadKey(true); } catch { /* 리디렉션된 콘솔 */ }
        }
        return code;
    }

    private static int RunCli(CliOptions opt)
    {
        Console.WriteLine("==============================================");
        Console.WriteLine("  USB 포터블 확장자별 분류 백업  v2.1.0 (CLI)");
        Console.WriteLine("==============================================");
        if (opt.Help) { Console.WriteLine(CliOptions.HelpText); return 0; }

        var cfg = BackupConfig.Load(AppPaths.ConfigPath, Console.WriteLine);
        if (opt.Hash) cfg.UseHashOnMismatch = true;
        if (opt.IncludeRemovable) cfg.IncludeRemovableDrives = true;
        if (opt.NoDefender) cfg.AddDefenderExclusion = false;
        if (opt.Drives is not null) cfg.SourceDrives = opt.Drives;

        // --folder: "E:\백업\영업팀" 처럼 절대경로면 드라이브와 폴더를 나눠 적용
        if (opt.Folder is not null)
        {
            var f = opt.Folder.Trim().Trim('"');
            if (Path.IsPathRooted(f) && f.Length >= 2 && f[1] == ':')
            {
                opt.Target ??= char.ToUpperInvariant(f[0]) + ":\\";
                var rel = Path.GetRelativePath(Path.GetPathRoot(f)!, Path.GetFullPath(f));
                cfg.BackupFolderName = rel == "." ? "" : rel;
            }
            else cfg.BackupFolderName = f;
        }
        // PowerShell 5.1 은 빈 문자열("") 인자를 exe 에 넘기지 않으므로 "none" 으로 '하위 폴더 없음' 지정
        if (opt.Name is not null) cfg.EmployeeName = opt.Name.Trim();
        if (opt.Nas is not null) cfg.NasPath = opt.Nas.Trim().Trim('"');
        if (opt.Mode is not null) cfg.BackupMode = opt.Mode.Equals("nas", StringComparison.OrdinalIgnoreCase) ? "Nas" : "Staging";

        if (opt.SubFolder is not null)
        {
            var sub = opt.SubFolder.Trim().Trim('"');
            cfg.BackupSubFolder = sub.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : sub;
        }

        if (opt.Init)
        {
            var root = opt.InitDrive ?? Path.GetPathRoot(AppPaths.ExeDir)!;
            return TargetLocator.InitTarget(root, cfg, Console.WriteLine) ? 0 : 3;
        }

        if (opt.ExtraItems is not null)
            cfg.ExtraItems = opt.ExtraItems.Equals("none", StringComparison.OrdinalIgnoreCase) ? []
                : opt.ExtraItems.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                      .Where(k => ExtraBackup.Find(k) is not null).ToArray();

        if (opt.DevItems is not null)
            cfg.DevItems = opt.DevItems.Equals("none", StringComparison.OrdinalIgnoreCase) ? []
                : opt.DevItems.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
                      .Where(k => DevEnvBackup.Find(k) is not null).ToArray();
        // --steps: 대소문자 무관 (backup → Backup)
        string[]? stepsOverride = opt.Steps?.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => StepKeys.All.FirstOrDefault(a => a.Key.Equals(x.Trim(), StringComparison.OrdinalIgnoreCase)).Key)
            .Where(x => x is not null).ToArray()!;

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.WriteLine("취소 요청됨... 정리 중"); };

        // ── v1.5.0 도구: 점검 / 복원 / 인수인계 ──
        // v2.1.0: PC 상태 점검만 (읽기 위주, 보고서·기록 누적)
        if (opt.Health)
        {
            var hr = ToolSessions.CheckHealth(cfg, opt.Target, !opt.NoSpeed, Console.WriteLine, cts.Token, out _);
            return hr.Level == HealthLevel.위험 ? 1 : 0;
        }

        if (opt.ScanUncovered)
            return ToolSessions.ScanUncovered(cfg, opt.Target, Console.WriteLine, cts.Token, out _) is null ? 2 : 0;

        // v1.8.0: 백업 안 PC 폴더 목록
        if (opt.ListBackups is not null)
            return ToolSessions.ListBackups(cfg, opt.ListBackups, opt.Target, Console.WriteLine);

        // v1.9.0: 새 PC 시스템 설정 (PC 이름·로컬 계정, 관리자 권한)
        if (opt.SetupPc is not null) return CliOptions.RunSetupPc(cfg, opt);

        if (opt.Restore is not null)
        {
            var root = ToolSessions.ResolveSourceRoot(cfg, opt.Restore, opt.Target, Console.WriteLine, opt.FromPc);
            if (root is null) return 2;
            DateTime? Parse(string? s) => DateTime.TryParse(s, out var d) ? d : null;
            var ro = new RestoreOptions
            {
                BackupRoot = root, TargetFolder = opt.RestoreTo, DryRun = opt.DryRun, IncludeExtras = opt.Extras,
                Categories = opt.Categories ?? [], From = Parse(opt.From), To = Parse(opt.To), Retries = cfg.CopyRetries,
                // v1.8.0: 원래 위치 복원일 때만 옛 사용자 → 현재 사용자
                UserMap = string.IsNullOrWhiteSpace(opt.RestoreTo)
                    ? ToolSessions.ResolveUserMap(opt.MapUser, () => UserPathMap.DetectFor(root, dev: false), UserDirs.Current().Profile, Console.WriteLine)
                    : null,
            };
            if (string.IsNullOrWhiteSpace(ro.TargetFolder))
                Console.WriteLine("[안내] --restore-to 를 주지 않아 원래 위치로 복원합니다. 이미 있는 파일은 덮어쓰지 않고 건너뜁니다.");
            return ToolSessions.Restore(ro, Console.WriteLine, null, cts.Token, out _);
        }

        if (opt.RestoreDev is not null)
        {
            var root = ToolSessions.ResolveSourceRoot(cfg, opt.RestoreDev, opt.Target, Console.WriteLine, opt.FromPc);
            if (root is null) return 2;
            string[] Split(string? v) => (v ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
            var items = Split(opt.RestoreItems)
                .Select(x => DevEnvRestorer.Items.FirstOrDefault(a => a.Key.Equals(x, StringComparison.OrdinalIgnoreCase)).Key)
                .Where(x => x is not null).ToArray();
            if (items.Length == 0)
            {
                Console.WriteLine("[오류] --restore-items 로 복원할 항목을 적으세요. 예: --restore-items VSCode,Git,PowerShell");
                return 3;
            }
            var dro = new DevRestoreOptions
            {
                BackupRoot = root, Items = items!, EnvNames = Split(opt.Env), DryRun = opt.DryRun,
                SourceIsNas = opt.RestoreDev.Equals("nas", StringComparison.OrdinalIgnoreCase) || DevEnvRestorer.LooksLikeNas(root, cfg),
                Existing = string.Equals(opt.Existing, "backup", StringComparison.OrdinalIgnoreCase) ? ExistingPolicy.BackupAndReplace : ExistingPolicy.Skip,
                UserMap = ToolSessions.ResolveUserMap(opt.MapUser, () => UserPathMap.DetectFor(root, dev: true), UserDirs.Current().Profile, Console.WriteLine),
            };
            return ToolSessions.RestoreDev(dro, Console.WriteLine, cts.Token, out _);
        }

        if (opt.Handover is not null)
        {
            var root = ToolSessions.ResolveSourceRoot(cfg, opt.FromSource ?? "nas", opt.Target, Console.WriteLine, opt.FromPc);
            if (root is null) return 2;
            var items = opt.Items ?? Handover.ListItems(root).Select(i => i.RelFolder).ToArray();
            Console.WriteLine("[안내] 개인정보(급여·주민번호·개인 사진 등) 파일은 이 기능이 골라내지 못합니다. 보내기 전에 백업 폴더에서 직접 빼 주세요.");
            return ToolSessions.Handover(cfg, root, opt.Handover, items, Console.WriteLine, null, cts.Token, out _);
        }

        int lastPct = -1;
        var outcome = BackupSession.Run(cfg,
            new SessionRequest
            {
                TargetRoot = opt.Target, DryRun = opt.DryRun,
                Verify = opt.Verify, VerifyHash = !opt.VerifyQuick, UploadOnly = opt.Upload,
                StepsOverride = stepsOverride, NoSpeedTest = opt.NoPause,
            },
            Console.WriteLine,
            p =>
            {
                // 콘솔은 퍼센트가 바뀔 때만 한 줄 덮어쓰기
                if (p.Phase is not ("복사" or "검증" or "업로드" or "해시") || p.Total == 0) return;
                int pct = p.Done * 100 / p.Total;
                if (pct == lastPct) return;
                lastPct = pct;
                Console.Write($"\r  {p.Phase} 중 {p.Done:N0}/{p.Total:N0} ({pct}%)   ");
                if (p.Done == p.Total) Console.WriteLine();
            },
            cts.Token);
        return outcome.ExitCode;
    }
}

/// <summary>명령줄 옵션 파서 (외부 라이브러리 없이 최소 구현)</summary>
internal sealed class CliOptions
{
    public bool Help, Init, DryRun, Hash, IncludeRemovable, NoDefender, NoPause, Gui, Verify, VerifyQuick, Upload;
    public bool ScanUncovered, Extras;                                    // v1.5.0
    public bool Health, NoSpeed;                                          // v2.1.0
    public string? InitDrive, Target, Folder, SubFolder, Name, Nas, Mode;
    public string? Restore, RestoreTo, From, To, Handover, FromSource, ExtraItems; // v1.5.0
    public string? FromPc, ListBackups, MapUser;                          // v1.8.0
    public string? SetupPc;                                               // v1.9.0
    public bool RenamePc, CreateUser, AdminGroup, ConfirmSystem;          // v1.9.0
    public bool RenameUser;                                               // v2.0.0
    public string? Steps, DevItems;                                                  // v1.6.0
    public string? RestoreDev, RestoreItems, Env, Existing;                          // v1.7.0
    public string[]? Drives, Categories, Items;

    public const string HelpText = """
        사용법: UsbBackup.exe [옵션]   (옵션 없이 실행하면 GUI)
          --init [E:]           백업 드라이브 등록 (생략 시 exe 가 있는 드라이브)
          --target E:           백업 드라이브 직접 지정
          --drives C,D          스캔할 드라이브 지정 (기본: 모든 고정 디스크)
          --folder 경로         저장 폴더 (예: PC_Backup\영업팀 또는 E:\백업\영업팀)
          --subfolder 이름      하위 폴더명 (기본 {PC}=PC이름, {USER}=사용자, none 이면 없음)
          --dry-run             복사 없이 미리보기
          --verify              백업 검증: 존재·크기·SHA-256 해시를 원본과 비교 (읽기 전용)
          --verify-quick        빠른 검증: 존재·크기만
          --name 이름           사원 이름 (폴더명 토큰 {NAME})
          --nas 경로            NAS 경로 (Z:\회사백업 또는 \\NAS\공유). 아이디·비밀번호는 저장하지 않음
          --upload              백업 없이 스테이징 → NAS 업로드만
          --mode nas|staging    nas = NAS 로 직접 백업 / staging = USB 1차 백업(기본)
          --hash                크기 같고 시간만 다르면 SHA-256 으로 재확인
          --include-removable   이동식 디스크도 스캔
          --no-defender         Defender 임시 예외 등록 안 함
          --yes                 종료 시 키 입력 대기 안 함 (작업 스케줄러용)
          --gui                 GUI 로 실행
          ── v1.5.0 ──
          --extra-items 목록    기타 항목: Bookmarks,Favorites,StickyNotes,Outlook,Programs,Certificates (none=끔)
          --restore [원본]      복원. 원본 = local(1차 백업, 기본) / nas(NAS 사원 폴더) / 폴더 경로
          --restore-to 폴더     복원 위치 (생략 시 원래 위치). 이미 있는 파일은 덮어쓰지 않음
          --categories 목록     복원할 분류 (예: excel,hangul)
          --from / --to 날짜    원본 수정일 기간 (예: 2026-01-01)
          --extras              기타설정 폴더도 복원 (--restore-to 지정 시)
          --scan-uncovered      백업 제외 파일 점검 (분류 밖 파일 용량 순위, CSV)
          --health [--no-speed] PC 상태 점검 (디스크 건강·용량·속도·최근 오류, HTML 보고서·기록 누적) (v2.1.0)
          --handover 자리명     NAS\인수인계\자리명 으로 복사 (원본 유지, 인증서 제외)
          --items 목록          인수인계 항목 (예: excel,기타설정\브라우저즐겨찾기, 생략 시 전부)
          --from-source 원본    인수인계 원본 nas(기본) / local
          ── v1.6.0 ──
          --steps 목록          실행 단계: backup,extras,devenv,scan,upload,verify (생략 시 설정에 저장된 체크 그대로)
          --dev-items 목록      개발자 환경 항목: Winget,VSCode,Git,PowerShell,Terminal,ToolLists,EnvVars,Ssh,DotEnv (none=끔)
          ── v1.7.0 ──
          --restore-dev [원본]  개발자 환경 복원. 원본 = local(1차 백업, 기본) / nas / 폴더 (nas 면 .ssh·.env 복원 불가)
          --restore-items 목록  VSCode,Git,PowerShell,Terminal,EnvVars,WingetImport,VSCodeExtensions,Ssh,DotEnv
                                (WingetImport=프로그램 재설치, VSCodeExtensions=확장 설치: 적어야만 실행)
          --env 이름목록        적용할 환경변수 이름 (EnvVars 를 골랐을 때, 적은 것만 적용)
          --existing 방식       기존 파일: skip(건너뜀, 기본) / backup(.bak_날짜 보관 후 교체)
          --dry-run             미리보기: 대상 목록과 실행될 명령만 표시
          ── v1.8.0 (PC 이름·사용자 이름이 바뀐 새 PC) ──
          --list-backups [원본] 백업 안 PC 이름 폴더 목록 (local 기본 / nas / 폴더)
          --from-pc PC이름      --restore / --restore-dev / --handover 원본을 그 PC 의 백업으로
          --map-user 값         옛 사용자 경로 → 현재 사용자: auto(백업에서 찾기) / C:\Users\옛사용자 / off(기본)
                                --restore 는 원래 위치 복원일 때만, --restore-dev 는 설정 파일·.env 위치·환경변수 값
          ── v1.9.0 (윈도우 재설치 후 백업된 사용자로 되살리기) ──
          --setup-pc [원본]     백업의 PC·사용자 정보대로 시스템 설정 (관리자 권한, --from-pc 로 백업 선택)
          --rename-pc           PC 이름을 백업 때 이름으로 (재부팅 후 적용)
          --create-user         백업 때 로그인 이름으로 로컬 계정 만들기 (임시 비밀번호 입력, 첫 로그인 때 변경)
          --rename-user         (v2.0.0) 지금 로컬 계정 이름을 백업 때 이름으로 바꾸기 (비밀번호·사용자 폴더 그대로)
          --admin-group         만든 계정을 관리자 그룹에도 추가
          --confirm-system      확인 질문 없이 실행 (기본은 Y 입력 필요)
          --dry-run             계획과 되돌리기 방법만 표시
        """;

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i].ToLowerInvariant();
            // 다음 인자가 드라이브 문자(E: 또는 E:\)인지
            string? NextDrive() =>
                i + 1 < args.Length && args[i + 1].Length is >= 2 and <= 3 && args[i + 1][1] == ':'
                    ? NormalizeDrive(args[++i]) : null;

            switch (a)
            {
                case "--help" or "-h" or "/?": o.Help = true; break;
                case "--init": o.Init = true; o.InitDrive = NextDrive(); break;
                case "--target": o.Target = NextDrive(); break;
                case "--drives":
                    // "C,D" / "C:,D:" / "C D" 모두 허용
                    if (i + 1 < args.Length)
                        o.Drives = args[++i].Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
                                            .Select(s => s.Trim().Substring(0, 1).ToUpperInvariant()).ToArray();
                    break;
                case "--folder": if (i + 1 < args.Length) o.Folder = args[++i]; break;
                case "--subfolder": if (i + 1 < args.Length) o.SubFolder = args[++i]; break;
                case "--dry-run": o.DryRun = true; break;
                case "--verify": o.Verify = true; break;
                case "--upload": o.Upload = true; break;
                case "--name": if (i + 1 < args.Length) o.Name = args[++i]; break;
                case "--nas": if (i + 1 < args.Length) o.Nas = args[++i]; break;
                case "--mode": if (i + 1 < args.Length) o.Mode = args[++i]; break;
                case "--verify-quick": o.Verify = true; o.VerifyQuick = true; break;
                case "--hash": o.Hash = true; break;
                case "--include-removable": o.IncludeRemovable = true; break;
                case "--no-defender": o.NoDefender = true; break;
                case "--yes" or "-y": o.NoPause = true; break;
                case "--gui": o.Gui = true; break;
                case "--scan-uncovered": o.ScanUncovered = true; break;
                case "--health": o.Health = true; break;
                case "--no-speed": o.NoSpeed = true; break;
                case "--extras": o.Extras = true; break;
                case "--restore":
                    // 다음 인자가 옵션이 아니면 원본 지정 (local / nas / 폴더)
                    o.Restore = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "local";
                    break;
                case "--restore-to": if (i + 1 < args.Length) o.RestoreTo = args[++i].Trim('"'); break;
                case "--from": if (i + 1 < args.Length) o.From = args[++i]; break;
                case "--to": if (i + 1 < args.Length) o.To = args[++i]; break;
                case "--handover": if (i + 1 < args.Length) o.Handover = args[++i]; break;
                case "--from-source": if (i + 1 < args.Length) o.FromSource = args[++i]; break;
                case "--extra-items": if (i + 1 < args.Length) o.ExtraItems = args[++i]; break;
                case "--steps": if (i + 1 < args.Length) o.Steps = args[++i]; break;
                case "--restore-dev":
                    o.RestoreDev = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "local";
                    break;
                case "--list-backups":
                    o.ListBackups = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "local";
                    break;
                case "--setup-pc":
                    o.SetupPc = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "local";
                    break;
                case "--rename-pc": o.RenamePc = true; break;
                case "--create-user": o.CreateUser = true; break;
                case "--rename-user": o.RenameUser = true; break;
                case "--admin-group": o.AdminGroup = true; break;
                case "--confirm-system": o.ConfirmSystem = true; break;
                case "--from-pc": if (i + 1 < args.Length) o.FromPc = args[++i]; break;
                case "--map-user": if (i + 1 < args.Length) o.MapUser = args[++i]; break;
                case "--restore-items": if (i + 1 < args.Length) o.RestoreItems = args[++i]; break;
                case "--env": if (i + 1 < args.Length) o.Env = args[++i]; break;
                case "--existing": if (i + 1 < args.Length) o.Existing = args[++i]; break;
                case "--dev-items": if (i + 1 < args.Length) o.DevItems = args[++i]; break;
                case "--categories":
                    if (i + 1 < args.Length) o.Categories = args[++i].Split([',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
                    break;
                case "--items":
                    if (i + 1 < args.Length) o.Items = args[++i].Split([',', ';'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToArray();
                    break;
                default: Console.WriteLine($"알 수 없는 옵션 무시: {args[i]}"); break;
            }
        }
        return o;
    }

    /// <summary>
    /// --setup-pc: 고른 백업의 pc_identity.json 대로 PC 이름 바꾸기·로컬 계정 만들기.
    /// 시스템 변경이라 --dry-run 이 아니면 계획·되돌리기를 보여 주고 'Y' 입력(또는 --confirm-system)을 받아야 실행.
    /// 비밀번호는 화면에 표시하지 않고 입력받으며 저장·기록하지 않음
    /// </summary>
    internal static int RunSetupPc(BackupConfig cfg, CliOptions opt)
    {
        var root = ToolSessions.ResolveSourceRoot(cfg, opt.SetupPc!, opt.Target, Console.WriteLine, opt.FromPc);
        if (root is null) return 2;
        var id = PcIdentity.Load(root);
        if (id is null) { Console.WriteLine($"[오류] 이 백업에는 사용자 정보({PcIdentity.FileName})가 없습니다 (v1.9.0 이상으로 백업해야 저장됨): {root}"); return 2; }
        if (!opt.RenamePc && !opt.CreateUser && !opt.RenameUser) { Console.WriteLine("[오류] --rename-pc, --create-user, --rename-user 중 하나 이상을 적으세요."); return 3; }
        if (opt.CreateUser && opt.RenameUser) { Console.WriteLine("[오류] --create-user 와 --rename-user 는 함께 쓸 수 없습니다."); return 3; }
        var o = new PcSetupOptions { RenamePc = opt.RenamePc, CreateUser = opt.CreateUser, RenameCurrentUser = opt.RenameUser, AddToAdmins = opt.AdminGroup, DryRun = opt.DryRun };
        var plan = PcSetup.Plan(id, o, Environment.MachineName, SystemGuard.IsAdministrator(), Environment.UserName);
        Console.WriteLine($"백업 사용자: {id.Summary}  (백업 {id.BackupTime:yyyy-MM-dd HH:mm})");
        foreach (var a in plan)
            Console.WriteLine(a.WillRun ? $"  · {a.Title}\n      되돌리기: {a.Undo}" : $"  · (건너뜀) {a.Title}: {a.SkipReason}");
        string? pw = null;
        if (!opt.DryRun && plan.Any(a => a.WillRun))
        {
            if (!opt.ConfirmSystem)
            {
                Console.Write("이 PC 의 시스템 설정을 바꿉니다. 계속하려면 Y 를 입력하세요: ");
                if (!string.Equals(Console.ReadLine()?.Trim(), "Y", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine("취소했습니다."); return 4; }
            }
            if (plan.Any(a => a.Kind == "CreateUser" && a.WillRun))
            {
                pw = ReadPassword("임시 비밀번호: ");
                if (pw != ReadPassword("한 번 더: ")) { Console.WriteLine("[오류] 두 비밀번호가 다릅니다."); return 3; }
                if (pw.Length < 4) { Console.WriteLine("[오류] 임시 비밀번호는 4자 이상."); return 3; }
            }
        }
        return ToolSessions.SetupPc(id, root, o, pw, Console.WriteLine, out _);
    }

    /// <summary>비밀번호 입력 (화면에 * 로 표시, 저장 안 함)</summary>
    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) { sb.Length--; Console.Write("\b \b"); } continue; }
            if (!char.IsControl(k.KeyChar)) { sb.Append(k.KeyChar); Console.Write('*'); }
        }
        Console.WriteLine();
        return sb.ToString();
    }

    private static string NormalizeDrive(string s) => char.ToUpperInvariant(s[0]) + ":\\";
}
