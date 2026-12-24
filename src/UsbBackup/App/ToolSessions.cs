using UsbBackup.Engine;
using UsbBackup.Platform;

namespace UsbBackup.App;

/// <summary>
/// v1.5.0 도구 기능의 실행 흐름 (CLI·GUI 공용): 백업 제외 파일 점검, 복원, 인수인계 내보내기.
/// 쓰기가 있는 작업(복원·인수인계)은 백업과 같은 동시 실행 잠금을 씁니다.
/// </summary>
public static class ToolSessions
{
    /// <summary>
    /// 복원 원본 위치 계산: "local" = 1차 백업 폴더(USB), "nas" = NAS 사원 폴더, 그 밖 = 직접 입력한 폴더.
    /// (v1.8.0) pc 를 주면 백업 안 PC 이름 폴더 목록에서 그 PC 의 백업을 고름 (새 PC 에서 옛 PC 백업 복원).
    /// pc 를 안 줬는데 이 PC 이름 폴더가 없으면: 백업이 한 벌뿐이면 그것을, 여러 벌이면 목록을 보여 주고 중단.
    /// </summary>
    public static string? ResolveSourceRoot(BackupConfig cfg, string source, string? targetRoot, Action<string> log, string? pc = null)
    {
        bool isNas = source.Equals("nas", StringComparison.OrdinalIgnoreCase);
        bool isLocal = source.Equals("local", StringComparison.OrdinalIgnoreCase);
        if (!isNas && !isLocal) return source; // 직접 지정한 폴더

        string root, searchRoot;
        if (isNas)
        {
            var err = cfg.ValidateNas();
            if (err is not null) { log("[오류] " + err); return null; }
            if (!NasSync.IsReachable(cfg.NasPath, SystemGuard.IsAdministrator(), out var msg))
            {
                foreach (var line in msg.Split('\n')) log("[NAS] " + line.TrimEnd());
                return null;
            }
            root = cfg.ResolveNasRoot();
            searchRoot = BackupSets.NasSearchRoot(cfg);
        }
        else
        {
            var target = TargetLocator.Find(cfg, targetRoot, log);
            if (target is null) { log("[오류] 1차 백업 드라이브(USB)를 찾지 못했습니다."); return null; }
            root = cfg.ResolvePaths(target.RootDirectory.FullName).BackupRoot;
            searchRoot = BackupSets.LocalSearchRoot(cfg, target.RootDirectory.FullName);
        }

        if (string.IsNullOrWhiteSpace(pc) && File.Exists(Path.Combine(root, BackupEngine.IndexFileName))) return root;

        var sets = BackupSets.Find(searchRoot);
        if (!string.IsNullOrWhiteSpace(pc))
        {
            var hit = BackupSets.Pick(sets, pc.Trim());
            if (hit is not null) { log($"원본: {hit.Path} (PC {hit.PcName})"); return hit.Path; }
            log($"[오류] '{pc}' PC 의 백업을 {searchRoot} 에서 찾지 못했습니다.");
        }
        else if (sets.Count == 1)
        {
            log($"[안내] 이 PC 이름의 백업 폴더가 없어 하나뿐인 백업 {sets[0].PcName} 을(를) 원본으로 씁니다: {sets[0].Path}");
            return sets[0].Path;
        }
        else if (sets.Count == 0) { log($"[오류] {searchRoot} 아래에 백업(backup_index.csv)이 없습니다."); return null; }
        else log($"[안내] 이 PC 이름({Environment.MachineName})의 백업 폴더가 없습니다. --from-pc 로 PC 를 고르세요.");
        PrintSets(sets, log);
        return null;
    }

    /// <summary>(v1.8.0) 백업 안 PC 폴더 목록 출력 (--list-backups)</summary>
    public static int ListBackups(BackupConfig cfg, string source, string? targetRoot, Action<string> log)
    {
        string? searchRoot = null;
        if (source.Equals("nas", StringComparison.OrdinalIgnoreCase))
        {
            var err = cfg.ValidateNas();
            if (err is not null) { log("[오류] " + err); return 3; }
            searchRoot = BackupSets.NasSearchRoot(cfg);
        }
        else if (source.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            var target = TargetLocator.Find(cfg, targetRoot, log);
            if (target is null) { log("[오류] 1차 백업 드라이브(USB)를 찾지 못했습니다."); return 2; }
            searchRoot = BackupSets.LocalSearchRoot(cfg, target.RootDirectory.FullName);
        }
        else searchRoot = source;
        var sets = BackupSets.Find(searchRoot);
        log($"백업 목록: {searchRoot}");
        if (sets.Count == 0) { log("  (없음)"); return 2; }
        PrintSets(sets, log);
        return 0;
    }

    private static void PrintSets(List<BackupSet> sets, Action<string> log)
    {
        foreach (var s in sets)
            log($"  --from-pc {s.Label,-20} 마지막 백업 {s.LastBackup:yyyy-MM-dd HH:mm}   {s.Identity?.Summary ?? "(사용자 정보 없음)"}   {s.Path}");
    }

    /// <summary>
    /// (v1.8.0) --map-user 값 해석: off/빈 값 = 안 바꿈, auto = 백업에서 찾은 옛 사용자 → 현재 사용자,
    /// 그 밖 = 직접 적은 옛 사용자 폴더(C:\Users\홍길동) → 현재 사용자. 옛 사용자와 현재가 같으면 null.
    /// </summary>
    public static PathMapping? ResolveUserMap(string? spec, Func<List<(string Profile, int Count)>> detect, string currentProfile, Action<string> log)
    {
        if (string.IsNullOrWhiteSpace(spec) || spec.Equals("off", StringComparison.OrdinalIgnoreCase)) return null;
        string? old = spec.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? UserPathMap.PickOld(detect(), currentProfile)
            : spec.Trim().Trim('"').TrimEnd('\\', '/');
        if (old is null) { log("[안내] 백업의 사용자 폴더가 지금과 같거나 찾지 못해 경로를 바꾸지 않습니다."); return null; }
        if (UserPathMap.Same(old, currentProfile)) { log("[안내] 옛 사용자 폴더가 지금과 같아 경로를 바꾸지 않습니다."); return null; }
        var m = new PathMapping(old, currentProfile);
        log($"사용자 경로 바꾸기: {m}");
        return m;
    }

    /// <summary>복원 실행. 반환: 종료 코드 (0 성공, 1 일부 실패, 2 원본 없음, 4 취소, 5 실행 중)</summary>
    public static int Restore(RestoreOptions opts, Action<string> log, Action<SessionProgress>? progress,
                              CancellationToken ct, out RestoreResult? result)
    {
        RestoreResult? res = null;
        int code = BackupSession.WithRunLock(log, () =>
        {
            if (!File.Exists(Path.Combine(opts.BackupRoot, BackupEngine.IndexFileName)))
            {
                log($"[오류] 복원할 백업 기록(backup_index.csv)이 없습니다: {opts.BackupRoot}");
                return 2;
            }
            SystemGuard.PreventSleep(true);
            try
            {
                log($"복원 시작{(opts.DryRun ? " (미리보기: 복사하지 않음)" : "")}: {opts.BackupRoot}");
                res = Restorer.Run(opts, log, ct, (d, t, f, r) =>
                    progress?.Invoke(new SessionProgress("복원", f, d, t, r.Restored, 0, r.SkippedExists, r.Failed + r.MissingBackup)));
                log("──────────── 복원 결과 ────────────");
                log($"선택 {res.Selected:N0} / {(opts.DryRun ? "복원 예정" : "복원")} {res.Restored:N0} ({Fmt.Bytes(res.Bytes)}) / " +
                    $"이미 있어 건너뜀 {res.SkippedExists:N0} / 프로그램 폴더라 제외 {res.SkippedProgram:N0} / 불필요 파일 제외 {res.SkippedJunk:N0} / 백업 파일 없음 {res.MissingBackup:N0} / 실패 {res.Failed:N0}");
                if (res.ReportPath is not null) log($"결과 보고서: {res.ReportPath}");
                progress?.Invoke(new SessionProgress("복원완료", "복원 완료", 1, 1, res.Restored, 0, res.SkippedExists, res.Failed + res.MissingBackup));
                return res.Failed > 0 ? 1 : 0;
            }
            catch (OperationCanceledException) { log("복원을 중지했습니다. 다시 실행하면 이미 복원된 파일은 건너뜁니다."); return 4; }
            catch (Exception ex) { log($"[오류] 복원 중단: {ex.Message}"); return 1; }
            finally { SystemGuard.PreventSleep(false); }
        });
        result = res;
        return code;
    }

    /// <summary>백업 제외 파일 점검 (읽기 전용). 보고서 CSV 경로를 돌려줌</summary>
    public static UncoveredReport? ScanUncovered(BackupConfig cfg, string? targetRoot, Action<string> log,
                                                 CancellationToken ct, out string? csvPath)
    {
        csvPath = null;
        var exeDir = AppPaths.ExeDir;
        // 백업 드라이브는 있으면 스캔에서 빼고 보고서 저장 위치로 사용 (없어도 점검은 가능)
        DriveInfo? target = null;
        try { target = TargetLocator.Find(cfg, targetRoot, _ => { }); } catch { }
        var sources = TargetLocator.SourceDrives(cfg, target, exeDir);
        var nasDrive = cfg.NasPath.Length >= 2 && cfg.NasPath[1] == ':' ? cfg.NasPath[..1] : null;
        if (nasDrive is not null) sources.RemoveAll(d => d.Name.StartsWith(nasDrive, StringComparison.OrdinalIgnoreCase));
        if (sources.Count == 0) { log("[오류] 점검할 드라이브가 없습니다."); return null; }

        var excluded = new List<string> { exeDir };
        string reportDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UsbBackup_점검");
        if (target is not null)
        {
            var (baseDir, backupRoot) = cfg.ResolvePaths(target.RootDirectory.FullName);
            excluded.Add(baseDir);
            reportDir = Path.Combine(backupRoot, "logs");
        }

        log($"백업 제외 파일 점검 (읽기 전용): {string.Join(", ", sources.Select(s => s.Name))}");
        var started = DateTime.Now;
        var rep = UncoveredScanner.Scan(cfg, sources.Select(s => s.RootDirectory.FullName), excluded, ct, log);
        try { csvPath = UncoveredScanner.SaveCsv(rep, reportDir); }
        catch
        {
            csvPath = UncoveredScanner.SaveCsv(rep, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UsbBackup_점검"));
        }
        log($"분류 밖 파일 {rep.TotalFiles:N0}개 {Fmt.Bytes(rep.TotalBytes)} (그중 설치·시스템 파일 {rep.BlockedFiles:N0}개 {Fmt.Bytes(rep.BlockedBytes)}, 항상 제외)");
        foreach (var e in rep.Extensions.Where(x => !x.Blocked).Take(15))
            log($"  {e.Ext,-10} {e.Count,7:N0}개 {Fmt.Bytes(e.Bytes),10}  예: {e.SampleFolder}");
        log($"소요 {(DateTime.Now - started):hh\\:mm\\:ss}, 보고서: {csvPath}");
        return rep;
    }

    /// <summary>인수인계 내보내기. 반환: 종료 코드</summary>
    public static int Handover(BackupConfig cfg, string sourceRoot, string seat, IEnumerable<string> items,
                               Action<string> log, Action<SessionProgress>? progress, CancellationToken ct,
                               out HandoverResult? result)
    {
        HandoverResult? res = null;
        int code = BackupSession.WithRunLock(log, () =>
        {
            var seatErr = Engine.Handover.ValidateSeat(seat);
            if (seatErr is not null) { log("[오류] " + seatErr); return 3; }
            var nasErr = cfg.ValidateNas();
            if (nasErr is not null) { log("[오류] " + nasErr); return 3; }
            var dest = Engine.Handover.DestRootFor(cfg, seat);
            SystemGuard.PreventSleep(true);
            try
            {
                log($"인수인계 내보내기: {sourceRoot}  →  {dest}  (원본은 그대로 둡니다)");
                res = Engine.Handover.Export(cfg, sourceRoot, dest, items, log, ct,
                    (d, t, f) => progress?.Invoke(new SessionProgress("인수인계", f, d, t, 0, 0, 0, 0)));
                log("──────────── 인수인계 결과 ────────────");
                log($"복사 {res.Copied:N0} ({Fmt.Bytes(res.Bytes)}) / 이미 있음 {res.AlreadyThere:N0} / 이름 바꿔 저장 {res.Renamed:N0} / 실패 {res.Failed:N0}");
                log($"기록: {Path.Combine(dest, Engine.Handover.ManifestName)}");
                progress?.Invoke(new SessionProgress("인수인계완료", "완료", 1, 1, res.Copied, 0, res.AlreadyThere, res.Failed));
                return res.Failed > 0 ? 1 : 0;
            }
            catch (OperationCanceledException) { log("인수인계를 중지했습니다. 다시 실행하면 이미 보낸 파일은 건너뜁니다."); return 4; }
            catch (Exception ex) { log($"[오류] 인수인계 중단: {ex.Message}"); return 1; }
            finally { SystemGuard.PreventSleep(false); }
        });
        result = res;
        return code;
    }
    /// <summary>
    /// (v2.1.0) 백업 전 PC 상태 점검. 디스크 건강·용량·속도·최근 오류 기록을 모아 판정하고
    /// 보고서(logs\pc_health_날짜.html)와 기록(health_history.csv)을 남깁니다. 읽기 위주(속도 측정 임시 파일만 쓰고 지움).
    /// reportDir 가 null 이면 백업 드라이브의 logs, 그것도 없으면 문서\UsbBackup_점검.
    /// 문제가 있어도 실패 코드를 돌려주지 않음(점검이 백업을 막지 않음). 반환: 보고서(수집 자체가 안 되면 일부 값만)
    /// </summary>
    public static HealthReport CheckHealth(BackupConfig cfg, string? targetRoot, bool speedTest, Action<string> log, CancellationToken ct,
                                           out string? htmlPath, string? reportDir = null, long needBytes = 0)
    {
        htmlPath = null;
        var rep = new HealthReport { PcName = Environment.MachineName, EventDays = Math.Clamp(cfg.HealthEventDays, 1, 365) };
        log("PC 상태 점검 중… (디스크·용량·최근 오류 기록" + (speedTest && cfg.HealthSpeedTestMb > 0 ? "·속도" : "") + ")");
        var ps = PcSetup.RunPowerShell(PcHealth.CollectScript(rep.EventDays), new Dictionary<string, string>());
        if (ps is not { Code: 0 } || !PcHealth.ParseCollected(ps.Value.Output, rep))
        {
            rep.Limited = true;
            log("[주의] 디스크·이벤트 정보를 읽지 못했습니다 (PowerShell 제한). 용량·속도만 점검합니다.");
        }
        if (!SystemGuard.IsAdministrator()) rep.Limited = true;
        rep.Volumes = PcHealth.ReadVolumes();

        // 백업 드라이브 (있으면 속도 측정·보고서 위치)
        DriveInfo? target = null;
        try { target = TargetLocator.Find(cfg, targetRoot, _ => { }); } catch { }
        string? backupRoot = target is null ? null : cfg.ResolvePaths(target.RootDirectory.FullName).BackupRoot;

        if (speedTest && cfg.HealthSpeedTestMb > 0)
        {
            int mb = Math.Clamp(cfg.HealthSpeedTestMb, 16, 1024);
            var sys = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            log($"  속도 측정: 시스템 드라이브 {sys} ({mb}MB 임시 파일, 끝나면 지움)");
            rep.Speeds.Add(PcHealth.MeasureSpeed($"시스템 드라이브 {sys}", Path.GetTempPath(), mb, ct));
            if (backupRoot is not null)
            {
                log($"  속도 측정: 백업 드라이브 {target!.Name}");
                rep.Speeds.Add(PcHealth.MeasureSpeed($"백업 드라이브 {target.Name}", Path.Combine(backupRoot, "logs"), mb, ct));
            }
        }
        PcHealth.Evaluate(rep, target?.Name, needBytes);

        var dir = reportDir ?? (backupRoot is not null ? Path.Combine(backupRoot, "logs")
                                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UsbBackup_점검"));
        try
        {
            PcHealth.AppendHistory(rep, dir, target is null ? null : $"백업 드라이브 {target.Name}");
            htmlPath = PcHealth.SaveHtml(rep, dir);
        }
        catch (Exception ex) { log($"[주의] 점검 보고서 저장 실패: {ex.Message}"); }

        foreach (var line in PcHealth.Summary(rep)) log(line);
        if (htmlPath is not null) log($"보고서: {htmlPath}  (기록 누적: {Path.Combine(dir, PcHealth.HistoryFile)})");
        if (rep.Level == HealthLevel.위험) log("[위험] 디스크·공간에 문제가 있습니다. 백업부터 끝내고 위 내용을 확인하세요.");
        return rep;
    }

    /// <summary>
    /// (v2.0.0) 새 PC 자동 복원의 '복원' 부분: 파일(원래 위치, 백업 사용자 폴더 → targetProfile 자동 변경, 덮어쓰기 없음)
    /// + 개발환경 설정 파일(VS Code·Git·PowerShell·터미널, 기존 파일 건너뜀, 명령·비밀·환경변수 제외).
    /// 반환: 0 성공, 1 일부 실패, 2 백업 없음, 4 취소, 5 실행 중
    /// </summary>
    public static int AutoRestoreFiles(string backupRoot, bool sourceIsNas, string targetProfile, bool restoreDev, int retries,
                                       Action<string> log, Action<SessionProgress>? progress, CancellationToken ct,
                                       out RestoreResult? files, out DevRestoreResult? dev)
    {
        files = null; dev = null;
        log($"자동 복원: {backupRoot}  →  {targetProfile}");
        var map = ResolveUserMap("auto", () => UserPathMap.DetectFor(backupRoot, dev: false), targetProfile, log);
        var o = new RestoreOptions { BackupRoot = backupRoot, Retries = retries, UserMap = map };
        int code = Restore(o, log, progress, ct, out files);
        if (code is 2 or 4 or 5 || !restoreDev) return code;
        if (!Directory.Exists(Path.Combine(backupRoot, ExtraBackup.FolderName, DevEnvBackup.FolderName)))
        { log("[안내] 개발환경 백업이 없어 개발환경 복원은 건너뜁니다."); return code; }
        var devMap = ResolveUserMap("auto", () => UserPathMap.DetectFor(backupRoot, dev: true), targetProfile, log);
        var d = new DevRestoreOptions
        {
            BackupRoot = backupRoot, SourceIsNas = sourceIsNas, Items = AutoRestore.SafeDevItems,
            Existing = ExistingPolicy.Skip, UserMap = devMap,
        };
        int dc = RestoreDev(d, UserDirs.ForProfile(targetProfile), log, ct, out dev);
        return Math.Max(code, dc is 1 ? 1 : 0);
    }

    /// <summary>
    /// (v1.9.0) 새 PC 시스템 설정: 백업된 PC 이름·로컬 계정 되살리기 (선택한 것만, 관리자 권한).
    /// 반환: 0 성공(또는 할 것 없음), 1 일부 실패, 3 관리자 아님, 5 실행 중
    /// </summary>
    public static int SetupPc(PcIdentity id, string backupRoot, PcSetupOptions o, string? password,
                              Action<string> log, out PcSetupResult? result)
    {
        PcSetupResult? res = null;
        int code = BackupSession.WithRunLock(log, () =>
        {
            bool admin = SystemGuard.IsAdministrator();
            var plan = PcSetup.Plan(id, o, Environment.MachineName, admin, Environment.UserName);
            log($"새 PC 시스템 설정{(o.DryRun ? " 미리보기" : "")}: {id.Summary}");
            res = PcSetup.Apply(id, o, plan, password, Path.Combine(backupRoot, "logs"), log, Environment.UserName);
            log("──────────── 시스템 설정 결과 ────────────");
            log($"완료 {res.Done} / 건너뜀 {res.Skipped} / 실패 {res.Failed}");
            foreach (var a in plan.Where(a => a.WillRun)) log($"  되돌리기: {a.Undo}");
            if (res.NeedsReboot) log("[안내] PC 이름은 재부팅해야 바뀝니다.");
            if (plan.Any(a => a.Kind == "CreateUser" && a.WillRun) && res.Failed == 0 && !o.DryRun)
                log($"[다음 단계] 재부팅 → '{id.UserName}' 계정으로 로그인(임시 비밀번호 입력 후 새 비밀번호 설정) → USB 에서 프로그램 실행 → [새 PC 복원…] 2단계 복원");
            if (res.ReportPath is not null) log($"기록: {res.ReportPath}");
            if (!admin && plan.Count > 0) return 3;
            return res.Failed > 0 ? 1 : 0;
        });
        result = res;
        return code;
    }

    /// <summary>개발자 환경 복원 (v1.7.0). 반환: 종료 코드 (0 성공, 1 일부 실패, 2 백업 없음, 4 취소, 5 실행 중)</summary>
    public static int RestoreDev(DevRestoreOptions opts, Action<string> log, CancellationToken ct, out DevRestoreResult? result)
        => RestoreDev(opts, UserDirs.Current(), log, ct, out result);

    /// <summary>(v2.0.0) 사용자 폴더를 지정해 개발자 환경 복원 (자동 이어하기)</summary>
    public static int RestoreDev(DevRestoreOptions opts, UserDirs dirs, Action<string> log, CancellationToken ct, out DevRestoreResult? result)
    {
        DevRestoreResult? res = null;
        int code = BackupSession.WithRunLock(log, () =>
        {
            try
            {
                res = DevEnvRestorer.Run(opts, dirs, log, ct);
                return res.Failed + res.CommandFailed > 0 ? 1 : 0;
            }
            catch (DirectoryNotFoundException ex) { log("[오류] " + ex.Message); return 2; }
            catch (OperationCanceledException) { log("개발자 환경 복원을 중지했습니다."); return 4; }
            catch (Exception ex) { log($"[오류] 개발자 환경 복원 중단: {ex.Message}"); return 1; }
        });
        result = res;
        return code;
    }
}
