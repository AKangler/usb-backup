using System.Diagnostics;
using UsbBackup.App;
using UsbBackup.Engine;

namespace UsbBackup.Platform;

/// <summary>
/// Windows 작업 스케줄러 등록/해제 (schtasks.exe 사용, 외부 라이브러리 없음).
///
/// ※ 예약 실행용 exe 를 USB 가 아닌 로컬(C:\ProgramData\UsbBackup)에 복사해 등록하는 이유
///   - USB 는 PC 마다/꽂을 때마다 드라이브 문자가 바뀌고, 예약 시각에 빠져 있을 수 있습니다.
///   - 로컬 사본은 실행만 담당하고, 백업 드라이브는 매번 식별 파일/라벨로 자동 인식합니다.
///   - C:\ProgramData 는 스캔 제외 폴더이므로 사본이 백업되지도 않습니다.
///   - 프로그램을 새 버전으로 바꾸면 "예약 등록"을 한 번 더 눌러 사본을 갱신하세요.
/// </summary>
public static class ScheduleHelper
{
    /// <summary>작업 스케줄러 폴더 이름 (작업 스케줄러 라이브러리 \UsbBackup\ 아래에 생성)</summary>
    private const string TaskFolder = "UsbBackup";

    /// <summary>예약 실행용 로컬 설치 폴더</summary>
    public static string LocalDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UsbBackup");

    private static string TaskName(string hhmm) => $"{TaskFolder}\\Backup_{hhmm.Replace(":", "")}";

    /// <summary>주기 이름(설정값) → 화면 표시용 한글</summary>
    public static string Describe(BackupConfig cfg) => cfg.ScheduleFrequency switch
    {
        "Daily" => "매일",
        "Weekly" => $"매주 {DayKo(cfg.ScheduleWeekDay)}요일",
        "Monthly" => $"매월 {cfg.ScheduleMonthDay}일",
        _ => "평일(월~금)",
    } + " " + string.Join(", ", cfg.ScheduleTimes);

    private static string DayKo(string d) => d.ToUpperInvariant() switch
    {
        "MON" => "월", "TUE" => "화", "WED" => "수", "THU" => "목", "FRI" => "금", "SAT" => "토", "SUN" => "일", _ => d,
    };

    /// <summary>
    /// 설정의 주기(평일/매일/매주/매월)와 시각대로 "--yes" 예약 실행을 등록합니다.
    /// - 실행 내용은 설정 파일을 그대로 따름: Staging 모드면 USB 백업(+자동 업로드 설정 시 NAS 업로드),
    ///   Nas 모드면 NAS 직접 백업
    /// - 최고 수준 권한으로 실행되므로 예약 실행 때는 UAC 창이 뜨지 않습니다.
    /// - 기존 UsbBackup 예약은 모두 지우고 새로 등록합니다(시각을 바꿔도 옛 예약이 남지 않도록).
    /// </summary>
    public static bool Register(BackupConfig cfg, Action<string> log)
    {
        // 1) 현재 exe 와 설정 파일을 로컬로 복사
        Directory.CreateDirectory(LocalDir);
        var srcExe = Environment.ProcessPath!;
        var localExe = Path.Combine(LocalDir, Path.GetFileName(srcExe));
        if (!string.Equals(srcExe, localExe, StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(srcExe, localExe, overwrite: true);
            if (File.Exists(AppPaths.ConfigPath))
                File.Copy(AppPaths.ConfigPath, Path.Combine(LocalDir, "backup.config.json"), overwrite: true);
        }
        log($"예약 실행용 사본: {localExe}");

        // 2) 기존 예약 정리
        Unregister(log, quiet: true);

        // 3) 주기별 schtasks 인자
        string[] when = cfg.ScheduleFrequency switch
        {
            "Daily" => ["/SC", "DAILY"],
            "Weekly" => ["/SC", "WEEKLY", "/D", cfg.ScheduleWeekDay.ToUpperInvariant()],
            "Monthly" => ["/SC", "MONTHLY", "/D", Math.Clamp(cfg.ScheduleMonthDay, 1, 28).ToString()],
            _ => ["/SC", "WEEKLY", "/D", "MON,TUE,WED,THU,FRI"],
        };

        bool allOk = true;
        foreach (var raw in cfg.ScheduleTimes)
        {
            var t = raw.Trim();
            if (!TimeSpan.TryParse(t, out _)) { log($"[오류] 시각 형식이 올바르지 않습니다: {t} (예: 12:10)"); allOk = false; continue; }
            var args = new List<string> { "/Create", "/TN", TaskName(t), "/TR", $"\"{localExe}\" --yes" };
            args.AddRange(when);
            args.AddRange(["/ST", t, "/RL", "HIGHEST", "/F"]);
            var (code, output) = Run(args.ToArray());
            log(code == 0 ? $"예약 등록: {Describe(new BackupConfig { ScheduleFrequency = cfg.ScheduleFrequency, ScheduleWeekDay = cfg.ScheduleWeekDay, ScheduleMonthDay = cfg.ScheduleMonthDay, ScheduleTimes = [t] })}"
                          : $"[오류] 예약 등록 실패({t}): {output}");
            allOk &= code == 0;
        }
        return allOk;
    }

    /// <summary>\\UsbBackup\\ 폴더의 예약 작업을 모두 삭제</summary>
    public static void Unregister(Action<string> log, bool quiet = false)
    {
        var (code, output) = Run("/Query", "/FO", "CSV", "/NH");
        if (code != 0) { if (!quiet) log($"예약 조회 실패: {output}"); return; }
        int n = 0;
        foreach (var line in output.Split('\n'))
        {
            // CSV 첫 칸 = 작업 이름 (예: "\UsbBackup\Backup_1210")
            var name = line.Split(',')[0].Trim().Trim('"');
            if (!name.StartsWith($"\\{TaskFolder}\\", StringComparison.OrdinalIgnoreCase)) continue;
            // (v2.0.0) 새 PC 자동 이어하기 작업은 백업 예약이 아니므로 건드리지 않음
            if (name.EndsWith("\\" + ResumeHelper.TaskName, StringComparison.OrdinalIgnoreCase)) continue;
            var (dc, dout) = Run("/Delete", "/TN", name, "/F");
            if (dc == 0) n++;
            else if (!quiet) log($"예약 해제 실패({name}): {dout}");
        }
        if (!quiet) log(n > 0 ? $"예약 해제: {n}건" : "등록된 예약이 없습니다.");
    }

    /// <summary>schtasks.exe 실행 (인자는 ArgumentList 로 넘겨 따옴표 처리를 런타임에 맡김)</summary>
    private static (int Code, string Output) Run(params string[] args)
    {
        var psi = new ProcessStartInfo("schtasks.exe")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(15000);
        return (p.ExitCode, output.Trim());
    }
}
