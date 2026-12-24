using System.Globalization;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>인수인계로 보낼 수 있는 항목 (사원 폴더의 분류 폴더, 기타설정 하위 폴더)</summary>
public sealed record HandoverItem(string RelFolder, int Files, long Bytes);

/// <summary>인수인계 결과</summary>
public sealed class HandoverResult
{
    public int Copied, AlreadyThere, Renamed, Failed;
    public long Bytes;
    public string DestRoot = "";
}

/// <summary>
/// 인수인계 폴더로 내보내기 (v1.5.0).
/// NAS 사원 폴더(또는 1차 백업 폴더)에서 고른 항목을 NAS\인수인계\{자리명} 으로 '복사'합니다.
///   - 원본(사원 폴더)은 그대로 둠
///   - 받는 폴더에 같은 이름 파일이 있으면: 내용이 같으면 '이미 있음', 다르면 이름_1 로 저장 (절대 덮어쓰지 않음)
///   - 받는 폴더의 handover_manifest.csv 에 상대경로·크기·SHA-256·원래 PC 경로·보낸 사원·PC·일시 기록
///   - 인증서(기타설정\인증서)는 항상 제외
/// 개인정보 파일은 이 기능이 골라내지 못합니다. 사원이 정리 단계에서 직접 빼야 합니다(화면 안내).
/// </summary>
public static class Handover
{
    public const string RootFolderName = "인수인계";
    public const string ManifestName = "handover_manifest.csv";

    /// <summary>폴더 안 인수인계 가능 항목 목록 (분류 폴더, 기타설정\하위폴더). 읽기만 함</summary>
    public static List<HandoverItem> ListItems(string sourceRoot)
    {
        var list = new List<HandoverItem>();
        if (!Directory.Exists(sourceRoot)) return list;
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { BackupEngine.QuarantineFolder, "logs", RootFolderName };
        foreach (var d in Directory.GetDirectories(sourceRoot).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(d);
            if (skip.Contains(name) || name.StartsWith('.') || name.StartsWith('$')) continue;
            if (name.Equals(ExtraBackup.FolderName, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var sub in Directory.GetDirectories(d).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (Path.GetFileName(sub).Equals(ExtraBackup.CertificatesFolder, StringComparison.OrdinalIgnoreCase)) continue;
                    var (c, b) = Measure(sub);
                    list.Add(new(Path.Combine(name, Path.GetFileName(sub)), c, b));
                }
                continue;
            }
            var (cnt, bytes) = Measure(d);
            list.Add(new(name, cnt, bytes));
        }
        return list;
    }

    /// <summary>받는 폴더 경로: NAS 기본 경로\인수인계\자리명</summary>
    public static string DestRootFor(BackupConfig cfg, string seatName) =>
        Path.Combine(BackupConfig.NormalizeNasPath(cfg.NasPath), RootFolderName, seatName.Trim());

    /// <summary>자리명 검사 (폴더명 규칙). 정상이면 null</summary>
    public static string? ValidateSeat(string seat)
    {
        if (string.IsNullOrWhiteSpace(seat)) return "자리명(받을 자리·업무 이름)을 입력하세요. 예: 영업1팀_김대리자리";
        return BackupConfig.ValidateEmployeeName(seat.Trim())?.Replace("사원 이름", "자리명");
    }

    public static HandoverResult Export(BackupConfig cfg, string sourceRoot, string destRoot, IEnumerable<string> relFolders,
                                        Action<string> log, CancellationToken ct, Action<int, int, string>? progress = null)
    {
        var r = new HandoverResult { DestRoot = destRoot };
        var folders = relFolders.Where(f => !IsCertificate(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Count == 0) throw new InvalidOperationException("보낼 항목을 하나 이상 고르세요.");
        // 받는 폴더가 보내는 폴더 안(인수인계 폴더 제외)이면 복사한 파일을 다시 복사하는 꼬임이 생기므로 거부
        var srcFull = Path.GetFullPath(sourceRoot) + Path.DirectorySeparatorChar;
        var dstFull = Path.GetFullPath(destRoot) + Path.DirectorySeparatorChar;
        if (dstFull.StartsWith(srcFull, StringComparison.OrdinalIgnoreCase) &&
            !dstFull.StartsWith(srcFull + RootFolderName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("받는 폴더가 보내는 폴더 안에 있습니다. NAS 경로 설정을 확인하세요.");

        // 원래 PC 경로를 기록하기 위해 인덱스(백업경로 → 원본경로) 읽기
        var idxPath = Path.Combine(sourceRoot, BackupEngine.IndexFileName);
        var relToSource = File.Exists(idxPath)
            ? BackupIndex.Load(idxPath, log).Entries.Values
                .GroupBy(e => e.BackupRelPath, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().SourcePath, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var files = new List<string>();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var f in folders)
        {
            var dir = Path.Combine(sourceRoot, f);
            if (!Directory.Exists(dir)) { log($"  [건너뜀] 없는 항목: {f}"); continue; }
            files.AddRange(Directory.EnumerateFiles(dir, "*", opts).Where(p =>
                !ExtraBackup.IsSensitiveRel(Path.GetRelativePath(sourceRoot, p)) &&
                !p.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) &&
                !p.EndsWith(FileOps.ReplaceBackupSuffix, StringComparison.OrdinalIgnoreCase) &&
                !p.EndsWith(BackupEngine.TempCopySuffix, StringComparison.OrdinalIgnoreCase)));
        }

        Directory.CreateDirectory(destRoot);
        var rows = new List<string>();
        int done = 0;
        try
        {
            foreach (var src in files)
            {
                ct.ThrowIfCancellationRequested();
                done++;
                var rel = Path.GetRelativePath(sourceRoot, src);
                progress?.Invoke(done, files.Count, rel);
                try
                {
                    var hash = FileOps.Sha256(src);
                    var dest = Path.Combine(destRoot, rel);
                    if (File.Exists(dest))
                    {
                        if (FileOps.Sha256(dest) == hash) { r.AlreadyThere++; continue; }
                        dest = UniqueName(dest);       // 내용이 다르면 덮어쓰지 않고 이름_1
                        r.Renamed++;
                    }
                    FileOps.SafeCopy(src, dest, overwriteDest: false, cfg.CopyRetries, log, ct);
                    if (FileOps.Sha256(dest) != hash)
                    {
                        r.Failed++;
                        log($"  [검증 실패] {rel}: 복사본 해시 불일치 → 삭제");
                        try { File.Delete(dest); } catch { }
                        continue;
                    }
                    var len = new FileInfo(dest).Length;
                    r.Copied++; r.Bytes += len;
                    var srcRelKey = rel.Replace('/', '\\');
                    relToSource.TryGetValue(rel, out var orig);
                    if (orig is null) relToSource.TryGetValue(srcRelKey, out orig);
                    rows.Add(string.Join(',', BackupIndex.Csv(Path.GetRelativePath(destRoot, dest)), len, hash,
                        BackupIndex.Csv(rel), BackupIndex.Csv(orig ?? ""), BackupIndex.Csv(cfg.EmployeeName),
                        BackupIndex.Csv(Environment.MachineName), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    r.Failed++;
                    log($"  [인수인계 실패] {rel}: {ex.Message}");
                }
            }
        }
        finally
        {
            // 받는 폴더 manifest 에 이번에 보낸 줄 추가 (여러 사원이 한 자리로 보내도 누적)
            if (rows.Count > 0)
            {
                try
                {
                    var mp = Path.Combine(destRoot, ManifestName);
                    bool isNew = !File.Exists(mp);
                    using var w = new StreamWriter(mp, append: true, new UTF8Encoding(true));
                    if (isNew) w.WriteLine("상대경로,크기,SHA256,보낸폴더기준경로,원래PC경로,보낸사원,PC,보낸일시");
                    foreach (var line in rows) w.WriteLine(line);
                }
                catch (Exception ex) { log($"  [기록 저장 실패] {ManifestName}: {ex.Message}"); }
            }
        }
        return r;
    }

    // 인증서·개발자 비밀(.ssh, .env)은 인수인계 금지 (v1.6.0)
    private static bool IsCertificate(string rel) => ExtraBackup.IsSensitiveRel(rel);

    private static (int, long) Measure(string dir)
    {
        int c = 0; long b = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            { c++; b += f.Length; }
        }
        catch { }
        return (c, b);
    }

    private static string UniqueName(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var p = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!File.Exists(p)) return p;
        }
    }
}
