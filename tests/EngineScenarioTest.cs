// v1.4.1 엔진 시나리오 테스트 (Linux 에서 엔진만 컴파일해 실행)
using UsbBackup.Engine;
int pass = 0, fail = 0;
void Check(string name, bool ok, string extra = "") { if (ok) pass++; else fail++; Console.WriteLine($"[{(ok ? "PASS" : "FAIL")}] {name} {extra}"); }
var logs = new List<string>(); Action<string> log = s => logs.Add(s);
var root = Path.Combine(Path.GetTempPath(), "ubt_" + Guid.NewGuid().ToString("N")[..6]);
var src = Path.Combine(root, "src"); var drive = Path.Combine(root, "F"); var nas = Path.Combine(root, "Z");
Directory.CreateDirectory(src); Directory.CreateDirectory(drive); Directory.CreateDirectory(nas);
for (int i = 0; i < 10; i++) File.WriteAllText(Path.Combine(src, $"문서{i}.xlsx"), "v1-" + i);
var cfg = new BackupConfig { EmployeeName = "홍길동", CopyRetries = 2 };
var (_, broot) = cfg.ResolvePaths(drive);
BackupEngine NewEng() => new BackupEngine(cfg, new PathFilter(cfg), broot, log);

var sampleCfg = BackupConfig.Load("/home/claude/usb-backup/src/UsbBackup/backup.config.json", log);
Check("0 설정 예시 파일 읽기 (기타 항목 5개, NAS 폴더 {NAME}\\{PC})", sampleCfg.ExtraItems.Length == 5 && sampleCfg.NasSubFolder == "{NAME}\\{PC}", $"extras={sampleCfg.ExtraItems.Length} sub={sampleCfg.NasSubFolder}");
// 1) 최초 백업 (v1.0 과 같은 인덱스 형식)
var e = NewEng(); var p = e.Plan(new[] { src }, default); var r = e.Execute(p, default);
Check("1 최초 백업 10개", r.Copied == 10, $"copied={r.Copied}");
var header = File.ReadLines(Path.Combine(broot, "backup_index.csv")).First().TrimStart('\uFEFF');
Check("1 인덱스 헤더 v1.0 동일", header == "원본경로,백업경로,크기,원본수정일시,백업일시");
// 2) 재실행 → 증분 0건 (기존 백업 이어받기)
e = NewEng(); p = e.Plan(new[] { src }, default);
Check("2 이어서 증분: 새 작업 0건", p.Items.Count == 0, $"items={p.Items.Count}");
// 3) 기존 백업 자동 인식
var found = TargetLocator.FindExistingBackups(drive);
Check("3 기존 백업 폴더 인식", found.Count == 1 && found[0] == broot, string.Join("|", found));
// 4) 수정 → 업데이트, 구버전 보관함
File.WriteAllText(Path.Combine(src, "문서0.xlsx"), "v2-0-changed"); File.SetLastWriteTimeUtc(Path.Combine(src, "문서0.xlsx"), DateTime.UtcNow.AddMinutes(5));
e = NewEng(); p = e.Plan(new[] { src }, default); r = e.Execute(p, default);
var qdir = Path.Combine(broot, BackupEngine.QuarantineFolder);
Check("4 수정분 업데이트 + 구버전 보관", r.Updated == 1 && Directory.Exists(qdir) && Directory.EnumerateFiles(qdir, "*", SearchOption.AllDirectories).Any(), $"upd={r.Updated}");
// 5) 갱신 중 저장 실패(드라이브 오류 흉내) → 기존 백업본은 그대로 (복사 먼저 순서)
var f1 = Path.Combine(src, "문서1.xlsx");
File.WriteAllText(f1, "v2-1"); File.SetLastWriteTime(f1, new DateTime(2020, 1, 15));
File.WriteAllText(Path.Combine(broot, "excel", "2020"), "폴더 자리를 막는 파일");
e = NewEng(); var ent1 = e.Index.Entries.Values.First(x => x.SourcePath.EndsWith("문서1.xlsx"));
p = e.Plan(new[] { src }, default); r = e.Execute(p, default);
var bk1 = Path.Combine(broot, ent1.BackupRelPath);
Check("5 갱신 실패 시 기존 백업본 보존", r.Failed == 1 && File.Exists(bk1) && File.ReadAllText(bk1) == "v1-1" && e.Index.Entries[f1].BackupRelPath == ent1.BackupRelPath, $"failed={r.Failed}");
Check("5 임시파일 남지 않음", !Directory.EnumerateFiles(broot, "*.tmpcopy", SearchOption.AllDirectories).Any() && !Directory.EnumerateFiles(broot, "*.partial", SearchOption.AllDirectories).Any());
File.Delete(Path.Combine(broot, "excel", "2020"));
// 6) 연속 실패(드라이브 빠짐 흉내) → 5건에서 중단
var src2 = Path.Combine(root, "src2"); Directory.CreateDirectory(src2);
for (int i = 0; i < 8; i++) { var f = Path.Combine(src2, $"표{i}.xlsx"); File.WriteAllText(f, "x" + i); File.SetLastWriteTime(f, new DateTime(2019, 3, 1)); }
File.WriteAllText(Path.Combine(broot, "excel", "2019"), "막음");
e = NewEng(); p = e.Plan(new[] { src2 }, default); r = e.Execute(p, default);
Check("6 연속 실패 5회 → 중단", r.AbortedByFailures && r.Failed == BackupEngine.MaxConsecutiveFailures, $"failed={r.Failed} abort={r.AbortedByFailures}");
File.Delete(Path.Combine(broot, "excel", "2019"));
// 7) NAS 경로 정리·검사
Check("7 NormalizeNasPath(Z:)", BackupConfig.NormalizeNasPath("Z:") == "Z:\\");
Check("7 NormalizeNasPath(끝 \\ 제거)", BackupConfig.NormalizeNasPath("Z:\\회사백업\\") == "Z:\\회사백업");
var c2 = new BackupConfig { EmployeeName = "홍길동", NasPath = "Z:" };
Check("7 드라이브만 → 사원\\PC 자동 폴더", c2.ResolveNasRoot().Contains("홍길동") && c2.ResolveNasRoot().Contains(Environment.MachineName), c2.ResolveNasRoot());
Check("7 UNC 공유 없이 거부", new BackupConfig { EmployeeName = "a", NasPath = @"\\192.168.0.10" }.ValidateNas() != null);
Check("7 UNC 정상", new BackupConfig { EmployeeName = "a", NasPath = @"\\192.168.0.10\backup" }.ValidateNas() == null);
Check("7 Z: 정상", c2.ValidateNas() == null);
// 8) 이름 규칙
Check("8 예약어 CON 거부", BackupConfig.ValidateEmployeeName("CON") != null);
Check("8 끝 점 거부", BackupConfig.ValidateEmployeeName("홍길동.") != null);
Check("8 정상 이름", BackupConfig.ValidateEmployeeName("홍길동") == null);
// 9) NAS 업로드 + 충돌 파일 보호 + PC 소유 검사
var cfgN = new BackupConfig { EmployeeName = "홍길동", NasPath = nas, CopyRetries = 1 };
var nasRoot = cfgN.ResolveNasRoot().Replace('\\', Path.DirectorySeparatorChar);
var firstRel = NewEng().Index.Entries.Values.OrderBy(x => x.BackupRelPath).First().BackupRelPath;
var conflict = Path.Combine(nasRoot, firstRel.Replace('\\', Path.DirectorySeparatorChar));
Directory.CreateDirectory(Path.GetDirectoryName(conflict)!); File.WriteAllText(conflict, "누군가 직접 넣은 다른 파일");
var u = NasSync.Upload(cfgN, NewEng(), nasRoot, log, default);
Check("9 업로드", u.Uploaded >= 8 && u.Failed == 0, $"up={u.Uploaded} fail={u.Failed} vf={u.VerifyFailed}");
Check("9 매니페스트에 없는 기존 NAS 파일은 덮어쓰지 않음", u.Conflicts == 1 && File.ReadAllText(conflict) == "누군가 직접 넣은 다른 파일", $"conf={u.Conflicts}");
Check("9 자기 PC 폴더는 소유 검사 통과", NasSync.CheckPcOwnership(nasRoot, out _));
var mf = Path.Combine(nasRoot, NasManifest.FileName);
File.AppendAllText(mf, File.ReadLines(mf).Skip(1).First().Replace(Environment.MachineName, "OTHER-PC") .Replace(".xlsx", "_x.xlsx") + "\n");
Check("9 다른 PC 기록 있으면 차단", !NasSync.CheckPcOwnership(nasRoot, out var msg), msg.Split('\n')[0]);
// 10) 재업로드 → 이미 있음, 사원 정리 반영
var e2 = NewEng(); var del = e2.Index.Entries.Values.First(x => x.BackupRelPath != firstRel);
File.Delete(Path.Combine(broot, del.BackupRelPath));
var cfgN2 = new BackupConfig { EmployeeName = "홍길동", NasPath = nas, CopyRetries = 1 };
File.WriteAllLines(mf, File.ReadLines(mf).ToList().Where(l => !l.Contains("OTHER-PC")));
var u2 = NasSync.Upload(cfgN2, e2, nasRoot, log, default);
Check("10 재업로드: 사원 삭제 → 제외+NAS 삭제", u2.NewlyExcluded == 1 && u2.NasDeleted == 1 && !File.Exists(Path.Combine(nasRoot, del.BackupRelPath)), $"newEx={u2.NewlyExcluded} nasDel={u2.NasDeleted} already={u2.AlreadyThere}");
e = NewEng(); p = e.Plan(new[] { src }, default);
Check("10 제외 파일은 다시 백업 안 함", !p.Items.Any(i => i.Source.FullName == del.SourcePath), $"items={p.Items.Count} userEx={p.UserExcluded}");
// 11) 검증기
var v = new BackupVerifier(broot, log, true).Run(true, default);
Check("11 검증: 문제 0건", v.Problems == 0, $"total={v.Total} ok={v.Matched} normal={v.NormalChanges} prob={v.Problems}");
// 12) [v1.4.1 실기 오류 재현] ipDISK 처럼 '덮어쓰며 이름 바꾸기'를 거부하는 NAS
//     v1.4.1: 1분마다 manifest.csv 중간 저장 시 기존 파일 위로 바꿔치기 → 오류 183 → 업로드 전체 '치명적 오류'
FileOps.SimulateNoReplaceForTest = true;
try
{
    var e3 = NewEng();
    var chg = e3.Index.Entries.Values.First(x => x.BackupRelPath != firstRel);
    var chgPath = Path.Combine(broot, chg.BackupRelPath);
    File.WriteAllText(chgPath, "사원이 백업본을 수정"); File.SetLastWriteTimeUtc(chgPath, DateTime.UtcNow.AddMinutes(9));
    // 이전 시도에서 남은 .partial 흉내
    var stale = Path.Combine(nasRoot, chg.BackupRelPath) + ".partial"; File.WriteAllText(stale, "끊긴 조각");
    var u3 = NasSync.Upload(cfgN2, e3, nasRoot, log, default);   // manifest.csv 가 이미 있는 상태에서 저장 → 예전엔 여기서 중단
    Check("12 바꿔치기 미지원 NAS: 업로드 완료", u3.Uploaded == 1 && u3.Failed == 0, $"up={u3.Uploaded} fail={u3.Failed} already={u3.AlreadyThere}");
    Check("12 변경 파일 NAS 에 새 내용으로 교체", File.ReadAllText(Path.Combine(nasRoot, chg.BackupRelPath)) == "사원이 백업본을 수정");
    Check("12 .partial·.ubold 잔여 없음", !Directory.EnumerateFiles(nasRoot, "*.partial", SearchOption.AllDirectories).Any() && !Directory.EnumerateFiles(nasRoot, "*.ubold", SearchOption.AllDirectories).Any());
    var m3 = NasManifest.Load(nasRoot);
    Check("12 manifest 기록 유지", m3.Entries.Count >= 7 && File.Exists(Path.Combine(nasRoot, "upload_log.csv")), $"entries={m3.Entries.Count}");
    // 같은 내용 재업로드 → 이미 있음
    var u4 = NasSync.Upload(cfgN2, NewEng(), nasRoot, log, default);
    Check("12 재실행: 전부 이미 있음", u4.Uploaded == 0 && u4.Failed == 0 && u4.AlreadyThere >= 7, $"already={u4.AlreadyThere}");
    // 바꿔치기 중 끊겨 manifest.csv 는 없고 .ubold 만 남은 경우 → 읽을 때 자동 복구
    File.Move(mf, mf + FileOps.ReplaceBackupSuffix);
    Check("12 .ubold 자동 복구", NasManifest.Load(nasRoot).Entries.Count == m3.Entries.Count && File.Exists(mf));
}
finally { FileOps.SimulateNoReplaceForTest = false; }

// ═════════ v1.5.0 ═════════
// 13) 기타 항목 백업 (가짜 사용자 폴더)
var ud = Path.Combine(root, "user");
var dirs = new UserDirs(ud, Path.Combine(ud, "Local"), Path.Combine(ud, "Roaming"), Path.Combine(ud, "LocalLow"), Path.Combine(ud, "Docs"));
void W(string rel, string text) { var f = Path.Combine(ud, rel.Replace('\\', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
W(@"Local\Google\Chrome\User Data\Default\Bookmarks", "{chrome}");
W(@"Local\Google\Chrome\User Data\Default\Login Data", "비밀번호");
W(@"Local\Google\Chrome\User Data\Profile 1\Bookmarks", "{chrome2}");
W(@"Local\Microsoft\Edge\User Data\Default\Bookmarks", "{edge}");
W(@"Local\Naver\Naver Whale\User Data\Default\Bookmarks", "{whale}");
W(@"Roaming\Mozilla\Firefox\Profiles\ab.default\bookmarkbackups\bookmarks-2026.jsonlz4", "ff");
W(@"Roaming\Mozilla\Firefox\Profiles\ab.default\places.sqlite", "방문기록");
W(@"Favorites\회사\그룹웨어.url", "[InternetShortcut]");
W(@"Local\Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe\LocalState\plum.sqlite", "memo");
W(@"Local\Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe\LocalState\plum.sqlite-wal", "wal");
W(@"Docs\Outlook Files\메일보관.pst", "pst");
W(@"Local\Microsoft\Outlook\me@company.ost", "ost");
W(@"LocalLow\NPKI\yessign\USER\cn=홍길동\signCert.der", "인증서");
var ex1 = ExtraBackup.Run(cfg, broot, dirs, false, log, default);
var xroot = Path.Combine(broot, ExtraBackup.FolderName);
var xfiles = Directory.GetFiles(xroot, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(xroot, f).Replace('\\', '/')).ToList();
Check("13 기타 항목 10개 복사(즐겨찾기: 크롬2·엣지·웨일·파이어폭스, Favorites, 메모2, Outlook2)", ex1.Copied == 10, $"copied={ex1.Copied} files={xfiles.Count}");
Check("13 비밀번호·방문기록 복사 안 함", !xfiles.Any(f => f.Contains("Login Data") || f.Contains("places.sqlite")));
Check("13 인증서는 기본 꺼짐", !xfiles.Any(f => f.Contains(ExtraBackup.CertificatesFolder)));
Check("13 Whale·Edge·Chrome 프로필 구분 저장", xfiles.Contains("브라우저즐겨찾기/Chrome/Profile 1/Bookmarks") && xfiles.Contains("브라우저즐겨찾기/Whale/Default/Bookmarks"), string.Join(" | ", xfiles.Take(4)));
var ex2 = ExtraBackup.Run(cfg, broot, dirs, false, log, default);
Check("13 재실행: 모두 그대로", ex2.Copied == 0 && ex2.Unchanged == 10, $"same={ex2.Unchanged}");
W(@"Local\Google\Chrome\User Data\Default\Bookmarks", "{chrome-changed}"); File.SetLastWriteTimeUtc(Path.Combine(ud, "Local/Google/Chrome/User Data/Default/Bookmarks"), DateTime.UtcNow.AddMinutes(3));
var ex3 = ExtraBackup.Run(cfg, broot, dirs, false, log, default);
var qx = Directory.GetFiles(Path.Combine(broot, BackupEngine.QuarantineFolder), "Bookmarks", SearchOption.AllDirectories);
Check("13 바뀐 즐겨찾기 교체 + 이전 것은 보관함", ex3.Copied == 1 && File.ReadAllText(Path.Combine(xroot, "브라우저즐겨찾기/Chrome/Default/Bookmarks")) == "{chrome-changed}" && qx.Length == 1);
var cfgCert = new BackupConfig { EmployeeName = "홍길동", ExtraItems = ["Certificates"] };
var exN = ExtraBackup.Run(cfgCert, Path.Combine(root, "nasdirect"), dirs, true, log, default);
Check("13 NAS 직접 모드: 인증서 복사 안 함", exN.Copied == 0 && exN.SkippedSensitive == 1);
var exC = ExtraBackup.Run(cfgCert, broot, dirs, false, log, default);
Check("13 인증서 켜면 USB 에만 복사", exC.Copied == 1 && File.Exists(Path.Combine(xroot, "인증서/LocalLow_NPKI/yessign/USER/cn=홍길동/signCert.der")));
var u5 = NasSync.Upload(cfgN2, NewEng(), nasRoot, log, default);
Check("13 NAS 업로드: 기타설정 올림, 인증서 제외", u5.ExtrasUploaded == 10 && Directory.Exists(Path.Combine(nasRoot, "기타설정")) && !Directory.Exists(Path.Combine(nasRoot, "기타설정", "인증서")), $"extras={u5.ExtrasUploaded} fail={u5.Failed}");
var v2 = new BackupVerifier(broot, log, true).Run(false, default);
Check("13 검증: 기타설정은 문제·참고로 잡지 않음 (12번에서 일부러 고친 백업본 1건만 문제)", !v2.Rows.Any(r => r.BackupRelPath.Contains(ExtraBackup.FolderName)) && v2.Problems == 1, $"prob={v2.Problems} info={v2.Infos}");

// 14) 백업 제외 파일 점검
var src3 = Path.Combine(root, "src3"); var dl = Path.Combine(src3, "Downloads");
Directory.CreateDirectory(dl);
File.WriteAllBytes(Path.Combine(src3, "도면A.dwg"), new byte[50_000]);
File.WriteAllBytes(Path.Combine(src3, "도면B.dwg"), new byte[30_000]);
File.WriteAllBytes(Path.Combine(dl, "setup.exe"), new byte[90_000]);
File.WriteAllBytes(Path.Combine(dl, "office.msi"), new byte[70_000]);
File.WriteAllBytes(Path.Combine(dl, "win.iso"), new byte[80_000]);
File.WriteAllText(Path.Combine(src3, "표.xlsx"), "x");
var rep = UncoveredScanner.Scan(cfg, new[] { src3 }, Array.Empty<string>(), default);
var dwg = rep.Extensions.FirstOrDefault(x => x.Ext == ".dwg");
Check("14 분류 밖 .dwg 2개 집계", dwg is { Count: 2, Bytes: 80_000, Blocked: false });
Check("14 설치 파일(.exe .msi .iso)은 '항상 제외'로 표시", rep.BlockedFiles == 3 && rep.Extensions.Where(x => x.Ext is ".exe" or ".msi" or ".iso").All(x => x.Blocked));
Check("14 분류에 있는 .xlsx 는 점검 대상 아님", rep.CoveredFiles == 1 && rep.Extensions.All(x => x.Ext != ".xlsx"));
var csv = UncoveredScanner.SaveCsv(rep, Path.Combine(root, "rep"));
Check("14 CSV 보고서 저장", File.ReadLines(csv).Count() >= 5);
e = NewEng(); p = e.Plan(new[] { src3 }, default);
Check("14 Downloads 설치 파일은 백업 계획에 없음", p.Items.All(i => i.Source.Extension == ".xlsx"), string.Join(",", p.Items.Select(i => i.Source.Name)));
Check("14 .exe 분류 추가 거부", UncoveredScanner.AddExtension(cfg, ".exe", "설치") is not null);
Check("14 '기타설정' 분류 이름 거부", UncoveredScanner.AddExtension(cfg, ".dwg", "기타설정") is not null);
Check("14 .dwg → '캐드' 분류 추가", UncoveredScanner.AddExtension(cfg, "dwg", "캐드") is null && cfg.Categories["캐드"].Contains(".dwg"));
Check("14 이미 있는 확장자 중복 추가 거부", UncoveredScanner.AddExtension(cfg, ".dwg", "기타") is not null);
e = NewEng(); p = e.Plan(new[] { src3 }, default);
Check("14 추가 후 .dwg 백업 대상", p.Items.Count(i => i.Category == "캐드") == 2);
cfg.Categories.Remove("캐드");

// 15) 복원
var rt = Path.Combine(root, "restore");
var ro = Restorer.Run(new RestoreOptions { BackupRoot = broot, TargetFolder = rt }, log, default);
var idxAll = BackupIndex.Load(Path.Combine(broot, "backup_index.csv"), log).Entries.Values.ToList();
Check("15 지정 폴더로 전체 복원", ro.Restored == idxAll.Count && ro.Failed == 0, $"sel={ro.Selected} rest={ro.Restored} miss={ro.MissingBackup}");
var sample = idxAll.First();
var restoredFile = Path.Combine(rt, Restorer.MapToFolder(sample.SourcePath));
Check("15 원래 경로 구조 유지 + 내용 일치", File.Exists(restoredFile) && File.ReadAllText(restoredFile) == File.ReadAllText(Path.Combine(broot, sample.BackupRelPath)), restoredFile);
File.WriteAllText(restoredFile, "사용자가 복원 후 고친 내용");
var ro2 = Restorer.Run(new RestoreOptions { BackupRoot = broot, TargetFolder = rt }, log, default);
Check("15 재복원: 기존 파일 덮어쓰지 않음", ro2.Restored == 0 && ro2.SkippedExists == idxAll.Count && File.ReadAllText(restoredFile) == "사용자가 복원 후 고친 내용");
var ro3 = Restorer.Run(new RestoreOptions { BackupRoot = broot, TargetFolder = Path.Combine(root, "r3"), Categories = ["hangul"] }, log, default);
Check("15 분류 필터 (hangul 없음 → 0건)", ro3.Selected == 0 && ro3.Filtered == idxAll.Count);
var ro4 = Restorer.Run(new RestoreOptions { BackupRoot = broot, TargetFolder = Path.Combine(root, "r4"), From = new DateTime(2019, 1, 1), To = new DateTime(2020, 12, 31) }, log, default);
Check("15 기간 필터 (2019~2020 수정분만)", ro4.Selected == idxAll.Count(x => x.SourceMtimeUtc.ToLocalTime().Year is 2019 or 2020), $"sel={ro4.Selected}");
var victim = idxAll.First(x => File.Exists(x.SourcePath));
File.Delete(victim.SourcePath);
var ro5 = Restorer.Run(new RestoreOptions { BackupRoot = broot }, log, default);
Check("15 원래 위치 복원: 지워진 파일만 되살림", ro5.Restored >= 1 && File.Exists(victim.SourcePath) && ro5.SkippedExists >= idxAll.Count - ro5.Restored - ro5.MissingBackup - ro5.Failed, $"rest={ro5.Restored} skip={ro5.SkippedExists}");
Check("15 결과 CSV 기록", ro5.ReportPath is not null && File.ReadLines(ro5.ReportPath).First().StartsWith("﻿결과") || File.ReadLines(ro5.ReportPath!).First().StartsWith("결과"));
var ro6 = Restorer.Run(new RestoreOptions { BackupRoot = nasRoot, TargetFolder = Path.Combine(root, "r6"), IncludeExtras = true, DryRun = true }, log, default);
Check("15 NAS 폴더에서도 복원 미리보기 (+기타설정)", ro6.Restored > 0 && !Directory.Exists(Path.Combine(root, "r6", "기타설정")), $"rest={ro6.Restored}");

// 16) 인수인계
var cfgH = new BackupConfig { EmployeeName = "홍길동", NasPath = nas };
var items = Handover.ListItems(nasRoot);
Check("16 항목 목록 (분류·기타설정 하위)", items.Any(i => i.RelFolder == "excel") && items.Any(i => i.RelFolder.Replace('\\', '/') == "기타설정/브라우저즐겨찾기"), string.Join(",", items.Select(i => i.RelFolder)));
var localItems = Handover.ListItems(broot);
Check("16 인증서는 목록에서 제외", localItems.All(i => !i.RelFolder.Contains("인증서")));
Check("16 자리명 CON 거부", Handover.ValidateSeat("CON") is not null && Handover.ValidateSeat("") is not null);
var hd = Handover.DestRootFor(cfgH, "영업1팀_견적").Replace('\\', Path.DirectorySeparatorChar);
var beforeCount = Directory.GetFiles(nasRoot, "*", SearchOption.AllDirectories).Length;
var h1 = Handover.Export(cfgH, nasRoot, hd, new[] { "excel", Path.Combine("기타설정", "브라우저즐겨찾기"), Path.Combine("기타설정", "인증서") }, log, default);
var excelCount = Directory.GetFiles(Path.Combine(nasRoot, "excel"), "*", SearchOption.AllDirectories).Length;
Check("16 인수인계 복사 (excel + 즐겨찾기)", h1.Copied == excelCount + 5 && h1.Failed == 0, $"copied={h1.Copied} excel={excelCount}");
Check("16 원본 그대로", Directory.GetFiles(nasRoot, "*", SearchOption.AllDirectories).Length == beforeCount);
var hm = Path.Combine(hd, Handover.ManifestName);
Check("16 handover_manifest 기록(원래 PC 경로 포함)", File.ReadLines(hm).Count() == h1.Copied + 1 && File.ReadLines(hm).Skip(1).Any(l => l.Contains(src)));
var h2 = Handover.Export(cfgH, nasRoot, hd, new[] { "excel" }, log, default);
Check("16 재실행: 이미 있음", h2.Copied == 0 && h2.AlreadyThere == excelCount);
var oneH = Directory.GetFiles(Path.Combine(hd, "excel"), "*.xlsx", SearchOption.AllDirectories).First();
File.WriteAllText(oneH, "받는 사람이 고친 파일");
var h3 = Handover.Export(cfgH, nasRoot, hd, new[] { "excel" }, log, default);
Check("16 받는 쪽 파일이 다르면 덮어쓰지 않고 _1 로 저장", h3.Renamed == 1 && File.ReadAllText(oneH) == "받는 사람이 고친 파일" && File.Exists(Path.Combine(Path.GetDirectoryName(oneH)!, Path.GetFileNameWithoutExtension(oneH) + "_1.xlsx")));

// ═════════ v1.6.0 ═════════
// 17) 실행 단계 설정 (이전 설정 호환)
var oldCfg = new BackupConfig();
Check("17 이전 설정(RunSteps 없음): 로컬 백업+기타 항목만", oldCfg.EffectiveSteps().SetEquals(new[] { "Backup", "Extras" }));
oldCfg.AutoUploadAfterBackup = true;
Check("17 이전 설정 + 자동 업로드 켜짐 → NAS 업로드 단계 포함", oldCfg.EffectiveSteps().Contains("Upload"));
var stepCfg = new BackupConfig { RunSteps = ["backup", "Verify", "없는단계"] };
Check("17 RunSteps 지정: 체크한 것만 (대소문자 무관, 잘못된 이름 무시)", stepCfg.EffectiveSteps().SetEquals(new[] { "Backup", "Verify" }) && !stepCfg.EffectiveSteps().Contains("Upload"));
Check("17 아무 단계도 체크 안 함 = 빈 집합", new BackupConfig { RunSteps = [] }.EffectiveSteps().Count == 0);
var cfgJsonPath = Path.Combine(root, "steps.json");
new BackupConfig { RunSteps = ["Backup", "DevEnv", "Upload"], DevItems = ["Git", "Ssh"] }.Save(cfgJsonPath);
var reloaded = BackupConfig.Load(cfgJsonPath);
Check("17 설정 저장·불러오기 (예약 실행이 읽는 값)", reloaded.EffectiveSteps().SetEquals(new[] { "Backup", "DevEnv", "Upload" }) && reloaded.DevItems.SequenceEqual(new[] { "Git", "Ssh" }));
Check("0 설정 예시 파일: 실행 단계 Health·Backup·Extras(v2.1), 개발 항목 7개(비밀 제외)", sampleCfg.EffectiveSteps().SetEquals(new[] { "Health", "Backup", "Extras" }) && sampleCfg.DevItems.Length == 7 && !sampleCfg.DevItems.Contains("Ssh"));

// 18) 개발자 환경
W(@"Roaming\Code\User\settings.json", "{\"editor.fontSize\": 14}");
W(@"Roaming\Code\User\keybindings.json", "[]");
W(@"Roaming\Code\User\snippets\csharp.json", "{}");
W(@"Roaming\Code\User\snippets\node_modules\big.js", "x");
Directory.CreateDirectory(Path.Combine(ud, ".vscode", "extensions", "ms-dotnettools.csharp-2.50.0"));
Directory.CreateDirectory(Path.Combine(ud, ".vscode", "extensions", "dart-code.flutter-3.100.0"));
W(@".gitconfig", "[user]\n  name = AK\n[remote \"origin\"]\n  url = https://ak:ghp_SuperSecretToken123@github.com/x/y.git\n");
W(@"Docs\WindowsPowerShell\Microsoft.PowerShell_profile.ps1", "function gstart { git pull }\n$token = \"sk-abcdef1234567890\"\n");
W(@"Local\Packages\Microsoft.WindowsTerminal_8wekyb3d8bbwe\LocalState\settings.json", "{\"profiles\":{}}");
W(@".ssh\id_ed25519", "PRIVATE KEY");
W(@".ssh\config", "Host nas");
var devRoot = Path.Combine(ud, "devroot");
W(@"devroot\app1\.env", "DB_PASSWORD=비밀");
W(@"devroot\app1\node_modules\pkg\.env", "무시돼야 함");
W(@"devroot\app2\src\bin\.env", "무시돼야 함");
W(@"devroot\app2\.env.production", "API_KEY=x");
DevEnvBackup.RunCommand = (f, a) =>
{
    if (f == "winget") { var m = System.Text.RegularExpressions.Regex.Match(a, "-o \"([^\"]+)\""); File.WriteAllText(m.Groups[1].Value, "{\"Sources\":[]}"); return ""; }
    return f switch { "dotnet" when a == "--list-sdks" => "8.0.404 [C:\\Program Files\\dotnet\\sdk]\n", "npm" => "+-- firebase-tools@13\n", "python" => "requests==2.32\n", _ => null };
};
DevEnvBackup.EnvSource = () => new[] { ("사용자", "OPENAI_API_KEY", "sk-live-1234567890"), ("사용자", "JAVA_HOME", "C:\\jdk"), ("시스템", "Path", "C:\\Windows"), ("사용자", "DB_PASSWORD", "p@ss") };
var cfgDev = new BackupConfig { EmployeeName = "홍길동", DevProjectRoots = [devRoot] };
var dv1 = DevEnvBackup.Run(cfgDev, broot, dirs, false, log, default);
var devDir = Path.Combine(broot, "기타설정", "개발환경");
var devFiles = Directory.GetFiles(devDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(devDir, f).Replace('\\', '/')).ToList();
Check("18 개발 환경 기본 7항목 수집", dv1.Failed == 0 && devFiles.Contains("winget/winget_packages.json") && devFiles.Contains("VSCode/settings.json") && devFiles.Contains("VSCode/snippets/csharp.json")
      && devFiles.Contains("VSCode/extensions.txt") && devFiles.Contains("Git/gitconfig") && devFiles.Contains("PowerShell/WindowsPowerShell/Microsoft.PowerShell_profile.ps1")
      && devFiles.Contains("WindowsTerminal/settings.json") && devFiles.Contains("도구목록/dotnet_sdks.txt") && devFiles.Contains("환경변수/environment_variables.csv"), string.Join(" | ", devFiles));
Check("18 node_modules 안은 수집 안 함", !devFiles.Any(f => f.Contains("node_modules")));
Check("18 .ssh·.env 는 기본 꺼짐", !devFiles.Any(f => f.StartsWith("비밀")));
var envCsv = File.ReadAllText(Path.Combine(devDir, "환경변수", "environment_variables.csv"));
Check("18 환경변수: 비밀값은 길이·해시만, 일반 값은 그대로", !envCsv.Contains("sk-live-1234567890") && !envCsv.Contains("p@ss") && envCsv.Contains("(숨김: 길이 18") && envCsv.Contains("C:\\jdk"));
var gitTxt = File.ReadAllText(Path.Combine(devDir, "Git", "gitconfig"));
Check("18 Git URL 안 토큰 가림", !gitTxt.Contains("ghp_SuperSecretToken123") && gitTxt.Contains("https://ak:(숨김") && gitTxt.Contains("name = AK"));
var psTxt = File.ReadAllText(Path.Combine(devDir, "PowerShell", "WindowsPowerShell", "Microsoft.PowerShell_profile.ps1"));
Check("18 PowerShell 프로필: 함수는 그대로, 토큰 값은 가림", psTxt.Contains("function gstart") && !psTxt.Contains("sk-abcdef1234567890"));
Check("18 VS Code 확장 목록", File.ReadAllText(Path.Combine(devDir, "VSCode", "extensions.txt")).Contains("ms-dotnettools.csharp-2.50.0"));
var dv2 = DevEnvBackup.Run(cfgDev, broot, dirs, false, log, default);
Check("18 재실행: 바뀐 것 없음 (생성 파일은 내용 비교)", dv2.Copied == 0 && dv2.Unchanged == dv1.Copied, $"copied={dv2.Copied} same={dv2.Unchanged} first={dv1.Copied}");
cfgDev.DevItems = ["Ssh", "DotEnv"];
var dvN = DevEnvBackup.Run(cfgDev, Path.Combine(root, "nasdirect2"), dirs, true, log, default);
Check("18 NAS 직접 모드: .ssh·.env 복사 안 함", dvN.Copied == 0 && dvN.SkippedSensitive == 1);
var dvS = DevEnvBackup.Run(cfgDev, broot, dirs, false, log, default);
var secretFiles = Directory.GetFiles(Path.Combine(devDir, "비밀"), "*", SearchOption.AllDirectories).Select(f => f.Replace('\\', '/')).ToList();
Check("18 비밀 항목 켜면 USB 에 .ssh 2개 + .env 2개 (node_modules·bin 안은 제외)", dvS.Copied == 4 && secretFiles.Count(f => f.Contains("/ssh/")) == 2 && secretFiles.Count(f => f.Contains("/env/")) == 2, string.Join(" | ", secretFiles));
Check("18 비밀 경로 판정", ExtraBackup.IsSensitiveRel("기타설정\\개발환경\\비밀\\ssh\\id_ed25519") && ExtraBackup.IsSensitiveRel("개발환경/비밀/env/x/.env") && !ExtraBackup.IsSensitiveRel("기타설정\\개발환경\\Git\\gitconfig"));

// 19) NAS 업로드·인수인계에서 비밀 제외
var u6 = NasSync.Upload(cfgN2, NewEng(), nasRoot, log, default);
var nasDev = Path.Combine(nasRoot, "기타설정", "개발환경");
Check("19 NAS 업로드: 개발환경은 올리고 비밀 폴더는 제외", Directory.Exists(Path.Combine(nasDev, "Git")) && !Directory.Exists(Path.Combine(nasDev, "비밀")), $"extras={u6.ExtrasUploaded}");
var hDev = Handover.Export(cfgH, broot, Path.Combine(root, "handover_dev"), new[] { Path.Combine("기타설정", "개발환경") }, log, default);
Check("19 인수인계: 개발환경 폴더를 골라도 비밀 파일은 제외", hDev.Copied > 0 && !Directory.Exists(Path.Combine(root, "handover_dev", "기타설정", "개발환경", "비밀")), $"copied={hDev.Copied}");

// ═════════ v1.7.0 개발자 환경 복원 ═════════
// 20) 새 PC 흉내: 빈 사용자 폴더로 복원
var ud2 = Path.Combine(root, "user2");
var dirs2 = new UserDirs(ud2, Path.Combine(ud2, "Local"), Path.Combine(ud2, "Roaming"), Path.Combine(ud2, "LocalLow"), Path.Combine(ud2, "Docs"));
Directory.CreateDirectory(ud2);
var cmds = new List<string>();
DevEnvRestorer.RunCommand = (f, a, t) => { cmds.Add($"{f} {a}"); return (0, "ok"); };
var envStore = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["시스템|Path"] = "C:\\Windows;C:\\새PC" };
DevEnvRestorer.GetEnv = (sc, n) => envStore.TryGetValue(sc + "|" + n, out var v) ? v : null;
DevEnvRestorer.SetEnv = (sc, n, v) => envStore[sc + "|" + n] = v;
var insp = DevEnvRestorer.Inspect(broot);
Check("20 백업 항목 확인 (VSCode·확장·Git·PowerShell·winget·환경변수·.ssh·.env)", insp["VSCode"] == 3 && insp["VSCodeExtensions"] == 2 && insp["Git"] == 1 && insp["PowerShell"] == 1 && insp["WingetImport"] == 1 && insp["EnvVars"] == 4 && insp["Ssh"] == 2 && insp["DotEnv"] == 2,
      string.Join(",", insp.Select(kv => kv.Key + "=" + kv.Value)));
Check("20 확장 ID 변환", DevEnvRestorer.ExtensionId("ms-dotnettools.csharp-2.50.0") == "ms-dotnettools.csharp" && DevEnvRestorer.ExtensionId("dart-code.flutter-3.100.0") == "dart-code.flutter");
var allItems = new[] { "VSCode", "Git", "PowerShell", "Terminal", "WingetImport", "VSCodeExtensions" };
var pv = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = allItems, DryRun = true }, dirs2, log, default);
Check("20 미리보기: 아무것도 만들지 않음", !Directory.Exists(Path.Combine(ud2, "Roaming")) && !File.Exists(Path.Combine(ud2, ".gitconfig")) && cmds.Count == 0);
Check("20 미리보기: 대상 목록 + 실행될 명령 표시", pv.Restored >= 5 && pv.PlannedCommands.Any(c => c.StartsWith("winget import")) && pv.PlannedCommands.Contains("code --install-extension ms-dotnettools.csharp") && pv.ReportPath is not null,
      $"rest={pv.Restored} cmds={pv.PlannedCommands.Count}");
var onlyFiles = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["VSCode", "Git", "PowerShell", "Terminal"] }, dirs2, log, default);
Check("20 설정 파일만 복원: 명령은 체크 안 하면 실행 안 함", cmds.Count == 0 && File.Exists(Path.Combine(ud2, "Roaming", "Code", "User", "settings.json")) && File.Exists(Path.Combine(ud2, "Roaming", "Code", "User", "snippets", "csharp.json"))
      && File.Exists(Path.Combine(ud2, ".gitconfig")) && File.Exists(Path.Combine(ud2, "Docs", "WindowsPowerShell", "Microsoft.PowerShell_profile.ps1")), $"rest={onlyFiles.Restored} fail={onlyFiles.Failed}");
Check("20 터미널 미설치 PC: 터미널 설정은 건너뜀", onlyFiles.Rows.Any(r => r.Item == "Terminal" && r.Result == "건너뜀"));
var withCmd = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["WingetImport", "VSCodeExtensions"] }, dirs2, log, default);
Check("20 명령 체크 시: winget import 1번 + 확장 2개 설치", cmds.Count(c => c.StartsWith("winget import")) == 1 && cmds.Count(c => c.StartsWith("code --install-extension")) == 2 && withCmd.CommandFailed == 0);
var again = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["VSCode", "Git"] }, dirs2, log, default);
Check("20 재실행: 같은 내용은 손대지 않음", again.Restored == 0 && again.Replaced == 0 && again.Same == 4);
var setPath = Path.Combine(ud2, "Roaming", "Code", "User", "settings.json");
File.WriteAllText(setPath, "{\"새PC설정\":1}");
var skipRun = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["VSCode"] }, dirs2, log, default);
Check("20 기존 파일 다르면 '건너뜀'(기본): 그대로 둠", skipRun.Skipped == 1 && File.ReadAllText(setPath) == "{\"새PC설정\":1}");
var bakRun = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["VSCode"], Existing = ExistingPolicy.BackupAndReplace }, dirs2, log, default);
var baks = Directory.GetFiles(Path.GetDirectoryName(setPath)!, "settings.json.bak_*");
Check("20 '.bak 보관 후 교체': 이전 파일 보관 + 백업 내용으로 교체", bakRun.Replaced == 1 && baks.Length == 1 && File.ReadAllText(baks[0]) == "{\"새PC설정\":1}" && File.ReadAllText(setPath).Contains("editor.fontSize"));
// 비밀 항목
var nasSecret = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["Ssh", "DotEnv"], SourceIsNas = true }, dirs2, log, default);
Check("20 NAS 원본이면 .ssh·.env 복원 차단", nasSecret.Blocked == 2 && !Directory.Exists(Path.Combine(ud2, ".ssh")));
Check("20 NAS 사원 폴더엔 비밀 백업 자체가 없음", DevEnvRestorer.Inspect(nasRoot)["Ssh"] == 0 && DevEnvRestorer.Inspect(nasRoot)["DotEnv"] == 0);
var envFile = Path.Combine(devRoot, "app1", ".env"); File.Delete(envFile);
var usbSecret = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["Ssh", "DotEnv"] }, dirs2, log, default);
Check("20 USB 원본: .ssh 복원 + 지워진 .env 를 원래 위치로", File.ReadAllText(Path.Combine(ud2, ".ssh", "id_ed25519")) == "PRIVATE KEY" && File.ReadAllText(envFile) == "DB_PASSWORD=비밀" && usbSecret.Same == 1,
      $"rest={usbSecret.Restored} same={usbSecret.Same} fail={usbSecret.Failed}");
Check("20 비밀 원본 판정 (UNC·NAS 경로)", DevEnvRestorer.LooksLikeNas(@"\\nas\share\x", cfg) && DevEnvRestorer.LooksLikeNas(Path.Combine(nas, "a"), new BackupConfig { NasPath = nas }) && !DevEnvRestorer.LooksLikeNas(broot, new BackupConfig { NasPath = nas }));
// 환경변수
var envNone = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["EnvVars"] }, dirs2, log, default);
Check("20 환경변수: 이름을 고르지 않으면 적용 안 함", envNone.Restored == 0 && envStore.Count == 1);
var envRun = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["EnvVars"], EnvNames = ["JAVA_HOME", "OPENAI_API_KEY", "Path"] }, dirs2, log, default);
Check("20 환경변수: 고른 것만 적용, 비밀값 차단, 기존 다른 값은 건너뜀", envStore.GetValueOrDefault("사용자|JAVA_HOME") == "C:\\jdk" && !envStore.ContainsKey("사용자|OPENAI_API_KEY") && !envStore.ContainsKey("사용자|DB_PASSWORD")
      && envStore["시스템|Path"] == "C:\\Windows;C:\\새PC" && envRun.Blocked == 1 && envRun.Skipped == 1, $"rest={envRun.Restored} blk={envRun.Blocked} skip={envRun.Skipped}");
var envRep = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = broot, Items = ["EnvVars"], EnvNames = ["Path"], Existing = ExistingPolicy.BackupAndReplace }, dirs2, log, default);
Check("20 환경변수 교체 시 이전 값은 보고서에 기록", envStore["시스템|Path"] == "C:\\Windows" && File.ReadAllText(envRep.ReportPath!).Contains("이전 값: C:\\Windows;C:\\새PC"));

// ═════════ v1.8.0 새 PC 복원 (PC명·사용자명 변경) ═════════
// 21) 사용자 경로 찾기·바꾸기 (문자열 규칙)
var det = UserPathMap.Detect(new[] { @"C:\Users\kim\Desktop\a.xlsx", @"c:\users\kim\b.docx", @"C:\Users\Public\x", @"D:\work\y", "\"go\": \"C:\\\\Users\\\\kim\\\\go\"" });
Check("21 옛 사용자 찾기: 가장 많은 C:\\Users\\kim, Public 제외", det.Count == 1 && det[0].Profile == @"C:\Users\kim" && det[0].Count == 3, string.Join("|", det));
var mp = new PathMapping(@"C:\Users\kim", @"C:\Users\D");
var (rTxt, rn) = UserPathMap.ReplaceInText("a=C:\\Users\\kim\\x; j=\"C:\\\\Users\\\\kim\\\\go\"; s=C:/Users/kim/y; k=C:\\Users\\kimchi\\z; e=C:\\Users\\KIM", mp);
Check("21 글 안 경로 바꾸기: 일반·JSON·슬래시 3표기 + 끝, kimchi 는 그대로", rn == 4 && rTxt.Contains(@"C:\Users\D\x") && rTxt.Contains(@"C:\\Users\\D\\go") && rTxt.Contains("C:/Users/D/y") && rTxt.Contains(@"C:\Users\kimchi\z") && rTxt.EndsWith(@"C:\Users\D"), rt);
Check("21 경로 하나 바꾸기", UserPathMap.MapPath(@"C:\Users\KIM\Desktop\a.txt", mp) == @"C:\Users\D\Desktop\a.txt" && UserPathMap.MapPath(@"C:\Users\kimchi\a", mp) == @"C:\Users\kimchi\a" && UserPathMap.MapPath(@"D:\a", mp) == @"D:\a" && UserPathMap.MapPath(@"D:\a", null) == @"D:\a");
Check("21 사용자 폴더 판정", UserPathMap.ProfileOf(@"C:\Users\kim\Desktop\a") == @"C:\Users\kim" && UserPathMap.ProfileOf(@"C:\Users\Public\a") is null && UserPathMap.ProfileOf(@"D:\a") is null);
var ansi = Path.Combine(root, "ansi.ps1"); File.WriteAllBytes(ansi, new byte[] { 0x43, 0x3A, 0x5C, 0xC7, 0xD1 }); // cp949 '한' = UTF-8 아님
var bin = Path.Combine(root, "bin.dat"); File.WriteAllBytes(bin, new byte[] { 1, 0, 2 });
Check("21 ANSI·이진 파일은 치환 대상 아님(깨짐 방지)", UserPathMap.TryReadText(ansi, out _) is null && UserPathMap.TryReadText(bin, out _) is null);

// 22) 백업 안 PC 이름 폴더 목록
var cfgS = new BackupConfig { EmployeeName = "홍길동", NasPath = nas };
var oldPcRoot = Path.Combine(cfgS.ResolvePaths(drive).BaseDir, "OLD-PC");
Directory.CreateDirectory(oldPcRoot);
File.Copy(Path.Combine(broot, BackupEngine.IndexFileName), Path.Combine(oldPcRoot, BackupEngine.IndexFileName));
File.SetLastWriteTime(Path.Combine(oldPcRoot, BackupEngine.IndexFileName), DateTime.Now.AddDays(-3));
var sets = BackupSets.Find(BackupSets.LocalSearchRoot(cfgS, drive));
Check("22 1차 백업에서 PC 폴더 목록 (이 PC + OLD-PC, 최근 순)", sets.Count == 2 && sets[0].Path == broot && sets[1].PcName == "OLD-PC", string.Join("|", sets.Select(x => x.Display)));
Check("22 PC 이름으로 고르기 (대소문자 무시)", BackupSets.Pick(sets, "old-pc")?.Path == oldPcRoot && BackupSets.Pick(sets, "없음") is null);
Check("22 검색 시작 폴더: {NAME}\\{PC} → NAS\\사원이름, {PC} → 저장 폴더", BackupSets.NasSearchRoot(cfgS) == Path.Combine(nas, "홍길동") && BackupSets.SearchRootFor("/b", "{PC}", cfgS) == "/b" && BackupSets.SearchRootFor("/b", "{NAME}", cfgS) == Path.Combine("/b", "홍길동"));
var nasSets = BackupSets.Find(BackupSets.NasSearchRoot(new BackupConfig { EmployeeName = "홍길동", NasPath = Path.Combine(root, "nas2") }));
Check("22 검색 폴더가 없으면 빈 목록 (오류 없음)", nasSets.Count == 0);

// 23) 일반 복원: 옛 사용자 → 현재 사용자
var oldUser = Path.Combine(root, "Users", "old"); var newUser = Path.Combine(root, "Users", "new");
var oldDesk = Path.Combine(oldUser, "Desktop"); Directory.CreateDirectory(oldDesk); Directory.CreateDirectory(newUser);
File.WriteAllText(Path.Combine(oldDesk, "견적.xlsx"), "견적-옛PC"); File.WriteAllText(Path.Combine(oldDesk, "보고.docx"), "보고-옛PC");
var cfgU = new BackupConfig { EmployeeName = "u", CopyRetries = 1 };
var bU = Path.Combine(root, "bU");
var engU = new BackupEngine(cfgU, new PathFilter(cfgU), bU, log); engU.Execute(engU.Plan(new[] { oldDesk }, default), default);
Directory.CreateDirectory(Path.Combine(newUser, "Desktop"));
File.WriteAllText(Path.Combine(newUser, "Desktop", "보고.docx"), "새PC에서 만든 파일");
var mapU = new PathMapping(oldUser, newUser);
var rPrev = Restorer.Run(new RestoreOptions { BackupRoot = bU, UserMap = mapU, DryRun = true }, log, default);
Check("23 미리보기: 새 사용자 폴더로 복원 예정, 아무것도 안 만듦", rPrev.Restored == 1 && rPrev.Remapped == 1 && rPrev.SkippedExists == 1 && !File.Exists(Path.Combine(newUser, "Desktop", "견적.xlsx")), $"rest={rPrev.Restored} map={rPrev.Remapped} skip={rPrev.SkippedExists}");
var rMap = Restorer.Run(new RestoreOptions { BackupRoot = bU, UserMap = mapU }, log, default);
Check("23 원래 위치 복원 + 사용자 경로 바꿈: 새 폴더에 복원, 기존 파일은 덮어쓰지 않음",
      File.ReadAllText(Path.Combine(newUser, "Desktop", "견적.xlsx")) == "견적-옛PC" && File.ReadAllText(Path.Combine(newUser, "Desktop", "보고.docx")) == "새PC에서 만든 파일" && rMap.Restored == 1 && rMap.SkippedExists == 1,
      $"rest={rMap.Restored} skip={rMap.SkippedExists} fail={rMap.Failed}");
Check("23 보고서에 원래 경로 기록", File.ReadAllText(rMap.ReportPath!).Contains("사용자 경로 바꿈 (원래 " + Path.Combine(oldDesk, "견적.xlsx")));
var rFolder = Restorer.Run(new RestoreOptions { BackupRoot = bU, UserMap = mapU, TargetFolder = Path.Combine(root, "toF") }, log, default);
Check("23 지정 폴더 복원은 원래 경로 구조 그대로 (바꾸기 안 씀)", rFolder.Remapped == 0 && rFolder.Restored == 2 && File.Exists(Path.Combine(root, "toF", Restorer.MapToFolder(Path.Combine(oldDesk, "견적.xlsx")))));
Check("23 옛 사용자 찾기(백업 기록) : Windows 경로 아니면 후보 없음", UserPathMap.DetectFromIndex(bU).Count == 0);

// 24) 개발자 환경 복원: 옛 사용자 경로 치환
var dB = Path.Combine(root, "devB"); var dD = Path.Combine(dB, ExtraBackup.FolderName, DevEnvBackup.FolderName);
Directory.CreateDirectory(Path.Combine(dD, "VSCode")); Directory.CreateDirectory(Path.Combine(dD, "PowerShell", "WindowsPowerShell")); Directory.CreateDirectory(Path.Combine(dD, "환경변수"));
var setJson = "{\n  \"go.gopath\": \"C:\\\\Users\\\\kim\\\\go\",\n  \"x.path\": \"C:/Users/kim/tools\",\n  \"y\": \"C:\\\\Users\\\\kimchi\\\\a\"\n}";
File.WriteAllText(Path.Combine(dD, "VSCode", "settings.json"), setJson, new System.Text.UTF8Encoding(false));
File.WriteAllText(Path.Combine(dD, "PowerShell", "WindowsPowerShell", "profile.ps1"), "Set-Location C:\\Users\\kim\\dev # 한글", new System.Text.UTF8Encoding(true));
File.WriteAllText(Path.Combine(dD, "환경변수", "environment_variables.csv"), "범위,이름,값\n사용자,Path,\"C:\\Users\\kim\\bin;C:\\tools\"\n사용자,GOPATH,C:\\Users\\kim\\go\n");
var ud3 = Path.Combine(root, "user3");
var dirs3 = new UserDirs(ud3, Path.Combine(ud3, "Local"), Path.Combine(ud3, "Roaming"), Path.Combine(ud3, "LocalLow"), Path.Combine(ud3, "Docs"));
envStore.Clear();
Check("24 개발환경 백업에서 옛 사용자 찾기", UserPathMap.PickOld(UserPathMap.DetectFromDevBackup(dB), dirs3.Profile) == @"C:\Users\kim");
var dpOff = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = dB, Items = ["VSCode", "PowerShell", "EnvVars"], EnvNames = ["Path"], DryRun = true }, dirs3, log, default);
Check("24 미리보기(바꾸기 꺼짐): 옛 경로 남는 곳 안내, 아무것도 안 만듦", dpOff.DetectedOldProfile == @"C:\Users\kim" && dpOff.OldPathLeft == 4 && dpOff.MappedItems == 0 && !Directory.Exists(Path.Combine(ud3, "Roaming")) && envStore.Count == 0,
      $"left={dpOff.OldPathLeft}");
var mk = new PathMapping(@"C:\Users\kim", @"C:\Users\D");
var dpOn = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = dB, Items = ["VSCode", "PowerShell", "EnvVars"], EnvNames = ["Path"], DryRun = true, UserMap = mk }, dirs3, log, default);
Check("24 미리보기(바꾸기 켬): 바뀔 파일·변수와 곳 수 표시", dpOn.MappedItems == 3 && dpOn.MappedPlaces == 4 && dpOn.Rows.Any(x => x.Note.Contains("사용자 경로 2곳 바꿈(예정)")) && !Directory.Exists(Path.Combine(ud3, "Roaming")),
      $"items={dpOn.MappedItems} places={dpOn.MappedPlaces}");
var drOn = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = dB, Items = ["VSCode", "PowerShell", "EnvVars"], EnvNames = ["Path"], UserMap = mk }, dirs3, log, default);
var outSet = File.ReadAllText(Path.Combine(ud3, "Roaming", "Code", "User", "settings.json"));
var psBytes = File.ReadAllBytes(Path.Combine(ud3, "Docs", "WindowsPowerShell", "profile.ps1"));
Check("24 복원: settings.json JSON·슬래시 표기 유지하며 바꿈, kimchi 그대로", outSet.Contains("C:\\\\Users\\\\D\\\\go") && outSet.Contains("C:/Users/D/tools") && outSet.Contains("C:\\\\Users\\\\kimchi") && !outSet.Contains("\\\\kim\\\\"), outSet.Replace("\n", " "));
Check("24 복원: 프로필 BOM·한글 유지 + 경로 바꿈", psBytes[0] == 0xEF && System.Text.Encoding.UTF8.GetString(psBytes, 3, psBytes.Length - 3) == "Set-Location C:\\Users\\D\\dev # 한글");
Check("24 환경변수 PATH 값도 바꿔 적용", envStore.GetValueOrDefault("사용자|Path") == "C:\\Users\\D\\bin;C:\\tools", envStore.GetValueOrDefault("사용자|Path") ?? "null");
Check("24 백업 원본은 그대로", File.ReadAllText(Path.Combine(dD, "VSCode", "settings.json")) == setJson);
var drAgain = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = dB, Items = ["VSCode", "PowerShell"], UserMap = mk }, dirs3, log, default);
Check("24 재실행: 바꾼 내용과 같으면 '같음'", drAgain.Same == 2 && drAgain.Restored == 0 && drAgain.Replaced == 0);
File.WriteAllText(Path.Combine(ud3, "Roaming", "Code", "User", "settings.json"), "{}");
var drSkip = DevEnvRestorer.Run(new DevRestoreOptions { BackupRoot = dB, Items = ["VSCode"], UserMap = mk }, dirs3, log, default);
Check("24 기존 파일이 다르면 기본 '건너뜀' (덮어쓰지 않음)", drSkip.Skipped == 1 && File.ReadAllText(Path.Combine(ud3, "Roaming", "Code", "User", "settings.json")) == "{}");
Check("24 임시 파일 정리", !Directory.EnumerateDirectories(Path.GetTempPath(), "UsbBackup_devmap_*").Any());

// ═════════ v1.9.0 사용자·PC 정보 백업 → 새 Windows 에서 골라 되살리기 ═════════
// 25) PC·사용자 정보 저장·읽기
var ident = PcIdentity.Capture(cfg, "Local", true, "1.9.0");
Check("25 정보 수집: PC·사용자·사용자 폴더·사원 이름", ident.PcName == Environment.MachineName && ident.UserName == Environment.UserName && ident.EmployeeName == "홍길동" && ident.ProfilePath.Length > 0);
Check("25 저장·읽기 (한글 그대로, 비밀번호 칸 없음)", ident.TrySave(broot, log) && PcIdentity.Load(broot) is { EmployeeName: "홍길동", AccountType: "Local", WasAdmin: true }
      && File.ReadAllText(Path.Combine(broot, PcIdentity.FileName)).Contains("\"EmployeeName\": \"홍길동\"") && !File.ReadAllText(Path.Combine(broot, PcIdentity.FileName)).Contains("assword"));
Check("25 다시 저장해도 한 파일 (교체 저장)", ident.TrySave(broot, log) && Directory.GetFiles(broot, "pc_identity*").Length == 1);
var brokenDir = Path.Combine(root, "brokenId"); Directory.CreateDirectory(brokenDir); File.WriteAllText(Path.Combine(brokenDir, PcIdentity.FileName), "{");
Check("25 정보 없는 백업은 null, 깨진 파일도 null", PcIdentity.Load(bU) is null && PcIdentity.Load(null) is null && PcIdentity.Load(brokenDir) is null);
// 옛 백업(정보 없음) 추정: 백업 기록의 C:\Users\이름
var gRoot = Path.Combine(root, "PC_Backup_old", "OLD-SEAT");
var gIdx = new BackupIndex(Path.Combine(gRoot, BackupEngine.IndexFileName));
Directory.CreateDirectory(gRoot);
foreach (var n in new[] { "a", "b", "c" })
    gIdx.Entries[@"C:\Users\lee\Desktop\" + n + ".xlsx"] = new IndexEntry { SourcePath = @"C:\Users\lee\Desktop\" + n + ".xlsx", BackupRelPath = @"excel\" + n + ".xlsx", Size = 1, SourceMtimeUtc = DateTime.UtcNow, BackedUpAt = DateTime.Now };
gIdx.Save();
var guess = PcIdentity.LoadOrGuess(gRoot);
Check("25 v1.8 이하 백업은 추정 (PC=폴더 이름, 사용자=백업 기록)", guess is { PcName: "OLD-SEAT", UserName: "lee", ProfilePath: @"C:\Users\lee" } && guess.AppVersion.StartsWith("(추정"), guess?.Summary ?? "null");
var sets9 = BackupSets.Find(BackupSets.LocalSearchRoot(cfgS, drive));
Check("25 백업 목록에 사용자 정보 표시", sets9.First(x => x.Path == broot).Identity?.EmployeeName == "홍길동" && sets9.First(x => x.Path == broot).Display.Contains("사용자 " + Environment.UserName), sets9[0].Display);
var nasId = Path.Combine(root, "nasId");
PcIdentity.CopyToNas(broot, nasId, log);
Check("25 NAS 업로드 때 정보 파일 복사", PcIdentity.Load(nasId)?.EmployeeName == "홍길동");
var idU = new PcIdentity { PcName = "X", UserName = "old", ProfilePath = oldUser, AccountType = "Local" };
idU.TrySave(bU, log);
Check("25 옛 사용자 폴더 찾기: 정보 파일의 사용자 폴더가 1순위", UserPathMap.PickOld(UserPathMap.DetectFor(bU, dev: false), newUser) == oldUser);
var u9 = NasSync.Upload(cfgN2, NewEng(), nasRoot, log, default);
Check("25 실제 NAS 업로드 흐름에서도 정보 파일 올라감", PcIdentity.Load(nasRoot)?.EmployeeName == "홍길동");

// 26) PC 이름·계정 규칙과 계획
Check("26 PC 이름 규칙", PcSetup.ValidatePcName("JF-600S") is null && PcSetup.ValidatePcName("ABCDEFGHIJKLMNOP") is not null && PcSetup.ValidatePcName("12345") is not null
      && PcSetup.ValidatePcName("홍길동PC") is not null && PcSetup.ValidatePcName("-A") is not null);
Check("26 계정 이름 규칙", PcSetup.ValidateUserName("hong") is null && PcSetup.ValidateUserName("홍길동") is null && PcSetup.ValidateUserName("a/b") is not null
      && PcSetup.ValidateUserName("x'y") is not null && PcSetup.ValidateUserName("abcdefghijklmnopqrstu") is not null && PcSetup.ValidateUserName("ab.") is not null);
var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "admin" };
PcSetup.UserExists = n => existing.Contains(n);
var idS = new PcIdentity { PcName = "JF-600S", UserName = "hong", EmployeeName = "홍길동", AccountType = "Local", ProfilePath = @"C:\Users\hong" };
var both = new PcSetupOptions { RenamePc = true, CreateUser = true };
var pl = PcSetup.Plan(idS, both, "DESKTOP-NEW", isAdmin: true);
Check("26 계획: PC 이름 바꾸기 + 계정 만들기, 되돌리기 방법 포함", pl.Count == 2 && pl.All(a => a.WillRun) && pl[0].Undo.Contains("DESKTOP-NEW") && pl[1].Undo.Contains("Remove-LocalUser"));
Check("26 계획: 관리자 아니면 둘 다 건너뜀", PcSetup.Plan(idS, both, "DESKTOP-NEW", false).All(a => !a.WillRun));
Check("26 계획: 이미 같은 PC 이름이면 건너뜀", !PcSetup.Plan(idS, both, "jf-600s", true)[0].WillRun);
existing.Add("hong");
Check("26 계획: 같은 계정이 이미 있으면 건너뜀 (건드리지 않음)", PcSetup.Plan(idS, both, "X", true)[1].SkipReason!.Contains("이미 있음"));
existing.Remove("hong");
var idMs = new PcIdentity { PcName = "JF-600S", UserName = "hong", AccountType = "Microsoft" };
Check("26 계획: Microsoft 계정은 만들지 않고 안내", PcSetup.Plan(idMs, both, "X", true)[1].SkipReason!.Contains("Microsoft"));
// 실행 (가짜 PowerShell)
var psCalls = new List<(string Script, Dictionary<string, string> Env)>();
PcSetup.RunPowerShell = (sc, env) => { psCalls.Add((sc, new Dictionary<string, string>(env))); return (0, ""); };
var dryRes = PcSetup.Apply(idS, new PcSetupOptions { RenamePc = true, CreateUser = true, DryRun = true }, pl, null, Path.Combine(root, "setuplogs"), log);
Check("26 미리보기: 아무것도 실행 안 함", psCalls.Count == 0 && dryRes.Rows.Count(x => x.Result == "실행예정") == 2);
const string tmpPw = "Temp#Pw1234";
var setRes = PcSetup.Apply(idS, both, pl, tmpPw, Path.Combine(root, "setuplogs"), log);
Check("26 실행: 이름 바꾸기·계정 만들기 2번 호출, 재부팅 필요 표시", setRes.Done == 2 && setRes.NeedsReboot && psCalls.Count == 2 && psCalls[0].Script.Contains("Rename-Computer -NewName 'JF-600S'")
      && psCalls[1].Script.Contains("New-LocalUser -Name 'hong'") && psCalls[1].Script.Contains("S-1-5-32-545") && psCalls[1].Script.Contains("/logonpasswordchg:yes") && !psCalls[1].Script.Contains("S-1-5-32-544"));
Check("26 비밀번호는 스크립트·기록에 없음, 자식 프로세스 환경변수로만", !psCalls.Any(c => c.Script.Contains(tmpPw)) && psCalls[1].Env[PcSetup.PasswordEnv] == tmpPw && !psCalls[0].Env.ContainsKey(PcSetup.PasswordEnv)
      && !File.ReadAllText(setRes.ReportPath!).Contains(tmpPw) && File.ReadAllText(setRes.ReportPath!).Contains("Remove-LocalUser"));
PcSetup.RunPowerShell = (sc, env) => (1, "오류: 암호 " + tmpPw + " 가 정책에 맞지 않음");
var failRes = PcSetup.Apply(idS, new PcSetupOptions { CreateUser = true }, PcSetup.Plan(idS, new PcSetupOptions { CreateUser = true }, "X", true), tmpPw, Path.Combine(root, "setuplogs"), log);
Check("26 실패 메시지에 비밀번호가 섞여도 기록에서 가림", failRes.Failed == 1 && !File.ReadAllText(failRes.ReportPath!).Contains(tmpPw) && File.ReadAllText(failRes.ReportPath!).Contains("(숨김)"));
var noPw = PcSetup.Apply(idS, new PcSetupOptions { CreateUser = true }, PcSetup.Plan(idS, new PcSetupOptions { CreateUser = true }, "X", true), null, null, log);
Check("26 임시 비밀번호 없으면 계정 만들기 실패 처리(실행 안 함)", noPw.Failed == 1);
var adm = PcSetup.Plan(idS, new PcSetupOptions { CreateUser = true, AddToAdmins = true }, "X", true);
psCalls.Clear(); PcSetup.RunPowerShell = (sc, env) => { psCalls.Add((sc, new Dictionary<string, string>(env))); return (0, ""); };
PcSetup.Apply(idS, new PcSetupOptions { CreateUser = true, AddToAdmins = true }, adm, tmpPw, null, log);
Check("26 관리자 그룹 추가 선택 시에만 S-1-5-32-544", psCalls.Count == 1 && psCalls[0].Script.Contains("S-1-5-32-544"));

// ───────── v2.0.0: 프로그램 폴더 제외 · 백업 이름 · 자동 복원 ─────────
Check("27 파일 구성: .dll 2개 → 설치 폴더", ProgramFolders.ReasonFromFiles(new[] { "a.dll", "b.dll", "logo.png" }) is not null);
Check("27 파일 구성: .exe + .dll → 설치 폴더", ProgramFolders.ReasonFromFiles(new[] { "acad.exe", "core.dll" }) is not null);
Check("27 파일 구성: 제거 프로그램 unins000.exe → 설치 폴더", ProgramFolders.ReasonFromFiles(new[] { "unins000.exe", "readme.txt" }) is not null);
Check("27 파일 구성: Setup.exe + autorun.inf(설치 미디어) → 설치 폴더", ProgramFolders.ReasonFromFiles(new[] { "Setup.exe", "autorun.inf" }) is not null);
Check("27 파일 구성: 다운로드(설치 파일 .exe·.msi + 문서)는 아님", ProgramFolders.ReasonFromFiles(new[] { "SketchUpSetup.exe", "office.msi", "견적서.pdf", "사진.jpg" }) is null);
var kw = new BackupConfig().ProgramRootKeywords; var anyN = new BackupConfig().ProgramDirNames;
Check("27 이름: C:\\Autodesk\\… (오토캐드 설치 파일 폴더)", ProgramFolders.ReasonFromPath(@"C:\Autodesk\AutoCAD_2024\x64\help\a.png", false, kw, anyN) is not null);
Check("27 이름: D:\\SketchUp 2023\\… (드라이브 바로 아래, 이름에 포함)", ProgramFolders.ReasonFromPath(@"D:\SketchUp 2023\Resources\a.pdf", false, kw, anyN) is not null);
Check("27 이름: 어디든 steamapps", ProgramFolders.ReasonFromPath(@"D:\Games\steamapps\common\x.png", false, kw, anyN) is not null);
Check("27 이름: 문서 안 Autodesk 폴더(사용자 파일)는 제외하지 않음", ProgramFolders.ReasonFromPath(@"C:\Users\hong\Documents\Autodesk\도면.pdf", false, kw, anyN) is null);
Check("27 이름: 일반 문서·루트 파일은 아님", ProgramFolders.ReasonFromPath(@"C:\Users\hong\Documents\a.xlsx", false, kw, anyN) is null && ProgramFolders.ReasonFromPath(@"C:\Autodesk.pdf", false, kw, anyN) is null);
Check("27 보호 폴더: 바탕 화면·사용자 폴더는 파일 구성으로 빼지 않음", ProgramFolders.IsProtectedUserFolder(@"C:\Users\hong\Desktop") && ProgramFolders.IsProtectedUserFolder(@"C:\Users\hong") && !ProgramFolders.IsProtectedUserFolder(@"C:\Tools\MyCad"));

// 실제 스캔: 예전 버전(프로그램 폴더 포함)으로 백업 → v2.0 으로 다시 백업하면 정리
var v2src = Path.Combine(root, "v2src");
void V2W(string rel, string txt = "x") { var f = Path.Combine(v2src, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, txt + rel); }
V2W("Users/hong/Documents/보고서.pdf"); V2W("Users/hong/Desktop/메모.txt"); V2W("Users/hong/Desktop/tool.exe"); V2W("Users/hong/Desktop/tool.dll"); V2W("Users/hong/Desktop/tool2.dll");
V2W("Tools/MyCad/app.exe"); V2W("Tools/MyCad/core.dll"); V2W("Tools/MyCad/help/manual.pdf"); V2W("Tools/MyCad/img/logo.png");
V2W("Downloads/setup.exe"); V2W("Downloads/안내.pdf"); V2W("Games/SteamLibrary/common/cover.png");
var v2drive = Path.Combine(root, "F3");
var cfgOld = new BackupConfig { SkipProgramFolders = false, CopyRetries = 1, SmartRules = [], DuplicateMode = "Off" };
var (_, v2broot) = cfgOld.ResolvePaths(v2drive);
var v2e = new BackupEngine(cfgOld, new PathFilter(cfgOld), v2broot, log); var v2p = v2e.Plan(new[] { v2src }, default); var v2r = v2e.Execute(v2p, default);
Check("28 (예전 동작) 프로그램 폴더 파일까지 백업됨", v2r.Copied == 6, $"copied={v2r.Copied}");
var cfgNew = new BackupConfig { CopyRetries = 1, SmartRules = [], DuplicateMode = "Off" };
v2e = new BackupEngine(cfgNew, new PathFilter(cfgNew), v2broot, log); v2p = v2e.Plan(new[] { v2src }, default);
Check("28 v2.0 스캔: 설치 폴더(MyCad) 건너뜀, 바탕 화면은 보호", v2p.ProgramDirs.Count == 1 && v2p.ProgramDirs[0].Dir.EndsWith("MyCad") && v2p.SeenSources.Any(x => x.EndsWith("메모.txt")), string.Join("|", v2p.ProgramDirs.Select(d => d.Dir)));
Check("28 v2.0 스캔: 예전에 백업된 프로그램 파일 3건 정리 예정 (설치 폴더 2 + SteamLibrary 1)", v2p.ProgramCleanup.Count == 3, $"n={v2p.ProgramCleanup.Count}");
v2r = v2e.Execute(v2p, default);
var v2q = Path.Combine(v2broot, BackupEngine.QuarantineFolder);
Check("28 정리: 삭제보관함으로 이동(지우지 않음)·인덱스에서 빠짐·원본은 그대로", v2r.ProgramRemoved == 3 && Directory.EnumerateFiles(v2q, "logo.png", SearchOption.AllDirectories).Any()
      && !v2e.Index.Entries.Keys.Any(k => k.Contains("MyCad") || k.Contains("SteamLibrary")) && File.Exists(Path.Combine(v2src, "Tools/MyCad/img/logo.png"))
      && File.ReadAllText(Path.Combine(v2q, "quarantine_log.csv")).Contains("프로그램폴더제외"), $"removed={v2r.ProgramRemoved}");
v2e = new BackupEngine(cfgNew, new PathFilter(cfgNew), v2broot, log); v2p = v2e.Plan(new[] { v2src }, default);
Check("28 재실행: 다시 복사하거나 정리할 것 없음", v2p.Items.Count == 0 && v2p.ProgramCleanup.Count == 0, $"items={v2p.Items.Count} clean={v2p.ProgramCleanup.Count}");
var unc = UncoveredScanner.Scan(cfgNew, new[] { v2src }, Array.Empty<string>(), default);
Check("28 제외 파일 점검도 설치 폴더를 셈에서 뺌", unc.ProgramDirs == 1 && unc.Extensions.All(x => x.SampleFolder.IndexOf("MyCad", StringComparison.Ordinal) < 0), $"pd={unc.ProgramDirs}");

// 복원: 예전 백업(프로그램 파일 포함)을 복원해도 되살리지 않음
var v2drive4 = Path.Combine(root, "F4"); var (_, v2broot4) = cfgOld.ResolvePaths(v2drive4);
var v2e4 = new BackupEngine(cfgOld, new PathFilter(cfgOld), v2broot4, log); v2e4.Execute(v2e4.Plan(new[] { v2src }, default), default);
var rTo = Restorer.Run(new RestoreOptions { BackupRoot = v2broot4, TargetFolder = Path.Combine(root, "R4"), SkipSmartJunk = false }, log, default);
Check("29 지정 폴더 복원: 이름으로 아는 게임 폴더 파일 제외", rTo.SkippedProgram == 1 && rTo.Restored == 5, $"prog={rTo.SkippedProgram} rest={rTo.Restored}");
File.Delete(Path.Combine(v2src, "Tools/MyCad/help/manual.pdf")); File.Delete(Path.Combine(v2src, "Users/hong/Documents/보고서.pdf"));
var rOrig = Restorer.Run(new RestoreOptions { BackupRoot = v2broot4, DryRun = true, SkipSmartJunk = false }, log, default);
Check("29 원래 위치 복원: 복원 위치 위쪽이 설치 폴더(MyCad, .dll)면 건너뜀, 일반 문서는 복원 예정", rOrig.SkippedProgram == 3 && rOrig.Restored == 1, $"prog={rOrig.SkippedProgram} rest={rOrig.Restored} skipEx={rOrig.SkippedExists}");
var rOff = Restorer.Run(new RestoreOptions { BackupRoot = v2broot4, DryRun = true, SkipProgramFiles = false, SkipSmartJunk = false }, log, default);
Check("29 끄면 예전처럼 모두 대상", rOff.SkippedProgram == 0);

// 백업 이름: PC 이름 자동
Check("30 백업 이름: 저장된 이름 없으면 컴퓨터 이름", BackupConfig.SuggestEmployeeName(null, "JF-600S") == "JF-600S" && BackupConfig.SuggestEmployeeName(" ", "JF-600S") == "JF-600S");
Check("30 백업 이름: 이 PC 의 지난 백업 이름이 있으면 그것", BackupConfig.SuggestEmployeeName("홍길동", "JF-600S") == "홍길동");

// 자동 복원 계획
var idA = new PcIdentity { PcName = "JF-600S", UserName = "hong", EmployeeName = "홍길동", AccountType = "Local", ProfilePath = @"C:\Users\hong", WasAdmin = true };
Func<string, bool> none = _ => false;
var a1 = AutoRestore.Plan(idA, "JF-600S", "hong", "Local", true, false, none);
Check("31 같은 PC·같은 계정 → 바로 복원만", a1.Account == AccountAction.Same && !a1.RenamePc && !a1.NeedsSystemChange && a1.RestoreNow && !a1.NeedsReboot);
var a2 = AutoRestore.Plan(idA, "DESKTOP-AB12", "user", "Local", true, false, none);
Check("31 다른 PC 이름·다른 로컬 계정 → PC 이름 + 계정 이름 바꾸고 바로 복원, 재부팅", a2.RenamePc && a2.Account == AccountAction.RenameCurrent && a2.RestoreNow && a2.NeedsReboot && !a2.NeedsPassword
      && a2.Describe(true).Any(x => x.Contains("user → hong")) && a2.ToSetupOptions(false, false) is { RenamePc: true, RenameCurrentUser: true, CreateUser: false });
var a3 = AutoRestore.Plan(idA, "DESKTOP-AB12", "user", "Local", true, true, none);
Check("31 '새 계정 만들기' 선택 → 계정 만들기 + 로그인 후 이어하기", a3.Account == AccountAction.CreateNew && a3.NeedsPassword && !a3.RestoreNow && a3.ToSetupOptions(true, false) is { CreateUser: true, AddToAdmins: true, RenameCurrentUser: false });
var a4 = AutoRestore.Plan(idA, "DESKTOP-AB12", "abcde", "Microsoft", true, false, none);
Check("31 지금 계정이 Microsoft 계정 → 이름 못 바꿔 새 로컬 계정", a4.Account == AccountAction.CreateNew && a4.AccountNote!.Contains("Microsoft"));
var a5 = AutoRestore.Plan(new PcIdentity { PcName = "JF-600S", UserName = "hong", AccountType = "Microsoft" }, "DESKTOP-AB12", "user", "Local", true, false, none);
Check("31 백업 계정이 Microsoft 계정 → 계정은 그대로, PC 이름만 바꾸고 지금 계정 폴더로 복원", a5.Account == AccountAction.KeepCurrent && a5.RenamePc && a5.RestoreNow);
var a6 = AutoRestore.Plan(idA, "DESKTOP-AB12", "user", "Local", true, false, n => n == "hong");
Check("31 hong 계정이 이미 있음 → 건드리지 않고 그 계정 로그인 후 이어하기", a6.Account == AccountAction.LoginExisting && !a6.RestoreNow && a6.NeedsSystemChange /* PC 이름 */ );
var a7 = AutoRestore.Plan(idA, "DESKTOP-AB12", "user", "Local", false, false, none);
Check("31 관리자 아님 → 실행 막음", a7.Blocked is not null && AutoRestore.Plan(idA, "JF-600S", "hong", "Local", false, false, none).Blocked is null);
var a8 = AutoRestore.Plan(new PcIdentity { PcName = "홍길동PC", UserName = "hong", AccountType = "Local" }, "DESKTOP-AB12", "hong", "Local", true, false, none);
Check("31 쓸 수 없는 옛 PC 이름 → 바꾸지 않고 안내", !a8.RenamePc && a8.PcNote is not null && a8.Account == AccountAction.Same);
var a9 = AutoRestore.Plan(new PcIdentity { PcName = "JF-600S", UserName = "hong", AccountType = "Unknown" }, "X1", "user", "Local", true, false, none);
Check("31 v1.8 이하 백업(계정 종류 모름)도 로컬로 보고 진행", a9.Account == AccountAction.RenameCurrent);

// 계정 이름 바꾸기 (가짜 PowerShell)
existing.Clear();
var v2rn = PcSetup.Plan(idA, new PcSetupOptions { RenameCurrentUser = true }, "X", true, "user");
Check("32 계획: 지금 계정 이름 바꾸기 + 되돌리기", v2rn.Count == 1 && v2rn[0].Kind == "RenameUser" && v2rn[0].WillRun && v2rn[0].Undo.Contains("-Name 'hong' -NewName 'user'"));
existing.Add("hong");
Check("32 계획: 같은 이름 계정이 이미 있으면 건너뜀", !PcSetup.Plan(idA, new PcSetupOptions { RenameCurrentUser = true }, "X", true, "user")[0].WillRun);
existing.Clear();
psCalls.Clear(); PcSetup.RunPowerShell = (sc, env) => { psCalls.Add((sc, new Dictionary<string, string>(env))); return (0, ""); };
var v2rnRes = PcSetup.Apply(idA, new PcSetupOptions { RenameCurrentUser = true }, v2rn, null, null, log, "user");
Check("32 실행: Rename-LocalUser 호출·비밀번호 없이·재부팅 필요", v2rnRes.Done == 1 && v2rnRes.NeedsReboot && psCalls.Count == 1 && psCalls[0].Script.Contains("Rename-LocalUser -Name 'user' -NewName 'hong'") && psCalls[0].Env.Count == 0);

// 자동 이어하기 정보
var resDir = Path.Combine(root, "ProgramData");
var ri = ResumeInfo.Create("hong", Path.Combine(root, "nodrive", "PC_Backup", "JF-600S"), false, "JF-600S", true);
ri.DriveRelPath = "PC_Backup/JF-600S"; ri.Save(resDir);
var ri2 = ResumeInfo.Load(resDir);
Check("33 이어하기 정보 저장·읽기 (비밀번호 없음)", ri2 is { TargetUser: "hong", BackupPc: "JF-600S", RestoreDev: true } && !File.ReadAllText(Path.Combine(resDir, ResumeInfo.FileName)).Contains("Password"));
Check("33 대상 계정만 (대소문자 무시)", ri2!.IsFor("HONG") && !ri2.IsFor("user"));
var hDrive = Path.Combine(root, "H"); var moved = Path.Combine(hDrive, "PC_Backup", "JF-600S");
Directory.CreateDirectory(moved);
Check("33 USB 를 못 찾으면 null", ri2.Locate(new[] { hDrive }) is null);
File.WriteAllText(Path.Combine(moved, BackupEngine.IndexFileName), "원본경로,백업경로,크기,원본수정일시,백업일시\n");
Check("33 USB 드라이브 문자가 바뀌어도 같은 경로로 찾음", ri2.Locate(new[] { Path.Combine(root, "G"), hDrive }) == moved);
ResumeInfo.Delete(resDir);
Check("33 정리 후 없음", ResumeInfo.Load(resDir) is null);
var v2ud = UserDirs.ForProfile(Path.Combine(root, "Users", "hong"));
Check("33 사용자 폴더 지정(다른 관리자로 실행 시)", v2ud.RoamingAppData.EndsWith(Path.Combine("AppData", "Roaming")) && v2ud.Documents.EndsWith("Documents"));

// ───────── v2.1.0: 지능형 백업 · PC 상태 점검 ─────────
var sf = new SmartFilter(new BackupConfig());
Check("34 규칙: 빈 파일·잠금·맥 부속·작은 그림", sf.FileReason("a.txt", 0) is not null && sf.FileReason(".~lock.견적.xlsx#", 50) is not null
      && sf.FileReason("._사진.jpg", 4000) is not null && sf.FileReason("icon.png", 300) is not null);
Check("34 규칙: 보통 그림·작은 문서는 백업", sf.FileReason("photo.png", 80_000) is null && sf.FileReason("메모.pdf", 300) is null && sf.FileReason("a.txt", 10) is null);
Check("34 규칙: 끄면 적용 안 함", new SmartFilter(new BackupConfig { SmartRules = [] }).FileReason("a.txt", 0) is null);
Check("34 폴더: 웹페이지 저장 폴더는 옆에 .html 이 있을 때만", sf.DirReason(@"C:\Users\a\Downloads\기사_files", p => p.EndsWith("기사.html")) is not null
      && sf.DirReason(@"C:\Users\a\Downloads\기사_files", _ => false) is null);
Check("34 폴더: 썸네일·캐시 이름", sf.DirReason(@"C:\Users\a\Pictures\thumbnails", _ => false) is not null && sf.DirReason(@"D:\작업\GPUCache", _ => false) is not null
      && sf.DirReason(@"D:\작업\사진", _ => false) is null);
Check("34 예전 기록 판단: 경로 안 캐시 폴더", sf.EntryReason(@"C:\Users\a\Pictures\thumbnails\x.jpg", 9000, _ => false) is not null && sf.EntryReason(@"C:\Users\a\Documents\보고서.pdf", 9000, _ => false) is null);

var s5 = Path.Combine(root, "s5");
void S5(string rel, int size, byte fill = 65) { var f = Path.Combine(s5, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllBytes(f, Enumerable.Repeat(fill, size).ToArray()); }
S5("Docs/보고서.pdf", 3000, 1); S5("Docs/빈.txt", 0); S5("Docs/icon.png", 200); S5("Docs/큰그림.png", 9000, 2);
S5("Web/기사.htm", 500); S5("Web/기사_files/사진.jpg", 9000, 3); S5("Pic/thumbnails/t.jpg", 9000, 4);
S5("A/계약서.pdf", 5000, 9); S5("B/계약서 (1).pdf", 5000, 9);
var cfgS0 = new BackupConfig { SmartRules = [], DuplicateMode = "Off", CopyRetries = 1 };
var (_, bS) = cfgS0.ResolvePaths(Path.Combine(root, "F5"));
var eS = new BackupEngine(cfgS0, new PathFilter(cfgS0), bS, log); var rS = eS.Execute(eS.Plan(new[] { s5 }, default), default);
Check("35 (예전 동작) 불필요 파일까지 8건 모두 백업 (.htm 은 분류 밖)", rS.Copied == 8, $"copied={rS.Copied}");
var v21cfgS = new BackupConfig { CopyRetries = 1 };
eS = new BackupEngine(v21cfgS, new PathFilter(v21cfgS), bS, log); var pS = eS.Plan(new[] { s5 }, default);
Check("35 지능형: 빈 파일·작은 그림 건너뜀, 웹페이지·썸네일 폴더 건너뜀", pS.SmartSkipped.Count == 2 && pS.SmartDirs.Count == 2, $"files={pS.SmartSkipped.Count} dirs={pS.SmartDirs.Count}");
Check("35 지능형: 예전에 백업된 불필요 파일 4건 정리 예정", pS.SmartCleanup.Count == 4, $"n={pS.SmartCleanup.Count}");
Check("35 중복: 같은 내용 2개 1묶음, 알려 주기만(보고서)", pS.Duplicates.Count == 1 && pS.DuplicateBytes == 5000 && pS.DuplicateReport is not null && File.Exists(pS.DuplicateReport)
      && !pS.SmartSkipped.Any(x => x.Reason.StartsWith("중복")));
rS = eS.Execute(pS, default);
Check("35 정리: 4건 삭제보관함으로(지우지 않음), 원본 그대로, 재실행 0건", rS.SmartRemoved == 4 && File.ReadAllText(Path.Combine(bS, BackupEngine.QuarantineFolder, "quarantine_log.csv")).Contains("불필요파일제외")
      && File.Exists(Path.Combine(s5, "Docs/icon.png")) && new BackupEngine(v21cfgS, new PathFilter(v21cfgS), bS, log).Plan(new[] { s5 }, default) is { Items.Count: 0, SmartCleanup.Count: 0 }, $"removed={rS.SmartRemoved}");
var cfgSkip = new BackupConfig { CopyRetries = 1, DuplicateMode = "Skip" };
var (_, bS2) = cfgSkip.ResolvePaths(Path.Combine(root, "F6"));
var eS2 = new BackupEngine(cfgSkip, new PathFilter(cfgSkip), bS2, log); var pS2 = eS2.Plan(new[] { s5 }, default);
Check("35 중복 '하나만 백업': 새 백업에서 중복 1건 빠짐", pS2.Items.Count == 3 && pS2.SmartSkipped.Count(x => x.Reason.StartsWith("중복")) == 1 && pS2.Items.Any(i => i.Source.FullName.EndsWith(Path.Combine("A", "계약서.pdf"))),
      $"items={pS2.Items.Count}");
var rJ = Restorer.Run(new RestoreOptions { BackupRoot = Path.Combine(root, "F5", "PC_Backup", Environment.MachineName), TargetFolder = Path.Combine(root, "R5"), DryRun = true }, log, default);
var eOld = new BackupEngine(cfgS0, new PathFilter(cfgS0), Path.Combine(root, "F7b"), log); eOld.Execute(eOld.Plan(new[] { s5 }, default), default);
var rJ2 = Restorer.Run(new RestoreOptions { BackupRoot = Path.Combine(root, "F7b"), TargetFolder = Path.Combine(root, "R5"), DryRun = true }, log, default);
Check("36 복원: 예전 백업의 불필요 파일(빈 파일·작은 그림·썸네일 폴더)은 되살리지 않음", rJ2.SkippedJunk == 3 && rJ2.Restored == 5, $"junk={rJ2.SkippedJunk} rest={rJ2.Restored}");

// 사원 정리 학습
var ux = new UserExclusions(Path.Combine(root, "F8")); Directory.CreateDirectory(Path.Combine(root, "F8"));
for (int i = 0; i < 6; i++) ux.Add(new IndexEntry { SourcePath = $@"C:\Users\a\Downloads\카톡\img{i}.jpg", BackupRelPath = $"이미지\\{i}.jpg", Size = 1 }, "사원이 백업 폴더에서 삭제(정리)");
for (int i = 0; i < 2; i++) ux.Add(new IndexEntry { SourcePath = $@"C:\Users\a\Documents\x{i}.pdf", BackupRelPath = $"pdf\\{i}.pdf", Size = 1 }, "사원이 백업 폴더에서 삭제(정리)");
var sug = ux.SuggestFolders(5, []);
Check("37 정리 학습: 같은 폴더에서 6번 지움 → 그 폴더 제안, 2번은 제안 안 함", sug.Count == 1 && sug[0].Folder == @"C:\Users\a\Downloads\카톡" && sug[0].Count == 6);
Check("37 정리 학습: 이미 제외·'아니요' 고른 폴더는 다시 묻지 않음", ux.SuggestFolders(5, new[] { @"C:\Users\a\Downloads" }).Count == 0);
var exDir = Path.Combine(s5, "B");
var cfgEx = new BackupConfig { ExcludedFolders = [exDir], DuplicateMode = "Off" };
var (_, bEx) = cfgEx.ResolvePaths(Path.Combine(root, "F9"));
Check("37 제외 폴더로 고른 폴더는 백업 안 함", !new BackupEngine(cfgEx, new PathFilter(cfgEx), bEx, log).Plan(new[] { s5 }, default).Items.Any(i => i.Source.FullName.StartsWith(exDir)));

// PC 상태 점검
var json = "WARNING: x\n{\"Os\":\"Microsoft Windows 11 Pro 10.0.26100\",\"Boot\":\"2026-12-20T08:00:00.0000000+09:00\",\"RamGB\":16,\"FreeRamGB\":7.5,\"Cpu\":\"Intel(R) Core(TM) i5 \"," +
           "\"Disks\":{\"Name\":\"Samsung SSD 870\",\"Media\":\"SSD\",\"Bus\":\"SATA\",\"SizeGB\":477,\"Health\":\"Healthy\",\"Op\":\"OK\",\"Temp\":38,\"Wear\":3,\"Hours\":5120,\"ReadErr\":0,\"WriteErr\":0}," +
           "\"DiskErrors\":0,\"Shutdowns\":1,\"BugChecks\":0}";
var hr = new HealthReport { PcName = "JF-600S" };
Check("38 수집 결과 읽기 (디스크 1개가 배열이 아닌 객체여도)", PcHealth.ParseCollected(json, hr) && hr.Disks.Count == 1 && hr.Disks[0].Temp == 38 && hr.RamGB == 16 && hr.Cpu == "Intel(R) Core(TM) i5" && hr.Boot is not null);
hr.Volumes = [new VolumeHealth("C:\\", "", "NTFS", "고정", 476, 200), new VolumeHealth("E:\\", "COMPANY_BACKUP", "exFAT", "이동식", 931, 500)];
PcHealth.Evaluate(hr);
Check("38 판정: 모두 정상", hr.Level == HealthLevel.정상 && hr.Findings.Count == 0);
hr.Disks[0].Wear = 75; hr.DiskErrors = 2; PcHealth.Evaluate(hr);
Check("38 판정: SSD 마모 75%·디스크 오류 2건 → 주의", hr.Level == HealthLevel.주의 && hr.Findings.Count == 2);
hr.Disks[0].Health = "Unhealthy"; PcHealth.Evaluate(hr);
Check("38 판정: Windows '고장 위험' → 위험", hr.Level == HealthLevel.위험);
var hr2 = new HealthReport { PcName = "X", Volumes = [new VolumeHealth("C:\\", "", "NTFS", "고정", 100, 3)], Disks = [new DiskHealth { Name = "d", Health = "Healthy" }] };
PcHealth.Evaluate(hr2, "E:\\", 0);
Check("38 판정: C: 남은 공간 3% → 위험, 온도·마모 없음 → 관리자 권한 안내", hr2.Level == HealthLevel.위험 && hr2.Limited);
var hv = new HealthReport { PcName = "X", Volumes = [new VolumeHealth("E:\\", "", "exFAT", "이동식", 64, 2)] };
PcHealth.Evaluate(hv, "E:\\", 10L * 1073741824);
Check("38 판정: 백업 드라이브 남은 공간 < 필요 용량 → 위험", hv.Level == HealthLevel.위험);
var hDir = Path.Combine(root, "health");
var v21h1 = new HealthReport { PcName = "JF-600S", Time = new DateTime(2026, 12, 1), Disks = [new DiskHealth { Name = "SSD", Health = "Healthy", Temp = 35, Wear = 3 }], DiskErrors = 0,
                            Volumes = [new VolumeHealth("C:\\", "", "NTFS", "고정", 476, 200)], Speeds = [new SpeedResult("백업 드라이브 E:\\", 90, 120, null)] };
PcHealth.Evaluate(v21h1); PcHealth.AppendHistory(v21h1, hDir, "백업 드라이브 E:\\");
var v21h2 = new HealthReport { PcName = "JF-600S", Disks = [new DiskHealth { Name = "SSD", Health = "Warning", Temp = 45, Wear = 5 }], DiskErrors = 4,
                            Volumes = [new VolumeHealth("C:\\", "", "NTFS", "고정", 476, 120)], Speeds = [new SpeedResult("백업 드라이브 E:\\", 30, 100, null)] };
PcHealth.Evaluate(v21h2); PcHealth.AppendHistory(v21h2, hDir, "백업 드라이브 E:\\");
Check("39 기록 누적·지난번 비교 (온도·마모·오류·공간·속도 나빠짐)", File.ReadLines(Path.Combine(hDir, PcHealth.HistoryFile)).Count() == 3
      && v21h2.Changes.Count(c => c.Contains("나빠짐")) >= 5 && v21h2.Changes.Any(c => c.StartsWith("판정: 정상 → 주의")), string.Join(" | ", v21h2.Changes));
var html = PcHealth.SaveHtml(new HealthReport { PcName = "<b>PC</b>" }, hDir);
Check("39 HTML 보고서 (이름은 HTML 이스케이프)", File.ReadAllText(html).Contains("&lt;b&gt;PC&lt;/b&gt;") && PcHealth.Summary(v21h2).Any(l => l.Contains("[주의]")));
var sp = PcHealth.MeasureSpeed("임시", Path.Combine(root, "spd"), 16, default);
Check("39 속도 측정 (임시 파일 남지 않음)", sp.Error is null && sp.WriteMBs > 0 && !Directory.EnumerateFiles(Path.Combine(root, "spd")).Any(), sp.Error ?? $"{sp.WriteMBs}MB/s");
Check("39 예상 시간 = 용량 / 쓰기 속도", PcHealth.EstimateCopyTime(600L * 1048576, 60) == TimeSpan.FromSeconds(10) && PcHealth.EstimateCopyTime(1, 0) is null);
Check("39 실행 단계 맨 앞 ⓪ PC 상태 점검", StepKeys.All[0].Key == StepKeys.Health && StepKeys.IsValid("health"));
Console.WriteLine($"\n합계 PASS {pass} / FAIL {fail}");
if (fail > 0) foreach (var l in logs.TakeLast(25)) Console.WriteLine("  log: " + l);
Directory.Delete(root, true);
