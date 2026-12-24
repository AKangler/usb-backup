using System.Globalization;
using System.Text;

namespace UsbBackup.Engine;

/// <summary>
/// 사용자 제외 목록 (user_excluded.csv).
///
/// 사원이 백업 폴더(스테이징)에서 "업무에 필요 없는 파일"을 직접 지우면,
/// 예전에는 다음 백업 때 '백업누락'으로 보고 원본에서 다시 복사했습니다.
/// v1.4 부터는 지운 파일의 원본 경로를 이 목록에 기록하고 이후 백업·업로드에서 건너뜁니다.
///
/// - 다시 백업하고 싶으면 엑셀로 열어 해당 줄을 지우면 됩니다(원본경로 기준).
/// - NAS 업로드 때 함께 올라가므로, NAS 직접 백업 모드로 바꿔도 정리 결과가 그대로 유지됩니다.
/// </summary>
public sealed class UserExclusions
{
    public const string FileName = "user_excluded.csv";
    private const string Header = "원본경로,마지막백업경로,크기,제외일시,사유";

    private readonly string _path;
    private readonly Dictionary<string, string> _lines = new(StringComparer.OrdinalIgnoreCase); // 원본경로 → CSV 한 줄
    private bool _dirty;

    public UserExclusions(string folder)
    {
        _path = Path.Combine(folder, FileName);
        FileOps.RecoverReplaced(_path); // 바꿔치기 중 끊긴 경우 복구 (v1.5.0)
        if (!File.Exists(_path)) return;
        foreach (var line in File.ReadLines(_path, Encoding.UTF8).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = BackupIndex.ParseCsvLine(line);
            if (f.Count > 0 && f[0].Length > 0) _lines[f[0]] = line;
        }
    }

    public int Count => _lines.Count;
    public string FilePath => _path;

    /// <summary>
    /// (v2.1.0) 사원 정리 학습: 사원이 같은 원본 폴더에서 minCount 개 이상 지웠으면 그 폴더를 앞으로 제외할지 제안.
    /// 이미 제외했거나 '아니요'를 고른 폴더(skip)와 그 하위 폴더는 빼고, 많이 지운 순
    /// </summary>
    public List<(string Folder, int Count)> SuggestFolders(int minCount, IEnumerable<string> skip)
    {
        var skipList = skip.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.TrimEnd('\\', '/')).ToList();
        bool Skipped(string d) => skipList.Any(s => d.Equals(s, StringComparison.OrdinalIgnoreCase)
            || d.StartsWith(s + "\\", StringComparison.OrdinalIgnoreCase) || d.StartsWith(s + "/", StringComparison.OrdinalIgnoreCase));
        return _lines.Keys
            .Select(p => p.Contains('\\') ? p[..Math.Max(0, p.LastIndexOf('\\'))] : Path.GetDirectoryName(p) ?? "")
            .Where(d => d.Length > 3)
            .GroupBy(d => d, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() >= Math.Max(1, minCount) && !Skipped(g.Key))
            .OrderByDescending(g => g.Count())
            .Select(g => (g.Key, g.Count()))
            .ToList();
    }

    /// <summary>원본 경로가 제외 목록에 있는지</summary>
    public bool Contains(string sourcePath) => _lines.ContainsKey(sourcePath);

    /// <summary>제외 목록에 추가 (이미 있으면 무시)</summary>
    public void Add(IndexEntry e, string reason)
    {
        if (_lines.ContainsKey(e.SourcePath)) return;
        _lines[e.SourcePath] = string.Join(',',
            BackupIndex.Csv(e.SourcePath), BackupIndex.Csv(e.BackupRelPath),
            e.Size.ToString(CultureInfo.InvariantCulture),
            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), BackupIndex.Csv(reason));
        _dirty = true;
    }

    /// <summary>다른 제외 목록의 항목을 합침 (스테이징 → NAS 업로드 시 사용)</summary>
    public void MergeFrom(UserExclusions other)
    {
        foreach (var (k, v) in other._lines)
            if (_lines.TryAdd(k, v)) _dirty = true;
    }

    /// <summary>변경이 있을 때만 저장 (임시파일 → 교체)</summary>
    public void Save()
    {
        if (!_dirty) return;
        var tmp = _path + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp); // 지난번에 남은 임시 파일 정리 (NAS 덮어쓰기 문제 회피)
        using (var w = new StreamWriter(tmp, false, new UTF8Encoding(true)))
        {
            w.WriteLine(Header);
            foreach (var l in _lines.Values) w.WriteLine(l);
        }
        FileOps.ReplaceFile(tmp, _path);
        _dirty = false;
    }
}
