using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace UsbBackup.Engine;

/// <summary>새 PC 시스템 설정 선택값 (관리자 권한 필요)</summary>
public sealed class PcSetupOptions
{
    /// <summary>PC 이름을 백업 때 이름으로 바꿈 (재부팅 후 적용)</summary>
    public bool RenamePc { get; init; }
    /// <summary>백업 때 로그인 이름으로 로컬 계정 만들기 (로컬 계정이었을 때만)</summary>
    public bool CreateUser { get; init; }
    /// <summary>
    /// (v2.0.0) 지금 로그인한 로컬 계정의 이름을 백업 때 이름으로 바꿈 (Rename-LocalUser).
    /// 비밀번호·사용자 폴더(C:\Users\지금이름)는 그대로이고 다음 로그인부터 새 이름이 쓰입니다
    /// </summary>
    public bool RenameCurrentUser { get; init; }
    /// <summary>만든 계정을 관리자 그룹에도 추가</summary>
    public bool AddToAdmins { get; init; }
    /// <summary>true 면 계획만 보여 주고 아무것도 바꾸지 않음</summary>
    public bool DryRun { get; init; }
}

/// <summary>설정 작업 한 개 (화면 확인창·결과 기록용). Command 에는 비밀번호가 들어가지 않음</summary>
public sealed record PcSetupAction(string Kind, string Title, string Command, string Undo, string? SkipReason)
{
    public bool WillRun => SkipReason is null;
}

/// <summary>설정 결과</summary>
public sealed class PcSetupResult
{
    public List<(PcSetupAction Action, string Result, string Note)> Rows { get; } = new();
    public int Done, Failed, Skipped;
    public bool NeedsReboot;
    public string? ReportPath;
}

/// <summary>
/// 새 PC 시스템 설정 (v1.9.0): 백업된 사용자 정보(pc_identity.json)대로
///   ① PC 이름 바꾸기 (Rename-Computer, 재부팅 후 적용)
///   ② 로컬 계정 만들기 (New-LocalUser + Users 그룹, 다음 로그인 때 비밀번호 바꾸기 강제)
/// 를 '선택한 것만' 실행합니다. 시스템을 바꾸는 작업이라:
///   - 관리자 권한에서만, 확인창에서 계획·되돌리기 방법을 보여 준 뒤 실행
///   - 이미 같은 이름이면 건너뜀, 계정이 이미 있으면 건너뜀(덮어쓰지 않음)
///   - Microsoft·도메인 계정은 만들 수 없음 → 안내만
///   - 비밀번호는 화면에서 받아 PowerShell 프로세스 환경변수로만 넘기고 저장·기록하지 않음
///   - 결과는 백업폴더\logs\pc_setup_날짜.csv (되돌리기 명령 포함)
/// </summary>
public static class PcSetup
{
    /// <summary>PowerShell 실행기 (스크립트, 추가 환경변수) → (종료코드, 출력). 테스트에서 바꿔 끼움</summary>
    public static Func<string, IDictionary<string, string>, (int Code, string Output)?> RunPowerShell { get; set; } = DefaultRunPowerShell;

    /// <summary>로컬 계정이 이미 있는지 (테스트에서 바꿔 끼움)</summary>
    public static Func<string, bool> UserExists { get; set; } = DefaultUserExists;

    /// <summary>비밀번호를 넘기는 환경변수 이름 (자식 PowerShell 에만 존재)</summary>
    public const string PasswordEnv = "UB_SETUP_PW";

    /// <summary>NetBIOS PC 이름 규칙: 1~15자, 영문·숫자·하이픈, 숫자만은 안 됨, 하이픈으로 시작·끝 안 됨</summary>
    public static string? ValidatePcName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "PC 이름이 비어 있습니다.";
        if (name.Length > 15) return $"PC 이름은 15자 이하여야 합니다: {name}";
        if (!Regex.IsMatch(name, "^[A-Za-z0-9-]+$")) return $"PC 이름은 영문·숫자·하이픈(-)만 쓸 수 있습니다: {name}";
        if (Regex.IsMatch(name, "^[0-9]+$")) return "PC 이름이 숫자로만 되어 있으면 안 됩니다.";
        if (name.StartsWith('-') || name.EndsWith('-')) return "PC 이름은 하이픈(-)으로 시작하거나 끝날 수 없습니다.";
        return null;
    }

    /// <summary>로컬 계정 이름 규칙: 1~20자, " / \ [ ] : ; | = , + * ? &lt; &gt; @ ' 불가, 마침표로 끝나면 안 됨</summary>
    public static string? ValidateUserName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "계정 이름이 비어 있습니다.";
        if (name.Length > 20) return $"로컬 계정 이름은 20자 이하여야 합니다: {name}";
        if (name.IndexOfAny("\"/\\[]:;|=,+*?<>@'".ToCharArray()) >= 0) return $"계정 이름에 쓸 수 없는 글자가 있습니다: {name}";
        if (name.EndsWith('.') || name.Trim().Length != name.Length) return "계정 이름은 공백·마침표로 끝날 수 없습니다.";
        return null;
    }

    /// <summary>
    /// 실행 계획 만들기 (아무것도 바꾸지 않음). currentPc·currentUser 는 지금 PC 값
    /// </summary>
    public static List<PcSetupAction> Plan(PcIdentity id, PcSetupOptions o, string currentPc, bool isAdmin, string? currentUser = null)
    {
        currentUser ??= Environment.UserName;
        var list = new List<PcSetupAction>();
        string? noAdmin = isAdmin ? null : "관리자 권한이 아님 (exe 를 마우스 오른쪽 → 관리자 권한으로 실행)";

        if (o.RenamePc)
        {
            var err = ValidatePcName(id.PcName);
            string? skip = err ?? (string.Equals(id.PcName, currentPc, StringComparison.OrdinalIgnoreCase) ? "이미 같은 PC 이름" : noAdmin);
            list.Add(new PcSetupAction("RenamePc", $"PC 이름 바꾸기: {currentPc} → {id.PcName} (재부팅 후 적용)",
                $"Rename-Computer -NewName '{id.PcName}' -Force",
                $"PowerShell(관리자): Rename-Computer -NewName '{currentPc}' -Force  → 재부팅", skip));
        }

        if (o.RenameCurrentUser)
        {
            var err = ValidateUserName(id.UserName);
            string? skip = err
                ?? (string.Equals(id.UserName, currentUser, StringComparison.OrdinalIgnoreCase) ? "이미 같은 계정 이름" : null)
                ?? (SafeExists(id.UserName) ? "같은 이름의 계정이 이미 있음 (건드리지 않음)" : null)
                ?? noAdmin;
            list.Add(new PcSetupAction("RenameUser",
                $"지금 계정 이름 바꾸기: {currentUser} → {id.UserName} (비밀번호·사용자 폴더 그대로, 다음 로그인부터 적용)",
                $"Rename-LocalUser -Name '{currentUser}' -NewName '{id.UserName}'",
                $"PowerShell(관리자): Rename-LocalUser -Name '{id.UserName}' -NewName '{currentUser}'", skip));
        }

        if (o.CreateUser)
        {
            var err = ValidateUserName(id.UserName);
            string? skip = err
                ?? (!id.IsLocal ? $"{id.AccountLabel}은(는) 이 프로그램이 만들 수 없습니다. Windows 설정 > 계정에서 그 계정으로 로그인하세요" : null)
                ?? (SafeExists(id.UserName) ? "같은 이름의 계정이 이미 있음 (건드리지 않음)" : null)
                ?? noAdmin;
            list.Add(new PcSetupAction("CreateUser",
                $"로컬 계정 만들기: {id.UserName}{(o.AddToAdmins ? " (관리자 그룹 포함)" : "")} — 처음 로그인 때 비밀번호를 바꾸도록 설정",
                $"New-LocalUser -Name '{id.UserName}' -Password (입력한 임시 비밀번호) ; Add-LocalGroupMember -SID S-1-5-32-545" +
                (o.AddToAdmins ? " ; Add-LocalGroupMember -SID S-1-5-32-544" : "") + $" ; net user '{id.UserName}' /logonpasswordchg:yes",
                $"PowerShell(관리자): Remove-LocalUser -Name '{id.UserName}'  (그 계정으로 로그인했다면 C:\\Users\\{id.UserName} 폴더는 직접 정리)", skip));
        }
        return list;
    }

    private static bool SafeExists(string name) { try { return UserExists(name); } catch { return false; } }

    /// <summary>계획 실행. password 는 계정 만들 때만 필요(저장·기록 안 함). reportDir 에 결과 CSV</summary>
    public static PcSetupResult Apply(PcIdentity id, PcSetupOptions o, List<PcSetupAction> plan, string? password,
                                      string? reportDir, Action<string> log, string? currentUserForApply = null)
    {
        var r = new PcSetupResult();
        foreach (var a in plan)
        {
            if (!a.WillRun) { r.Skipped++; r.Rows.Add((a, "건너뜀", a.SkipReason!)); log($"  [건너뜀] {a.Title}: {a.SkipReason}"); continue; }
            if (o.DryRun) { r.Rows.Add((a, "실행예정", a.Command)); log($"  [예정] {a.Title}"); continue; }
            log($"  실행: {a.Title}");
            (int Code, string Output)? res;
            var env = new Dictionary<string, string>();
            if (a.Kind == "RenamePc")
                res = RunPowerShell($"Rename-Computer -NewName '{id.PcName}' -Force -ErrorAction Stop", env);
            else if (a.Kind == "RenameUser")
            {
                // 표시 이름(FullName)이 비었거나 옛 이름과 같으면 새 이름으로 맞춤 (로그인 화면에 옛 이름이 남지 않게)
                var cur = (currentUserForApply ?? Environment.UserName).Replace("'", "");
                var n = id.UserName.Replace("'", "");
                var script = new StringBuilder()
                    .AppendLine("$ErrorActionPreference = 'Stop'")
                    .AppendLine($"Rename-LocalUser -Name '{cur}' -NewName '{n}'")
                    .AppendLine($"$u = Get-LocalUser -Name '{n}'")
                    .AppendLine($"if ([string]::IsNullOrEmpty($u.FullName) -or $u.FullName -eq '{cur}') {{ Set-LocalUser -Name '{n}' -FullName '{n}' }}")
                    .ToString();
                res = RunPowerShell(script, env);
            }
            else
            {
                if (string.IsNullOrEmpty(password)) { r.Failed++; r.Rows.Add((a, "실패", "임시 비밀번호를 입력하지 않음")); continue; }
                env[PasswordEnv] = password;
                var n = id.UserName;
                var desc = "UsbBackup 새 PC 복원으로 생성";
                var full = (id.EmployeeName.Length > 0 ? id.EmployeeName : n).Replace("'", "");
                var script = new StringBuilder()
                    .AppendLine("$ErrorActionPreference = 'Stop'")
                    .AppendLine($"$p = ConvertTo-SecureString $env:{PasswordEnv} -AsPlainText -Force")
                    .AppendLine($"Remove-Item Env:{PasswordEnv}")
                    .AppendLine($"New-LocalUser -Name '{n}' -Password $p -FullName '{full}' -Description '{desc}' | Out-Null")
                    .AppendLine($"Add-LocalGroupMember -SID 'S-1-5-32-545' -Member '{n}'")
                    .AppendLine(o.AddToAdmins ? $"Add-LocalGroupMember -SID 'S-1-5-32-544' -Member '{n}'" : "")
                    .AppendLine($"net user '{n}' /logonpasswordchg:yes | Out-Null")
                    .ToString();
                res = RunPowerShell(script, env);
            }
            if (res is { Code: 0 })
            {
                r.Done++; r.Rows.Add((a, "완료", ""));
                if (a.Kind is "RenamePc" or "RenameUser") r.NeedsReboot = true;
            }
            else
            {
                r.Failed++;
                // 오류 메시지에 비밀번호가 섞이지 않도록 한 번 더 지움
                var why = res is null ? "PowerShell 을 실행할 수 없음" : Mask(res.Value.Output, password).Trim();
                r.Rows.Add((a, "실패", why.Length > 300 ? why[..300] : why));
                log($"  [실패] {a.Title}: {why}");
            }
        }
        r.ReportPath = SaveReport(id, r, reportDir, o.DryRun, log);
        return r;
    }

    private static string Mask(string s, string? pw) => string.IsNullOrEmpty(pw) ? s : s.Replace(pw, "(숨김)");

    private static string? SaveReport(PcIdentity id, PcSetupResult r, string? dir, bool dry, Action<string> log)
    {
        foreach (var d in new[] { dir, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UsbBackup_복원기록") })
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            try
            {
                Directory.CreateDirectory(d);
                var path = Path.Combine(d, $"pc_setup_{DateTime.Now:yyyyMMdd_HHmmss}{(dry ? "_preview" : "")}.csv");
                using var w = new StreamWriter(path, false, new UTF8Encoding(true));
                w.WriteLine("작업,결과,내용,되돌리기,비고");
                foreach (var (a, res, note) in r.Rows)
                    w.WriteLine(string.Join(',', BackupIndex.Csv(a.Kind), BackupIndex.Csv(res), BackupIndex.Csv(a.Title), BackupIndex.Csv(a.Undo), BackupIndex.Csv(note)));
                w.WriteLine(string.Join(',', "정보", "", BackupIndex.Csv(id.Summary), "", BackupIndex.Csv($"백업 {id.BackupTime:yyyy-MM-dd HH:mm}")));
                return path;
            }
            catch { }
        }
        log("[주의] 설정 결과 기록을 저장하지 못했습니다.");
        return null;
    }

    // ───────────── 기본 구현 (Windows) ─────────────

    private static (int, string)? DefaultRunPowerShell(string script, IDictionary<string, string> env)
    {
        try
        {
            // 스크립트는 -EncodedCommand 로 넘겨 따옴표·한글 문제를 피함. 비밀번호는 환경변수로만 (명령줄·로그에 안 남음)
            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {encoded}")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            using var p = Process.Start(psi);
            if (p is null) return null;
            var so = p.StandardOutput.ReadToEndAsync();
            var se = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120_000)) { try { p.Kill(true); } catch { } return (-1, "시간 초과"); }
            return (p.ExitCode, (so.Result + "\n" + se.Result).Trim());
        }
        catch { return null; }
    }

    private static bool DefaultUserExists(string name)
    {
        var r = DefaultRunPowerShell($"if (Get-LocalUser -Name '{name.Replace("'", "")}' -ErrorAction SilentlyContinue) {{ exit 0 }} else {{ exit 1 }}",
                                     new Dictionary<string, string>());
        return r is { Item1: 0 };
    }
}
