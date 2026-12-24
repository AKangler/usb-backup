using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace UsbBackup.Platform;

/// <summary>
/// 백업 실행을 방해하는 요소를 "안전한 방식으로" 정리하는 도우미.
///
/// ※ 백신 프로세스를 강제 종료/비활성화하지 않는 이유
///   - 백신을 끄는 프로그램은 그 자체가 악성코드 행위로 분류되어 즉시 차단·격리됩니다.
///   - Windows Defender 는 변조 방지(Tamper Protection)로 실시간 보호 해제를 막고,
///     알약·V3 등 제3자 백신은 외부 프로그램이 끌 수 있는 공식 API 를 제공하지 않습니다.
///   → 대신 "실행 중에만 Defender 예외 경로 등록 → 끝나면 원래대로 제거" 방식을 씁니다.
///     이 방식은 Microsoft 공식 cmdlet(Add-MpPreference / Remove-MpPreference)을 사용합니다.
/// </summary>
public static class SystemGuard
{
    /// <summary>관리자 권한으로 실행 중인지</summary>
    public static bool IsAdministrator()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// (v1.9.0) 지금 계정이 관리자 그룹 소속인지 (UAC 로 권한 상승 전이어도 그룹 소속이면 true)
    /// </summary>
    public static bool IsAdminGroupMember()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator)
                   || (id.Groups?.Any(g => g.Equals(admins)) ?? false);
        }
        catch { return false; }
    }

    /// <summary>
    /// (v1.9.0) 지금 계정 종류: Domain(회사 도메인) / Microsoft(Microsoft 계정) / Local(로컬) / Unknown.
    /// 도메인 = 사용자 도메인이 PC 이름과 다름. 로컬·Microsoft 구분은 Get-LocalUser 의 PrincipalSource 사용
    /// (https://learn.microsoft.com/powershell/module/microsoft.powershell.localaccounts/get-localuser)
    /// </summary>
    public static string GetAccountType()
    {
        try
        {
            if (!string.Equals(Environment.UserDomainName, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return "Domain";
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -Command \"(Get-LocalUser -Name $env:USERNAME).PrincipalSource\"")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi);
            if (p is null) return "Unknown";
            var o = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(15_000)) { try { p.Kill(true); } catch { } return "Unknown"; }
            var v = o.Result.Trim();
            return v.Contains("MicrosoftAccount", StringComparison.OrdinalIgnoreCase) ? "Microsoft"
                 : v.Equals("Local", StringComparison.OrdinalIgnoreCase) ? "Local" : "Unknown";
        }
        catch { return "Unknown"; }
    }

    // ───────── 관리자 권한에서 네트워크 드라이브(Z:) 보이게 하기 ─────────
    // UAC 때문에 일반 권한으로 연결한 네트워크 드라이브는 관리자 권한 프로그램에서 보이지 않습니다.
    // Microsoft 공식 해결책: HKLM\...\Policies\System 의 EnableLinkedConnections = 1 (재부팅 필요)
    // https://learn.microsoft.com/en-us/troubleshoot/windows-client/networking/mapped-drives-not-available-from-elevated-command
    private const string PolicyKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";

    /// <summary>EnableLinkedConnections 가 켜져 있는지</summary>
    public static bool IsLinkedConnectionsEnabled()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(PolicyKey);
            return k?.GetValue("EnableLinkedConnections") is int v && v == 1;
        }
        catch { return false; }
    }

    /// <summary>EnableLinkedConnections = 1 설정 (관리자 권한 필요, 재부팅 후 적용). 되돌리려면 값을 삭제</summary>
    public static bool EnableLinkedConnections(Action<string> log)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(PolicyKey, writable: true);
            k.SetValue("EnableLinkedConnections", 1, Microsoft.Win32.RegistryValueKind.DWord);
            log("EnableLinkedConnections = 1 설정 완료. PC 를 다시 시작하면 관리자 모드에서도 NAS 드라이브가 보입니다.");
            return true;
        }
        catch (Exception ex) { log($"[오류] 레지스트리 설정 실패: {ex.Message}"); return false; }
    }

    // ───────── 절전/화면보호기로 인한 백업 중단 방지 ─────────
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);
    private const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;

    /// <summary>백업 중 PC 가 절전 모드로 들어가지 않도록 함 (false 로 원복)</summary>
    public static void PreventSleep(bool on) =>
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);

    /// <summary>업무 프로그램이 느려지지 않도록 백업 프로세스 우선순위를 낮춤</summary>
    public static void LowerPriority()
    {
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
    }

    /// <summary>
    /// 백업 폴더 쓰기 가능 여부 확인 (USB 쓰기 방지 스위치, 읽기 전용 정책, 권한 문제 감지)
    /// </summary>
    public static bool CanWrite(string dir, out string error)
    {
        error = "";
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    // ───────── PowerShell 실행 헬퍼 ─────────
    private static (int Code, string Output) RunPowerShell(string script, int timeoutMs = 30000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            // -NoProfile: 사용자 프로필 스크립트 영향 제거 / -NonInteractive: 입력 대기 방지
            ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return (-1, "시간 초과"); }
        return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
    }

    /// <summary>PowerShell 문자열 리터럴 이스케이프 ('는 ''로)</summary>
    private static string Ps(string s) => "'" + s.Replace("'", "''") + "'";

    /// <summary>
    /// 설치된 백신 목록 조회 (Windows 보안 센터 등록 정보, 클라이언트 OS 전용).
    /// 알약·V3 가 있으면 예외 등록 안내 메시지를 띄우는 데 사용합니다.
    /// </summary>
    public static List<string> GetInstalledAntivirus()
    {
        try
        {
            var (code, output) = RunPowerShell(
                "Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct " +
                "-ErrorAction Stop | ForEach-Object { $_.displayName }");
            if (code != 0) return new();
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Distinct().ToList();
        }
        catch { return new(); }
    }

    /// <summary>
    /// Windows Defender 예외 경로 임시 등록.
    /// 이미 예외로 등록돼 있던 경로는 건드리지 않고, 새로 추가한 경로만 돌려줍니다
    /// (백업 종료 시 이 목록만 제거 → 원래 보안 설정 그대로 복구).
    /// </summary>
    public static List<string> AddDefenderExclusions(IEnumerable<string> paths, Action<string> log)
    {
        var added = new List<string>();
        try
        {
            // 현재 예외 목록 조회 (관리자 권한 필요)
            var (code, current) = RunPowerShell("(Get-MpPreference -ErrorAction Stop).ExclusionPath");
            if (code != 0)
            {
                log("  Defender 설정을 읽을 수 없습니다 (Defender 비활성/타사 백신 사용 중일 수 있음). 예외 등록을 건너뜁니다.");
                return added;
            }
            var existing = new HashSet<string>(
                current.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.OrdinalIgnoreCase);

            var toAdd = paths.Where(p => !existing.Contains(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (toAdd.Count == 0) { log("  Defender 예외: 이미 등록되어 있음"); return added; }

            var list = string.Join(",", toAdd.Select(Ps));
            var (addCode, addOut) = RunPowerShell($"Add-MpPreference -ExclusionPath @({list}) -ErrorAction Stop");
            if (addCode == 0)
            {
                added.AddRange(toAdd);
                foreach (var p in toAdd) log($"  Defender 임시 예외 등록: {p}");
            }
            else
            {
                log($"  Defender 예외 등록 실패(조직 정책/변조 방지로 막혔을 수 있음): {addOut}");
            }
        }
        catch (Exception ex) { log($"  Defender 예외 등록 건너뜀: {ex.Message}"); }
        return added;
    }

    /// <summary>실행 중에 등록했던 Defender 예외만 제거 (원상복구)</summary>
    public static void RemoveDefenderExclusions(List<string> added, Action<string> log)
    {
        if (added.Count == 0) return;
        try
        {
            var list = string.Join(",", added.Select(Ps));
            var (code, output) = RunPowerShell($"Remove-MpPreference -ExclusionPath @({list}) -ErrorAction Stop");
            log(code == 0 ? "  Defender 임시 예외 제거 완료 (원래 보안 설정 복구)"
                          : $"  [주의] Defender 예외 제거 실패, 수동 확인 필요: {output}");
        }
        catch (Exception ex) { log($"  [주의] Defender 예외 제거 실패: {ex.Message}"); }
    }
}
