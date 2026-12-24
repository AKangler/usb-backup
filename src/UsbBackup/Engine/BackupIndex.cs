using System.Globalization;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>backup_index.csv 한 줄 = 원본 파일 하나</summary>
public sealed class IndexEntry
{
    public required string SourcePath { get; init; }     // 원본 절대경로 (C:\Users\홍길동\Desktop\견적서.xlsx)
    public required string BackupRelPath { get; set; }   // 백업 루트 기준 상대경로 (excel\2026\12\견적서.xlsx)
    public long Size { get; set; }                       // 바이트
    public DateTime SourceMtimeUtc { get; set; }         // 원본 수정일시(UTC)
    public DateTime BackedUpAt { get; set; }             // 백업 일시(로컬)
}

/// <summary>
/// 증분 백업의 "기억 장치".
/// - 원본경로 → 백업경로 매핑을 CSV 로 보관해, 엑셀로 열어 원본 위치를 역추적할 수 있습니다.
/// - 백업 경로는 상대경로로 저장하므로 백업 드라이브 문자가 바뀌어도 그대로 동작합니다.
/// - 저장은 임시파일 → 교체 방식(원자적)이라 중간에 USB 가 뽑혀도 인덱스가 깨지지 않습니다.
/// </summary>
public sealed class BackupIndex
{
    private const string Header = "원본경로,백업경로,크기,원본수정일시,백업일시";
    private readonly string _path;

    // 키: 원본 경로(대소문자 무시 — Windows 파일 시스템 규칙과 동일)
    public Dictionary<string, IndexEntry> Entries { get; } = new(StringComparer.OrdinalIgnoreCase);

    public BackupIndex(string path) => _path = path;

    public static BackupIndex Load(string path, Action<string> log)
    {
        var idx = new BackupIndex(path);
        FileOps.RecoverReplaced(path); // 바꿔치기 중 끊긴 경우 복구 (v1.5.0)
        if (!File.Exists(path)) return idx;

        int lineNo = 0, bad = 0;
        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            if (lineNo++ == 0 || string.IsNullOrWhiteSpace(line)) continue; // 헤더 건너뜀
            var f = ParseCsvLine(line);
            if (f.Count < 5) { bad++; continue; }
            try
            {
                var e = new IndexEntry
                {
                    SourcePath = f[0],
                    BackupRelPath = f[1],
                    Size = long.Parse(f[2], CultureInfo.InvariantCulture),
                    SourceMtimeUtc = DateTime.Parse(f[3], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    BackedUpAt = DateTime.Parse(f[4], CultureInfo.InvariantCulture),
                };
                idx.Entries[e.SourcePath] = e;
            }
            catch { bad++; }
        }
        if (bad > 0) log($"[주의] 인덱스에서 해석하지 못한 줄 {bad}개를 무시했습니다.");
        return idx;
    }

    public void Save()
    {
        var tmp = _path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp); // 지난번에 남은 임시 파일 정리 (NAS 덮어쓰기 문제 회피)
        // UTF-8 BOM: 엑셀에서 더블클릭으로 열어도 한글이 깨지지 않도록
        using (var w = new StreamWriter(tmp, false, new UTF8Encoding(true)))
        {
            w.WriteLine(Header);
            foreach (var e in Entries.Values.OrderBy(e => e.BackupRelPath, StringComparer.OrdinalIgnoreCase))
            {
                w.Write(Csv(e.SourcePath)); w.Write(',');
                w.Write(Csv(e.BackupRelPath)); w.Write(',');
                w.Write(e.Size.ToString(CultureInfo.InvariantCulture)); w.Write(',');
                w.Write(e.SourceMtimeUtc.ToString("o", CultureInfo.InvariantCulture)); w.Write(',');
                w.WriteLine(e.BackedUpAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            }
        }
        // 직전 인덱스는 .bak 으로 한 벌 남겨 둠
        if (File.Exists(_path)) File.Copy(_path, _path + ".bak", overwrite: true);
        FileOps.ReplaceFile(tmp, _path);
    }

    /// <summary>CSV 필드 이스케이프: 쉼표/따옴표가 있으면 큰따옴표로 감쌈</summary>
    public static string Csv(string s) =>
        s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>한 줄짜리 CSV 파서 (Windows 파일명에는 줄바꿈이 없으므로 한 줄 단위로 충분)</summary>
    public static List<string> ParseCsvLine(string line)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') inQuotes = false;
                else sb.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == ',') { result.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        result.Add(sb.ToString());
        return result;
    }
}
