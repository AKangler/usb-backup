namespace UsbBackup.Engine;

/// <summary>단계 상태 (화면 표시: 대기·진행·완료·건너뜀·실패)</summary>
public enum StepState { 대기, 진행, 완료, 건너뜀, 실패 }

/// <summary>단계 상태 변경 알림 (화면·로그용)</summary>
public sealed record StepUpdate(string Key, StepState State, string Note);

/// <summary>
/// 실행 단계 이름 (v1.6.0). 설정 파일(RunSteps)·CLI(--steps)·화면 체크박스가 같은 이름을 씁니다.
/// 순서 = 실행 순서.
/// </summary>
public static class StepKeys
{
    public const string Health = "Health", Backup = "Backup", Extras = "Extras", DevEnv = "DevEnv", Scan = "Scan", Upload = "Upload", Verify = "Verify";

    public static readonly (string Key, string Label, string Tip)[] All =
    [
        (Health, "⓪ PC 상태 점검", "디스크 건강·남은 공간·속도·최근 오류 기록을 점검하고 보고서·기록 누적 (v2.1.0, 문제가 있어도 백업은 계속)"),
        (Backup, "① 로컬 백업", "확장자 분류 백업 (1차 USB 또는 NAS 직접 모드면 NAS)"),
        (Extras, "② 기타 항목", "브라우저 즐겨찾기·스티커 메모·Outlook·프로그램 목록 등 (6-1 영역에서 선택)"),
        (DevEnv, "③ 개발자 환경", "winget·VS Code·Git·PowerShell·터미널·SDK 목록·환경변수 (6-2 영역에서 선택)"),
        (Scan, "④ 제외 파일 점검", "분류에 없어 빠지는 파일을 용량 순으로 CSV 저장 (읽기 전용, 드라이브 전체를 다시 훑어 시간이 걸림)"),
        (Upload, "⑤ NAS 업로드", "1차 백업 → NAS 사원 폴더 (체크 안 하면 NAS 에 올리지 않음)"),
        (Verify, "⑥ 검증", "백업이 원본과 같은지 확인 (읽기 전용)"),
    ];

    public static bool IsValid(string k) => All.Any(a => a.Key.Equals(k, StringComparison.OrdinalIgnoreCase));

    public static string Label(string k) => All.FirstOrDefault(a => a.Key.Equals(k, StringComparison.OrdinalIgnoreCase)).Label ?? k;
}
