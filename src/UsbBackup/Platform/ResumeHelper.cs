using UsbBackup.App;
using UsbBackup.Engine;

namespace UsbBackup.Platform;

/// <summary>
/// 새 PC 자동 이어하기 (v2.0.0): 새로 만든 계정으로 처음 로그인했을 때 프로그램이 스스로 실행돼 복원을 이어 갑니다.
///   - exe·설정을 C:\ProgramData\UsbBackup 에 복사 (USB 드라이브 문자가 바뀌어도 실행되도록, 예약 백업과 같은 위치)
///   - 이어하기 정보 resume_restore.json 저장 (비밀번호 없음)
///   - 작업 스케줄러 \UsbBackup\ResumeRestore : 로그인할 때, 그 계정으로, 가장 높은 권한(UAC 창 없이)
///     → 관리자 그룹이 아닌 계정이면 작업이 시작되지 않을 수 있어 공용 바탕화면에 '이어하기' 바로 실행 파일도 만듦
///   - 복원이 끝나거나 사용자가 그만두면 셋 다 지움 (exe 사본은 예약 백업도 쓰므로 남김)
/// 공식 문서: Register-ScheduledTask / New-ScheduledTaskTrigger -AtLogOn / New-ScheduledTaskPrincipal -LogonType Interactive
/// (https://learn.microsoft.com/powershell/module/scheduledtasks/register-scheduledtask)
/// </summary>
public static class ResumeHelper
{
    public const string TaskName = "ResumeRestore";
    public const string ResumeArg = "--resume-restore";
    private const string ShortcutName = "UsbBackup 자동 복원 이어하기.cmd";

    public static string Dir => ScheduleHelper.LocalDir;

    private static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), ShortcutName);

    /// <summary>이어하기 등록. 실패하면 false (로그에 이유)</summary>
    public static bool Register(ResumeInfo info, Action<string> log)
    {
        try
        {
            // 1) exe·설정 사본
            Directory.CreateDirectory(Dir);
            var srcExe = Environment.ProcessPath!;
            var localExe = Path.Combine(Dir, Path.GetFileName(srcExe));
            if (!string.Equals(srcExe, localExe, StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(srcExe, localExe, overwrite: true);
                if (File.Exists(AppPaths.ConfigPath))
                    File.Copy(AppPaths.ConfigPath, Path.Combine(Dir, "backup.config.json"), overwrite: true);
            }

            // 2) 이어하기 정보
            info.Save(Dir);

            // 3) 로그인 때 실행되는 작업 (계정 이름의 ' 는 계정 규칙상 없음, 그래도 지움)
            var user = info.TargetUser.Replace("'", "");
            var exe = localExe.Replace("'", "''");
            var script = string.Join("\n",
                "$ErrorActionPreference = 'Stop'",
                $"$a = New-ScheduledTaskAction -Execute '{exe}' -Argument '{ResumeArg}'",
                "$t = New-ScheduledTaskTrigger -AtLogOn",
                $"$p = New-ScheduledTaskPrincipal -UserId '{user}' -LogonType Interactive -RunLevel Highest",
                "$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 12)",
                $"Register-ScheduledTask -TaskPath '\\UsbBackup\\' -TaskName '{TaskName}' -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null");
            var r = PcSetup.RunPowerShell(script, new Dictionary<string, string>());
            bool taskOk = r is { Code: 0 };
            if (!taskOk) log($"[주의] 로그인 때 자동 실행 등록 실패: {r?.Output ?? "PowerShell 실행 불가"} → 바탕화면 '{ShortcutName}' 을 더블클릭하세요.");

            // 4) 공용 바탕화면 바로 실행 (작업이 안 돌 때 대비)
            try
            {
                File.WriteAllText(ShortcutPath,
                    "@echo off\r\nrem UsbBackup 새 PC 자동 복원 이어하기 (복원이 끝나면 자동으로 지워집니다)\r\n" +
                    $"start \"\" \"{localExe}\" {ResumeArg}\r\n", new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex) { log($"[주의] 바탕화면 바로 실행 파일을 만들지 못했습니다: {ex.Message}"); if (!taskOk) return false; }

            log($"자동 이어하기 등록: {info.TargetUser} 로 로그인하면 복원을 이어서 합니다 (정보: {Path.Combine(Dir, ResumeInfo.FileName)})");
            return true;
        }
        catch (Exception ex)
        {
            log($"[오류] 자동 이어하기 등록 실패: {ex.Message}");
            return false;
        }
    }

    /// <summary>이어하기 정보 읽기 (없으면 null)</summary>
    public static ResumeInfo? Load() => ResumeInfo.Load(Dir);

    /// <summary>이어하기 지우기 (작업·정보 파일·바탕화면 파일). 실패해도 계속</summary>
    public static void Clear(Action<string> log)
    {
        var r = PcSetup.RunPowerShell(
            $"Unregister-ScheduledTask -TaskPath '\\UsbBackup\\' -TaskName '{TaskName}' -Confirm:$false -ErrorAction SilentlyContinue",
            new Dictionary<string, string>());
        if (r is not { Code: 0 }) log("[주의] 자동 실행 작업을 지우지 못했습니다. 작업 스케줄러 > UsbBackup > ResumeRestore 를 직접 지우세요.");
        ResumeInfo.Delete(Dir);
        try { if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath); } catch { }
        log("자동 이어하기를 정리했습니다.");
    }
}
