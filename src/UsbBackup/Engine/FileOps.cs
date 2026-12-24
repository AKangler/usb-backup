using System.Security.Cryptography;

namespace UsbBackup.Engine;

/// <summary>
/// 파일 복사·해시 공통 도우미.
/// ipDISK 같은 느린 네트워크 저장소를 고려해 "재시도 + .partial 이어받기성 재실행"을 한곳에서 처리합니다.
/// </summary>
public static class FileOps
{
    /// <summary>
    /// 다른 프로그램이 파일을 잠가서 생긴 오류인지 (ERROR_SHARING_VIOLATION=32, ERROR_LOCK_VIOLATION=33).
    /// 잠긴 파일은 재시도해도 소용없으므로 바로 건너뛰고 로그만 남깁니다.
    /// </summary>
    public static bool IsLocked(Exception ex) =>
        ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33;

    /// <summary>
    /// 안전 복사: dest.partial 로 복사 → 원본 수정시간 적용 → dest 로 이름 변경.
    /// 네트워크 끊김 등 일시 오류는 대기 후 재시도(기본 3회: 2초, 5초, 10초).
    /// 중간에 끊겨 남은 .partial 은 다음 실행 때 덮어써지므로 "다시 실행 = 이어받기"가 됩니다.
    /// </summary>
    public static void SafeCopy(string src, string dest, bool overwriteDest, int retries, Action<string>? log,
                                CancellationToken ct = default)
    {
        int[] waits = [2, 5, 10, 20, 30];
        var partial = dest + ".partial";
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                // 이전 시도(또는 지난 실행)에서 남은 .partial 은 먼저 지움.
                // ipDISK 같은 일부 NAS 드라이버는 '덮어쓰기 복사'를 제대로 처리하지 못하는 경우가 있음
                if (File.Exists(partial)) File.Delete(partial);
                File.Copy(src, partial, overwrite: false);
                File.SetLastWriteTimeUtc(partial, File.GetLastWriteTimeUtc(src));
                if (overwriteDest) ReplaceFile(partial, dest);   // 바꿔치기 미지원 NAS 대비 (v1.5.0)
                else File.Move(partial, dest);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 실패한 시도의 .partial 은 남기지 않음 (실패해도 무시)
                try { if (File.Exists(partial)) File.Delete(partial); } catch { }
                // 원본이 그사이 지워졌으면 재시도해도 소용없으므로 바로 실패 처리 (v1.4.1)
                if (IsLocked(ex) || ex is UnauthorizedAccessException || attempt >= retries || !File.Exists(src)) throw;
                var wait = waits[Math.Min(attempt, waits.Length - 1)];
                log?.Invoke($"  [재시도 {attempt + 1}/{retries}] {Path.GetFileName(src)}: {ex.Message} → {wait}초 후 다시 시도");
                Task.Delay(TimeSpan.FromSeconds(wait), ct).Wait(ct);
            }
        }
    }

    /// <summary>바꿔치기 중 잠시 보관하는 이전 파일 접미사 (manifest.csv.ubold 등)</summary>
    public const string ReplaceBackupSuffix = ".ubold";

    /// <summary>
    /// 테스트 전용: true 면 '덮어쓰며 이름 바꾸기'를 거부하는 NAS(ipDISK 등)를 흉내 냅니다.
    /// 대상이 이미 있을 때 File.Move(..., overwrite:true) 가 ERROR_ALREADY_EXISTS(183)로 실패하는 상황.
    /// </summary>
    public static bool SimulateNoReplaceForTest { get; set; }

    /// <summary>
    /// source 를 dest 로 바꿔치기(덮어쓰기 이름 변경). v1.5.0
    /// Windows 는 MoveFileEx(REPLACE_EXISTING)로 처리하지만, ipTIME ipDISK 같은 일부 NAS 드라이버는 이를 지원하지 않아
    /// 대상이 이미 있으면 "파일이 이미 있으므로 만들 수 없습니다"(오류 183)로 실패합니다.
    /// 그 경우: 기존 dest → dest.ubold 로 이름 변경 → source → dest → dest.ubold 삭제.
    /// 중간에 실패하면 dest.ubold 를 원래 이름으로 되돌리고, 그것도 실패하면 다음 읽기 때 RecoverReplaced 가 복구합니다.
    /// </summary>
    public static void ReplaceFile(string source, string dest)
    {
        try
        {
            if (SimulateNoReplaceForTest && File.Exists(dest))
                throw new IOException("파일이 이미 있으므로 만들 수 없습니다. (테스트 흉내)", unchecked((int)0x800700B7));
            File.Move(source, dest, overwrite: true);
            return;
        }
        catch (IOException) when (File.Exists(source) && File.Exists(dest))
        {
            // 아래 대체 방식으로 진행
        }

        var bak = dest + ReplaceBackupSuffix;
        if (File.Exists(bak)) File.Delete(bak);
        File.Move(dest, bak);                       // 대상이 없는 이름으로의 변경은 어떤 NAS 든 지원
        try
        {
            File.Move(source, dest);
        }
        catch
        {
            try { if (!File.Exists(dest)) File.Move(bak, dest); } catch { /* RecoverReplaced 가 다음에 복구 */ }
            throw;
        }
        try { File.Delete(bak); } catch { /* 남아도 다음 저장 때 정리 */ }
    }

    /// <summary>
    /// 바꿔치기 도중 끊겨 원래 파일 없이 .ubold 만 남은 경우 원래 이름으로 복구 (기록 파일 읽기 전에 호출).
    /// 원래 파일이 있으면 아무것도 하지 않습니다.
    /// </summary>
    public static void RecoverReplaced(string path)
    {
        try
        {
            var bak = path + ReplaceBackupSuffix;
            if (!File.Exists(path) && File.Exists(bak)) File.Move(bak, path);
        }
        catch { /* 읽기 전용 위치 등: 복구 못 하면 그대로 진행 */ }
    }

    /// <summary>SHA-256 해시 (16진수 대문자). 다른 프로그램이 열어 둔 파일도 읽을 수 있게 공유 모드 허용</summary>
    public static string Sha256(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                                      1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
