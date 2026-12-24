using System.Security.Cryptography;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>복사 계획의 한 항목</summary>
public sealed record PlanItem(FileInfo Source, string Category, bool IsUpdate);

/// <summary>스캔 결과(복사 계획)</summary>
public sealed class BackupPlan
{
    public List<PlanItem> Items { get; } = new();
    public HashSet<string> SeenSources { get; } = new(StringComparer.OrdinalIgnoreCase); // 이번에 발견된 원본들
    public HashSet<string> ScannedRoots { get; } = new(StringComparer.OrdinalIgnoreCase); // 스캔한 드라이브 루트
    public int Unchanged { get; set; }
    public int UserExcluded { get; set; }      // 사용자 제외 목록 때문에 건너뛴 파일 수
    public int NewlyExcluded { get; set; }     // 이번에 새로 제외 목록에 오른 파일 수 (백업 폴더에서 직접 삭제)
    /// <summary>(v2.0.0) 이번 스캔에서 건너뛴 설치 프로그램 폴더와 이유</summary>
    public List<(string Dir, string Reason)> ProgramDirs { get; } = new();
    /// <summary>(v2.0.0) 예전에 백업됐지만 프로그램 폴더 안이라 이번에 삭제보관함으로 옮길 항목 (원본경로 → 이유)</summary>
    public Dictionary<string, string> ProgramCleanup { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>(v2.1.0) 지능형 규칙으로 이번에 건너뛴 파일 (원본경로, 이유, 크기)</summary>
    public List<(string Path, string Reason, long Size)> SmartSkipped { get; } = new();
    /// <summary>(v2.1.0) 지능형 규칙으로 통째로 건너뛴 폴더 (웹페이지 저장·캐시)</summary>
    public List<(string Dir, string Reason)> SmartDirs { get; } = new();
    /// <summary>(v2.1.0) 예전에 백업됐지만 지능형 규칙에 걸려 삭제보관함으로 옮길 항목 (원본경로 → 이유)</summary>
    public Dictionary<string, string> SmartCleanup { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>(v2.1.0) 같은 내용 파일 묶음 (첫 번째 = 남길 파일)</summary>
    public List<List<FileInfo>> Duplicates { get; } = new();
    /// <summary>(v2.1.0) 중복 묶음에서 남길 파일 말고 나머지 용량 합계</summary>
    public long DuplicateBytes { get; set; }
    public string? DuplicateReport { get; set; }
    public long TotalBytes => Items.Sum(i => i.Source.Length);
}

/// <summary>실행 결과 요약</summary>
public sealed class BackupResult
{
    public int Copied, Updated, Failed, Locked, Quarantined, Purged;
    /// <summary>(v2.0.0) 프로그램 폴더 안 파일이라 삭제보관함으로 옮긴 예전 백업 수</summary>
    public int ProgramRemoved;
    /// <summary>(v2.1.0) 지능형 규칙에 걸려 삭제보관함으로 옮긴 예전 백업 수</summary>
    public int SmartRemoved;
    public bool AbortedByFailures;   // 연속 실패로 중단했는지 (저장 위치 연결 끊김 추정)
    public long CopiedBytes;
}

/// <summary>
/// 백업 엔진 (UI 독립).
/// 1) Plan   : 드라이브 스캔 → 신규/변경 파일만 골라 복사 계획 작성 (증분)
/// 2) Execute: 분류 폴더(카테고리\연\월)로 복사, 충돌 시 _1 리네이밍, 인덱스 기록
/// 3) 원본에서 사라진 파일은 _삭제보관함\날짜\ 로 이동 후 보관기간 지나면 영구 삭제
///
/// 콘솔·WinForms·트레이·스케줄러 어디서든 같은 엔진을 호출하도록 분리했습니다.
/// 나중에 NAS 이중화는 Execute 이후 backupRoot 를 Robocopy/Rclone 으로 동기화하면 됩니다.
/// </summary>
public sealed class BackupEngine
{
    public const string QuarantineFolder = "_삭제보관함";
    public const string IndexFileName = "backup_index.csv";

    /// <summary>복사 중 임시 파일 접미사 (검증 시 '임시파일잔존'으로 분류)</summary>
    public const string TempCopySuffix = ".tmpcopy";

    /// <summary>연속 실패가 이 횟수를 넘으면 저장 위치 연결이 끊긴 것으로 보고 중단 (USB 분리·NAS 끊김)</summary>
    public const int MaxConsecutiveFailures = 5;

    /// <summary>인덱스 중간 저장 간격 (파일 수가 많을 때 매번 전체를 다시 쓰지 않도록 시간 기준)</summary>
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(60);

    private readonly BackupConfig _cfg;
    private readonly PathFilter _filter;
    private readonly string _backupRoot;   // 예: E:\PC_Backup\DESKTOP-1234
    private readonly Action<string> _log;
    private readonly BackupIndex _index;
    private readonly UserExclusions _excl;
    private readonly SmartFilter _smart;   // (v2.1.0) 지능형 백업 규칙

    public BackupEngine(BackupConfig cfg, PathFilter filter, string backupRoot, Action<string> log)
    {
        _cfg = cfg;
        _filter = filter;
        _backupRoot = backupRoot;
        _log = log;
        Directory.CreateDirectory(_backupRoot);
        _index = BackupIndex.Load(Path.Combine(_backupRoot, IndexFileName), log);
        _excl = new UserExclusions(_backupRoot);
        _smart = new SmartFilter(cfg);
    }

    public int IndexedCount => _index.Entries.Count;
    public BackupIndex Index => _index;
    public UserExclusions Exclusions => _excl;
    public string BackupRoot => _backupRoot;

    /// <summary>
    /// 사원이 백업 폴더에서 직접 지운 파일을 찾아 "사용자 제외 목록"으로 옮깁니다.
    /// (인덱스에는 있는데 백업 파일이 없는 항목 = 사원이 정리한 파일)
    ///
    /// 안전장치: 인덱스의 절반 이상(20건 초과)이 한꺼번에 사라졌다면 사람이 정리한 게 아니라
    /// 폴더 이동·드라이브 오류일 가능성이 높으므로 제외하지 않고 경고만 남깁니다(→ 다시 복사됨).
    /// </summary>
    public int SyncUserDeletions()
    {
        if (!_cfg.RememberUserDeletes) return 0;
        var missing = _index.Entries.Values
            .Where(e => !File.Exists(Path.Combine(_backupRoot, e.BackupRelPath))).ToList();
        if (missing.Count == 0) return 0;

        if (missing.Count > 20 && missing.Count * 2 > _index.Entries.Count)
        {
            _log($"[주의] 백업 파일 {missing.Count:N0}건이 한꺼번에 없어졌습니다. 폴더 이동·드라이브 오류일 수 있어 " +
                 "제외 목록에 넣지 않고 다시 복사합니다. 직접 정리한 것이 맞다면 나눠서 정리하세요.");
            return 0;
        }

        foreach (var e in missing)
        {
            _excl.Add(e, "사원이 백업 폴더에서 삭제(정리)");
            _index.Entries.Remove(e.SourcePath);
        }
        _log($"사원이 정리(삭제)한 파일 {missing.Count:N0}건을 제외 목록에 기록했습니다 → 앞으로 다시 백업하지 않음 ({UserExclusions.FileName})");
        return missing.Count;
    }

    /// <summary>인덱스·제외 목록 저장</summary>
    public void SaveState()
    {
        _index.Save();
        _excl.Save();
    }

    // ─────────────────────────────────────────────────────────────
    // 1단계: 스캔 + 증분 판정
    // ─────────────────────────────────────────────────────────────
    public BackupPlan Plan(IEnumerable<string> sourceRoots, CancellationToken ct, Action<string>? progress = null)
    {
        var plan = new BackupPlan();
        var candidates = new List<FileInfo>(); // (v2.1.0) 중복 확인 대상
        plan.NewlyExcluded = SyncUserDeletions();
        foreach (var root in sourceRoots)
        {
            plan.ScannedRoots.Add(Path.GetPathRoot(root) ?? root);
            _log($"스캔 시작: {root}");
            int found = 0;

            foreach (var (file, category) in Scan(root, plan, ct))
            {
                found++;
                plan.SeenSources.Add(file.FullName);

                // 사원이 정리해서 제외한 파일은 건너뜀 (제외 목록에서 줄을 지우면 다시 백업됨)
                if (_excl.Contains(file.FullName)) { plan.UserExcluded++; continue; }

                // (v2.1.0) 지능형 규칙: 빈 파일·작은 그림·잠금 파일 등
                if (_smart.FileReason(file.Name, SafeLen(file)) is { } junk) { plan.SmartSkipped.Add((file.FullName, junk, SafeLen(file))); continue; }
                candidates.Add(file);
                if (found % 200 == 0) progress?.Invoke($"스캔 중 {root} … {found:N0}개 발견 ({file.DirectoryName})");

                if (!_index.Entries.TryGetValue(file.FullName, out var entry))
                {
                    plan.Items.Add(new PlanItem(file, category, IsUpdate: false)); // 신규
                    continue;
                }

                var backupFile = Path.Combine(_backupRoot, entry.BackupRelPath);
                if (!File.Exists(backupFile))
                {
                    // 인덱스에는 있는데 백업본이 없어짐(수동 삭제 등) → 다시 복사
                    _index.Entries.Remove(file.FullName);
                    plan.Items.Add(new PlanItem(file, category, IsUpdate: false));
                    continue;
                }

                // 백업본 크기가 기록과 다르면(복사 중단·손상) 원본이 그대로여도 다시 복사
                long backupLen;
                try { backupLen = new FileInfo(backupFile).Length; } catch { backupLen = -1; }
                if (backupLen != entry.Size)
                {
                    plan.Items.Add(new PlanItem(file, category, IsUpdate: true));
                    continue;
                }

                if (IsSame(file, entry, backupFile))
                {
                    plan.Unchanged++;
                    continue;
                }
                plan.Items.Add(new PlanItem(file, category, IsUpdate: true)); // 변경
            }
            _log($"스캔 완료: {root} (대상 확장자 파일 {found:N0}개)");
        }
        // (v2.1.0) 중복 파일: 같은 크기 → 같은 해시 묶음. 남길 파일 = 이미 백업된 것 우선, 없으면 경로 순 첫 번째
        if (_smart.DuplicateMode != "Off" && candidates.Count > 1)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke("중복 파일 확인 중 (같은 크기 파일만 내용 비교)…");
            var groups = SmartFilter.FindDuplicates(candidates, 1024, ct, progress);
            FileInfo Keeper(List<FileInfo> g) => g.FirstOrDefault(f => _index.Entries.ContainsKey(f.FullName)) ?? g[0];
            var newItems = plan.Items.Where(i => !i.IsUpdate).ToDictionary(i => i.Source.FullName, StringComparer.OrdinalIgnoreCase);
            foreach (var g in groups)
            {
                var k = Keeper(g);
                var ordered = new List<FileInfo> { k };
                ordered.AddRange(g.Where(f => f != k));
                plan.Duplicates.Add(ordered);
                plan.DuplicateBytes += g.Where(f => f != k).Sum(f => f.Length);
                if (_smart.DuplicateMode != "Skip") continue;
                foreach (var f in g.Where(f => f != k && newItems.ContainsKey(f.FullName) && !_index.Entries.ContainsKey(f.FullName)))
                {
                    plan.Items.Remove(newItems[f.FullName]);
                    plan.SmartSkipped.Add((f.FullName, $"중복(남긴 파일: {k.FullName})", f.Length));
                }
            }
            if (plan.Duplicates.Count > 0)
            {
                plan.DuplicateReport = SmartFilter.SaveDuplicateReport(plan.Duplicates, g => g[0], Path.Combine(_backupRoot, "logs"), _log);
                _log($"같은 내용 파일 {plan.Duplicates.Count:N0}묶음, 겹치는 용량 {plan.DuplicateBytes / 1048576.0:N1}MB " +
                     (_smart.DuplicateMode == "Skip" ? "→ 새로 백업할 중복은 하나만 복사" : "(알려 주기만, 모두 백업)") +
                     (plan.DuplicateReport is not null ? $" · 목록: {plan.DuplicateReport}" : ""));
            }
        }

        // (v2.1.0) 지능형 규칙에 걸리는 예전 백업 → 삭제보관함 (보관 기간 안에 되살릴 수 있음)
        if (_smart.AnyOn || plan.SmartSkipped.Count > 0)
        {
            var skippedNow = plan.SmartSkipped.Where(x => !x.Reason.StartsWith("중복")).ToDictionary(x => x.Path, x => x.Reason, StringComparer.OrdinalIgnoreCase);
            var dirPrefixes = plan.SmartDirs.Select(d => (P: d.Dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, d.Reason)).ToList();
            foreach (var entry in _index.Entries.Values)
            {
                string? why = skippedNow.GetValueOrDefault(entry.SourcePath);
                if (why is null && !plan.SeenSources.Contains(entry.SourcePath))
                {
                    foreach (var (pre, r) in dirPrefixes)
                        if (entry.SourcePath.StartsWith(pre, StringComparison.OrdinalIgnoreCase)) { why = r; break; }
                    why ??= _smart.EntryReason(entry.SourcePath, entry.Size, File.Exists);
                }
                if (why is not null) plan.SmartCleanup[entry.SourcePath] = why;
            }
        }
        if (plan.SmartSkipped.Count > 0 || plan.SmartDirs.Count > 0)
        {
            _log($"지능형 제외: 파일 {plan.SmartSkipped.Count:N0}건 ({plan.SmartSkipped.Sum(x => x.Size) / 1048576.0:N1}MB 절약), 폴더 {plan.SmartDirs.Count:N0}곳");
            foreach (var g in plan.SmartSkipped.GroupBy(x => x.Reason.StartsWith("중복") ? "중복" : x.Reason).OrderByDescending(g => g.Count()))
                _log($"  - {g.Key}: {g.Count():N0}건 {g.Sum(x => x.Size) / 1048576.0:N1}MB");
            foreach (var g in plan.SmartDirs.GroupBy(x => x.Reason.Split('(')[0]))
                _log($"  - {g.Key}: 폴더 {g.Count():N0}곳 (예: {g.First().Dir})");
        }
        if (plan.SmartCleanup.Count > 0)
            _log($"예전에 백업된 불필요 파일 {plan.SmartCleanup.Count:N0}건은 이번 실행 때 {QuarantineFolder}로 옮깁니다 (보관 {_cfg.QuarantineDays}일).");

        // (v2.0.0) 예전 버전에서 백업된 프로그램 폴더 안 파일 → 이번 실행 때 삭제보관함으로 (보관 기간 동안 되살릴 수 있음)
        if (_filter.SkipProgramFolders)
        {
            var dirs = plan.ProgramDirs.Select(d => (Prefix: d.Dir.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, d.Reason)).ToList();
            foreach (var entry in _index.Entries.Values)
            {
                if (plan.SeenSources.Contains(entry.SourcePath)) continue;
                var why = _filter.ProgramPathReason(entry.SourcePath, isDirectory: false);
                if (why is null)
                    foreach (var (prefix, reason) in dirs)
                        if (entry.SourcePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            || entry.SourcePath.Replace('\\', '/').StartsWith(prefix.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                        { why = reason; break; }
                if (why is not null) plan.ProgramCleanup[entry.SourcePath] = why;
            }
        }
        if (plan.ProgramDirs.Count > 0)
        {
            _log($"설치 프로그램 폴더 {plan.ProgramDirs.Count:N0}곳은 백업하지 않습니다 (오토캐드·스케치업 등 상용 프로그램 파일):");
            foreach (var (d, why) in plan.ProgramDirs.Take(15)) _log($"  - {d}  ({why})");
            if (plan.ProgramDirs.Count > 15) _log($"  … 외 {plan.ProgramDirs.Count - 15:N0}곳");
        }
        if (plan.ProgramCleanup.Count > 0)
            _log($"예전에 백업된 프로그램 폴더 파일 {plan.ProgramCleanup.Count:N0}건은 이번 실행 때 백업 폴더에서 {QuarantineFolder}로 옮깁니다 (보관 {_cfg.QuarantineDays}일, 그 안에 되살릴 수 있음).");
        return plan;
    }

    /// <summary>
    /// 증분 판정: 크기 + 수정시간(2초 오차 허용, FAT/exFAT 시간 해상도 고려).
    /// 크기는 같고 시간만 다르면 옵션에 따라 SHA-256 해시로 재확인.
    /// </summary>
    private bool IsSame(FileInfo src, IndexEntry entry, string backupFile)
    {
        if (src.Length != entry.Size) return false;
        var diff = Math.Abs((src.LastWriteTimeUtc - entry.SourceMtimeUtc).TotalSeconds);
        if (diff <= 2) return true;
        if (!_cfg.UseHashOnMismatch) return false;

        try
        {
            if (HashFile(src.FullName).SequenceEqual(HashFile(backupFile)))
            {
                entry.SourceMtimeUtc = src.LastWriteTimeUtc; // 내용 동일 → 시간만 갱신
                return true;
            }
        }
        catch (Exception ex) { _log($"  [해시 실패] {src.FullName}: {ex.Message}"); }
        return false;
    }

    private static long SafeLen(FileInfo f) { try { return f.Length; } catch { return -1; } }

    private static byte[] HashFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                                      1 << 20, FileOptions.SequentialScan);
        return SHA256.HashData(fs);
    }

    /// <summary>
    /// 재귀 호출 대신 스택으로 폴더를 순회 (깊은 폴더에서도 스택 오버플로 없음).
    /// 접근 거부 폴더는 조용히 건너뜁니다.
    /// </summary>
    private IEnumerable<(FileInfo File, string Category)> Scan(string root, BackupPlan plan, CancellationToken ct)
    {
        var opts = new EnumerationOptions
        {
            IgnoreInaccessible = true,       // 권한 없는 폴더/파일은 예외 없이 건너뜀
            RecurseSubdirectories = false,   // 재귀는 직접 제어 (제외 규칙 적용 위해)
            AttributesToSkip = 0,            // 숨김 여부는 PathFilter 가 판단
            ReturnSpecialDirectories = false,
        };

        var stack = new Stack<DirectoryInfo>();
        stack.Push(new DirectoryInfo(root));

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();

            List<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos("*", opts).ToList(); }
            catch (Exception ex) { _log($"  [건너뜀] {dir.FullName}: {ex.Message}"); continue; }

            // (v2.0.0) 설치 프로그램 폴더(.dll·제거 프로그램 등)면 그 폴더의 파일·하위 폴더를 모두 건너뜀.
            // 스캔 시작 폴더(드라이브 루트) 자체는 판단하지 않음
            if (!string.Equals(dir.FullName.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
                && _filter.ProgramContentReason(dir, entries) is { } why)
            {
                plan.ProgramDirs.Add((dir.FullName, why));
                continue;
            }

            foreach (var e in entries)
            {
                if (e is DirectoryInfo sub)
                {
                    bool excluded;
                    try { excluded = _filter.IsExcludedDirectory(sub); } catch { excluded = true; }
                    // (v2.1.0) 웹페이지 저장 폴더·썸네일·캐시 폴더
                    if (!excluded && _smart.DirReason(sub.FullName, File.Exists) is { } why2) { plan.SmartDirs.Add((sub.FullName, why2)); excluded = true; }
                    if (!excluded) stack.Push(sub);
                }
                else if (e is FileInfo f)
                {
                    bool ok;
                    string cat;
                    try { ok = _filter.TryGetCategory(f, out cat); } catch { ok = false; cat = ""; }
                    if (ok) yield return (f, cat);
                }
            }
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 2단계: 복사 실행
    // ─────────────────────────────────────────────────────────────
    /// <param name="progress">
    /// 진행 보고 콜백: (완료 건수, 전체 건수, 현재 파일 경로, 누적 결과).
    /// 파일마다 호출되므로 UI 쪽에서 화면 갱신 빈도를 조절(스로틀)해야 합니다.
    /// </param>
    public BackupResult Execute(BackupPlan plan, CancellationToken ct,
                                Action<int, int, string, BackupResult>? progress = null)
    {
        var result = new BackupResult();
        int done = 0;
        try
        {
            int consecutiveFailures = 0;
            var lastSave = DateTime.UtcNow;
            foreach (var item in plan.Items)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                progress?.Invoke(done, plan.Items.Count, item.Source.FullName, result);
                int failedBefore = result.Failed;
                try
                {
                    CopyOne(item, result);
                }
                catch (Exception ex) when (FileOps.IsLocked(ex))
                {
                    // 다른 프로그램이 열어 둔(잠긴) 파일 → 재시도 없이 건너뜀, 다음 실행 때 다시 시도
                    result.Locked++;
                    _log($"  [잠김-건너뜀] {item.Source.FullName}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // 권한 없음, 재시도 후에도 실패(네트워크 끊김), 예상 못 한 오류 등 → 이 파일만 실패 처리 (v1.5.0: 모든 오류)
                    // 다음 실행 때 다시 시도됨
                    result.Failed++;
                    _log($"  [실패] {item.Source.FullName}: {ex.Message}");
                }

                // 연속 실패 감지: 저장 위치가 빠졌거나 NAS 가 끊기면 남은 파일마다 재시도 대기만 반복되므로 중단
                consecutiveFailures = result.Failed > failedBefore ? consecutiveFailures + 1 : 0;
                if (consecutiveFailures >= MaxConsecutiveFailures)
                {
                    result.AbortedByFailures = true;
                    _log($"[중단] 연속 {MaxConsecutiveFailures}건 실패 — 저장 위치(USB·NAS) 연결이 끊긴 것 같습니다. " +
                         "연결을 확인하고 다시 실행하면 남은 파일부터 이어서 복사합니다.");
                    break;
                }

                // 1분마다 중간 저장: 도중에 USB 가 뽑히거나 NAS 가 끊겨도 이미 복사한 내역은 보존
                if (DateTime.UtcNow - lastSave > SaveInterval)
                {
                    lastSave = DateTime.UtcNow;
                    try { SaveState(); }
                    catch (Exception ex) { _log($"  [기록 저장 실패] 중간 저장: {ex.Message} (끝에 다시 저장합니다)"); }
                }
            }

            // 원본에서 사라진 파일 격리 + 오래된 보관함 정리 (연결이 끊겨 중단했으면 건너뜀)
            if (!result.AbortedByFailures)
            {
                QuarantineDeleted(plan, result);
                PurgeQuarantine(result);
            }
        }
        finally
        {
            SaveState(); // 취소·오류로 끝나도 인덱스·제외 목록은 반드시 저장
        }
        return result;
    }

    private void CopyOne(PlanItem item, BackupResult result)
    {
        var src = item.Source;
        src.Refresh(); // 스캔 이후 변경됐을 수 있으므로 최신 정보로 갱신
        if (!src.Exists) return;

        // 분류 폴더\연\월 (원본 수정일 기준)
        var mtime = src.LastWriteTime;
        var relDir = Path.Combine(item.Category, mtime.ToString("yyyy"), mtime.ToString("MM"));
        var destDir = Path.Combine(_backupRoot, relDir);
        Directory.CreateDirectory(destDir);

        // v1.4.1: 먼저 임시 이름(.tmpcopy)으로 새 버전을 완전히 복사한 뒤에 이전 버전을 치움.
        //  - 예전 순서(이전 버전 먼저 이동 → 복사)는 복사가 실패하면 백업본이 비어 버리고,
        //    다음 실행 때 '사원이 지운 파일'로 오인되어 제외 목록에 들어갈 위험이 있었음
        var tmp = Path.Combine(destDir, $"~ub_{Guid.NewGuid():N}{TempCopySuffix}");
        try
        {
            // .partial 로 복사 후 이름 변경(반쪽 파일 방지) + 일시 오류 재시도. 잠긴 파일은 예외로 올라감
            FileOps.SafeCopy(src.FullName, tmp, overwriteDest: false, _cfg.CopyRetries, _log);

            // 변경된 파일: 이전 백업본은 삭제보관함으로 (NAS 직접 모드는 삭제)
            if (item.IsUpdate && _index.Entries.TryGetValue(src.FullName, out var old))
                MoveToQuarantine(Path.Combine(_backupRoot, old.BackupRelPath), old.BackupRelPath, "변경전버전", src.FullName);

            var dest = UniquePath(destDir, src.Name);
            File.Move(tmp, dest);

            _index.Entries[src.FullName] = new IndexEntry
            {
                SourcePath = src.FullName,
                BackupRelPath = Path.GetRelativePath(_backupRoot, dest),
                Size = src.Length,
                SourceMtimeUtc = src.LastWriteTimeUtc,
                BackedUpAt = DateTime.Now,
            };
        }
        finally
        {
            // 실패·취소 시 임시 파일 정리 (이전 백업본은 그대로 남아 있음)
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            try { if (File.Exists(tmp + ".partial")) File.Delete(tmp + ".partial"); } catch { }
        }

        if (item.IsUpdate) result.Updated++; else result.Copied++;
        result.CopiedBytes += src.Length;
    }

    /// <summary>동명 파일 충돌 시 견적서_1.xlsx, 견적서_2.xlsx ... 로 리네이밍</summary>
    private static string UniquePath(string dir, string fileName)
    {
        var candidate = Path.Combine(dir, fileName);
        if (!File.Exists(candidate)) return candidate;

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        for (int n = 1; ; n++)
        {
            candidate = Path.Combine(dir, $"{stem}_{n}{ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    // ─────────────────────────────────────────────────────────────
    // 3단계: 삭제 파일 격리 / 보관함 정리
    // ─────────────────────────────────────────────────────────────
    private void QuarantineDeleted(BackupPlan plan, BackupResult result)
    {
        foreach (var entry in _index.Entries.Values.ToList())
        {
            // (v2.1.0) 지능형 규칙에 걸린 예전 백업: 원본이 있어도 백업에서 빼서 삭제보관함으로
            if (plan.SmartCleanup.TryGetValue(entry.SourcePath, out _))
            {
                var sbf = Path.Combine(_backupRoot, entry.BackupRelPath);
                if (!File.Exists(sbf) || MoveToQuarantine(sbf, entry.BackupRelPath, "불필요파일제외", entry.SourcePath))
                {
                    result.SmartRemoved++;
                    _index.Entries.Remove(entry.SourcePath);
                }
                continue;
            }

            if (plan.SeenSources.Contains(entry.SourcePath)) continue;

            // 이번에 스캔한 드라이브의 파일만 판단 (외장 드라이브가 빠진 경우 오삭제 방지)
            var root = Path.GetPathRoot(entry.SourcePath) ?? "";

            // (v2.0.0) 프로그램 폴더 안 파일: 원본이 있어도 백업에서 빼서 삭제보관함으로
            if (plan.ProgramCleanup.TryGetValue(entry.SourcePath, out var progWhy))
            {
                var bf = Path.Combine(_backupRoot, entry.BackupRelPath);
                if (!File.Exists(bf) || MoveToQuarantine(bf, entry.BackupRelPath, "프로그램폴더제외", entry.SourcePath))
                {
                    result.ProgramRemoved++;
                    _index.Entries.Remove(entry.SourcePath);
                }
                continue;
            }

            if (!plan.ScannedRoots.Contains(root)) continue;

            // 제외 규칙 변경·권한 문제로 못 봤을 뿐 실제로는 있는 파일이면 유지
            if (File.Exists(entry.SourcePath)) continue;

            var backupFile = Path.Combine(_backupRoot, entry.BackupRelPath);
            if (MoveToQuarantine(backupFile, entry.BackupRelPath, "원본삭제", entry.SourcePath))
                result.Quarantined++;
            _index.Entries.Remove(entry.SourcePath);
        }
    }

    /// <summary>백업본을 _삭제보관함\yyyy-MM-dd\원래상대경로 로 이동하고 격리 로그에 기록</summary>
    private bool MoveToQuarantine(string backupFile, string relPath, string reason, string sourcePath)
    {
        if (!File.Exists(backupFile)) return false;

        // NAS 직접 모드: 보관함 없이 바로 삭제 (NAS 영구 보관 불필요)
        if (!_cfg.QuarantineEnabled)
        {
            try { File.Delete(backupFile); _log($"  [삭제] {relPath} ({reason})"); return true; }
            catch (Exception ex) { _log($"  [삭제 실패] {relPath}: {ex.Message}"); return false; }
        }
        try
        {
            var qDir = Path.Combine(_backupRoot, QuarantineFolder, DateTime.Now.ToString("yyyy-MM-dd"),
                                    Path.GetDirectoryName(relPath) ?? "");
            Directory.CreateDirectory(qDir);
            var dest = UniquePath(qDir, Path.GetFileName(backupFile));
            File.Move(backupFile, dest);

            var logPath = Path.Combine(_backupRoot, QuarantineFolder, "quarantine_log.csv");
            bool newFile = !File.Exists(logPath);
            using var w = new StreamWriter(logPath, append: true, new UTF8Encoding(true));
            if (newFile) w.WriteLine("이동일시,사유,원본경로,보관경로");
            w.WriteLine(string.Join(',', DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), reason,
                BackupIndex.Csv(sourcePath), BackupIndex.Csv(Path.GetRelativePath(_backupRoot, dest))));
            return true;
        }
        catch (Exception ex)
        {
            _log($"  [격리 실패] {backupFile}: {ex.Message}");
            return false;
        }
    }

    /// <summary>보관 기간이 지난 날짜 폴더(_삭제보관함\yyyy-MM-dd)를 영구 삭제</summary>
    private void PurgeQuarantine(BackupResult result)
    {
        var qRoot = Path.Combine(_backupRoot, QuarantineFolder);
        if (!_cfg.QuarantineEnabled || !Directory.Exists(qRoot)) return;

        var limit = DateTime.Today.AddDays(-_cfg.QuarantineDays);
        foreach (var dir in Directory.GetDirectories(qRoot))
        {
            if (!DateTime.TryParseExact(Path.GetFileName(dir), "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var day)) continue;
            if (day >= limit) continue;
            try
            {
                Directory.Delete(dir, recursive: true);
                result.Purged++;
                _log($"  보관기간({_cfg.QuarantineDays}일) 경과 → 영구 삭제: {Path.GetFileName(dir)}");
            }
            catch (Exception ex) { _log($"  [정리 실패] {dir}: {ex.Message}"); }
        }
    }
}
