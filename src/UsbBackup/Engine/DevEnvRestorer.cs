using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>기존 파일·환경변수가 있을 때 처리 방법</summary>
public enum ExistingPolicy
{
    /// <summary>건너뜀 (기본, 아무것도 바꾸지 않음)</summary>
    Skip,
    /// <summary>기존 파일을 이름.bak_날짜시각 으로 보관한 뒤 교체 (환경변수는 이전 값을 CSV 에 기록 후 교체)</summary>
    BackupAndReplace,
}

/// <summary>개발자 환경 복원 선택값</summary>
public sealed class DevRestoreOptions
{
    /// <summary>복원 원본: backup_index.csv 가 있는 백업 폴더 (안에 기타설정\개발환경 이 있어야 함)</summary>
    public required string BackupRoot { get; init; }

    /// <summary>원본이 NAS 인지 (true 면 비밀 항목 .ssh·.env 복원 거부)</summary>
    public bool SourceIsNas { get; init; }

    /// <summary>복원할 항목 (DevEnvRestorer.Items 의 Key). 명령 항목(WingetImport, VSCodeExtensions)도 여기서 고름</summary>
    public string[] Items { get; init; } = [];

    /// <summary>적용할 환경변수 이름 (EnvVars 항목을 골랐을 때만, 목록에서 고른 것만 적용)</summary>
    public string[] EnvNames { get; init; } = [];

    public ExistingPolicy Existing { get; init; } = ExistingPolicy.Skip;

    /// <summary>true 면 아무것도 바꾸지 않고 대상 목록·실행될 명령만 보여 줌 (미리보기)</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// (v1.8.0) 옛 사용자 경로 → 현재 사용자 경로 바꾸기. null 이면 바꾸지 않음(미리보기에 '옛 경로 N곳'만 안내).
    /// 대상: 텍스트 설정 파일(settings.json·프로필·.gitconfig·ssh config 등), .env 원래 위치, 환경변수 값(PATH 등)
    /// </summary>
    public PathMapping? UserMap { get; init; }
}

/// <summary>복원 결과 한 줄 (CSV·미리보기 표시용)</summary>
public sealed record DevRestoreRow(string Item, string Result, string Source, string Target, string Note);

/// <summary>개발자 환경 복원 결과</summary>
public sealed class DevRestoreResult
{
    public int Restored, Replaced, Skipped, Same, Failed, Commands, CommandFailed, Blocked;
    /// <summary>(v1.8.0) 사용자 경로를 바꾼 파일·변수 수와 바꾼 곳 수 합계</summary>
    public int MappedItems, MappedPlaces;
    /// <summary>(v1.8.0) 바꾸기를 끈 상태에서 옛 사용자 경로가 남는 곳 수 (미리보기 안내)</summary>
    public int OldPathLeft;
    /// <summary>(v1.8.0) 백업에서 찾은 옛 사용자 폴더 (현재와 다를 때만)</summary>
    public string? DetectedOldProfile;
    public List<DevRestoreRow> Rows { get; } = new();
    public List<string> PlannedCommands { get; } = new();
    public string? ReportPath;
}

/// <summary>백업에서 찾은 환경변수 한 줄 (화면 선택 목록용)</summary>
public sealed record EnvEntry(string Scope, string Name, string Value, bool Masked);

/// <summary>
/// 개발자 환경 복원 (v1.7.0). 백업폴더\기타설정\개발환경 → 이 PC 의 원래 위치.
///   - 항목별로 골라서 복원 (VS Code 설정, Git, PowerShell 프로필, 터미널, .ssh, .env, 환경변수)
///   - 프로그램 재설치(winget import)·VS Code 확장 설치는 별도 항목으로 골라야만 실행
///   - 기존 파일: 건너뜀(기본) 또는 .bak_날짜시각 으로 보관 후 교체. 내용이 같으면 손대지 않음
///   - 비밀 항목(.ssh, .env)은 USB 1차 백업에서만 복원 (NAS 원본이면 거부. NAS 에는 애초에 올라가지 않음)
///   - 환경변수는 자동 적용하지 않음: 목록에서 고른 이름만 적용, 가려진 값(비밀값)은 적용 불가
///   - 미리보기(DryRun): 대상 목록과 실행될 명령만 보여 주고 아무것도 바꾸지 않음
///   - 결과: logs\dev_restore_날짜.csv
/// </summary>
public static class DevEnvRestorer
{
    /// <summary>복원 항목 (순서 = 화면 표시 순서). Command=true 는 외부 명령 실행 항목</summary>
    public static readonly (string Key, string Label, bool Secret, bool Command, string Tip)[] Items =
    [
        ("VSCode", "VS Code 설정 (settings·keybindings·tasks·snippets)", false, false, "%APPDATA%\\Code\\User 로 복원"),
        ("Git", "Git 설정 (.gitconfig 등)", false, false, "가려진 토큰은 복원 후 다시 입력해야 합니다"),
        ("PowerShell", "PowerShell 프로필", false, false, "문서\\WindowsPowerShell, 문서\\PowerShell 로 복원. 가려진 값은 다시 입력"),
        ("Terminal", "Windows Terminal 설정", false, false, "터미널이 설치돼 있어야 합니다"),
        ("EnvVars", "환경변수 (목록에서 고른 것만)", false, false, "가려진 비밀값은 적용할 수 없습니다"),
        ("WingetImport", "프로그램 재설치 (winget import)", false, true, "백업한 winget 목록으로 프로그램을 설치합니다. 시간이 오래 걸릴 수 있습니다"),
        ("VSCodeExtensions", "VS Code 확장 설치 (code --install-extension)", false, true, "VS Code 가 설치돼 있어야 합니다"),
        ("Ssh", ".ssh 폴더 (개인 키) — USB 백업에서만", true, false, "%USERPROFILE%\\.ssh 로 복원"),
        ("DotEnv", ".env 파일 — USB 백업에서만", true, false, "원래 프로젝트 폴더로 복원"),
    ];

    /// <summary>외부 명령 실행기 (파일, 인자, 제한시간 분) → (종료코드, 출력), 실행 못 하면 null. 테스트에서 바꿔 끼움</summary>
    public static Func<string, string, int, (int Code, string Output)?> RunCommand { get; set; } = DefaultRun;

    /// <summary>환경변수 읽기·쓰기 (범위 "사용자"/"시스템", 이름, 값). 테스트에서 바꿔 끼움</summary>
    public static Func<string, string, string?> GetEnv { get; set; } = DefaultGetEnv;
    public static Action<string, string, string> SetEnv { get; set; } = DefaultSetEnv;

    public static string DevRoot(string backupRoot) => Path.Combine(backupRoot, ExtraBackup.FolderName, DevEnvBackup.FolderName);

    /// <summary>백업에 들어 있는 항목과 파일 수 (화면에서 없는 항목은 끄기 위해)</summary>
    public static Dictionary<string, int> Inspect(string backupRoot)
    {
        var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var dev = DevRoot(backupRoot);
        int Count(params string[] rel)
        {
            var p = Path.Combine(new[] { dev }.Concat(rel).ToArray());
            if (File.Exists(p)) return 1;
            return Directory.Exists(p) ? Directory.GetFiles(p, "*", SearchOption.AllDirectories).Length : 0;
        }
        d["VSCode"] = new[] { "settings.json", "keybindings.json", "tasks.json" }.Sum(n => Count("VSCode", n)) + Count("VSCode", "snippets");
        d["VSCodeExtensions"] = ReadExtensions(backupRoot).Count;
        d["Git"] = Count("Git");
        d["PowerShell"] = Count("PowerShell");
        d["Terminal"] = Count("WindowsTerminal");
        d["WingetImport"] = Count("winget", "winget_packages.json");
        d["EnvVars"] = ReadEnv(backupRoot).Count;
        d["Ssh"] = Count(DevEnvBackup.SecretFolder, "ssh");
        d["DotEnv"] = Count(DevEnvBackup.SecretFolder, "env");
        return d;
    }

    /// <summary>백업된 환경변수 목록 (가려진 값 표시 포함)</summary>
    public static List<EnvEntry> ReadEnv(string backupRoot)
    {
        var p = Path.Combine(DevRoot(backupRoot), "환경변수", "environment_variables.csv");
        var list = new List<EnvEntry>();
        if (!File.Exists(p)) return list;
        foreach (var line in File.ReadLines(p, Encoding.UTF8).Skip(1))
        {
            var f = BackupIndex.ParseCsvLine(line);
            if (f.Count < 3 || f[1].Length == 0) continue;
            list.Add(new EnvEntry(f[0], f[1], f[2], f[2].StartsWith("(숨김:")));
        }
        return list;
    }

    /// <summary>VS Code 확장 ID 목록 (extensions.txt 의 '게시자.이름-버전' → '게시자.이름')</summary>
    public static List<string> ReadExtensions(string backupRoot)
    {
        var p = Path.Combine(DevRoot(backupRoot), "VSCode", "extensions.txt");
        if (!File.Exists(p)) return [];
        return File.ReadLines(p).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(ExtensionId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>"ms-dotnettools.csharp-2.50.0" → "ms-dotnettools.csharp" (마지막 '-숫자…' 버전 꼬리 제거)</summary>
    public static string ExtensionId(string folderName)
    {
        var m = System.Text.RegularExpressions.Regex.Match(folderName, @"^(?<id>.+?)-\d+(\.\d+)*([-+].*)?$");
        return m.Success ? m.Groups["id"].Value : folderName;
    }

    /// <summary>NAS 경로인지 대략 판단 (UNC 이거나 설정의 NAS 경로 아래)</summary>
    public static bool LooksLikeNas(string root, BackupConfig cfg)
    {
        if (root.StartsWith(@"\\")) return true;
        var nas = BackupConfig.NormalizeNasPath(cfg.NasPath);
        return nas.Length > 0 && Path.GetFullPath(root).StartsWith(Path.GetFullPath(nas), StringComparison.OrdinalIgnoreCase);
    }

    public static DevRestoreResult Run(DevRestoreOptions o, UserDirs dirs, Action<string> log, CancellationToken ct)
    {
        var r = new DevRestoreResult();
        var dev = DevRoot(o.BackupRoot);
        if (!Directory.Exists(dev))
            throw new DirectoryNotFoundException($"개발자 환경 백업이 없습니다: {dev}  (먼저 실행 단계 ③ 개발자 환경을 체크해 백업하세요)");

        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        // (v1.8.0) 옛 사용자 경로: 바꾸기를 켰으면 그 값, 껐으면 찾기만 해서 미리보기에 '남는 곳' 안내
        var map = o.UserMap;
        r.DetectedOldProfile = map?.OldProfile ?? UserPathMap.PickOld(UserPathMap.DetectFor(o.BackupRoot, dev: true), dirs.Profile);
        var tempDir = Path.Combine(Path.GetTempPath(), "UsbBackup_devmap_" + Guid.NewGuid().ToString("N"));
        if (map is not null) log($"사용자 경로 바꾸기: {map}");
        else if (r.DetectedOldProfile is not null)
            log($"[안내] 백업의 사용자 폴더는 {r.DetectedOldProfile}, 지금은 {dirs.Profile} 입니다. 설정 안 경로를 바꾸려면 '사용자 경로 바꾸기'를 켜세요(--map-user auto).");
        var picked = new HashSet<string>(o.Items, StringComparer.OrdinalIgnoreCase);
        log($"개발자 환경 복원{(o.DryRun ? " 미리보기 (아무것도 바꾸지 않음)" : "")}: {dev}");
        log($"기존 파일 처리: {(o.Existing == ExistingPolicy.Skip ? "건너뜀" : "이름.bak_날짜 로 보관 후 교체")}");

        // 파일 하나 복원 (공통 규칙: 같으면 그대로, 다르면 정책대로)
        void RestoreFile(string item, string src, string dest)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // (v1.8.0) 사용자 경로 바꾸기: 텍스트 파일이면 바꾼 내용을 임시 파일로 만들어 그것을 복사 (백업 원본은 그대로)
                var copyFrom = src;
                var mapNote = "";
                System.Text.Encoding? enc = null;
                var text = (map is not null || r.DetectedOldProfile is not null) ? UserPathMap.TryReadText(src, out enc) : null;
                if (text is not null && map is not null)
                {
                    var (mapped, n) = UserPathMap.ReplaceInText(text, map);
                    if (n > 0)
                    {
                        Directory.CreateDirectory(tempDir);
                        copyFrom = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + Path.GetExtension(src));
                        File.WriteAllText(copyFrom, mapped, enc!);
                        r.MappedItems++; r.MappedPlaces += n;
                        mapNote = $"사용자 경로 {n}곳 바꿈{(o.DryRun ? "(예정)" : "")}: {map}";
                    }
                }
                else if (text is not null && r.DetectedOldProfile is not null)
                {
                    var n = UserPathMap.CountIn(text, r.DetectedOldProfile);
                    if (n > 0) { r.OldPathLeft += n; mapNote = $"옛 사용자 경로 {n}곳 그대로({r.DetectedOldProfile}) — 바꾸기 꺼짐"; }
                }
                string Note(string s) => s.Length == 0 ? mapNote : mapNote.Length == 0 ? s : s + " / " + mapNote;

                if (File.Exists(dest))
                {
                    if (FileOps.Sha256(dest) == FileOps.Sha256(copyFrom)) { r.Same++; r.Rows.Add(new(item, "같음", src, dest, Note("이미 같은 내용"))); return; }
                    if (o.Existing == ExistingPolicy.Skip) { r.Skipped++; r.Rows.Add(new(item, "건너뜀", src, dest, Note("기존 파일 있음(덮어쓰지 않음)"))); return; }
                    var bak = $"{dest}.bak_{stamp}";
                    if (o.DryRun) { r.Replaced++; r.Rows.Add(new(item, "교체예정", src, dest, Note($"기존 파일 → {Path.GetFileName(bak)}"))); return; }
                    File.Move(dest, bak);
                    try { FileOps.SafeCopy(copyFrom, dest, overwriteDest: false, 1, log, ct); }
                    catch { try { if (!File.Exists(dest)) File.Move(bak, dest); } catch { } throw; }
                    r.Replaced++; r.Rows.Add(new(item, "교체", src, dest, Note($"기존 파일 보관: {Path.GetFileName(bak)}")));
                }
                else
                {
                    if (o.DryRun) { r.Restored++; r.Rows.Add(new(item, "복원예정", src, dest, Note(""))); return; }
                    FileOps.SafeCopy(copyFrom, dest, overwriteDest: false, 1, log, ct);
                    r.Restored++; r.Rows.Add(new(item, "복원", src, dest, Note("")));
                }
                if (!o.DryRun && (item is "Git" or "PowerShell") && File.ReadAllText(dest).Contains("(숨김:"))
                    log($"  [안내] {dest} 에 가려진 값(숨김)이 있습니다. 토큰·비밀번호는 다시 입력하세요.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                r.Failed++; r.Rows.Add(new(item, "실패", src, dest, ex.Message));
                log($"  [복원 실패] {dest}: {ex.Message}");
            }
        }

        void RestoreTree(string item, string srcDir, string destDir)
        {
            if (!Directory.Exists(srcDir)) return;
            foreach (var f in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
                RestoreFile(item, f, Path.Combine(destDir, Path.GetRelativePath(srcDir, f)));
        }

        void Blocked(string item, string why) { r.Blocked++; r.Rows.Add(new(item, "차단", "", "", why)); log($"  [차단] {item}: {why}"); }

        foreach (var (key, label, secret, _, _) in Items)
        {
            if (!picked.Contains(key)) continue;
            ct.ThrowIfCancellationRequested();
            log($"── {label}");
            if (secret && o.SourceIsNas) { Blocked(key, "비밀 항목은 USB 1차 백업에서만 복원할 수 있습니다 (NAS 원본)"); continue; }
            switch (key)
            {
                case "VSCode":
                {
                    var user = ExtraBackup.Combine(dirs.RoamingAppData, @"Code\User");
                    foreach (var n in new[] { "settings.json", "keybindings.json", "tasks.json" })
                    {
                        var s = Path.Combine(dev, "VSCode", n);
                        if (File.Exists(s)) RestoreFile(key, s, Path.Combine(user, n));
                    }
                    RestoreTree(key, Path.Combine(dev, "VSCode", "snippets"), Path.Combine(user, "snippets"));
                    break;
                }
                case "Git":
                    foreach (var (name, target) in new[]
                             {
                                 ("gitconfig", Path.Combine(dirs.Profile, ".gitconfig")),
                                 ("gitignore_global", Path.Combine(dirs.Profile, ".gitignore_global")),
                                 ("config_git_config", Path.Combine(dirs.Profile, ".config", "git", "config")),
                                 ("config_git_ignore", Path.Combine(dirs.Profile, ".config", "git", "ignore")),
                             })
                    {
                        var s = Path.Combine(dev, "Git", name);
                        if (File.Exists(s)) RestoreFile(key, s, target);
                    }
                    break;
                case "PowerShell":
                    foreach (var sub in new[] { "WindowsPowerShell", "PowerShell" })
                        RestoreTree(key, Path.Combine(dev, "PowerShell", sub), Path.Combine(dirs.Documents, sub));
                    break;
                case "Terminal":
                    foreach (var (name, rel) in new[]
                             {
                                 ("settings.json", @"Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState"),
                                 ("preview_settings.json", @"Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState"),
                                 ("unpackaged_settings.json", @"Microsoft\Windows Terminal"),
                             })
                    {
                        var s = Path.Combine(dev, "WindowsTerminal", name);
                        if (!File.Exists(s)) continue;
                        var dir = ExtraBackup.Combine(dirs.LocalAppData, rel);
                        // 스토어판 터미널은 패키지 폴더가 있어야(=설치돼 있어야) 설정을 넣을 수 있음
                        if (rel.StartsWith("Packages") && !Directory.Exists(Path.GetDirectoryName(dir)))
                        { r.Skipped++; r.Rows.Add(new(key, "건너뜀", s, dir, "Windows Terminal 이 설치돼 있지 않음")); continue; }
                        RestoreFile(key, s, Path.Combine(dir, "settings.json"));
                    }
                    break;
                case "Ssh":
                    RestoreTree(key, Path.Combine(dev, DevEnvBackup.SecretFolder, "ssh"), Path.Combine(dirs.Profile, ".ssh"));
                    break;
                case "DotEnv":
                {
                    var envDir = Path.Combine(dev, DevEnvBackup.SecretFolder, "env");
                    if (!Directory.Exists(envDir)) break;
                    foreach (var f in Directory.GetFiles(envDir, "*", SearchOption.AllDirectories))
                    {
                        // (v1.8.0) 원래 위치가 옛 사용자 폴더 아래면 현재 사용자 폴더로
                        var original = UserPathMap.MapPath(UnmapPath(Path.GetRelativePath(envDir, f)), map);
                        var root = Path.GetPathRoot(original);
                        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                        { r.Failed++; r.Rows.Add(new(key, "실패", f, original, "원래 드라이브가 이 PC 에 없음")); continue; }
                        RestoreFile(key, f, original);
                    }
                    break;
                }
                case "EnvVars":
                    RestoreEnv(o, r, stamp, log, map);
                    break;
                case "WingetImport":
                {
                    var file = Path.Combine(dev, "winget", "winget_packages.json");
                    if (!File.Exists(file)) { r.Skipped++; r.Rows.Add(new(key, "건너뜀", "", "", "winget 목록 백업 없음")); break; }
                    RunCmd(key, "winget", $"import -i \"{file}\" --accept-package-agreements --accept-source-agreements --ignore-unavailable --disable-interactivity", 120, o, r, log);
                    break;
                }
                case "VSCodeExtensions":
                {
                    var ids = ReadExtensions(o.BackupRoot);
                    if (ids.Count == 0) { r.Skipped++; r.Rows.Add(new(key, "건너뜀", "", "", "확장 목록 백업 없음")); break; }
                    foreach (var id in ids)
                    {
                        ct.ThrowIfCancellationRequested();
                        RunCmd(key, "code", $"--install-extension {id}", 10, o, r, log);
                    }
                    break;
                }
            }
        }

        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        if (map is not null) log($"사용자 경로 바꿈{(o.DryRun ? " 예정" : "")}: {r.MappedItems}개 항목, {r.MappedPlaces}곳");
        else if (r.OldPathLeft > 0) log($"[안내] 바꾸기를 끈 상태라 옛 사용자 경로 {r.OldPathLeft}곳이 그대로 복원됩니다.");

        // SDK·npm·pip 목록은 참고용 (자동 설치하지 않음): 있으면 위치만 안내
        var tl = Path.Combine(dev, "도구목록");
        if (Directory.Exists(tl)) log($"  참고: SDK·npm·pip 목록은 {tl} 에 있습니다 (자동 설치하지 않음).");

        log("──────────── 개발자 환경 복원 결과 ────────────");
        log($"{(o.DryRun ? "복원 예정" : "복원")} {r.Restored} / {(o.DryRun ? "교체 예정" : "교체(.bak 보관)")} {r.Replaced} / 같음 {r.Same} / " +
            $"건너뜀 {r.Skipped} / 차단 {r.Blocked} / 실패 {r.Failed} / 명령 {(o.DryRun ? "예정 " + r.PlannedCommands.Count : $"{r.Commands} (실패 {r.CommandFailed})")}");
        if (o.DryRun && r.PlannedCommands.Count > 0)
        {
            log("실행될 명령:");
            foreach (var c in r.PlannedCommands.Take(50)) log("  " + c);
            if (r.PlannedCommands.Count > 50) log($"  … 외 {r.PlannedCommands.Count - 50}개");
        }
        r.ReportPath = SaveReport(o, r, log);
        if (r.ReportPath is not null) log($"결과 보고서: {r.ReportPath}");
        return r;
    }

    /// <summary>환경변수: 고른 이름만, 가려진 값은 거부, 기존 값이 다르면 정책대로</summary>
    private static void RestoreEnv(DevRestoreOptions o, DevRestoreResult r, string stamp, Action<string> log, PathMapping? map)
    {
        var all = ReadEnv(o.BackupRoot);
        var wanted = new HashSet<string>(o.EnvNames, StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) { log("  환경변수: 고른 이름이 없어 적용하지 않습니다 (자동 적용 안 함)."); return; }
        foreach (var e0 in all.Where(x => wanted.Contains(x.Name)))
        {
            var e = e0;
            var label = $"[{e.Scope}] {e.Name}";
            if (e.Masked) { r.Blocked++; r.Rows.Add(new("EnvVars", "차단", label, "", "비밀값이라 백업에 원문이 없음 — 직접 입력하세요")); continue; }
            // (v1.8.0) 값 안의 옛 사용자 경로(PATH 등)를 현재 사용자 경로로
            var (value, mapped) = UserPathMap.ReplaceInText(e.Value, map);
            var mapNote = mapped > 0 ? $"사용자 경로 {mapped}곳 바꿈" : "";
            if (mapped > 0) { r.MappedItems++; r.MappedPlaces += mapped; }
            else if (map is null && r.DetectedOldProfile is not null && UserPathMap.CountIn(e.Value, r.DetectedOldProfile) is var left and > 0)
            { r.OldPathLeft += left; mapNote = $"옛 사용자 경로 {left}곳 그대로 — 바꾸기 꺼짐"; }
            e = e with { Value = value };
            string? cur = null;
            try { cur = GetEnv(e.Scope, e.Name); } catch { }
            if (cur == e.Value) { r.Same++; r.Rows.Add(new("EnvVars", "같음", label, e.Value, mapNote)); continue; }
            if (cur is not null && o.Existing == ExistingPolicy.Skip)
            { r.Skipped++; r.Rows.Add(new("EnvVars", "건너뜀", label, e.Value, string.Join(" / ", new[] { "이미 다른 값이 있음(덮어쓰지 않음)", mapNote }.Where(x => x.Length > 0)))); continue; }
            var note = string.Join(" / ", new[] { cur is null ? "" : $"이전 값: {(DevEnvBackup.IsSecretName(e.Name) ? DevEnvBackup.Fingerprint(cur) : cur)}", mapNote }.Where(x => x.Length > 0));
            if (o.DryRun) { if (cur is null) r.Restored++; else r.Replaced++; r.Rows.Add(new("EnvVars", cur is null ? "적용예정" : "교체예정", label, e.Value, note)); continue; }
            try
            {
                SetEnv(e.Scope, e.Name, e.Value);
                if (cur is null) r.Restored++; else r.Replaced++;
                r.Rows.Add(new("EnvVars", cur is null ? "적용" : "교체", label, e.Value, note)); // 이전 값은 보고서에 남김(되돌리기용)
            }
            catch (Exception ex)
            {
                r.Failed++; r.Rows.Add(new("EnvVars", "실패", label, e.Value, ex.Message +
                    (e.Scope == "시스템" ? " (시스템 환경변수는 관리자 권한 필요)" : "")));
            }
        }
        foreach (var n in wanted.Where(n => !all.Any(e => e.Name.Equals(n, StringComparison.OrdinalIgnoreCase))))
        { r.Skipped++; r.Rows.Add(new("EnvVars", "건너뜀", n, "", "백업에 없는 이름")); }
        if (!o.DryRun) log("  [안내] 환경변수는 새로 연 프로그램·터미널부터 적용됩니다.");
    }

    private static void RunCmd(string item, string file, string args, int timeoutMin, DevRestoreOptions o, DevRestoreResult r, Action<string> log)
    {
        var cmd = $"{file} {args}";
        r.PlannedCommands.Add(cmd);
        if (o.DryRun) { r.Rows.Add(new(item, "명령예정", "", "", cmd)); return; }
        log($"  실행: {cmd}");
        var res = RunCommand(file, args, timeoutMin);
        r.Commands++;
        if (res is { Code: 0 }) r.Rows.Add(new(item, "명령완료", "", "", cmd));
        else
        {
            r.CommandFailed++;
            var why = res is null ? $"{file} 를 실행할 수 없음(설치·PATH 확인)" : $"종료 코드 {res.Value.Code}";
            r.Rows.Add(new(item, "명령실패", "", "", $"{cmd} — {why}"));
            log($"  [명령 실패] {cmd}: {why}");
        }
    }

    /// <summary>백업 폴더 구조 → 원래 경로 (C\dev\app\.env → C:\dev\app\.env, UNC\서버\공유\… → \\서버\공유\…)</summary>
    public static string UnmapPath(string rel)
    {
        var parts = rel.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return rel;
        if (parts[0].Equals("UNC", StringComparison.OrdinalIgnoreCase)) return @"\\" + string.Join('\\', parts.Skip(1));
        if (parts[0].Length == 1 && char.IsLetter(parts[0][0]))
        {
            if (OperatingSystem.IsWindows()) return parts[0].ToUpperInvariant() + ":\\" + string.Join('\\', parts.Skip(1));
        }
        // Windows 가 아닌 환경(테스트): 절대경로 /a/b 로
        return Path.DirectorySeparatorChar + string.Join(Path.DirectorySeparatorChar, parts);
    }

    private static string? SaveReport(DevRestoreOptions o, DevRestoreResult r, Action<string> log)
    {
        var name = $"dev_restore_{DateTime.Now:yyyyMMdd_HHmmss}{(o.DryRun ? "_preview" : "")}.csv";
        foreach (var dir in new[] { Path.Combine(o.BackupRoot, "logs"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UsbBackup_복원기록") })
        {
            try
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, name);
                using var w = new StreamWriter(path, false, new UTF8Encoding(true));
                w.WriteLine("항목,결과,백업(원본),복원 위치/값,비고");
                foreach (var row in r.Rows)
                    w.WriteLine(string.Join(',', BackupIndex.Csv(row.Item), BackupIndex.Csv(row.Result), BackupIndex.Csv(row.Source),
                        BackupIndex.Csv(row.Target), BackupIndex.Csv(row.Note)));
                return path;
            }
            catch { }
        }
        log("[주의] 복원 결과 보고서를 저장할 곳이 없습니다.");
        return null;
    }

    // ───────────── 기본 구현 (Windows) ─────────────

    private static (int, string)? DefaultRun(string file, string args, int timeoutMin)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            // VS Code 의 code 명령은 code.cmd 라서 셸을 거쳐야 실행됨
            if (OperatingSystem.IsWindows() && file == "code") { psi.FileName = "cmd.exe"; psi.Arguments = $"/c code {args}"; }
            using var p = Process.Start(psi);
            if (p is null) return null;
            var o = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMin * 60_000)) { try { p.Kill(true); } catch { } return (-1, "시간 초과"); }
            return (p.ExitCode, o.Result);
        }
        catch { return null; }
    }

    private static EnvironmentVariableTarget Target(string scope) =>
        scope == "시스템" ? EnvironmentVariableTarget.Machine : EnvironmentVariableTarget.User;

    private static string? DefaultGetEnv(string scope, string name) => Environment.GetEnvironmentVariable(name, Target(scope));
    private static void DefaultSetEnv(string scope, string name, string value) => Environment.SetEnvironmentVariable(name, value, Target(scope));
}
