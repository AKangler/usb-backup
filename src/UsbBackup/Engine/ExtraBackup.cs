using System.Globalization;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>기타 항목 정의 (화면 체크박스·CLI 공용)</summary>
public sealed record ExtraItemDef(string Key, string Label, string Folder, bool Sensitive, string Tip);

/// <summary>복사할 기타 항목 파일 하나 (원본 → 기타설정 안 상대경로)</summary>
/// Generated=true 는 프로그램이 만든 임시 파일(프로그램 목록·winget 목록 등) → 내용(해시)으로 비교
public sealed record ExtraFile(string Item, string SourcePath, string RelPath, bool Generated = false);

/// <summary>사용자 폴더 위치 묶음. 테스트에서는 임시 폴더로 바꿔 끼웁니다.</summary>
public sealed record UserDirs(string Profile, string LocalAppData, string RoamingAppData, string LocalLow, string Documents)
{
    /// <summary>현재 Windows 사용자 기준 폴더 (예약 실행도 같은 사용자 계정으로 돕니다)</summary>
    public static UserDirs Current()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new UserDirs(
            profile,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(profile, "AppData", "LocalLow"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
    }

    /// <summary>
    /// (v2.0.0) 지정한 사용자 폴더 기준 (표준 위치 가정). 자동 이어하기에서 다른 관리자 계정으로 실행됐을 때
    /// 복원받을 사용자(C:\Users\hong) 쪽 폴더를 쓰기 위함
    /// </summary>
    public static UserDirs ForProfile(string profile) => new(
        profile,
        Path.Combine(profile, "AppData", "Local"),
        Path.Combine(profile, "AppData", "Roaming"),
        Path.Combine(profile, "AppData", "LocalLow"),
        Path.Combine(profile, "Documents"));
}

/// <summary>기타 항목 백업 결과</summary>
public sealed class ExtraResult
{
    public int Copied, Unchanged, Locked, Failed, SkippedSensitive;
    public long CopiedBytes;
    public Dictionary<string, int> FilesPerItem { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> LockedFiles { get; } = new();
}

/// <summary>
/// 확장자 분류와 별개로, 업무 환경을 옮길 때 필요한 "기타 항목"을 백업합니다. (v1.5.0)
///   저장 위치: 백업폴더\기타설정\{항목 폴더}\...
///   - 브라우저 즐겨찾기: Chrome·Edge·Whale 의 Bookmarks 파일, Firefox 의 bookmarkbackups(즐겨찾기 백업본)만.
///     비밀번호(Login Data)·쿠키·방문 기록(History, places.sqlite)은 복사하지 않습니다.
///   - 잠긴 파일(실행 중인 브라우저·Outlook 등)은 '공유 읽기'로 열어 복사를 시도하고, 그래도 막히면 건너뜁니다.
///   - 이미 같은 파일(크기·수정시각 동일)은 건너뜀. 바뀐 파일은 이전 것을 _삭제보관함 으로 옮긴 뒤 교체(NAS 직접 모드는 교체).
/// </summary>
public static class ExtraBackup
{
    public const string FolderName = "기타설정";
    public const string CertificatesKey = "Certificates";
    public const string CertificatesFolder = "인증서";

    /// <summary>지원 항목 목록 (순서 = 화면 표시 순서)</summary>
    public static readonly ExtraItemDef[] All =
    [
        new("Bookmarks", "브라우저 즐겨찾기 (Chrome·Edge·Whale·Firefox)", "브라우저즐겨찾기", false,
            "즐겨찾기 파일만 복사합니다. 비밀번호·쿠키·방문 기록은 복사하지 않습니다."),
        new("Favorites", "Windows 즐겨찾기 폴더", "Windows즐겨찾기", false, @"C:\Users\사용자\Favorites"),
        new("StickyNotes", "스티커 메모", "스티커메모", false, "Windows 스티커 메모 데이터 (plum.sqlite)"),
        new("Outlook", "Outlook 데이터 파일 (.pst/.ost)", "Outlook", false,
            "용량이 클 수 있습니다. Outlook 을 닫고 실행하면 잠김 없이 복사됩니다. .ost 는 서버 메일의 캐시라 다른 PC 에서 바로 열 수 없습니다."),
        new("Programs", "설치된 프로그램 목록", "프로그램목록", false, "새 PC 에 다시 설치할 프로그램 확인용 목록(CSV). 프로그램 자체는 복사하지 않습니다."),
        new(CertificatesKey, "공동·금융 인증서 (NPKI) — 주의", CertificatesFolder, true,
            "인증서는 개인 금융 자격 증명입니다. 1차 백업(USB)에만 저장하고 NAS 에는 올리지 않습니다."),
    ];

    public static ExtraItemDef? Find(string key) =>
        All.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>선택한 항목의 원본 파일 목록을 찾습니다. (읽기만 함) Programs 는 실행 시 CSV 로 만들어지므로 여기엔 없음</summary>
    public static List<ExtraFile> Discover(IEnumerable<string> keys, UserDirs dirs)
    {
        var list = new List<ExtraFile>();
        foreach (var key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var def = Find(key);
            if (def is null) continue;
            switch (def.Key)
            {
                case "Bookmarks":
                    // Chromium 계열: User Data\Default, User Data\Profile 1 ... 안의 Bookmarks 파일
                    foreach (var (name, rel) in new[]
                             {
                                 ("Chrome", @"Google\Chrome\User Data"),
                                 ("Edge", @"Microsoft\Edge\User Data"),
                                 ("Whale", @"Naver\Naver Whale\User Data"),
                             })
                    {
                        var userData = Combine(dirs.LocalAppData, rel);
                        foreach (var prof in SafeDirs(userData))
                        {
                            var pn = Path.GetFileName(prof);
                            if (!pn.Equals("Default", StringComparison.OrdinalIgnoreCase) &&
                                !pn.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)) continue;
                            var bm = Path.Combine(prof, "Bookmarks");
                            if (File.Exists(bm)) list.Add(new(def.Key, bm, Path.Combine(def.Folder, name, pn, "Bookmarks")));
                        }
                    }
                    // Firefox: 프로필마다 bookmarkbackups 폴더(즐겨찾기만 담긴 백업본). places.sqlite 는 방문 기록이 섞여 제외
                    foreach (var prof in SafeDirs(Combine(dirs.RoamingAppData, @"Mozilla\Firefox\Profiles")))
                        AddTree(list, def, Path.Combine(prof, "bookmarkbackups"),
                                Path.Combine(def.Folder, "Firefox", Path.GetFileName(prof), "bookmarkbackups"));
                    break;

                case "Favorites":
                    AddTree(list, def, Path.Combine(dirs.Profile, "Favorites"), def.Folder);
                    break;

                case "StickyNotes":
                    // Windows 10/11 스티커 메모: SQLite 본 파일 + WAL·SHM 을 함께 복사해야 최근 메모까지 보존
                    var ls = Combine(dirs.LocalAppData, @"Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe\LocalState");
                    foreach (var n in new[] { "plum.sqlite", "plum.sqlite-wal", "plum.sqlite-shm" })
                        if (File.Exists(Path.Combine(ls, n))) list.Add(new(def.Key, Path.Combine(ls, n), Path.Combine(def.Folder, n)));
                    // Windows 7 시절 스티커 메모
                    var snt = Combine(dirs.RoamingAppData, @"Microsoft\Sticky Notes\StickyNotes.snt");
                    if (File.Exists(snt)) list.Add(new(def.Key, snt, Path.Combine(def.Folder, "StickyNotes.snt")));
                    break;

                case "Outlook":
                    AddFiles(list, def, Path.Combine(dirs.Documents, "Outlook Files"), Path.Combine(def.Folder, "문서_Outlook Files"), "*.pst");
                    var olLocal = Combine(dirs.LocalAppData, @"Microsoft\Outlook");
                    AddFiles(list, def, olLocal, Path.Combine(def.Folder, "AppData_Outlook"), "*.pst");
                    AddFiles(list, def, olLocal, Path.Combine(def.Folder, "AppData_Outlook"), "*.ost");
                    break;

                case CertificatesKey:
                    // NPKI 표준 위치: LocalLow\NPKI (일부 프로그램은 Roaming\NPKI)
                    AddTree(list, def, Path.Combine(dirs.LocalLow, "NPKI"), Path.Combine(def.Folder, "LocalLow_NPKI"));
                    AddTree(list, def, Path.Combine(dirs.RoamingAppData, "NPKI"), Path.Combine(def.Folder, "Roaming_NPKI"));
                    break;
            }
        }
        return list;
    }

    /// <summary>
    /// 기타 항목 백업 실행.
    /// toNas=true(NAS 직접 모드)면 인증서는 복사하지 않습니다(공용 계정 NAS 노출 방지).
    /// </summary>
    public static ExtraResult Run(BackupConfig cfg, string backupRoot, UserDirs dirs, bool toNas,
                                  Action<string> log, CancellationToken ct)
    {
        var r = new ExtraResult();
        var keys = cfg.ExtraItems.Where(k => Find(k) is not null).ToList();
        if (keys.Count == 0) return r;

        if (toNas && keys.RemoveAll(k => k.Equals(CertificatesKey, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            r.SkippedSensitive++;
            log("[보안] NAS 직접 백업 모드에서는 인증서를 복사하지 않습니다 (NAS 공용 계정으로 누구나 열람 가능).");
        }
        if (keys.Contains(CertificatesKey, StringComparer.OrdinalIgnoreCase))
            log("[보안 주의] 인증서 백업이 켜져 있습니다. USB 를 잃어버리면 인증서가 유출될 수 있으니 USB 보관에 주의하세요.");

        var files = Discover(keys, dirs);

        // 설치된 프로그램 목록: 임시 CSV 를 만든 뒤 일반 파일처럼 비교·복사
        string? programsCsv = null;
        if (keys.Contains("Programs", StringComparer.OrdinalIgnoreCase))
        {
            programsCsv = Path.Combine(Path.GetTempPath(), $"ub_programs_{Guid.NewGuid():N}.csv");
            int n = WriteInstalledPrograms(programsCsv, log);
            if (n >= 0)
            {
                files.Add(new("Programs", programsCsv, Path.Combine(Find("Programs")!.Folder, "installed_programs.csv"), Generated: true));
                log($"  설치된 프로그램 목록 {n:N0}개 수집");
            }
        }

        try
        {
            CopyAll(cfg, backupRoot, files, r, log, ct);
        }
        finally
        {
            if (programsCsv is not null) TryDelete(programsCsv);
        }

        foreach (var (item, count) in r.FilesPerItem)
            log($"  기타 항목 [{Find(item)?.Label ?? item}] {count:N0}개 파일");
        var missing = keys.Where(k => !r.FilesPerItem.ContainsKey(k)).Select(k => Find(k)!.Label).ToList();
        if (missing.Count > 0) log($"  찾지 못한 항목(이 PC 에 없음): {string.Join(", ", missing)}");
        return r;
    }


    /// <summary>
    /// 기타설정 폴더로 복사 (기타 항목·개발자 환경 공용, v1.6.0 에서 분리).
    /// f.RelPath 는 기타설정 기준 상대경로. 같은 파일은 건너뛰고, 바뀐 파일은 이전 것을 보관함으로 옮긴 뒤 교체.
    /// </summary>
    public static void CopyAll(BackupConfig cfg, string backupRoot, IEnumerable<ExtraFile> files, ExtraResult r,
                               Action<string> log, CancellationToken ct)
    {
        var root = Path.Combine(backupRoot, FolderName);
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            r.FilesPerItem[f.Item] = r.FilesPerItem.GetValueOrDefault(f.Item) + 1;
            var dest = Path.Combine(root, f.RelPath);
            try
            {
                var src = new FileInfo(f.SourcePath);
                var isGenerated = f.Generated;
                if (File.Exists(dest))
                {
                    var d = new FileInfo(dest);
                    // 프로그램 목록은 매번 새로 만들어지므로 내용(해시)으로 비교, 나머지는 크기+수정시각
                    bool same = isGenerated
                        ? d.Length == src.Length && FileOps.Sha256(dest) == FileOps.Sha256(src.FullName)
                        : d.Length == src.Length && Math.Abs((d.LastWriteTimeUtc - src.LastWriteTimeUtc).TotalSeconds) <= 2;
                    if (same) { r.Unchanged++; continue; }
                }

                // 저장 공간 확인 (드라이브 문자일 때만): Outlook .ost 처럼 수 GB 파일 대비
                if (!HasSpace(dest, src.Length, cfg.FreeSpaceReserveMb))
                {
                    r.Failed++;
                    log($"  [공간 부족-건너뜀] {f.SourcePath} ({src.Length / 1048576.0:N0} MB)");
                    continue;
                }

                // 공유 읽기로 임시 파일에 복사 → 이전 것은 보관함 → 교체
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var tmp = dest + ".partial";
                if (File.Exists(tmp)) File.Delete(tmp);
                CopyShared(src.FullName, tmp);
                if (File.Exists(dest))
                {
                    // 100MB 이상(주로 Outlook 데이터 파일)은 이전 버전을 보관함에 두지 않고 바로 교체
                    //  → 바뀔 때마다 수 GB 씩 보관함이 불어나 USB 가 가득 차는 것 방지
                    if (cfg.QuarantineEnabled && src.Length < BigFileBytes) MoveOldToQuarantine(backupRoot, dest, f.RelPath);
                    FileOps.ReplaceFile(tmp, dest);
                }
                else File.Move(tmp, dest);
                r.Copied++;
                r.CopiedBytes += src.Length;
            }
            catch (Exception ex) when (FileOps.IsLocked(ex))
            {
                r.Locked++;
                r.LockedFiles.Add(f.SourcePath);
                log($"  [잠김-건너뜀] {f.SourcePath} (사용 중인 프로그램을 닫고 다시 실행하세요)");
                TryDelete(dest + ".partial");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                r.Failed++;
                log($"  [기타 항목 실패] {f.SourcePath}: {ex.Message}");
                TryDelete(dest + ".partial");
            }
        }
    }

    /// <summary>이 크기 이상의 기타 항목은 이전 버전을 보관하지 않음 (100MB)</summary>
    public const long BigFileBytes = 100L * 1024 * 1024;

    private static bool HasSpace(string dest, long need, long reserveMb)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(dest));
            if (string.IsNullOrEmpty(root) || root.Length < 2 || root[1] != ':') return true; // UNC 등은 확인 생략
            return new DriveInfo(root).AvailableFreeSpace > need + reserveMb * 1024 * 1024;
        }
        catch { return true; }
    }

    /// <summary>
    /// 다른 프로그램이 열어 둔 파일도 읽을 수 있도록 공유 모드(ReadWrite|Delete)로 열어 복사하고 수정시각을 맞춥니다.
    /// Outlook 처럼 '읽기까지 막는' 잠금이면 IOException(32/33)이 나며, 호출부에서 잠김으로 처리합니다.
    /// </summary>
    public static void CopyShared(string src, string dest)
    {
        using (var input = new FileStream(src, FileMode.Open, FileAccess.Read,
                                          FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan))
        using (var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
            input.CopyTo(output);
        File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(src));
    }

    /// <summary>
    /// 설치된 프로그램 목록을 레지스트리(Uninstall 키: 64비트·32비트·현재 사용자)에서 읽어 CSV 로 저장.
    /// 반환: 프로그램 수, Windows 가 아니면 -1
    /// </summary>
    public static int WriteInstalledPrograms(string csvPath, Action<string> log)
    {
        if (!OperatingSystem.IsWindows()) return -1;
        var rows = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            void Read(Microsoft.Win32.RegistryKey hive, Microsoft.Win32.RegistryView view, string scope)
            {
                using var baseKey = Microsoft.Win32.RegistryKey.OpenBaseKey(hive == Microsoft.Win32.Registry.CurrentUser
                    ? Microsoft.Win32.RegistryHive.CurrentUser : Microsoft.Win32.RegistryHive.LocalMachine, view);
                using var un = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un is null) return;
                foreach (var name in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(name);
                    var display = k?.GetValue("DisplayName") as string;
                    if (string.IsNullOrWhiteSpace(display)) continue;
                    if (k!.GetValue("SystemComponent") is int sc && sc == 1) continue;   // 숨은 구성 요소 제외
                    if (k.GetValue("ParentKeyName") is string) continue;                 // 업데이트·하위 항목 제외
                    var ver = k.GetValue("DisplayVersion") as string ?? "";
                    var pub = k.GetValue("Publisher") as string ?? "";
                    var date = k.GetValue("InstallDate") as string ?? "";
                    var key = display + "|" + ver;
                    if (!rows.ContainsKey(key))
                        rows[key] = string.Join(',', BackupIndex.Csv(display.Trim()), BackupIndex.Csv(ver), BackupIndex.Csv(pub),
                                                BackupIndex.Csv(date), scope);
                }
            }
            Read(Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.RegistryView.Registry64, "전체(64비트)");
            Read(Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.RegistryView.Registry32, "전체(32비트)");
            Read(Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.RegistryView.Default, "현재 사용자");
        }
        catch (Exception ex) { log($"  [주의] 프로그램 목록 일부를 읽지 못했습니다: {ex.Message}"); }

        using var w = new StreamWriter(csvPath, false, new UTF8Encoding(true));
        w.WriteLine("프로그램,버전,게시자,설치일,범위");
        foreach (var line in rows.Values) w.WriteLine(line);
        return rows.Count;
    }

    /// <summary>바뀐 기타 항목의 이전 파일을 _삭제보관함\날짜\기타설정\... 로 이동 (30일 뒤 자동 정리)</summary>
    private static void MoveOldToQuarantine(string backupRoot, string dest, string relPath)
    {
        var qDir = Path.Combine(backupRoot, BackupEngine.QuarantineFolder, DateTime.Now.ToString("yyyy-MM-dd"),
                                FolderName, Path.GetDirectoryName(relPath) ?? "");
        Directory.CreateDirectory(qDir);
        var q = Path.Combine(qDir, Path.GetFileName(dest));
        for (int i = 1; File.Exists(q); i++)
            q = Path.Combine(qDir, $"{Path.GetFileNameWithoutExtension(dest)}_{i}{Path.GetExtension(dest)}");
        File.Move(dest, q);
    }

    /// <summary>
    /// 스테이징의 기타설정 폴더 → NAS 로 동기화 (새로 생기거나 바뀐 파일만, 인증서 폴더는 항상 제외).
    /// NAS 의 파일은 지우지 않습니다. 반환: (복사, 그대로, 실패)
    /// </summary>
    public static (int Copied, int Same, int Failed) SyncToNas(string stagingRoot, string nasRoot, int retries,
                                                               Action<string> log, CancellationToken ct)
    {
        var src = Path.Combine(stagingRoot, FolderName);
        if (!Directory.Exists(src)) return (0, 0, 0);
        int copied = 0, same = 0, failed = 0;
        // 인증서·개발자 비밀(.ssh, .env)은 NAS 금지 (v1.6.0: IsSensitiveRel 로 통일)
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var f in Directory.EnumerateFiles(src, "*", opts))
        {
            ct.ThrowIfCancellationRequested();
            if (IsSensitiveRel(Path.GetRelativePath(src, f))) continue;
            if (f.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(FileOps.ReplaceBackupSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = Path.GetRelativePath(stagingRoot, f);
            var dest = Path.Combine(nasRoot, rel);
            try
            {
                var s = new FileInfo(f);
                if (File.Exists(dest))
                {
                    var d = new FileInfo(dest);
                    if (d.Length == s.Length && Math.Abs((d.LastWriteTimeUtc - s.LastWriteTimeUtc).TotalSeconds) <= 2) { same++; continue; }
                }
                FileOps.SafeCopy(f, dest, overwriteDest: true, retries, log, ct);
                copied++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                log($"  [기타 항목 업로드 실패] {rel}: {ex.Message}");
            }
        }
        return (copied, same, failed);
    }

    /// <summary>
    /// 기타설정 기준 상대경로가 USB 전용 비밀 항목인지 (인증서, 개발환경\비밀). NAS 업로드·인수인계에서 항상 제외.
    /// "기타설정\..." 로 시작해도 판정합니다.
    /// </summary>
    public static bool IsSensitiveRel(string rel)
    {
        var parts = rel.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count > 0 && parts[0].Equals(FolderName, StringComparison.OrdinalIgnoreCase)) parts.RemoveAt(0);
        if (parts.Count == 0) return false;
        if (parts[0].Equals(CertificatesFolder, StringComparison.OrdinalIgnoreCase)) return true;
        return parts.Count >= 2 && parts[0].Equals(DevEnvBackup.FolderName, StringComparison.OrdinalIgnoreCase) &&
               parts[1].Equals(DevEnvBackup.SecretFolder, StringComparison.OrdinalIgnoreCase);
    }

    // ── 작은 도우미 ──
    internal static string Combine(string a, string windowsRel) =>
        Path.Combine(new[] { a }.Concat(windowsRel.Split('\\')).ToArray());

    internal static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : []; }
        catch { return []; }
    }

    private static void AddTree(List<ExtraFile> list, ExtraItemDef def, string dir, string relBase)
    {
        if (!Directory.Exists(dir)) return;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
                list.Add(new(def.Key, f, Path.Combine(relBase, Path.GetRelativePath(dir, f))));
        }
        catch { /* 권한 없는 폴더 */ }
    }

    private static void AddFiles(List<ExtraFile> list, ExtraItemDef def, string dir, string relBase, string pattern)
    {
        if (!Directory.Exists(dir)) return;
        try
        {
            foreach (var f in Directory.GetFiles(dir, pattern))
                list.Add(new(def.Key, f, Path.Combine(relBase, Path.GetFileName(f))));
        }
        catch { }
    }

    internal static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }
}
