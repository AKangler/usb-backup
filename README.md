# UsbBackup: USB 포터블 확장자별 분류 백업

## 핵심 요약
- **v2.1.0 추가**
  1. **백업 전 PC 상태 점검** ([PC 점검] 버튼, 실행 단계 ⓪): 디스크 건강·SSD 수명·온도·사용 시간·읽기 오류, 드라이브별 남은 공간, 시스템 드라이브·백업 USB 쓰기/읽기 속도, 최근 30일 디스크 오류·예기치 않은 종료·블루스크린 횟수를 모아 **정상/주의/위험**으로 판정합니다. `logs\pc_health_날짜.html` 보고서와 `health_history.csv` 기록을 남기고 지난 점검과 비교합니다. Windows 내장 기능만 쓰고 외부로 보내지 않습니다.
  2. **지능형 백업**: 빈 파일, 아주 작은 그림(아이콘), 웹페이지 저장 폴더(`이름_files`), 썸네일·캐시 폴더, 잠금·임시 이름 파일을 자동으로 빼고 미리보기에 건수·줄어든 용량을 보여 줍니다. 같은 내용 파일(중복)은 기본으로 알려 주기만 하고(목록 CSV), '하나만 백업'으로 바꿀 수 있습니다. 사원이 백업 폴더에서 같은 폴더의 파일을 여러 번 정리하면 그 폴더를 앞으로 뺄지 물어봅니다. 예전에 백업된 해당 파일은 `_삭제보관함`으로 옮깁니다.
- **v2.0.0 추가 (실기 재설치 결과 반영)**
  1. **상용 프로그램 백업 제외**: 오토캐드·스케치업처럼 Program Files 밖(C:\Autodesk, D:\SketchUp 등)에 설치·압축 해제된 프로그램의 그림·설명서가 백업에 섞이던 문제를 고쳤습니다. `.dll` 같은 실행 부품이나 제거 프로그램(unins000.exe)이 있는 폴더, 이름으로 아는 상용 프로그램 폴더는 통째로 건너뜁니다. **이미 백업된 그런 파일은 다음 백업 때 `_삭제보관함`으로 옮기고**(보관 기간 안에 되살릴 수 있음), 복원할 때도 되살리지 않습니다. 바탕 화면·문서·다운로드 폴더는 이 판단에서 보호됩니다.
  2. **백업 이름 자동**: 처음 실행할 때 이름 입력 칸에 이 PC의 컴퓨터 이름이 미리 들어 있어 그대로 [확인]하면 됩니다(비우면 PC 이름). Windows 계정은 자동으로 가져와 화면에 표시하고 `pc_identity.json`에 저장합니다.
  3. **새 PC 자동 복원**: [새 PC 복원…] → [자동 복원 시작…] 한 번으로, 윈도우 재설치 때 PC 이름·계정 이름을 다르게 입력했어도 **원래 PC 이름과 계정 이름으로 되돌린 뒤 파일·개발환경 설정까지 복원**합니다. 지금 계정이 로컬 계정이면 이름만 바꿔(비밀번호·폴더 그대로) 그 자리에서 복원하고, '새 계정 만들기'를 고르면 재부팅 후 그 계정으로 로그인할 때 프로그램이 스스로 떠서 복원을 이어 갑니다.
- **v1.9.0 추가**: **윈도우 재설치 후 '사용자만 고르면' 복원**. 백업할 때 사원 이름, Windows 로그인 이름, PC 이름, 사용자 폴더, 계정 종류를 `pc_identity.json`으로 함께 저장합니다(NAS에도 올라감). 비밀번호는 저장하지 않습니다. 포맷 후 USB에서 실행해 [새 PC 복원…]을 누르면 백업된 사용자 목록이 나옵니다. 1단계(선택, 관리자)에서 PC 이름 바꾸기와 로컬 계정 만들기를 하고, 확인창에 되돌리기 방법이 표시됩니다. 재부팅 후 그 계정으로 로그인해 2단계에서 파일과 개발환경을 복원합니다. 또 USB를 다른 자리 PC에 꽂으면 사원 이름을 다시 확인합니다.
- **v1.8.0 추가**: **PC 이름·사용자 이름이 바뀐 새 PC에서 복원**. ① 복원 창의 **PC 선택** 목록에서 옛 PC 이름 폴더를 고릅니다(명령줄 `--list-backups`, `--from-pc`). ② 일반 복원을 원래 위치로 할 때 `C:\Users\옛사용자`를 현재 사용자 폴더로 바꿔 복원합니다(옛 폴더가 이 PC에 없으면 자동으로 켜짐). ③ 개발자 환경 복원에서 settings.json·PowerShell 프로필·환경변수 PATH 같은 설정 안의 옛 사용자 경로를 바꿉니다(기본 꺼짐, 미리보기에서 바뀔 곳을 확인한 뒤 켬). 기존 파일은 여전히 덮어쓰지 않습니다.
- **v1.7.0 추가**: **개발자 환경 선택 복원**. [개발환경 복원…] 버튼이나 `--restore-dev`로 VS Code, Git, PowerShell 프로필, Windows Terminal, 환경변수, winget 프로그램 재설치, VS Code 확장 설치 가운데 **체크한 항목만** 복원합니다. 먼저 미리보기에서 대상 파일과 실행할 명령을 보여 주고, 기존 파일은 '건너뜀'(기본) 또는 '.bak 보관 후 교체' 중 고릅니다. .ssh·.env는 USB 백업에서만 복원되고, 환경변수는 목록에서 고른 이름만 적용합니다.
- **v1.6.0 추가**: ① **실행 단계 체크**: 로컬 백업, 기타 항목, 개발자 환경, 제외 파일 점검, NAS 업로드, 검증 가운데 **체크한 단계만** 순서대로 실행하고 나머지는 건너뜁니다. 예를 들어 ⑤ NAS 업로드를 체크하지 않으면 NAS에 올리지 않습니다. 진행 중에는 단계마다 대기·진행·완료·건너뜀·실패를 표시하고, 체크 상태는 설정에 저장돼 예약 실행에도 똑같이 적용됩니다. ② **개발자 환경 백업**: winget 목록, VS Code 설정·확장 목록, Git 설정, PowerShell 프로필, Windows Terminal, SDK·npm·pip 목록, 환경변수를 `기타설정\개발환경\`에 저장합니다. 비밀값은 길이·해시로만 남깁니다. .ssh와 .env는 기본 꺼짐이고 USB 전용입니다.
- **v1.5.0 추가**: ① **기타 항목 백업**: 브라우저 즐겨찾기(Chrome·Edge·Whale·Firefox), Windows 즐겨찾기, 스티커 메모, Outlook .pst/.ost, 설치된 프로그램 목록을 `기타설정\`에 저장합니다. 인증서는 선택 사항이고 NAS에는 올리지 않습니다. ② **제외 파일 점검**: 분류에 없어 빠지는 파일을 용량 순으로 보여 주고 분류에 추가합니다. ③ **복원**: 원래 위치나 지정 폴더로 되돌립니다. 덮어쓰지 않고 결과는 CSV로 남깁니다. ④ **인수인계**: NAS `인수인계\자리명`으로 복사합니다. 원본은 그대로 두고 manifest를 기록합니다.
- **v1.4.2 수정**: ipTIME ipDISK에서 업로드가 2분쯤 지나 "파일이 이미 있으므로 만들 수 없습니다"로 멈추던 문제를 고쳤습니다(아래 7장).
- **v1.4 추가 (NAS·사원별 백업)**: 사원 이름을 입력해 두면 NAS의 `사원 이름` 폴더로 올라갑니다. 진행 순서는 ① USB 1차 백업 → ② 사원이 필요 없는 파일 삭제 → ③ [NAS 업로드]입니다. 업로드할 때 manifest(SHA-256), 업로드 기록, 복사 후 검증이 함께 남습니다. 지운 파일은 '제외 목록'에 기록돼 다시 백업되지 않습니다. 이후 **NAS 직접 백업** 모드로 바꿔도 기록이 이어지고, 매일·평일·매주·매월 예약을 걸 수 있습니다. ipTIME, QNAP, Synology 모두 **Windows에 연결된 경로(Z: 또는 \\NAS\공유)**만 쓰며, 비밀번호는 저장하지 않습니다.
- **v1.3 추가**: **백업 검증**. GUI [검증] 버튼 또는 `--verify`로 `backup_index.csv`의 모든 항목을 확인합니다. 백업 파일이 있는지, 크기가 맞는지, SHA-256 해시가 원본과 같은지 비교하고 결과를 `logs\verify_날짜.csv`로 저장합니다. 읽기만 하고 파일은 바꾸지 않습니다.
- **v1.2 추가**: 저장 위치를 직접 지정할 수 있습니다. GUI의 [찾아보기]와 폴더명 입력란, CLI의 `--folder`·`--subfolder`를 쓰면 되고, 지정하지 않으면 기존처럼 `드라이브\PC_Backup\{PC이름}`에 저장합니다.
- **형태 (v1.1~)**: C# .NET 8 self-contained 프로그램 하나로 **WPF 화면(더블클릭)**과 **CLI(옵션을 주고 실행)**를 함께 지원합니다. 대상 PC에 .NET이나 Python을 설치할 필요가 없습니다.
- **동작 순서**: 관리자 권한 요청 → 백업 드라이브 자동 인식 → 쓰기·용량 점검 → Defender 임시 예외 등록 → 모든 고정 드라이브 스캔(시스템 폴더 제외) → 신규·변경 파일만 `분류\연\월` 폴더로 복사 → 원본에서 삭제된 파일은 `_삭제보관함`으로 격리(30일) → Defender 예외 원상복구.
- **백신 처리**: 백신을 강제로 끄지 않습니다. 대신 실행하는 동안에만 **Defender 예외를 등록했다가 끝나면 제거**하고, 타사 백신(알약, V3)이 감지되면 예외로 등록할 경로를 안내합니다. 이유는 아래 [백신 처리 방식](#백신-처리-방식-강제-중지-대신-예외-등록) 절에 정리했습니다.
- **구조**: `Engine`(백업 로직) → `App/BackupSession`(실행 순서, CLI와 GUI 공용) → `Gui`(WPF) / `Program`(CLI 진입점), `Platform`(Defender·작업 스케줄러 등 Windows 전용). 화면을 바꿔도 엔진은 그대로 씁니다.

---

## 1. 기능 목록

| 요구사항 | 구현 위치 | 내용 |
|---|---|---|
| 시스템 폴더 제외 | `Engine/PathFilter.cs`, `BackupConfig.ExcludedDirNames` | Windows, Program Files(x86 포함), ProgramData, AppData, $Recycle.Bin, 캐시·Temp, node_modules 등. 숨김 폴더, 정션(링크) 폴더, 시스템 폴더도 제외 |
| 임시파일 제외 | `PathFilter.TryGetCategory` | `~*`, `~$*`, 숨김·시스템·임시 특성 파일 제외 |
| 클라우드 전용 파일 | 〃 | OneDrive '온라인 전용' 파일은 읽는 순간 강제 다운로드가 일어나므로 건너뜀 |
| 확장자 분류 | `BackupConfig.Categories` | hangul, excel, powerpoint, 이미지, 포토샵, 일러스트, pdf_docs, archive, **영상**(.mp4 .mov .avi .mkv .mxf .wmv), **영상프로젝트**(.prproj .aep .drp .veg .fcpxml) |
| 영상 캐시 제외 | `ExcludedDirNames` | Media Cache, Media Cache Files, Peak Files, Render(s), CacheClip, ProxyMedia, Premiere 미리보기 폴더 |
| 드라이브·분류 선택 | `SourceDrives`, `EnabledCategories` | GUI 체크박스 또는 `--drives C,D`. 비워 두면 모든 고정 디스크와 전체 분류 |
| 저장 폴더 지정 (v1.2) | `BackupConfig.ResolvePaths` | `드라이브\저장폴더\하위폴더명`. 하위 폴더명에 `{PC}`, `{USER}` 토큰 사용 가능. 금지 문자, `..`, 드라이브 문자가 들어가면 시작 전에 막습니다 |
| 백업 검증 (v1.3) | `Engine/BackupVerifier.cs` | 존재·크기·SHA-256 비교. 결과를 문제/정상사유/참고로 나눠 CSV 보고서 저장. 아래 2-4 참조 |
| 예약 백업 | `Platform/ScheduleHelper.cs` | 평일·매일·매주(요일)·매월(날짜) + 시각 여러 개. `--yes`로 조용히 실행(작업 스케줄러, 최고 권한) |
| 사원 이름 (v1.4) | `BackupConfig.EmployeeName` | 첫 실행 때 입력 창, 설정에 저장. 폴더명 토큰 `{NAME}` |
| 사용자 제외 목록 (v1.4) | `Engine/UserExclusions.cs` | 백업 폴더에서 지운 파일 → `user_excluded.csv` 기록, 이후 백업·업로드 제외. 한꺼번에 절반 이상 사라지면 사고로 보고 제외하지 않음 |
| NAS 업로드 (v1.4) | `Engine/NasSync.cs` | 남은 파일만 NAS\사원 폴더로, 이미 올린 파일은 건너뜀, 복사 후 해시 검증, 지운 파일은 NAS에서도 삭제 |
| NAS 직접 백업 (v1.4) | `BackupSession` (Nas 모드) | NAS\사원 폴더로 증분 백업, 삭제보관함 없음, manifest 해시 기록·원본 대조 |
| 느린 NAS 대비 (v1.4) | `Engine/FileOps.cs` | 일시 오류는 2·5·10초 간격으로 재시도, `.partial` 덕분에 다시 실행하면 이어서 진행, 잠긴 파일은 바로 건너뛰고 로그 |
| 동명 파일 충돌 방지 | `BackupEngine.CopyOne/UniquePath` | `excel\2026\12\견적서.xlsx`, 충돌하면 `견적서_1.xlsx` |
| 원본 역추적 | `backup_index.csv` | 원본경로, 백업경로, 크기, 원본수정일시, 백업일시. UTF-8 BOM이라 엑셀에서 바로 열립니다 |
| 증분 백업 | `BackupEngine.IsSame` | 크기와 수정시간을 비교합니다(2초 오차 허용). `--hash` 옵션을 주면 SHA-256으로 다시 확인 |
| 변경 파일 보호 | `CopyOne` | 이전 버전은 덮어쓰지 않고 `_삭제보관함`으로 옮깁니다(랜섬웨어나 실수 저장 대비) |
| 삭제 파일 격리 | `QuarantineDeleted/PurgeQuarantine` | `_삭제보관함\yyyy-MM-dd\…`에 30일 보관 후 영구 삭제. 기록은 `quarantine_log.csv` |
| 드라이브 자동 인식 | `Engine/TargetLocator.cs` | ① 루트의 `.backup_target_id` ② 볼륨 라벨 `COMPANY_BACKUP` ③ `--target E:` |
| 백업 드라이브 스캔 제외 | `SourceDrives` + `AddExcludedRoot` | 백업 드라이브, 식별 파일이 있는 드라이브, exe 폴더는 스캔하지 않음(무한 복사 방지) |
| 사전 점검 | `SystemGuard.CanWrite`, `Program` | 쓰기 금지 USB 감지, 필요 용량과 여유 공간 비교(512MB 여유분 확보) |
| 안정성 | `Execute` | `.partial`로 복사한 뒤 이름 변경, 500건마다 인덱스 중간 저장, Ctrl+C로 안전하게 중단 |
| 업무 방해 최소화 | `SystemGuard` | 프로세스 우선순위 낮춤, 백업 중 절전 진입 방지 |
| 여러 PC 백업 | `Program` | `PC_Backup\{PC이름}\`으로 폴더를 나눠 USB 하나로 여러 대를 백업 |

### 소스 구조
```
src/UsbBackup/
├─ Program.cs              진입점: 인자 없으면 GUI, 있으면 CLI
├─ App/BackupSession.cs    실행 순서(점검 → Defender 예외 → 스캔 → 복사 → 원상복구), CLI·GUI 공용
├─ Gui/MainWindow.xaml(.cs) WPF 화면
├─ Engine/                 백업 로직 (UI·Windows API 의존 없음, 리눅스에서도 테스트 가능)
│   ├─ BackupConfig.cs  PathFilter.cs  TargetLocator.cs  BackupIndex.cs  BackupEngine.cs
└─ Platform/               Windows 전용: SystemGuard(UAC·Defender·절전), ScheduleHelper(작업 스케줄러)
```

### 백업 드라이브 폴더 구조
```
E:\
├─ .backup_target_id            ← 숨김 식별 파일
├─ UsbBackup\UsbBackup.exe      ← 실행 파일 (이 폴더는 스캔 제외)
└─ PC_Backup\
   └─ DESKTOP-1234\
      ├─ hangul\2025\03\보고서.hwp
      ├─ excel\2026\12\견적서.xlsx
      ├─ excel\2026\12\견적서_1.xlsx
      ├─ 이미지\…  포토샵\…  일러스트\…  pdf_docs\…  archive\…
      ├─ _삭제보관함\2026-12-05\excel\2026\12\견적서.xlsx
      ├─ _삭제보관함\quarantine_log.csv
      ├─ logs\backup_20261205_090000.log
      └─ backup_index.csv (+ .bak)
```

---

## 2. 사용법

### 2-1. 처음 한 번: 백업 USB 등록
```powershell
# USB(E:)에 UsbBackup 폴더를 복사한 뒤, 관리자 PowerShell에서
E:\UsbBackup\UsbBackup.exe --init
# 또는 볼륨 라벨을 COMPANY_BACKUP 으로 변경 (둘 중 하나만 하면 됨)
Set-Volume -DriveLetter E -NewFileSystemLabel 'COMPANY_BACKUP'
```

### 2-2. 화면(GUI)으로 실행 — 기본
USB의 `UsbBackup.exe`를 더블클릭하고 UAC 창에서 **예**를 누르면 아래 화면이 뜹니다.

> v1.4 화면 구성: **0 사원 / 1 백업 방식 / 2 1차 저장 위치 / 3 NAS / 4 원본 드라이브 / 5 분류 / 6 옵션 / 7 예약**. 버튼은 [미리보기] [백업 시작] [NAS 업로드] [중지] [검증] [백업 폴더 열기] [설정 저장]입니다. 처음 실행하면 사원 이름을 묻습니다. 아래 표는 v1.1~1.3 기준 설명이고, NAS 관련 내용은 2-5를 보세요.

| 영역 | 할 수 있는 일 |
|---|---|
| 1. 저장 위치 | 자동 인식된 드라이브 표시(✔ 등록됨). 목록에서 바꾸거나 [이 드라이브를 백업 드라이브로 등록]. **저장 폴더**: 직접 입력하거나 [찾아보기]로 폴더를 고르면 그 드라이브가 함께 선택됩니다. **하위 폴더명**: 기본 `{PC}`이고 비우면 하위 폴더 없이 저장합니다. 아래에 **최종 저장 위치**가 바로 표시됩니다 |
| 2. 백업할 드라이브 | C, D 등 원본 드라이브 체크(백업 드라이브는 목록에서 자동 제외) |
| 3. 백업할 분류 | 10개 분류 체크. 마우스를 올리면 확장자 표시 |
| 4. 옵션 | Defender 임시 예외, 해시 재확인 |
| 버튼 | [검증] 해시 비교(정확) 또는 빠른 검증(존재·크기) 선택 / [미리보기] 분류별 건수·용량과 대상 300건 표시 / [백업 시작] / [중지] / [설정 저장] exe 옆 `backup.config.json`에 저장 / [예약 등록]·[예약 해제] |
| 진행 상황 | 진행률 바, 현재 파일, 신규·변경·건너뜀·실패 건수, 실시간 로그 |

- 백업 중 창을 닫으면 중지 여부를 묻고, Defender 예외 제거와 인덱스 저장을 마친 뒤 닫힙니다.
- **예약 등록**을 누르면 exe와 설정이 `C:\ProgramData\UsbBackup`에 복사되고 작업 스케줄러(`\UsbBackup\Backup_1210`, `Backup_1750`)에 평일 예약이 만들어집니다. USB는 꽂을 때마다 드라이브 문자가 바뀌므로 로컬 사본으로 실행하고, 백업 드라이브는 그때마다 자동 인식합니다. 예약 시각에 백업 드라이브가 없으면 종료 코드 2로 조용히 끝납니다. 새 버전으로 바꾸면 [예약 등록]을 한 번 더 누르세요.

### 2-3. 명령줄(CLI)로 실행
옵션을 하나라도 주면 화면 없이 CLI로 동작합니다. 관리자 권한 승격 때문에 새 콘솔 창이 열릴 수 있습니다.
```powershell
E:\UsbBackup\UsbBackup.exe --dry-run      # 복사 없이 대상 목록과 용량만 확인
E:\UsbBackup\UsbBackup.exe --yes          # 실제 백업 (끝나면 바로 종료)
E:\UsbBackup\UsbBackup.exe --drives C,D --yes   # C, D 드라이브만
E:\UsbBackup\UsbBackup.exe --folder "백업\영업팀" --subfolder "{USER}" --yes   # E:\백업\영업팀\홍길동
E:\UsbBackup\UsbBackup.exe --folder "F:\회사백업" --subfolder none --yes       # F:\회사백업 에 바로 저장
E:\UsbBackup\UsbBackup.exe --target F:    # 자동 인식 대신 직접 지정
```

| 옵션 | 설명 |
|---|---|
| `--init [E:]` | 백업 드라이브 등록 (생략하면 exe가 있는 드라이브. C:는 거부) |
| `--target E:` | 백업 드라이브 직접 지정 |
| `--drives C,D` | 스캔할 드라이브 지정 (기본: 모든 고정 디스크) |
| `--folder 경로` | 저장 폴더. `백업\영업팀`처럼 쓰면 드라이브 루트 기준이고, `F:\회사백업`처럼 절대경로로 쓰면 백업 드라이브도 F:로 지정됩니다 (기본 `PC_Backup`) |
| `--subfolder 이름` | 하위 폴더명. `{PC}`, `{USER}` 사용 가능하고, `none`이면 하위 폴더를 만들지 않습니다 (기본 `{PC}`). PowerShell 5.1은 빈 문자열 인자를 넘기지 않아서 `none`을 씁니다 |
| `--dry-run` | 미리보기 |
| `--verify` | 백업 검증: 존재·크기·SHA-256 해시 비교 (읽기 전용) |
| `--verify-quick` | 빠른 검증: 존재·크기만 |
| `--name 홍길동` | 사원 이름 (폴더명 `{NAME}`) |
| `--nas Z:\회사백업` | NAS 경로 (드라이브 문자 또는 `\\NAS\공유`) |
| `--upload` | 백업 없이 USB 1차 백업 → NAS 업로드만 |
| `--mode nas` / `--mode staging` | NAS 직접 백업 / USB 1차 백업(기본) |
| `--hash` | 크기가 같고 시간만 다를 때 해시로 재확인 |
| `--include-removable` | 다른 USB 같은 이동식 디스크도 스캔 |
| `--no-defender` | Defender 임시 예외 등록 안 함 |
| `--yes` | 끝날 때 키 입력을 기다리지 않음. 부모 콘솔이 없으면 창 없이 로그 파일만 남김(작업 스케줄러용) |
| `--gui` | 옵션이 있어도 화면으로 실행 |
| `--extra-items Bookmarks,Outlook` | 기타 항목 선택 (Bookmarks, Favorites, StickyNotes, Outlook, Programs, Certificates / `none`=끔) (v1.5.0) |
| `--restore [local\|nas\|폴더]` | 복원 (`--restore-to 폴더`, `--categories excel,hangul`, `--from`/`--to 2026-01-01`, `--extras`, `--dry-run`) (v1.5.0) |
| `--scan-uncovered` | 제외 파일 점검, CSV 보고서 (v1.5.0) |
| `--steps backup,extras,devenv,scan,upload,verify` | 이번 실행 단계 지정 (생략 시 화면에서 저장한 체크 그대로) (v1.6.0) |
| `--dev-items Git,VSCode,…` | 개발자 환경 항목 (Winget, VSCode, Git, PowerShell, Terminal, ToolLists, EnvVars, Ssh, DotEnv / `none`) (v1.6.0) |
| `--restore-dev [local\|nas\|폴더]` | 개발자 환경 선택 복원 (`--restore-items VSCode,Git,…`, `--env PATH,JAVA_HOME`, `--existing skip\|backup`, `--dry-run`) (v1.7.0) |
| `--list-backups [local\|nas]` | 백업 안 PC 이름 폴더 목록 (v1.8.0) |
| `--from-pc PC이름` | `--restore`·`--restore-dev`·`--handover` 원본을 그 PC의 백업으로 (v1.8.0) |
| `--map-user auto\|off\|C:\Users\옛사용자` | 옛 사용자 경로를 현재 사용자로 바꿈. `--restore`는 원래 위치일 때만, `--restore-dev`는 설정 파일·.env 위치·환경변수 값 (v1.8.0) |
| `--health [--no-speed]` | PC 상태 점검만 (보고서·기록 누적, '위험'이면 종료 코드 1). 백업 전에 하려면 `--steps health,backup` (v2.1.0) |
| `--setup-pc [local\|nas] --from-pc PC이름` | 백업된 PC·사용자 정보대로 `--rename-pc`(PC 이름), `--create-user`(로컬 계정, 임시 비밀번호 입력), `--admin-group`. 관리자 권한, Y 확인 필요, `--dry-run` 가능 (v1.9.0) |
| `--handover 자리명` | NAS\인수인계\자리명 으로 복사 (`--items excel,기타설정\브라우저즐겨찾기`, `--from-source nas\|local`) (v1.5.0) |

종료 코드: `0` 성공, `1` 일부 파일 실패, `2` 백업 드라이브 없음, `3` 쓰기 불가 또는 공간 부족, `4` 취소.

### 2-4. 백업 검증 (v1.3)
```powershell
E:\UsbBackup\UsbBackup.exe --verify --yes         # 해시까지 비교 (정확, 용량만큼 시간 소요)
E:\UsbBackup\UsbBackup.exe --verify-quick --yes   # 존재·크기만 (빠름)
```
결과는 `저장위치\logs\verify_yyyyMMdd_HHmmss.csv`에 저장되고 엑셀로 바로 열립니다. 종료 코드는 문제가 없으면 0, 있으면 1입니다.

| 구분 | 상태 | 뜻 | 조치 |
|---|---|---|---|
| 일치 | (건수만 집계) | 백업이 원본과 같음 | 없음 |
| 정상사유 | 원본변경됨 | 백업한 뒤 원본이 수정됨 | 다음 백업 때 새 버전이 자동으로 복사됨 |
| 정상사유 | 원본삭제됨 | 원본이 지워짐 | 다음 백업 때 `_삭제보관함`으로 이동 |
| 문제 | 백업누락 | 기록에는 있는데 백업 파일이 없음 | 다음 백업 때 자동 재복사 |
| 문제 | 백업크기불일치 | 복사 중단·손상 | 다음 백업 때 자동 재복사(이전 파일은 보관함으로) |
| 문제 | 내용불일치 | 크기는 같은데 해시가 다름 | 해당 백업 파일을 지운 뒤 백업하면 재복사 |
| 문제 | 임시파일잔존 | 복사 중단으로 남은 `.partial` | 지워도 됨 |
| 참고 | 인덱스에없음 | 프로그램 기록에 없는 파일(직접 넣은 파일 등) | 확인만 |
| 참고 | 원본확인불가 | 원본 드라이브가 없음(다른 PC에서 검증) | 백업 존재·크기만 확인됨 |

> **알아 둘 점**: 지금 구조에서는 백업 폴더의 파일을 **직접 지우면** 다음 백업 때 "백업누락"으로 판단해 원본에서 다시 복사합니다. 필요 없는 파일을 정리한 상태를 유지하려면 '정리 제외 목록' 기능이 필요하며, NAS 업로드 설계와 함께 다룰 예정입니다.

### 2-5. NAS 업로드와 사원별 백업 (v1.4)

**권장 운영 순서**
```
① [백업 시작]        USB(E:)\PC_Backup\{PC} 에 분류 백업
② [백업 폴더 열기]   사원이 업무에 필요 없는 파일을 직접 삭제 (→ 다음부터 다시 백업 안 됨)
③ [NAS 업로드]       남은 파일만 Z:\회사백업\홍길동\PC이름 으로 복사 + 해시 검증 + 기록
④ (선택) 이후에는 '백업 후 자동 업로드' 체크 또는 'NAS 로 바로 백업' 모드 + 예약
```

**NAS 폴더 지정 방법 (v1.4.1)**

| NAS 경로 입력 | NAS 폴더명(기본 `{NAME}\{PC}`) | 실제로 올라가는 곳 |
|---|---|---|
| `Z:` 또는 `Z:\` (드라이브만) | `{NAME}\{PC}` | `Z:\홍길동\DESKTOP-1234` (자동 생성) |
| `Z:\회사백업` ([찾아보기]로 선택 가능) | `{NAME}\{PC}` | `Z:\회사백업\홍길동\DESKTOP-1234` |
| `\\192.168.0.10\backup` (UNC) | `{NAME}\{PC}` | `\\192.168.0.10\backup\홍길동\DESKTOP-1234` |
| `Z:\회사백업` | `{NAME}` (v1.4.0 방식) | `Z:\회사백업\홍길동` (PC 1대일 때만 권장) |

- 최종 경로는 화면의 NAS 영역 아래 안내 줄에 항상 표시됩니다. 없는 폴더는 업로드 때 자동으로 만듭니다.
- 기본값이 `{NAME}\{PC}`인 이유: 한 사원이 PC 2대를 쓰면 같은 폴더에서 서로의 파일을 덮어쓰거나 '삭제 반영'으로 지울 수 있기 때문입니다. 한 폴더에 다른 PC의 기록(manifest)이 있으면 프로그램이 업로드를 멈추고 알려 줍니다.
- NAS 폴더에 프로그램이 올리지 않은 같은 이름 파일이 이미 있으면 내용이 같을 때만 인정하고, 다르면 **덮어쓰지 않고 '충돌'로 기록**합니다(upload_log의 충돌 열).

**NAS 사원 폴더에 생기는 파일**

| 파일 | 내용 |
|---|---|
| `excel\2026\12\…` 등 | 정리 후 남은 백업 파일 (분류·연·월 구조 그대로) |
| `manifest.csv` | 상대경로, 크기, **SHA-256**, 기준 수정시각, 원본 경로, 업로드 일시, PC |
| `upload_log.csv` | 일시, **사원**, **PC**, 업로드, 이미 있음, NAS 삭제 반영, 새로 제외, 제외 누적, 실패, 잠김, 검증 실패, 용량, 충돌·중단(v1.4.1 추가 열) |
| `user_excluded.csv` | 사원이 정리한 파일 목록. **엑셀에서 줄을 지우면 다시 백업됩니다** |
| `backup_index.csv` | 원본 ↔ 백업 대응표. 덕분에 NAS 직접 모드로 바꿔도 증분이 이어집니다 |

**ipTIME(ipDISK)·QNAP·Synology 연결**
- 프로그램은 NAS 아이디·비밀번호를 **저장하지도, 입력받지도 않습니다**. Windows 탐색기에서 이미 연결된 경로만 사용하므로 NAS 제조사와 관계없이 SMB 공유면 같은 방식으로 동작합니다.
- **주의(관리자 권한과 Z: 드라이브)**: 이 프로그램은 관리자 권한으로 실행되는데, Windows는 일반 권한으로 연결한 네트워크 드라이브(Z:)를 관리자 프로그램에 보여주지 않습니다([Microsoft 문서](https://learn.microsoft.com/en-us/troubleshoot/windows-client/networking/mapped-drives-not-available-from-elevated-command)). [연결 확인]에서 Z:가 안 보이면 둘 중 하나를 하세요.
  1. NAS 경로를 `\\NAS의IP\공유폴더`(UNC)로 입력합니다. 자격 증명은 Windows 자격 증명 관리자에 저장된 것을 씁니다.
  2. 프로그램이 제안하는 `EnableLinkedConnections` 설정을 켜고 재부팅합니다. 되돌리려면 아래 명령으로 지웁니다.
     ```powershell
     Remove-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' -Name EnableLinkedConnections
     ```
- 예약 실행도 최고 권한으로 돌기 때문에 같은 조건이 적용됩니다. 예약을 NAS와 함께 쓰려면 위 1 또는 2가 필요합니다.
- ipDISK 외부 접속(인터넷 경유)은 느릴 수 있습니다. 실패하면 [NAS 업로드]를 다시 누르세요. 이미 올라간 파일은 건너뛰고 남은 파일만 올립니다.

**예약 (7번 영역)**: 주기(평일/매일/매주+요일/매월+날짜)와 시각(쉼표로 여러 개)을 고르고 [예약 등록]을 누릅니다. 예약에서 실행되는 내용은 저장된 설정을 그대로 따릅니다. USB 모드면 USB 백업을 하고, '자동 업로드'가 켜져 있으면 NAS 업로드까지 합니다. NAS 모드면 NAS로 직접 백업합니다.

### 2-6. v1.0으로 백업한 PC에서 v1.4.1 실행하기 (호환·이전)

결론부터 말하면 **그대로 실행해도 됩니다.** 기존 `F:\PC_Backup\{PC이름}` 폴더를 지우거나 덮어쓰지 않고 이어서 증분 백업합니다.

| 항목 | v1.0 | v1.4.1 | 결과 |
|---|---|---|---|
| 1차 백업 위치 기본값 | `PC_Backup\{PC}` | `PC_Backup\{PC}` (같음) | 같은 폴더를 그대로 사용 |
| `backup_index.csv` 형식 | 원본경로,백업경로,크기,원본수정일시,백업일시 | 같음 | 이미 백업한 파일은 다시 복사 안 함 |
| `_삭제보관함` | 30일 보관 | 같음 | 기존 보관 파일도 30일 기준으로 정리 |
| 사원 이름 `{NAME}` | 없음 | **NAS 폴더에만** 사용 | 1차 백업 폴더 규칙과 충돌 없음 |
| 새 분류(영상·영상프로젝트, v1.1) | 없음 | 있음 | 첫 실행 때 영상 파일만 새로 복사됨(용량 확인 필요) |

- 백업 드라이브를 고르면 프로그램이 `backup_index.csv`가 있는 기존 백업 폴더를 찾아 "기존 백업 있음 → 이어서 증분 백업" 또는 "새 백업 폴더"로 표시합니다. 저장 폴더 설정이 기존 위치와 다르면 [이 폴더로 이어서 백업] 버튼이 나타납니다.
- **주의 1**: v1.0 시절 백업 폴더에서 **손으로 지운 파일**은 v1.4부터 '사원이 정리한 파일'로 간주되어 다시 백업하지 않습니다(`user_excluded.csv`). 다시 받고 싶으면 그 줄을 지우면 됩니다. 한 번에 절반 넘게(20건 초과) 없어진 경우는 사고로 보고 제외하지 않고 다시 복사합니다.
- **주의 2**: 처음 실행할 때는 [미리보기]로 "새로 백업" 건수가 예상과 맞는지 확인하세요. 거의 전부가 새로 백업으로 나오면 저장 폴더가 기존 위치와 다른 것입니다.

### 2-7. 기타 항목 백업 (v1.5.0)
화면의 **6-1. 기타 항목**에서 고릅니다. 백업을 실행하면 확장자 분류 백업이 끝난 뒤 `백업폴더\기타설정\`에 저장됩니다.

| 항목 | 복사하는 것 | 복사하지 않는 것·주의 |
|---|---|---|
| 브라우저 즐겨찾기 (기본 켜짐) | Chrome·Edge·Whale의 프로필별 `Bookmarks`, Firefox `bookmarkbackups` | 비밀번호(Login Data)·쿠키·방문 기록은 복사하지 않습니다 |
| Windows 즐겨찾기 (기본 켜짐) | `C:\Users\사용자\Favorites` 폴더 | — |
| 스티커 메모 (기본 켜짐) | `plum.sqlite`(+`-wal`, `-shm`) | 메모 앱이 켜져 있어도 공유 읽기로 복사합니다 |
| Outlook (기본 켜짐) | `문서\Outlook Files\*.pst`, `AppData\Local\Microsoft\Outlook\*.pst, *.ost` | Outlook이 켜져 있으면 잠김으로 건너뜁니다. .ost는 서버 메일의 캐시라 다른 PC에서 바로 열 수 없습니다. 100MB 이상 파일은 이전 버전을 보관함에 두지 않습니다(USB 용량 보호) |
| 설치된 프로그램 목록 (기본 켜짐) | 레지스트리 기준 목록 → `installed_programs.csv` | 프로그램 자체는 복사하지 않습니다 |
| 공동·금융 인증서 (**기본 꺼짐**) | `AppData\LocalLow\NPKI` 등 | 켤 때 경고를 띄웁니다. **USB 1차 백업에만 저장하고 NAS 업로드·NAS 직접 모드·인수인계에서는 항상 뺍니다** |

- 바뀌지 않은 파일은 건너뜁니다. 바뀐 파일은 이전 것을 `_삭제보관함`(30일)으로 옮긴 뒤 교체합니다.
- [NAS 업로드] 때 `기타설정`도 함께 올라갑니다(인증서 제외). NAS 쪽 파일은 지우지 않습니다.
- 현재 로그인한 Windows 사용자 기준입니다. 한 PC를 여러 사람이 쓰면 각자 계정으로 실행해야 합니다.

### 2-8. 제외 파일 점검 (v1.5.0, 읽기 전용)
[제외 파일 점검]을 누르면 백업과 같은 제외 규칙으로 드라이브를 훑습니다. **확장자 분류에 없어 백업되지 않는 파일**을 확장자별·폴더별 용량 순으로 보여 주고 `logs\uncovered_날짜.csv`로 저장합니다. 필요한 확장자(예: `.dwg`)에 체크하고 분류를 고르거나 새로 입력하면 다음 백업부터 포함됩니다.
- **Downloads의 설치 파일(.exe .msi .iso 등)**과 시스템 파일은 '항상 제외'로 표시되고 분류에 추가할 수 없습니다. 테스트로 확인했습니다.
- `기타설정`, `logs`, `_삭제보관함`, `인수인계`는 분류 이름으로 쓸 수 없습니다.

### 2-9. 복원 (v1.5.0)
[복원…] 창에서 다음을 고릅니다.
1. **원본**: 1차 백업 폴더(USB), NAS 사원 폴더, 직접 선택 중 하나. `backup_index.csv`가 있어야 합니다.
2. **복원 위치**: 지정 폴더(기본, 바탕화면\복원_날짜) 또는 원래 위치. 지정 폴더에는 `복원폴더\C\Users\홍길동\Desktop\견적서.xlsx`처럼 원래 경로 구조로 들어갑니다.
3. **분류·기간**(원본 수정일): 모두 비우면 전체를 복원합니다.
4. **기타설정 포함**: 지정 폴더일 때만 됩니다. 원래 위치로는 되돌리지 않습니다(실행 중인 브라우저 설정 손상 방지).

- **같은 이름 파일이 있으면 절대 덮어쓰지 않고 '건너뜀'으로 기록**합니다. 원래 위치로 복원하면 지워진 파일만 되살아납니다.
- 결과는 `logs\restore_날짜.csv`에 남습니다(결과, 백업 파일, 복원 위치, 크기, 사유). 먼저 [미리보기]로 건수를 확인할 수 있습니다.
```powershell
# CLI 예: NAS에서 엑셀만, 2026년 상반기 수정분을 D:\복원 으로
.\UsbBackup.exe --restore nas --restore-to D:\복원 --categories excel --from 2026-01-01 --to 2026-06-30 --yes
```

### 2-10. 인수인계 폴더로 내보내기 (v1.5.0)
[인수인계…] 창에서 원본(NAS 사원 폴더 권장), **자리명**, 보낼 항목(분류 폴더, `기타설정\브라우저즐겨찾기` 등)을 고릅니다. 그러면 `NAS경로\인수인계\자리명`으로 **복사**됩니다.
- 원본 사원 폴더는 그대로 둡니다. 받는 폴더에 같은 이름의 다른 파일이 있으면 덮어쓰지 않고 `이름_1`로 저장합니다. 내용이 같으면 건너뜁니다.
- 받는 폴더의 `handover_manifest.csv`에 상대경로, 크기, SHA-256, 원래 PC 경로, 보낸 사원, PC, 일시가 쌓입니다.
- **개인정보 파일(급여명세, 주민번호, 개인 사진 등)은 프로그램이 골라내지 못합니다.** 보내기 전에 [백업 폴더 열기]로 직접 빼세요(화면에도 안내합니다). 인증서는 자동으로 제외됩니다.
- NAS는 관리자 계정을 공용으로 쓰므로 인수인계 폴더도 누구나 열 수 있습니다(6장 보안 주의).

### 2-11. 실행 단계 체크 (v1.6.0)
화면 아래쪽 **실행 단계**에서 할 일을 체크한 뒤 **[▶ 실행 (체크한 단계)]**를 누릅니다. [미리보기]도 체크한 단계 기준으로 보여 줍니다.

| 단계 | 하는 일 | 체크 안 하면 |
|---|---|---|
| ① 로컬 백업 | 확장자 분류 백업 (1차 USB, NAS 직접 모드면 NAS) | 분류 백업을 하지 않음 |
| ② 기타 항목 | 6-1 영역에서 고른 즐겨찾기·스티커 메모·Outlook·프로그램 목록 등 | 건너뜀 |
| ③ 개발자 환경 | 6-2 영역에서 고른 개발 도구 설정 | 건너뜀 |
| ④ 제외 파일 점검 | 분류 밖 파일 용량 순위 CSV (`logs\uncovered_날짜.csv`). 드라이브를 한 번 더 훑어 시간이 걸림 | 건너뜀 |
| ⑤ NAS 업로드 | 1차 백업 → NAS 사원 폴더 (이전 버전의 '자동 업로드' 체크를 대신함) | **NAS에 올리지 않음** |
| ⑥ 검증 | 백업이 원본과 같은지 확인. 6번 옵션에서 해시 비교 여부 선택(기본 빠른 검증) | 건너뜀 |

- 상태 표시: `· 대기` → `▶ 진행` → `✔ 완료` / `✖ 실패`, 체크하지 않은 단계는 `– 건너뜀`입니다. 상태에 마우스를 올리면 건수 등 요약이 보이고, 로그에도 `[단계]` 줄로 남습니다.
- 앞 단계가 **저장 위치 연결 끊김·공간 부족**으로 실패하면 뒤 단계는 '건너뜀(앞 단계 실패)'으로 처리합니다. 예를 들어 USB가 빠졌는데 NAS 업로드가 진행되는 일은 없습니다. 일부 파일만 실패한 경우에는 다음 단계를 계속합니다.
- NAS 직접 백업 모드에서 ⑤를 체크해도 '건너뜀(올릴 필요 없음)'으로 표시됩니다.
- **예약 실행도 같은 체크를 따릅니다.** 체크를 바꾸면 [설정 저장]을 누르세요. 예약용 설정 사본도 함께 갱신됩니다.
- 이전 버전 설정 파일(`RunSteps` 없음)은 ①②만 체크한 것으로 봅니다. 예전에 '자동 업로드'를 켰다면 ⑤도 체크됩니다.
- CLI: `--steps backup,extras,upload` 처럼 이번 실행만 바꿀 수 있습니다.

### 2-12. 개발자 환경 백업 (v1.6.0)
6-2 영역에서 항목을 고르고, 실행 단계 ③을 체크하면 `백업폴더\기타설정\개발환경\`에 저장됩니다.

| 항목 | 저장하는 것 | 비밀값 처리 |
|---|---|---|
| winget 설치 목록 | `winget export` 결과 JSON (새 PC에서 `winget import`로 재설치) | — |
| VS Code | settings.json, keybindings.json, tasks.json, snippets, 확장 목록(extensions.txt) | 확장 파일 자체는 복사 안 함 |
| Git | .gitconfig, .gitignore_global, .config\git\config | URL 안 `아이디:토큰`은 가림 |
| PowerShell 프로필 | WindowsPowerShell·PowerShell 폴더의 `*profile*.ps1` (gstart·gend 등) | `$token = "…"`, `password=…` 형태 값은 가림 |
| Windows Terminal | settings.json (스토어판·미리보기판·설치판) | — |
| SDK·npm·pip 목록 | `dotnet --list-sdks/--list-runtimes`, `node --version`, `npm ls -g`, `python -m pip list` | 설치돼 있지 않은 도구는 건너뜀 |
| 환경변수 | 사용자·시스템 환경변수 CSV | 이름에 KEY·TOKEN·SECRET·PASSWORD·PWD·CREDENTIAL·AUTH·PRIVATE 등이 있으면 값 대신 `(숨김: 길이 N, sha256 앞 8자리)` |
| **.ssh 폴더 (기본 꺼짐)** | 개인 키·config 원문 | **USB 전용**: NAS 직접 모드·NAS 업로드·인수인계에서 항상 제외 |
| **.env 파일 (기본 꺼짐)** | `DevProjectRoots`(기본 C:\dev, source\repos, Projects, Documents\GitHub, D:\dev)의 `.env`, `.env.*` 원문 | **USB 전용**, 위와 같음 |

- `node_modules`, `bin`, `obj`, `.git`, `.vs`, `dist`, `build`, `venv` 폴더는 찾지 않습니다.
- 가림 처리는 흔한 형태만 잡습니다. **비밀번호·토큰은 프로필이나 .gitconfig에 직접 쓰지 말고 Windows 자격 증명 관리자나 환경변수에 두세요.** 환경변수는 이름 규칙으로 가려집니다.
- 저장 위치 `기타설정\개발환경\비밀\`은 프로그램이 NAS·인수인계로 절대 내보내지 않는 폴더입니다.

### 2-13. 개발자 환경 복원 (v1.7.0)
새 PC나 포맷한 PC에서 2-12로 백업한 개발 환경을 **원하는 항목만** 되살립니다.

1. 화면: [개발환경 복원…] → 원본(로컬 USB / NAS / 폴더 직접) 선택 → 항목 체크 → [미리보기]. 미리보기에는 바뀔 파일 목록과 실행할 명령(winget import, code --install-extension)이 나옵니다. 확인하면 같은 선택으로 실제 복원합니다.
2. 명령줄 예시 (PowerShell 5.1):
```powershell
# 미리보기: VS Code 설정과 Git 설정만, 변경 없음
E:\UsbBackup\UsbBackup.exe --restore-dev local --restore-items VSCode,Git --dry-run
# 실제 복원: 기존 파일은 .bak 보관 후 교체, 환경변수는 JAVA_HOME 하나만
E:\UsbBackup\UsbBackup.exe --restore-dev local --restore-items VSCode,Git,EnvVars --env JAVA_HOME --existing backup
```

| 항목 키 | 복원 내용 | 비고 |
|---|---|---|
| VSCode | settings.json, keybindings.json, tasks.json, snippets | 확장 설치는 별도 항목 |
| VSCodeExtensions | `code --install-extension <id>` 실행 | 버전 표기는 떼고 최신 설치. `code` 명령이 PATH에 있어야 함 |
| Git | .gitconfig 등 | 가려진 URL 토큰은 복원되지 않음(다시 로그인) |
| PowerShell | 프로필 `*profile*.ps1` | 가려진 토큰 값은 직접 다시 입력 |
| Terminal | Windows Terminal settings.json | Terminal이 설치돼 있지 않으면 건너뜀 |
| WingetImport | `winget import -i … --ignore-unavailable` | 프로그램 재설치라 시간이 오래 걸림. 기본 꺼짐 |
| EnvVars | 사용자 환경변수 | **고른 이름만** 적용, 가려진 값(길이·해시)은 적용 거부, 이전 값은 보고서에 기록 |
| Ssh / DotEnv | .ssh, .env | **USB 백업에서만** 복원. 원본이 NAS면 차단 |

- 기존 파일: 내용이 같으면 '같음', 다르면 기본 '건너뜀'. `backup`을 고르면 `파일.bak_yyyyMMdd_HHmmss`로 남기고 교체합니다(백업 원본은 절대 바꾸지 않음).
- 결과는 `logs\dev_restore_*.csv`에 항목·대상·결과(복원/교체/건너뜀/같음/실패/차단/명령)로 남습니다. 비밀값 자체는 기록하지 않습니다.
- 되돌리기: 교체된 파일은 같은 폴더의 `.bak_…` 파일 이름을 원래대로 바꾸면 됩니다. 환경변수는 보고서의 '이전 값'으로 다시 설정하세요.

### 2-14. 새 PC에서 복원하기: PC 이름·사용자 이름이 바뀐 경우 (v1.8.0)
예를 들어 옛 PC가 `JF-600S`(사용자 `C:\Users\홍길동`)였고, 새 PC가 `NEW-PC`(사용자 `C:\Users\D`)인 경우입니다.

**1) 원본 고르기: PC 선택**
- 화면: [복원…] 또는 [개발환경 복원…]에서 원본(USB / NAS)을 고르면 **PC 선택** 목록에 백업이 있는 PC 이름 폴더가 최근 백업 순으로 나옵니다. 이 PC 이름 폴더가 있으면 그것이 먼저 선택되고, 없으면 가장 최근 백업이 선택됩니다.
- NAS는 내 사원 이름 폴더(`NAS경로\사원이름\`) 아래만 찾습니다. 다른 사원 폴더는 목록에 나오지 않습니다.
- 명령줄: `--list-backups local`로 목록을 본 뒤 `--from-pc JF-600S`로 고릅니다. `--from-pc`를 생략했는데 이 PC 이름 폴더가 없으면, 백업이 한 벌뿐일 때는 그것을 쓰고 여러 벌이면 목록을 보여 주고 멈춥니다.

**2) 일반 복원: 옛 사용자 → 현재 사용자**
- 원래 위치로 복원할 때, 백업 기록에서 가장 많이 나온 `C:\Users\이름`을 옛 사용자로 찾습니다.
- 그 폴더가 이 PC에 없으면 '바꿔 복원'이 **자동으로 켜집니다**. `C:\Users\홍길동\Desktop\견적.xlsx`는 `C:\Users\D\Desktop\견적.xlsx`로 복원됩니다.
- 끄면 그 파일들은 '실패(사용자 폴더 없음)'로 남습니다. 없는 사용자 폴더를 새로 만들지 않습니다.
- 지정 폴더 복원은 원래 경로 구조를 그대로 둡니다(바꾸지 않음).

**3) 개발자 환경 복원: 설정 안의 경로 바꾸기**
- 대상: VS Code settings.json 등 텍스트 설정, PowerShell 프로필, .gitconfig, .ssh config, .env 원래 위치, 환경변수 값(PATH 등).
- 세 가지 표기를 모두 바꿉니다: `C:\Users\홍길동`, JSON의 `C:\\Users\\홍길동`, `C:/Users/홍길동`. `C:\Users\홍길동2`처럼 이름이 이어지는 경로는 건드리지 않습니다.
- **기본은 꺼짐**입니다. 꺼 두고 [미리보기]를 누르면 "옛 사용자 경로 N곳이 그대로 복원됨"이 나오고, 켜고 누르면 바뀔 파일과 곳 수가 나옵니다. 확인한 뒤 실행하세요.
- 백업 원본은 바꾸지 않습니다. 바꾼 내용은 임시 파일로 만들어 복사한 뒤 지웁니다. BOM·한글은 그대로 유지합니다. ANSI(UTF-8이 아닌) 파일과 이진 파일은 깨질 수 있어 바꾸지 않고 그대로 복사합니다.

```powershell
# 새 PC에서: 백업 목록 보기 → 옛 PC 백업을 현재 사용자 폴더로 미리보기 → 실제 복원
E:\UsbBackup\UsbBackup.exe --list-backups local
E:\UsbBackup\UsbBackup.exe --restore local --from-pc JF-600S --map-user auto --dry-run
E:\UsbBackup\UsbBackup.exe --restore local --from-pc JF-600S --map-user auto
# 개발자 환경: 설정 안 경로까지 바꿔서
E:\UsbBackup\UsbBackup.exe --restore-dev local --from-pc JF-600S --restore-items VSCode,Git,PowerShell,EnvVars --env Path,JAVA_HOME --map-user auto --dry-run
```

### 2-15. 윈도우 재설치 후 사용자 골라 복원 (v1.9.0)
자리마다 USB를 꽂아 백업하고, 윈도우를 포맷·재설치한 뒤 같은 USB로 되살리는 순서입니다.

**포맷 전 (각 자리에서)**
1. USB에서 `UsbBackup.exe`를 실행합니다. 이 USB를 다른 자리에서 썼으면 **사원 이름을 다시 묻습니다**. 이 PC의 지난 백업에 저장된 이름이 있으면 그 이름이 미리 채워집니다.
2. [미리보기]로 백업 공간을 확인하고 [백업 시작]을 누릅니다. 백업 폴더(`PC_Backup\PC이름\`)에 `pc_identity.json`이 함께 저장됩니다.
   - 저장하는 것: 사원 이름, Windows 로그인 이름, PC 이름, 사용자 폴더, 계정 종류(로컬/Microsoft/도메인), 관리자 그룹 여부, OS, 백업 시각
   - 저장하지 않는 것: 비밀번호, SID, 이메일

**포맷 후 (새 Windows에서)**
1. Windows 설치 때 만든 계정(관리자)으로 로그인하고, USB의 exe를 **관리자 권한으로 실행**한 뒤 [새 PC 복원…]을 누릅니다.
2. 목록에서 사용자를 고릅니다. 목록에는 사원 이름, 로그인 이름, PC 이름, 계정 종류, 마지막 백업 시각이 나옵니다.
3. **1단계 (선택)**: 필요한 것만 체크합니다. [1단계 실행…]을 누르면 확인창에 바뀔 내용과 되돌리기 명령이 표시됩니다.

| 작업 | 실행 내용 | 되돌리기 |
|---|---|---|
| PC 이름 바꾸기 | `Rename-Computer` (재부팅 후 적용) | `Rename-Computer -NewName '이전이름' -Force` 후 재부팅 |
| 로컬 계정 만들기 | `New-LocalUser` + Users 그룹(선택 시 관리자 그룹). 임시 비밀번호는 저장하지 않으며, 첫 로그인 때 새 비밀번호로 바꾸게 함 | `Remove-LocalUser -Name '이름'` (로그인한 뒤라면 `C:\Users\이름` 폴더는 직접 정리) |

   - 이미 같은 PC 이름이거나 같은 계정이 있으면 건너뜁니다(기존 계정은 건드리지 않음).
   - Microsoft 계정과 도메인 계정은 만들 수 없어 안내만 합니다. Windows 설정 > 계정에서 추가한 뒤 2단계를 하세요.
   - 결과와 되돌리기 명령은 `백업폴더\logs\pc_setup_날짜.csv`에 남습니다. 비밀번호는 기록하지 않습니다.
   - 완료하면 재부팅 여부를 묻습니다. 15초 뒤 재부팅하며, `shutdown /a`로 취소할 수 있습니다.
4. **2단계**: 복원할 사용자로 로그인한 뒤 USB에서 다시 실행하고, [새 PC 복원…]에서 같은 사용자를 고릅니다.
   - [2단계 미리보기]를 확인한 뒤 [2단계 복원 시작]을 누릅니다. 파일이 원래 위치로 복원되고, 사용자 폴더가 다르면 지금 사용자 폴더로 경로를 자동으로 바꿉니다. 기존 파일은 덮어쓰지 않습니다.
   - '개발환경 복원 창 열기'를 체크하면 이어서 2-13의 창이 열립니다. 원하는 항목만 고르세요.
   - 지금 로그인한 사용자가 백업 사용자와 다르면 경고가 표시됩니다.

```powershell
# 명령줄로 같은 순서 (관리자 PowerShell)
E:\UsbBackup\UsbBackup.exe --list-backups local
E:\UsbBackup\UsbBackup.exe --setup-pc local --from-pc JF-600S --rename-pc --create-user --dry-run
E:\UsbBackup\UsbBackup.exe --setup-pc local --from-pc JF-600S --rename-pc --create-user   # Y 입력 → 임시 비밀번호 2번
Restart-Computer
# 그 사용자로 로그인 후
E:\UsbBackup\UsbBackup.exe --restore local --from-pc JF-600S --map-user auto --dry-run
E:\UsbBackup\UsbBackup.exe --restore local --from-pc JF-600S --map-user auto
```
> v1.8 이하로 만든 백업에는 정보 파일이 없습니다. 이 경우 PC 이름은 폴더 이름, 사용자는 백업 기록의 `C:\Users\이름`으로 추정해 '(추정)'으로 표시합니다. 1단계 계정 만들기는 계정 종류를 모르므로 쓸 수 없고, 2단계 복원은 할 수 있습니다. v1.9.0으로 한 번 더 백업하면 정보 파일이 생깁니다.

### 2-16. 새 PC 자동 복원 (v2.0.0)
윈도우를 다시 설치하면서 PC 이름이나 계정 이름을 다르게 입력했어도, 복원할 때 원래 이름으로 자동으로 되돌립니다.

1. 새 Windows에 로그인 → USB의 `UsbBackup.exe` 실행(관리자 권한 창 [예]) → **[새 PC 복원…]**
2. 백업된 사용자 목록에서 사용자를 고르면 '자동 복원' 칸에 할 일이 순서대로 표시됩니다.
3. **[자동 복원 미리보기]**로 확인 → **[자동 복원 시작…]** → 확인창(할 일·되돌리기 명령) [예]

| 지금 상태 | 자동으로 하는 일 | 재부팅 |
|---|---|---|
| PC 이름·계정 모두 같음 | 바로 복원 | 없음 |
| PC 이름만 다름 | PC 이름 바꾸기 → 바로 복원 | 끝나고 1번 |
| 계정 이름이 다름 (지금 계정이 로컬 계정, 기본) | PC 이름 + **지금 계정 이름 바꾸기**(비밀번호·`C:\Users\지금이름` 폴더 그대로, 경로는 자동 변경) → 바로 복원 | 끝나고 1번 |
| 계정 이름이 다름 + '새 계정 만들기' 선택, 또는 지금 계정이 Microsoft 계정 | PC 이름 + 원래 이름 로컬 계정 만들기(임시 비밀번호) → **자동 이어하기 등록** | 재부팅 → 그 계정으로 로그인하면 프로그램이 스스로 떠서 복원 |
| 원래 이름 계정이 이미 있음 | PC 이름만 바꾸고 이어하기 등록 (계정은 건드리지 않음) | 재부팅 → 그 계정으로 로그인 |
| 백업 계정이 Microsoft·도메인 계정 | PC 이름만 바꾸고 지금 계정 폴더로 경로를 바꿔 복원 | 끝나고 1번 |

- 복원 내용: 파일(원래 위치, **기존 파일은 덮어쓰지 않음**, 프로그램 폴더 파일 제외) + 개발환경 설정 파일(VS Code·Git·PowerShell·터미널, 기존 파일 건너뜀). 프로그램 재설치(winget)·VS Code 확장·환경변수·.ssh·.env는 자동으로 하지 않으니 [개발환경 복원…]에서 고르세요.
- 자동 이어하기: exe를 `C:\ProgramData\UsbBackup`에 복사하고, 작업 스케줄러 `\UsbBackup\ResumeRestore`(로그인할 때, 그 계정으로, 가장 높은 권한)와 공용 바탕화면 `UsbBackup 자동 복원 이어하기.cmd`를 만듭니다. 로그인하면 [예] 지금 복원 / [아니요] 다음 로그인 때 / [취소] 그만두기를 묻습니다. 복원이 끝나거나 [취소]하면 작업·정보 파일·바탕화면 파일을 지웁니다. USB 드라이브 문자가 바뀌어도 같은 경로로 찾습니다.
- 새 계정은 기본으로 관리자 그룹에 넣습니다(자동 이어하기가 UAC 없이 바로 뜨도록). 끄면 바탕화면 파일을 더블클릭해 관리자 암호로 실행하세요. 이때도 복원받을 사용자 폴더(`C:\Users\원래이름`)로 복원합니다.
- 명령줄: `--setup-pc local --from-pc 옛PC --rename-pc --rename-user` (지금 계정 이름 바꾸기, v2.0.0)

**되돌리기** (관리자 PowerShell, 결과 파일 `logs\pc_setup_날짜.csv`에도 적혀 있음)
```powershell
Rename-Computer -NewName '이전PC이름' -Force            # PC 이름 되돌리기 → 재부팅
Rename-LocalUser -Name '원래이름' -NewName '지금이름'    # 계정 이름 되돌리기
Remove-LocalUser -Name '원래이름'                        # 새로 만든 계정 지우기 (사용자 폴더는 직접 정리)
Unregister-ScheduledTask -TaskPath '\UsbBackup\' -TaskName 'ResumeRestore' -Confirm:$false   # 자동 이어하기 취소
Remove-Item 'C:\ProgramData\UsbBackup\resume_restore.json'
```

### 2-17. 설치 프로그램 폴더 제외 (v2.0.0)
- 백업하지 않는 폴더: ① 실행 부품(`.dll .ocx .sys .arx` 등) 2개 이상, `.exe`와 `.dll`·`.cab`·`autorun.inf`·`setup.ini`가 함께 있는 폴더, 제거 프로그램(`unins*.exe`, `uninstall.exe`)이 있는 폴더와 그 하위 전체 ② 드라이브 바로 아래 폴더 이름에 `Autodesk`, `SketchUp`, `Trimble`, `Hnc`, `Hancom`, `Bentley`, `Graphisoft`, `SOLIDWORKS`, `Rhino`, `Steam`, `Epic Games`, `Riot Games`, `XboxGames`가 들어 있는 폴더 ③ 어디에 있든 `steamapps`, `SteamLibrary` 등 게임 라이브러리.
- 보호: 바탕 화면·문서·다운로드·사진·동영상·음악·OneDrive·사용자 폴더 자체는 ①로 빠지지 않습니다(설치 파일 `.exe`만 있는 다운로드 폴더도 그대로 백업). 그 안의 하위 폴더는 따로 판단합니다.
- 기존 백업 정리: v1.9 이하가 백업한 프로그램 폴더 파일은 다음 백업 때 `_삭제보관함\날짜\`로 옮기고 `quarantine_log.csv`에 '프로그램폴더제외'로 남깁니다. 보관 기간(기본 30일) 안에는 그 폴더에서 되살릴 수 있습니다.
- 백업 로그에 건너뛴 설치 폴더 목록(앞 15곳)이 나옵니다. 사용자 파일이 빠졌으면 `backup.config.json`의 `"SkipProgramFolders": false` 로 예전처럼 되돌리거나 `ProgramRootKeywords`를 고치세요.
- 복원도 같은 규칙으로 프로그램 폴더 파일은 되살리지 않습니다(보고서에 '프로그램제외').

### 2-18. 백업 전 PC 상태 점검 (v2.1.0)
- 실행: [PC 점검] 버튼, 실행 단계 **⓪ PC 상태 점검** 체크(백업 앞에 자동), 또는 `UsbBackup.exe --health [--no-speed]`
- 점검 항목과 판정 기준

| 항목 | 읽는 곳 (Windows 내장) | 주의 | 위험 |
|---|---|---|---|
| 디스크 건강 | `Get-PhysicalDisk` HealthStatus | Warning | Unhealthy |
| SSD 수명(마모도) | `Get-StorageReliabilityCounter` Wear | 70% 이상 | 90% 이상 |
| 온도 | 같은 곳 Temperature | 60℃ 이상 | 70℃ 이상 |
| 읽기·쓰기 오류 | ReadErrorsUncorrected 등 | 1회 이상 | — |
| 남은 공간 (고정 드라이브) | 드라이브 정보 | 10% 미만 | 5% 미만 또는 5GB 미만 |
| 백업 드라이브 공간 | 드라이브 정보 | — | 필요 용량보다 적음 |
| 디스크·파일 시스템 오류 기록 | 시스템 이벤트 로그 (disk, Ntfs, volmgr, stornvme 등) | 1건 이상 | 10건 이상 |
| 블루스크린 | 이벤트 1001 (BugCheck) | 1회 이상 | — |
| 예기치 않은 종료 | 이벤트 41 (Kernel-Power) | 3회 이상 | — |
| 쓰기 속도 | 128MB 임시 파일 쓰기(끝나면 지움) | 10MB/s 미만 | — |

- 결과: 로그 요약, `백업폴더\logs\pc_health_날짜.html`(브라우저로 열기·인쇄), `logs\health_history.csv`(점검마다 한 줄, 지난번과 비교해 '나빠짐/좋아짐' 표시). USB가 없으면 `문서\UsbBackup_점검`에 저장.
- 관리자 권한이 없거나 USB로 연결된 디스크는 온도·마모도가 '확인 불가'로 나옵니다. 나머지는 그대로 점검합니다.
- 점검 결과가 '위험'이어도 백업은 멈추지 않습니다(먼저 백업하는 것이 안전). 끝나면 경고창으로 알려 줍니다.
- 예약 실행(`--yes`)에서는 USB에 매번 임시 파일을 쓰지 않도록 속도 측정을 건너뜁니다. 설정 `HealthSpeedTestMb`(0이면 측정 안 함), `HealthEventDays`(기본 30일).

### 2-19. 지능형 백업 (v2.1.0)
화면 **6-3. 지능형 백업**에서 규칙마다 켜고 끕니다(기본 모두 켬).

| 규칙 | 빼는 것 | 빼지 않는 것 |
|---|---|---|
| 빈 파일 | 0바이트 파일 | 내용이 조금이라도 있는 파일 |
| 아주 작은 그림 | 4KB 미만 .png .gif .bmp .jpg .webp .svg .ico (`TinyImageBytes`) | 그 이상 크기 그림, PDF·문서 |
| 웹페이지 저장 폴더 | `기사_files` 폴더 (옆에 `기사.htm`/`.html`/`.mht`가 있을 때만) | 이름만 비슷한 일반 폴더 |
| 썸네일·캐시 폴더 | thumbnails, Thumbs, GPUCache, Code Cache, CachedData, Crashpad, OneDriveTemp 등 | 사진·작업 폴더 |
| 잠금·임시 이름 | `.~lock.*`, 맥 부속 `._*`, 워드 임시 `~WRL*`·`~WRD*` (`~$*`는 예전부터 제외) | 일반 문서 |
| 중복 파일 | '하나만 백업'일 때 새로 백업할 두 번째 이후 사본 (이미 백업된 파일 우선으로 남김) | 기본 '알려 주기만'에서는 모두 백업하고 `logs\duplicates_날짜.csv`로 목록만 |

- 미리보기·로그: "지능형 제외: 파일 N건(xxMB 절약), 폴더 N곳"과 규칙별 건수.
- 예전 백업 정리: 예전 버전이 이미 백업한 해당 파일은 다음 백업 때 `_삭제보관함\날짜\`로 옮기고 `quarantine_log.csv`에 '불필요파일제외'로 남깁니다. 원본은 건드리지 않습니다.
- 복원: 같은 규칙에 걸리는 예전 백업은 복원하지 않습니다(보고서 '불필요제외').
- 사원 정리 학습: 사원이 백업 폴더에서 같은 원본 폴더의 파일을 5건 이상(`SuggestExcludeAfter`) 지우면, 백업이 끝난 뒤 "앞으로 뺄 폴더" 창이 뜹니다. 체크한 폴더는 `ExcludedFolders`에 들어가 다음 백업부터 빠지고, 체크하지 않은 폴더는 다시 묻지 않습니다(`IgnoredFolderSuggestions`). 되돌리려면 설정 파일에서 그 줄을 지우세요.
- AI·외부 API는 쓰지 않습니다. 파일 내용은 PC 밖으로 나가지 않습니다(중복 확인 해시도 PC 안에서만 계산).

### 2-20. 설정 바꾸기
exe 옆의 `backup.config.json`에서 볼륨 라벨, 저장 폴더(`BackupFolderName`), 하위 폴더명(`BackupSubFolder`), 보관 일수, 스캔 드라이브(`SourceDrives`), 백업 분류(`EnabledCategories`), 예약 시각(`ScheduleTimes`), 분류 규칙, 제외 폴더를 바꿀 수 있습니다. GUI의 [설정 저장]으로도 저장됩니다. 파일이 없으면 기본값으로 동작합니다.

---

## 3. 백신 처리 방식: 강제 중지 대신 예외 등록

요청하신 "실행할 때 백신이나 백업에 방해되는 설정을 강제로 중지"는 **그대로 구현하지 않았습니다.** 대신 같은 목적(백업이 막히지 않게)을 안전한 방식으로 달성합니다.

### 왜 강제로 끄지 않나요?
1. **오히려 실행이 막힙니다.** 백신 프로세스를 종료하거나 보호 기능을 끄는 동작은 랜섬웨어가 하는 대표적인 행동이라, 그 코드가 들어간 exe는 Defender, 알약, V3가 즉시 악성으로 차단하고 격리합니다.
2. **Windows가 막아 둡니다.** Defender의 변조 방지(Tamper Protection)가 켜져 있으면 외부 프로그램이 실시간 보호를 끌 수 없습니다. 알약이나 V3도 다른 프로그램이 자신을 끌 수 있는 공식 API를 제공하지 않습니다.
3. **보안 사고 위험이 있습니다.** 백업 중 백신이 꺼져 있는 동안 USB나 PC의 악성코드가 퍼질 수 있고, 사내 보안 감사에서도 문제가 됩니다.

### 대신 하는 일
| 단계 | 방식 | 근거 |
|---|---|---|
| 관리자 권한 | 매니페스트 `requireAdministrator`. 실행하면 UAC 창이 뜹니다 | `app.manifest` |
| Defender 예외 | 실행 중에만 exe 폴더와 백업 드라이브를 `Add-MpPreference -ExclusionPath`로 등록하고, 끝나면(오류나 취소 포함) `Remove-MpPreference`로 **제가 추가한 것만** 제거합니다. 원래 있던 예외는 건드리지 않습니다 | [Add-MpPreference](https://learn.microsoft.com/en-us/powershell/module/defender/add-mppreference), [Remove-MpPreference](https://learn.microsoft.com/en-us/powershell/module/defender/remove-mppreference), [Defender 예외 구성](https://learn.microsoft.com/en-us/defender-endpoint/microsoft-defender-antivirus-exclusions-configure) |
| 타사 백신 감지 | Windows 보안 센터(`root/SecurityCenter2`)에서 설치된 백신을 조회하고, 알약이나 V3가 있으면 예외로 등록할 경로를 화면에 안내합니다 | `SystemGuard.GetInstalledAntivirus` |
| 오탐 자체 줄이기 | `-Mode Folder`(onedir) 배포, 파일 버전 정보 포함, 가능하면 코드 서명 | 아래 비교표 |
| 사전 점검 | 쓰기 금지 USB, 용량 부족이면 시작 전에 중단하고 이유를 표시 | `SystemGuard.CanWrite` |

> 회사 보안 정책(Intune, GPO)으로 Defender 예외가 관리되는 PC에서는 예외 등록이 거부될 수 있습니다. 이때는 로그에 "예외 등록 실패"가 남고 백업은 계속 진행합니다. 실제로 차단되면 IT 관리자에게 `UsbBackup.exe` 경로의 예외 등록을 요청하세요.

### 배포 형태별 백신 오탐 비교
| 형태 | 명령 | 장점 | 단점 |
|---|---|---|---|
| 단일 exe | `.\build.ps1` | 파일 하나라 관리가 쉬움 | 실행 시 내부 압축 해제 구조라 휴리스틱 오탐 가능성이 상대적으로 높음 |
| **폴더형(onedir)** | `.\build.ps1 -Mode Folder` | 압축 해제가 없어 **오탐이 가장 적음**, 시작 속도도 빠름 | 파일 수백 개를 폴더째 복사해야 함 |
| 코드 서명 추가 | `signtool sign …` | SmartScreen 경고와 오탐을 크게 줄임 | 인증서 비용 발생 |

---

## 4. 언어 비교: C# vs Python

| 항목 | **C# .NET 8 (채택)** | Python + PyInstaller |
|---|---|---|
| 개발 난이도 | 중간 | 쉬움(코드가 가장 짧음) |
| 포터블 실행 | self-contained 단일 exe 또는 폴더형, 런타임 설치 불필요 | `--onefile`/`--onedir`, 런타임 설치 불필요 |
| 실행 파일 크기 | 약 70MB(WPF 포함 단일 exe, 압축 적용) / 폴더형 약 160MB | 약 10~30MB |
| 백신 오탐 | 낮음(네이티브 호스트) | `--onefile`은 오탐 사례가 잦음 |
| Windows 연동 | DriveInfo, UAC, 절전 방지, 트레이, 서비스를 기본 지원 | pywin32 등 추가 라이브러리 필요 |
| 32비트 PC | `-Arch x86`로 빌드 | 32비트 Python으로 따로 빌드 |
| 확장성(트레이, 스케줄, 대시보드) | WinForms·WPF·Windows 서비스로 자연스럽게 확장 | PySide6 등 추가 필요 |
| 성능(수십만 파일 스캔) | 빠름 | 보통 |

---

## 5. 빌드 (Windows PowerShell 5.1)

```powershell
# 빌드 PC에 한 번만: .NET 8 SDK 설치
winget install Microsoft.DotNet.SDK.8

cd C:\dev\usb-backup
.\build.ps1                          # dist\UsbBackup_Single_x64\UsbBackup.exe (+ .zip), 약 70MB
.\build.ps1 -Mode Folder             # 폴더형 (오탐 최소, 권장)
.\build.ps1 -Arch x86                # 32비트 구형 PC용
.\build.ps1 -Mode Folder -CopyTo E:  # 빌드 후 E:\UsbBackup 으로 바로 복사
```

### Git 작업 순서 (저장소 Private)
```powershell
cd C:\dev\usb-backup
gnew -CheckOnly                       # 1) 새 프로젝트 사전 검사 (비밀값·대용량 파일 점검)
# 검사 통과 후 GitHub(AKangler, Private)에 생성·업로드
gstart                                # 2) 작업 시작
.\build.ps1 -Mode Folder              # 3) 빌드
E:\UsbBackup\UsbBackup.exe --dry-run  # 4) 테스트 PC에서 미리보기 확인
gend "UsbBackup v2.1.0 백업 전 PC 상태 점검·지능형 백업"   # 5) 작업 종료·커밋
# 6) 테스트 PC에서 [PC 점검]·미리보기·백업 확인 후 버전 태그
gtag v2.1.0
```
> `dist/`, `bin/`, `obj/`, `*.zip`, 백업 데이터는 `.gitignore`로 제외됩니다. 이 프로젝트에는 비밀값이 없습니다.

### 되돌리기
- 백업은 원본을 읽기만 하고 수정하거나 삭제하지 않습니다.
- Defender 예외가 남아 있는지 의심되면 관리자 PowerShell에서 확인하고 제거합니다.
```powershell
(Get-MpPreference).ExclusionPath
Remove-MpPreference -ExclusionPath 'E:\','E:\UsbBackup'
```
- 예약을 없애려면 GUI [예약 해제] 또는 `schtasks /Delete /TN "UsbBackup\Backup_1210" /F` (1750도 같은 방식). 로컬 사본은 `Remove-Item C:\ProgramData\UsbBackup -Recurse`로 지웁니다.
- **저장 폴더를 바꾸면** 새 위치에는 인덱스가 없어서 첫 실행 때 전체 백업을 다시 합니다. 기존 위치의 백업은 그대로 남습니다. 예전 위치로 돌아가려면 저장 폴더를 `PC_Backup`, 하위 폴더명을 `{PC}`로 되돌리면 이어서 증분 백업합니다.
- 이전 버전으로 되돌리려면 이전 zip의 exe로 바꾸면 됩니다. 백업 폴더 구조와 `backup_index.csv` 형식은 같아서 그대로 이어집니다.
- 백업 결과가 이상하면 `PC_Backup\{PC이름}` 폴더를 지우고 다시 실행하면 전체 백업부터 다시 합니다.

---

## 6. 보안 주의 (v1.4 NAS)

| 위험 | 현재 상태 | 권장 조치 |
|---|---|---|
| **사원별 폴더 권한 없음** | NAS 관리자 계정 하나를 모든 PC가 공용으로 사용 → **어느 사원이든 다른 사원 폴더를 열람·수정·삭제할 수 있음**. 프로그램이 나눠 주는 건 폴더 이름뿐이고 접근 제한은 아님 | NAS에서 사원별 계정과 공유 폴더 권한을 설정하거나, 최소한 백업 전용 계정을 따로 만들어 관리자 계정을 PC에 남기지 마세요 |
| 관리자 계정이 PC에 저장됨 | Windows 자동 로그인과 네트워크 드라이브 자격 증명이 PC에 남아 있음 | PC를 분실하거나 다른 사람이 사용하면 NAS 전체가 노출됩니다. 백업 전용 저권한 계정을 권장합니다 |
| 랜섬웨어 | NAS가 Z:로 상시 연결돼 있으면 PC가 감염됐을 때 NAS 파일도 암호화될 수 있음 | NAS의 스냅샷·휴지통 기능을 켜세요(QNAP·Synology는 스냅샷 지원). 1차 USB 백업을 평소에 분리해 두는 것도 방어가 됩니다 |
| NAS 삭제 반영 | 사원이 정리한 파일은 NAS에서도 지워짐 (영구 보관 불필요 요청에 따름) | 실수로 지운 경우를 대비하려면 '정리·삭제한 파일은 NAS에서도 삭제' 체크를 끄세요 |
| 개인정보 | 업로드 기록에 사원 이름과 PC 이름이 남음 | 사내 개인정보 처리 기준에 맞춰 보관 기간을 정하세요 |

## 7. 전체 로직 검토 결과 (v1.4.1~v2.1.0)

| 영역 | 발견한 위험 | v1.4.1 조치 | 남은 위험 |
|---|---|---|---|
| 사용자·PC 되살리기 (v1.9.0) | 계정·PC 이름 변경은 시스템 변경, 비밀번호 유출, 기존 계정 덮어쓰기, USB를 다른 자리에서 써서 사원 이름이 섞임 | 관리자 권한에서만, 체크한 것만, 확인창에 되돌리기 표시, 이미 있으면 건너뜀, 비밀번호는 자식 프로세스 환경변수로만 넘기고 기록에서 가림, 첫 로그인 때 비밀번호 변경 강제, PC가 바뀌면 사원 이름 재확인 | Microsoft·도메인 계정은 자동 생성 불가. 회사 비밀번호 정책이 4자보다 엄격하면 계정 만들기가 '실패'로 남음(메시지 확인) |
| 프로그램 폴더 제외 (v2.0.0) | 사용자 파일이 있는 폴더를 프로그램 폴더로 잘못 보고 빼거나, 이미 백업된 파일을 지움 | 바탕 화면·문서·다운로드·사용자 폴더 보호, .exe 만 있는 폴더는 대상 아님, 기존 백업은 지우지 않고 삭제보관함으로, 로그에 건너뛴 폴더 표시, 설정으로 끄기 | .dll 이 든 개발 프로젝트 bin 폴더나 휴대용 프로그램 폴더 안 문서도 빠짐(로그 확인) |
| 자동 복원·이어하기 (v2.0.0) | 계정 이름 바꾸기·계정 만들기는 시스템 변경, 로그인 때 자동 실행이 남음 | 관리자만, 확인창에 할 일·되돌리기, 같은 이름 계정은 건드리지 않음, 비밀번호 저장 안 함, 끝나거나 취소하면 작업·정보·바탕화면 파일 삭제, 시스템 설정이 실패하면 복원하지 않고 멈춤 | 이름 바꾸기는 사용자 폴더 이름(C:\Users\지금이름)까지 바꾸지 않음(경로는 자동 변경). 표준 사용자 계정은 작업이 UAC 때문에 안 뜰 수 있어 바탕화면 파일 사용 |
| PC 상태 점검 (v2.1.0) | 속도 측정이 USB에 쓰기 부담, 관리자 아니면 값 누락, 판정 기준이 제조사마다 다름 | 128MB 임시 파일만 쓰고 바로 삭제, 예약 실행에서는 건너뜀, 못 읽은 값은 '확인 불가', Windows 판정(HealthStatus)을 1순위로 | USB 연결 디스크·일부 RAID는 SMART 값이 안 나옴. 정밀 진단은 제조사 도구 필요 |
| 지능형 백업 (v2.1.0) | 필요한 파일을 규칙이 잘못 뺌, 중복 건너뛰기로 사본 위치가 복원되지 않음 | 규칙마다 끄기, 미리보기에 건수·용량, 기존 백업은 삭제보관함으로(되살림 가능), 중복은 기본 '알려 주기만', 학습은 제안만 | 아주 작은 그림을 일부러 모으는 업무라면 '아주 작은 그림'을 끄세요 |
| 새 PC 복원 (v1.8.0) | 새 PC에서 옛 PC 이름 폴더를 못 찾음, 원래 위치 복원 시 없는 `C:\Users\옛사용자` 폴더를 새로 만듦, 설정 안 경로 바꾸다 비슷한 이름(kim/kimchi)·인코딩 깨짐 | PC 선택 목록(내 사원 폴더 안만), 없는 사용자 폴더는 만들지 않고 '실패'로 안내, 이름 경계 검사, BOM 유지, ANSI·이진 파일은 바꾸지 않음, 개발환경 바꾸기는 기본 꺼짐 | 옛 사용자 찾기는 가장 많이 나온 경로 기준이라 한 PC를 여러 사용자가 썼으면 직접 지정(`--map-user C:\Users\이름`) 필요. 화면에서는 자동 찾은 값만 고를 수 있음 |
| 개발자 환경 복원 (v1.7.0) | 복원하다 지금 쓰는 설정을 덮어씀, NAS에서 비밀값 복원, 가려진 값을 환경변수로 적용 | 기본 '건너뜀', 교체 시 .bak 보관, 비밀 항목은 NAS 원본 차단, 가려진 값 적용 거부, 환경변수는 고른 이름만, 미리보기 먼저 | winget·code 명령은 실제 PC 상태에 따라 실패할 수 있음(보고서에 '명령실패'로 남음) |
| 단계 선택과 이전 설정 | 이전 설정 파일에는 단계 정보가 없음 | `RunSteps`가 없으면 ①② + (자동 업로드였으면 ⑤)로 해석, 저장 시 `AutoUploadAfterBackup`도 함께 맞춤 | 이전 exe로 되돌리면 ③④⑥ 선택은 무시됨 |
| 개발자 비밀값 | .ssh 개인 키·.env·토큰이 공용 NAS로 새어 나감 | .ssh·.env 기본 꺼짐·USB 전용(NAS 직접·업로드·인수인계 제외), 환경변수·Git·프로필은 가림 처리 | 가림은 흔한 형태만 잡음. 프로필에 비밀값을 직접 쓰지 말 것 |
| **ipTIME ipDISK 업로드 중단 (v1.4.1 실기)** | 기록 파일(manifest.csv)을 기존 파일 위로 바꿔치기 저장 → ipDISK가 지원하지 않아 오류 183 "파일이 이미 있으므로 만들 수 없습니다". 1분마다 하는 중간 저장이 파일별 오류 처리 밖에 있어 두 번째 저장(약 2분)에서 업로드 전체가 멈춤 | **v1.4.2**: 바꿔치기가 안 되면 기존 파일을 `.ubold`로 이름 변경 → 새 파일로 교체 → 삭제(실패 시 되돌림, 다음 읽기 때 자동 복구). 모든 오류를 파일 단위 '실패'로 처리, 기록 저장 실패는 경고만, 남은 `.partial` 먼저 정리, 실패 파일 목록 표시 | 실제 ipDISK에서 재확인 필요 |
| Outlook .ost 용량 | 수 GB 파일이 바뀔 때마다 복사 | 100MB 이상은 이전 버전 보관 안 함, 저장 공간 부족 시 건너뜀 | Outlook 실행 중에는 잠김으로 건너뜀 |
| 인증서 유출 | 공용 NAS에 올라가면 누구나 열람 | 기본 꺼짐, 켜도 USB에만 저장, NAS·인수인계 항상 제외 | USB 분실 시 유출 위험 |
| NAS 경로 | `Z:`만 입력하면 Windows가 '현재 폴더' 기준 상대경로로 해석 | `Z:`→`Z:\` 자동 보정, UNC는 `\\서버\공유`까지 필수 | 없음 |
| PC 2대·같은 사원 | 같은 NAS 폴더에서 서로 덮어쓰기·삭제 반영 | 기본 폴더 `{NAME}\{PC}`, 다른 PC 기록 발견 시 중단, 삭제 반영은 내 PC 기록만 | v1.4.0으로 이미 `{NAME}` 폴더에 올렸다면 그 폴더는 그대로 남음(수동 정리) |
| NAS 기존 파일 | 사람이 넣은 같은 이름 파일 덮어쓰기 | 해시 같으면 인정, 다르면 '충돌'로 건너뜀 | 없음 |
| 파일 갱신 순서 | 이전 버전을 먼저 치운 뒤 복사가 실패하면 백업본이 비고, 다음에 '사원 삭제'로 오인 | 새 버전을 임시 파일로 먼저 복사 → 성공 후 이전 버전 보관함 이동 | 없음 |
| USB 빠짐·NAS 끊김 | 남은 파일마다 재시도 대기(수십 분) + 보관함 이동·NAS 삭제가 잘못 진행 | 연속 5건 실패 시 중단, 중단 시 보관함 이동·삭제 반영 생략, 1분마다 중간 저장 | 없음(다시 실행하면 이어서 진행) |
| 동시 실행 | 화면 실행 중 예약 실행이 겹침 | 전역 잠금, 겹치면 종료 코드 5로 건너뜀 | 없음 |
| 원본이 복사 직전 삭제 | 재시도 대기 낭비 | 원본이 없으면 재시도 없이 처리 | 없음 |
| 이름 규칙 | `CON`, `홍길동.` 같은 Windows 금지 이름 | 사원 이름·폴더명에서 거부 | 없음 |
| 예약 설정 | 설정을 바꿔도 예약은 옛 설정 사본 사용 | [설정 저장] 시 예약용 사본도 갱신 | 없음 |
| FAT32 USB | 4GB 넘는 영상 파일 복사 실패 | 미리 경고 | USB를 exFAT/NTFS로 포맷해야 해결 |
| 열린 파일 | Excel·한글로 열어 둔 파일 | 잠김으로 건너뛰고 다음에 재시도 | VSS 미지원(로드맵) |
| 긴 경로·한글 | 260자 초과 | 프로그램은 longPathAware | 사원이 탐색기로 정리할 때 260자 넘는 폴더는 탐색기 제약 |
| 관리자 권한·Z: | 관리자 앱에서 Z: 안 보임 | 안내 + UNC/EnableLinkedConnections | 실제 PC 확인 필요 |
| 예약 | 로그인 상태에서만 실행 | — | 로그오프·절전 중에는 실행 안 됨 |
| upload_log.csv 열 추가 | v1.4.0이 만든 기록 파일에는 충돌·중단 열 제목이 없음 | 새 줄에만 두 열이 붙음 | 엑셀에서 마지막 두 열 제목이 비어 보임(내용엔 문제 없음) |
| NAS 여유 공간 | UNC 경로는 여유 공간을 미리 못 잼 | 드라이브 문자일 때만 확인 | 공간 부족 시 연속 실패로 중단됨 |

**확인한 것 / 못 한 것**
- v2.1.0 확인(Linux, 엔진): 시나리오 216개 통과(기존 189 + 신규 27). 규칙별 판정(빈 파일·잠금·맥 부속·작은 그림, 웹페이지 폴더는 짝 .html 있을 때만, 캐시 폴더, 끄기), 실제 스캔에서 건너뜀·예전 백업 4건 삭제보관함 이동·원본 유지·재실행 0건, 중복 알려 주기(보고서)·하나만 백업, 복원에서 불필요 파일 제외, 정리 학습 제안·다시 묻지 않기·제외 폴더 적용, PC 점검 수집 결과 읽기(디스크 1개 객체 형태 포함)·판정 5가지·기록 비교·HTML 이스케이프·속도 측정(임시 파일 삭제)·예상 시간. Windows 단일 exe 빌드 성공.
- v2.1.0 못 한 것(Windows 필요): 실제 `Get-PhysicalDisk`·`Get-StorageReliabilityCounter`·`Get-WinEvent` 결과, 관리자 아닐 때 동작, [PC 점검] 창·6-3 화면·학습 제안 창.
- v2.0.0 확인(Linux, 엔진): 시나리오 189개 통과(기존 149 + 신규 40). 설치 폴더 판별(.dll·제거 프로그램·설치 미디어, 다운로드는 제외), 이름 규칙(C:\Autodesk, D:\SketchUp 2023, steamapps, 문서 안 Autodesk 는 유지), 바탕 화면 보호, 예전 백업의 프로그램 파일 3건 삭제보관함 이동·원본 유지·재실행 0건, 제외 파일 점검 반영, 복원 시 이름·설치 폴더로 제외와 끄기, 백업 이름 제안, 자동 복원 계획 9가지(같음·이름 바꾸기·새 계정·Microsoft 계정·기존 계정·관리자 아님·쓸 수 없는 이름·옛 백업), 계정 이름 바꾸기 계획·실행·되돌리기, 이어하기 정보 저장·드라이브 문자 변경 시 찾기·정리. Windows 단일 exe 빌드 성공.
- v2.0.0 못 한 것(Windows 필요): 실제 `Rename-LocalUser`·`Register-ScheduledTask`(로그인 때 실행) 동작, 재부팅 후 자동 이어하기 창, 공용 바탕화면 파일, 새 창 배치. 테스트 PC나 가상 머신에서 먼저 확인해 주세요.
- v1.9.0 확인(Linux, 엔진): 시나리오 149개 통과(기존 127 + 신규 22). 정보 파일 저장·읽기·교체·깨진 파일, v1.8 이하 백업 추정, 백업 목록에 사용자 표시, NAS 업로드 시 복사(실제 업로드 흐름 포함), 옛 사용자 폴더 1순위, PC 이름·계정 이름 규칙, 계획(관리자 아님·같은 이름·기존 계정·Microsoft 계정 건너뜀), 가짜 PowerShell로 실행·미리보기, 비밀번호가 스크립트·기록에 없고 오류 메시지에서도 가려짐, 관리자 그룹은 선택 시만.
- v1.9.0 못 한 것(Windows 필요): 실제 `Rename-Computer`·`New-LocalUser` 실행과 재부팅, 계정 종류 판정(`Get-LocalUser` PrincipalSource), 관리자 그룹 소속 판정, [새 PC 복원…] 창·사원 이름 재확인 창, 새 계정 첫 로그인 비밀번호 변경. 테스트 PC나 가상 머신에서 먼저 확인해 주세요.
- v1.8.0 확인(Linux, 엔진): 시나리오 127개 통과(기존 103 + 신규 24). 옛 사용자 찾기(Public 제외·JSON 표기 포함), 3가지 표기 바꾸기와 kimchi 경계, PC 이름 폴더 목록·고르기·검색 폴더 계산, 일반 복원 바꿔 복원(미리보기 무변경, 기존 파일 건너뜀, 보고서에 원래 경로, 지정 폴더는 안 바꿈), 개발환경 바꾸기(꺼짐 시 남는 곳 안내, 켬 시 파일 2개+PATH, BOM·한글 유지, 백업 원본 그대로, 재실행 '같음', 기존 파일 건너뜀, 임시 파일 정리), ANSI·이진 파일 제외.
- v1.8.0 못 한 것: 실제 Windows 화면(PC 선택 목록·자동 켜짐 표시), 실제 `C:\Users\…` 경로에서의 복원과 '없는 사용자 폴더' 차단(Linux에서는 Windows 경로를 만들 수 없어 판정 함수만 시험), 실제 NAS에서의 PC 목록, 레지스트리 환경변수 쓰기. 회사 PC에서 `--dry-run`으로 먼저 확인이 필요합니다.
- v1.7.0 확인(Linux, 엔진): 시나리오 103개 통과(기존 86 + 신규 17). 가짜 백업 폴더·가짜 명령으로 항목별 선택 복원, 미리보기 시 변경 없음·명령 목록 표시, 같은 내용 '같음', 건너뜀/.bak 교체, NAS 원본에서 .ssh·.env 차단, 환경변수 선택 이름만·가려진 값 거부, 확장 ID 버전 제거, 보고서 CSV 작성.
- v1.7.0 못 한 것: 실제 Windows 화면(복원 창), 실제 winget import·code --install-extension 실행, 레지스트리 환경변수 쓰기는 회사 PC에서 확인이 필요합니다.
- v1.6.0 확인(Linux, 엔진): 시나리오 86개 통과(기존 67 + 신규 19). 단계 설정 저장·불러오기·이전 설정 호환, 개발자 환경 7항목 수집(가짜 사용자 폴더·가짜 명령 결과), node_modules·bin 제외, 환경변수·Git URL·PowerShell 토큰 가림, .ssh·.env 기본 꺼짐·NAS 직접 모드 제외·USB 저장, NAS 업로드·인수인계에서 비밀 폴더 제외.
- v1.6.0 못 한 것: 단계별 실행 흐름 전체(화면·상태 표시 포함)는 Windows 드라이브·권한이 필요해 Linux에서 돌리지 못했습니다(컴파일과 코드 검토만). 실제 winget·code·npm·pip 명령, 레지스트리 환경변수, 예약 실행에서의 단계 적용은 회사 PC에서 확인이 필요합니다.
- v1.5.0 확인(Linux, 엔진): 시나리오 67개 통과. ipDISK 바꿔치기 거부 흉내(수정 전 코드는 같은 오류로 중단, 수정 후 통과), 기타 항목(가짜 사용자 폴더로 즐겨찾기·메모·Outlook, 비밀번호·방문기록 미복사, 인증서 기본 제외·NAS 제외), 제외 파일 점검(.exe .msi .iso 항상 제외, .dwg 분류 추가), 복원(지정 폴더·원래 위치·분류·기간·덮어쓰기 없음·NAS 원본), 인수인계(원본 유지·manifest·_1 저장·인증서 제외).
- v1.5.0 못 한 것: 실제 Windows 화면(새 창 3개 포함), 실제 브라우저·Outlook 실행 중 잠김 동작, 레지스트리 프로그램 목록, 실제 ipDISK 재업로드.
- 확인(Linux, 엔진만): 엔진 시나리오 24개 항목 통과. v1.0 형식 인덱스 이어받기, 기존 백업 인식, 수정분 보관함 이동, 갱신 실패 시 기존본 보존, 연속 실패 중단, NAS 경로 정리·검사, 이름 규칙, NAS 업로드·충돌 보호·PC 소유 검사, 사원 정리 반영·NAS 삭제, 검증 0건 문제. Windows용 단일 exe 빌드 성공.
- 못 한 것: 실제 Windows에서의 화면 동작, 실제 ipTIME NAS(Z:/UNC) 업로드, 관리자 권한에서 Z: 표시, schtasks 예약 실행, Defender 예외 등록·제거, FAT32 경고 표시. 이것들은 사용자 PC에서 확인이 필요합니다.

## 8. 알려진 제약과 다음 단계
- **열려 있는 파일**: Excel이나 한글에서 쓰기 잠금이 걸린 파일은 실패로 기록되고, 다음 실행 때 다시 시도합니다. 필요하면 VSS(볼륨 섀도 복사) 스냅샷 복사를 추가할 수 있습니다.
- **SmartScreen**: 서명하지 않은 exe는 처음 실행할 때 "Windows의 PC 보호" 창이 뜰 수 있습니다. "추가 정보 → 실행"을 누르거나 코드 서명을 적용하세요.
- **확장 로드맵**
  1. ~~WPF 화면~~, ~~작업 스케줄러 예약~~ (v1.1 완료) → 트레이 상주, 백업 드라이브 연결 시 자동 실행
  2. 열린 파일 백업용 VSS 스냅샷
  3. NAS 이중화: 백업이 끝난 뒤 `robocopy E:\PC_Backup \\NAS\backup\%COMPUTERNAME% /MIR /R:1 /W:1` 또는 Rclone 연동
  4. 중앙 대시보드: `backup_index.csv`와 로그를 사내 서버(또는 GCP Cloud Run API)로 요약만 전송. 파일 내용은 외부로 보내지 않습니다(데이터 주권)
