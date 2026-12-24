namespace UsbBackup.Engine;

/// <summary>
/// (v2.0.0) 설치 프로그램 폴더 판별.
/// 실기 확인 결과 한글·MS 오피스(Program Files 에 설치 → 이미 제외)는 백업되지 않았지만,
/// 오토캐드·스케치업 같은 상용 프로그램은 C:\Autodesk(설치 파일 압축 해제 폴더)나 D:\SketchUp 처럼
/// Program Files 밖에 설치·압축 해제되는 일이 많아 그 안의 그림(.png)·설명서(.pdf)·.txt·.zip 이 분류 백업에 섞였습니다.
///
/// 판별 방법 (둘 중 하나라도 맞으면 '프로그램 폴더' → 그 폴더와 하위 폴더 전체를 백업하지 않음)
///   ① 폴더 안 파일 구성: 실행 부품(.dll .ocx .sys .arx 등)이 2개 이상이거나,
///      .exe 와 함께 .dll·.cab·autorun.inf·setup.ini 가 있거나, 제거 프로그램(unins000.exe 등)이 있으면 설치 폴더
///      → 사용자 문서 폴더(다운로드에 설치 파일 .exe 만 있는 경우)는 해당되지 않음
///   ② 이름: 드라이브 바로 아래의 알려진 상용 프로그램 폴더(Autodesk, SketchUp, Trimble 등, 이름에 포함되면)
///      와 어디에 있든 게임 라이브러리 폴더(steamapps 등)
/// 이름 목록은 설정 파일(ProgramRootKeywords, ProgramDirNames)에서 바꿀 수 있습니다.
/// </summary>
public static class ProgramFolders
{
    /// <summary>실행 부품 확장자 (폴더에 2개 이상이면 설치 폴더로 봄)</summary>
    private static readonly HashSet<string> BinaryExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".ocx", ".sys", ".drv", ".arx", ".crx", ".dbx", ".bpl", ".pyd", ".node",
    };

    /// <summary>.exe 와 함께 있으면 설치(미디어) 폴더로 보는 파일</summary>
    private static readonly HashSet<string> InstallerCompanions = new(StringComparer.OrdinalIgnoreCase)
    {
        "autorun.inf", "setup.ini", "setup.xml", "dlm.ini", "install.ini",
    };

    /// <summary>
    /// 폴더 안 파일 이름 목록으로 설치 프로그램 폴더인지 판단. 맞으면 이유(로그용), 아니면 null.
    /// (파일만 넘김, 하위 폴더 이름은 넘기지 않음)
    /// </summary>
    public static string? ReasonFromFiles(IEnumerable<string> fileNames)
    {
        int bin = 0, exe = 0, cab = 0;
        bool companion = false;
        foreach (var raw in fileNames)
        {
            var name = Path.GetFileName(raw);
            var ext = Path.GetExtension(name);
            if (name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                || name.Equals("uninstall.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("uninst.exe", StringComparison.OrdinalIgnoreCase))
                return $"제거 프로그램({name})이 있는 설치 폴더";
            if (BinaryExts.Contains(ext)) bin++;
            else if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)) exe++;
            else if (ext.Equals(".cab", StringComparison.OrdinalIgnoreCase)) cab++;
            else if (InstallerCompanions.Contains(name)) companion = true;
        }
        if (bin >= 2) return $"실행 부품(.dll 등) {bin}개가 있는 설치 폴더";
        if (exe >= 1 && (bin >= 1 || cab >= 1 || companion)) return "실행 파일(.exe)과 설치 부품이 함께 있는 설치 폴더";
        return null;
    }

    /// <summary>
    /// 경로 이름만으로 프로그램 폴더 안인지 판단 (폴더가 지금 없어도 됨 → 복원·기존 백업 정리에 사용).
    /// fullPath 는 파일(isDirectory=false, 마지막 조각은 파일 이름이라 검사 안 함) 또는 폴더의 전체 경로
    /// </summary>
    public static string? ReasonFromPath(string fullPath, bool isDirectory, IReadOnlyCollection<string> rootKeywords, IReadOnlyCollection<string> anyLevelNames)
    {
        if (string.IsNullOrEmpty(fullPath)) return null;
        // Windows 경로(C:\...)를 Linux 테스트에서도 같게 나누도록 \ 와 / 모두 구분자로 처리
        var parts = fullPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        int first = parts[0].EndsWith(':') ? 1 : 0;
        int dirEnd = isDirectory ? parts.Length : parts.Length - 1; // 검사할 폴더 조각 끝(제외)
        // 드라이브 바로 아래 폴더 (C:\Autodesk, D:\SketchUp 2023)
        if (first < dirEnd)
        {
            var top = parts[first];
            foreach (var k in rootKeywords)
                if (k.Length > 0 && top.Contains(k, StringComparison.OrdinalIgnoreCase))
                    return $"상용 프로그램 폴더({top})";
        }
        for (int i = first; i < dirEnd; i++)
            foreach (var n in anyLevelNames)
                if (parts[i].Equals(n, StringComparison.OrdinalIgnoreCase))
                    return $"프로그램·게임 폴더({parts[i]})";
        return null;
    }

    /// <summary>
    /// 파일 구성만으로는 프로그램 폴더로 보지 않을 사용자 폴더 (바탕 화면·문서·다운로드 등, 사용자 폴더 자체).
    /// 바탕 화면에 휴대용 프로그램(.exe + .dll)을 풀어 둬도 바탕 화면 전체가 빠지지 않게 함 (하위 폴더는 따로 판단)
    /// </summary>
    private static readonly HashSet<string> ProtectedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Desktop", "바탕 화면", "바탕화면", "Documents", "My Documents", "내 문서", "문서", "Downloads", "다운로드",
        "Pictures", "사진", "Videos", "동영상", "Music", "음악", "OneDrive", "Users", "사용자",
    };

    public static bool IsProtectedUserFolder(string dir)
    {
        var t = dir.TrimEnd('\\', '/');
        var name = Path.GetFileName(t.Replace('\\', '/'));
        if (ProtectedNames.Contains(name) || name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase)) return true;
        // 사용자 폴더 자체 (C:\Users\hong)
        var parent = Path.GetFileName((Path.GetDirectoryName(t.Replace('\\', '/')) ?? "").TrimEnd('/'));
        return parent.Equals("Users", StringComparison.OrdinalIgnoreCase) || parent.Equals("사용자", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>실제 폴더를 열어 설치 폴더인지 판단 (복원 위치 확인용). 읽기 실패·없음 → null</summary>
    public static string? ReasonFromDirectory(string? dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || IsProtectedUserFolder(dir) || !Directory.Exists(dir)) return null;
            return ReasonFromFiles(Directory.EnumerateFiles(dir).Take(2000));
        }
        catch { return null; }
    }
}
