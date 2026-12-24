using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using UsbBackup.App;
using UsbBackup.Engine;
using UsbBackup.Platform;

namespace UsbBackup.Gui;

/// <summary>
/// 메인 화면 코드 비하인드.
/// 역할: ① 화면 선택값 ↔ BackupConfig 변환  ② 작업을 전용 스레드에서 실행
///       ③ 진행 상황/로그를 200ms 주기로 모아서 화면 갱신(파일마다 갱신하면 UI 가 멈춤)
/// </summary>
public partial class MainWindow : Window
{
    private BackupConfig _cfg = new();
    private CancellationTokenSource? _cts;      // 중지 버튼용
    private bool _running;                       // 작업 실행 중 여부
    private bool _closeAfterStop;                // 실행 중 창 닫기 → 정리 끝나면 닫기
    private bool _loading = true;                // 초기값 채우는 중에는 이벤트 무시

    /// <summary>(v2.0.0) 로그인 때 자동 실행(--resume-restore): 이름 묻기 없이 자동 복원 이어하기</summary>
    public bool ResumeMode { get; init; }

    // 백그라운드 스레드 → UI 스레드 전달용 (스레드 안전 큐 + 최신 진행 상황 1건)
    private readonly ConcurrentQueue<string> _logQueue = new();
    private SessionProgress? _lastProgress;
    private readonly DispatcherTimer _uiTimer;

    /// <summary>작업 종류</summary>
    private enum Job { Preview, Backup, Upload, Verify }

    /// <summary>콤보박스 항목: 드라이브 + 표시 문자열</summary>
    private sealed record DriveItem(DriveInfo Drive, string Text)
    {
        public override string ToString() => Text;
    }

    public MainWindow()
    {
        InitializeComponent();
        for (int d = 1; d <= 28; d++) cbMonthDay.Items.Add(new ComboBoxItem { Content = $"{d}일", Tag = d });
        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _uiTimer.Tick += (_, _) => FlushUi();
        _uiTimer.Start();
    }

    private bool NasMode => rbNas.IsChecked == true;

    // ───────────────────────── 초기화 ─────────────────────────

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _cfg = BackupConfig.Load(AppPaths.ConfigPath, Log);

        // 설정 → 화면
        txtEmployee.Text = _cfg.EmployeeName;
        rbNas.IsChecked = string.Equals(_cfg.BackupMode, "Nas", StringComparison.OrdinalIgnoreCase);
        rbStaging.IsChecked = !rbNas.IsChecked;
        txtFolder.Text = _cfg.BackupFolderName;
        txtSubFolder.Text = _cfg.BackupSubFolder;
        txtNas.Text = _cfg.NasPath;
        txtNasSub.Text = _cfg.NasSubFolder;
        chkVerifyStepHash.IsChecked = _cfg.VerifyStepHash;
        chkVerifyUpload.IsChecked = _cfg.VerifyAfterUpload;
        chkMirror.IsChecked = _cfg.NasMirrorDeletes;
        chkDefender.IsChecked = _cfg.AddDefenderExclusion;
        chkHash.IsChecked = _cfg.UseHashOnMismatch;
        chkRemember.IsChecked = _cfg.RememberUserDeletes;
        SelectByTag(cbFreq, _cfg.ScheduleFrequency, 0);
        SelectByTag(cbWeekDay, _cfg.ScheduleWeekDay, 4);
        SelectByTag(cbMonthDay, _cfg.ScheduleMonthDay, 0);
        txtTimes.Text = string.Join(", ", _cfg.ScheduleTimes);

        if (!SystemGuard.IsAdministrator())
            Log("[주의] 관리자 권한이 아닙니다. 일부 폴더를 못 읽거나 Defender 예외 등록이 생략됩니다.");

        BuildCategoryChecks();
        BuildExtraChecks();
        BuildDevChecks();
        BuildSmartChecks();
        BuildStepChecks();
        RefreshDrives();
        _loading = false;
        UpdateModeUi();
        UpdatePathPreview();

        // (v2.0.0) PC 이름·계정은 자동으로 가져와 표시 (백업 때 pc_identity.json 에 저장)
        tbPcAccount.Text = $"PC: {Environment.MachineName}   계정: {Environment.UserName} (자동)";

        // 처음 실행: 사원 이름 묻기 → 설정 파일에 저장(다음부터 묻지 않음)
        // v1.9.0: USB 를 다른 자리 PC 에 꽂았으면(사원 이름을 확인한 PC 와 다름) 이 PC 의 사원 이름을 다시 확인
        // v2.0.0: 입력 칸에 이 PC 의 컴퓨터 이름을 미리 채움(그대로 확인하면 PC 이름이 사원 이름), 계정은 자동
        if (ResumeMode)
        {
            Log("새 PC 자동 복원 이어하기로 실행됐습니다.");
            Dispatcher.BeginInvoke(new Action(StartResume), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return;
        }
        bool otherPc = !string.IsNullOrWhiteSpace(_cfg.EmployeeName) &&
                       !string.Equals(_cfg.EmployeeNamePc, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(_cfg.EmployeeName) || otherPc)
        {
            var thisPc = PcIdentity.Load(LocalBackupRoot());
            var suggest = BackupConfig.SuggestEmployeeName(thisPc?.EmployeeName, Environment.MachineName);
            var ask = (otherPc && !string.IsNullOrEmpty(_cfg.EmployeeNamePc)
                        ? $"이 USB 는 다른 PC({_cfg.EmployeeNamePc})에서 '{_cfg.EmployeeName}' 이름으로 쓰였습니다.\n"
                        : "")
                      + "백업 이름을 입력하세요. 처음에는 이 PC 의 컴퓨터 이름이 들어 있어 그대로 [확인]하면 됩니다.\n\n"
                      + $"PC 이름: {Environment.MachineName}\n계정: {Environment.UserDomainName}\\{Environment.UserName}  (자동으로 가져와 저장, 비밀번호는 저장 안 함)"
                      + (thisPc is not null ? $"\n\n(이 PC 의 지난 백업: {thisPc.Summary})" : "");
            if (otherPc) txtEmployee.Text = ""; // 확인 전에는 앞 자리 이름으로 백업되지 않게 비움
            var name = PromptWindow.Ask(this, "백업 이름", ask, suggest);
            // 비워서 확인하면 PC 이름 사용
            if (name is not null && string.IsNullOrWhiteSpace(name)) name = Environment.MachineName;
            if (!string.IsNullOrWhiteSpace(name))
            {
                var err = BackupConfig.ValidateEmployeeName(name);
                if (err is null)
                {
                    txtEmployee.Text = name.Trim();
                    _cfg.EmployeeName = name.Trim();
                    _cfg.EmployeeNamePc = Environment.MachineName;
                    try { _cfg.Save(AppPaths.ConfigPath); Log($"백업 이름 저장: {name.Trim()} (PC {Environment.MachineName}, 계정 {Environment.UserName})"); }
                    catch (Exception ex) { Log($"[주의] 설정 저장 실패(읽기 전용 USB?): {ex.Message}"); }
                }
                else MessageBox.Show(this, err, "백업 이름");
            }
        }
        Log("준비 완료. [미리보기]로 확인한 뒤 [백업 시작] → 백업 폴더 정리 → [NAS 업로드] 순서로 진행하세요.");
    }

    private static void SelectByTag(ComboBox cb, object tag, int fallbackIndex)
    {
        foreach (ComboBoxItem it in cb.Items)
            if (Equals(it.Tag?.ToString(), tag.ToString())) { cb.SelectedItem = it; return; }
        cb.SelectedIndex = fallbackIndex;
    }

    /// <summary>분류 체크박스 생성 (설정의 EnabledCategories 가 비어 있으면 전부 체크)</summary>
    private void BuildCategoryChecks()
    {
        wpCategories.Children.Clear();
        var enabled = new HashSet<string>(_cfg.EnabledCategories, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, exts) in _cfg.Categories)
            wpCategories.Children.Add(new CheckBox
            {
                Content = name, Tag = name, ToolTip = string.Join(" ", exts),
                IsChecked = enabled.Count == 0 || enabled.Contains(name),
            });
    }

    /// <summary>기타 항목 체크박스 생성 (v1.5.0). 인증서는 켤 때 경고·확인</summary>
    private void BuildExtraChecks()
    {
        wpExtras.Children.Clear();
        var on = new HashSet<string>(_cfg.ExtraItems, StringComparer.OrdinalIgnoreCase);
        foreach (var d in ExtraBackup.All)
        {
            var cb = new CheckBox { Content = d.Label, Tag = d.Key, ToolTip = d.Tip, IsChecked = on.Contains(d.Key) };
            if (d.Sensitive)
            {
                cb.Foreground = System.Windows.Media.Brushes.Firebrick;
                cb.Checked += (_, _) =>
                {
                    if (_loading) { tbCertWarn.Visibility = Visibility.Visible; return; }
                    var ok = MessageBox.Show(this,
                        "공동·금융 인증서(NPKI)를 백업합니다.\n\n" +
                        "· 인증서와 비밀번호가 함께 유출되면 금융 피해로 이어질 수 있습니다.\n" +
                        "· 이 프로그램은 인증서를 USB 1차 백업에만 저장하고, NAS 에는 올리지 않습니다\n" +
                        "  (지금 NAS 는 관리자 계정 하나를 공용으로 써서 누구나 열람할 수 있기 때문).\n" +
                        "· USB 를 잠금 보관하고, 필요 없어지면 백업 폴더\\기타설정\\인증서 를 지우세요.\n\n켤까요?",
                        "인증서 백업 주의", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (ok != MessageBoxResult.Yes) cb.IsChecked = false;
                    tbCertWarn.Visibility = cb.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                };
                cb.Unchecked += (_, _) => tbCertWarn.Visibility = Visibility.Collapsed;
                if (cb.IsChecked == true) tbCertWarn.Visibility = Visibility.Visible;
            }
            wpExtras.Children.Add(cb);
        }
    }

    /// <summary>백업 드라이브 콤보박스 갱신 + 자동 인식 결과 선택</summary>
    private void RefreshDrives()
    {
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        var items = TargetLocator.ReadyDrives()
            .Where(d => !string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase)) // C: 는 백업 대상 불가
            .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => new DriveItem(d, DriveText(d) + (TargetLocator.HasIdFile(d, _cfg) ? "  ✔ 등록됨" : "")))
            .ToList();
        cbTarget.ItemsSource = items;

        var found = TargetLocator.Find(_cfg, null, _ => { });
        cbTarget.SelectedItem = found is null ? null : items.FirstOrDefault(i => i.Drive.Name == found.Name);
        if (cbTarget.SelectedItem is null) BuildSourceDriveChecks(null);
    }

    private static string SafeLabel(DriveInfo d) { try { return d.VolumeLabel ?? ""; } catch { return ""; } }

    private static string DriveText(DriveInfo d)
    {
        var label = SafeLabel(d);
        if (label.Length == 0) label = "이름 없음";
        string type = d.DriveType switch
        {
            DriveType.Fixed => "고정", DriveType.Removable => "이동식", DriveType.Network => "네트워크",
            _ => d.DriveType.ToString(),
        };
        long free = 0, total = 0;
        try { free = d.AvailableFreeSpace; total = d.TotalSize; } catch { }
        return $"{d.Name} {label} ({type}, 여유 {Fmt.Bytes(free)} / {Fmt.Bytes(total)})";
    }

    private void cbTarget_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdatePathPreview();
        BuildSourceDriveChecks((cbTarget.SelectedItem as DriveItem)?.Drive);
    }

    private void Mode_Changed(object sender, RoutedEventArgs e) => UpdateModeUi();
    private void AnyText_Changed(object sender, TextChangedEventArgs e) => UpdatePathPreview();

    private void cbFreq_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (cbWeekDay is null || cbMonthDay is null) return;
        var f = (cbFreq.SelectedItem as ComboBoxItem)?.Tag as string;
        cbWeekDay.Visibility = f == "Weekly" ? Visibility.Visible : Visibility.Collapsed;
        cbMonthDay.Visibility = f == "Monthly" ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>백업 방식에 따라 화면 활성/비활성 (NAS 직접 모드에서는 1차 저장 위치·업로드 불필요)</summary>
    private void UpdateModeUi()
    {
        if (_loading) return;
        gbStaging.IsEnabled = !NasMode && !_running;
        btnUpload.IsEnabled = !NasMode && !_running;
        btnOpenFolder.IsEnabled = !_running;
        UpdatePathPreview();
    }

    /// <summary>현재 입력값으로 임시 설정 객체를 만들어 경로 계산 (실제 백업과 같은 함수 사용)</summary>
    private BackupConfig PreviewCfg() => new()
    {
        EmployeeName = txtEmployee.Text.Trim(),
        BackupFolderName = txtFolder.Text, BackupSubFolder = txtSubFolder.Text,
        NasPath = txtNas.Text.Trim(), NasSubFolder = txtNasSub.Text,
    };

    /// <summary>1차 저장 위치·NAS 사원 폴더의 최종 경로를 실시간 표시</summary>
    private void UpdatePathPreview()
    {
        if (_loading || tbTargetInfo is null || tbNasInfo is null) return;
        var pc = PreviewCfg();

        // 1차 저장 위치
        var target = (cbTarget.SelectedItem as DriveItem)?.Drive;
        var err = BackupConfig.ValidateEmployeeName(pc.EmployeeName)
                  ?? BackupConfig.ValidateFolderName(pc.BackupFolderName, "저장 폴더")
                  ?? BackupConfig.ValidateFolderName(pc.BackupSubFolder, "하위 폴더명");
        if (target is null)
            tbTargetInfo.Text = "백업 드라이브를 찾지 못했습니다. 드라이브를 고르거나 [찾아보기]로 저장 폴더를 지정하세요.";
        else if (err is not null) tbTargetInfo.Text = "⚠ " + err;
        else
        {
            var (_, root) = pc.ResolvePaths(target.RootDirectory.FullName);
            bool hasIndex = File.Exists(Path.Combine(root, BackupEngine.IndexFileName));
            tbTargetInfo.Text = $"1차 저장 위치: {root}" + (hasIndex ? "   (기존 백업 있음 → 이어서 증분 백업)" : "   (새 백업 폴더)") +
                (TargetLocator.HasIdFile(target, _cfg) ? "" : "   (등록되지 않은 드라이브: 예약 백업에 쓰려면 [등록] 필요)");
            ShowExistingBackupHint(target, root, hasIndex);
        }

        // NAS
        if (string.IsNullOrWhiteSpace(pc.NasPath))
            tbNasInfo.Text = NasMode ? "⚠ NAS 직접 백업 모드입니다. NAS 경로를 입력하세요." : "NAS 를 쓰지 않으면 비워 두세요.";
        else
        {
            var nerr = pc.ValidateNas();
            tbNasInfo.Text = nerr is not null ? "⚠ " + nerr : $"NAS 사원 폴더: {pc.ResolveNasRoot()}";
        }
    }

    // 드라이브별 기존 백업 폴더 검색 결과 캐시 (입력할 때마다 디스크를 다시 훑지 않도록)
    private readonly Dictionary<string, List<string>> _existingCache = new(StringComparer.OrdinalIgnoreCase);
    private string? _existingCandidate;

    /// <summary>
    /// 지금 설정한 저장 위치에 백업 기록이 없는데 같은 드라이브에 기존 백업 폴더(v1.0~)가 있으면 알려 줌.
    /// 사용자가 [이 폴더로 이어서 백업]을 누르면 저장 폴더/하위 폴더명을 그 폴더에 맞춤 (기존 데이터는 건드리지 않음)
    /// </summary>
    private void ShowExistingBackupHint(DriveInfo target, string currentRoot, bool hasIndex)
    {
        _existingCandidate = null;
        spExisting.Visibility = Visibility.Collapsed;
        if (hasIndex) return;
        if (!_existingCache.TryGetValue(target.Name, out var list))
            _existingCache[target.Name] = list = TargetLocator.FindExistingBackups(target.RootDirectory.FullName);
        // 이 PC 이름으로 된 폴더를 우선 추천
        var pick = list.FirstOrDefault(d => string.Equals(Path.GetFileName(d), Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                   ?? list.FirstOrDefault();
        if (pick is null || string.Equals(pick, currentRoot, StringComparison.OrdinalIgnoreCase)) return;
        _existingCandidate = pick;
        tbExisting.Text = $"이 드라이브에 기존 백업이 있습니다: {pick}" + (list.Count > 1 ? $" 외 {list.Count - 1}개" : "") +
                          "  — 이어서 백업하면 이미 백업된 파일은 다시 복사하지 않습니다.";
        spExisting.Visibility = Visibility.Visible;
    }

    /// <summary>[이 폴더로 이어서 백업]: 기존 백업 폴더 경로를 저장 폴더 + 하위 폴더명으로 나눠 입력</summary>
    private void btnUseExisting_Click(object sender, RoutedEventArgs e)
    {
        if (_existingCandidate is null || (cbTarget.SelectedItem as DriveItem)?.Drive is not { } d) return;
        var rel = Path.GetRelativePath(d.RootDirectory.FullName, _existingCandidate);
        var parent = Path.GetDirectoryName(rel) ?? "";
        var last = Path.GetFileName(rel);
        txtFolder.Text = parent;
        // 마지막 폴더가 이 PC 이름이면 {PC} 토큰으로 (기본값과 같은 구조)
        txtSubFolder.Text = string.Equals(last, Environment.MachineName, StringComparison.OrdinalIgnoreCase) ? "{PC}" : last;
        Log($"기존 백업 폴더로 이어서 백업하도록 설정했습니다: {_existingCandidate}  ([설정 저장]을 누르면 다음에도 유지)");
    }

    /// <summary>원본 드라이브 체크박스 (선택된 1차 백업 드라이브는 목록에서 제외)</summary>
    private void BuildSourceDriveChecks(DriveInfo? target)
    {
        wpDrives.Children.Clear();
        var wanted = new HashSet<char>(_cfg.SourceDrives.Where(s => s.Length > 0)
                                                        .Select(s => char.ToUpperInvariant(s[0])));
        foreach (var d in TargetLocator.CandidateSourceDrives(_cfg, target))
        {
            bool check = wanted.Count > 0 ? wanted.Contains(char.ToUpperInvariant(d.Name[0]))
                                          : d.DriveType == DriveType.Fixed;
            wpDrives.Children.Add(new CheckBox { Content = DriveText(d), Tag = d.Name[..1], IsChecked = check });
        }
        if (wpDrives.Children.Count == 0)
            wpDrives.Children.Add(new TextBlock { Text = "백업할 수 있는 드라이브가 없습니다." });
    }

    // ───────────────────────── 화면 → 설정 ─────────────────────────

    /// <summary>화면 값을 설정 객체에 반영. 잘못된 값이면 메시지 후 false</summary>
    private bool ApplyUiToConfig(bool requireSelection = true)
    {
        var drives = wpDrives.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        var cats = wpCategories.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        if (requireSelection && drives.Length == 0)
        { MessageBox.Show(this, "백업할 드라이브를 하나 이상 선택하세요.", "확인"); return false; }
        if (requireSelection && cats.Length == 0)
        { MessageBox.Show(this, "백업할 분류를 하나 이상 선택하세요.", "확인"); return false; }

        // (v2.0.0) 이름 칸이 비어 있으면 PC 이름을 백업 이름으로 사용
        if (string.IsNullOrWhiteSpace(txtEmployee.Text)) txtEmployee.Text = Environment.MachineName;
        var pc = PreviewCfg();
        var err = BackupConfig.ValidateEmployeeName(pc.EmployeeName)
                  ?? BackupConfig.ValidateFolderName(pc.BackupFolderName, "저장 폴더")
                  ?? BackupConfig.ValidateFolderName(pc.BackupSubFolder, "하위 폴더명")
                  ?? BackupConfig.ValidateFolderName(pc.NasSubFolder, "NAS 사원 폴더명");
        if (err is not null) { MessageBox.Show(this, err, "설정 확인"); return false; }

        _cfg.EmployeeName = pc.EmployeeName;
        _cfg.EmployeeNamePc = Environment.MachineName; // v1.9.0: 이 PC 에서 확인한 사원 이름
        _cfg.BackupMode = NasMode ? "Nas" : "Staging";
        _cfg.BackupFolderName = pc.BackupFolderName.Trim();
        _cfg.BackupSubFolder = pc.BackupSubFolder.Trim();
        _cfg.NasPath = pc.NasPath;
        _cfg.NasSubFolder = pc.NasSubFolder.Trim();
        _cfg.VerifyAfterUpload = chkVerifyUpload.IsChecked == true;
        _cfg.NasMirrorDeletes = chkMirror.IsChecked == true;
        _cfg.SourceDrives = drives;
        // 전부 체크했으면 빈 배열(=전체)로 저장 → 나중에 분류가 추가돼도 자동 포함
        _cfg.EnabledCategories = cats.Length == _cfg.Categories.Count ? [] : cats;
        _cfg.AddDefenderExclusion = chkDefender.IsChecked == true;
        _cfg.UseHashOnMismatch = chkHash.IsChecked == true;
        _cfg.RememberUserDeletes = chkRemember.IsChecked == true;
        _cfg.ExtraItems = wpExtras.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        _cfg.DevItems = wpDev.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        _cfg.SmartRules = wpSmart.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        _cfg.DuplicateMode = (cbDup.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Report";
        _cfg.RunSteps = _stepChecks.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToArray();
        _cfg.AutoUploadAfterBackup = _cfg.RunSteps.Contains(StepKeys.Upload); // 이전 버전 호환용 값도 맞춰 둠
        _cfg.VerifyStepHash = chkVerifyStepHash.IsChecked == true;
        _cfg.ScheduleFrequency = (cbFreq.SelectedItem as ComboBoxItem)?.Tag as string ?? "Weekdays";
        _cfg.ScheduleWeekDay = (cbWeekDay.SelectedItem as ComboBoxItem)?.Tag as string ?? "FRI";
        _cfg.ScheduleMonthDay = (cbMonthDay.SelectedItem as ComboBoxItem)?.Tag is int md ? md : 1;
        _cfg.ScheduleTimes = txtTimes.Text.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
        return true;
    }

    // ───────────────────────── 실행 ─────────────────────────

    private void btnPreview_Click(object sender, RoutedEventArgs e) => StartSession(Job.Preview);
    private void btnStart_Click(object sender, RoutedEventArgs e) => StartSession(Job.Backup);

    private void btnUpload_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "1차 백업 폴더에서 정리하고 남은 파일만 NAS 사원 폴더로 업로드합니다.\n\n" +
                "· 백업 폴더에서 지운 파일은 '제외 목록'에 기록되어 다시 백업되지 않습니다.\n" +
                (chkMirror.IsChecked == true ? "· 이전에 올렸지만 지금은 지운 파일은 NAS 에서도 삭제됩니다.\n" : "") +
                "\n계속할까요?", "NAS 업로드", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StartSession(Job.Upload);
    }

    /// <summary>[검증]: 해시 비교(정확) / 빠른 검증(존재·크기) 선택 후 실행</summary>
    private void btnVerify_Click(object sender, RoutedEventArgs e)
    {
        var ans = MessageBox.Show(this,
            $"{(NasMode ? "NAS" : "1차")} 백업 파일이 원본과 같은지 검증합니다. (파일을 바꾸거나 지우지 않습니다)\n\n" +
            "[예]     해시 비교 — 내용까지 정확히 확인 (용량만큼 시간이 걸림)\n" +
            "[아니요] 빠른 검증 — 파일 존재·크기만 확인",
            "백업 검증", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (ans == MessageBoxResult.Cancel) return;
        StartSession(Job.Verify, verifyHash: ans == MessageBoxResult.Yes);
    }

    private void StartSession(Job job, bool verifyHash = true)
    {
        if (_running) return;
        var target = (cbTarget.SelectedItem as DriveItem)?.Drive;
        if (!NasMode && target is null) { MessageBox.Show(this, "1차 백업 드라이브를 선택하세요.", "확인"); return; }
        bool needSel = job is Job.Preview or Job.Backup && _stepChecks[StepKeys.Backup].IsChecked == true;
        if (!ApplyUiToConfig(requireSelection: needSel)) return;
        if ((NasMode || job == Job.Upload) && _cfg.ValidateNas() is { } nerr) { MessageBox.Show(this, nerr, "NAS 설정"); return; }
        bool usesSteps = job is Job.Preview or Job.Backup;
        if (usesSteps && _cfg.EffectiveSteps().Count == 0) { MessageBox.Show(this, "실행 단계를 하나 이상 체크하세요.", "확인"); return; }
        if (usesSteps && _cfg.EffectiveSteps().Contains(StepKeys.Upload) && !NasMode && _cfg.ValidateNas() is { } uerr)
        { MessageBox.Show(this, "⑤ NAS 업로드가 체크되어 있습니다.\n" + uerr + "\n\nNAS 에 올리지 않으려면 ⑤ 체크를 해제하세요.", "NAS 설정"); return; }
        ResetStepStatus(usesSteps);

        SetRunning(true);
        txtLog.Clear();
        _lastProgress = null;
        pb.IsIndeterminate = true;
        tbPhase.Text = job switch
        {
            Job.Verify => "검증 준비 중…", Job.Upload => "NAS 업로드 준비 중…",
            Job.Preview => "미리보기: 스캔 중…", _ => "백업: 스캔 중…",
        };
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var req = new SessionRequest
        {
            TargetRoot = target?.Name, DryRun = job == Job.Preview, DryRunListLimit = 300,
            Verify = job == Job.Verify, VerifyHash = verifyHash, UploadOnly = job == Job.Upload,
            OnStep = u => _stepUpdates.Enqueue(u),
        };
        var cfg = _cfg; // 실행 중에는 화면 잠금 → 같은 객체 사용해도 안전

        // LongRunning = 전용 스레드. 절전 방지 설정이 같은 스레드에서 켜지고 꺼지도록 보장
        Task.Factory.StartNew(() => BackupSession.Run(cfg, req, Log, p => _lastProgress = p, token),
                              token, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .ContinueWith(t => OnSessionFinished(t, job), TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void OnSessionFinished(Task<SessionOutcome> t, Job job)
    {
        FlushUi();
        SetRunning(false);
        pb.IsIndeterminate = false;
        _cfg.QuarantineEnabled = true; // NAS 모드에서 바꾼 실행용 값 원복

        var code = t.IsFaulted ? 1 : t.Result.ExitCode;
        if (t.IsFaulted) Log($"[오류] {t.Exception?.GetBaseException().Message}");

        if (job == Job.Verify && !t.IsFaulted && t.Result.Verify is { } v && code is 0 or 1)
        {
            pb.Value = pb.Maximum;
            tbPhase.Text = v.Problems == 0 ? "✔ 검증 완료: 문제 없음" : $"⚠ 검증 완료: 문제 {v.Problems:N0}건 — 보고서 확인";
            var open = MessageBox.Show(this,
                $"전체 {v.Total:N0}건\n일치 {v.Matched:N0}\n정상사유(원본 변경·삭제, 사원 정리) {v.NormalChanges:N0}\n" +
                $"문제 {v.Problems:N0}\n참고 {v.Infos:N0}\n\n보고서를 여시겠습니까?\n{v.ReportPath}",
                "검증 결과", MessageBoxButton.YesNo,
                v.Problems == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            if (open == MessageBoxResult.Yes && v.ReportPath is not null) OpenPath(v.ReportPath);
        }
        else
        {
            var up = t.IsFaulted ? null : t.Result.Upload;
            tbPhase.Text = code switch
            {
                0 when job == Job.Preview => $"미리보기 완료: 복사 예정 {t.Result.Plan?.Items.Count ?? 0:N0}건 ({Fmt.Bytes(t.Result.Plan?.TotalBytes ?? 0)})",
                0 when job == Job.Upload && up is not null => $"✔ NAS 업로드 완료: 업로드 {up.Uploaded:N0} / 이미 있음 {up.AlreadyThere:N0} / NAS 삭제 반영 {up.NasDeleted:N0}",
                0 => "✔ 완료",
                1 => "완료(일부 실패·잠김) — 로그를 확인하세요",
                2 => "저장 위치(백업 드라이브·NAS)를 찾지 못했습니다 — 로그 안내를 확인하세요",
                3 => "쓰기 불가·공간 부족·설정 오류 — 로그를 확인하세요",
                4 => "사용자가 중지했습니다 (다시 실행하면 이어서 진행)",
                5 => "다른 백업·업로드가 실행 중입니다 (예약 실행 등) — 끝난 뒤 다시 실행하세요",
                _ => $"종료 코드 {code}",
            };
            if (job != Job.Preview && code is 0 or 1) pb.Value = pb.Maximum;
            if (code == 2 && (NasMode || job == Job.Upload)) OfferLinkedConnections();

            // (v2.1.0) PC 점검에서 '위험'이 나왔으면 알림
            if (!t.IsFaulted && t.Result.Health is { Level: HealthLevel.위험 } h &&
                MessageBox.Show(this, "PC 상태 점검 결과 '위험'입니다.\n\n" + string.Join("\n", h.Findings.Where(f => f.Level == HealthLevel.위험).Select(f => "· " + f.Text)) +
                                      "\n\n보고서를 열까요?", "PC 상태 점검", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes &&
                t.Result.HealthHtml is not null)
                OpenPath(t.Result.HealthHtml);
            // (v2.1.0) 사원 정리 학습: 여러 번 정리한 폴더를 앞으로 뺄지 제안
            if (job == Job.Backup && code is 0 or 1) SuggestFolderExclusions();
        }

        if (_closeAfterStop) Close();
    }

    /// <summary>(v2.1.0) 지능형 백업 규칙 체크박스 + 중복 처리 방식</summary>
    private void BuildSmartChecks()
    {
        wpSmart.Children.Clear();
        var on = new HashSet<string>(_cfg.SmartRules ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var (key, label, tip) in SmartFilter.All)
            wpSmart.Children.Add(new CheckBox { Content = label, Tag = key, ToolTip = tip, IsChecked = on.Contains(key), Margin = new Thickness(0, 3, 14, 3) });
        SelectByTag(cbDup, _cfg.DuplicateMode ?? "Report", 0);
    }

    /// <summary>[PC 점검] (v2.1.0): 디스크·용량·속도·기록 점검 → 결과 요약, 보고서 열기</summary>
    private void btnHealth_Click(object sender, RoutedEventArgs e)
    {
        var cfg = _cfg;
        var target = (cbTarget.SelectedItem as DriveItem)?.Drive?.Name;
        HealthReport? rep = null; string? html = null;
        RunTool("PC 상태 점검 중… (1분 정도 걸릴 수 있음)", ct =>
        {
            rep = ToolSessions.CheckHealth(cfg, target, true, Log, ct, out html);
            return 0;
        }, code =>
        {
            if (rep is null) return;
            tbPhase.Text = $"PC 상태 점검: {rep.Level}";
            var top = rep.Findings.Take(8).Select(f => $"[{f.Level}] {f.Text}").ToList();
            var msg = $"판정: {rep.Level}\n\n" + (top.Count > 0 ? string.Join("\n", top) : "문제를 찾지 못했습니다.") +
                      (rep.Changes.Count > 1 ? "\n\n지난 점검과 비교:\n" + string.Join("\n", rep.Changes.Take(6)) : "") +
                      (rep.Limited ? "\n\n(온도·마모도는 관리자 권한에서만 보입니다)" : "") +
                      (html is not null ? "\n\n자세한 보고서를 열까요?" : "");
            if (MessageBox.Show(this, msg, "PC 상태 점검", html is not null ? MessageBoxButton.YesNo : MessageBoxButton.OK,
                    rep.Level == HealthLevel.정상 ? MessageBoxImage.Information : MessageBoxImage.Warning) == MessageBoxResult.Yes && html is not null)
                OpenPath(html);
        });
    }

    /// <summary>
    /// (v2.1.0) 사원 정리 학습: 백업 폴더에서 사원이 같은 원본 폴더의 파일을 여러 번 지웠으면 그 폴더를 앞으로 뺄지 묻기.
    /// 고른 폴더 → ExcludedFolders, 고르지 않은 폴더 → IgnoredFolderSuggestions (다시 묻지 않음)
    /// </summary>
    private void SuggestFolderExclusions()
    {
        var root = LocalBackupRoot();
        if (root is null || !Directory.Exists(root)) return;
        List<(string Folder, int Count)> list;
        try
        {
            list = new UserExclusions(root).SuggestFolders(_cfg.SuggestExcludeAfter,
                       (_cfg.ExcludedFolders ?? []).Concat(_cfg.IgnoredFolderSuggestions ?? [])).Take(15).ToList();
        }
        catch { return; }
        if (list.Count == 0) return;
        var w = new FolderSuggestWindow(list) { Owner = this };
        if (w.ShowDialog() != true) return;
        _cfg.ExcludedFolders = (_cfg.ExcludedFolders ?? []).Concat(w.Chosen).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _cfg.IgnoredFolderSuggestions = (_cfg.IgnoredFolderSuggestions ?? []).Concat(w.Declined).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        try { _cfg.Save(AppPaths.ConfigPath); Log($"제외 폴더 {w.Chosen.Count}곳 추가 (설정 ExcludedFolders, 되돌리려면 설정 파일에서 지우기)"); }
        catch (Exception ex) { Log($"[주의] 설정 저장 실패: {ex.Message}"); }
    }

    private void btnStop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        btnStop.IsEnabled = false;
        tbPhase.Text = "중지하는 중… (Defender 예외 제거·기록 저장)";
    }

    /// <summary>실행 중에는 설정 변경 버튼을 잠금</summary>
    private void SetRunning(bool running)
    {
        _running = running;
        foreach (var c in new UIElement[] { btnPreview, btnStart, btnVerify, btnSave, btnSchedule, btnUnschedule,
                                            cbTarget, wpDrives, wpCategories, chkDefender, chkHash, chkRemember,
                                            txtFolder, txtSubFolder, txtEmployee, txtNas, txtNasSub, rbNas, rbStaging,
                                            chkVerifyUpload, chkMirror, wpExtras, btnScan, btnRestore, btnHandover,
                                            wpSteps, wpDev, chkVerifyStepHash, btnDevRestore, btnNewPc, wpSmart, cbDup, btnHealth })
            c.IsEnabled = !running;
        btnStop.IsEnabled = running;
        if (running) { btnUpload.IsEnabled = false; btnOpenFolder.IsEnabled = false; }
        else UpdateModeUi();
    }

    // ───────────────────────── NAS ─────────────────────────

    private void btnNasBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "NAS 의 백업 폴더를 선택하세요 (사원 폴더의 상위 폴더)" };
        if (Directory.Exists(txtNas.Text)) dlg.InitialDirectory = txtNas.Text;
        if (dlg.ShowDialog(this) == true) txtNas.Text = dlg.FolderName;
    }

    /// <summary>[연결 확인]: NAS 경로 접속 + 사원 폴더 쓰기 점검</summary>
    private void btnNasCheck_Click(object sender, RoutedEventArgs e)
    {
        var pc = PreviewCfg();
        var err = pc.ValidateNas();
        if (err is not null) { MessageBox.Show(this, err, "NAS 연결 확인"); return; }
        bool admin = SystemGuard.IsAdministrator();
        if (!NasSync.IsReachable(pc.NasPath, admin, out var msg))
        {
            Log(msg);
            MessageBox.Show(this, msg, "NAS 연결 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
            OfferLinkedConnections();
            return;
        }
        var root = pc.ResolveNasRoot();
        if (SystemGuard.CanWrite(root, out var werr))
        {
            Log($"NAS 연결 확인 완료: {root} (읽기·쓰기 가능)");
            MessageBox.Show(this, $"연결 확인 완료\n{root}\n읽기·쓰기 가능", "NAS 연결 확인");
        }
        else
        {
            Log($"[오류] NAS 폴더에 쓸 수 없습니다: {werr}");
            MessageBox.Show(this, $"NAS 에 접속은 되지만 쓸 수 없습니다.\n{werr}\n공유 폴더 쓰기 권한·남은 용량을 확인하세요.", "NAS 연결 확인");
        }
    }

    /// <summary>
    /// 관리자 권한 때문에 Z: 같은 네트워크 드라이브가 안 보일 때, Microsoft 권장 레지스트리 설정을 제안.
    /// (드라이브 문자를 쓰는 경우에만, 이미 켜져 있으면 묻지 않음)
    /// </summary>
    private void OfferLinkedConnections()
    {
        var nas = txtNas.Text.Trim();
        if (!(nas.Length >= 2 && nas[1] == ':') || !SystemGuard.IsAdministrator() || SystemGuard.IsLinkedConnectionsEnabled()) return;
        var ans = MessageBox.Show(this,
            $"탐색기에서는 {nas[..2]} 드라이브가 보이는데 이 프로그램에서만 안 보인다면,\n" +
            "관리자 권한 프로그램에 네트워크 드라이브가 공유되지 않는 Windows 특성 때문입니다.\n\n" +
            "[예] Windows 설정(EnableLinkedConnections)을 켭니다. PC 재시작 후 적용됩니다.\n" +
            "[아니요] 대신 NAS 경로를 \\\\NAS주소\\공유폴더 형식(UNC)으로 입력하세요.",
            "네트워크 드라이브 표시", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ans == MessageBoxResult.Yes) SystemGuard.EnableLinkedConnections(Log);
    }

    // ───────────────────────── 기타 버튼 ─────────────────────────

    private void btnRefresh_Click(object sender, RoutedEventArgs e) { _existingCache.Clear(); RefreshDrives(); }

    private void btnInit_Click(object sender, RoutedEventArgs e)
    {
        var target = (cbTarget.SelectedItem as DriveItem)?.Drive;
        if (target is null) { MessageBox.Show(this, "등록할 드라이브를 목록에서 고르세요.", "확인"); return; }
        if (MessageBox.Show(this, $"{target.Name} 를 백업 드라이브로 등록할까요?\n(루트에 숨김 식별 파일 {_cfg.TargetIdFileName} 생성)",
                            "백업 드라이브 등록", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { TargetLocator.InitTarget(target.Name, _cfg, Log); RefreshDrives(); }
        catch (Exception ex) { Log($"[오류] 등록 실패: {ex.Message}"); }
    }

    /// <summary>[찾아보기]: 고른 폴더의 드라이브를 선택하고, 루트 기준 상대경로를 저장 폴더 칸에 넣음</summary>
    private void btnBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "1차 백업을 저장할 폴더를 선택하세요" };
        var current = (cbTarget.SelectedItem as DriveItem)?.Drive;
        if (current is not null)
        {
            var (baseDir, _) = new BackupConfig { BackupFolderName = txtFolder.Text }.ResolvePaths(current.RootDirectory.FullName);
            dlg.InitialDirectory = Directory.Exists(baseDir) ? baseDir : current.RootDirectory.FullName;
        }
        if (dlg.ShowDialog(this) != true) return;

        var folder = Path.GetFullPath(dlg.FolderName);
        var root = Path.GetPathRoot(folder) ?? "";
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
        if (string.Equals(root, sysRoot, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, $"시스템 드라이브({sysRoot})에는 백업할 수 없습니다.\nUSB나 외장하드의 폴더를 선택하세요.", "저장 위치");
            return;
        }
        var item = (cbTarget.ItemsSource as IEnumerable<DriveItem>)?
            .FirstOrDefault(i => string.Equals(i.Drive.Name, root, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            MessageBox.Show(this, $"{root} 드라이브는 1차 백업 드라이브로 쓸 수 없습니다.\nNAS 라면 '3. NAS' 칸에 입력하세요.", "저장 위치");
            return;
        }
        cbTarget.SelectedItem = item;
        var rel = Path.GetRelativePath(root, folder);
        txtFolder.Text = rel == "." ? "" : rel;
    }

    /// <summary>[백업 폴더 열기]: 사원이 불필요한 파일을 정리할 수 있도록 탐색기로 열기</summary>
    private void btnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        var pc = PreviewCfg();
        string? path = null;
        if (NasMode) { if (pc.ValidateNas() is null) path = pc.ResolveNasRoot(); }
        else if ((cbTarget.SelectedItem as DriveItem)?.Drive is { } d) path = pc.ResolvePaths(d.RootDirectory.FullName).BackupRoot;
        if (path is null || !Directory.Exists(path)) { MessageBox.Show(this, "아직 백업 폴더가 없습니다. 먼저 백업을 실행하세요.", "백업 폴더"); return; }
        OpenPath(path);
        Log($"백업 폴더 열기: {path}  — 필요 없는 파일을 지운 뒤 [NAS 업로드]를 누르세요. 지운 파일은 다시 백업되지 않습니다.");
    }

    private void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { Log($"열기 실패: {ex.Message}"); }
    }

    private void btnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyUiToConfig(requireSelection: false)) return;
        try { _cfg.Save(AppPaths.ConfigPath); Log($"설정 저장: {AppPaths.ConfigPath}"); }
        catch (Exception ex) { Log($"[오류] 설정 저장 실패(USB 쓰기 금지 여부 확인): {ex.Message}"); }

        // 예약이 등록돼 있으면(로컬 사본 존재) 예약 실행용 설정도 함께 갱신 → 예약이 옛 설정으로 도는 문제 방지
        var localCfg = Path.Combine(ScheduleHelper.LocalDir, "backup.config.json");
        if (File.Exists(localCfg) && !string.Equals(Path.GetFullPath(localCfg), Path.GetFullPath(AppPaths.ConfigPath), StringComparison.OrdinalIgnoreCase))
        {
            try { _cfg.Save(localCfg); Log($"예약 실행용 설정도 갱신: {localCfg}"); }
            catch (Exception ex) { Log($"[주의] 예약 실행용 설정 갱신 실패: {ex.Message}"); }
        }
    }

    private async void btnSchedule_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyUiToConfig()) return;
        if (_cfg.ScheduleTimes.Length == 0) { MessageBox.Show(this, "예약 시각을 입력하세요. (예: 12:10, 17:50)", "예약 등록"); return; }

        // Staging 모드: 예약 실행 때 드라이브 문자 대신 식별 파일/라벨로 찾으므로 미등록 드라이브면 등록 권유
        var target = (cbTarget.SelectedItem as DriveItem)?.Drive;
        if (!NasMode && target is not null && !TargetLocator.HasIdFile(target, _cfg) &&
            !string.Equals(SafeLabel(target), _cfg.TargetVolumeLabel, StringComparison.OrdinalIgnoreCase))
        {
            var ans = MessageBox.Show(this,
                $"{target.Name} 는 아직 백업 드라이브로 등록되지 않아 예약 실행 때 자동으로 찾을 수 없습니다.\n지금 등록할까요?",
                "예약 등록", MessageBoxButton.YesNoCancel);
            if (ans == MessageBoxResult.Cancel) return;
            if (ans == MessageBoxResult.Yes)
            {
                try { TargetLocator.InitTarget(target.Name, _cfg, Log); UpdatePathPreview(); }
                catch (Exception ex) { Log($"[오류] 등록 실패: {ex.Message}"); }
            }
        }

        // 예약 실행도 '실행 단계' 체크 그대로 (v1.6.0)
        var stepSet = _cfg.EffectiveSteps();
        if (stepSet.Count == 0) { MessageBox.Show(this, "실행 단계를 하나 이상 체크하세요.", "예약 등록"); return; }
        string what = string.Join(" → ", StepKeys.All.Where(a => stepSet.Contains(a.Key)).Select(a => a.Label)) + (NasMode ? " (NAS 직접 백업 모드)" : "");
        if (MessageBox.Show(this,
                $"{ScheduleHelper.Describe(_cfg)} 에 '{what}'을 예약할까요?\n\n" +
                $"· 이 프로그램과 설정이 {ScheduleHelper.LocalDir} 에 복사되어 예약 실행됩니다.\n" +
                "· 예약 시각에 저장 위치(USB·NAS)가 연결되어 있어야 하며, 없으면 조용히 건너뜁니다.\n" +
                "· 기존 UsbBackup 예약은 지우고 새로 등록합니다.",
                "예약 등록", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;

        btnSchedule.IsEnabled = false;
        try
        {
            try { _cfg.Save(AppPaths.ConfigPath); } catch { /* 읽기 전용 USB 여도 예약은 진행 */ }
            var cfgSnapshot = _cfg;
            bool ok = await Task.Run(() =>
            {
                var r = ScheduleHelper.Register(cfgSnapshot, Log);
                cfgSnapshot.Save(Path.Combine(ScheduleHelper.LocalDir, "backup.config.json"));
                return r;
            });
            MessageBox.Show(this, ok ? "예약 등록 완료" : "일부 예약 등록 실패 — 로그를 확인하세요.", "예약 등록");
        }
        catch (Exception ex) { Log($"[오류] 예약 등록 실패: {ex.Message}"); }
        finally { btnSchedule.IsEnabled = true; }
    }

    private void btnUnschedule_Click(object sender, RoutedEventArgs e)
    {
        try { ScheduleHelper.Unregister(Log); }
        catch (Exception ex) { Log($"[오류] 예약 해제 실패: {ex.Message}"); }
    }

    /// <summary>실행 중 창을 닫으면 → 중지 후 정리(Defender 예외 제거)가 끝나면 닫힘</summary>
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_running) return;
        e.Cancel = true;
        if (MessageBox.Show(this, "작업이 진행 중입니다. 중지하고 종료할까요?", "종료",
                            MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _closeAfterStop = true;
        btnStop_Click(this, new RoutedEventArgs());
    }

    // ───────────────────────── 화면 갱신 ─────────────────────────

    /// <summary>어느 스레드에서든 호출 가능한 로그 함수 (큐에 넣기만 함)</summary>
    private void Log(string msg) => _logQueue.Enqueue($"[{DateTime.Now:HH:mm:ss}] {msg}");

    /// <summary>타이머(200ms)마다 쌓인 로그와 최신 진행 상황을 한 번에 화면에 반영</summary>
    private void FlushUi()
    {
        if (!_logQueue.IsEmpty)
        {
            var sb = new System.Text.StringBuilder();
            while (_logQueue.TryDequeue(out var line)) sb.AppendLine(line);
            txtLog.AppendText(sb.ToString());
            if (txtLog.Text.Length > 400_000) txtLog.Text = txtLog.Text[^200_000..]; // 전체 로그는 파일에 있음
            txtLog.ScrollToEnd();
        }

        while (_stepUpdates.TryDequeue(out var su)) ShowStep(su.Key, su.State, su.Note);

        var p = _lastProgress;
        if (p is null || !_running) return;
        if (p.Phase == "스캔")
        {
            pb.IsIndeterminate = true;
            tbCurrent.Text = p.Message;
        }
        else
        {
            pb.IsIndeterminate = false;
            pb.Maximum = Math.Max(p.Total, 1);
            pb.Value = p.Done;
            tbPhase.Text = $"{p.Phase} 중 {p.Done:N0} / {p.Total:N0} ({p.Done * 100 / Math.Max(p.Total, 1)}%)";
            tbCurrent.Text = p.Message;
        }
        // 단계별로 같은 필드를 다른 의미로 사용 (SessionProgress 주석 참고)
        tbCounts.Text = p.Phase switch
        {
            var ph when ph.StartsWith("검증") => $"일치 {p.Copied:N0} / 정상사유 {p.Updated:N0} / 참고 {p.Skipped:N0} / 문제 {p.Failed:N0}",
            var ph when ph.StartsWith("업로드") => $"업로드 {p.Copied:N0} / NAS 삭제 반영 {p.Updated:N0} / 이미 있음 {p.Skipped:N0} / 실패 {p.Failed:N0}",
            var ph when ph.StartsWith("복원") => $"복원 {p.Copied:N0} / 이미 있어 건너뜀 {p.Skipped:N0} / 실패·백업없음 {p.Failed:N0}",
            var ph when ph.StartsWith("인수인계") => $"보낸 파일 {p.Done:N0} / {p.Total:N0}",
            _ => $"신규 {p.Copied:N0} / 변경 {p.Updated:N0} / 건너뜀 {p.Skipped:N0} / 실패·잠김 {p.Failed:N0}",
        };
    }
    // ───────────────────────── v1.5.0 도구 ─────────────────────────

    /// <summary>1차 백업 폴더 경로 (선택된 드라이브 기준, 폴더가 있을 때만)</summary>
    private string? LocalBackupRoot()
    {
        if ((cbTarget.SelectedItem as DriveItem)?.Drive is not { } d) return null;
        var root = PreviewCfg().ResolvePaths(d.RootDirectory.FullName).BackupRoot;
        return Directory.Exists(root) ? root : null;
    }

    /// <summary>NAS 사원 폴더 경로 (설정이 맞고 폴더가 있을 때만)</summary>
    private string? NasBackupRoot()
    {
        var pc = PreviewCfg();
        if (pc.ValidateNas() is not null) return null;
        try { var r = pc.ResolveNasRoot(); return Directory.Exists(r) ? r : null; } catch { return null; }
    }

    /// <summary>(v1.8.0) 1차 백업 드라이브의 PC 폴더 검색 시작 위치 (예: F:\\PC_Backup). 이 PC 이름 폴더가 없어도 됨</summary>
    private string? LocalSearchRoot()
    {
        if ((cbTarget.SelectedItem as DriveItem)?.Drive is not { } d) return null;
        try { var r = BackupSets.LocalSearchRoot(PreviewCfg(), d.RootDirectory.FullName); return Directory.Exists(r) ? r : null; } catch { return null; }
    }

    /// <summary>(v1.8.0) NAS 의 PC 폴더 검색 시작 위치 (예: Z:\\VOL1\\DATA\\홍길동)</summary>
    private string? NasSearchRoot()
    {
        var pc = PreviewCfg();
        if (pc.ValidateNas() is not null) return null;
        try { var r = BackupSets.NasSearchRoot(pc); return Directory.Exists(r) ? r : null; } catch { return null; }
    }

    /// <summary>도구 작업을 전용 스레드에서 실행 (진행 표시·로그·중지 버튼은 백업과 같은 방식)</summary>
    private void RunTool(string startText, Func<CancellationToken, int> work, Action<int>? finished = null)
    {
        if (_running) return;
        SetRunning(true);
        txtLog.Clear();
        _lastProgress = null;
        pb.IsIndeterminate = true;
        tbPhase.Text = startText;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        Task.Factory.StartNew(() => work(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default)
            .ContinueWith(t =>
            {
                FlushUi();
                SetRunning(false);
                pb.IsIndeterminate = false;
                var code = t.IsFaulted ? 1 : t.Result;
                if (t.IsFaulted) Log($"[오류] {t.Exception?.GetBaseException().Message}");
                if (code is 0 or 1) pb.Value = pb.Maximum;
                tbPhase.Text = code switch
                {
                    0 => "✔ 완료", 1 => "완료(일부 실패) — 로그를 확인하세요", 2 => "백업 기록·폴더를 찾지 못했습니다",
                    3 => "설정 오류 — 로그를 확인하세요", 4 => "사용자가 중지했습니다",
                    5 => "다른 작업이 실행 중입니다 — 끝난 뒤 다시 실행하세요", _ => $"종료 코드 {code}",
                };
                finished?.Invoke(code);
                if (_closeAfterStop) Close();
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>[제외 파일 점검]: 분류 밖 파일 용량 순위 → 결과 창에서 분류 추가</summary>
    private void btnScan_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyUiToConfig(requireSelection: false)) return;
        var cfg = _cfg;
        var target = (cbTarget.SelectedItem as DriveItem)?.Drive?.Name;
        UncoveredReport? rep = null; string? csv = null;
        RunTool("제외 파일 점검 중… (읽기 전용)", ct =>
        {
            rep = ToolSessions.ScanUncovered(cfg, target, Log, ct, out csv);
            return rep is null ? 2 : 0;
        }, code =>
        {
            if (code != 0 || rep is null) return;
            var w = new UncoveredWindow(_cfg, rep, csv) { Owner = this };
            w.ShowDialog();
            if (w.Changed)
            {
                BuildCategoryChecks();
                try { _cfg.Save(AppPaths.ConfigPath); Log("분류 변경을 설정에 저장했습니다. 다음 백업부터 포함됩니다."); }
                catch (Exception ex) { Log($"[주의] 설정 저장 실패: {ex.Message} — [설정 저장]을 다시 눌러 주세요."); }
            }
        });
    }

    /// <summary>[복원…]: 복원 창에서 고른 값으로 실행</summary>
    private void btnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyUiToConfig(requireSelection: false)) return;
        var w = new RestoreWindow(_cfg, LocalBackupRoot(), NasBackupRoot(), LocalSearchRoot(), NasSearchRoot()) { Owner = this };
        if (w.ShowDialog() != true || w.Choice is null) return;
        var opts = w.Choice.Options;
        var retries = _cfg.CopyRetries;
        var o = new RestoreOptions
        {
            BackupRoot = opts.BackupRoot, TargetFolder = opts.TargetFolder, DryRun = opts.DryRun, Categories = opts.Categories,
            From = opts.From, To = opts.To, IncludeExtras = opts.IncludeExtras, Retries = retries, UserMap = opts.UserMap,
        };
        RestoreResult? res = null;
        RunTool(o.DryRun ? "복원 미리보기 중…" : "복원 중…", ct => ToolSessions.Restore(o, Log, p => _lastProgress = p, ct, out res),
            code =>
            {
                if (res?.ReportPath is null) return;
                if (MessageBox.Show(this,
                        $"{(o.DryRun ? "복원 예정" : "복원")} {res.Restored:N0}건 / 이미 있어 건너뜀 {res.SkippedExists:N0} / " +
                        $"백업 없음 {res.MissingBackup:N0} / 실패 {res.Failed:N0}\n\n결과 보고서를 열까요?",
                        "복원 결과", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    OpenPath(res.ReportPath);
                if (!o.DryRun && o.TargetFolder is not null && Directory.Exists(o.TargetFolder)) OpenPath(o.TargetFolder);
            });
    }

    /// <summary>[인수인계…]: NAS 사원 폴더 → NAS\인수인계\자리명 복사</summary>
    private void btnHandover_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyUiToConfig(requireSelection: false)) return;
        if (_cfg.ValidateNas() is { } nerr) { MessageBox.Show(this, "인수인계 폴더는 NAS 에 만듭니다.\n" + nerr, "인수인계"); return; }
        var nas = NasBackupRoot(); var local = LocalBackupRoot();
        if (nas is null && local is null) { MessageBox.Show(this, "보낼 백업 폴더(NAS 사원 폴더 또는 1차 백업)가 없습니다.", "인수인계"); return; }
        var w = new HandoverWindow(_cfg, nas, local) { Owner = this };
        if (w.ShowDialog() != true || w.Choice is null) return;
        var c = w.Choice; var cfg = _cfg;
        RunTool("인수인계 폴더로 복사 중…", ct => ToolSessions.Handover(cfg, c.SourceRoot, c.Seat, c.Items, Log, p => _lastProgress = p, ct, out _),
            code => { var d = Handover.DestRootFor(cfg, c.Seat); if (code is 0 or 1 && Directory.Exists(d)) OpenPath(d); });
    }
    // ───────────────────────── v1.6.0 실행 단계 · 개발자 환경 ─────────────────────────

    private readonly Dictionary<string, CheckBox> _stepChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextBlock> _stepLabels = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentQueue<StepUpdate> _stepUpdates = new();

    /// <summary>실행 단계 체크박스 + 상태 표시 생성 (설정의 RunSteps, 없으면 이전 버전 동작으로)</summary>
    private void BuildStepChecks()
    {
        wpSteps.Children.Clear(); _stepChecks.Clear(); _stepLabels.Clear();
        var on = _cfg.EffectiveSteps();
        foreach (var (key, label, tip) in StepKeys.All)
        {
            var cb = new CheckBox { Content = label, Tag = key, ToolTip = tip, IsChecked = on.Contains(key), Margin = new Thickness(0, 3, 4, 3) };
            var st = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0), MinWidth = 40 };
            cb.Checked += (_, _) => ShowStep(key, StepState.대기, "");
            cb.Unchecked += (_, _) => ShowStep(key, StepState.건너뜀, "체크 안 함");
            _stepChecks[key] = cb; _stepLabels[key] = st;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(cb); row.Children.Add(st);
            wpSteps.Children.Add(row);
            ShowStep(key, on.Contains(key) ? StepState.대기 : StepState.건너뜀, on.Contains(key) ? "" : "체크 안 함");
        }
    }

    /// <summary>실행 전 상태 초기화: 체크된 단계 = 대기, 아니면 건너뜀. 단계와 무관한 작업(업로드·검증 버튼)이면 표시만 비움</summary>
    private void ResetStepStatus(bool usesSteps)
    {
        foreach (var (key, cb) in _stepChecks)
        {
            if (!usesSteps) { _stepLabels[key].Text = ""; continue; }
            ShowStep(key, cb.IsChecked == true ? StepState.대기 : StepState.건너뜀, cb.IsChecked == true ? "" : "체크 안 함");
        }
    }

    /// <summary>단계 상태 표시 (색: 대기 회색 / 진행 파랑 / 완료 초록 / 건너뜀 회색 / 실패 빨강)</summary>
    private void ShowStep(string key, StepState st, string note)
    {
        if (!_stepLabels.TryGetValue(key, out var tb)) return;
        tb.Text = st switch { StepState.진행 => "▶ 진행", StepState.완료 => "✔ 완료", StepState.실패 => "✖ 실패", StepState.건너뜀 => "– 건너뜀", _ => "· 대기" };
        tb.Foreground = st switch
        {
            StepState.진행 => System.Windows.Media.Brushes.RoyalBlue,
            StepState.완료 => System.Windows.Media.Brushes.ForestGreen,
            StepState.실패 => System.Windows.Media.Brushes.Firebrick,
            _ => System.Windows.Media.Brushes.Gray,
        };
        tb.FontWeight = st == StepState.진행 ? FontWeights.Bold : FontWeights.Normal;
        tb.ToolTip = note.Length > 0 ? note : null;
    }

    /// <summary>개발자 환경 체크박스 (비밀 항목 .ssh·.env 는 켤 때 경고·확인)</summary>
    private void BuildDevChecks()
    {
        wpDev.Children.Clear();
        var on = new HashSet<string>(_cfg.DevItems, StringComparer.OrdinalIgnoreCase);
        void UpdateWarn() => tbDevWarn.Visibility = wpDev.Children.OfType<CheckBox>()
            .Any(c => c.IsChecked == true && DevEnvBackup.Find((string)c.Tag)!.Sensitive) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in DevEnvBackup.All)
        {
            var cb = new CheckBox { Content = d.Label, Tag = d.Key, ToolTip = d.Tip, IsChecked = on.Contains(d.Key) };
            if (d.Sensitive)
            {
                cb.Foreground = System.Windows.Media.Brushes.Firebrick;
                cb.Checked += (_, _) =>
                {
                    if (!_loading && MessageBox.Show(this,
                            $"{d.Label}\n\n{d.Tip}\n\n· 원문 그대로 USB 에 저장됩니다(비밀값을 가리지 않음).\n" +
                            "· 이 프로그램은 이 항목을 NAS 업로드·NAS 직접 모드·인수인계에서 항상 뺍니다.\n\n켤까요?",
                            "비밀 항목 주의", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                        cb.IsChecked = false;
                    UpdateWarn();
                };
                cb.Unchecked += (_, _) => UpdateWarn();
            }
            wpDev.Children.Add(cb);
        }
        UpdateWarn();
    }
    /// <summary>
    /// [새 PC 복원…] (v1.9.0): 백업된 사용자 목록 → 1단계(PC 이름·계정, 관리자·선택) 또는 2단계(복원)
    /// </summary>
    private void btnNewPc_Click(object sender, RoutedEventArgs e)
    {
        var w = new NewPcWindow(LocalSearchRoot(), NasSearchRoot(), SystemGuard.IsAdministrator(), SystemGuard.GetAccountType()) { Owner = this };
        if (w.ShowDialog() != true || w.Choice is not { } c) return;

        // (v2.0.0) 자동 복원: PC 이름·계정 되살리기 → 바로 복원 또는 로그인 후 자동 이어하기
        if (c.Auto is { } plan) { RunAutoRestore(c, plan); return; }

        if (c.IsSetup)
        {
            PcSetupResult? res = null;
            var pw = c.Password;
            RunTool(c.DryRun ? "1단계 미리보기…" : "1단계: 시스템 설정 중…",
                ct => ToolSessions.SetupPc(c.Identity, c.Set.Path, c.Setup!, pw, Log, out res),
                code =>
                {
                    if (c.DryRun || res is null || res.Done == 0) return;
                    var next = c.Setup!.CreateUser
                        ? $"재부팅 후 '{c.Identity.UserName}' 계정으로 로그인(임시 비밀번호 → 새 비밀번호 설정)하고, USB 에서 프로그램을 다시 실행해 [새 PC 복원…] 2단계를 하세요."
                        : "재부팅 후 USB 에서 프로그램을 다시 실행해 [새 PC 복원…] 2단계를 하세요.";
                    if (MessageBox.Show(this, $"완료 {res.Done} / 실패 {res.Failed}\n\n{next}\n\n지금 재부팅할까요? (열린 문서를 먼저 저장하세요)",
                            "1단계 완료", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", "/r /t 15 /c \"UsbBackup 새 PC 복원: 15초 뒤 재부팅 (취소: shutdown /a)\"") { UseShellExecute = false, CreateNoWindow = true }); }
                        catch (Exception ex) { Log($"[오류] 재부팅 명령 실패: {ex.Message}"); }
                    }
                });
            return;
        }

        if (!c.RestoreFiles) { if (c.OpenDevRestore) OpenDevRestoreFor(c); return; }
        RestoreResult? rr = null;
        var retries = _cfg.CopyRetries;
        RunTool(c.DryRun ? "2단계 미리보기…" : "2단계: 복원 중…", ct =>
        {
            // 백업 사용자 폴더(pc_identity.json 우선) → 지금 사용자 폴더
            var map = ToolSessions.ResolveUserMap("auto", () => UserPathMap.DetectFor(c.Set.Path, dev: false), UserDirs.Current().Profile, Log);
            var o = new RestoreOptions { BackupRoot = c.Set.Path, DryRun = c.DryRun, Retries = retries, UserMap = map };
            return ToolSessions.Restore(o, Log, p => _lastProgress = p, ct, out rr);
        },
        code =>
        {
            if (rr is not null)
                MessageBox.Show(this, $"{(c.DryRun ? "복원 예정" : "복원")} {rr.Restored:N0} (사용자 경로 바꿈 {rr.Remapped:N0}) / 이미 있어 건너뜀 {rr.SkippedExists:N0} / 실패 {rr.Failed:N0}" +
                                      (rr.ReportPath is not null ? $"\n\n보고서: {rr.ReportPath}" : ""), c.DryRun ? "2단계 미리보기" : "2단계 결과");
            if (c.OpenDevRestore && !c.DryRun) OpenDevRestoreFor(c);
        });
    }

    /// <summary>재부팅 묻기 (15초 뒤, 취소: shutdown /a)</summary>
    private void AskReboot(string title, string text)
    {
        if (MessageBox.Show(this, $"{text}\n\n지금 재부팅할까요? (열린 문서를 먼저 저장하세요)", title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("shutdown.exe", "/r /t 15 /c \"UsbBackup 새 PC 복원: 15초 뒤 재부팅 (취소: shutdown /a)\"") { UseShellExecute = false, CreateNoWindow = true }); }
        catch (Exception ex) { Log($"[오류] 재부팅 명령 실패: {ex.Message}"); }
    }

    /// <summary>
    /// (v2.0.0) 새 PC 자동 복원 실행.
    ///   ① PC 이름 바꾸기 / 계정 이름 바꾸기 / 새 계정 만들기 (필요한 것만, 실패하면 거기서 멈춤)
    ///   ② 지금 바로 복원 (같은 계정·이름 바꾼 계정·되살릴 수 없는 계정) 또는 자동 이어하기 등록 (새 계정)
    ///   ③ 재부팅 묻기
    /// </summary>
    private void RunAutoRestore(NewPcChoice c, AutoRestorePlan plan)
    {
        var id = c.Identity;
        var pw = c.Password;
        var retries = _cfg.CopyRetries;
        RestoreResult? rr = null; DevRestoreResult? dr = null; PcSetupResult? sr = null;
        bool resumed = false;
        RunTool(c.DryRun ? "자동 복원 미리보기…" : "자동 복원 중…", ct =>
        {
            Log($"새 PC 자동 복원{(c.DryRun ? " 미리보기" : "")}: {id.Summary}");
            foreach (var line in plan.Describe(c.AutoDev)) Log("  " + line);
            if (plan.Blocked is not null) Log("[주의] " + plan.Blocked);
            int code = 0;
            if (plan.NeedsSystemChange && plan.Blocked is null)
            {
                code = ToolSessions.SetupPc(id, c.Set.Path, plan.ToSetupOptions(c.AutoAdmins, c.DryRun), pw, Log, out sr);
                if (!c.DryRun && (code != 0 || sr is null || sr.Failed > 0))
                { Log("[중단] PC 이름·계정 설정이 끝나지 않아 복원을 하지 않았습니다. 위 오류를 확인하세요."); return code == 0 ? 1 : code; }
            }
            if (plan.RestoreNow)
            {
                if (c.DryRun)
                {
                    var map = ToolSessions.ResolveUserMap("auto", () => UserPathMap.DetectFor(c.Set.Path, dev: false), UserDirs.Current().Profile, Log);
                    return ToolSessions.Restore(new RestoreOptions { BackupRoot = c.Set.Path, DryRun = true, Retries = retries, UserMap = map }, Log, p => _lastProgress = p, ct, out rr);
                }
                return ToolSessions.AutoRestoreFiles(c.Set.Path, c.SourceIsNas, UserDirs.Current().Profile, c.AutoDev, retries, Log, p => _lastProgress = p, ct, out rr, out dr);
            }
            if (c.DryRun) { Log($"[미리보기] 파일 복원은 재부팅 후 {id.UserName} 로 로그인했을 때 자동으로 이어서 합니다."); return code; }
            resumed = ResumeHelper.Register(ResumeInfo.Create(id.UserName, c.Set.Path, c.SourceIsNas, id.PcName, c.AutoDev), Log);
            return resumed ? 0 : 1;
        },
        code =>
        {
            if (c.DryRun)
            {
                MessageBox.Show(this, string.Join("\n", plan.Describe(c.AutoDev)) +
                    (rr is not null ? $"\n\n복원 예정 {rr.Restored:N0} (사용자 경로 바꿈 {rr.Remapped:N0}) / 이미 있어 건너뜀 {rr.SkippedExists:N0} / 프로그램 폴더라 제외 {rr.SkippedProgram:N0} / 불필요 파일 제외 {rr.SkippedJunk:N0}" : "") +
                    "\n\n자세한 내용은 로그를 보세요. 실제로 하려면 [자동 복원 시작…]을 누르세요.", "자동 복원 미리보기");
                return;
            }
            if (plan.RestoreNow)
            {
                if (rr is null) return;
                var msg = $"복원 {rr.Restored:N0} (사용자 경로 바꿈 {rr.Remapped:N0}) / 이미 있어 건너뜀 {rr.SkippedExists:N0} / 프로그램 폴더라 제외 {rr.SkippedProgram:N0} / 불필요 파일 제외 {rr.SkippedJunk:N0} / 실패 {rr.Failed:N0}" +
                          (dr is not null ? $"\n개발환경: 복원 {dr.Restored} / 같음 {dr.Same} / 건너뜀 {dr.Skipped} / 실패 {dr.Failed}" : "") +
                          (rr.ReportPath is not null ? $"\n\n보고서: {rr.ReportPath}" : "");
                if (plan.NeedsReboot)
                    AskReboot("자동 복원 완료", msg + $"\n\nPC 이름·계정 이름은 재부팅 후 적용됩니다{(plan.Account == AccountAction.RenameCurrent ? $" (다음 로그인부터 계정 이름 {id.UserName}, 비밀번호는 그대로)" : "")}.");
                else MessageBox.Show(this, msg, "자동 복원 완료");
                return;
            }
            if (resumed)
                AskReboot("자동 복원 1단계 완료",
                    $"PC 이름·계정 준비가 끝났습니다.\n\n재부팅 후 '{id.UserName}' 계정으로 로그인하세요 (임시 비밀번호 → 새 비밀번호 설정).\n" +
                    "로그인하면 프로그램이 스스로 실행돼 파일 복원을 이어서 합니다. USB 는 꽂아 두세요.\n" +
                    "자동으로 뜨지 않으면 바탕화면의 'UsbBackup 자동 복원 이어하기'를 더블클릭하세요.");
        });
    }

    /// <summary>(v2.0.0) 자동 실행(--resume-restore)으로 열렸을 때: 이어하기 정보대로 복원 이어서 하기</summary>
    private void StartResume()
    {
        var info = ResumeHelper.Load();
        if (info is null) { Log("이어서 할 새 PC 자동 복원이 없습니다."); return; }

        string targetProfile = UserDirs.Current().Profile;
        if (!info.IsFor(Environment.UserName))
        {
            // 다른 관리자 계정으로 바로 실행 파일을 눌렀을 때: 복원받을 사용자 폴더가 있으면 그쪽으로
            var prof = Path.Combine(Path.GetDirectoryName(targetProfile) ?? @"C:\Users", info.TargetUser);
            if (!Directory.Exists(prof))
            {
                MessageBox.Show(this, $"자동 복원은 '{info.TargetUser}' 계정용입니다. 아직 그 계정으로 로그인한 적이 없어 사용자 폴더가 없습니다.\n" +
                                      $"'{info.TargetUser}' 로 로그인하면 자동으로 이어집니다.", "자동 복원 이어하기");
                return;
            }
            if (MessageBox.Show(this, $"지금 계정은 '{Environment.UserName}' 입니다. 자동 복원 대상 '{info.TargetUser}' 의 사용자 폴더\n{prof}\n로 복원할까요?",
                    "자동 복원 이어하기", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            targetProfile = prof;
        }

        string? path;
        while ((path = info.Locate(DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => d.RootDirectory.FullName))) is null)
        {
            if (MessageBox.Show(this, $"백업 폴더를 찾지 못했습니다: {info.BackupPath}\n" +
                                      (info.SourceIsNas ? "NAS 드라이브가 연결됐는지 확인한 뒤 [확인]을 누르세요." : "백업 USB 를 꽂은 뒤 [확인]을 누르세요.") +
                                      "\n[취소]: 다음 로그인 때 다시 묻기",
                    "자동 복원 이어하기", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        }

        var ans = MessageBox.Show(this,
            $"새 PC 자동 복원을 이어서 합니다.\n\n백업: {info.BackupPc}  ({path})\n받을 사용자 폴더: {targetProfile}\n" +
            $"할 일: 파일 복원(원래 위치, 기존 파일 덮어쓰지 않음){(info.RestoreDev ? " + 개발환경 설정 파일" : "")}\n\n" +
            "[예] 지금 복원   [아니요] 다음 로그인 때 다시 묻기   [취소] 자동 복원 그만두기",
            "자동 복원 이어하기", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (ans == MessageBoxResult.Cancel) { ResumeHelper.Clear(Log); return; }
        if (ans != MessageBoxResult.Yes) return;

        RestoreResult? rr = null; DevRestoreResult? dr = null;
        var retries = _cfg.CopyRetries;
        RunTool("자동 복원 이어하기…",
            ct => ToolSessions.AutoRestoreFiles(path, info.SourceIsNas, targetProfile, info.RestoreDev, retries, Log, p => _lastProgress = p, ct, out rr, out dr),
            code =>
            {
                if (code is 0 or 1) ResumeHelper.Clear(Log); // 끝났으면 다음 로그인 때 다시 뜨지 않게
                if (rr is null) return;
                MessageBox.Show(this,
                    $"복원 {rr.Restored:N0} (사용자 경로 바꿈 {rr.Remapped:N0}) / 이미 있어 건너뜀 {rr.SkippedExists:N0} / 프로그램 폴더라 제외 {rr.SkippedProgram:N0} / 불필요 파일 제외 {rr.SkippedJunk:N0} / 실패 {rr.Failed:N0}" +
                    (dr is not null ? $"\n개발환경: 복원 {dr.Restored} / 같음 {dr.Same} / 건너뜀 {dr.Skipped} / 실패 {dr.Failed}" : "") +
                    (rr.ReportPath is not null ? $"\n\n보고서: {rr.ReportPath}" : "") +
                    "\n\n프로그램 재설치(winget)·VS Code 확장·환경변수는 [개발환경 복원…]에서 필요한 것만 고르세요.",
                    "자동 복원 완료");
            });
    }

    /// <summary>새 PC 복원 2단계에서 고른 백업으로 개발환경 복원 창 열기</summary>
    private void OpenDevRestoreFor(NewPcChoice c)
    {
        var w = new DevRestoreWindow(_cfg, c.SourceIsNas ? null : c.Set.Path, c.SourceIsNas ? c.Set.Path : null, LocalSearchRoot(), NasSearchRoot()) { Owner = this };
        if (w.ShowDialog() != true || w.Choice is null) return;
        RunDevRestore(w.Choice);
    }

    /// <summary>[개발환경 복원…] (v1.7.0): 미리보기 → 확인 → 실제 복원</summary>
    private void btnDevRestore_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyUiToConfig(requireSelection: false)) return;
        var w = new DevRestoreWindow(_cfg, LocalBackupRoot(), NasBackupRoot(), LocalSearchRoot(), NasSearchRoot()) { Owner = this };
        if (w.ShowDialog() != true || w.Choice is null) return;
        RunDevRestore(w.Choice);
    }

    private void RunDevRestore(DevRestoreOptions o)
    {
        DevRestoreResult? res = null;
        RunTool(o.DryRun ? "개발자 환경 복원 미리보기…" : "개발자 환경 복원 중…",
            ct => ToolSessions.RestoreDev(o, Log, ct, out res),
            code =>
            {
                if (res is null) return;
                if (o.DryRun)
                {
                    // 미리보기 결과를 보여 주고, 원하면 같은 선택으로 바로 실행
                    var ans = MessageBox.Show(this,
                        $"복원 예정 {res.Restored} / 교체 예정 {res.Replaced} / 같음 {res.Same} / 건너뜀 {res.Skipped} / 차단 {res.Blocked}\n" +
                        (o.UserMap is not null ? $"사용자 경로 바꿈 예정: {res.MappedItems}개 항목, {res.MappedPlaces}곳 ({o.UserMap})\n"
                         : res.OldPathLeft > 0 ? $"⚠ 옛 사용자 경로 {res.OldPathLeft}곳이 그대로 복원됩니다 ({res.DetectedOldProfile}). 바꾸려면 창에서 '사용자 경로 바꾸기'를 켜세요.\n" : "") +
                        $"실행될 명령 {res.PlannedCommands.Count}개" +
                        (res.PlannedCommands.Count > 0 ? "\n  " + string.Join("\n  ", res.PlannedCommands.Take(8)) + (res.PlannedCommands.Count > 8 ? "\n  …" : "") : "") +
                        "\n\n자세한 목록은 로그와 보고서에 있습니다. 이대로 복원할까요?",
                        "개발자 환경 복원 미리보기", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (ans == MessageBoxResult.Yes)
                        RunDevRestore(new DevRestoreOptions
                        {
                            BackupRoot = o.BackupRoot, SourceIsNas = o.SourceIsNas, Items = o.Items, EnvNames = o.EnvNames,
                            Existing = o.Existing, DryRun = false, UserMap = o.UserMap,
                        });
                }
                else if (res.ReportPath is not null &&
                         MessageBox.Show(this, $"복원 {res.Restored} / 교체 {res.Replaced} / 같음 {res.Same} / 건너뜀 {res.Skipped} / 실패 {res.Failed}\n" +
                                               $"명령 {res.Commands} (실패 {res.CommandFailed})\n\n결과 보고서를 열까요?",
                                         "개발자 환경 복원 결과", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                    OpenPath(res.ReportPath);
            });
    }
}




/// <summary>한 줄 입력 대화상자 (사원 이름 입력용). XAML 없이 코드로 구성</summary>
internal sealed class PromptWindow : Window
{
    private readonly TextBox _box = new() { Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(3) };

    private PromptWindow(string title, string message, string initial)
    {
        Title = title;
        Width = 380; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new System.Windows.Media.FontFamily("Malgun Gothic"); FontSize = 13;
        _box.Text = initial;
        var ok = new Button { Content = "확인", IsDefault = true, Padding = new Thickness(16, 4, 16, 4), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "나중에", IsCancel = true, Padding = new Thickness(16, 4, 16, 4) };
        ok.Click += (_, _) => { DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok); buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_box);
        panel.Children.Add(buttons);
        Content = panel;
        Loaded += (_, _) => _box.Focus();
    }

    /// <summary>입력값 반환 (취소 시 null)</summary>
    public static string? Ask(Window owner, string title, string message, string initial)
    {
        var w = new PromptWindow(title, message, initial) { Owner = owner };
        return w.ShowDialog() == true ? w._box.Text : null;
    }
}
