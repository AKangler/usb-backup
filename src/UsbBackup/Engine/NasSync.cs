using System.Globalization;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>NAS manifest.csv 한 줄 = NAS 에 올라간 파일 하나</summary>
public sealed class ManifestEntry
{
    public required string RelPath { get; init; }   // 사원 폴더 기준 상대경로 (excel\2026\12\견적서.xlsx)
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public DateTime SourceFileMtimeUtc { get; set; } // 올릴 때 기준 파일(스테이징 또는 NAS 백업본)의 수정시각
    public string SourcePath { get; set; } = "";     // PC 원본 경로 (역추적용)
    public DateTime UploadedAt { get; set; }
    public string Pc { get; set; } = "";
}

/// <summary>
/// NAS 사원 폴더의 manifest.csv: 어떤 파일을, 어떤 해시로, 언제, 어느 PC 에서 올렸는지 기록.
/// - 다음 업로드 때 "이미 올린 파일"을 해시 재계산 없이 빠르게 건너뛰는 기준
/// - 나중에 NAS 만 보고도 파일 무결성(SHA-256)을 확인할 수 있는 근거
/// </summary>
public sealed class NasManifest
{
    public const string FileName = "manifest.csv";
    private const string Header = "상대경로,크기,SHA256,기준파일수정일시,원본경로,업로드일시,PC";
    private readonly string _path;
    public Dictionary<string, ManifestEntry> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

    private NasManifest(string path) => _path = path;

    public static NasManifest Load(string folder)
    {
        var m = new NasManifest(Path.Combine(folder, FileName));
        FileOps.RecoverReplaced(m._path); // 바꿔치기 중 끊긴 경우 복구 (v1.5.0)
        if (!File.Exists(m._path)) return m;
        foreach (var line in File.ReadLines(m._path, Encoding.UTF8).Skip(1))
        {
            var f = BackupIndex.ParseCsvLine(line);
            if (f.Count < 7) continue;
            try
            {
                m.Entries[f[0]] = new ManifestEntry
                {
                    RelPath = f[0],
                    Size = long.Parse(f[1], CultureInfo.InvariantCulture),
                    Sha256 = f[2],
                    SourceFileMtimeUtc = DateTime.Parse(f[3], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    SourcePath = f[4],
                    UploadedAt = DateTime.Parse(f[5], CultureInfo.InvariantCulture),
                    Pc = f[6],
                };
            }
            catch { /* 깨진 줄은 무시 → 해당 파일은 다시 올라감 */ }
        }
        return m;
    }

    public void Save()
    {
        var tmp = _path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp); // 지난번에 남은 임시 파일 정리 (NAS 덮어쓰기 문제 회피)
        using (var w = new StreamWriter(tmp, false, new UTF8Encoding(true)))
        {
            w.WriteLine(Header);
            foreach (var e in Entries.Values.OrderBy(e => e.RelPath, StringComparer.OrdinalIgnoreCase))
                w.WriteLine(string.Join(',', BackupIndex.Csv(e.RelPath), e.Size.ToString(CultureInfo.InvariantCulture),
                    e.Sha256, e.SourceFileMtimeUtc.ToString("o", CultureInfo.InvariantCulture),
                    BackupIndex.Csv(e.SourcePath), e.UploadedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    BackupIndex.Csv(e.Pc)));
        }
        FileOps.ReplaceFile(tmp, _path);
    }

    /// <summary>
    /// NAS 직접 백업 모드용: 이번 백업으로 새로 생기거나 바뀐 NAS 파일의 해시를 manifest 에 반영.
    /// verify=true 면 원본(PC)이 백업 당시 그대로일 때 원본 해시와 비교해 복사 결과를 검증합니다.
    /// </summary>
    public (int Hashed, int VerifyFailed) Refresh(string nasRoot, BackupIndex index, bool verify,
                                                   Action<string> log, CancellationToken ct,
                                                   Action<int, int, string>? progress = null)
    {
        int hashed = 0, bad = 0, done = 0;
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = index.Entries.Values.ToList();
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            live.Add(e.BackupRelPath);
            var file = new FileInfo(Path.Combine(nasRoot, e.BackupRelPath));
            if (!file.Exists) continue;
            if (Entries.TryGetValue(e.BackupRelPath, out var m) && m.Size == file.Length &&
                Math.Abs((m.SourceFileMtimeUtc - file.LastWriteTimeUtc).TotalSeconds) <= 2) continue; // 변경 없음

            progress?.Invoke(done, entries.Count, e.SourcePath);
            try
            {
                var h = FileOps.Sha256(file.FullName);
                if (verify && File.Exists(e.SourcePath))
                {
                    var src = new FileInfo(e.SourcePath);
                    if (src.Length == e.Size && Math.Abs((src.LastWriteTimeUtc - e.SourceMtimeUtc).TotalSeconds) <= 2 &&
                        FileOps.Sha256(src.FullName) != h)
                    {
                        bad++;
                        log($"  [검증 실패] {e.BackupRelPath}: NAS 파일 해시가 원본과 다름 → 다음 백업 때 다시 복사");
                        try { file.Delete(); } catch { }
                        Entries.Remove(e.BackupRelPath);
                        continue;
                    }
                }
                Entries[e.BackupRelPath] = new ManifestEntry
                {
                    RelPath = e.BackupRelPath, Size = file.Length, Sha256 = h, SourceFileMtimeUtc = file.LastWriteTimeUtc,
                    SourcePath = e.SourcePath, UploadedAt = DateTime.Now, Pc = Environment.MachineName,
                };
                hashed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"  [해시 실패] {e.BackupRelPath}: {ex.Message}");
            }
        }
        // 인덱스에서 빠진 파일(원본 삭제 등)은 manifest 에서도 제거
        foreach (var rel in Entries.Keys.Where(k => !live.Contains(k)).ToList()) Entries.Remove(rel);
        return (hashed, bad);
    }
}

/// <summary>NAS 업로드 결과</summary>
public sealed class UploadResult
{
    public int Uploaded, AlreadyThere, NasDeleted, Failed, Locked, VerifyFailed, NewlyExcluded, ExcludedTotal, Conflicts;
    public int ExtrasUploaded; // 기타설정 폴더에서 올린 파일 수 (v1.5.0)
    public bool AbortedByFailures;
    public long UploadedBytes;
    public List<string> FailedFiles { get; } = new(); // 실패한 파일 상대경로 (결과 로그 표시용)
    public string NasRoot = "";
}

/// <summary>
/// NAS 경로 점검과 업로드.
///
/// 프로그램은 NAS 아이디·비밀번호를 저장하지 않습니다. Windows 탐색기에서 이미 연결된
/// 드라이브(Z:) 또는 UNC 경로(\\NAS\공유)만 사용하므로 ipTIME·QNAP·Synology 모두 같은 코드로 동작합니다.
/// </summary>
public static class NasSync
{
    public const string UploadLogName = "upload_log.csv";

    /// <summary>
    /// NAS 경로 접속 확인. 실패 시 사람이 이해할 수 있는 안내 메시지를 돌려줍니다.
    /// isElevated: 관리자 권한 실행 여부 (관리자 프로그램에는 일반 사용자가 연결한 Z: 가 안 보이는 Windows 특성 안내용)
    /// </summary>
    public static bool IsReachable(string nasPath, bool isElevated, out string message)
    {
        message = "";
        nasPath = BackupConfig.NormalizeNasPath(nasPath);
        string root;
        try { root = Path.GetPathRoot(nasPath) ?? ""; } catch { root = ""; }
        if (root.Length == 0) { message = $"NAS 경로 형식이 올바르지 않습니다: {nasPath}"; return false; }

        bool ok;
        try { ok = Directory.Exists(root); } catch { ok = false; }
        if (ok) return true;

        bool isDriveLetter = root.Length >= 2 && root[1] == ':';
        var sb = new StringBuilder();
        if (isDriveLetter)
        {
            sb.AppendLine($"{root} 드라이브에 접속할 수 없습니다.");
            sb.AppendLine("① 파일 탐색기에서 NAS 드라이브(ipDISK·네트워크 드라이브)가 연결되어 있는지 확인하세요.");
            if (isElevated)
            {
                sb.AppendLine("② 탐색기에서는 보이는데 여기서만 안 보이면: 이 프로그램은 관리자 권한으로 실행되어,");
                sb.AppendLine("   일반 권한으로 연결한 네트워크 드라이브가 보이지 않는 Windows 특성 때문입니다.");
                sb.AppendLine("   해결: (가) NAS 경로를 \\\\NAS주소\\공유폴더 (UNC) 형식으로 입력하거나");
                sb.AppendLine("         (나) [관리자 모드 드라이브 표시] 설정(EnableLinkedConnections) 후 재부팅");
            }
        }
        else
        {
            sb.AppendLine($"{root} 에 접속할 수 없습니다.");
            sb.AppendLine("① NAS 전원·네트워크와 공유 폴더 이름을 확인하세요.");
            sb.AppendLine($"② 탐색기 주소창에 {root} 를 입력해 로그인되는지 확인하고, '자격 증명 기억'을 체크하세요.");
        }
        sb.Append("※ 이 프로그램은 NAS 아이디·비밀번호를 저장하지 않습니다.");
        message = sb.ToString();
        return false;
    }

    /// <summary>
    /// 한 NAS 폴더를 여러 PC 가 함께 쓰는지 검사 (manifest 의 PC 기록 기준).
    /// 같은 폴더를 두 PC 가 쓰면 서로의 파일을 덮어쓰거나 "삭제 반영"으로 지울 수 있으므로 실행을 막습니다.
    /// </summary>
    public static bool CheckPcOwnership(string nasRoot, out string message)
    {
        message = "";
        if (!File.Exists(Path.Combine(nasRoot, NasManifest.FileName))) return true;
        var others = NasManifest.Load(nasRoot).Entries.Values
            .Select(e => e.Pc).Where(pc => pc.Length > 0 &&
                    !string.Equals(pc, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (others.Count == 0) return true;
        message = $"이 NAS 폴더({nasRoot})에는 다른 PC({string.Join(", ", others)})의 백업이 들어 있습니다.\n" +
                  "같은 폴더를 두 PC 가 쓰면 서로의 파일을 덮어쓰거나 지울 수 있어 작업을 중단합니다.\n" +
                  "NAS 사원 폴더명을 {NAME}\\{PC} (기본값)로 두면 PC 별로 나뉩니다.";
        return false;
    }

    /// <summary>
    /// 스테이징(USB/외장) → NAS\사원 폴더 업로드.
    /// 1) 사원이 스테이징에서 지운 파일 → 제외 목록 기록
    /// 2) 남은 파일만 NAS 로 복사(이미 같은 파일은 건너뜀, 재시도·.partial, 잠긴 파일 건너뜀)
    /// 3) 복사 후 NAS 파일을 다시 읽어 SHA-256 비교(자동 검증)
    /// 4) 스테이징에서 사라진 파일은 NAS 에서도 삭제(프로그램이 올린 파일만)
    /// 5) manifest.csv / backup_index.csv / user_excluded.csv / upload_log.csv 기록
    ///    → NAS 에 backup_index.csv 가 생기므로, 이후 "NAS 직접 백업" 모드로 바꿔도 증분이 이어집니다.
    /// </summary>
    public static UploadResult Upload(BackupConfig cfg, BackupEngine staging, string nasRoot, Action<string> log,
                                      CancellationToken ct, Action<int, int, string, UploadResult>? progress = null)
    {
        var r = new UploadResult { NasRoot = nasRoot };
        Directory.CreateDirectory(nasRoot);

        // 1) 사원 정리분 반영
        r.NewlyExcluded = staging.SyncUserDeletions();
        staging.SaveState();
        r.ExcludedTotal = staging.Exclusions.Count;

        var manifest = NasManifest.Load(nasRoot);
        var nasIndex = new BackupIndex(Path.Combine(nasRoot, BackupEngine.IndexFileName));
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = staging.Index.Entries.Values.ToList();
        int done = 0, consecutiveFailures = 0;
        var lastSave = DateTime.UtcNow;

        try
        {
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                int failedBefore = r.Failed;
                progress?.Invoke(done, entries.Count, e.BackupRelPath, r);

                var stFile = new FileInfo(Path.Combine(staging.BackupRoot, e.BackupRelPath));
                if (!stFile.Exists) continue; // SyncUserDeletions 안전장치로 남은 경우
                live.Add(e.BackupRelPath);
                var nasFile = Path.Combine(nasRoot, e.BackupRelPath);

                // 이미 올린 같은 파일이면 건너뜀 (크기 + 스테이징 수정시각 + NAS 파일 존재·크기)
                if (manifest.Entries.TryGetValue(e.BackupRelPath, out var m) && m.Size == stFile.Length &&
                    Math.Abs((m.SourceFileMtimeUtc - stFile.LastWriteTimeUtc).TotalSeconds) <= 2 &&
                    File.Exists(nasFile) && new FileInfo(nasFile).Length == m.Size)
                {
                    r.AlreadyThere++;
                    nasIndex.Entries[e.SourcePath] = e;
                    continue;
                }

                try
                {
                    var hash = FileOps.Sha256(stFile.FullName);

                    // NAS 에 프로그램 기록(manifest)에 없는 같은 이름 파일이 이미 있으면: 내용이 같으면 그대로 인정,
                    // 다르면 덮어쓰지 않고 건너뜀 (사람이 직접 넣은 파일 보호)
                    if (!manifest.Entries.ContainsKey(e.BackupRelPath) && File.Exists(nasFile))
                    {
                        if (FileOps.Sha256(nasFile) == hash)
                        {
                            manifest.Entries[e.BackupRelPath] = new ManifestEntry
                            {
                                RelPath = e.BackupRelPath, Size = stFile.Length, Sha256 = hash,
                                SourceFileMtimeUtc = stFile.LastWriteTimeUtc, SourcePath = e.SourcePath,
                                UploadedAt = DateTime.Now, Pc = Environment.MachineName,
                            };
                            nasIndex.Entries[e.SourcePath] = e;
                            r.AlreadyThere++;
                        }
                        else
                        {
                            r.Conflicts++;
                            log($"  [충돌-건너뜀] {e.BackupRelPath}: NAS 에 프로그램이 올리지 않은 다른 파일이 같은 이름으로 있음 (덮어쓰지 않음)");
                        }
                        continue;
                    }

                    FileOps.SafeCopy(stFile.FullName, nasFile, overwriteDest: true, cfg.CopyRetries, log, ct);

                    // 3) 복사 후 자동 검증: NAS 에서 다시 읽어 해시 비교
                    if (cfg.VerifyAfterUpload && FileOps.Sha256(nasFile) != hash)
                    {
                        r.VerifyFailed++;
                        log($"  [검증 실패] {e.BackupRelPath}: NAS 파일 해시 불일치 → 삭제, 다음 업로드 때 다시 올림");
                        try { File.Delete(nasFile); } catch { }
                        manifest.Entries.Remove(e.BackupRelPath);
                        continue;
                    }

                    manifest.Entries[e.BackupRelPath] = new ManifestEntry
                    {
                        RelPath = e.BackupRelPath, Size = stFile.Length, Sha256 = hash,
                        SourceFileMtimeUtc = stFile.LastWriteTimeUtc, SourcePath = e.SourcePath,
                        UploadedAt = DateTime.Now, Pc = Environment.MachineName,
                    };
                    nasIndex.Entries[e.SourcePath] = e;
                    r.Uploaded++;
                    r.UploadedBytes += stFile.Length;
                }
                catch (Exception ex) when (FileOps.IsLocked(ex))
                {
                    r.Locked++;
                    log($"  [잠김-건너뜀] {e.BackupRelPath}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // v1.5.0: 어떤 오류든 '이 파일 하나의 실패'로 집계하고 다음 파일로 진행
                    //  (v1.4.1 까지는 예상 못 한 오류가 전체 업로드를 '치명적 오류'로 멈출 수 있었음)
                    r.Failed++;
                    r.FailedFiles.Add(e.BackupRelPath);
                    log($"  [업로드 실패] {e.BackupRelPath}: {ex.Message}");
                }

                // NAS 연결 끊김 감지: 연속 실패 시 중단 (남은 파일마다 재시도 대기만 반복되는 것 방지)
                consecutiveFailures = r.Failed > failedBefore ? consecutiveFailures + 1 : 0;
                if (consecutiveFailures >= BackupEngine.MaxConsecutiveFailures)
                {
                    r.AbortedByFailures = true;
                    log($"[중단] 연속 {BackupEngine.MaxConsecutiveFailures}건 업로드 실패 — NAS 연결이 끊긴 것 같습니다. " +
                        "연결을 확인하고 다시 [NAS 업로드]를 누르면 남은 파일부터 이어서 올립니다.");
                    break;
                }

                // 1분마다 중간 저장 (끊겨도 다음에 이어서)
                // v1.5.0: 중간 저장이 실패해도 업로드는 계속 (끝에 다시 저장 시도)
                if (DateTime.UtcNow - lastSave > BackupEngine.SaveInterval)
                {
                    lastSave = DateTime.UtcNow;
                    TrySave(() => manifest.Save(), "manifest.csv 중간 저장", log);
                }
            }

            // 3-1) 기타설정 폴더(브라우저 즐겨찾기 등) 동기화 — 인증서는 제외, NAS 쪽 파일은 지우지 않음 (v1.5.0)
            if (!r.AbortedByFailures)
            {
                var (ec, es, ef) = ExtraBackup.SyncToNas(staging.BackupRoot, nasRoot, cfg.CopyRetries, log, ct);
                r.ExtrasUploaded = ec; r.Failed += ef;
                if (ec + es + ef > 0) log($"  기타 항목 업로드 {ec:N0} / 그대로 {es:N0} / 실패 {ef:N0} (인증서는 NAS 에 올리지 않음)");
            }

            // 4) 스테이징에서 사라진 파일 → NAS 에서도 삭제
            //    (manifest 에 기록된, 이 PC 가 올린 파일만. 연결이 끊겨 중단했거나 취소했으면 건너뜀)
            foreach (var rel in manifest.Entries.Keys.Where(k => !live.Contains(k)).ToList())
            {
                if (!cfg.NasMirrorDeletes || r.AbortedByFailures) break;
                if (!string.Equals(manifest.Entries[rel].Pc, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) continue;
                var nf = Path.Combine(nasRoot, rel);
                try
                {
                    if (File.Exists(nf)) File.Delete(nf);
                    manifest.Entries.Remove(rel);
                    r.NasDeleted++;
                    log($"  [NAS 삭제 반영] {rel}");
                }
                catch (Exception ex) { log($"  [NAS 삭제 실패] {rel}: {ex.Message}"); }
            }
        }
        finally
        {
            // 5) 기록 파일 저장 (취소·오류여도 지금까지 결과는 남김)
            // v1.5.0: 기록 파일마다 따로 시도 → 하나가 실패해도 나머지는 저장되고, 원래 오류를 가리지 않음
            TrySave(() => manifest.Save(), NasManifest.FileName, log);
            // v1.9.0: PC·사용자 정보도 NAS 사원 폴더에 (새 PC 복원 때 사용자 목록 표시용)
            PcIdentity.CopyToNas(staging.BackupRoot, nasRoot, log);
            TrySave(() => nasIndex.Save(), BackupEngine.IndexFileName, log);
            TrySave(() =>
            {
                var nasExcl = new UserExclusions(nasRoot);
                nasExcl.MergeFrom(staging.Exclusions);
                nasExcl.Save();
            }, UserExclusions.FileName, log);
            TrySave(() => AppendUploadLog(nasRoot, cfg, r), UploadLogName, log);
        }
        return r;
    }

    /// <summary>기록 파일 저장 시도: 실패하면 로그만 남기고 계속 (다음 실행 때 다시 저장됨)</summary>
    private static void TrySave(Action save, string what, Action<string> log)
    {
        try { save(); }
        catch (Exception ex) { log($"  [기록 저장 실패] {what}: {ex.Message} (다음 업로드 때 다시 저장합니다)"); }
    }

    /// <summary>NAS 사원 폴더의 upload_log.csv 에 한 줄 추가 (누가, 언제, 어느 PC 에서, 몇 건)</summary>
    private static void AppendUploadLog(string nasRoot, BackupConfig cfg, UploadResult r)
    {
        var path = Path.Combine(nasRoot, UploadLogName);
        bool isNew = !File.Exists(path);
        using var w = new StreamWriter(path, append: true, new UTF8Encoding(true));
        if (isNew) w.WriteLine("일시,사원,PC,업로드,이미있음,NAS삭제반영,새로제외,제외누적,실패,잠김,검증실패,충돌,업로드용량(바이트),중단");
        w.WriteLine(string.Join(',', DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), BackupIndex.Csv(cfg.EmployeeName),
            BackupIndex.Csv(Environment.MachineName), r.Uploaded, r.AlreadyThere, r.NasDeleted, r.NewlyExcluded,
            r.ExcludedTotal, r.Failed, r.Locked, r.VerifyFailed, r.Conflicts, r.UploadedBytes,
            r.AbortedByFailures ? "연결끊김" : ""));
    }
}
