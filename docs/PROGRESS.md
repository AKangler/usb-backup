# 진행 기록

## 2026-12-05 v1.0.0 초안
- 언어: C# .NET 8 self-contained (사용자 결정)
- 구현: 제외 필터, 확장자 분류(8종), 연/월 폴더 + _n 리네이밍, backup_index.csv, 증분(크기+시간, 옵션 해시),
  변경 전 버전과 삭제 파일의 _삭제보관함 격리(30일), 드라이브 자동 인식(.backup_target_id / COMPANY_BACKUP),
  쓰기·용량 사전 점검, Defender 임시 예외 등록·자동 제거, 타사 백신 감지 안내, 절전 방지, 우선순위 낮춤
- 백신 강제 중지는 구현하지 않음(오탐 차단, 변조 방지, 보안 위험). README 3장 참조
- 검증: Linux에서 win-x64 빌드·단일 exe 게시 성공(경고 0). 엔진 단위 시나리오(신규 4, 재실행 시 변경없음 4,
  변경 1 + 삭제 1 → 격리 2) 통과. Windows 실기 테스트(UAC, Defender, 실제 드라이브)는 아직 안 함
- 다음: 실 PC에서 --dry-run → 백업 → gtag v1.0.0, 이후 WinForms/트레이, 작업 스케줄러, NAS robocopy

## 2026-12-06 v1.1.0 WPF GUI
- 같은 exe로 GUI(인자 없음)와 CLI(인자 있음) 지원. OutputType WinExe, CLI는 AttachConsole/AllocConsole
- GUI: 백업 드라이브 자동 인식 표시·변경·등록, 원본 드라이브/분류 체크박스, 미리보기·시작·중지,
  진행률·현재 파일·신규/변경/건너뜀/실패, 실시간 로그, 설정 저장, 평일 12:10·17:50 예약 등록/해제
- 실행 흐름을 App/BackupSession 으로 분리해 CLI와 GUI가 같은 코드를 탐
- --drives C,D, config SourceDrives / EnabledCategories / ScheduleTimes 추가
- 분류 추가: 영상, 영상프로젝트. 제외 추가: Media Cache, Peak Files, Render(s), CacheClip, ProxyMedia 등
- 예약 실행은 exe를 C:\ProgramData\UsbBackup 에 복사해 등록(USB 드라이브 문자 변동 대응)
- 검증: Linux에서 WPF 포함 win-x64 빌드 경고 0, 단일 exe(압축, 약 70MB, PE GUI 서브시스템)·폴더형 게시 성공.
  엔진 시나리오 통과(영상 분류, 캐시 폴더 제외, 분류 선택, 설정 저장·로드 한글 유지)
- 미검증: GUI 실제 화면·동작, UAC 창, Defender 예외, schtasks 예약 등록, CLI 콘솔 연결 (Windows 실기 필요)

## 2026-12-06 v1.1.0 실기 테스트 결과 (사용자)
- 업무 PC에서 미리보기 후 실제 백업 정상 완료
- 피드백: 저장 위치 지정 후 폴더명을 정하는 칸이 없음 → v1.2.0 반영. 백업 결과 검증 방법 문의 → 별도 진행 예정

## 2026-12-06 v1.2.0 저장 폴더 지정
- 설정 BackupSubFolder 추가({PC}/{USER} 토큰, 빈 값이면 하위 폴더 없음), 경로 계산을 BackupConfig.ResolvePaths 하나로 통일
- 폴더명 검사(금지 문자, '..', 드라이브 문자) 후 시작
- GUI: 저장 폴더 입력란 + [찾아보기](선택한 폴더의 드라이브 자동 선택) + 하위 폴더명 입력란 + 최종 저장 위치 실시간 표시,
  설정 저장에 반영, 미등록 드라이브로 예약 등록 시 등록 권유
- CLI: --folder (상대/절대경로), --subfolder (none = 없음)
- 기본 동작 유지: 미지정 시 드라이브\PC_Backup\{PC이름}, v1.1 설정 파일 그대로 호환(테스트 확인)
- 검증: WPF 포함 빌드 경고 0, 경로 계산·검사·사용자 지정 폴더 백업 시나리오 통과. GUI 실제 동작은 Windows 확인 필요

## 2026-12-06 v1.3.0 백업 검증
- Engine/BackupVerifier: 인덱스 기준 백업 존재·크기·SHA-256(원본이 그대로인 파일) 비교, 원본 변경·삭제는 정상사유로 구분,
  인덱스 밖 파일·.partial 잔존 탐지, logs\verify_날짜.csv 보고서(문제→정상사유→참고 순 + 요약 줄). 읽기 전용
- GUI [검증] 버튼(해시/빠른 선택, 결과 창에서 보고서 바로 열기), CLI --verify / --verify-quick, 종료 코드 0/1
- 엔진 보강: 백업본 크기가 기록과 다르면 다음 백업 때 자동 재복사
- 테스트: 백업 직후 6/6 일치. 손상 시나리오(원본변경·원본삭제·누락·내용변조·크기불일치·인덱스밖·partial) 전부 정확히 분류,
  재백업 후 누락·크기불일치 자동 복구 확인. 내용불일치는 수동 삭제 후 재백업 필요(문서화)
- 발견: 백업 폴더에서 직접 지운 파일은 다음 백업 때 다시 복사됨 → NAS 업로드 설계 시 '정리 제외 목록' 필요
- 미검증: GUI 검증 버튼·결과 창 실제 동작(Windows 확인 필요)

## 2026-12-06 v1.4.0 NAS 업로드·사원별 백업
- 사용자 환경: ipTIME NAS(ipDISK), Windows 11 부팅 시 자동 로그인되어 Z: 로 연결. 사원별 권한 없이 관리자 계정 1개 공용.
  NAS 영구 보관 불필요. 향후 QNAP·Synology 지원 희망
- 설계: NAS 는 드라이브 문자/UNC 경로로만 다루고 자격 증명은 저장하지 않음 → 제조사 무관(SMB)
- 사원 이름(첫 실행 입력·저장, {NAME} 토큰), NAS 사원 폴더 기본 {NAME}
- 사용자 제외 목록(user_excluded.csv): 백업 폴더에서 지운 파일은 이후 백업·업로드 제외. 대량 소실(절반 이상, 20건 초과)은 사고로 보고 제외 안 함
- [NAS 업로드]: 남은 파일만 복사, manifest.csv(SHA-256), upload_log.csv(일시·사원·PC·건수·제외), 복사 후 해시 검증,
  지운 파일 NAS 삭제 반영(프로그램이 올린 파일만), NAS 에 backup_index.csv·user_excluded.csv 기록 → 직접 모드로 이어짐
- NAS 직접 백업 모드: 삭제보관함 없음, 백업 후 manifest 갱신·원본 대조 검증
- 느린 NAS 대비: 재시도(2·5·10초), .partial 이어받기성 재실행, 잠긴 파일 즉시 건너뜀·로그
- 예약: 평일/매일/매주(요일)/매월(날짜) + 여러 시각, 기존 예약 정리 후 재등록. 백업 후 자동 업로드 옵션
- 관리자 권한에서 Z: 미표시 문제 안내 + EnableLinkedConnections 설정 제안(재부팅 필요), UNC 대안
- CLI: --name, --nas, --upload, --mode nas|staging
- 테스트(Linux, 로컬 폴더를 NAS 로 가정): USB 백업 6 → 사원 2건 정리 → 업로드 4·제외 2 → 재백업 시 재복사 0 →
  재업로드 전부 건너뜀 → 원본 수정·추가 정리 → 업로드 1·NAS 삭제 1 → NAS 직접 모드 전환 시 신규 0(증분 이어짐) →
  원본 삭제·신규 반영, manifest 해시·검증 3/3 일치. 빌드 경고 0
- 미검증: 실제 ipTIME NAS·Z: 접속, UNC, EnableLinkedConnections, 관리자 권한 GUI·예약(schtasks 주기별) 동작
- 보안 위험(README 6장): 사원별 권한 없음, 관리자 계정 공용, 랜섬웨어, NAS 삭제 반영

## 2026-12-06 v1.4.1 NAS 폴더 PC별 분리·v1.0 호환·전체 로직 검토
- 질문 답변: NAS 경로는 입력·[찾아보기]로 지정 가능, 드라이브만(Z:) 주면 Z:\{NAME}\{PC} 자동 생성, 최종 경로 화면 표시
- v1.0 호환: 기본 위치·인덱스 형식·보관함 동일 → F:\PC_Backup\{PC} 그대로 이어서 증분. 기존 백업 자동 인식 + [이 폴더로 이어서 백업] 버튼.
  {NAME}은 NAS 폴더에만 사용해 1차 폴더 규칙과 충돌 없음. 주의: v1.0 때 손으로 지운 백업은 제외 목록으로 처리됨
- 수정: NAS 경로 보정(Z:→Z:\, UNC 공유 필수), NAS 기본 폴더 {NAME}\{PC} + 다른 PC 기록 시 중단 + 삭제 반영은 내 PC분만,
  NAS 기존 파일 충돌 시 덮어쓰지 않음, 갱신 순서 '임시 복사 먼저'(실패 시 기존본 보존), 연속 5건 실패 시 중단(보관함·NAS 삭제 생략),
  인덱스 1분 주기 저장, 전역 잠금(종료 코드 5), FAT32 4GB 경고, Windows 예약어·끝 점 이름 거부, 설정 저장 시 예약 사본 갱신,
  원본 삭제 시 재시도 생략, upload_log 충돌·중단 열 추가
- 테스트(Linux, 엔진): 시나리오 24/24 통과 (tests/EngineScenarioTest.cs). Windows 단일 exe 빌드 성공(약 68MB)
- 미검증: Windows GUI, 실제 ipTIME NAS·UNC, 관리자 권한 Z:, schtasks 예약, Defender, FAT32 경고 표시
- 남은 위험: README 7장 표 참조 (VSS 미지원, 탐색기 260자, 로그오프 시 예약 미실행, UNC 여유 공간 미확인)

## 2026-12-06 v1.4.2 긴급 수정: ipTIME NAS 업로드 중 "파일이 이미 있으므로 만들 수 없습니다"
- 증상(사용자 실기, v1.4.1): USB 백업 후 자동 업로드(Z:\VOL1\DATA\유지민\JF-600S)가 22건 올린 뒤 약 2분 만에 [치명적 오류]로 전체 중단
- 원인: 권한 문제 아님. 기록 파일(manifest.csv 등)을 '임시 파일 → 기존 파일 위로 바꿔치기'로 저장하는데,
  ipDISK 드라이버가 덮어쓰기 이름 변경(MoveFileEx REPLACE_EXISTING)을 지원하지 않아 오류 183 발생.
  1분마다 하는 중간 저장(첫 저장은 파일이 없어 성공, 두 번째 저장에서 실패)이 파일 단위 예외 처리 밖에 있어 업로드 전체가 멈춤
- 수정: FileOps.ReplaceFile(기존 파일 → .ubold 로 이름 변경 → 새 파일 이름 변경 → .ubold 삭제, 실패 시 되돌림),
  읽을 때 .ubold 만 남았으면 자동 복구, 남은 .partial·.tmp 먼저 삭제 후 복사, 업로드·백업 모두 모든 오류를 파일 단위 '실패'로 집계,
  중간·마지막 기록 저장 실패는 경고만 남기고 계속, 결과에 실패 파일 목록 표시, 업로드만 실행 시 오류 메시지 처리
- 테스트: 바꿔치기 거부 NAS 흉내(SimulateNoReplaceForTest) 6항목 추가, 전체 30/30 통과. 수정 전 코드로는 같은 오류 메시지로 중단됨을 확인
- 미검증: 실제 ipDISK 에서 재실행 (사용자 확인 필요)

## 2026-12-06 v1.5.0 기타 항목·제외 파일 점검·복원·인수인계
- 사용자 승인(코디네이터 경유). 브라우저 종류·Outlook·인증서 질문은 미답 → 기본값: Chrome·Edge·Whale·Firefox, .pst/.ost, 인증서 옵션(기본 꺼짐)
- 기타 항목(Engine/ExtraBackup): 기타설정\ 에 즐겨찾기(Bookmarks·Firefox bookmarkbackups, 비밀번호·쿠키·방문기록 제외), Favorites, 스티커 메모(sqlite+wal+shm),
  Outlook(.pst/.ost, 100MB 이상은 이전 버전 보관 안 함, 공간 확인), 설치 프로그램 목록(레지스트리 → CSV), 인증서(NPKI, USB 전용, NAS·인수인계 항상 제외).
  공유 읽기 복사, 바뀐 파일만 교체·이전 것은 보관함, 잠김은 경고만(종료 코드에 반영 안 함). NAS 업로드 때 기타설정 동기화(삭제 없음). 검증에서 기타설정 제외
- 제외 파일 점검(Engine/UncoveredScanner): 분류 밖 파일 확장자·폴더 용량 순위, CSV, 분류 추가. 설치·시스템 확장자(.exe .msi .iso 등)는 항상 제외·추가 불가
- 복원(Engine/Restorer): backup_index 기준, 원래 위치/지정 폴더(드라이브 문자 폴더 구조), 분류·기간, 덮어쓰기 없음, restore_*.csv, 로컬·NAS·직접 선택, 기타설정은 지정 폴더만
- 인수인계(Engine/Handover): NAS경로\인수인계\자리명 으로 복사, 원본 유지, 같은 내용이면 건너뜀, 다르면 _1, handover_manifest.csv(SHA-256·원래 PC 경로), 개인정보 안내
- 공통: 복원·인수인계도 동시 실행 잠금(WithRunLock), GUI 6-1 영역·버튼 3개·창 3개(Gui/ToolWindows.cs), CLI --restore --restore-to --categories --from --to --extras --scan-uncovered --handover --items --from-source --extra-items
- 테스트(Linux, 엔진): 67/67 통과 (tests/EngineScenarioTest.cs). Windows 단일 exe 빌드 성공(약 68MB)
- 미검증: Windows 화면·새 창, 실제 브라우저/Outlook 잠김, 레지스트리 목록, 실제 ipDISK

## 2026-12-07 v1.6.0 실행 단계 체크·개발자 환경 백업
- 사용자 요청: 단계별로 체크해서 진행할 것과 안 할 것을 구별 (예: NAS 업로드는 체크 안 하면 진행 안 함)
- 실행 단계(Engine/Steps.cs, BackupConfig.RunSteps): ①로컬 백업 ②기타 항목 ③개발자 환경 ④제외 파일 점검 ⑤NAS 업로드 ⑥검증.
  체크한 단계만 순서대로 실행, 화면에 대기·진행·완료·건너뜀·실패 표시, 설정 저장 → 예약 실행에도 적용, CLI --steps.
  이전 설정(RunSteps 없음)은 ①② + AutoUploadAfterBackup 이면 ⑤. '자동 업로드' 체크박스는 ⑤ 단계로 대체(값은 호환용으로 함께 저장).
  앞 단계가 연결 끊김·공간 부족으로 실패하면 뒤 단계는 건너뜀. 검증 단계 해시 여부 옵션(VerifyStepHash, 기본 빠른 검증)
- 개발자 환경(Engine/DevEnvBackup.cs): winget export, VS Code(settings·keybindings·tasks·snippets·확장 목록), Git(.gitconfig 등, URL 토큰 가림),
  PowerShell 프로필(토큰·비밀번호 값 가림), Windows Terminal, dotnet SDK·런타임·node·npm·pip 목록, 환경변수(이름 규칙으로 값 대신 길이+해시).
  .ssh·.env 는 기본 꺼짐·USB 전용(기타설정\개발환경\비밀\), NAS 직접 모드·NAS 업로드·인수인계에서 항상 제외(ExtraBackup.IsSensitiveRel 로 통일).
  node_modules·bin·obj·.git 등 제외. CLI --dev-items
- 기타 항목 복사 루프를 ExtraBackup.CopyAll 로 분리(기타 항목·개발자 환경 공용)
- 테스트(Linux, 엔진): 86/86 통과 (기존 67 + 신규 19). Windows 단일 exe 빌드 성공
- 미검증: 단계별 실행 흐름·화면 상태 표시(Windows 필요), 실제 winget·npm·pip·레지스트리 환경변수, 예약 실행 단계 적용

## 2026-12-07 v1.7.0 개발자 환경 선택 복원
- 사용자 질문: 개발자 환경 백업을 어떻게 복원하나, 복원 로직에 있나 → v1.6.0 까지는 없었음(일반 복원은 기타설정을 지정 폴더로 꺼내기만). 원하는 항목만 복원하는 기능 추가(사용자 승인)
- 엔진(Engine/DevEnvRestorer.cs): 항목 VSCode·Git·PowerShell·Terminal·EnvVars(파일/값), WingetImport·VSCodeExtensions(명령), Ssh·DotEnv(비밀).
  기존 파일 정책 Skip(기본)/BackupAndReplace(.bak_yyyyMMdd_HHmmss 보관 후 교체), 같은 내용은 '같음'.
  미리보기(DryRun)는 복원예정·교체예정·명령예정만 기록. 비밀 항목은 원본이 NAS면 차단(USB 전용).
  환경변수는 고른 이름만 적용, 가려진 값(길이·해시) 적용 거부, 이전 값 기록(비밀 이름은 지문만). Terminal 미설치 시 건너뜀.
  winget import --ignore-unavailable --disable-interactivity, code --install-extension(버전 표기 제거). 보고서 logs\dev_restore_*.csv
- App: ToolSessions.RestoreDev (동시 실행 잠금). CLI --restore-dev [local|nas|폴더] --restore-items --env --existing skip|backup --dry-run
- GUI: [개발환경 복원…] 버튼 → DevRestoreWindow(원본 선택, 파일 항목/명령 항목 분리 체크, 환경변수 목록, 기존 파일 정책) → 미리보기 → 확인 후 실제 실행
- 테스트(Linux, 엔진): 103/103 통과 (기존 86 + 신규 17). Windows 단일 exe 빌드 성공
- 미검증: 실제 Windows 복원 창, 실제 winget import·code 확장 설치, 레지스트리 환경변수 쓰기

## 2026-12-08 v1.8.0 새 PC 복원 (PC 이름·사용자 이름 변경)
- 사용자 승인(코디네이터 경유): PC명·사용자명이 달라진 새 Windows 에서의 복원 지원
- 엔진(Engine/NewPcSupport.cs, 신규):
  BackupSets: 검색 시작 폴더(템플릿의 {PC} 앞까지: PC_Backup, NAS\사원이름) 아래 backup_index.csv 가 있는 폴더 목록(깊이 2, 최근 순), PC 이름으로 고르기.
  UserPathMap: 옛 사용자 찾기(Detect, Public·Default 제외), 경로 하나 바꾸기(MapPath), 글 안 바꾸기(ReplaceInText: C:\Users\a · C:\\Users\\a · C:/Users/a, 이름 경계 검사),
  ProfileOf, TryReadText(BOM 유지, BOM 없으면 엄격 UTF-8, ANSI·이진·5MB 초과는 제외)
- 일반 복원(Restorer): RestoreOptions.UserMap, 원래 위치 복원일 때만 경로 바꿈, Remapped 집계·보고서에 원래 경로.
  이 PC 에 없는 사용자 폴더(C:\Users\옛사용자)는 새로 만들지 않고 '실패'로 안내(ProfileExists). 기존 파일은 그대로 건너뜀
- 개발환경 복원(DevEnvRestorer): DevRestoreOptions.UserMap. 텍스트 설정 파일은 바꾼 내용을 임시 파일로 만들어 복사(백업 원본 불변, 끝나면 임시 폴더 삭제),
  .env 원래 위치·환경변수 값도 바꿈. 꺼져 있으면 미리보기에 '옛 경로 N곳 그대로' 안내(OldPathLeft, DetectedOldProfile)
- App/CLI: ResolveSourceRoot(pc), ListBackups, ResolveUserMap. --list-backups, --from-pc, --map-user auto|off|경로.
  --from-pc 없이 이 PC 폴더가 없으면 백업 한 벌이면 그것을, 여러 벌이면 목록 표시 후 중단
- GUI: PcPicker(PC 선택 콤보) 를 복원·개발환경 복원 창에 추가, 1차 백업·NAS 는 이 PC 폴더가 없어도 검색 폴더가 있으면 선택 가능.
  복원 창: 옛 사용자 폴더가 이 PC 에 없으면 '바꿔 복원' 자동 켬. 개발환경 창: 기본 꺼짐, 미리보기 결과에 바뀔/남는 곳 수 표시
- 테스트(Linux, 엔진): 127/127 통과 (기존 103 + 신규 24). Windows 단일 exe 빌드 성공
- 미검증(Windows 필요): PC 선택 화면·자동 켜짐, 실제 C:\Users 경로 복원과 없는 사용자 폴더 차단, 실제 NAS PC 목록, 레지스트리 환경변수 쓰기

## 2026-12-13 v1.9.0 사용자·PC 정보 백업과 새 Windows 복원
- 사용자 요청: 자리마다 USB 로 백업 → 포맷·재설치 → USB 에서 실행해 사용자만 고르면 사용자 이름·PC 이름까지 그대로 복원
- 엔진: Engine/PcIdentity.cs(신규) pc_identity.json (PC·로그인 이름·도메인·사용자 폴더·사원 이름·계정 종류·관리자 여부·OS·백업 시각, 비밀번호·SID·이메일 없음),
  저장은 ReplaceFile(ipDISK 대응), v1.8 이하 백업은 추정(Guess). BackupSet.Identity, UserPathMap.DetectFor(정보 파일 1순위).
  Engine/PcSetup.cs(신규) Plan/Apply: Rename-Computer, New-LocalUser + Users(S-1-5-32-545, 선택 시 544) + logonpasswordchg. 관리자·로컬 계정만,
  같은 이름·기존 계정 건너뜀, 비밀번호는 자식 PowerShell 환경변수로만(-EncodedCommand), 기록에서 가림, pc_setup_*.csv 에 되돌리기 명령
- 백업 흐름: 복사 단계가 있으면 정보 저장(BackupSession), NAS 업로드 때 복사(NasSync). Platform: GetAccountType(PrincipalSource), IsAdminGroupMember
- GUI: [새 PC 복원…] NewPcWindow (사용자 목록, 지금 PC 와 비교, 1단계 확인창·재부팅 질문, 2단계 원래 위치 복원 + 사용자 경로 자동 + 개발환경 창).
  USB 를 다른 PC 에 꽂으면 사원 이름 재확인(BackupConfig.EmployeeNamePc), 확인 전엔 이름 칸 비움
- CLI: --setup-pc [local|nas] --from-pc --rename-pc --create-user --admin-group --confirm-system --dry-run (Y 확인, 비밀번호 * 입력). --list-backups 에 사용자 정보 표시
- 테스트(Linux, 엔진): 149/149 통과 (기존 127 + 신규 22). Windows 단일 exe 빌드 성공
- 미검증(Windows 필요): 실제 PC 이름 변경·계정 생성·재부팅, 계정 종류 판정, 새 창·사원 이름 재확인 화면

## 2026-12-21 v2.0.0 실기 재설치 결과 반영
- 사용자 실기: 직접 백업 → Windows 11 재설치 → 복원까지 해 봄. 요청 3가지
  1) 백업 때 이름을 물을 때 PC 컴퓨터 이름을 자동으로 쓰고 계정은 자동으로 가져오기
  2) 재설치 때 PC 이름·계정 이름을 다르게 입력했어도 복원 때 원래 PC 이름·계정으로 모두 자동 복원
  3) 한글·MS 오피스는 백업 안 됐지만 오토캐드·스케치업 같은 상용 프로그램이 백업돼 있었음 → 빼기
- 원인(3): 한글·오피스는 Program Files(이미 제외)에 있지만 오토캐드 설치 파일 압축 해제(C:\Autodesk)·다른 드라이브 설치 등은 이름 제외에 걸리지 않아 .png·.pdf·.txt·.zip 이 분류 백업에 섞임
- 엔진: Engine/ProgramFolders.cs(신규) 파일 구성(.dll 2개+, exe+dll/cab/autorun.inf/setup.ini, unins*.exe)·이름(드라이브 바로 아래 Autodesk·SketchUp 등, 어디든 steamapps 등) 판별, 바탕 화면·문서·다운로드·사용자 폴더 보호.
  BackupConfig.SkipProgramFolders(기본 켬)·ProgramRootKeywords·ProgramDirNames. BackupEngine 스캔에서 폴더 통째 건너뜀(plan.ProgramDirs), 예전 백업분은 _삭제보관함 이동(사유 '프로그램폴더제외', result.ProgramRemoved).
  UncoveredScanner 같은 규칙. Restorer.SkipProgramFiles(기본 켬): 이름 또는 복원 위치 위쪽 폴더가 설치 폴더면 '프로그램제외'
- 백업 이름: 입력 칸에 컴퓨터 이름 미리 채움(BackupConfig.SuggestEmployeeName), 비우면 PC 이름, 메인 화면에 PC·계정(자동) 표시
- 자동 복원: Engine/AutoRestore.cs(신규) 계획(AccountAction: Same·RenameCurrent·CreateNew·LoginExisting·KeepCurrent), ResumeInfo(resume_restore.json, 드라이브 문자 바뀌어도 찾기).
  PcSetup 에 RenameUser(Rename-LocalUser, FullName 맞춤, 되돌리기 기록). Platform/ResumeHelper.cs(신규): exe 사본 + 작업 스케줄러 \UsbBackup\ResumeRestore(로그인 때, 그 계정, 최고 권한) + 공용 바탕화면 .cmd, 끝나면 정리.
  ScheduleHelper.Unregister 는 ResumeRestore 를 지우지 않음. ToolSessions.AutoRestoreFiles(파일 + 개발환경 설정 파일 4종, 대상 사용자 폴더 지정 가능)
- GUI: [새 PC 복원…] 맨 위 '자동 복원 (권장)' 칸(할 일 목록, 새 계정 만들기 선택, 관리자 그룹 기본 켬, 임시 비밀번호, 개발환경 설정), 미리보기·확인창(되돌리기 명령). --resume-restore 로 열리면 이어하기 창(예/아니요/취소)
- CLI: --setup-pc ... --rename-user, --resume-restore
- 테스트(Linux, 엔진): 189/189 통과 (기존 149 + 신규 40). Windows 단일 exe 빌드 성공
- 미검증(Windows 필요): 실제 Rename-LocalUser·Register-ScheduledTask·로그인 때 자동 실행·재부팅 흐름·새 창 화면

## 2026-12-24 v2.1.0 백업 전 PC 상태 점검 · 지능형 백업
- 사용자 요청: ① 백업 전에 PC 상태(하드디스크 상태·성능·기록)를 점검해 알려 주기 ② 임시 저장 파일 등 필요 없는 파일까지 백업되니 지능적으로 백업
- 설계 공유(대안 비교: 내장 PowerShell vs smartctl vs CrystalDiskInfo / 규칙+중복+미리보기 vs 정리 학습 vs 외부 AI) → 사용자가 권장안(내장 + 규칙·중복 알림·학습 제안) 선택
- 엔진: Engine/PcHealth.cs(신규) 수집 스크립트(Win32_OperatingSystem·Processor, Get-PhysicalDisk, Get-StorageReliabilityCounter, Get-WinEvent: disk·Ntfs 등 오류, Kernel-Power 41, BugCheck 1001), JSON 읽기, 용량, 속도(WriteThrough 임시 파일), 판정(정상/주의/위험), health_history.csv 비교, HTML 보고서
  Engine/SmartFilter.cs(신규) 규칙 EmptyFiles·TinyImages·WebPageFolders·CacheFolders·TempNames, 중복(같은 크기 → SHA-256) Report/Skip/Off, 보고서 duplicates_*.csv
  BackupEngine: 지능형 건너뜀(plan.SmartSkipped/SmartDirs), 예전 백업 정리(SmartCleanup → 삭제보관함 '불필요파일제외', result.SmartRemoved), 중복 처리
  UserExclusions.SuggestFolders(정리 학습), BackupConfig: SmartRules·TinyImageBytes·DuplicateMode·ExcludedFolders·IgnoredFolderSuggestions·SuggestExcludeAfter·HealthSpeedTestMb·HealthEventDays, PathFilter 가 ExcludedFolders 적용
  Restorer.SkipSmartJunk(기본 켬, '불필요제외'), StepKeys.Health(⓪ 맨 앞)
- App/GUI/CLI: ToolSessions.CheckHealth, BackupSession ⓪ 단계(위험이어도 백업 계속, 예약 실행은 속도 측정 생략), [PC 점검] 버튼, 6-3 지능형 백업 체크·중복 콤보, 백업 후 FolderSuggestWindow, --health [--no-speed]
- 테스트(Linux, 엔진): 216/216 통과 (기존 189 + 신규 27). Windows 단일 exe 빌드 성공
- 미검증(Windows 필요): 실제 SMART·이벤트 로그 값, 관리자 아닐 때, 새 화면들
