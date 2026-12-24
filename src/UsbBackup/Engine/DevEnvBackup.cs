using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace UsbBackup.Engine;

/// <summary>
/// 개발자 환경 백업 (v1.6.0). 저장 위치: 백업폴더\기타설정\개발환경\
///
///  일반 항목(기본 켜짐) — NAS 업로드·인수인계 가능
///   Winget      : winget export 결과(설치 프로그램 목록 JSON, 새 PC 에서 winget import 로 재설치)
///   VSCode      : settings.json, keybindings.json, snippets\, 설치된 확장 목록(확장 자체는 복사 안 함)
///   Git         : .gitconfig 등 (URL 안에 들어 있는 아이디:토큰은 가림)
///   PowerShell  : $PROFILE 스크립트 (gstart·gend 같은 사용자 함수), 비밀번호·토큰처럼 보이는 값은 가림
///   Terminal    : Windows Terminal settings.json
///   ToolLists   : dotnet SDK·런타임, node·npm 전역 패키지, pip 목록
///   EnvVars     : 사용자·시스템 환경변수 CSV. 이름에 KEY·TOKEN·SECRET·PASSWORD 등이 있으면 값 대신 '길이+해시 앞 8자리'만 기록
///
///  비밀 항목(기본 꺼짐) — USB 1차 백업에만 저장, NAS 직접 모드·NAS 업로드·인수인계에서는 항상 제외
///   Ssh         : %USERPROFILE%\.ssh (개인 키 포함)
///   DotEnv      : 개발 폴더(DevProjectRoots)의 .env 파일 (node_modules·bin·obj·.git 은 찾지 않음)
/// </summary>
public static class DevEnvBackup
{
    public const string FolderName = "개발환경";
    public const string SecretFolder = "비밀";

    /// <summary>항목 정의 (순서 = 화면 표시 순서)</summary>
    public static readonly ExtraItemDef[] All =
    [
        new("Winget", "winget 설치 목록", "winget", false, "winget export 결과. 새 PC 에서 winget import 로 한 번에 재설치"),
        new("VSCode", "VS Code 설정·확장 목록", "VSCode", false, "settings.json, keybindings.json, snippets, 확장 목록(확장 파일은 복사 안 함)"),
        new("Git", "Git 설정", "Git", false, ".gitconfig 등. URL 안의 아이디:토큰은 가려서 저장"),
        new("PowerShell", "PowerShell 프로필($PROFILE)", "PowerShell", false, "gstart·gend 같은 사용자 함수. 비밀번호·토큰처럼 보이는 값은 가려서 저장"),
        new("Terminal", "Windows Terminal 설정", "WindowsTerminal", false, "settings.json"),
        new("ToolLists", "SDK·npm·pip 목록", "도구목록", false, "dotnet SDK·런타임, node·npm 전역 패키지, pip 패키지 목록"),
        new("EnvVars", "환경변수 (비밀값 가림)", "환경변수", false, "이름에 KEY·TOKEN·SECRET·PASSWORD 등이 있으면 값 대신 길이·해시만 기록"),
        new("Ssh", ".ssh 폴더 (개인 키) — 주의", SecretFolder + "\\ssh", true, "개인 키가 들어 있습니다. USB 에만 저장하고 NAS·인수인계에서는 항상 뺍니다"),
        new("DotEnv", ".env 파일 — 주의", SecretFolder + "\\env", true, "API 키·DB 비밀번호가 들어 있을 수 있습니다. USB 에만 저장하고 NAS·인수인계에서는 항상 뺍니다"),
    ];

    public static ExtraItemDef? Find(string key) =>
        All.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    /// <summary>찾지 않는 폴더 (용량만 크고 다시 만들 수 있음)</summary>
    public static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    { "node_modules", "bin", "obj", ".git", ".vs", ".vscode-test", "packages", "dist", "build", ".venv", "venv", "__pycache__", "out" };

    /// <summary>
    /// 외부 명령 실행기. (파일명, 인자) → 표준 출력, 실패·없음이면 null.
    /// 테스트에서는 가짜로 바꿔 끼웁니다.
    /// </summary>
    public static Func<string, string, string?> RunCommand { get; set; } = DefaultRun;

    /// <summary>환경변수 공급기 (범위, 이름, 값). 테스트에서 바꿔 끼움</summary>
    public static Func<IEnumerable<(string Scope, string Name, string Value)>> EnvSource { get; set; } = DefaultEnv;

    /// <summary>개발자 환경 백업 실행. toNas=true(NAS 직접 모드)면 비밀 항목은 건너뜀</summary>
    public static ExtraResult Run(BackupConfig cfg, string backupRoot, UserDirs dirs, bool toNas,
                                  Action<string> log, CancellationToken ct)
    {
        var r = new ExtraResult();
        var keys = cfg.DevItems.Where(k => Find(k) is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (keys.Count == 0) { log("  개발자 환경: 선택한 항목이 없습니다."); return r; }

        if (toNas && keys.RemoveAll(k => Find(k)!.Sensitive) > 0)
        {
            r.SkippedSensitive++;
            log("[보안] NAS 직접 백업 모드에서는 .ssh·.env 를 복사하지 않습니다 (공용 NAS 노출 방지).");
        }
        if (keys.Any(k => Find(k)!.Sensitive))
            log("[보안 주의] .ssh·.env 백업이 켜져 있습니다. USB 에만 저장되며 NAS 업로드·인수인계에서는 빠집니다. USB 보관에 주의하세요.");

        var temp = Path.Combine(Path.GetTempPath(), "ub_dev_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var files = Collect(keys, cfg, dirs, temp, log, ct);
            ExtraBackup.CopyAll(cfg, backupRoot, files, r, log, ct);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }

        foreach (var (item, count) in r.FilesPerItem)
            log($"  개발자 환경 [{Find(item)?.Label ?? item}] {count:N0}개 파일");
        var missing = keys.Where(k => !r.FilesPerItem.ContainsKey(k)).Select(k => Find(k)!.Label).ToList();
        if (missing.Count > 0) log($"  찾지 못한 항목(설치 안 됨 등): {string.Join(", ", missing)}");
        return r;
    }

    /// <summary>복사할 파일 목록 만들기 (원본 파일 + 임시 폴더에 만든 목록 파일). RelPath 는 기타설정 기준</summary>
    public static List<ExtraFile> Collect(IEnumerable<string> keys, BackupConfig cfg, UserDirs dirs, string temp,
                                          Action<string> log, CancellationToken ct)
    {
        var list = new List<ExtraFile>();
        string Rel(ExtraItemDef d, params string[] parts) => Path.Combine(new[] { FolderName }.Concat(d.Folder.Split('\\')).Concat(parts).ToArray());

        // 임시 파일로 만든 내용 추가 (가림 처리한 설정 파일, 명령 결과 등)
        void AddText(ExtraItemDef d, string name, string text, params string[] sub)
        {
            var tmp = Path.Combine(temp, Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(tmp, text, new UTF8Encoding(true));
            list.Add(new(d.Key, tmp, Rel(d, sub.Append(name).ToArray()), Generated: true));
        }

        foreach (var key in keys)
        {
            ct.ThrowIfCancellationRequested();
            var d = Find(key)!;
            try
            {
                switch (d.Key)
                {
                    case "Winget":
                    {
                        var outFile = Path.Combine(temp, "winget_export.json");
                        var res = RunCommand("winget", $"export -o \"{outFile}\" --include-versions --accept-source-agreements --disable-interactivity");
                        if (File.Exists(outFile)) list.Add(new(d.Key, outFile, Rel(d, "winget_packages.json"), Generated: true));
                        else if (res is null) log("  winget 을 찾지 못했습니다 (앱 설치 관리자 미설치).");
                        break;
                    }
                    case "VSCode":
                    {
                        var user = ExtraBackup.Combine(dirs.RoamingAppData, @"Code\User");
                        foreach (var n in new[] { "settings.json", "keybindings.json", "tasks.json" })
                            if (File.Exists(Path.Combine(user, n))) list.Add(new(d.Key, Path.Combine(user, n), Rel(d, n)));
                        AddTree(list, d.Key, Path.Combine(user, "snippets"), Rel(d, "snippets"));
                        // 확장 목록: 확장 폴더 이름(게시자.이름-버전)에서 만듦 → code 명령이 없어도 동작
                        var extDir = Path.Combine(dirs.Profile, ".vscode", "extensions");
                        var exts = ExtraBackup.SafeDirs(extDir).Select(Path.GetFileName)
                            .Where(n => n is not null && !n.StartsWith('.')).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                        if (exts.Count > 0)
                            AddText(d, "extensions.txt",
                                "# VS Code 확장 목록 (게시자.이름-버전). 새 PC 에서: code --install-extension 게시자.이름\n" + string.Join("\n", exts) + "\n");
                        break;
                    }
                    case "Git":
                    {
                        foreach (var (path, name) in new[]
                                 {
                                     (Path.Combine(dirs.Profile, ".gitconfig"), "gitconfig"),
                                     (Path.Combine(dirs.Profile, ".gitignore_global"), "gitignore_global"),
                                     (Path.Combine(dirs.Profile, ".config", "git", "config"), "config_git_config"),
                                     (Path.Combine(dirs.Profile, ".config", "git", "ignore"), "config_git_ignore"),
                                 })
                            if (File.Exists(path)) AddText(d, name, MaskSecrets(File.ReadAllText(path)));
                        break;
                    }
                    case "PowerShell":
                    {
                        // Windows PowerShell 5.1 과 PowerShell 7 프로필 모두
                        foreach (var sub in new[] { "WindowsPowerShell", "PowerShell" })
                        {
                            var dir = Path.Combine(dirs.Documents, sub);
                            if (!Directory.Exists(dir)) continue;
                            foreach (var f in Directory.GetFiles(dir, "*profile*.ps1"))
                                AddText(d, Path.GetFileName(f), MaskSecrets(File.ReadAllText(f)), sub);
                        }
                        break;
                    }
                    case "Terminal":
                    {
                        foreach (var (rel, name) in new[]
                                 {
                                     (@"Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json", "settings.json"),
                                     (@"Packages\Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe\LocalState\settings.json", "preview_settings.json"),
                                     (@"Microsoft\Windows Terminal\settings.json", "unpackaged_settings.json"),
                                 })
                        {
                            var p = ExtraBackup.Combine(dirs.LocalAppData, rel);
                            if (File.Exists(p)) list.Add(new(d.Key, p, Rel(d, name)));
                        }
                        break;
                    }
                    case "ToolLists":
                    {
                        foreach (var (file, args, name) in new[]
                                 {
                                     ("dotnet", "--list-sdks", "dotnet_sdks.txt"),
                                     ("dotnet", "--list-runtimes", "dotnet_runtimes.txt"),
                                     ("node", "--version", "node_version.txt"),
                                     ("npm", "ls -g --depth=0", "npm_global.txt"),
                                     ("python", "-m pip list --format=freeze", "pip_list.txt"),
                                 })
                        {
                            var outp = RunCommand(file, args);
                            if (!string.IsNullOrWhiteSpace(outp)) AddText(d, name, outp);
                        }
                        break;
                    }
                    case "EnvVars":
                    {
                        var sb = new StringBuilder("범위,이름,값\n");
                        int masked = 0;
                        foreach (var (scope, name, value) in EnvSource().OrderBy(x => x.Scope).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            var v = value;
                            if (IsSecretName(name)) { v = Fingerprint(value); masked++; }
                            sb.Append(BackupIndex.Csv(scope)).Append(',').Append(BackupIndex.Csv(name)).Append(',').Append(BackupIndex.Csv(v)).Append('\n');
                        }
                        AddText(d, "environment_variables.csv", sb.ToString());
                        if (masked > 0) log($"  환경변수 {masked}개는 비밀값으로 보고 값 대신 길이·해시만 기록했습니다.");
                        break;
                    }
                    case "Ssh":
                        AddTree(list, d.Key, Path.Combine(dirs.Profile, ".ssh"), Rel(d));
                        break;
                    case "DotEnv":
                        foreach (var rootRaw in cfg.DevProjectRoots)
                        {
                            var root = rootRaw.Replace("{USERPROFILE}", dirs.Profile, StringComparison.OrdinalIgnoreCase);
                            foreach (var f in FindDotEnv(root, ct))
                                list.Add(new(d.Key, f, Rel(d, MapPath(f))));
                        }
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log($"  [개발자 환경 실패] {d.Label}: {ex.Message}");
            }
        }
        return list;
    }

    // ───────────── 비밀값 가리기 (사용자 규칙: 비밀값은 길이·해시로만 확인) ─────────────

    private static readonly string[] SecretWords =
        ["KEY", "TOKEN", "SECRET", "PASSWORD", "PASSWD", "PWD", "CREDENTIAL", "AUTH", "PRIVATE", "CONNECTIONSTRING", "CONN_STR", "SAS"];

    /// <summary>환경변수 이름이 비밀값처럼 보이는지 (예: OPENAI_API_KEY, DB_PASSWORD, GITHUB_TOKEN)</summary>
    public static bool IsSecretName(string name)
    {
        var n = name.ToUpperInvariant();
        if (n is "PATH" or "PATHEXT" or "PSMODULEPATH") return false;
        return SecretWords.Any(w => n.Contains(w));
    }

    /// <summary>값 대신 남길 지문: 길이 + SHA-256 앞 8자리 (같은 값인지 비교만 가능)</summary>
    public static string Fingerprint(string value) =>
        $"(숨김: 길이 {value.Length}, sha256 {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..8]})";

    private static readonly Regex UrlCredential = new(@"(://)([^/\s:@]+):([^@\s/]+)@", RegexOptions.Compiled);
    private static readonly Regex Assignment = new(
        @"(?im)^(?<lead>.*?(?:password|passwd|pwd|token|secret|apikey|api_key|accesskey|access_key|private_key|credential)\w*\s*[:=]\s*)(?<q>[""']?)(?<val>[^""'\s#;]{6,})(\k<q>)",
        RegexOptions.Compiled);

    /// <summary>
    /// 설정 파일·스크립트의 비밀값 가리기: URL 안의 아이디:토큰, 'password = 값' / '$token = "값"' 형태.
    /// 완벽하지 않으므로 README 에 "비밀값은 프로필에 직접 쓰지 말 것"을 함께 안내합니다.
    /// </summary>
    public static string MaskSecrets(string text)
    {
        text = UrlCredential.Replace(text, m => $"{m.Groups[1].Value}{m.Groups[2].Value}:{Fingerprint(m.Groups[3].Value)}@");
        text = Assignment.Replace(text, m => $"{m.Groups["lead"].Value}{m.Groups["q"].Value}{Fingerprint(m.Groups["val"].Value)}{m.Groups["q"].Value}");
        return text;
    }

    // ───────────── 도우미 ─────────────

    /// <summary>개발 폴더에서 .env / .env.* 찾기 (깊이 6, 제외 폴더는 들어가지 않음)</summary>
    public static IEnumerable<string> FindDotEnv(string root, CancellationToken ct)
    {
        if (!Directory.Exists(root)) yield break;
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();
            string[] files = [], subs = [];
            try { files = Directory.GetFiles(dir, ".env*"); subs = Directory.GetDirectories(dir); } catch { }
            foreach (var f in files)
            {
                var n = Path.GetFileName(f);
                if (n.Equals(".env", StringComparison.OrdinalIgnoreCase) || n.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
                    yield return f;
            }
            if (depth >= 6) continue;
            foreach (var s in subs)
                if (!SkipDirs.Contains(Path.GetFileName(s))) stack.Push((s, depth + 1));
        }
    }

    /// <summary>절대경로 → 폴더 구조 (C:\dev\app\.env → C\dev\app\.env)</summary>
    public static string MapPath(string p) => Restorer.MapToFolder(p);

    private static void AddTree(List<ExtraFile> list, string item, string dir, string relBase)
    {
        if (!Directory.Exists(dir)) return;
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            try
            {
                foreach (var f in Directory.GetFiles(cur))
                    list.Add(new(item, f, Path.Combine(relBase, Path.GetRelativePath(dir, f))));
                foreach (var s in Directory.GetDirectories(cur))
                    if (!SkipDirs.Contains(Path.GetFileName(s))) stack.Push(s);
            }
            catch { /* 권한 없음 */ }
        }
    }

    /// <summary>기본 명령 실행기: 60초 제한, 실패하면 null</summary>
    private static string? DefaultRun(string file, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(60_000)) { try { p.Kill(true); } catch { } return null; }
            return outTask.Result;
        }
        catch { return null; } // 명령이 설치돼 있지 않음 등
    }

    /// <summary>기본 환경변수 공급기: Windows 의 사용자·시스템 환경변수</summary>
    private static IEnumerable<(string, string, string)> DefaultEnv()
    {
        var list = new List<(string, string, string)>();
        foreach (var (target, scope) in new[] { (EnvironmentVariableTarget.User, "사용자"), (EnvironmentVariableTarget.Machine, "시스템") })
        {
            try
            {
                foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables(target))
                    list.Add((scope, e.Key?.ToString() ?? "", e.Value?.ToString() ?? ""));
            }
            catch { }
        }
        return list;
    }
}
