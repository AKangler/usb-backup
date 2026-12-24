using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UsbBackup.App;
using UsbBackup.Engine;

namespace UsbBackup.Gui;

/// <summary>v1.5.0 도구 창 공통 도우미 (XAML 없이 코드로 화면 구성)</summary>
internal static class Ui
{
    public static void Init(Window w, string title, double width, double height)
    {
        w.Title = title; w.Width = width; w.Height = height;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.FontFamily = new FontFamily("Malgun Gothic"); w.FontSize = 13;
    }

    public static Button Btn(string text, RoutedEventHandler onClick, bool bold = false)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0), MinWidth = 80 };
        if (bold) b.FontWeight = FontWeights.Bold;
        b.Click += onClick;
        return b;
    }

    public static TextBlock Note(string text, string color = "#555") => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4),
        Foreground = (Brush)new BrushConverter().ConvertFromString(color)!,
    };

    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static string? PickFolder(string title, string? initial = null)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = title };
        if (initial is not null && Directory.Exists(initial)) dlg.InitialDirectory = initial;
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }

    public static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }
}

/// <summary>
/// (v1.8.0) 백업 안 'PC 이름 폴더' 고르기 콤보. 새 PC(이름이 다름)에서도 옛 PC 백업을 고를 수 있게 함.
/// Fill(검색 시작 폴더, 먼저 고를 경로) → 목록 채움, 고르면 Picked(경로) 호출
/// </summary>
internal sealed class PcPicker
{
    public ComboBox Box { get; } = new() { Width = 400, Margin = new Thickness(0, 0, 8, 0) };
    public event Action<string>? Picked;
    public int Count { get; private set; }

    public PcPicker()
    {
        Box.SelectionChanged += (_, _) => { if (Box.SelectedItem is ComboBoxItem { Tag: string p }) Picked?.Invoke(p); };
    }

    /// <summary>목록 다시 채우기. preferPath(이 PC 이름 폴더)가 있으면 그것을, 없으면 가장 최근 백업을 고름</summary>
    public void Fill(string? searchRoot, string? preferPath)
    {
        Box.Items.Clear();
        var sets = BackupSets.Find(searchRoot);
        Count = sets.Count;
        if (sets.Count == 0) { Box.Items.Add(new ComboBoxItem { Content = "(이 위치에 백업 없음)", IsEnabled = false }); Box.IsEnabled = false; return; }
        Box.IsEnabled = true;
        foreach (var s in sets)
            Box.Items.Add(new ComboBoxItem
            {
                Content = s.Display + (s.PcName.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase) ? "   ← 이 PC" : ""),
                Tag = s.Path, ToolTip = s.Path,
            });
        var idx = sets.FindIndex(s => preferPath is not null && string.Equals(Path.GetFullPath(s.Path), Path.GetFullPath(preferPath), StringComparison.OrdinalIgnoreCase));
        Box.SelectedIndex = idx >= 0 ? idx : 0;
    }

    public void Clear() { Box.Items.Clear(); Box.IsEnabled = false; Count = 0; }
}

/// <summary>
/// [제외 파일 점검] 결과 창: 분류에 없어 백업되지 않는 확장자·폴더를 용량 순으로 보여 주고,
/// 사용자가 고른 확장자를 분류에 추가합니다. 설치·시스템 파일(.exe .msi .iso 등)은 고를 수 없습니다.
/// </summary>
internal sealed class UncoveredWindow : Window
{
    private readonly BackupConfig _cfg;
    private readonly ListBox _exts = new() { Height = 260 };
    private readonly ComboBox _cat = new() { IsEditable = true, Width = 160 };
    public bool Changed { get; private set; }

    public UncoveredWindow(BackupConfig cfg, UncoveredReport rep, string? csv)
    {
        _cfg = cfg;
        Ui.Init(this, "백업 제외 파일 점검 (분류에 없는 파일)", 820, 680);
        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(Ui.Note(
            $"분류 밖 파일 {rep.TotalFiles:N0}개 · {Fmt.Bytes(rep.TotalBytes)}  (그중 설치·시스템 파일 {rep.BlockedFiles:N0}개 · " +
            $"{Fmt.Bytes(rep.BlockedBytes)} 는 항상 제외, 예: Downloads 의 .exe .msi .iso)", "#1a5fb4"));
        root.Children.Add(Ui.Note("백업이 필요한 확장자에 체크하고 분류를 고른 뒤 [분류에 추가]를 누르세요. 다음 백업부터 포함됩니다."));

        foreach (var e in rep.Extensions.Take(200))
        {
            var cb = new CheckBox
            {
                Tag = e.Ext, IsEnabled = !e.Blocked, Margin = new Thickness(2),
                Content = $"{e.Ext,-10}  {e.Count,7:N0}개  {Fmt.Bytes(e.Bytes),10}   " +
                          (e.Blocked ? "설치·시스템 파일 — 항상 제외" : $"예: {e.SampleFolder}"),
                FontFamily = new FontFamily("Consolas, Malgun Gothic"),
            };
            _exts.Items.Add(cb);
        }
        root.Children.Add(_exts);

        foreach (var c in cfg.Categories.Keys) _cat.Items.Add(c);
        _cat.Text = "기타문서";
        root.Children.Add(Ui.Row(new TextBlock { Text = "추가할 분류: ", VerticalAlignment = VerticalAlignment.Center }, _cat,
            new TextBlock { Text = "  (목록에서 고르거나 새 이름 입력)", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray },
            Ui.Btn("분류에 추가", AddClick, bold: true)));

        root.Children.Add(new TextBlock { Text = "분류 밖 파일이 많은 폴더 (상위 50)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 2) });
        var dirs = new ListBox { Height = 170, FontFamily = new FontFamily("Consolas, Malgun Gothic") };
        foreach (var d in rep.Folders) dirs.Items.Add($"{Fmt.Bytes(d.Bytes),10}  {d.Count,6:N0}개  {d.TopExts,-18} {d.Folder}");
        dirs.MouseDoubleClick += (_, _) =>
        {
            if (dirs.SelectedIndex >= 0) Ui.Open(rep.Folders[dirs.SelectedIndex].Folder);
        };
        root.Children.Add(dirs);
        root.Children.Add(Ui.Note("폴더를 두 번 누르면 탐색기로 열립니다. 이 점검은 파일을 읽기만 합니다."));

        var bottom = Ui.Row();
        if (csv is not null) bottom.Children.Add(Ui.Btn("보고서(CSV) 열기", (_, _) => Ui.Open(csv)));
        bottom.Children.Add(Ui.Btn("닫기", (_, _) => Close()));
        root.Children.Add(bottom);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        var picked = _exts.Items.OfType<CheckBox>().Where(c => c.IsChecked == true).ToList();
        if (picked.Count == 0) { MessageBox.Show(this, "추가할 확장자에 체크하세요.", "분류 추가"); return; }
        var cat = _cat.Text.Trim();
        var msgs = new List<string>();
        foreach (var c in picked)
        {
            var err = UncoveredScanner.AddExtension(_cfg, (string)c.Tag, cat);
            if (err is null) { Changed = true; c.IsChecked = false; c.IsEnabled = false; c.Content += "   ✔ 추가됨"; msgs.Add($"{c.Tag} → {cat}"); }
            else msgs.Add(err);
        }
        MessageBox.Show(this, string.Join("\n", msgs) + "\n\n창을 닫으면 설정에 저장됩니다.", "분류 추가");
    }
}

/// <summary>복원 창에서 고른 값</summary>
internal sealed record RestoreChoice(string SourceRoot, RestoreOptions Options);

/// <summary>
/// [복원] 창: 원본(1차 백업 / NAS / 직접 선택), 복원 위치(원래 위치 / 지정 폴더), 분류·기간을 고릅니다.
/// 이미 있는 파일은 덮어쓰지 않습니다.
/// </summary>
internal sealed class RestoreWindow : Window
{
    private readonly RadioButton _srcLocal = new() { Content = "1차 백업 폴더 (USB)", Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _srcNas = new() { Content = "NAS 사원 폴더", Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _srcOther = new() { Content = "직접 선택", Margin = new Thickness(0, 2, 8, 2) };
    private readonly TextBox _srcPath = new() { Width = 380, Margin = new Thickness(0, 0, 8, 0) };
    private readonly RadioButton _toOrig = new() { Content = "원래 위치 (C:\\Users\\… 그대로)", Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _toFolder = new() { Content = "지정 폴더", IsChecked = true, Margin = new Thickness(0, 2, 8, 2) };
    private readonly TextBox _toPath = new() { Width = 380, Margin = new Thickness(0, 0, 8, 0) };
    private readonly WrapPanel _cats = new();
    private readonly CheckBox _usePeriod = new() { Content = "기간 지정 (원본 수정일)", Margin = new Thickness(0, 2, 8, 2) };
    private readonly DatePicker _from = new() { Width = 130 };
    private readonly DatePicker _to = new() { Width = 130 };
    private readonly CheckBox _extras = new() { Content = "기타설정(즐겨찾기 등)도 함께 (지정 폴더일 때만)", Margin = new Thickness(0, 6, 0, 2) };
    // v1.8.0: PC 선택·사용자 경로 바꾸기
    private readonly PcPicker _pc = new();
    private readonly CheckBox _mapUser = new() { Margin = new Thickness(0, 6, 0, 2), IsEnabled = false };
    private readonly TextBlock _mapInfo = Ui.Note("", "#1a5fb4");
    private string? _oldProfile;
    private readonly string _curProfile = UserDirs.Current().Profile;
    private readonly string? _localRoot, _nasRoot, _localSearch, _nasSearch;
    public RestoreChoice? Choice { get; private set; }

    public RestoreWindow(BackupConfig cfg, string? localRoot, string? nasRoot, string? localSearch = null, string? nasSearch = null)
    {
        _localRoot = localRoot; _nasRoot = nasRoot; _localSearch = localSearch; _nasSearch = nasSearch;
        Ui.Init(this, "복원 (덮어쓰기 없음)", 780, 680);
        var root = new StackPanel { Margin = new Thickness(14) };

        root.Children.Add(new TextBlock { Text = "1. 복원할 백업 (원본)", FontWeight = FontWeights.Bold });
        _srcLocal.IsEnabled = localRoot is not null || localSearch is not null; _srcNas.IsEnabled = nasRoot is not null || nasSearch is not null;
        _srcLocal.ToolTip = localSearch ?? localRoot ?? "1차 백업 폴더를 찾지 못했습니다"; _srcNas.ToolTip = nasSearch ?? nasRoot ?? "NAS 사원 폴더를 찾지 못했습니다";
        _pc.Picked += p => { _srcPath.Text = p; DetectUser(); };
        _srcLocal.Checked += (_, _) => { _srcPath.Text = _localRoot ?? ""; _pc.Fill(_localSearch, _localRoot); DetectUser(); };
        _srcNas.Checked += (_, _) => { _srcPath.Text = _nasRoot ?? ""; _pc.Fill(_nasSearch, _nasRoot); DetectUser(); };
        root.Children.Add(Ui.Row(_srcLocal, _srcNas, _srcOther));
        root.Children.Add(Ui.Row(new TextBlock { Text = "PC 선택: ", VerticalAlignment = VerticalAlignment.Center, Width = 70 }, _pc.Box));
        root.Children.Add(Ui.Row(_srcPath, Ui.Btn("찾아보기…", (_, _) =>
        {
            if (Ui.PickFolder("backup_index.csv 가 있는 백업 폴더를 선택하세요", _srcPath.Text) is { } p) { _srcPath.Text = p; _srcOther.IsChecked = true; _pc.Clear(); DetectUser(); }
        })));
        root.Children.Add(Ui.Note("PC 이름이 바뀐 새 PC 라면 'PC 선택'에서 옛 PC 이름을 고르세요."));

        root.Children.Add(new TextBlock { Text = "2. 복원 위치", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 0) });
        root.Children.Add(Ui.Row(_toFolder, _toOrig));
        _toPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "복원_" + DateTime.Now.ToString("yyyyMMdd"));
        root.Children.Add(Ui.Row(_toPath, Ui.Btn("찾아보기…", (_, _) =>
        {
            if (Ui.PickFolder("복원할 폴더를 선택하세요") is { } p) { _toPath.Text = p; _toFolder.IsChecked = true; }
        })));
        root.Children.Add(Ui.Note("지정 폴더에는 원래 경로 구조로 복원됩니다 (예: 복원폴더\\C\\Users\\홍길동\\Desktop\\견적서.xlsx). " +
                                  "어느 쪽이든 같은 이름 파일이 이미 있으면 덮어쓰지 않고 건너뜁니다.", "#b5470b"));
        root.Children.Add(_mapUser);
        root.Children.Add(_mapInfo);

        root.Children.Add(new TextBlock { Text = "3. 복원할 분류 (모두 해제 = 전체)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 0) });
        foreach (var c in cfg.Categories.Keys) _cats.Children.Add(new CheckBox { Content = c, Tag = c, Margin = new Thickness(0, 2, 14, 2) });
        root.Children.Add(_cats);

        _from.SelectedDate = DateTime.Today.AddMonths(-1); _to.SelectedDate = DateTime.Today;
        root.Children.Add(Ui.Row(_usePeriod, _from, new TextBlock { Text = " ~ ", VerticalAlignment = VerticalAlignment.Center }, _to));
        root.Children.Add(_extras);

        root.Children.Add(Ui.Row(Ui.Btn("미리보기", (_, _) => Done(true)), Ui.Btn("복원 시작", (_, _) => Done(false), bold: true),
                                 Ui.Btn("취소", (_, _) => Close())));
        root.Children.Add(Ui.Note("결과는 백업 폴더\\logs\\restore_날짜.csv 에 기록됩니다 (쓸 수 없으면 복원 폴더나 문서 폴더)."));
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        // 처음 원본: 1차 백업 → NAS → 직접 선택 순 (Checked 이벤트가 PC 목록을 채움)
        (_srcLocal.IsEnabled ? _srcLocal : _srcNas.IsEnabled ? _srcNas : _srcOther).IsChecked = true;
    }

    /// <summary>
    /// (v1.8.0) 원본 백업 기록에서 옛 사용자 폴더를 찾아 '사용자 경로 바꾸기' 표시.
    /// 옛 사용자 폴더가 이 PC 에 없으면(새 PC) 자동으로 켬. 원래 위치 복원일 때만 쓰임
    /// </summary>
    private void DetectUser()
    {
        var src = _srcPath.Text.Trim();
        _oldProfile = src.Length > 0 ? UserPathMap.PickOld(UserPathMap.DetectFor(src, dev: false), _curProfile) : null;
        if (_oldProfile is null)
        {
            _mapUser.Content = "옛 사용자 폴더 → 현재 사용자 폴더로 바꿔 복원";
            _mapUser.IsChecked = false; _mapUser.IsEnabled = false;
            _mapInfo.Text = src.Length > 0 ? $"백업의 사용자 폴더가 지금({_curProfile})과 같아 바꿀 필요가 없습니다." : "";
            return;
        }
        bool missing = !Directory.Exists(_oldProfile);
        _mapUser.Content = $"원래 위치 복원 때 {_oldProfile} → {_curProfile} 로 바꿔 복원";
        _mapUser.IsEnabled = true; _mapUser.IsChecked = missing;
        _mapInfo.Text = missing
            ? $"이 PC 에는 {_oldProfile} 가 없어 자동으로 켰습니다 (사용자 이름이 바뀐 새 PC). 끄면 그 경로의 파일은 '실패'로 남고 폴더를 만들지 않습니다."
            : $"이 PC 에 {_oldProfile} 도 있습니다. 그 사용자에게 되돌리려면 끄세요.";
    }

    private void Done(bool dryRun)
    {
        var src = _srcPath.Text.Trim();
        if (!File.Exists(Path.Combine(src, BackupEngine.IndexFileName)))
        { MessageBox.Show(this, $"이 폴더에 backup_index.csv 가 없습니다:\n{src}", "복원"); return; }
        bool toOrig = _toOrig.IsChecked == true;
        if (!toOrig && string.IsNullOrWhiteSpace(_toPath.Text)) { MessageBox.Show(this, "복원할 폴더를 입력하세요.", "복원"); return; }
        if (toOrig && !dryRun && MessageBox.Show(this,
                "원래 위치로 복원합니다. 같은 이름 파일이 있으면 건너뛰고, 없는 파일만 다시 만듭니다.\n계속할까요?",
                "복원", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Choice = new RestoreChoice(src, new RestoreOptions
        {
            BackupRoot = src, TargetFolder = toOrig ? null : _toPath.Text.Trim(), DryRun = dryRun,
            Categories = _cats.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray(),
            From = _usePeriod.IsChecked == true ? _from.SelectedDate : null,
            To = _usePeriod.IsChecked == true ? _to.SelectedDate : null,
            IncludeExtras = _extras.IsChecked == true,
            UserMap = toOrig && _mapUser.IsChecked == true && _oldProfile is not null ? new PathMapping(_oldProfile, _curProfile) : null,
        });
        DialogResult = true;
    }
}

/// <summary>인수인계 창에서 고른 값</summary>
internal sealed record HandoverChoice(string SourceRoot, string Seat, string[] Items);

/// <summary>
/// [인수인계] 창: 보낼 원본(NAS 사원 폴더 / 1차 백업), 자리명, 보낼 항목을 고릅니다.
/// 받는 곳: NAS경로\인수인계\자리명 (원본은 그대로, 인증서는 항상 제외)
/// </summary>
internal sealed class HandoverWindow : Window
{
    private readonly BackupConfig _cfg;
    private readonly RadioButton _srcNas = new() { Content = "NAS 사원 폴더 (권장)", Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _srcLocal = new() { Content = "1차 백업 폴더 (USB)", Margin = new Thickness(0, 2, 16, 2) };
    private readonly TextBox _seat = new() { Width = 260 };
    private readonly ListBox _items = new() { Height = 240 };
    private readonly TextBlock _dest = Ui.Note("", "#1a5fb4");
    private readonly string? _nasRoot, _localRoot;
    public HandoverChoice? Choice { get; private set; }

    public HandoverWindow(BackupConfig cfg, string? nasRoot, string? localRoot)
    {
        _cfg = cfg; _nasRoot = nasRoot; _localRoot = localRoot;
        Ui.Init(this, "인수인계 폴더로 내보내기", 720, 640);
        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(Ui.Note(
            "⚠ 개인정보(급여명세·주민번호·개인 사진·개인 메일 등)는 이 기능이 골라내지 못합니다. " +
            "보내기 전에 [백업 폴더 열기]로 해당 파일을 직접 빼 주세요(정리 단계). 인증서는 자동으로 제외됩니다.", "#b00020"));

        root.Children.Add(new TextBlock { Text = "1. 보낼 원본", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 0) });
        _srcNas.IsEnabled = nasRoot is not null; _srcLocal.IsEnabled = localRoot is not null;
        _srcNas.ToolTip = nasRoot ?? "NAS 사원 폴더를 찾지 못했습니다"; _srcLocal.ToolTip = localRoot ?? "1차 백업 폴더 없음";
        _srcNas.Checked += (_, _) => LoadItems(); _srcLocal.Checked += (_, _) => LoadItems();
        root.Children.Add(Ui.Row(_srcNas, _srcLocal));

        root.Children.Add(new TextBlock { Text = "2. 자리명 (받을 자리·업무 이름)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0) });
        _seat.TextChanged += (_, _) => UpdateDest();
        root.Children.Add(Ui.Row(_seat, new TextBlock { Text = "  예: 영업1팀_견적담당", VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Gray }));
        root.Children.Add(_dest);

        root.Children.Add(new TextBlock { Text = "3. 보낼 항목", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(_items);
        root.Children.Add(Ui.Row(Ui.Btn("모두 선택", (_, _) => SetAll(true)), Ui.Btn("모두 해제", (_, _) => SetAll(false))));
        root.Children.Add(Ui.Note("원본 폴더는 그대로 둡니다. 받는 폴더에 같은 이름의 다른 파일이 있으면 덮어쓰지 않고 '이름_1'로 저장하며, " +
                                  "보낸 기록은 받는 폴더의 handover_manifest.csv 에 남습니다."));
        root.Children.Add(Ui.Row(Ui.Btn("보내기", (_, _) => Done(), bold: true), Ui.Btn("취소", (_, _) => Close())));
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        (nasRoot is not null ? _srcNas : _srcLocal).IsChecked = true;
        UpdateDest();
    }

    private string? SourceRoot => _srcNas.IsChecked == true ? _nasRoot : _localRoot;

    private void LoadItems()
    {
        _items.Items.Clear();
        if (SourceRoot is null) return;
        foreach (var it in Handover.ListItems(SourceRoot))
            _items.Items.Add(new CheckBox { Tag = it.RelFolder, Margin = new Thickness(2), Content = $"{it.RelFolder}   ({it.Files:N0}개, {Fmt.Bytes(it.Bytes)})" });
    }

    private void SetAll(bool v) { foreach (var c in _items.Items.OfType<CheckBox>()) c.IsChecked = v; }

    private void UpdateDest()
    {
        var seat = _seat.Text.Trim();
        _dest.Text = seat.Length == 0 ? "받는 곳: (자리명을 입력하세요)"
            : $"받는 곳: {Handover.DestRootFor(_cfg, seat)}" + (Handover.ValidateSeat(seat) is { } e ? $"   ⚠ {e}" : "");
    }

    private void Done()
    {
        if (SourceRoot is null) { MessageBox.Show(this, "보낼 원본 폴더가 없습니다.", "인수인계"); return; }
        if (Handover.ValidateSeat(_seat.Text) is { } err) { MessageBox.Show(this, err, "인수인계"); return; }
        var items = _items.Items.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        if (items.Length == 0) { MessageBox.Show(this, "보낼 항목을 하나 이상 고르세요.", "인수인계"); return; }
        if (MessageBox.Show(this, $"{items.Length}개 항목을\n{Handover.DestRootFor(_cfg, _seat.Text)}\n로 복사합니다.\n\n개인정보 파일을 뺐는지 확인하셨나요?",
                "인수인계", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Choice = new HandoverChoice(SourceRoot, _seat.Text.Trim(), items);
        DialogResult = true;
    }
}

/// <summary>
/// [개발환경 복원…] 창 (v1.7.0): 원본(1차 백업/NAS/직접), 복원 항목, 실행할 명령(별도 체크), 적용할 환경변수, 기존 파일 처리 방법을 고릅니다.
/// 비밀 항목(.ssh·.env)은 NAS 원본이면 고를 수 없습니다.
/// </summary>
internal sealed class DevRestoreWindow : Window
{
    private readonly BackupConfig _cfg;
    private readonly RadioButton _srcLocal = new() { Content = "1차 백업 폴더 (USB)", Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _srcNas = new() { Content = "NAS 사원 폴더", Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _srcOther = new() { Content = "직접 선택", Margin = new Thickness(0, 2, 8, 2) };
    private readonly TextBox _srcPath = new() { Width = 400, Margin = new Thickness(0, 0, 8, 0), IsReadOnly = true };
    private readonly StackPanel _files = new(), _cmds = new();
    private readonly ListBox _env = new() { Height = 150 };
    private readonly RadioButton _skip = new() { Content = "건너뜀 (기존 파일은 그대로, 권장)", IsChecked = true, Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _bak = new() { Content = "기존 파일을 .bak_날짜 로 보관한 뒤 교체", Margin = new Thickness(0, 2, 8, 2) };
    private readonly TextBlock _info = Ui.Note("", "#1a5fb4");
    // v1.8.0: PC 선택·사용자 경로 바꾸기
    private readonly PcPicker _pc = new();
    private readonly CheckBox _mapUser = new() { Margin = new Thickness(0, 2, 0, 2), IsEnabled = false };
    private readonly TextBlock _mapInfo = Ui.Note("", "#555");
    private string? _oldProfile;
    private readonly string _curProfile = UserDirs.Current().Profile;
    private readonly string? _localRoot, _nasRoot, _localSearch, _nasSearch;
    public DevRestoreOptions? Choice { get; private set; }

    public DevRestoreWindow(BackupConfig cfg, string? localRoot, string? nasRoot, string? localSearch = null, string? nasSearch = null)
    {
        _cfg = cfg; _localRoot = localRoot; _nasRoot = nasRoot; _localSearch = localSearch; _nasSearch = nasSearch;
        Ui.Init(this, "개발자 환경 복원 (원하는 항목만)", 800, 820);
        var root = new StackPanel { Margin = new Thickness(14) };

        root.Children.Add(new TextBlock { Text = "1. 복원할 백업", FontWeight = FontWeights.Bold });
        _srcLocal.IsEnabled = localRoot is not null || localSearch is not null; _srcNas.IsEnabled = nasRoot is not null || nasSearch is not null;
        _pc.Picked += p => { _srcPath.Text = p; Reload(); };
        _srcLocal.Checked += (_, _) => { _srcPath.Text = _localRoot ?? ""; _pc.Fill(_localSearch, _localRoot); Reload(); };
        _srcNas.Checked += (_, _) => { _srcPath.Text = _nasRoot ?? ""; _pc.Fill(_nasSearch, _nasRoot); Reload(); };
        root.Children.Add(Ui.Row(_srcLocal, _srcNas, _srcOther));
        root.Children.Add(Ui.Row(new TextBlock { Text = "PC 선택: ", VerticalAlignment = VerticalAlignment.Center, Width = 70 }, _pc.Box));
        root.Children.Add(Ui.Row(_srcPath, Ui.Btn("찾아보기…", (_, _) =>
        {
            if (Ui.PickFolder("기타설정\\개발환경 이 들어 있는 백업 폴더를 선택하세요", _srcPath.Text) is { } p)
            { _srcPath.Text = p; _srcOther.IsChecked = true; _pc.Clear(); Reload(); }
        })));
        root.Children.Add(_info);
        root.Children.Add(_mapUser);
        root.Children.Add(_mapInfo);

        root.Children.Add(new TextBlock { Text = "2. 복원할 설정 파일", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(_files);
        root.Children.Add(new TextBlock { Text = "3. 실행할 명령 (체크한 것만 실행 · 미리보기에서 명령 확인)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(_cmds);
        root.Children.Add(new TextBlock { Text = "4. 적용할 환경변수 (자동 적용 안 함 · 고른 것만, '환경변수' 항목도 체크해야 적용)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(_env);
        root.Children.Add(new TextBlock { Text = "5. 이미 같은 이름 파일·환경변수가 있으면", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 8, 0, 0) });
        root.Children.Add(Ui.Row(_skip, _bak));
        root.Children.Add(Ui.Note("내용이 같으면 어느 쪽이든 손대지 않습니다. 결과는 백업 폴더\\logs\\dev_restore_날짜.csv 에 남습니다(환경변수를 교체하면 이전 값도 기록)."));
        root.Children.Add(Ui.Row(Ui.Btn("미리보기", (_, _) => Done(true), bold: true), Ui.Btn("복원 실행", (_, _) => Done(false)), Ui.Btn("취소", (_, _) => Close())));
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        (_srcLocal.IsEnabled ? _srcLocal : _srcNas.IsEnabled ? _srcNas : _srcOther).IsChecked = true;
        if (!_srcLocal.IsEnabled && !_srcNas.IsEnabled) Reload();
    }

    private bool IsNas => _srcNas.IsChecked == true || (_srcPath.Text.Length > 0 && DevEnvRestorer.LooksLikeNas(_srcPath.Text, _cfg));

    /// <summary>원본이 바뀌면 들어 있는 항목·환경변수를 다시 읽음</summary>
    private void Reload()
    {
        _files.Children.Clear(); _cmds.Children.Clear(); _env.Items.Clear();
        var src = _srcPath.Text.Trim();
        var counts = src.Length > 0 && Directory.Exists(DevEnvRestorer.DevRoot(src))
            ? DevEnvRestorer.Inspect(src) : new Dictionary<string, int>();
        _info.Text = counts.Count == 0 ? "⚠ 이 폴더에 개발자 환경 백업(기타설정\\개발환경)이 없습니다." :
            IsNas ? "NAS 원본: .ssh·.env 는 NAS 에 올라가지 않으므로 복원할 수 없습니다 (USB 1차 백업을 고르세요)." : "";
        foreach (var (key, label, secret, command, tip) in DevEnvRestorer.Items)
        {
            int n = counts.GetValueOrDefault(key);
            bool blocked = secret && IsNas;
            var cb = new CheckBox
            {
                Tag = key, ToolTip = tip, Margin = new Thickness(0, 2, 0, 2),
                Content = $"{label}   {(n > 0 ? $"({n}{(key is "VSCodeExtensions" ? "개 확장" : key is "EnvVars" ? "개 변수" : "개")})" : "(백업 없음)")}" + (blocked ? "  — NAS 원본이라 불가" : ""),
                IsEnabled = n > 0 && !blocked,
            };
            if (secret) cb.Foreground = Brushes.Firebrick;
            (command ? _cmds : _files).Children.Add(cb);
        }
        if (src.Length > 0)
            foreach (var e in DevEnvRestorer.ReadEnv(src))
                _env.Items.Add(new CheckBox
                {
                    Tag = e.Name, IsEnabled = !e.Masked, Margin = new Thickness(2),
                    Content = $"[{e.Scope}] {e.Name} = {(e.Value.Length > 70 ? e.Value[..70] + "…" : e.Value)}" + (e.Masked ? "   (비밀값: 적용 불가)" : ""),
                });

        // v1.8.0: 옛 사용자 경로 찾기 (기본 꺼짐 → 미리보기에서 바뀔 곳 확인 후 켜기)
        _oldProfile = counts.Count > 0 ? UserPathMap.PickOld(UserPathMap.DetectFor(src, dev: true), _curProfile) : null;
        _mapUser.IsChecked = false;
        _mapUser.IsEnabled = _oldProfile is not null;
        _mapUser.Content = _oldProfile is null ? "옛 사용자 경로 바꾸기 (백업의 사용자 폴더가 지금과 같아 필요 없음)"
                                               : $"설정 안의 {_oldProfile} → {_curProfile} 로 바꾸기 (settings.json·프로필·.env 위치·환경변수 PATH 등)";
        _mapInfo.Text = _oldProfile is null ? "" : "꺼 두고 [미리보기]를 누르면 옛 경로가 남는 곳 수를, 켜고 누르면 바뀔 파일과 곳 수를 보여 줍니다. 백업 원본은 바꾸지 않습니다.";
    }

    private void Done(bool dryRun)
    {
        var src = _srcPath.Text.Trim();
        if (!Directory.Exists(DevEnvRestorer.DevRoot(src))) { MessageBox.Show(this, "개발자 환경 백업이 있는 폴더를 고르세요.", "개발자 환경 복원"); return; }
        var items = _files.Children.OfType<CheckBox>().Concat(_cmds.Children.OfType<CheckBox>())
            .Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList();
        var envs = _env.Items.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToArray();
        if (envs.Length > 0 && !items.Contains("EnvVars")) items.Add("EnvVars"); // 변수를 골랐으면 환경변수 항목도 켠 것으로
        if (items.Count == 0) { MessageBox.Show(this, "복원할 항목을 하나 이상 체크하세요.", "개발자 환경 복원"); return; }
        if (!dryRun && MessageBox.Show(this,
                $"{items.Count}개 항목을 복원합니다." +
                (items.Any(i => i is "WingetImport" or "VSCodeExtensions") ? "\n· 프로그램 재설치·확장 설치 명령이 실행됩니다 (시간이 걸릴 수 있음)." : "") +
                (_bak.IsChecked == true ? "\n· 기존 파일은 .bak_날짜 로 보관한 뒤 교체합니다." : "\n· 기존 파일은 건너뜁니다.") +
                "\n\n먼저 [미리보기]로 확인하셨나요? 계속할까요?",
                "개발자 환경 복원", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Choice = new DevRestoreOptions
        {
            BackupRoot = src, SourceIsNas = IsNas, Items = items.ToArray(), EnvNames = envs, DryRun = dryRun,
            Existing = _bak.IsChecked == true ? ExistingPolicy.BackupAndReplace : ExistingPolicy.Skip,
            UserMap = _mapUser.IsChecked == true && _oldProfile is not null ? new PathMapping(_oldProfile, _curProfile) : null,
        };
        DialogResult = true;
    }
}

/// <summary>새 PC 복원 창에서 고른 값: 1단계(시스템 설정) 또는 2단계(복원)</summary>
internal sealed record NewPcChoice(BackupSet Set, PcIdentity Identity, bool IsSetup, PcSetupOptions? Setup, string? Password,
                                   bool RestoreFiles, bool OpenDevRestore, bool DryRun, bool SourceIsNas,
                                   AutoRestorePlan? Auto = null, bool AutoDev = true, bool AutoAdmins = false);

/// <summary>
/// [새 PC 복원…] 창 (v1.9.0): 윈도우 재설치 후 USB 에서 실행 → 백업된 사용자 목록에서 고르기.
///   1단계 (관리자, 선택): PC 이름 바꾸기 · 로컬 계정 만들기 → 재부팅 → 그 사용자로 로그인
///   2단계 (그 사용자로 로그인한 상태): 파일을 원래 위치(현재 사용자 폴더)로 복원 + 개발환경 복원 창 열기
/// 시스템을 바꾸는 1단계는 실행 전에 계획과 되돌리기 방법을 확인창으로 보여 줍니다.
/// </summary>
internal sealed class NewPcWindow : Window
{
    private readonly RadioButton _srcLocal = new() { Content = "1차 백업 (USB)", Margin = new Thickness(0, 2, 16, 2) };
    private readonly RadioButton _srcNas = new() { Content = "NAS 사원 폴더", Margin = new Thickness(0, 2, 16, 2) };
    private readonly ListBox _list = new() { Height = 170 };
    private readonly TextBlock _cmp = Ui.Note("", "#1a5fb4");
    private readonly CheckBox _rename = new() { Margin = new Thickness(0, 2, 0, 2) };
    private readonly CheckBox _create = new() { Margin = new Thickness(0, 2, 0, 2) };
    private readonly CheckBox _admins = new() { Content = "관리자 그룹에도 추가", Margin = new Thickness(20, 2, 0, 2) };
    private readonly PasswordBox _pw1 = new() { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
    private readonly PasswordBox _pw2 = new() { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _setupInfo = Ui.Note("", "#b5470b");
    private readonly CheckBox _files = new() { Content = "파일 복원: 원래 위치로 (지금 로그인한 사용자 폴더로 경로 자동 변경, 기존 파일은 덮어쓰지 않음)", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
    private readonly CheckBox _dev = new() { Content = "이어서 개발환경 복원 창 열기 (원하는 항목만 고름)", Margin = new Thickness(0, 2, 0, 2) };
    private readonly TextBlock _restoreInfo = Ui.Note("", "#b5470b");
    // ── (v2.0.0) 자동 복원 ──
    private readonly TextBlock _autoInfo = Ui.Note("", "#1a5fb4");
    private readonly CheckBox _autoCreate = new() { Content = "계정 이름만 바꾸는 대신, 백업 때 이름으로 새 로컬 계정 만들기 (사용자 폴더 경로까지 똑같이 · 재부팅 후 그 계정으로 로그인하면 자동으로 이어서 복원)", Margin = new Thickness(0, 2, 0, 2) };
    private readonly CheckBox _autoAdmins = new() { Content = "새 계정을 관리자 그룹에도 추가 (자동 이어하기가 UAC 없이 바로 실행되려면 필요)", Margin = new Thickness(20, 2, 0, 2) };
    private readonly CheckBox _autoDev = new() { Content = "개발환경 설정 파일도 복원 (VS Code·Git·PowerShell·터미널, 기존 파일은 건너뜀)", IsChecked = true, Margin = new Thickness(0, 2, 0, 2) };
    private readonly PasswordBox _apw1 = new() { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
    private readonly PasswordBox _apw2 = new() { Width = 160, Margin = new Thickness(0, 0, 8, 0) };
    private readonly StackPanel _apwRow;
    private readonly string _curAccountType;
    private readonly Dictionary<string, bool> _existsCache = new(StringComparer.OrdinalIgnoreCase);
    private AutoRestorePlan? _plan;
    private readonly string? _localSearch, _nasSearch;
    private readonly bool _isAdmin;
    private List<BackupSet> _sets = new();
    public NewPcChoice? Choice { get; private set; }

    public NewPcWindow(string? localSearch, string? nasSearch, bool isAdmin, string currentAccountType)
    {
        _localSearch = localSearch; _nasSearch = nasSearch; _isAdmin = isAdmin; _curAccountType = currentAccountType;
        _apwRow = Ui.Row(new TextBlock { Text = "임시 비밀번호: ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) }, _apw1,
                         new TextBlock { Text = "한 번 더: ", VerticalAlignment = VerticalAlignment.Center }, _apw2);
        Ui.Init(this, "새 PC 복원 — 백업된 사용자 고르기", 880, 940);
        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(Ui.Note("윈도우를 새로 설치한 PC 에서 씁니다. 백업 때 저장한 사용자·PC 이름 목록에서 사용자를 고르세요. " +
                                  "비밀번호는 백업하지 않습니다.", "#333"));

        root.Children.Add(new TextBlock { Text = "백업된 사용자", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 6, 0, 0) });
        _srcLocal.IsEnabled = localSearch is not null; _srcNas.IsEnabled = nasSearch is not null;
        _srcLocal.Checked += (_, _) => Fill(_localSearch);
        _srcNas.Checked += (_, _) => Fill(_nasSearch);
        root.Children.Add(Ui.Row(_srcLocal, _srcNas));
        root.Children.Add(_list);
        _list.SelectionChanged += (_, _) => Refresh();
        root.Children.Add(_cmp);

        // ── (v2.0.0) 자동 복원 ──
        var auto = new StackPanel();
        auto.Children.Add(Ui.Note("PC 이름·계정 이름이 백업 때와 다르면 원래 이름으로 되돌리고, 파일을 원래 위치로 복원합니다. " +
                                  "실행 전에 할 일과 되돌리기 방법을 확인창으로 보여 줍니다.", "#333"));
        auto.Children.Add(_autoInfo);
        auto.Children.Add(_autoCreate);
        auto.Children.Add(_autoAdmins);
        auto.Children.Add(_apwRow);
        auto.Children.Add(_autoDev);
        auto.Children.Add(Ui.Row(Ui.Btn("자동 복원 미리보기", (_, _) => DoAuto(true)), Ui.Btn("자동 복원 시작…", (_, _) => DoAuto(false), bold: true)));
        _autoCreate.Checked += (_, _) => Refresh(); _autoCreate.Unchecked += (_, _) => Refresh();
        root.Children.Add(new GroupBox { Header = "자동 복원 (권장) — 원래 PC 이름·계정으로", Content = auto, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(8), FontWeight = FontWeights.Bold });
        foreach (var el in auto.Children.OfType<Control>()) el.FontWeight = FontWeights.Normal;
        foreach (var el in auto.Children.OfType<TextBlock>()) el.FontWeight = FontWeights.Normal;

        root.Children.Add(new TextBlock { Text = "── 수동 (단계별로 직접 할 때) ──", Foreground = Brushes.Gray, Margin = new Thickness(0, 14, 0, 0) });

        // ── 1단계 ──
        root.Children.Add(new TextBlock { Text = "1단계 (선택 · 관리자 권한): PC 이름·계정 되살리기", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 0) });
        root.Children.Add(_rename);
        root.Children.Add(_create);
        root.Children.Add(_admins);
        root.Children.Add(Ui.Row(new TextBlock { Text = "임시 비밀번호: ", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(20, 0, 0, 0) }, _pw1,
                                 new TextBlock { Text = "한 번 더: ", VerticalAlignment = VerticalAlignment.Center }, _pw2));
        root.Children.Add(Ui.Note("임시 비밀번호는 저장·기록하지 않습니다. 그 사용자가 처음 로그인할 때 새 비밀번호로 바꾸게 됩니다.", "#555"));
        root.Children.Add(_setupInfo);
        root.Children.Add(Ui.Row(Ui.Btn("1단계 미리보기", (_, _) => DoSetup(true)), Ui.Btn("1단계 실행…", (_, _) => DoSetup(false), bold: true)));

        // ── 2단계 ──
        root.Children.Add(new TextBlock { Text = "2단계: 복원 (복원할 사용자로 로그인한 상태에서)", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 0) });
        root.Children.Add(_files);
        root.Children.Add(_dev);
        root.Children.Add(_restoreInfo);
        root.Children.Add(Ui.Row(Ui.Btn("2단계 미리보기", (_, _) => DoRestore(true)), Ui.Btn("2단계 복원 시작", (_, _) => DoRestore(false), bold: true),
                                 Ui.Btn("닫기", (_, _) => Close())));
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        (_srcLocal.IsEnabled ? _srcLocal : _srcNas).IsChecked = _srcLocal.IsEnabled || _srcNas.IsEnabled;
        if (!_srcLocal.IsEnabled && !_srcNas.IsEnabled) _cmp.Text = "⚠ USB 의 백업 폴더나 NAS 사원 폴더를 찾지 못했습니다. 메인 화면에서 백업 드라이브·NAS 설정을 확인하세요.";
    }

    private BackupSet? Sel => _list.SelectedItem is ListBoxItem { Tag: BackupSet s } ? s : null;

    private void Fill(string? searchRoot)
    {
        _list.Items.Clear();
        _sets = BackupSets.Find(searchRoot);
        foreach (var s in _sets)
        {
            var id = s.Identity;
            var line = id is null
                ? $"{s.PcName}   (사용자 정보 없음 · 마지막 백업 {s.LastBackup:yyyy-MM-dd HH:mm})"
                : $"{(id.EmployeeName.Length > 0 ? id.EmployeeName : "(사원 이름 없음)")}   사용자 {id.UserName}   PC {id.PcName}   {id.AccountLabel}" +
                  $"   마지막 백업 {s.LastBackup:yyyy-MM-dd HH:mm}{(id.AppVersion.StartsWith("(추정") ? "   (v1.8 이하 백업: 추정값)" : "")}";
            _list.Items.Add(new ListBoxItem { Content = line, Tag = s, ToolTip = s.Path });
        }
        if (_sets.Count == 0) _list.Items.Add(new ListBoxItem { Content = "(백업 없음)", IsEnabled = false });
        else _list.SelectedIndex = 0;
        Refresh();
    }

    /// <summary>고른 사용자와 지금 PC 비교 → 체크박스 사용 가능 여부·안내</summary>
    private void Refresh()
    {
        var s = Sel; var id = s?.Identity;
        var curPc = Environment.MachineName; var curUser = Environment.UserName;
        _rename.IsEnabled = _create.IsEnabled = _admins.IsEnabled = false;
        if (s is null || id is null)
        {
            _cmp.Text = s is null ? "" : "이 백업에는 사용자 정보가 없어(백업 기록에서도 찾지 못함) 1단계를 쓸 수 없습니다. 2단계 복원만 가능합니다.";
            _rename.Content = "PC 이름 바꾸기"; _create.Content = "로컬 계정 만들기";
            _rename.IsChecked = _create.IsChecked = false;
            _plan = null;
            _autoInfo.Text = s is null ? "" : "사용자 정보가 없는 백업이라 PC 이름·계정은 그대로 두고 지금 사용자 폴더로 복원합니다 (아래 2단계 사용).";
            _autoCreate.Visibility = _autoAdmins.Visibility = _apwRow.Visibility = Visibility.Collapsed;
            return;
        }
        RefreshAuto(id, curPc, curUser);
        bool samePc = string.Equals(id.PcName, curPc, StringComparison.OrdinalIgnoreCase);
        bool sameUser = string.Equals(id.UserName, curUser, StringComparison.OrdinalIgnoreCase);
        _cmp.Text = $"지금 PC: {curPc} / 로그인 사용자: {curUser}{(_isAdmin ? " (관리자 권한)" : "")}\n" +
                    $"백업:    {id.PcName} / {id.UserName} ({id.AccountLabel})   →   PC 이름 {(samePc ? "같음" : "다름")}, 사용자 {(sameUser ? "같음" : "다름")}";

        _rename.Content = samePc ? $"PC 이름 바꾸기 (이미 {id.PcName})" : $"PC 이름을 {id.PcName} 로 바꾸기 (재부팅 후 적용)";
        _rename.IsEnabled = _isAdmin && !samePc && PcSetup.ValidatePcName(id.PcName) is null;
        _rename.IsChecked = _rename.IsEnabled;
        _create.Content = sameUser ? $"로컬 계정 만들기 (지금 {id.UserName} 로 로그인 중)" : $"로컬 계정 {id.UserName} 만들기";
        _create.IsEnabled = _isAdmin && !sameUser && id.IsLocal && PcSetup.ValidateUserName(id.UserName) is null;
        _create.IsChecked = false; // 계정 만들기는 직접 켜야 함
        _admins.IsEnabled = _create.IsEnabled; _admins.IsChecked = id.WasAdmin;

        _setupInfo.Text = !_isAdmin ? "1단계는 관리자 권한이 필요합니다: exe 를 마우스 오른쪽 → [관리자 권한으로 실행]."
            : !id.IsLocal && !sameUser ? $"{id.AccountLabel}은(는) 만들 수 없습니다. Windows 설정 > 계정에서 그 계정을 추가·로그인한 뒤 2단계를 하세요."
            : "";
        _restoreInfo.Text = sameUser ? "" :
            $"⚠ 지금 로그인한 사용자({curUser})가 백업 사용자({id.UserName})와 다릅니다. 이대로 2단계를 하면 {curUser} 폴더로 복원됩니다. " +
            $"{id.UserName} 로 복원하려면 1단계로 계정을 만들고 재부팅해 그 계정으로 로그인한 뒤 다시 실행하세요.";
    }

    /// <summary>(v2.0.0) 자동 복원 계획 다시 계산 → 안내·체크박스 표시</summary>
    private void RefreshAuto(PcIdentity id, string curPc, string curUser)
    {
        bool Exists(string n)
        {
            if (!_existsCache.TryGetValue(n, out var e)) _existsCache[n] = e = PcSetup.UserExists(n);
            return e;
        }
        _plan = AutoRestore.Plan(id, curPc, curUser, _curAccountType, _isAdmin, _autoCreate.IsChecked == true, Exists);
        bool canChoose = _plan.Account is AccountAction.RenameCurrent || (_plan.Account == AccountAction.CreateNew && _curAccountType == "Local");
        _autoCreate.Visibility = canChoose ? Visibility.Visible : Visibility.Collapsed;
        bool create = _plan.Account == AccountAction.CreateNew;
        _autoAdmins.Visibility = _apwRow.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
        if (create && _autoAdmins.Tag is null) { _autoAdmins.IsChecked = true; _autoAdmins.Tag = "set"; } // 기본 켬 (이어하기가 바로 실행되도록)
        _autoInfo.Text = string.Join("\n", _plan.Describe(_autoDev.IsChecked == true))
                         + (_plan.AccountNote is not null && _plan.Account != AccountAction.KeepCurrent ? $"\n※ {_plan.AccountNote}" : "")
                         + (_plan.Blocked is not null ? $"\n⚠ {_plan.Blocked}" : "")
                         + (!_plan.NeedsSystemChange && _plan.Account == AccountAction.Same ? "\n(PC 이름·계정이 백업 때와 같아 바로 복원만 합니다)" : "");
    }

    /// <summary>(v2.0.0) 자동 복원: 확인창 → 고른 값 돌려줌 (실행은 메인 창이 함)</summary>
    private void DoAuto(bool dry)
    {
        var s = Sel; var id = s?.Identity;
        if (s is null || id is null || _plan is null) { MessageBox.Show(this, "사용자 정보가 있는 백업을 고르세요. (정보가 없는 옛 백업은 아래 2단계로 복원)", "자동 복원"); return; }
        if (_plan.Blocked is not null && !dry) { MessageBox.Show(this, _plan.Blocked, "자동 복원"); return; }
        string? pw = null;
        if (_plan.NeedsPassword && !dry)
        {
            if (_apw1.Password.Length < 4) { MessageBox.Show(this, "새 계정의 임시 비밀번호를 4자 이상 입력하세요. (첫 로그인 때 새 비밀번호로 바꿉니다)", "자동 복원"); return; }
            if (_apw1.Password != _apw2.Password) { MessageBox.Show(this, "두 비밀번호가 다릅니다.", "자동 복원"); return; }
            pw = _apw1.Password;
        }
        if (!dry)
        {
            var steps = string.Join("\n", _plan.Describe(_autoDev.IsChecked == true));
            var o = _plan.ToSetupOptions(_autoAdmins.IsChecked == true, false);
            var undo = _plan.NeedsSystemChange
                ? "\n\n되돌리기:\n" + string.Join("\n", PcSetup.Plan(id, o, Environment.MachineName, _isAdmin, Environment.UserName).Where(a => a.WillRun).Select(a => "· " + a.Undo))
                : "";
            if (MessageBox.Show(this, $"다음 순서로 자동 복원합니다.\n\n{steps}{undo}\n\n기존 파일은 덮어쓰지 않습니다. 열린 문서를 저장한 뒤 [예]를 누르세요.",
                    "자동 복원 확인", MessageBoxButton.YesNo, _plan.NeedsSystemChange ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        }
        Choice = new NewPcChoice(s, id, false, null, pw, true, false, dry, _srcNas.IsChecked == true,
                                 _plan, _autoDev.IsChecked == true, _autoAdmins.IsChecked == true);
        _apw1.Clear(); _apw2.Clear();
        DialogResult = true;
    }

    private void DoSetup(bool dry)
    {
        var s = Sel; var id = s?.Identity;
        if (s is null || id is null) { MessageBox.Show(this, "사용자 정보가 있는 백업을 고르세요.", "새 PC 복원"); return; }
        var o = new PcSetupOptions { RenamePc = _rename.IsChecked == true, CreateUser = _create.IsChecked == true, AddToAdmins = _admins.IsChecked == true, DryRun = dry };
        if (!o.RenamePc && !o.CreateUser) { MessageBox.Show(this, "1단계에서 할 일을 하나 이상 체크하세요.", "새 PC 복원"); return; }
        string? pw = null;
        if (o.CreateUser && !dry)
        {
            if (_pw1.Password.Length < 4) { MessageBox.Show(this, "임시 비밀번호를 4자 이상 입력하세요.", "새 PC 복원"); return; }
            if (_pw1.Password != _pw2.Password) { MessageBox.Show(this, "두 비밀번호가 다릅니다.", "새 PC 복원"); return; }
            pw = _pw1.Password;
        }
        if (!dry)
        {
            var plan = PcSetup.Plan(id, o, Environment.MachineName, _isAdmin);
            var text = string.Join("\n", plan.Select(a => a.WillRun ? $"· {a.Title}\n   되돌리기: {a.Undo}" : $"· (건너뜀) {a.Title}: {a.SkipReason}"));
            if (MessageBox.Show(this, $"이 PC 의 시스템 설정을 바꿉니다.\n\n{text}\n\n결과와 되돌리기 방법은 백업 폴더\\logs\\pc_setup_날짜.csv 에 남습니다. 계속할까요?",
                    "1단계 확인 — 시스템 변경", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        }
        Choice = new NewPcChoice(s, id, true, o, pw, false, false, dry, _srcNas.IsChecked == true);
        _pw1.Clear(); _pw2.Clear();
        DialogResult = true;
    }

    private void DoRestore(bool dry)
    {
        var s = Sel;
        if (s is null) { MessageBox.Show(this, "복원할 백업을 고르세요.", "새 PC 복원"); return; }
        if (_files.IsChecked != true && _dev.IsChecked != true) { MessageBox.Show(this, "2단계에서 할 일을 하나 이상 체크하세요.", "새 PC 복원"); return; }
        var id = s.Identity ?? new PcIdentity { PcName = s.PcName };
        if (!dry && _files.IsChecked == true && MessageBox.Show(this,
                $"{s.PcName} 백업을 지금 사용자({Environment.UserName}) 폴더의 원래 위치로 복원합니다.\n같은 이름 파일이 있으면 건너뜁니다(덮어쓰지 않음). 계속할까요?",
                "2단계 확인", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Choice = new NewPcChoice(s, id, false, null, null, _files.IsChecked == true, _dev.IsChecked == true, dry, _srcNas.IsChecked == true);
        DialogResult = true;
    }
}

/// <summary>
/// (v2.1.0) 사원 정리 학습 제안 창: 사원이 백업 폴더에서 여러 번 지운 원본 폴더 목록 → 앞으로 뺄 폴더 체크.
/// 체크 안 한 폴더는 다시 묻지 않음. 이미 백업된 파일은 건드리지 않음(다음 백업부터 적용)
/// </summary>
internal sealed class FolderSuggestWindow : Window
{
    private readonly List<(CheckBox Box, string Folder)> _items = new();
    public List<string> Chosen { get; } = new();
    public List<string> Declined { get; } = new();

    public FolderSuggestWindow(List<(string Folder, int Count)> list)
    {
        Ui.Init(this, "앞으로 뺄 폴더 고르기 (사원 정리 학습)", 720, 460);
        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(Ui.Note("백업 폴더에서 아래 원본 폴더의 파일을 여러 번 정리(삭제)했습니다. 앞으로 이 폴더를 통째로 백업하지 않을까요?\n" +
                                  "체크한 폴더만 다음 백업부터 뺍니다. 체크하지 않은 폴더는 다시 묻지 않습니다. 이미 백업된 파일은 그대로 둡니다.", "#333"));
        var panel = new StackPanel();
        foreach (var (f, n) in list)
        {
            var cb = new CheckBox { Content = $"{f}   (정리 {n}건)", Margin = new Thickness(0, 3, 0, 3) };
            _items.Add((cb, f));
            panel.Children.Add(cb);
        }
        root.Children.Add(new ScrollViewer { Content = panel, Height = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        root.Children.Add(Ui.Row(Ui.Btn("확인", (_, _) =>
        {
            foreach (var (b, f) in _items) (b.IsChecked == true ? Chosen : Declined).Add(f);
            DialogResult = true;
        }, bold: true), Ui.Btn("나중에", (_, _) => Close())));
        Content = root;
    }
}
