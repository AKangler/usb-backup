using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace UsbBackup.Engine;

/// <summary>물리 디스크 한 개의 상태 (Get-PhysicalDisk + Get-StorageReliabilityCounter)</summary>
public sealed class DiskHealth
{
    public string Name { get; set; } = "";
    /// <summary>SSD / HDD / Unspecified</summary>
    public string Media { get; set; } = "";
    /// <summary>NVMe / SATA / USB …</summary>
    public string Bus { get; set; } = "";
    public double SizeGB { get; set; }
    /// <summary>Healthy / Warning / Unhealthy (Windows 판정)</summary>
    public string Health { get; set; } = "";
    public string Op { get; set; } = "";
    /// <summary>온도(℃). 관리자 권한이 없거나 USB 연결 디스크면 null(확인 불가)</summary>
    public double? Temp { get; set; }
    /// <summary>SSD 마모도(%, 0=새것 100=수명 끝). null = 확인 불가</summary>
    public double? Wear { get; set; }
    public double? Hours { get; set; }
    public double? ReadErr { get; set; }
    public double? WriteErr { get; set; }
}

/// <summary>드라이브(볼륨) 용량</summary>
public sealed record VolumeHealth(string Name, string Label, string Format, string Kind, double TotalGB, double FreeGB)
{
    public double FreePct => TotalGB > 0 ? FreeGB * 100 / TotalGB : 0;
}

/// <summary>속도 측정 결과 (MB/s). 실패하면 Error</summary>
public sealed record SpeedResult(string Target, double WriteMBs, double ReadMBs, string? Error);

/// <summary>판정 단계</summary>
public enum HealthLevel { 정상, 주의, 위험 }

/// <summary>PC 상태 점검 결과 (v2.1.0)</summary>
public sealed class HealthReport
{
    public DateTime Time { get; set; } = DateTime.Now;
    public string PcName { get; set; } = "";
    public string Os { get; set; } = "";
    public string Cpu { get; set; } = "";
    public double RamGB { get; set; }
    public double FreeRamGB { get; set; }
    public DateTime? Boot { get; set; }
    public List<DiskHealth> Disks { get; set; } = new();
    public List<VolumeHealth> Volumes { get; set; } = new();
    public List<SpeedResult> Speeds { get; set; } = new();
    /// <summary>최근 N일 이벤트 로그: 디스크·파일 시스템 오류/경고, 예기치 않은 종료(Kernel-Power 41), 블루스크린(BugCheck 1001)</summary>
    public int? DiskErrors { get; set; }
    public int? Shutdowns { get; set; }
    public int? BugChecks { get; set; }
    public int EventDays { get; set; } = 30;
    /// <summary>관리자 권한 없이 돌아 일부 값을 못 읽었는지</summary>
    public bool Limited { get; set; }
    public HealthLevel Level { get; set; }
    public List<(HealthLevel Level, string Text)> Findings { get; } = new();
    /// <summary>지난 점검과 비교한 변화</summary>
    public List<string> Changes { get; } = new();
}

/// <summary>
/// 백업 전 PC 상태 점검 (v2.1.0). 사용자 요청: 백업 전에 하드디스크 상태·성능·기록을 알고 싶음.
///   - 디스크 건강·SSD 마모도·온도·사용 시간·읽기 오류: Windows 내장 Get-PhysicalDisk / Get-StorageReliabilityCounter
///     (https://learn.microsoft.com/powershell/module/storage/get-storagereliabilitycounter) — 외부 프로그램·외부 전송 없음
///   - 용량: 드라이브별 남은 공간 / 속도: 임시 파일을 써서 읽기·쓰기 MB/s (끝나면 지움)
///   - 기록: 최근 30일 시스템 이벤트 로그 (디스크 오류, 예기치 않은 종료, 블루스크린)
///   - 결과: logs\pc_health_날짜.html + health_history.csv 누적(지난번과 비교)
///   - 관리자 권한이 없으면 SMART 세부값만 '확인 불가'로 두고 계속 (점검이 백업을 막지 않음)
/// 수집(PowerShell)과 판정·보고서를 나눠, 판정·보고서는 가짜 데이터로 시험합니다.
/// </summary>
public static class PcHealth
{
    public const string HistoryFile = "health_history.csv";

    /// <summary>PowerShell 로 시스템 정보를 JSON 한 줄로 받는 스크립트 (관리자 아니어도 오류 없이 빈 값)</summary>
    public static string CollectScript(int days) => string.Join("\n",
        "$ErrorActionPreference = 'SilentlyContinue'",
        "$r = [ordered]@{}",
        "$os = Get-CimInstance Win32_OperatingSystem",
        "$r.Os = \"$($os.Caption) $($os.Version)\"",
        "if ($os.LastBootUpTime) { $r.Boot = $os.LastBootUpTime.ToString('o') }",
        "$r.RamGB = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)",
        "$r.FreeRamGB = [math]::Round($os.FreePhysicalMemory / 1MB, 1)",
        "$r.Cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name",
        "$r.Disks = @(Get-PhysicalDisk | ForEach-Object {",
        "  $c = $_ | Get-StorageReliabilityCounter",
        "  [ordered]@{ Name = $_.FriendlyName; Media = \"$($_.MediaType)\"; Bus = \"$($_.BusType)\"; SizeGB = [math]::Round($_.Size / 1GB, 0);",
        "    Health = \"$($_.HealthStatus)\"; Op = ($_.OperationalStatus -join ','); Temp = $c.Temperature; Wear = $c.Wear;",
        "    Hours = $c.PowerOnHours; ReadErr = $c.ReadErrorsUncorrected; WriteErr = $c.WriteErrorsUncorrected } })",
        $"$since = (Get-Date).AddDays(-{days})",
        "$r.DiskErrors = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Level = 1,2,3; StartTime = $since;",
        "  ProviderName = 'disk','Ntfs','volmgr','stornvme','storahci','iaStorA','iaStorAC','partmgr' } -MaxEvents 1000).Count",
        "$r.Shutdowns = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 41; ProviderName = 'Microsoft-Windows-Kernel-Power'; StartTime = $since } -MaxEvents 500).Count",
        "$r.BugChecks = @(Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 1001; ProviderName = 'Microsoft-Windows-WER-SystemErrorReporting'; StartTime = $since } -MaxEvents 500).Count",
        "$r | ConvertTo-Json -Depth 4 -Compress");

    /// <summary>PowerShell 결과(JSON)를 보고서에 채움. 깨졌으면 false</summary>
    public static bool ParseCollected(string json, HealthReport rep)
    {
        try
        {
            // ConvertTo-Json 이 섞어 내보내는 앞뒤 경고 줄을 피하려고 첫 '{' 부터 마지막 '}' 까지만
            int a = json.IndexOf('{'), b = json.LastIndexOf('}');
            if (a < 0 || b <= a) return false;
            using var doc = JsonDocument.Parse(json[a..(b + 1)]);
            var r = doc.RootElement;
            rep.Os = Str(r, "Os"); rep.Cpu = Str(r, "Cpu").Trim();
            rep.RamGB = Num(r, "RamGB") ?? 0; rep.FreeRamGB = Num(r, "FreeRamGB") ?? 0;
            if (DateTime.TryParse(Str(r, "Boot"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var bt)) rep.Boot = bt.ToLocalTime();
            rep.DiskErrors = (int?)Num(r, "DiskErrors"); rep.Shutdowns = (int?)Num(r, "Shutdowns"); rep.BugChecks = (int?)Num(r, "BugChecks");
            rep.Disks.Clear();
            if (r.TryGetProperty("Disks", out var ds))
            {
                // 디스크가 하나면 PowerShell 5.1 이 배열 대신 객체 하나로 내보낼 수 있음
                IEnumerable<JsonElement> items = ds.ValueKind == JsonValueKind.Array ? ds.EnumerateArray() : ds.ValueKind == JsonValueKind.Object ? [ds] : [];
                foreach (var d in items)
                    rep.Disks.Add(new DiskHealth
                    {
                        Name = Str(d, "Name"), Media = Str(d, "Media"), Bus = Str(d, "Bus"), SizeGB = Num(d, "SizeGB") ?? 0,
                        Health = Str(d, "Health"), Op = Str(d, "Op"), Temp = Num(d, "Temp"), Wear = Num(d, "Wear"),
                        Hours = Num(d, "Hours"), ReadErr = Num(d, "ReadErr"), WriteErr = Num(d, "WriteErr"),
                    });
            }
            return true;
        }
        catch { return false; }
    }

    private static string Str(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static double? Num(JsonElement e, string n)
    {
        if (!e.TryGetProperty(n, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return null;
    }

    /// <summary>드라이브 용량 (고정·이동식, 준비된 것만)</summary>
    public static List<VolumeHealth> ReadVolumes()
    {
        var list = new List<VolumeHealth>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network)) continue;
                list.Add(new VolumeHealth(d.Name, SafeLabel(d), d.DriveFormat,
                    d.DriveType switch { DriveType.Fixed => "고정", DriveType.Removable => "이동식", _ => "네트워크" },
                    Math.Round(d.TotalSize / 1073741824.0, 1), Math.Round(d.AvailableFreeSpace / 1073741824.0, 1)));
            }
            catch { /* 꺼낸 USB 등 */ }
        }
        return list;
    }

    private static string SafeLabel(DriveInfo d) { try { return d.VolumeLabel; } catch { return ""; } }

    /// <summary>
    /// 속도 측정: dir 에 sizeMb 크기 임시 파일을 쓰고(WriteThrough: 캐시 없이 디스크까지) 다시 읽은 뒤 지움.
    /// 읽기는 Windows 캐시 영향으로 실제보다 빠르게 나올 수 있어 참고값. 남은 공간이 부족하면 건너뜀
    /// </summary>
    public static SpeedResult MeasureSpeed(string label, string dir, int sizeMb, CancellationToken ct)
    {
        var path = Path.Combine(dir, $".ub_speedtest_{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(dir);
            var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace;
            if (free < (long)sizeMb * 1048576 * 3) return new SpeedResult(label, 0, 0, "남은 공간 부족으로 건너뜀");
            var buf = new byte[1 << 20];
            new Random(1).NextBytes(buf); // 압축·중복 제거로 빨라 보이지 않게 무작위 데이터
            var sw = Stopwatch.StartNew();
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.WriteThrough))
                for (int i = 0; i < sizeMb; i++) { ct.ThrowIfCancellationRequested(); fs.Write(buf, 0, buf.Length); }
            var w = sw.Elapsed.TotalSeconds;
            sw.Restart();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 1 << 20, FileOptions.SequentialScan))
                while (fs.Read(buf, 0, buf.Length) > 0) ct.ThrowIfCancellationRequested();
            var r = sw.Elapsed.TotalSeconds;
            return new SpeedResult(label, Math.Round(sizeMb / Math.Max(w, 0.001), 1), Math.Round(sizeMb / Math.Max(r, 0.001), 1), null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new SpeedResult(label, 0, 0, ex.Message); }
        finally { try { File.Delete(path); } catch { } }
    }

    /// <summary>
    /// 판정: 찾은 문제를 Findings 에 넣고 전체 단계(정상·주의·위험)를 정함.
    /// 기준은 Windows 판정(HealthStatus)을 1순위로, 그 밖은 보수적인 경험값 (README 에 표로 정리)
    /// </summary>
    public static void Evaluate(HealthReport rep, string? backupDrive = null, long needBytes = 0)
    {
        rep.Findings.Clear();
        void Add(HealthLevel l, string t) => rep.Findings.Add((l, t));
        foreach (var d in rep.Disks)
        {
            var n = $"{d.Name}({d.Media}{(d.Bus.Length > 0 ? ", " + d.Bus : "")})";
            if (d.Health.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase)) Add(HealthLevel.위험, $"{n}: Windows 판정 '고장 위험' — 지금 백업부터 하고 디스크 교체를 검토하세요");
            else if (d.Health.Equals("Warning", StringComparison.OrdinalIgnoreCase)) Add(HealthLevel.주의, $"{n}: Windows 판정 '경고'");
            if (d.Wear is >= 90) Add(HealthLevel.위험, $"{n}: SSD 수명 {d.Wear:0}% 사용 — 곧 수명이 끝납니다");
            else if (d.Wear is >= 70) Add(HealthLevel.주의, $"{n}: SSD 수명 {d.Wear:0}% 사용");
            if (d.Temp is >= 70) Add(HealthLevel.위험, $"{n}: 온도 {d.Temp:0}℃ (매우 높음)");
            else if (d.Temp is >= 60) Add(HealthLevel.주의, $"{n}: 온도 {d.Temp:0}℃ (높음, 통풍 확인)");
            if (d.ReadErr is > 0) Add(HealthLevel.주의, $"{n}: 고치지 못한 읽기 오류 {d.ReadErr:0}회");
            if (d.WriteErr is > 0) Add(HealthLevel.주의, $"{n}: 고치지 못한 쓰기 오류 {d.WriteErr:0}회");
        }
        if (rep.Disks.Count > 0 && rep.Disks.All(d => d.Temp is null && d.Wear is null))
            rep.Limited = true;

        foreach (var v in rep.Volumes.Where(v => v.Kind == "고정"))
        {
            if (v.FreeGB < 5 || v.FreePct < 5) Add(HealthLevel.위험, $"{v.Name} 남은 공간 {v.FreeGB:0.#}GB ({v.FreePct:0}%) — Windows 동작이 불안정해질 수 있음");
            else if (v.FreePct < 10) Add(HealthLevel.주의, $"{v.Name} 남은 공간 {v.FreeGB:0.#}GB ({v.FreePct:0}%)");
        }
        if (backupDrive is not null && needBytes > 0 &&
            rep.Volumes.FirstOrDefault(v => v.Name.Equals(backupDrive, StringComparison.OrdinalIgnoreCase)) is { } bv &&
            bv.FreeGB * 1073741824.0 < needBytes)
            Add(HealthLevel.위험, $"백업 드라이브 {bv.Name} 남은 공간 {bv.FreeGB:0.#}GB < 필요 {needBytes / 1073741824.0:0.#}GB");

        if (rep.DiskErrors is >= 10) Add(HealthLevel.위험, $"최근 {rep.EventDays}일 디스크·파일 시스템 오류 기록 {rep.DiskErrors}건 — 디스크 고장 전조일 수 있음");
        else if (rep.DiskErrors is > 0) Add(HealthLevel.주의, $"최근 {rep.EventDays}일 디스크·파일 시스템 오류 기록 {rep.DiskErrors}건");
        if (rep.BugChecks is > 0) Add(HealthLevel.주의, $"최근 {rep.EventDays}일 블루스크린(시스템 오류) {rep.BugChecks}회");
        if (rep.Shutdowns is >= 3) Add(HealthLevel.주의, $"최근 {rep.EventDays}일 예기치 않은 종료(전원 끊김 등) {rep.Shutdowns}회");
        if (rep.RamGB > 0 && rep.FreeRamGB / rep.RamGB < 0.1) Add(HealthLevel.주의, $"남은 메모리 {rep.FreeRamGB:0.#}GB / {rep.RamGB:0.#}GB (프로그램을 닫으면 백업이 빨라집니다)");
        foreach (var s in rep.Speeds.Where(s => s.Error is null && s.WriteMBs > 0 && s.WriteMBs < 10))
            Add(HealthLevel.주의, $"{s.Target} 쓰기 속도 {s.WriteMBs:0.#}MB/s (느림: USB 2.0 포트이거나 저장장치 상태 확인)");

        rep.Level = rep.Findings.Count == 0 ? HealthLevel.정상 : rep.Findings.Max(f => f.Level);
    }

    /// <summary>예상 백업 시간 (쓰기 속도 기준). 속도를 모르면 null</summary>
    public static TimeSpan? EstimateCopyTime(long bytes, double writeMBs) =>
        writeMBs <= 0 ? null : TimeSpan.FromSeconds(bytes / 1048576.0 / writeMBs);

    // ───────────── 기록 누적 · 비교 ─────────────

    private const string HistoryHeader = "점검일시,PC,판정,디스크상태,최고온도,최대마모,디스크오류,비정상종료,블루스크린,최소여유GB,최소여유드라이브,백업쓰기MBs";

    private static string Inv(double? d) => d?.ToString("0.#", CultureInfo.InvariantCulture) ?? "";

    /// <summary>history 에 한 줄 추가하고, 지난 기록과 비교해 rep.Changes 채움</summary>
    public static void AppendHistory(HealthReport rep, string dir, string? backupSpeedLabel = null)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, HistoryFile);
        var prev = File.Exists(path) ? File.ReadLines(path, Encoding.UTF8).Skip(1).Where(l => l.Trim().Length > 0)
                                           .Select(l => BackupIndex.ParseCsvLine(l)).LastOrDefault(f => f.Count >= 12 && f[1] == rep.PcName) : null;
        var minVol = rep.Volumes.Where(v => v.Kind == "고정").OrderBy(v => v.FreeGB).FirstOrDefault();
        var spd = rep.Speeds.FirstOrDefault(s => s.Error is null && (backupSpeedLabel is null || s.Target == backupSpeedLabel));
        var maxTemp = rep.Disks.Max(d => d.Temp);
        var maxWear = rep.Disks.Max(d => d.Wear);
        var row = new[]
        {
            rep.Time.ToString("yyyy-MM-dd HH:mm:ss"), rep.PcName, rep.Level.ToString(),
            string.Join(" / ", rep.Disks.Select(d => $"{d.Name}:{(d.Health.Length > 0 ? d.Health : "?")}")),
            Inv(maxTemp), Inv(maxWear), rep.DiskErrors?.ToString() ?? "", rep.Shutdowns?.ToString() ?? "", rep.BugChecks?.ToString() ?? "",
            Inv(minVol?.FreeGB), minVol?.Name ?? "", Inv(spd?.WriteMBs),
        };
        if (prev is not null)
        {
            rep.Changes.Clear();
            static double? P(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
            void Cmp(string name, double? before, double? now, string unit, bool upIsBad, double minDiff)
            {
                if (before is null || now is null || Math.Abs(now.Value - before.Value) < minDiff) return;
                bool bad = upIsBad ? now > before : now < before;
                rep.Changes.Add($"{name}: {before:0.#}{unit} → {now:0.#}{unit} {(bad ? "(나빠짐)" : "(좋아짐)")}");
            }
            rep.Changes.Add($"지난 점검: {prev[0]} ({prev[2]})");
            if (prev[2] != row[2]) rep.Changes.Add($"판정: {prev[2]} → {row[2]}");
            if (prev[3] != row[3] && prev[3].Length > 0) rep.Changes.Add($"디스크 상태: {prev[3]} → {row[3]}");
            Cmp("최고 온도", P(prev[4]), maxTemp, "℃", true, 5);
            Cmp("SSD 최대 마모", P(prev[5]), maxWear, "%", true, 1);
            Cmp("디스크 오류(최근 기간)", P(prev[6]), rep.DiskErrors, "건", true, 1);
            Cmp("블루스크린(최근 기간)", P(prev[8]), rep.BugChecks, "회", true, 1);
            Cmp($"가장 적은 남은 공간({row[10]})", P(prev[9]), minVol?.FreeGB, "GB", false, 1);
            Cmp("백업 드라이브 쓰기 속도", P(prev[11]), spd?.WriteMBs, "MB/s", false, Math.Max(2, (P(prev[11]) ?? 0) * 0.3));
        }
        bool newFile = !File.Exists(path);
        using var w = new StreamWriter(path, append: true, new UTF8Encoding(newFile));
        if (newFile) w.WriteLine(HistoryHeader);
        w.WriteLine(string.Join(',', row.Select(BackupIndex.Csv)));
    }

    // ───────────── 보고서 ─────────────

    /// <summary>화면·로그용 요약 줄</summary>
    public static List<string> Summary(HealthReport rep)
    {
        var l = new List<string>
        {
            $"PC 상태 점검: {rep.Level}  ({rep.PcName}, {rep.Time:yyyy-MM-dd HH:mm})",
            $"  Windows: {rep.Os} / CPU: {rep.Cpu} / 메모리 {rep.RamGB:0.#}GB (남음 {rep.FreeRamGB:0.#}GB)" +
            (rep.Boot is { } b ? $" / 마지막 부팅 {b:yyyy-MM-dd HH:mm}" : ""),
        };
        foreach (var d in rep.Disks)
            l.Add($"  디스크 {d.Name} [{d.Media}/{d.Bus}, {d.SizeGB:0}GB]: {Ko(d.Health)}" +
                  $" · 온도 {Opt(d.Temp, "℃")} · 마모 {Opt(d.Wear, "%")} · 사용 {Opt(d.Hours, "시간")} · 읽기오류 {Opt(d.ReadErr, "회")}");
        foreach (var v in rep.Volumes)
            l.Add($"  드라이브 {v.Name} {v.Label} ({v.Kind}, {v.Format}): 남은 {v.FreeGB:0.#}GB / {v.TotalGB:0.#}GB ({v.FreePct:0}%)");
        foreach (var s in rep.Speeds)
            l.Add(s.Error is null ? $"  속도 {s.Target}: 쓰기 {s.WriteMBs:0.#}MB/s · 읽기 {s.ReadMBs:0.#}MB/s(참고)" : $"  속도 {s.Target}: 측정 못 함 ({s.Error})");
        l.Add($"  최근 {rep.EventDays}일 기록: 디스크 오류 {Opt(rep.DiskErrors, "건")} · 예기치 않은 종료 {Opt(rep.Shutdowns, "회")} · 블루스크린 {Opt(rep.BugChecks, "회")}");
        if (rep.Limited) l.Add("  [안내] 온도·마모도 등 세부값은 관리자 권한으로 실행해야 보입니다 (USB 연결 디스크는 원래 안 나올 수 있음).");
        foreach (var (lv, t) in rep.Findings) l.Add($"  [{lv}] {t}");
        foreach (var c in rep.Changes) l.Add($"  [변화] {c}");
        return l;
    }

    private static string Ko(string h) => h switch
    {
        "Healthy" => "정상", "Warning" => "경고", "Unhealthy" => "고장 위험", "" => "확인 불가", _ => h,
    };

    private static string Opt(double? v, string unit) => v is null ? "확인 불가" : $"{v:0.#}{unit}";
    private static string Opt(int? v, string unit) => v is null ? "확인 불가" : $"{v}{unit}";

    /// <summary>HTML 보고서 저장 (브라우저로 열어 보기·인쇄). 경로 반환</summary>
    public static string SaveHtml(HealthReport rep, string dir)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"pc_health_{rep.Time:yyyyMMdd_HHmmss}.html");
        string E(string s) => WebUtility.HtmlEncode(s);
        string Color(HealthLevel l) => l switch { HealthLevel.위험 => "#c0392b", HealthLevel.주의 => "#d68910", _ => "#1e8449" };
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"ko\"><head><meta charset=\"utf-8\"><title>PC 상태 점검 ").Append(E(rep.PcName)).Append("</title>")
          .Append("<style>body{font-family:'Malgun Gothic',sans-serif;margin:24px;color:#222}h1{font-size:20px}table{border-collapse:collapse;margin:8px 0 18px}")
          .Append("td,th{border:1px solid #ccc;padding:4px 8px;font-size:13px}th{background:#f3f3f3}.lv{font-weight:bold;padding:2px 10px;color:#fff;border-radius:4px}</style></head><body>");
        sb.Append($"<h1>PC 상태 점검 — {E(rep.PcName)} <span class=\"lv\" style=\"background:{Color(rep.Level)}\">{rep.Level}</span></h1>");
        sb.Append($"<p>{rep.Time:yyyy-MM-dd HH:mm} · {E(rep.Os)} · {E(rep.Cpu)} · 메모리 {rep.RamGB:0.#}GB (남음 {rep.FreeRamGB:0.#}GB)");
        if (rep.Boot is { } b) sb.Append($" · 마지막 부팅 {b:yyyy-MM-dd HH:mm}");
        sb.Append("</p>");
        if (rep.Findings.Count > 0)
        {
            sb.Append("<h2>확인할 것</h2><ul>");
            foreach (var (lv, t) in rep.Findings) sb.Append($"<li style=\"color:{Color(lv)}\">[{lv}] {E(t)}</li>");
            sb.Append("</ul>");
        }
        else sb.Append("<p>문제를 찾지 못했습니다.</p>");
        sb.Append("<h2>디스크</h2><table><tr><th>이름</th><th>종류</th><th>연결</th><th>크기</th><th>상태</th><th>온도</th><th>SSD 마모</th><th>사용 시간</th><th>읽기 오류</th></tr>");
        foreach (var d in rep.Disks)
            sb.Append($"<tr><td>{E(d.Name)}</td><td>{E(d.Media)}</td><td>{E(d.Bus)}</td><td>{d.SizeGB:0}GB</td><td>{Ko(d.Health)}</td><td>{Opt(d.Temp, "℃")}</td><td>{Opt(d.Wear, "%")}</td><td>{Opt(d.Hours, "시간")}</td><td>{Opt(d.ReadErr, "회")}</td></tr>");
        sb.Append("</table><h2>드라이브 용량</h2><table><tr><th>드라이브</th><th>이름</th><th>종류</th><th>형식</th><th>전체</th><th>남음</th></tr>");
        foreach (var v in rep.Volumes)
            sb.Append($"<tr><td>{E(v.Name)}</td><td>{E(v.Label)}</td><td>{v.Kind}</td><td>{E(v.Format)}</td><td>{v.TotalGB:0.#}GB</td><td>{v.FreeGB:0.#}GB ({v.FreePct:0}%)</td></tr>");
        sb.Append("</table>");
        if (rep.Speeds.Count > 0)
        {
            sb.Append("<h2>속도</h2><table><tr><th>대상</th><th>쓰기</th><th>읽기(참고)</th></tr>");
            foreach (var s in rep.Speeds)
                sb.Append(s.Error is null ? $"<tr><td>{E(s.Target)}</td><td>{s.WriteMBs:0.#}MB/s</td><td>{s.ReadMBs:0.#}MB/s</td></tr>" : $"<tr><td>{E(s.Target)}</td><td colspan=2>측정 못 함: {E(s.Error)}</td></tr>");
            sb.Append("</table>");
        }
        sb.Append($"<h2>최근 {rep.EventDays}일 기록 (시스템 이벤트 로그)</h2><ul><li>디스크·파일 시스템 오류·경고: {Opt(rep.DiskErrors, "건")}</li>")
          .Append($"<li>예기치 않은 종료(Kernel-Power 41): {Opt(rep.Shutdowns, "회")}</li><li>블루스크린(BugCheck 1001): {Opt(rep.BugChecks, "회")}</li></ul>");
        if (rep.Changes.Count > 0)
        {
            sb.Append("<h2>지난 점검과 비교</h2><ul>");
            foreach (var c in rep.Changes) sb.Append($"<li>{E(c)}</li>");
            sb.Append("</ul>");
        }
        if (rep.Limited) sb.Append("<p style=\"color:#777\">온도·마모도 등 세부값은 관리자 권한으로 실행해야 보입니다. USB로 연결된 디스크는 원래 안 나올 수 있습니다.</p>");
        sb.Append("<p style=\"color:#777\">이 보고서는 이 PC 안에서만 만들어졌고 외부로 보내지 않습니다. 기록 누적: ").Append(HistoryFile).Append("</p></body></html>");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }
}
