using System.Text;
using UsbBackup.Engine;
using UsbBackup.Platform;

namespace UsbBackup.App;

/// <summary>한 번의 실행 요청 (CLI 인자 또는 GUI 선택값으로 채움)</summary>
public sealed class SessionRequest
{
    /// <summary>백업 드라이브 직접 지정 (예: "E:\"). null 이면 자동 인식. NAS 직접 모드에서는 무시</summary>
    public string? TargetRoot { get; init; }

    /// <summary>true 면 복사하지 않고 계획만 보여 줌</summary>
    public bool DryRun { get; init; }

    /// <summary>true 면 백업 대신 검증 실행 (v1.3)</summary>
    public bool Verify { get; init; }

    /// <summary>검증 시 SHA-256 해시까지 비교할지 (false 면 존재·크기만 빠르게)</summary>
    public bool VerifyHash { get; init; } = true;

    /// <summary>true 면 백업 없이 스테이징 → NAS 업로드만 실행 (v1.4, Staging 모드 전용)</summary>
    public bool UploadOnly { get; init; }

    /// <summary>실행 단계 직접 지정 (CLI --steps). null 이면 설정(RunSteps) 사용 (v1.6.0)</summary>
    public string[]? StepsOverride { get; init; }

    /// <summary>단계 상태 변경 알림 (화면 단계 표시용)</summary>
    public Action<StepUpdate>? OnStep { get; init; }

    /// <summary>(v2.1.0) PC 점검 단계에서 속도 측정을 건너뜀 (예약 실행: USB 에 매번 임시 파일을 쓰지 않도록)</summary>
    public bool NoSpeedTest { get; init; }

    /// <summary>미리보기에서 로그에 출력할 최대 건수</summary>
    public int DryRunListLimit { get; init; } = 50;
}

/// <summary>화면에 보여 줄 진행 상황 (GUI 진행률 바·건수 표시용)</summary>
public sealed record SessionProgress(
    string Phase,          // "스캔" / "복사" / "검증" / "업로드" / "해시" / "완료"
    string Message,        // 현재 상태 한 줄(현재 파일 등)
    int Done, int Total,   // 진행 건수
    int Copied, int Updated, int Skipped, int Failed);

/// <summary>실행 결과</summary>
public sealed class SessionOutcome
{
    /// <summary>0 성공 / 1 일부 실패 / 2 백업 대상·NAS 없음 / 3 쓰기 불가·공간 부족·설정 오류 / 4 취소 / 5 이미 실행 중</summary>
    public int ExitCode { get; set; }
    public BackupPlan? Plan { get; set; }
    public BackupResult? Result { get; set; }
    public VerifySummary? Verify { get; set; }
    public UploadResult? Upload { get; set; }
    public ExtraResult? Extras { get; set; }
    public ExtraResult? DevEnv { get; set; }
    /// <summary>(v2.1.0) PC 상태 점검 결과와 보고서 경로</summary>
    public HealthReport? Health { get; set; }
    public string? HealthHtml { get; set; }
    /// <summary>단계별 최종 상태 (v1.6.0)</summary>
    public Dictionary<string, (StepState State, string Note)> Steps { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? LogPath { get; set; }
}

/// <summary>
/// 실행 흐름(오케스트레이션). CLI 와 WPF 가 똑같이 Run() 하나만 호출합니다.
///
/// [Staging 모드 — 기본]  USB/외장(E:)\저장폴더\하위폴더 에 분류 백업
///      → 사원이 직접 정리(불필요 파일 삭제) → [NAS 업로드] 또는 백업 후 자동 업로드
/// [Nas 모드]            NAS\사원이름 에 바로 증분 백업 (삭제보관함 없음, manifest 해시 기록)
///
/// 공통 순서: 저장 위치 확인 → 쓰기 점검 → 백신 점검/Defender 임시 예외 → 스캔(증분)
///           → 용량 점검 → 복사 → (finally) Defender 예외 제거·절전 설정 복구
///
/// ※ 동기 메서드. GUI 에서는 전용 스레드(LongRunning)에서 호출 — 절전 방지가 스레드 단위이기 때문.
/// </summary>
public static class BackupSession
{
    /// <summary>
    /// 동시 실행 방지용 이름 있는 뮤텍스. 예약 실행과 GUI 실행이 겹치면 같은 인덱스를 동시에 고쳐
    /// 기록이 깨질 수 있으므로, 한 PC 에서 백업·업로드는 한 번에 하나만 실행합니다. (검증은 읽기 전용이라 예외)
    /// </summary>
    private const string RunMutexName = @"Global\UsbBackup_Run_v1";

    public static SessionOutcome Run(BackupConfig cfg, SessionRequest req, Action<string> uiLog,
                                     Action<SessionProgress>? progress, CancellationToken ct)
    {
        if (req.Verify) return RunCore(cfg, req, uiLog, progress, ct);
        SessionOutcome? outcome = null;
        int code = WithRunLock(uiLog, () => { outcome = RunCore(cfg, req, uiLog, progress, ct); return outcome.ExitCode; });
        return outcome ?? new SessionOutcome { ExitCode = code };
    }

    /// <summary>
    /// 동시 실행 잠금 안에서 작업 실행 (백업·업로드·복원·인수인계 공용). 다른 작업이 실행 중이면 5 반환.
    /// </summary>
    public static int WithRunLock(Action<string> log, Func<int> work)
    {
        Mutex? mutex = null;
        bool owned = false;
        try
        {
            try
            {
                mutex = new Mutex(false, RunMutexName);
                try { owned = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; } // 이전 실행이 비정상 종료 → 넘겨받음
            }
            catch (Exception ex) { log($"[주의] 동시 실행 검사 실패, 계속 진행: {ex.Message}"); owned = true; }

            if (!owned)
            {
                log("[오류] 다른 백업·업로드·복원 작업이 이미 실행 중입니다 (예약 실행 또는 다른 창). 끝난 뒤 다시 실행하세요.");
                return 5;
            }
            return work();
        }
        finally
        {
            if (owned) { try { mutex?.ReleaseMutex(); } catch { } }
            mutex?.Dispose();
        }
    }

    private static SessionOutcome RunCore(BackupConfig cfg, SessionRequest req, Action<string> uiLog,
                                          Action<SessionProgress>? progress, CancellationToken ct)
    {
        var outcome = new SessionOutcome();
        StreamWriter? logFile = null;

        // 화면 + 로그 파일 동시 기록
        void Log(string msg)
        {
            uiLog(msg);
            try { logFile?.WriteLine($"[{DateTime.Now:HH:mm:ss}] {msg}"); } catch { /* USB 분리·NAS 끊김 */ }
        }

        var exeDir = AppPaths.ExeDir;
        bool isAdmin = SystemGuard.IsAdministrator();
        if (!isAdmin)
            Log("[주의] 관리자 권한이 아닙니다. 일부 폴더를 못 읽거나 Defender 예외 등록이 생략됩니다.");

        bool nasMode = string.Equals(cfg.BackupMode, "Nas", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(cfg.EmployeeName)) Log($"사원: {cfg.EmployeeName}   PC: {Environment.MachineName}");

        var nameErr = BackupConfig.ValidateEmployeeName(cfg.EmployeeName);
        if (nameErr is not null) { Log($"[오류] {nameErr}"); outcome.ExitCode = 3; return outcome; }

        // ── 1. 저장 위치 결정 ──
        DriveInfo? target = null;
        string baseDir, backupRoot;
        if (nasMode)
        {
            cfg.QuarantineEnabled = false; // NAS 는 영구 보관 불필요 → 삭제보관함 없이 바로 삭제
            if (!CheckNas(cfg, isAdmin, Log, out backupRoot)) { outcome.ExitCode = 2; return outcome; }
            if (!req.Verify && !NasSync.CheckPcOwnership(backupRoot, out var ownMsg))
            {
                foreach (var line in ownMsg.Split('\n')) Log("[오류] " + line);
                outcome.ExitCode = 3;
                return outcome;
            }
            baseDir = backupRoot;
            Log($"백업 방식: NAS 직접 백업  →  {backupRoot}");
        }
        else
        {
            target = TargetLocator.Find(cfg, req.TargetRoot, Log);
            if (target is null)
            {
                Log("[오류] 백업 드라이브를 찾지 못했습니다.");
                Log("  · 백업용 USB/외장하드를 '백업 드라이브로 등록'(--init) 하거나");
                Log($"  · 볼륨 라벨을 '{cfg.TargetVolumeLabel}' 로 바꾸거나, 드라이브를 직접 선택하세요.");
                outcome.ExitCode = 2;
                return outcome;
            }
            var folderErr = BackupConfig.ValidateFolderName(cfg.BackupFolderName, "저장 폴더")
                            ?? BackupConfig.ValidateFolderName(cfg.BackupSubFolder, "하위 폴더명");
            if (folderErr is null && cfg.BackupSubFolder.Contains("{NAME}", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(cfg.EmployeeName))
                folderErr = "하위 폴더명에 {NAME} 을 쓰려면 사원 이름을 먼저 입력하세요.";
            if (folderErr is not null) { Log($"[오류] {folderErr}"); outcome.ExitCode = 3; return outcome; }
            (baseDir, backupRoot) = cfg.ResolvePaths(target.RootDirectory.FullName);
            Log($"백업 드라이브: {target.Name} ({SafeLabel(target)})  →  {backupRoot}");
        }

        // ── 검증 모드: 쓰기 점검·Defender 예외 없이 읽기만 ──
        if (req.Verify) return RunVerify(cfg, backupRoot, req, Log, progress, ct, outcome);

        // ── 2. 쓰기 가능 여부 ──
        if (!SystemGuard.CanWrite(backupRoot, out var writeErr))
        {
            Log($"[오류] 저장 위치에 쓸 수 없습니다: {writeErr}");
            Log(nasMode ? "  NAS 공유 폴더의 쓰기 권한, 남은 용량, 연결 상태를 확인하세요."
                        : "  USB 쓰기 방지 스위치, 읽기 전용 USB 정책(보안 프로그램), 드라이브 오류를 확인하세요.");
            outcome.ExitCode = 3;
            return outcome;
        }

        var logDir = Path.Combine(backupRoot, "logs");
        Directory.CreateDirectory(logDir);
        var kind = req.UploadOnly ? "_upload" : req.DryRun ? "_preview" : "";
        outcome.LogPath = Path.Combine(logDir, $"backup_{DateTime.Now:yyyyMMdd_HHmmss}{kind}.log");
        logFile = new StreamWriter(outcome.LogPath, false, new UTF8Encoding(true)) { AutoFlush = true };

        // ── 업로드만 (Staging → NAS) ──
        if (req.UploadOnly)
        {
            try
            {
                if (nasMode) { Log("[안내] NAS 직접 백업 모드에서는 업로드가 필요 없습니다."); return outcome; }
                SystemGuard.PreventSleep(true);
                SystemGuard.LowerPriority();
                outcome.ExitCode = DoUpload(cfg, backupRoot, isAdmin, Log, progress, ct, outcome);
                return outcome;
            }
            catch (OperationCanceledException)
            {
                Log("업로드를 중지했습니다. 다시 실행하면 남은 파일부터 이어서 올립니다.");
                outcome.ExitCode = 4;
                return outcome;
            }
            catch (Exception ex)
            {
                // 파일 단위 오류는 NasSync 안에서 처리되므로 여기까지 오는 것은 NAS 폴더 자체 문제 등
                Log($"[오류] 업로드 중단: {ex.Message}");
                try { logFile.WriteLine(ex.ToString()); } catch { }
                outcome.ExitCode = 1;
                return outcome;
            }
            finally { SystemGuard.PreventSleep(false); logFile.Dispose(); }
        }

        var addedExclusions = new List<string>();
        // ── 실행 단계 (v1.6.0): 체크된 단계만 실행, 나머지는 '건너뜀' ──
        var steps = req.StepsOverride is not null
            ? new HashSet<string>(req.StepsOverride.Where(StepKeys.IsValid), StringComparer.OrdinalIgnoreCase)
            : cfg.EffectiveSteps();
        var stepState = new Dictionary<string, StepState>(StringComparer.OrdinalIgnoreCase);
        void Step(string key, StepState st, string note = "")
        {
            stepState[key] = st;
            outcome.Steps[key] = (st, note);
            req.OnStep?.Invoke(new StepUpdate(key, st, note));
            if (st != StepState.대기) Log($"[단계] {StepKeys.Label(key)}: {st}{(note.Length > 0 ? " — " + note : "")}");
        }
        foreach (var (key, _, _) in StepKeys.All)
            Step(key, steps.Contains(key) ? StepState.대기 : StepState.건너뜀, steps.Contains(key) ? "" : "체크 안 함");
        // 남은 '대기' 단계를 한꺼번에 건너뜀 처리 (앞 단계 실패·미리보기 등)
        void SkipRemaining(string why)
        {
            foreach (var (key, _, _) in StepKeys.All)
                if (stepState[key] == StepState.대기) Step(key, StepState.건너뜀, why);
        }
        if (steps.Count == 0)
        {
            Log("[안내] 체크된 실행 단계가 없습니다. 화면의 '실행 단계'에서 할 일을 체크하세요.");
            outcome.ExitCode = 0;
            logFile.Dispose();
            return outcome;
        }
        Log($"실행 단계: {string.Join(" → ", StepKeys.All.Where(a => steps.Contains(a.Key)).Select(a => a.Label))}");

        try
        {
            bool writesLocal = steps.Contains(StepKeys.Backup) || steps.Contains(StepKeys.Extras) || steps.Contains(StepKeys.DevEnv);

            // ── (v2.1.0) ⓪ PC 상태 점검: 결과는 보고서·기록으로 남기고, 문제가 있어도 백업은 계속 ──
            if (steps.Contains(StepKeys.Health))
            {
                Step(StepKeys.Health, StepState.진행);
                try
                {
                    var rep = ToolSessions.CheckHealth(cfg, target?.Name, !req.NoSpeedTest && !req.DryRun, Log, ct, out var html,
                                                       Path.Combine(backupRoot, "logs"));
                    outcome.Health = rep; outcome.HealthHtml = html;
                    Step(StepKeys.Health, StepState.완료, $"{rep.Level}{(rep.Findings.Count > 0 ? $" — 확인할 것 {rep.Findings.Count}개" : "")}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Step(StepKeys.Health, StepState.실패, ex.Message); Log("  점검이 실패해도 백업은 계속합니다."); }
            }

            // ── 3. 백신 점검 + Defender 임시 예외 (강제 중지 아님) — 복사가 있는 단계일 때만 ──
            if (writesLocal)
            {
                var avList = SystemGuard.GetInstalledAntivirus();
                if (avList.Count > 0) Log($"감지된 백신: {string.Join(", ", avList)}");
                var thirdParty = avList.Where(n => !n.Contains("Defender", StringComparison.OrdinalIgnoreCase)).ToList();
                var storeRoot = target?.RootDirectory.FullName ?? backupRoot;
                if (thirdParty.Count > 0)
                {
                    Log("[안내] 타사 백신은 외부 프로그램이 끌 수 없습니다. 차단되면 백신 설정에서 아래 경로를 예외(검사 제외)로 추가하세요.");
                    Log($"  - {exeDir}");
                    Log($"  - {storeRoot}");
                }
                if (cfg.AddDefenderExclusion && isAdmin && !req.DryRun)
                    addedExclusions = SystemGuard.AddDefenderExclusions([exeDir, storeRoot], Log);
            }

            // ── v1.9.0: PC·사용자 정보 저장 (새 PC 복원 때 '백업된 사용자 목록'에 씀, 비밀번호 등은 저장 안 함) ──
            if (writesLocal && !req.DryRun)
            {
                var ver = typeof(BackupSession).Assembly.GetName().Version?.ToString(3) ?? "";
                var ident = PcIdentity.Capture(cfg, SystemGuard.GetAccountType(), SystemGuard.IsAdminGroupMember(), ver);
                if (ident.TrySave(backupRoot, Log)) Log($"PC·사용자 정보 저장: {ident.Summary}");
            }

            SystemGuard.PreventSleep(true);
            SystemGuard.LowerPriority();

            // ── 4. 스캔 대상 (로컬 백업·제외 파일 점검 공용) ──
            var sources = TargetLocator.SourceDrives(cfg, target, exeDir);
            // NAS 가 드라이브 문자(Z:)로 연결돼 있고 고정/이동식 디스크로 보이는 경우 NAS 전체가 원본으로 스캔되지 않도록 제외
            var nasDrive = cfg.NasPath.Length >= 2 && cfg.NasPath[1] == ':' ? cfg.NasPath[..1].ToUpperInvariant() : null;
            if (nasDrive is not null && sources.RemoveAll(d => d.Name.StartsWith(nasDrive, StringComparison.OrdinalIgnoreCase)) > 0)
                Log($"  NAS 드라이브({nasDrive}:)는 원본 스캔에서 제외합니다.");

            int code = 0;

            // ══════ ① 로컬 백업 ══════
            if (steps.Contains(StepKeys.Backup))
            {
                Step(StepKeys.Backup, StepState.진행);
                if (sources.Count == 0)
                {
                    Log("[오류] 스캔할 드라이브가 없습니다.");
                    Step(StepKeys.Backup, StepState.실패, "스캔할 드라이브 없음");
                    SkipRemaining("앞 단계 실패");
                    outcome.ExitCode = 2;
                    return outcome;
                }
                var filter = new PathFilter(cfg);
                filter.AddExcludedRoot(baseDir); // 백업 폴더 자신은 절대 스캔하지 않음 (무한 복사 방지)
                filter.AddExcludedRoot(exeDir);
                Log($"스캔 대상 드라이브: {string.Join(", ", sources.Select(s => s.Name))}");
                if (cfg.EnabledCategories.Length > 0)
                    Log($"백업 분류: {string.Join(", ", cfg.EnabledCategories)}");

                var engine = new BackupEngine(cfg, filter, backupRoot, Log);
                Log($"기존 백업 인덱스: {engine.IndexedCount:N0}건 / 사용자 제외 목록: {engine.Exclusions.Count:N0}건");

                // 증분 계획
                var plan = engine.Plan(sources.Select(s => s.RootDirectory.FullName), ct,
                    msg => progress?.Invoke(new SessionProgress("스캔", msg, 0, 0, 0, 0, 0, 0)));
                outcome.Plan = plan;
                Log($"변경 없음(건너뜀) {plan.Unchanged:N0}건 / 사원 제외 {plan.UserExcluded:N0}건 / " +
                    $"복사 예정 {plan.Items.Count:N0}건 ({Fmt.Bytes(plan.TotalBytes)})");
                progress?.Invoke(new SessionProgress("스캔", "스캔 완료", 0, plan.Items.Count, 0, 0, plan.Unchanged, 0));

                // 용량 점검 (드라이브 문자일 때만. UNC 는 생략)
                var freeRoot = Path.GetPathRoot(backupRoot) ?? "";
                if (freeRoot.Length >= 2 && freeRoot[1] == ':')
                {
                    var di = new DriveInfo(freeRoot);
                    long need = plan.TotalBytes + cfg.FreeSpaceReserveMb * 1024 * 1024;
                    if (need > di.AvailableFreeSpace)
                    {
                        Log($"[오류] 공간 부족: 필요 {Fmt.Bytes(need)} / 여유 {Fmt.Bytes(di.AvailableFreeSpace)}");
                        Step(StepKeys.Backup, StepState.실패, "공간 부족");
                        SkipRemaining("앞 단계 실패");
                        outcome.ExitCode = 3;
                        return outcome;
                    }
                    // FAT32 USB 는 4GB 이상 파일을 저장할 수 없음 → 미리 알려 줌
                    string fs = "";
                    try { fs = di.DriveFormat; } catch { }
                    var big = plan.Items.Count(i => i.Source.Length >= 4L * 1024 * 1024 * 1024);
                    if (fs.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && big > 0)
                        Log($"[주의] 저장 드라이브가 FAT32 라서 4GB 이상 파일 {big}건은 복사할 수 없습니다. " +
                            "exFAT 또는 NTFS 로 포맷한 드라이브를 쓰세요(포맷하면 기존 데이터가 지워지니 먼저 옮기세요).");
                }
                else Log("  (UNC 경로라 남은 용량 사전 점검은 건너뜁니다)");

                if (req.DryRun)
                {
                    Log("[미리보기] 실제 복사는 하지 않습니다.");
                    foreach (var g in plan.Items.GroupBy(i => i.Category).OrderByDescending(g => g.Sum(i => i.Source.Length)))
                        Log($"  {g.Key,-10} {g.Count(),7:N0}건  {Fmt.Bytes(g.Sum(i => i.Source.Length))}");
                    foreach (var i in plan.Items.Take(req.DryRunListLimit))
                        Log($"  {(i.IsUpdate ? "변경" : "신규")} [{i.Category}] {i.Source.FullName}");
                    if (plan.Items.Count > req.DryRunListLimit)
                        Log($"  … 외 {plan.Items.Count - req.DryRunListLimit:N0}건");
                    Step(StepKeys.Backup, StepState.완료, $"미리보기: 복사 예정 {plan.Items.Count:N0}건");
                }
                else
                {
                    var started = DateTime.Now;
                    var result = engine.Execute(plan, ct, (done, total, file, r) =>
                        progress?.Invoke(new SessionProgress("복사", file, done, total,
                                                             r.Copied, r.Updated, plan.Unchanged, r.Failed + r.Locked)));
                    outcome.Result = result;

                    Log("──────────── 로컬 백업 결과 ────────────");
                    Log($"신규 {result.Copied:N0} / 변경 {result.Updated:N0} / 건너뜀 {plan.Unchanged:N0} / 사원 제외 {plan.UserExcluded:N0} / " +
                        $"잠김 {result.Locked:N0} / 실패 {result.Failed:N0} / " +
                        (nasMode ? $"원본삭제 반영 {result.Quarantined:N0}"
                                 : $"삭제보관함 이동 {result.Quarantined:N0} / 보관기간 만료 정리 {result.Purged:N0}"));
                    if (result.SmartRemoved > 0)
                        Log($"불필요 파일 정리 {result.SmartRemoved:N0}건 " +
                            (nasMode ? "(백업에서 삭제)" : $"→ {BackupEngine.QuarantineFolder} (보관 기간 안에 되살릴 수 있음)"));
                    if (result.ProgramRemoved > 0)
                        Log($"프로그램 폴더 파일 정리 {result.ProgramRemoved:N0}건 " +
                            (nasMode ? "(백업에서 삭제)" : $"→ {BackupEngine.QuarantineFolder} (보관 기간 안에 되살릴 수 있음)"));
                    Log($"복사량 {Fmt.Bytes(result.CopiedBytes)}, 소요 {(DateTime.Now - started):hh\\:mm\\:ss}");
                    Log($"인덱스: {Path.Combine(backupRoot, BackupEngine.IndexFileName)}");
                    if (result.Locked > 0)
                        Log("[안내] 잠김 파일은 다른 프로그램이 열어 둔 파일입니다. 프로그램을 닫고 다시 실행하면 그 파일만 복사됩니다.");

                    if (result.AbortedByFailures)
                    {
                        // 저장 위치 연결이 끊겨 중단 → 다음 단계(업로드 등)는 하지 않음
                        Step(StepKeys.Backup, StepState.실패, "저장 위치 연결 끊김으로 중단");
                        SkipRemaining("앞 단계 실패(저장 위치 연결 끊김)");
                        Log($"로그: {outcome.LogPath}");
                        outcome.ExitCode = 1;
                        return outcome;
                    }
                    int bcode = result.Failed + result.Locked > 0 ? 1 : 0;

                    // NAS 직접 모드: manifest 해시 기록 + 원본과 비교 검증 (로컬 백업 단계의 일부)
                    if (nasMode)
                    {
                        Log("NAS manifest 갱신·검증 중 (새로 복사된 파일만 해시 계산)…");
                        var manifest = NasManifest.Load(backupRoot);
                        var (hashed, bad) = manifest.Refresh(backupRoot, engine.Index, cfg.VerifyAfterUpload, Log, ct,
                            (d, t, f) => progress?.Invoke(new SessionProgress("해시", f, d, t, result.Copied, result.Updated, plan.Unchanged, 0)));
                        manifest.Save();
                        Log($"manifest: 해시 기록 {hashed:N0}건, 검증 실패 {bad:N0}건");
                        if (bad > 0) bcode = 1;
                    }
                    code = Math.Max(code, bcode);
                    Step(StepKeys.Backup, result.Failed > 0 ? StepState.실패 : StepState.완료,
                         $"신규 {result.Copied:N0} / 변경 {result.Updated:N0} / 실패 {result.Failed:N0} / 잠김 {result.Locked:N0}");
                }
            }

            // ══════ ② 기타 항목 ══════
            if (steps.Contains(StepKeys.Extras))
            {
                ct.ThrowIfCancellationRequested();
                Step(StepKeys.Extras, StepState.진행);
                if (cfg.ExtraItems.Length == 0) Step(StepKeys.Extras, StepState.건너뜀, "6-1 영역에서 고른 항목 없음");
                else if (req.DryRun)
                {
                    var extras = ExtraBackup.Discover(cfg.ExtraItems.Where(k => !(nasMode && k.Equals(ExtraBackup.CertificatesKey, StringComparison.OrdinalIgnoreCase))),
                                                      UserDirs.Current());
                    foreach (var g in extras.GroupBy(x => x.Item))
                        Log($"  기타 항목 [{ExtraBackup.Find(g.Key)?.Label}] {g.Count():N0}개 파일 → {ExtraBackup.FolderName}\\");
                    if (cfg.ExtraItems.Contains("Programs", StringComparer.OrdinalIgnoreCase))
                        Log("  기타 항목 [설치된 프로그램 목록] 실행 시 CSV 로 저장");
                    Step(StepKeys.Extras, StepState.완료, $"미리보기: {extras.Count:N0}개 파일");
                }
                else
                {
                    progress?.Invoke(new SessionProgress("기타", "기타 항목", 0, 0, 0, 0, 0, 0));
                    var ex = ExtraBackup.Run(cfg, backupRoot, UserDirs.Current(), nasMode, Log, ct);
                    outcome.Extras = ex;
                    Log($"기타 항목: 복사 {ex.Copied:N0} / 그대로 {ex.Unchanged:N0} / 잠김 {ex.Locked:N0} / 실패 {ex.Failed:N0}  → {Path.Combine(backupRoot, ExtraBackup.FolderName)}");
                    if (ex.Locked > 0) Log("[안내] 잠긴 기타 항목은 대부분 Outlook·브라우저가 켜져 있어서입니다. 닫고 다시 실행하면 복사됩니다.");
                    // 잠김(Outlook·브라우저 실행 중)은 흔한 일이라 경고만, 실제 실패만 '일부 실패'로
                    if (ex.Failed > 0) code = Math.Max(code, 1);
                    Step(StepKeys.Extras, ex.Failed > 0 ? StepState.실패 : StepState.완료,
                         $"복사 {ex.Copied:N0} / 그대로 {ex.Unchanged:N0} / 잠김 {ex.Locked:N0} / 실패 {ex.Failed:N0}");
                }
            }

            // ══════ ③ 개발자 환경 ══════
            if (steps.Contains(StepKeys.DevEnv))
            {
                ct.ThrowIfCancellationRequested();
                Step(StepKeys.DevEnv, StepState.진행);
                if (cfg.DevItems.Length == 0) Step(StepKeys.DevEnv, StepState.건너뜀, "6-2 영역에서 고른 항목 없음");
                else if (req.DryRun)
                {
                    Log($"  개발자 환경: {string.Join(", ", cfg.DevItems.Select(k => DevEnvBackup.Find(k)?.Label ?? k))} → {ExtraBackup.FolderName}\\{DevEnvBackup.FolderName}\\");
                    Step(StepKeys.DevEnv, StepState.완료, "미리보기: 실행 시 수집");
                }
                else
                {
                    progress?.Invoke(new SessionProgress("개발환경", "개발자 환경", 0, 0, 0, 0, 0, 0));
                    var dv = DevEnvBackup.Run(cfg, backupRoot, UserDirs.Current(), nasMode, Log, ct);
                    outcome.DevEnv = dv;
                    Log($"개발자 환경: 복사 {dv.Copied:N0} / 그대로 {dv.Unchanged:N0} / 잠김 {dv.Locked:N0} / 실패 {dv.Failed:N0}  → {Path.Combine(backupRoot, ExtraBackup.FolderName, DevEnvBackup.FolderName)}");
                    if (dv.Failed > 0) code = Math.Max(code, 1);
                    Step(StepKeys.DevEnv, dv.Failed > 0 ? StepState.실패 : StepState.완료,
                         $"복사 {dv.Copied:N0} / 그대로 {dv.Unchanged:N0} / 실패 {dv.Failed:N0}");
                }
            }

            // ══════ ④ 제외 파일 점검 (읽기 전용) ══════
            if (steps.Contains(StepKeys.Scan))
            {
                ct.ThrowIfCancellationRequested();
                Step(StepKeys.Scan, StepState.진행);
                if (sources.Count == 0) Step(StepKeys.Scan, StepState.실패, "점검할 드라이브 없음");
                else
                {
                    progress?.Invoke(new SessionProgress("스캔", "제외 파일 점검 중", 0, 0, 0, 0, 0, 0));
                    var rep = UncoveredScanner.Scan(cfg, sources.Select(s => s.RootDirectory.FullName), [baseDir, exeDir], ct,
                        msg => progress?.Invoke(new SessionProgress("스캔", msg, 0, 0, 0, 0, 0, 0)));
                    var csv = UncoveredScanner.SaveCsv(rep, logDir);
                    Log($"제외 파일 점검: 분류 밖 {rep.TotalFiles:N0}개 {Fmt.Bytes(rep.TotalBytes)} (설치·시스템 파일 {rep.BlockedFiles:N0}개 제외) → {csv}");
                    foreach (var e in rep.Extensions.Where(x => !x.Blocked).Take(10))
                        Log($"  {e.Ext,-10} {e.Count,7:N0}개 {Fmt.Bytes(e.Bytes),10}  예: {e.SampleFolder}");
                    Step(StepKeys.Scan, StepState.완료, $"분류 밖 {rep.TotalFiles:N0}개 {Fmt.Bytes(rep.TotalBytes)} — 보고서 저장");
                }
            }

            // ══════ ⑤ NAS 업로드 ══════
            if (steps.Contains(StepKeys.Upload))
            {
                ct.ThrowIfCancellationRequested();
                if (nasMode) Step(StepKeys.Upload, StepState.건너뜀, "NAS 직접 백업 모드라 올릴 필요 없음");
                else if (req.DryRun) Step(StepKeys.Upload, StepState.건너뜀, "미리보기");
                else if (string.IsNullOrWhiteSpace(cfg.NasPath))
                {
                    Log("[오류] NAS 업로드 단계가 체크되어 있지만 NAS 경로가 비어 있습니다.");
                    Step(StepKeys.Upload, StepState.실패, "NAS 경로 없음");
                    code = Math.Max(code, 1);
                }
                else
                {
                    Step(StepKeys.Upload, StepState.진행);
                    var ucode = DoUpload(cfg, backupRoot, isAdmin, Log, progress, ct, outcome);
                    code = Math.Max(code, ucode == 0 ? 0 : 1);
                    var u = outcome.Upload;
                    Step(StepKeys.Upload, ucode == 0 ? StepState.완료 : StepState.실패,
                         u is null ? $"종료 코드 {ucode}" : $"업로드 {u.Uploaded:N0} / 이미 있음 {u.AlreadyThere:N0} / 실패 {u.Failed:N0}");
                }
            }

            // ══════ ⑥ 검증 (읽기 전용) ══════
            if (steps.Contains(StepKeys.Verify))
            {
                ct.ThrowIfCancellationRequested();
                if (req.DryRun) Step(StepKeys.Verify, StepState.건너뜀, "미리보기");
                else
                {
                    Step(StepKeys.Verify, StepState.진행);
                    var vo = new SessionOutcome();
                    RunVerify(cfg, backupRoot, new SessionRequest { Verify = true, VerifyHash = cfg.VerifyStepHash }, Log, progress, ct, vo,
                              manageSleep: false);
                    outcome.Verify = vo.Verify;
                    code = Math.Max(code, vo.ExitCode == 4 ? 4 : vo.ExitCode == 0 ? 0 : 1);
                    Step(StepKeys.Verify, vo.ExitCode == 0 ? StepState.완료 : StepState.실패,
                         vo.Verify is null ? "백업 기록 없음" : $"일치 {vo.Verify.Matched:N0} / 문제 {vo.Verify.Problems:N0}");
                }
            }

            Log($"로그: {outcome.LogPath}");
            outcome.ExitCode = code;
            return outcome;
        }
        catch (OperationCanceledException)
        {
            Log("사용자 취소로 중단했습니다. 지금까지 복사한 내역은 인덱스에 저장되었습니다.");
            foreach (var (key, _, _) in StepKeys.All)
                if (stepState[key] is StepState.진행) Step(key, StepState.실패, "사용자 중지");
            SkipRemaining("사용자 중지");
            outcome.ExitCode = 4;
            return outcome;
        }
        catch (Exception ex)
        {
            Log($"[치명적 오류] {ex.Message}");
            logFile?.WriteLine(ex.ToString());
            foreach (var (key, _, _) in StepKeys.All)
                if (stepState[key] is StepState.진행) Step(key, StepState.실패, ex.Message);
            SkipRemaining("앞 단계 오류");
            outcome.ExitCode = 1;
            return outcome;
        }
        finally
        {
            // 어떤 경우든 보안 설정·절전 설정 원상복구
            SystemGuard.RemoveDefenderExclusions(addedExclusions, Log);
            SystemGuard.PreventSleep(false);
            logFile?.Dispose();
        }
    }

    /// <summary>NAS 설정 검사 + 접속 확인 + 사원 폴더 경로 계산</summary>
    private static bool CheckNas(BackupConfig cfg, bool isAdmin, Action<string> log, out string nasRoot)
    {
        nasRoot = "";
        var err = cfg.ValidateNas();
        if (err is not null) { log($"[오류] {err}"); return false; }
        if (!NasSync.IsReachable(cfg.NasPath, isAdmin, out var msg))
        {
            foreach (var line in msg.Split('\n')) log("[NAS] " + line.TrimEnd());
            return false;
        }
        nasRoot = cfg.ResolveNasRoot();
        return true;
    }

    /// <summary>스테이징 → NAS 업로드 (수동 버튼, --upload, 백업 후 자동 업로드 공용)</summary>
    private static int DoUpload(BackupConfig cfg, string stagingRoot, bool isAdmin, Action<string> log,
                                Action<SessionProgress>? progress, CancellationToken ct, SessionOutcome outcome)
    {
        if (!CheckNas(cfg, isAdmin, log, out var nasRoot)) return 2;
        if (!NasSync.CheckPcOwnership(nasRoot, out var ownMsg))
        {
            foreach (var line in ownMsg.Split('\n')) log("[오류] " + line);
            return 3;
        }
        if (!SystemGuard.CanWrite(nasRoot, out var werr))
        {
            log($"[오류] NAS 폴더에 쓸 수 없습니다: {werr}");
            return 3;
        }
        if (!File.Exists(Path.Combine(stagingRoot, BackupEngine.IndexFileName)))
        {
            log($"[오류] 업로드할 백업 기록이 없습니다: {stagingRoot}  (먼저 백업을 실행하세요)");
            return 2;
        }

        log($"NAS 업로드: {stagingRoot}  →  {nasRoot}");
        var staging = new BackupEngine(cfg, new PathFilter(cfg), stagingRoot, log);
        var started = DateTime.Now;
        // 진행 표시: Copied=업로드, Updated=NAS삭제반영, Skipped=이미있음, Failed=실패+잠김+검증실패
        var r = NasSync.Upload(cfg, staging, nasRoot, log, ct, (d, t, f, u) =>
            progress?.Invoke(new SessionProgress("업로드", f, d, t, u.Uploaded, u.NasDeleted, u.AlreadyThere,
                                                 u.Failed + u.Locked + u.VerifyFailed)));
        outcome.Upload = r;

        log("──────────── 업로드 결과 ────────────");
        log($"업로드 {r.Uploaded:N0} / 이미 있음 {r.AlreadyThere:N0} / NAS 삭제 반영 {r.NasDeleted:N0} / " +
            $"새로 제외 {r.NewlyExcluded:N0} (누적 {r.ExcludedTotal:N0}) / 실패 {r.Failed:N0} / 잠김 {r.Locked:N0} / " +
            $"검증 실패 {r.VerifyFailed:N0} / 충돌 {r.Conflicts:N0}");
        log($"업로드량 {Fmt.Bytes(r.UploadedBytes)}, 소요 {(DateTime.Now - started):hh\\:mm\\:ss}");
        log($"NAS 기록: {Path.Combine(nasRoot, NasManifest.FileName)}, {Path.Combine(nasRoot, NasSync.UploadLogName)}");
        foreach (var f in r.FailedFiles.Take(20)) log($"  실패 파일: {f}");
        if (r.FailedFiles.Count > 20) log($"  … 외 {r.FailedFiles.Count - 20:N0}건 (로그 위쪽 [업로드 실패] 줄 참고)");
        if (r.Failed + r.VerifyFailed > 0)
            log("[안내] 실패 파일은 [NAS 업로드]를 다시 누르면 남은 것만 이어서 올립니다.");
        progress?.Invoke(new SessionProgress("업로드완료", "업로드 완료", 1, 1, r.Uploaded, r.NasDeleted, r.AlreadyThere,
                                             r.Failed + r.Locked + r.VerifyFailed));
        return r.Failed + r.Locked + r.VerifyFailed + r.Conflicts > 0 || r.AbortedByFailures ? 1 : 0;
    }

    /// <summary>검증 실행: backup_index.csv 기준 존재·크기·해시 비교, 보고서 CSV 저장. 읽기 전용</summary>
    private static SessionOutcome RunVerify(BackupConfig cfg, string backupRoot, SessionRequest req, Action<string> log,
                                            Action<SessionProgress>? progress, CancellationToken ct, SessionOutcome outcome,
                                            bool manageSleep = true)
    {
        if (!File.Exists(Path.Combine(backupRoot, BackupEngine.IndexFileName)))
        {
            log($"[오류] 검증할 백업 기록(backup_index.csv)이 없습니다: {backupRoot}");
            log("  저장 위치·폴더명·사원 이름이 백업할 때와 같은지 확인하세요.");
            outcome.ExitCode = 2;
            return outcome;
        }

        if (manageSleep) { SystemGuard.PreventSleep(true); SystemGuard.LowerPriority(); }
        try
        {
            log($"검증 시작 ({(req.VerifyHash ? "해시 비교: 정확, 시간이 걸림" : "빠른 검증: 존재·크기만")}) : {backupRoot}");
            var started = DateTime.Now;
            var verifier = new BackupVerifier(backupRoot, log, cfg.RememberUserDeletes);
            // 진행 표시: Copied=일치, Updated=정상사유, Skipped=참고, Failed=문제 로 재사용
            var sum = verifier.Run(req.VerifyHash, ct, (done, total, file, s) =>
                progress?.Invoke(new SessionProgress("검증", file, done, total, s.Matched, s.NormalChanges, s.Infos, s.Problems)));
            outcome.Verify = sum;
            var report = BackupVerifier.SaveReport(sum, Path.Combine(backupRoot, "logs"), req.VerifyHash);
            progress?.Invoke(new SessionProgress("검증완료", "검증 완료", sum.Total, sum.Total, sum.Matched, sum.NormalChanges, sum.Infos, sum.Problems));

            log("──────────── 검증 결과 ────────────");
            log($"전체 {sum.Total:N0} / 일치 {sum.Matched:N0} / 정상사유(원본 변경·삭제, 사원 정리) {sum.NormalChanges:N0} / 문제 {sum.Problems:N0} / 참고 {sum.Infos:N0}");
            foreach (var g in sum.Rows.GroupBy(r => (r.Level, r.Status)).OrderBy(g => g.Key.Level))
                log($"  [{g.Key.Level}] {g.Key.Status}: {g.Count():N0}건");
            foreach (var r in sum.Rows.Where(r => r.Level == VerifyLevel.문제).Take(30))
                log($"  문제: {r.Status} {r.BackupRelPath} — {r.Note}");
            log($"소요 {(DateTime.Now - started):hh\\:mm\\:ss}, 해시 비교 {Fmt.Bytes(sum.HashedBytes)}");
            log($"보고서: {report}");
            log(sum.Problems == 0 ? "✔ 백업에 문제가 없습니다." :
                "[안내] 백업누락·크기불일치는 [백업 시작]을 다시 실행하면 자동으로 재복사됩니다. " +
                "내용불일치는 보고서의 해당 백업 파일을 지운 뒤 백업하면 재복사되고, 임시파일잔존(.partial)은 지워도 됩니다.");
            outcome.LogPath = report;
            outcome.ExitCode = sum.Problems == 0 ? 0 : 1;
        }
        catch (OperationCanceledException) { log("검증을 중지했습니다."); outcome.ExitCode = 4; }
        finally { if (manageSleep) SystemGuard.PreventSleep(false); }
        return outcome;
    }

    private static string SafeLabel(DriveInfo d) { try { return d.VolumeLabel; } catch { return ""; } }
}

/// <summary>경로 상수 모음</summary>
public static class AppPaths
{
    /// <summary>실행 파일이 있는 폴더 (단일 exe 여도 실제 exe 위치)</summary>
    public static string ExeDir => Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

    /// <summary>exe 옆 설정 파일 경로</summary>
    public static string ConfigPath => Path.Combine(ExeDir, "backup.config.json");
}

/// <summary>표시용 포맷 도우미</summary>
public static class Fmt
{
    public static string Bytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        _ => $"{b / 1024.0:0} KB",
    };
}
