using System.Security.Cryptography;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>검증 결과 구분: 문제(조치 필요) / 정상사유(다음 백업 때 자동 처리) / 참고</summary>
public enum VerifyLevel { 일치, 정상사유, 문제, 참고 }

/// <summary>검증 결과 한 줄</summary>
public sealed record VerifyRow(VerifyLevel Level, string Status, string SourcePath, string BackupRelPath,
                               long Size, string Note);

/// <summary>검증 요약</summary>
public sealed class VerifySummary
{
    public int Total;          // 인덱스 항목 수
    public int Matched;        // 일치 (해시 또는 크기 확인)
    public int NormalChanges;  // 원본 변경·삭제 등 정상 사유
    public int Problems;       // 백업 누락·크기/내용 불일치·임시파일 잔존
    public int Infos;          // 인덱스에 없는 파일 등 참고
    public long HashedBytes;   // 해시 비교한 총 용량
    public List<VerifyRow> Rows { get; } = new(); // 일치 외 모든 항목
    public string? ReportPath;
}

/// <summary>
/// 백업 검증기 (읽기 전용 — 원본·백업 파일을 절대 수정/이동/삭제하지 않음).
///
/// backup_index.csv 의 각 항목에 대해
///   1) 백업 파일이 있는가?                    없으면 [문제] 백업누락
///   2) 백업 파일 크기가 기록과 같은가?          다르면 [문제] 백업크기불일치 (복사 중단·손상)
///   3) 원본 상태 확인
///        - 원본이 삭제됨                         [정상사유] 다음 백업 때 _삭제보관함으로 이동
///        - 원본 드라이브가 연결 안 됨             [참고] 판단 불가
///        - 원본이 백업 이후 수정됨                [정상사유] 다음 백업 때 새 버전 복사
///        - 원본이 그대로                         → 4) 로
///   4) (해시 모드) 원본과 백업의 SHA-256 비교    다르면 [문제] 내용불일치
/// 추가로 백업 폴더를 훑어
///   - 인덱스에 없는 파일(사람이 직접 넣은 파일 등)  [참고]
///   - 복사 중단으로 남은 .partial 임시파일        [문제]
///
/// 다른 PC 에서 검증하면 원본이 없으므로 "원본 확인 불가"로 나오고, 백업 자체의 존재·크기만 확인됩니다.
/// </summary>
public sealed class BackupVerifier
{
    private readonly string _backupRoot;
    private readonly Action<string> _log;
    private readonly bool _rememberUserDeletes;

    /// <param name="rememberUserDeletes">
    /// true(v1.4 기본): 백업 파일이 없으면 "사원이 정리한 파일"로 보고 정상사유로 분류
    /// (다음 백업·업로드 때 사용자 제외 목록으로 옮겨짐)
    /// </param>
    public BackupVerifier(string backupRoot, Action<string> log, bool rememberUserDeletes = false)
    {
        _backupRoot = backupRoot;
        _log = log;
        _rememberUserDeletes = rememberUserDeletes;
    }

    /// <param name="useHash">true: 원본이 그대로인 파일은 SHA-256 까지 비교(정확, 느림) / false: 존재·크기만(빠름)</param>
    /// <param name="progress">(완료, 전체, 현재 파일, 누적 요약)</param>
    public VerifySummary Run(bool useHash, CancellationToken ct, Action<int, int, string, VerifySummary>? progress = null)
    {
        var sum = new VerifySummary();
        var index = BackupIndex.Load(Path.Combine(_backupRoot, BackupEngine.IndexFileName), _log);
        var entries = index.Entries.Values.ToList();
        sum.Total = entries.Count;

        // 인덱스가 가리키는 백업 파일 집합 (인덱스 밖 파일 찾기용)
        var indexed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int done = 0;
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            done++;
            var backupFile = Path.Combine(_backupRoot, e.BackupRelPath);
            indexed.Add(Path.GetFullPath(backupFile));
            progress?.Invoke(done, entries.Count, e.SourcePath, sum);

            try { CheckEntry(e, backupFile, useHash, sum); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 원본이 사용 중(잠김)이라 해시를 못 읽는 경우 등
                Add(sum, VerifyLevel.참고, "확인불가", e, $"파일을 읽을 수 없음: {ex.Message}");
            }
        }

        FindOrphans(indexed, sum, ct);
        return sum;
    }

    private void CheckEntry(IndexEntry e, string backupFile, bool useHash, VerifySummary sum)
    {
        // 1) 백업 존재
        var bi = new FileInfo(backupFile);
        if (!bi.Exists)
        {
            if (_rememberUserDeletes)
                Add(sum, VerifyLevel.정상사유, "사원정리", e, "백업 폴더에서 삭제됨 → 다음 백업·업로드 때 제외 목록에 기록, 다시 백업 안 함");
            else
                Add(sum, VerifyLevel.문제, "백업누락", e, "인덱스에는 있으나 백업 파일이 없음 → 다음 백업 때 다시 복사됨");
            return;
        }

        // 2) 백업 크기
        if (bi.Length != e.Size)
        {
            Add(sum, VerifyLevel.문제, "백업크기불일치", e, $"기록 {e.Size:N0} / 실제 {bi.Length:N0} 바이트 (복사 중단·손상 의심) → 다음 백업 때 자동 재복사");
            return;
        }

        // 3) 원본 상태
        var root = Path.GetPathRoot(e.SourcePath) ?? "";
        if (!Directory.Exists(root)) { Add(sum, VerifyLevel.참고, "원본확인불가", e, "원본 드라이브가 연결되어 있지 않음 (다른 PC 에서 검증 중?)"); return; }

        var si = new FileInfo(e.SourcePath);
        if (!si.Exists) { Add(sum, VerifyLevel.정상사유, "원본삭제됨", e, "다음 백업 때 _삭제보관함으로 이동"); return; }

        bool sameMeta = si.Length == e.Size &&
                        Math.Abs((si.LastWriteTimeUtc - e.SourceMtimeUtc).TotalSeconds) <= 2;
        if (!sameMeta) { Add(sum, VerifyLevel.정상사유, "원본변경됨", e, "백업 이후 원본이 수정됨 → 다음 백업 때 새 버전 복사"); return; }

        // 4) 내용(해시) 비교
        if (useHash)
        {
            var hs = Hash(si.FullName);
            var hb = Hash(backupFile);
            sum.HashedBytes += e.Size * 2;
            if (!hs.AsSpan().SequenceEqual(hb))
            {
                Add(sum, VerifyLevel.문제, "내용불일치", e, $"크기·시간은 같으나 해시가 다름. 이 백업 파일을 지우고 백업을 다시 실행하면 재복사됨 (원본 {Convert.ToHexString(hs)[..12]}…, 백업 {Convert.ToHexString(hb)[..12]}…)");
                return;
            }
        }
        sum.Matched++;
    }

    /// <summary>백업 폴더에서 인덱스에 없는 파일과 .partial 잔존 파일 찾기</summary>
    private void FindOrphans(HashSet<string> indexed, VerifySummary sum, CancellationToken ct)
    {
        if (!Directory.Exists(_backupRoot)) return;

        // 프로그램이 관리하는 폴더/파일은 제외
        var skipDirs = new[] { BackupEngine.QuarantineFolder, "logs", ExtraBackup.FolderName } // 기타설정은 인덱스 밖에서 따로 관리 (v1.5.0)
            .Select(d => Path.GetFullPath(Path.Combine(_backupRoot, d)) + Path.DirectorySeparatorChar).ToArray();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };

        foreach (var f in Directory.EnumerateFiles(_backupRoot, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            var full = Path.GetFullPath(f);
            if (skipDirs.Any(d => full.StartsWith(d, StringComparison.OrdinalIgnoreCase))) continue;
            var name = Path.GetFileName(full);
            // 루트의 인덱스·설정 파일
            if (string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(_backupRoot), StringComparison.OrdinalIgnoreCase) &&
                (name.StartsWith(BackupEngine.IndexFileName, StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith(UserExclusions.FileName, StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith(NasManifest.FileName, StringComparison.OrdinalIgnoreCase) ||
                 name.StartsWith(NasSync.UploadLogName, StringComparison.OrdinalIgnoreCase))) continue;

            var rel = Path.GetRelativePath(_backupRoot, full);
            long size = 0;
            try { size = new FileInfo(full).Length; } catch { }

            if (name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(BackupEngine.TempCopySuffix, StringComparison.OrdinalIgnoreCase))
            {
                sum.Problems++;
                sum.Rows.Add(new VerifyRow(VerifyLevel.문제, "임시파일잔존", "", rel, size, "복사 중단으로 남은 임시파일. 삭제해도 됨"));
            }
            else if (!indexed.Contains(full))
            {
                sum.Infos++;
                sum.Rows.Add(new VerifyRow(VerifyLevel.참고, "인덱스에없음", "", rel, size, "프로그램 기록에 없는 파일 (직접 넣었거나 이전 버전 잔여)"));
            }
        }
    }

    private static void Add(VerifySummary sum, VerifyLevel level, string status, IndexEntry e, string note)
    {
        switch (level)
        {
            case VerifyLevel.문제: sum.Problems++; break;
            case VerifyLevel.정상사유: sum.NormalChanges++; break;
            default: sum.Infos++; break;
        }
        sum.Rows.Add(new VerifyRow(level, status, e.SourcePath, e.BackupRelPath, e.Size, note));
    }

    private static byte[] Hash(string path)
    {
        // 다른 프로그램이 열어 둔 파일도 읽을 수 있도록 공유 모드 허용
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                                      1 << 20, FileOptions.SequentialScan);
        return SHA256.HashData(fs);
    }

    /// <summary>
    /// 검증 보고서 CSV 저장 (UTF-8 BOM, 엑셀에서 바로 열림).
    /// 문제 → 정상사유 → 참고 순으로 정렬. 일치 항목은 건수만 요약 줄에 기록.
    /// </summary>
    public static string SaveReport(VerifySummary sum, string dir, bool useHash)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"verify_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        using var w = new StreamWriter(path, false, new UTF8Encoding(true));
        w.WriteLine("구분,상태,원본경로,백업경로,크기,메모");
        foreach (var r in sum.Rows.OrderBy(r => r.Level == VerifyLevel.문제 ? 0 : r.Level == VerifyLevel.정상사유 ? 1 : 2)
                                  .ThenBy(r => r.Status).ThenBy(r => r.BackupRelPath))
        {
            w.WriteLine(string.Join(',', r.Level, r.Status, BackupIndex.Csv(r.SourcePath),
                BackupIndex.Csv(r.BackupRelPath), r.Size, BackupIndex.Csv(r.Note)));
        }
        w.WriteLine(string.Join(',', "요약", useHash ? "해시검증" : "빠른검증", "",
            BackupIndex.Csv($"전체 {sum.Total} / 일치 {sum.Matched} / 정상사유 {sum.NormalChanges} / 문제 {sum.Problems} / 참고 {sum.Infos}"),
            "", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
        sum.ReportPath = path;
        return path;
    }
}
