using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RoBIM.Manager.Core;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfColor = System.Windows.Media.Color;
using WpfDragDrop = System.Windows.DragDrop;
using WpfDragEventArgs = System.Windows.DragEventArgs;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfMessageBox = System.Windows.MessageBox;
using WpfMouseEventArgs = System.Windows.Input.MouseEventArgs;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfPanel = System.Windows.Controls.Panel;
using WpfPoint = System.Windows.Point;
using WpfTreeView = System.Windows.Controls.TreeView;

namespace RoBIM.Manager;

public partial class Manager2Window : Window
{
    private readonly ManagerBackend backend;
    private string currentHost = "revit";
    private string currentNav = "tools";
    private string toolFilter = "all";
    private bool syncUi;
    private bool ribbonDirty;
    private bool cardStatusTint = true;

    private List<RibbonTool> ribbonTools = [];
    private readonly List<RibbonTabModel> ribbonTabs = [];
    private int selectedTabIndex;
    private object? selectedRibbonItem;
    private WpfPoint dragStartPoint;
    private object? dragPayload;
    private object? activeDragPayload;
    private TreeViewItem? highlightedTreeTarget;
    private bool treeInsertAfter;
    private Window? dragGhost;
    private DispatcherTimer? dragGhostTimer;
    private int hoverTabIndex = -1;
    private long hoverTabEnteredMs;
    private readonly Dictionary<string, string> loaderSelectedChannel = new(StringComparer.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Win32Point pt);

    private sealed class RibbonTabModel(string name)
    {
        public string Name { get; set; } = name;
        public List<RibbonPanelModel> Panels { get; } = [];
    }

    private sealed class RibbonPanelModel(string name)
    {
        public string Name { get; set; } = name;
        public List<object> Items { get; } = [];
    }

    private sealed class RibbonStackModel(string id, int rows)
    {
        public string Id { get; } = id;
        public int Rows { get; set; } = rows;
        public List<RibbonPlacement> Children { get; } = [];
    }

    internal Manager2Window(ManagerBackend backend)
    {
        this.backend = backend;
        this.backend.OwnerWindow = this;
        InitializeComponent();
        try
        {
            using var stream = typeof(ManagerBackend).Assembly.GetManifestResourceStream("RoBIM.Manager.AppIcon.ico");
            if (stream is not null) Icon = BitmapFrame.Create(stream);
        }
        catch (Exception) { }

        backend.BackendChanged += () => Dispatcher.BeginInvoke(RefreshAllViews);
        LoadUiPreferences();
        ToolsCardsPanel.SizeChanged += (_, _) => UpdateToolsCardWidths();
        backend.ManagerUpdateProgressChanged += (pct, text) => Dispatcher.BeginInvoke(() => ApplyManagerUpdateProgress(pct, text));
        backend.ModernDeviceLoginRequested = ShowModernDeviceLoginAsync;
        backend.OpenModernUiRequested = () => Dispatcher.BeginInvoke(ActivateFromSingleInstance);
        Loaded += async (_, _) =>
        {
            await backend.StartHiddenBackendAsync();
            LoadRibbonState();
            RefreshAllViews();
        };
        Closing += (_, e) =>
        {
            if (backend.IsBusy)
            {
                e.Cancel = true;
                WpfMessageBox.Show(this, "작업이 끝난 뒤 닫아 주십시오.", Title);
                return;
            }
            if (!backend.IsExitRequested)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            backend.CloseBackend();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && CardDetailOverlay.Visibility == Visibility.Visible)
            {
                CloseCardDetailModal();
                e.Handled = true;
            }
        };
    }

    internal void ActivateFromSingleInstance()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ShowInTaskbar = true;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void RefreshAllViews()
    {
        syncUi = true;
        try
        {
            var locked = !backend.IsAccessAllowed;
            LoginOverlay.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            if (locked)
            {
                RenderLoginOverlay();
                return;
            }
            UpdateRail();
            UpdateHeader();
            if (currentNav == "tools") RenderToolsView();
            else if (currentNav == "ribbon") RenderRibbonView();
            else if (currentNav == "loaders") RenderLoadersView();
            else RenderAccountView();
            BottomStatusText.Text = backend.FooterSummaryText;
        }
        finally { syncUi = false; }
    }

    private void RenderLoginOverlay()
    {
        var busy = backend.IsBusy;
        LoginPrimaryBtn.IsEnabled = !busy;
        LoginSavedBtn.IsEnabled = !busy;
        LoginAutoLoginCheck.IsChecked = backend.AutoLoginChecked;
        LoginMessageText.Text = backend.LoginProgress ?? (busy ? "GitHub 로그인과 팀 권한을 확인하고 있습니다…" : backend.AccountSummaryText);
        LoginVersionText.Text = $"Add-in Manager · v{backend.ManagerProductVersion}";
        LoginUpdateStatusText.Text = backend.ManagerUpdateStatusText;
        LoginUpdateCheckBtn.IsEnabled = !busy && !backend.IsCheckingManagerUpdate;
        SyncManagerUpdateControls(LoginUpdateNowBtn, LoginUpdateProgress, LoginUpdateStatusText);
    }

    private void ApplyManagerUpdateProgress(double? pct, string text)
    {
        LoginUpdateStatusText.Text = text;
        ManagerUpdateStatusLabel.Text = text;
        foreach (var bar in new[] { LoginUpdateProgress, AccountUpdateProgress })
        {
            bar.Visibility = Visibility.Visible;
            bar.IsIndeterminate = pct is null;
            if (pct is not null) bar.Value = pct.Value;
        }
        SyncManagerUpdateControls(LoginUpdateNowBtn, LoginUpdateProgress, LoginUpdateStatusText);
        SyncManagerUpdateControls(InstallManagerUpdateBtn, AccountUpdateProgress, ManagerUpdateStatusLabel);
    }

    private void SyncManagerUpdateControls(WpfButton actionBtn, System.Windows.Controls.ProgressBar bar, TextBlock statusLbl)
    {
        var ready = backend.IsManagerUpdateReadyToRestart;
        var downloading = backend.IsCheckingManagerUpdate;
        var hasOffer = backend.HasPendingManagerUpdate;
        InstallManagerTestBtn.Visibility = !ready && backend.OptionalManagerTestVersion != null ? Visibility.Visible : Visibility.Collapsed;
        InstallManagerTestBtn.IsEnabled = !backend.IsBusy && !downloading;
        actionBtn.Visibility = (hasOffer || ready) ? Visibility.Visible : Visibility.Collapsed;
        actionBtn.IsEnabled = !backend.IsBusy && !downloading;
        actionBtn.Content = ready ? "지금 재시작" : downloading ? "다운로드 중…" : "Manager 업데이트";
        if (ready)
        {
            bar.Visibility = Visibility.Visible;
            bar.IsIndeterminate = false;
            bar.Value = 100;
        }
        else if (!downloading)
        {
            bar.Visibility = Visibility.Collapsed;
        }
        statusLbl.Text = backend.ManagerUpdateStatusText;
    }

    private void UpdateRail()
    {
        var isProgramScoped = currentNav is "tools" or "ribbon";
        RailHostSection.Visibility = isProgramScoped ? Visibility.Visible : Visibility.Collapsed;

        void StyleHostBtn(WpfButton btn, bool active)
        {
            btn.Background = active ? new SolidColorBrush(WpfColor.FromRgb(37, 99, 235)) : WpfBrushes.Transparent;
            btn.BorderBrush = active ? new SolidColorBrush(WpfColor.FromRgb(59, 130, 246)) : new SolidColorBrush(WpfColor.FromRgb(51, 65, 85));
            btn.Foreground = active ? WpfBrushes.White : new SolidColorBrush(WpfColor.FromRgb(203, 213, 225));
        }
        StyleHostBtn(HostRevitBtn, currentHost == "revit");
        StyleHostBtn(HostCadBtn, currentHost == "autocad");
        StyleHostBtn(HostNavisBtn, currentHost == "navisworks");

        void StyleNavBtn(WpfButton btn, bool active)
        {
            btn.Background = active ? new SolidColorBrush(WpfColor.FromRgb(51, 65, 85)) : WpfBrushes.Transparent;
            btn.Foreground = active ? WpfBrushes.White : new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        StyleNavBtn(NavToolsBtn, currentNav == "tools");
        StyleNavBtn(NavRibbonBtn, currentNav == "ribbon");
        StyleNavBtn(NavLoadersBtn, currentNav == "loaders");
        RailAccountSettingsBtn.Background = currentNav == "account"
            ? new SolidColorBrush(WpfColor.FromRgb(51, 65, 85))
            : WpfBrushes.Transparent;
        RailAccountSettingsBtn.Foreground = currentNav == "account"
            ? WpfBrushes.White
            : new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));

        NavToolsBtn.IsEnabled = backend.IsAccessAllowed;
        NavRibbonBtn.IsEnabled = backend.IsAccessAllowed;
        NavLoadersBtn.IsEnabled = backend.IsAccessAllowed;

        RailUserText.Text = backend.IsSignedIn ? backend.ConnectedLogin : "로그인 필요";
        RailRoleText.Text = backend.IsTestAllowed
            ? (backend.AllowPrereleaseChecked ? "TEST 수신 켜짐" : "TEST 권한 보유")
            : (backend.IsAccessAllowed ? "정식(Stable) 사용자" : "권한 확인 필요");

        ToolsView.Visibility = currentNav == "tools" ? Visibility.Visible : Visibility.Collapsed;
        RibbonView.Visibility = currentNav == "ribbon" ? Visibility.Visible : Visibility.Collapsed;
        LoadersView.Visibility = currentNav == "loaders" ? Visibility.Visible : Visibility.Collapsed;
        AccountView.Visibility = currentNav == "account" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHeader()
    {
        var isProgramScoped = currentNav is "tools" or "ribbon";
        var hostTitle = currentHost == "autocad" ? "AutoCAD" : currentHost == "navisworks" ? "Navisworks" : "Revit";
        var navTitle = currentNav switch { "tools" => "도구 카탈로그", "ribbon" => "리본 편집기", "loaders" => "호스트 로더", _ => "계정 · 설정" };
        HeaderTitle.Text = isProgramScoped ? $"{hostTitle} · {navTitle}" : navTitle;

        HeaderBadge.Visibility = isProgramScoped ? Visibility.Visible : Visibility.Collapsed;
        if (isProgramScoped)
        {
            if (currentHost == "revit")
            {
                var count = backend.RevitSessionCount;
                HeaderBadgeText.Text = count > 0 ? $"Revit 연결됨 ({count}개 세션)" : "Revit 미실행";
                HeaderBadge.Background = new SolidColorBrush(count > 0 ? WpfColor.FromRgb(220, 252, 231) : WpfColor.FromRgb(241, 245, 249));
                HeaderBadgeText.Foreground = new SolidColorBrush(count > 0 ? WpfColor.FromRgb(22, 101, 52) : WpfColor.FromRgb(71, 85, 105));
            }
            else if (currentHost == "autocad")
            {
                var cad = backend.GetLoaderStatus(Catalog.Cad);
                HeaderBadgeText.Text = cad.Managed ? $"CAD 로더 v{cad.Version}" : "CAD 로더 미설치";
                HeaderBadge.Background = new SolidColorBrush(cad.Managed ? WpfColor.FromRgb(220, 252, 231) : WpfColor.FromRgb(241, 245, 249));
                HeaderBadgeText.Foreground = new SolidColorBrush(cad.Managed ? WpfColor.FromRgb(22, 101, 52) : WpfColor.FromRgb(71, 85, 105));
            }
            else
            {
                HeaderBadgeText.Text = "확장 예정";
                HeaderBadge.Background = new SolidColorBrush(WpfColor.FromRgb(241, 245, 249));
                HeaderBadgeText.Foreground = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105));
            }
        }

        var showBatch = currentNav == "tools" && currentHost is "revit" or "autocad" && backend.IsAccessAllowed;
        HeaderBatchUpdateBtn.Visibility = showBatch ? Visibility.Visible : Visibility.Collapsed;
        HeaderRefreshBtn.Visibility = currentNav is "tools" or "ribbon" or "loaders" ? Visibility.Visible : Visibility.Collapsed;
        var scopedRefresh = (currentNav is "tools" or "ribbon") && (currentHost is "revit" or "autocad");
        HeaderRefreshBtn.IsEnabled = !backend.IsBusy && (scopedRefresh || currentNav == "loaders");
        HeaderRefreshBtn.ToolTip = scopedRefresh ? "빠른 새로고침 · 현재 프로그램의 정식 및 TEST 버전 확인" : "호스트 로더 확인";
        HeaderRefreshBtn.Margin = new Thickness(0, 0, scopedRefresh ? 0 : 8, 0);
        RefreshMenuBtn.Visibility = scopedRefresh ? Visibility.Visible : Visibility.Collapsed;
        RefreshMenuBtn.IsEnabled = !backend.IsBusy;
        HeaderLogsBtn.IsEnabled = !backend.IsBusy;
        HeaderManualReloadBtn.Visibility = isProgramScoped && currentHost == "revit" && backend.IsAccessAllowed ? Visibility.Visible : Visibility.Collapsed;
        HeaderManualReloadBtn.IsEnabled = !backend.IsBusy;
        if (showBatch)
        {
            var batchCount = backend.GetBatchUpdateCount(currentHost);
            HeaderBatchUpdateBtn.Content = batchCount > 0 ? $"일괄 업데이트 ({batchCount})" : "일괄 업데이트";
            HeaderBatchUpdateBtn.IsEnabled = !backend.IsBusy && batchCount > 0;
        }
    }

    private void RenderToolsView()
    {
        ToolSearchHint.Visibility = string.IsNullOrEmpty(ToolSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        FilterTestBtn.Visibility = backend.IsTestAllowed ? Visibility.Visible : Visibility.Collapsed;
        ToolsCadConfigBtn.Visibility = currentHost == "autocad" ? Visibility.Visible : Visibility.Collapsed;
        ToolsCadConfigBtn.IsEnabled = !backend.IsBusy && backend.IsCadHostConfigurable;

        void StyleFilter(WpfButton b, bool active)
        {
            b.Background = active ? new SolidColorBrush(WpfColor.FromRgb(30, 91, 166)) : WpfBrushes.White;
            b.Foreground = active ? WpfBrushes.White : new SolidColorBrush(WpfColor.FromRgb(30, 41, 59));
            b.BorderBrush = active ? new SolidColorBrush(WpfColor.FromRgb(30, 91, 166)) : new SolidColorBrush(WpfColor.FromRgb(203, 213, 225));
        }
        StyleFilter(FilterAllBtn, toolFilter == "all");
        StyleFilter(FilterInstalledBtn, toolFilter == "installed");
        StyleFilter(FilterStableBtn, toolFilter == "stable");
        StyleFilter(FilterTestBtn, toolFilter == "test");
        StyleFilter(FilterUninstalledBtn, toolFilter == "uninstalled");
        StyleFilter(FilterUpdateBtn, toolFilter == "update");

        ToolsCardsPanel.Children.Clear();
        if (currentHost == "navisworks")
        {
            ToolsEmptyNotice.Text = "Navisworks 도구 카탈로그는 향후 호스트 연동 시 여기에 표시됩니다.";
            ToolsEmptyNotice.Visibility = Visibility.Visible;
            return;
        }

        var query = ToolSearchBox.Text.Trim();
        var filtered = backend.GetCardsForHost(currentHost).Where(c =>
        {
            var installed = c.Selected || c.Pending;
            if (toolFilter == "installed" && !installed) return false;
            if (toolFilter == "stable" && (!installed || c.SelectedChannel == "test")) return false;
            if (toolFilter == "test" && (!installed || c.SelectedChannel != "test")) return false;
            if (toolFilter == "uninstalled" && installed) return false;
            if (toolFilter == "update" && !backend.MatchesUpdateFilter(c)) return false;
            return MatchesKoreanSearch(c.Title + " " + c.Description, query);
        });

        var cards = ToolSortBox.SelectedIndex switch
        {
            1 => filtered.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            2 => filtered.OrderByDescending(c => c.Selected || c.Pending).ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            3 => filtered.OrderByDescending(c => backend.MatchesUpdateFilter(c)).ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            _ => filtered.ToArray()
        };

        ToolsEmptyNotice.Text = "조건에 맞는 도구가 없습니다.";
        ToolsEmptyNotice.Visibility = cards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var card in cards)
            ToolsCardsPanel.Children.Add(BuildToolCard(card));
        UpdateToolsCardWidths();
    }

    private void UpdateToolsCardWidths()
    {
        var avail = ToolsScrollViewer.ViewportWidth > 0 ? ToolsScrollViewer.ViewportWidth - 40 : ToolsCardsPanel.ActualWidth;
        if (avail <= 0) return;
        ToolsCardsPanel.Columns = Math.Max(1, (int)((avail + 14) / 290));
    }

    private Border BuildToolCard(ManagerBackend.ButtonCard card)
    {
        var permitted = backend.IsRepositoryPermitted(card);
        var appearance = backend.GetCardAppearance(card);
        var isLegacy = backend.IsLegacyNativeCard(card);
        var testVersion = backend.TestVersionForCard(card);
        var hasNewTest = testVersion is not null;
        var updateOffer = backend.GetUpdateOfferForCard(card);
        var hasUpdate = appearance.Update || updateOffer is not null;

        var cardBgColor = !cardStatusTint || !card.Selected
            ? WpfColor.FromRgb(255, 255, 255)
            : !permitted
                ? WpfColor.FromRgb(254, 242, 242)
                : isLegacy || hasUpdate || (card.Selected && hasNewTest)
                    ? WpfColor.FromRgb(255, 251, 235)
                    : card.SelectedChannel == "test"
                        ? WpfColor.FromRgb(245, 243, 255)
                        : WpfColor.FromRgb(236, 253, 245);
        var cardBorderColor = !cardStatusTint || !card.Selected
            ? WpfColor.FromRgb(226, 232, 240)
            : !permitted
                ? WpfColor.FromRgb(252, 165, 165)
                : isLegacy || hasUpdate || (card.Selected && hasNewTest)
                    ? WpfColor.FromRgb(252, 211, 77)
                    : card.SelectedChannel == "test"
                        ? WpfColor.FromRgb(196, 181, 253)
                        : WpfColor.FromRgb(110, 231, 183);

        var border = new Border
        {
            MinHeight = 152,
            Margin = new Thickness(0, 0, 14, 14),
            Padding = new Thickness(16),
            Background = new SolidColorBrush(cardBgColor),
            BorderBrush = new SolidColorBrush(cardBorderColor),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = "클릭하여 전체 설명 보기"
        };
        border.MouseLeftButtonUp += (_, _) => OpenCardDetailModal(card, border);

        var root = new DockPanel { LastChildFill = true };

        // Bottom status + action bar
        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);

        var badgeBg = !permitted
            ? WpfColor.FromRgb(254, 226, 226)
            : isLegacy
                ? WpfColor.FromRgb(254, 243, 199)
                : card.Selected
                    ? (hasUpdate ? WpfColor.FromRgb(254, 243, 199) : WpfColor.FromRgb(220, 252, 231))
                    : (card.Channel == "test" ? WpfColor.FromRgb(237, 233, 254) : WpfColor.FromRgb(241, 245, 249));
        var badgeFg = !permitted
            ? WpfColor.FromRgb(185, 28, 28)
            : isLegacy
                ? WpfColor.FromRgb(146, 64, 14)
                : card.Selected
                    ? (hasUpdate ? WpfColor.FromRgb(146, 64, 14) : WpfColor.FromRgb(22, 101, 52))
                    : (card.Channel == "test" ? WpfColor.FromRgb(109, 40, 217) : WpfColor.FromRgb(71, 85, 105));
        var badgeLabel = !permitted
            ? (card.Selected ? $"● 설치됨 (권한 제한)" : "권한 필요")
            : isLegacy
                ? "▲ 전환 필요"
                : card.Selected
                    ? (hasUpdate ? $"▲ {card.SelectedVersion} → {updateOffer?.Version ?? "업데이트"}" : $"● 설치됨 · {card.SelectedVersion}")
                    : (card.Channel == "test" ? "◆ TEST" : card.Pending ? "◷ 준비됨" : "○ 미설치");

        var badge = new Border { Background = new SolidColorBrush(badgeBg), CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 3, 8, 3), VerticalAlignment = VerticalAlignment.Center };
        badge.Child = new TextBlock { Text = badgeLabel, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(badgeFg) };
        if (card.Selected && hasNewTest)
        {
            DockPanel.SetDock(badge, Dock.Top);
            badge.HorizontalAlignment = WpfHorizontalAlignment.Left;
            badge.Margin = new Thickness(0, 0, 0, 6);
        }
        else DockPanel.SetDock(badge, Dock.Left);
        bottom.Children.Add(badge);

        var btnStack = new WrapPanel { Orientation = WpfOrientation.Horizontal, HorizontalAlignment = WpfHorizontalAlignment.Right };
        if (!permitted)
        {
            if (card.Selected)
            {
                var remBtn = new WpfButton { Content = "제거", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12, IsEnabled = !backend.IsBusy };
                remBtn.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, false), "도구 제거");
                btnStack.Children.Add(remBtn);
            }
            else
            {
                btnStack.Children.Add(new WpfButton { Content = "권한 필요", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12, IsEnabled = false });
            }
        }
        else if (isLegacy)
        {
            var convBtn = new WpfButton { Content = "전환하기", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12, IsEnabled = !backend.IsBusy };
            convBtn.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true), "Reload 방식 전환");
            btnStack.Children.Add(convBtn);
        }
        else if (card.Kind == ManagerBackend.ButtonKind.Discover)
        {
            var loadBtn = new WpfButton { Content = "목록 확인", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12, IsEnabled = !backend.IsBusy };
            loadBtn.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card), "목록 확인");
            btnStack.Children.Add(loadBtn);
        }
        else
        {
            if (hasUpdate)
            {
                var targetChannel = updateOffer?.Channel is "test" or "stable" ? updateOffer.Channel : (card.SelectedChannel == "test" ? "test" : "stable");
                var updLabel = targetChannel == "stable" && card.SelectedChannel == "test" ? "정식 업데이트" : "업데이트";
                var updBtn = new WpfButton { Content = updLabel, Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0), FontSize = 12, IsEnabled = !backend.IsBusy };
                updBtn.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, targetChannel), "도구 업데이트");
                btnStack.Children.Add(updBtn);
            }
            if (!card.Selected)
            {
                var instBtn = new WpfButton { Content = card.Channel == "test" ? "TEST 설치" : "설치하기", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12, IsEnabled = !backend.IsBusy };
                instBtn.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, card.Channel == "test" ? "test" : "stable"), "도구 설치");
                btnStack.Children.Add(instBtn);
            }
            else
            {
                if (hasNewTest && card.SelectedChannel != "test")
                {
                    var testBtn = new WpfButton { Content = "TEST 설치", ToolTip = $"TEST {testVersion} 버전으로 전환", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 6, 0), FontSize = 12, IsEnabled = !backend.IsBusy };
                    testBtn.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, "test"), "TEST 설치");
                    btnStack.Children.Add(testBtn);
                }
                var remBtn = new WpfButton { Content = "제거", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12, IsEnabled = !backend.IsBusy };
                remBtn.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, false), "도구 제거");
                btnStack.Children.Add(remBtn);
            }
        }

        var moreBtn = new WpfButton { Content = "···", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(6, 0, 0, 0), FontSize = 12 };
        moreBtn.Click += (_, _) => OpenCardContextMenu(moreBtn, card, permitted);
        btnStack.Children.Add(moreBtn);
        bottom.Children.Add(btnStack);
        root.Children.Add(bottom);

        // Top header + description
        var body = new StackPanel();
        if (card.Selected && hasNewTest)
            body.Children.Add(new TextBlock { Text = $"TEST {testVersion} 업데이트 가능", FontSize = 12,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(109, 40, 217)), Margin = new Thickness(0, 0, 0, 5) });
        var topRow = new StackPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var iconBox = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(WpfColor.FromRgb(241, 245, 249)), Margin = new Thickness(0, 0, 10, 0) };
        var bmp = LoadIconBitmap(card.Icon);
        if (bmp is not null)
            iconBox.Child = new System.Windows.Controls.Image { Source = bmp, Width = 24, Height = 24, Stretch = Stretch.Uniform };
        else
            iconBox.Child = new TextBlock { Text = card.Title.Length > 0 ? card.Title[..1] : "R", FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(WpfColor.FromRgb(30, 91, 166)), HorizontalAlignment = WpfHorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        topRow.Children.Add(iconBox);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = card.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(WpfColor.FromRgb(15, 23, 42)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240 });
        titleStack.Children.Add(new TextBlock { Text = card.Group, FontSize = 11, Foreground = new SolidColorBrush(WpfColor.FromRgb(100, 116, 139)), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 240 });
        topRow.Children.Add(titleStack);
        body.Children.Add(topRow);

        body.Children.Add(new TextBlock
        {
            Text = card.Description,
            FontSize = 12,
            Foreground = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105)),
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 36,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        root.Children.Add(body);
        border.Child = root;
        return border;
    }

    private static void PopulatePanelFromLayout(RibbonPanelModel pm, RibbonPanelLayout panel)
    {
        var stacks = new Dictionary<string, RibbonStackModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var btn in panel.Buttons)
        {
            if (btn.Stack is { } sid)
            {
                if (!stacks.TryGetValue(sid, out var st))
                {
                    st = new RibbonStackModel(sid, btn.StackRows > 0 ? btn.StackRows : 2);
                    stacks[sid] = st;
                    pm.Items.Add(st);
                }
                st.Children.Add(btn);
            }
            else
            {
                pm.Items.Add(btn);
            }
        }
    }

    private void LoadRibbonState()
    {
        ribbonTools = backend.GetRibbonToolsForHost(currentHost).ToList();
        var layout = backend.LoadRibbonLayoutForHost(currentHost);
        ribbonTabs.Clear();
        foreach (var tab in layout.Tabs)
        {
            var tm = new RibbonTabModel(tab.Name);
            foreach (var panel in tab.Panels)
            {
                var pm = new RibbonPanelModel(panel.Name);
                PopulatePanelFromLayout(pm, panel);
                tm.Panels.Add(pm);
            }
            ribbonTabs.Add(tm);
        }
        if (ribbonTabs.Count == 0) ribbonTabs.Add(new RibbonTabModel("RoBIM 도구"));
        selectedTabIndex = Math.Clamp(selectedTabIndex, 0, ribbonTabs.Count - 1);
        ribbonDirty = false;
    }

    private RibbonLayout SnapshotRibbonLayout()
    {
        var hostName = currentHost == "autocad" ? "AutoCAD" : currentHost == "navisworks" ? "Navisworks" : "Revit";
        var tabs = ribbonTabs.Select(t => new RibbonTabLayout(t.Name.Trim(), t.Panels.Select(p =>
        {
            var list = new List<RibbonPlacement>();
            foreach (var item in p.Items)
            {
                if (item is RibbonPlacement rp) list.Add(rp with { Size = "Large", Stack = null, StackRows = 0 });
                else if (item is RibbonStackModel st)
                {
                    if (st.Children.Count != st.Rows) throw new IOException($"{st.Rows}단 묶음({p.Name})에 버튼을 {st.Rows}개 넣으세요.");
                    list.AddRange(st.Children.Select(c => c with { Size = "Small", Stack = st.Id, StackRows = st.Rows }));
                }
            }
            return new RibbonPanelLayout(p.Name.Trim(), list.ToArray());
        }).ToArray())).ToArray();
        var layout = new RibbonLayout(1, hostName, tabs);
        RibbonLayouts.Validate(layout);
        return layout;
    }

    private void RenderRibbonView()
    {
        var editableHost = currentHost is "revit" or "autocad";
        var canAct = !backend.IsBusy && editableHost;
        RibbonApplyBtn.Content = currentHost == "autocad" ? "AutoCAD 적용" : currentHost == "navisworks" ? "Navisworks 저장" : "Revit 적용";
        RibbonApplyBtn.IsEnabled = !backend.IsBusy;
        RibbonReloadBtn.IsEnabled = !backend.IsBusy;
        RibbonDefaultsBtn.IsEnabled = !backend.IsBusy;
        RibbonImportBtn.IsEnabled = !backend.IsBusy;
        RibbonExportBtn.IsEnabled = !backend.IsBusy;
        RibbonRecoverBtn.Visibility = currentHost == "revit" ? Visibility.Visible : Visibility.Collapsed;
        RibbonRecoverBtn.IsEnabled = canAct;
        RibbonCheckResultBtn.Visibility = currentHost == "revit" ? Visibility.Visible : Visibility.Collapsed;
        RibbonCheckResultBtn.IsEnabled = canAct;

        RenderRibbonTabsAndStrip();
        RefreshRibbonBank();
        RefreshRibbonTree();
        RefreshRibbonInspector();
    }

    private void RenderRibbonTabsAndStrip()
    {
        RibbonTabsHost.Children.Clear();
        for (var i = 0; i < ribbonTabs.Count; i++)
        {
            var idx = i;
            var tab = ribbonTabs[i];
            var active = i == selectedTabIndex;
            var btn = new WpfButton
            {
                Content = tab.Name,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 3, 0),
                Background = active ? WpfBrushes.White : new SolidColorBrush(WpfColor.FromRgb(226, 232, 240)),
                Foreground = active ? new SolidColorBrush(WpfColor.FromRgb(30, 91, 166)) : new SolidColorBrush(WpfColor.FromRgb(71, 85, 105)),
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                BorderThickness = new Thickness(1, 1, 1, 0),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                AllowDrop = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var normalBg = btn.Background;
            var normalBorder = btn.BorderBrush;
            btn.Click += (_, _) =>
            {
                if (active && ReferenceEquals(selectedRibbonItem, tab))
                {
                    BeginInlineRename(btn, tab);
                    return;
                }
                selectedTabIndex = idx;
                selectedRibbonItem = tab;
                RenderRibbonView();
            };
            btn.MouseDoubleClick += (_, e) => { e.Handled = true; BeginInlineRename(btn, tab); };
            btn.DragOver += (_, e) =>
            {
                if (!e.Data.GetDataPresent("RoBIM.RibbonItem")) { e.Effects = System.Windows.DragDropEffects.None; e.Handled = true; return; }
                e.Effects = System.Windows.DragDropEffects.Move;
                btn.Background = new SolidColorBrush(WpfColor.FromRgb(219, 234, 254));
                btn.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(37, 99, 235));
                if (!active)
                {
                    if (hoverTabIndex != idx)
                    {
                        hoverTabIndex = idx;
                        hoverTabEnteredMs = Environment.TickCount64;
                    }
                    else if (Environment.TickCount64 - hoverTabEnteredMs >= 400)
                    {
                        hoverTabIndex = -1;
                        selectedTabIndex = idx;
                        RenderRibbonTabsAndStrip();
                    }
                }
                e.Handled = true;
            };
            btn.DragLeave += (_, _) =>
            {
                btn.Background = normalBg;
                btn.BorderBrush = normalBorder;
                if (hoverTabIndex == idx) hoverTabIndex = -1;
            };
            btn.Drop += (_, e) =>
            {
                btn.Background = normalBg;
                btn.BorderBrush = normalBorder;
                hoverTabIndex = -1;
                if (e.Data.GetData("RoBIM.RibbonItem") is { } payload)
                {
                    MoveRibbonPayloadToTab(payload, tab);
                    selectedTabIndex = idx;
                    ribbonDirty = true;
                    RenderRibbonView();
                }
            };
            RibbonTabsHost.Children.Add(btn);
        }
        var addTabBtn = new WpfButton { Content = "＋ 새 탭", Padding = new Thickness(8, 5, 8, 5), Style = (Style)FindResource("SecondaryButton"), FontSize = 11, Margin = new Thickness(4, 0, 0, 3) };
        addTabBtn.Click += (_, _) =>
        {
            var newTab = new RibbonTabModel(UniqueTabName("새 탭"));
            newTab.Panels.Add(new RibbonPanelModel("도구"));
            ribbonTabs.Add(newTab);
            selectedTabIndex = ribbonTabs.Count - 1;
            selectedRibbonItem = newTab;
            ribbonDirty = true;
            RenderRibbonView();
        };
        RibbonTabsHost.Children.Add(addTabBtn);

        RibbonStripHost.Children.Clear();
        if (selectedTabIndex >= 0 && selectedTabIndex < ribbonTabs.Count)
        {
            var currentTab = ribbonTabs[selectedTabIndex];
            foreach (var panel in currentTab.Panels)
                RibbonStripHost.Children.Add(BuildPreviewPanel(panel));
        }
    }

    private Border BuildPreviewPanel(RibbonPanelModel panel)
    {
        var card = new Border
        {
            Background = WpfBrushes.White,
            BorderBrush = new SolidColorBrush(selectedRibbonItem == panel ? WpfColor.FromRgb(30, 91, 166) : WpfColor.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(selectedRibbonItem == panel ? 2 : 1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6),
            Margin = new Thickness(0, 0, 8, 0),
            AllowDrop = true
        };
        card.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent("RoBIM.RibbonItem")) { e.Effects = System.Windows.DragDropEffects.None; e.Handled = true; return; }
            e.Effects = System.Windows.DragDropEffects.Move;
            var after = e.GetPosition(card).X >= card.ActualWidth / 2;
            ShowPreviewInsertionBar(card, horizontalBar: false, after: after);
            e.Handled = true;
        };
        card.DragLeave += (_, _) => HidePreviewInsertionBar();
        card.Drop += (_, e) =>
        {
            var after = e.GetPosition(card).X >= card.ActualWidth / 2;
            HidePreviewInsertionBar();
            if (e.Data.GetData("RoBIM.RibbonItem") is { } payload)
            {
                if (payload is RibbonPanelModel)
                    MoveRibbonPayloadToPanel(payload, panel, panel, after);
                else
                    MoveRibbonPayloadToPanel(payload, panel, after ? null : panel.Items.FirstOrDefault(), after: false);
                ribbonDirty = true;
                RenderRibbonView();
                e.Handled = true;
            }
        };

        var stack = new StackPanel();
        var itemsRow = new StackPanel { Orientation = WpfOrientation.Horizontal, MinHeight = 76 };
        foreach (var item in panel.Items)
        {
            if (item is RibbonPlacement rp)
            {
                if (rp.Kind == "Separator")
                {
                    var isSel = ReferenceEquals(selectedRibbonItem, rp);
                    var sep = new Border
                    {
                        Width = 11,
                        Height = 68,
                        Background = new SolidColorBrush(isSel ? WpfColor.FromRgb(219, 234, 254) : WpfColor.FromArgb(0, 0, 0, 0)),
                        BorderBrush = new SolidColorBrush(isSel ? WpfColor.FromRgb(30, 91, 166) : WpfColor.FromArgb(0, 0, 0, 0)),
                        BorderThickness = new Thickness(isSel ? 1 : 0),
                        CornerRadius = new CornerRadius(3),
                        AllowDrop = true,
                        Tag = rp,
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    sep.Child = new Border { Width = 2, Background = new SolidColorBrush(isSel ? WpfColor.FromRgb(30, 91, 166) : WpfColor.FromRgb(203, 213, 225)), Margin = new Thickness(4, 4, 4, 4) };
                    WireRibbonDraggable(sep, rp);
                    sep.DragOver += (_, e) =>
                    {
                        if (!e.Data.GetDataPresent("RoBIM.RibbonItem")) { e.Effects = System.Windows.DragDropEffects.None; e.Handled = true; return; }
                        e.Effects = System.Windows.DragDropEffects.Move;
                        if (!ReferenceEquals(activeDragPayload, rp))
                        {
                            var after = e.GetPosition(sep).X >= sep.ActualWidth / 2;
                            ShowPreviewInsertionBar(sep, horizontalBar: false, after: after);
                        }
                        e.Handled = true;
                    };
                    sep.Drop += (_, e) =>
                    {
                        var after = e.GetPosition(sep).X >= sep.ActualWidth / 2;
                        HidePreviewInsertionBar();
                        if (e.Data.GetData("RoBIM.RibbonItem") is { } payload && !ReferenceEquals(payload, rp))
                        {
                            MoveRibbonPayloadToPanel(payload, panel, rp, after);
                            ribbonDirty = true;
                            RenderRibbonView();
                            e.Handled = true;
                        }
                    };
                    itemsRow.Children.Add(sep);
                }
                else
                {
                    itemsRow.Children.Add(BuildPreviewLargeButton(rp, panel));
                }
            }
            else if (item is RibbonStackModel st)
            {
                var col = new Border
                {
                    Width = 144,
                    Height = 76,
                    Background = new SolidColorBrush(selectedRibbonItem == st ? WpfColor.FromRgb(219, 234, 254) : WpfColor.FromRgb(241, 245, 249)),
                    BorderBrush = new SolidColorBrush(selectedRibbonItem == st ? WpfColor.FromRgb(30, 91, 166) : WpfColor.FromRgb(226, 232, 240)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(4, 5, 4, 3),
                    Margin = new Thickness(2, 0, 2, 0),
                    AllowDrop = true
                };
                WireRibbonDraggable(col, st);
                var normalColBg = col.Background;
                var normalColBrush = col.BorderBrush;
                var normalColThick = col.BorderThickness;
                col.DragOver += (_, e) =>
                {
                    if (activeDragPayload is RibbonPlacement cp && cp.Kind != "Separator" && st.Children.Count < st.Rows)
                    {
                        e.Effects = System.Windows.DragDropEffects.Move;
                        col.Background = new SolidColorBrush(WpfColor.FromRgb(219, 234, 254));
                        col.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(37, 99, 235));
                        col.BorderThickness = new Thickness(2);
                        HidePreviewInsertionBar();
                    }
                    else
                    {
                        e.Effects = System.Windows.DragDropEffects.Move;
                        var after = e.GetPosition(col).X >= col.ActualWidth / 2;
                        ShowPreviewInsertionBar(col, horizontalBar: false, after: after);
                    }
                    e.Handled = true;
                };
                col.DragLeave += (_, _) => { col.Background = normalColBg; col.BorderBrush = normalColBrush; col.BorderThickness = normalColThick; };
                col.Drop += (_, e) =>
                {
                    col.Background = normalColBg;
                    col.BorderBrush = normalColBrush;
                    col.BorderThickness = normalColThick;
                    var after = e.GetPosition(col).X >= col.ActualWidth / 2;
                    HidePreviewInsertionBar();
                    if (e.Data.GetData("RoBIM.RibbonItem") is RibbonPlacement child && child.Kind != "Separator" && st.Children.Count < st.Rows)
                    {
                        RemoveRibbonPayload(child);
                        st.Children.Add(child);
                        ribbonDirty = true;
                        RenderRibbonView();
                        e.Handled = true;
                    }
                    else if (e.Data.GetData("RoBIM.RibbonItem") is { } payload && !ReferenceEquals(payload, st))
                    {
                        MoveRibbonPayloadToPanel(payload, panel, st, after);
                        ribbonDirty = true;
                        RenderRibbonView();
                        e.Handled = true;
                    }
                };
                var colStack = new StackPanel();
                foreach (var child in st.Children)
                {
                    var childTool = ribbonTools.FirstOrDefault(x => x.Id == child.Id);
                    var childInstalled = childTool?.Installed ?? true;
                    var rowBtn = new Border
                    {
                        Height = Math.Max(19, 64 / Math.Max(1, st.Rows)),
                        Background = new SolidColorBrush(ReferenceEquals(selectedRibbonItem, child) ? WpfColor.FromRgb(191, 219, 254) : childInstalled ? WpfColor.FromRgb(255, 255, 255) : WpfColor.FromRgb(226, 232, 240)),
                        CornerRadius = new CornerRadius(3),
                        Margin = new Thickness(0, 0, 0, 2),
                        Padding = new Thickness(4, 0, 4, 0),
                        Opacity = childInstalled ? 1.0 : 0.72,
                        AllowDrop = true,
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    rowBtn.Child = new TextBlock
                    {
                        Text = child.Title,
                        FontSize = 11,
                        Foreground = new SolidColorBrush(childInstalled ? WpfColor.FromRgb(15, 23, 42) : WpfColor.FromRgb(100, 116, 139)),
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    WireRibbonDraggable(rowBtn, child);
                    rowBtn.DragOver += (_, e) =>
                    {
                        if (activeDragPayload is RibbonPlacement cp && cp.Kind != "Separator" && !ReferenceEquals(cp, child) && (st.Children.Contains(cp) || st.Children.Count < st.Rows))
                        {
                            e.Effects = System.Windows.DragDropEffects.Move;
                            var after = e.GetPosition(rowBtn).Y >= rowBtn.ActualHeight / 2;
                            ShowPreviewInsertionBar(rowBtn, horizontalBar: true, after: after);
                            e.Handled = true;
                        }
                    };
                    rowBtn.Drop += (_, e) =>
                    {
                        if (e.Data.GetData("RoBIM.RibbonItem") is RibbonPlacement cp && cp.Kind != "Separator" && !ReferenceEquals(cp, child) && (st.Children.Contains(cp) || st.Children.Count < st.Rows))
                        {
                            var after = e.GetPosition(rowBtn).Y >= rowBtn.ActualHeight / 2;
                            HidePreviewInsertionBar();
                            RemoveRibbonPayload(cp);
                            var idx = st.Children.IndexOf(child);
                            if (idx >= 0 && after) idx++;
                            if (idx >= 0 && idx <= st.Children.Count) st.Children.Insert(idx, cp);
                            else st.Children.Add(cp);
                            ribbonDirty = true;
                            RenderRibbonView();
                            e.Handled = true;
                        }
                    };
                    colStack.Children.Add(rowBtn);
                }
                col.Child = colStack;
                itemsRow.Children.Add(col);
            }
        }
        stack.Children.Add(itemsRow);
        var headerHost = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        var headerLbl = new TextBlock
        {
            Text = panel.Name,
            FontSize = 11,
            Foreground = new SolidColorBrush(WpfColor.FromRgb(100, 116, 139)),
            HorizontalAlignment = WpfHorizontalAlignment.Center,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        headerHost.Children.Add(headerLbl);
        WireRibbonDraggable(headerHost, panel);
        stack.Children.Add(headerHost);
        card.Child = stack;
        return card;
    }

    private Border BuildPreviewLargeButton(RibbonPlacement rp, RibbonPanelModel panel)
    {
        var tool = ribbonTools.FirstOrDefault(x => x.Id == rp.Id);
        var installed = tool?.Installed ?? true;
        var isSelected = ReferenceEquals(selectedRibbonItem, rp);
        var btn = new Border
        {
            Width = 86,
            Height = 76,
            Margin = new Thickness(2, 0, 2, 0),
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(5),
            Background = new SolidColorBrush(isSelected ? WpfColor.FromRgb(219, 234, 254) : installed ? WpfColor.FromRgb(248, 250, 252) : WpfColor.FromRgb(226, 232, 240)),
            BorderBrush = new SolidColorBrush(isSelected ? WpfColor.FromRgb(30, 91, 166) : WpfColor.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
            Opacity = installed ? 1.0 : 0.65,
            Cursor = System.Windows.Input.Cursors.Hand,
            AllowDrop = true
        };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var bmp = LoadIconBitmap(tool?.Icon);
        if (bmp is not null)
            sp.Children.Add(new System.Windows.Controls.Image { Source = bmp, Width = 28, Height = 28, Margin = new Thickness(0, 0, 0, 4) });
        else
            sp.Children.Add(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240)), Margin = new Thickness(0, 0, 0, 4), Child = new TextBlock { Text = rp.Title.Length > 0 ? rp.Title[..1] : "R", HorizontalAlignment = WpfHorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold } });
        sp.Children.Add(new TextBlock
        {
            Text = rp.Title,
            FontSize = 11,
            Foreground = new SolidColorBrush(installed ? WpfColor.FromRgb(15, 23, 42) : WpfColor.FromRgb(100, 116, 139)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 30,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        btn.Child = sp;

        WireRibbonDraggable(btn, rp);
        btn.DragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent("RoBIM.RibbonItem")) { e.Effects = System.Windows.DragDropEffects.None; e.Handled = true; return; }
            e.Effects = System.Windows.DragDropEffects.Move;
            if (!ReferenceEquals(activeDragPayload, rp))
            {
                var after = e.GetPosition(btn).X >= btn.ActualWidth / 2;
                ShowPreviewInsertionBar(btn, horizontalBar: false, after: after);
            }
            e.Handled = true;
        };
        btn.Drop += (_, e) =>
        {
            var after = e.GetPosition(btn).X >= btn.ActualWidth / 2;
            HidePreviewInsertionBar();
            if (e.Data.GetData("RoBIM.RibbonItem") is { } payload && !ReferenceEquals(payload, rp))
            {
                MoveRibbonPayloadToPanel(payload, panel, rp, after);
                ribbonDirty = true;
                RenderRibbonView();
                e.Handled = true;
            }
        };
        return btn;
    }

    private void WireRibbonDraggable(FrameworkElement element, object model)
    {
        element.PreviewMouseLeftButtonDown += (_, e) =>
        {
            dragStartPoint = e.GetPosition(null);
            dragPayload = model;
        };
        element.PreviewMouseLeftButtonUp += (_, _) => dragPayload = null;
        element.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount >= 2 && model is RibbonPanelModel or RibbonPlacement { Kind: not "Separator" })
            {
                e.Handled = true;
                BeginInlineRename(element, model);
                return;
            }
            selectedRibbonItem = model;
            e.Handled = true;
            syncUi = true;
            try
            {
                SelectTreeItemByTag(RibbonTree.Items, model);
                RenderRibbonTabsAndStrip();
                RefreshRibbonInspector();
            }
            finally { syncUi = false; }
        };
        element.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragPayload is null) return;
            var diff = e.GetPosition(null) - dragStartPoint;
            if (Math.Abs(diff.X) > 6 || Math.Abs(diff.Y) > 6)
            {
                var payload = dragPayload;
                dragPayload = null;
                StartRibbonDrag(element, payload);
            }
        };
    }

    private string DescribeRibbonPayload(object payload) => payload switch
    {
        RibbonTabModel t => "탭: " + t.Name,
        RibbonPanelModel p => "패널: " + p.Name,
        RibbonStackModel s => $"{s.Rows}단 묶음",
        RibbonPlacement rp => rp.Kind == "Separator" ? "구분선" : rp.Title,
        _ => "항목"
    };

    private void ClearTreeDragHighlight()
    {
        if (highlightedTreeTarget is null) return;
        highlightedTreeTarget.Background = WpfBrushes.Transparent;
        highlightedTreeTarget.BorderBrush = WpfBrushes.Transparent;
        highlightedTreeTarget.BorderThickness = new Thickness(0);
        highlightedTreeTarget = null;
    }

    private void ShowPreviewInsertionBar(FrameworkElement target, bool horizontalBar, bool after)
    {
        if (!target.IsLoaded || !RibbonInsertionOverlay.IsLoaded) return;
        var origin = target.TranslatePoint(new WpfPoint(0, 0), RibbonInsertionOverlay);
        if (horizontalBar)
        {
            Canvas.SetLeft(RibbonInsertionBar, origin.X);
            Canvas.SetTop(RibbonInsertionBar, origin.Y + (after ? target.ActualHeight - 1.5 : -1.5));
            RibbonInsertionBar.Width = Math.Max(20, target.ActualWidth);
            RibbonInsertionBar.Height = 3;
        }
        else
        {
            Canvas.SetLeft(RibbonInsertionBar, origin.X + (after ? target.ActualWidth - 1.5 : -1.5));
            Canvas.SetTop(RibbonInsertionBar, origin.Y);
            RibbonInsertionBar.Width = 3;
            RibbonInsertionBar.Height = Math.Max(20, target.ActualHeight);
        }
        RibbonInsertionBar.Visibility = Visibility.Visible;
    }

    private void HidePreviewInsertionBar() => RibbonInsertionBar.Visibility = Visibility.Collapsed;

    private void BeginInlineRename(FrameworkElement anchor, object target)
    {
        dragPayload = null;
        var current = target switch
        {
            RibbonTabModel t => t.Name,
            RibbonPanelModel p => p.Name,
            RibbonPlacement rp when rp.Kind != "Separator" => rp.Title,
            _ => null
        };
        if (current is null) return;

        var box = new System.Windows.Controls.TextBox
        {
            Text = current,
            FontSize = 11.5,
            Padding = new Thickness(4, 1, 4, 1),
            BorderBrush = new SolidColorBrush(WpfColor.FromRgb(37, 99, 235)),
            BorderThickness = new Thickness(1.5),
            Background = WpfBrushes.White,
            Foreground = new SolidColorBrush(WpfColor.FromRgb(15, 23, 42)),
            MinWidth = 60,
            VerticalAlignment = VerticalAlignment.Center
        };

        Action? restore = null;
        if (anchor is WpfButton tabBtn && target is RibbonTabModel)
        {
            var prev = tabBtn.Content;
            tabBtn.Content = box;
            restore = () => tabBtn.Content = prev;
        }
        else if (anchor is TreeViewItem tvi)
        {
            var prev = tvi.Header;
            tvi.Header = box;
            restore = () => tvi.Header = prev;
        }
        else if (anchor is Grid headerHost && target is RibbonPanelModel && headerHost.Children.OfType<TextBlock>().FirstOrDefault() is { } hdrLbl)
        {
            box.TextAlignment = TextAlignment.Center;
            hdrLbl.Visibility = Visibility.Collapsed;
            headerHost.Children.Add(box);
            restore = () => { headerHost.Children.Remove(box); hdrLbl.Visibility = Visibility.Visible; };
        }
        else if (anchor is Border b)
        {
            if (b.Child is StackPanel sp && sp.Children.OfType<TextBlock>().LastOrDefault() is { } lgLbl)
            {
                box.TextAlignment = TextAlignment.Center;
                var idx = sp.Children.IndexOf(lgLbl);
                lgLbl.Visibility = Visibility.Collapsed;
                sp.Children.Insert(idx, box);
                restore = () => { sp.Children.Remove(box); lgLbl.Visibility = Visibility.Visible; };
            }
            else if (b.Child is TextBlock smLbl)
            {
                b.Child = box;
                restore = () => b.Child = smLbl;
            }
        }
        if (restore is null) return;

        var done = false;
        void Finish(bool commit)
        {
            if (done) return;
            done = true;
            restore();
            if (!commit) return;
            var next = box.Text.Trim();
            if (string.IsNullOrWhiteSpace(next) || next == current) return;
            CommitRibbonRename(target, next);
        }

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Finish(true); }
            else if (e.Key == Key.Escape) { e.Handled = true; Finish(false); }
        };
        box.LostKeyboardFocus += (_, _) => Finish(true);
        box.Focus();
        box.SelectAll();
    }

    private void CommitRibbonRename(object target, string text)
    {
        if (target is RibbonTabModel t) t.Name = text;
        else if (target is RibbonPanelModel p) p.Name = text;
        else if (target is RibbonPlacement rp && rp.Kind != "Separator")
        {
            var updated = rp with { Title = text };
            var panel = FindParentPanel(rp);
            if (panel is not null)
            {
                var idx = panel.Items.IndexOf(rp);
                if (idx >= 0) panel.Items[idx] = updated;
                else if (FindParentStack(rp) is { } st)
                {
                    var ci = st.Children.IndexOf(rp);
                    if (ci >= 0) st.Children[ci] = updated;
                }
            }
            if (ReferenceEquals(selectedRibbonItem, rp)) selectedRibbonItem = updated;
        }
        ribbonDirty = true;
        RenderRibbonView();
    }

    private void StartRibbonDrag(FrameworkElement source, object payload)
    {
        activeDragPayload = payload;
        hoverTabIndex = -1;
        ShowDragGhost(DescribeRibbonPayload(payload));
        try
        {
            var dataObj = new System.Windows.DataObject("RoBIM.RibbonItem", payload);
            WpfDragDrop.DoDragDrop(source, dataObj, System.Windows.DragDropEffects.Move);
        }
        finally
        {
            activeDragPayload = null;
            hoverTabIndex = -1;
            ClearTreeDragHighlight();
            HidePreviewInsertionBar();
            CloseDragGhost();
        }
    }

    private void ShowDragGhost(string text)
    {
        CloseDragGhost();
        var badge = new Border
        {
            Background = new SolidColorBrush(WpfColor.FromArgb(235, 30, 91, 166)),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5, 10, 5),
            Child = new TextBlock { Text = text, Foreground = WpfBrushes.White, FontSize = 12, FontWeight = FontWeights.SemiBold }
        };
        dragGhost = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = WpfBrushes.Transparent,
            SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false,
            ShowActivated = false,
            IsHitTestVisible = false,
            Topmost = true,
            Content = badge
        };
        MoveDragGhost();
        dragGhost.Show();
        dragGhostTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => MoveDragGhost(), Dispatcher);
        dragGhostTimer.Start();
    }

    private void MoveDragGhost()
    {
        if (dragGhost is null || !GetCursorPos(out var pt)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        dragGhost.Left = pt.X / dpi.DpiScaleX + 14;
        dragGhost.Top = pt.Y / dpi.DpiScaleY + 18;
    }

    private void CloseDragGhost()
    {
        dragGhostTimer?.Stop();
        dragGhostTimer = null;
        if (dragGhost is not null)
        {
            dragGhost.Close();
            dragGhost = null;
        }
    }

    private void RefreshRibbonBank()
    {
        RibbonBankSearchHint.Visibility = string.IsNullOrEmpty(RibbonBankSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        var placedIds = ribbonTabs.SelectMany(t => t.Panels).SelectMany(p => p.Items)
            .SelectMany(i => i is RibbonPlacement rp ? [rp.Id] : i is RibbonStackModel st ? st.Children.Select(c => c.Id) : Array.Empty<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var query = RibbonBankSearchBox.Text.Trim();
        RibbonBankList.Items.Clear();
        foreach (var tool in ribbonTools.Where(t => !placedIds.Contains(t.Id) && MatchesKoreanSearch(t.Title, query)))
        {
            var item = new System.Windows.Controls.ListBoxItem
            {
                Content = tool.Title + (tool.Installed ? "" : " · 미설치"),
                Tag = tool
            };
            if (!tool.Installed)
                item.Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
            RibbonBankList.Items.Add(item);
        }
    }

    private static bool SelectTreeItemByTag(System.Windows.Controls.ItemCollection items, object? target)
    {
        if (target is null) return false;
        foreach (var obj in items)
        {
            if (obj is TreeViewItem tvi)
            {
                if (ReferenceEquals(tvi.Tag, target)) { tvi.IsSelected = true; return true; }
                if (SelectTreeItemByTag(tvi.Items, target)) return true;
            }
        }
        return false;
    }

    private void RefreshRibbonTree()
    {
        RibbonTree.Items.Clear();
        for (var i = 0; i < ribbonTabs.Count; i++)
        {
            var tab = ribbonTabs[i];
            var tItem = new TreeViewItem { Header = tab.Name, Tag = tab, IsExpanded = true, IsSelected = selectedRibbonItem == tab };
            foreach (var panel in tab.Panels)
            {
                var pItem = new TreeViewItem { Header = panel.Name, Tag = panel, IsExpanded = true, IsSelected = selectedRibbonItem == panel };
                foreach (var item in panel.Items)
                {
                    if (item is RibbonPlacement rp)
                    {
                        var installed = rp.Kind == "Separator" || (ribbonTools.FirstOrDefault(x => x.Id == rp.Id)?.Installed ?? true);
                        var node = new TreeViewItem
                        {
                            Header = rp.Kind == "Separator" ? "│ 구분선" : rp.Title,
                            Tag = rp,
                            IsSelected = ReferenceEquals(selectedRibbonItem, rp)
                        };
                        if (!installed) node.Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
                        pItem.Items.Add(node);
                    }
                    else if (item is RibbonStackModel st)
                    {
                        var sItem = new TreeViewItem { Header = $"{st.Rows}단 묶음 ({st.Children.Count}/{st.Rows})", Tag = st, IsExpanded = true, IsSelected = ReferenceEquals(selectedRibbonItem, st) };
                        foreach (var c in st.Children)
                        {
                            var installed = ribbonTools.FirstOrDefault(x => x.Id == c.Id)?.Installed ?? true;
                            var cNode = new TreeViewItem { Header = c.Title, Tag = c, IsSelected = ReferenceEquals(selectedRibbonItem, c) };
                            if (!installed) cNode.Foreground = new SolidColorBrush(WpfColor.FromRgb(148, 163, 184));
                            sItem.Items.Add(cNode);
                        }
                        pItem.Items.Add(sItem);
                    }
                }
                tItem.Items.Add(pItem);
            }
            RibbonTree.Items.Add(tItem);
        }
    }

    private void RefreshRibbonInspector()
    {
        syncUi = true;
        try
        {
            RibbonCaptionBox.Text = selectedRibbonItem switch
            {
                RibbonTabModel t => t.Name,
                RibbonPanelModel p => p.Name,
                RibbonPlacement rp when rp.Kind != "Separator" => rp.Title,
                _ => ""
            };
            RibbonCaptionBox.IsEnabled = selectedRibbonItem is RibbonTabModel or RibbonPanelModel or RibbonPlacement { Kind: not "Separator" };

            var parentStack = FindParentStack(selectedRibbonItem);
            var rows = selectedRibbonItem is RibbonStackModel st ? st.Rows : parentStack?.Rows ?? 0;
            RibbonArrangementBox.SelectedIndex = rows == 0 ? 0 : rows - 1;
            RibbonArrangementBox.IsEnabled = selectedRibbonItem is RibbonStackModel or RibbonPlacement { Kind: not "Separator" };

            RibbonMoveTabBox.Items.Clear();
            foreach (var t in ribbonTabs) RibbonMoveTabBox.Items.Add(t.Name);
            RibbonMoveTabBox.SelectedIndex = selectedTabIndex;
            var canMove = selectedRibbonItem is RibbonPanelModel or RibbonStackModel or RibbonPlacement && ribbonTabs.Count > 1;
            RibbonMoveTabBox.IsEnabled = canMove;
            RibbonMoveTabBtn.IsEnabled = canMove;
        }
        finally { syncUi = false; }
    }

    private void RenderLoadersView()
    {
        LoadersPanel.Children.Clear();
        void AddCard(string title, string repo, ToolSpec? spec, string hostKey)
        {
            var card = new Border { Background = WpfBrushes.White, BorderBrush = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(18), Margin = new Thickness(0, 0, 0, 12) };
            var dock = new DockPanel();

            if (spec is null)
            {
                var btn = new WpfButton { Content = "지원 예정", Style = (Style)FindResource("SecondaryButton"), IsEnabled = false };
                DockPanel.SetDock(btn, Dock.Right);
                dock.Children.Add(btn);
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
                info.Children.Add(new TextBlock { Text = repo, FontSize = 11, Foreground = new SolidColorBrush(WpfColor.FromRgb(100, 116, 139)), Margin = new Thickness(0, 2, 0, 6) });
                info.Children.Add(new TextBlock { Text = "Navisworks 호스트 로더는 향후 추가될 예정입니다.", FontSize = 12, Foreground = new SolidColorBrush(WpfColor.FromRgb(51, 65, 85)) });
                dock.Children.Add(info);
                card.Child = dock;
                LoadersPanel.Children.Add(card);
                return;
            }

            var status = backend.GetLoaderStatus(spec);
            var offers = backend.GetLoaderOffers(spec);
            var chosenChannel = loaderSelectedChannel.GetValueOrDefault(hostKey, "stable");
            if (chosenChannel == "test" && !backend.IsTestAllowed) chosenChannel = "stable";
            var actionState = LoaderActions.Evaluate(status, offers, chosenChannel, backend.IsTestAllowed);

            var rightControls = new StackPanel { Orientation = WpfOrientation.Vertical, Width = 176, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            DockPanel.SetDock(rightControls, Dock.Right);

            if (backend.IsTestAllowed)
            {
                var channelBox = new System.Windows.Controls.ComboBox { Margin = new Thickness(0, 0, 0, 6) };
                channelBox.Items.Add("정식");
                channelBox.Items.Add("TEST");
                channelBox.SelectedIndex = chosenChannel == "test" ? 1 : 0;
                channelBox.SelectionChanged += (_, _) =>
                {
                    loaderSelectedChannel[hostKey] = channelBox.SelectedIndex == 1 ? "test" : "stable";
                    RenderLoadersView();
                };
                rightControls.Children.Add(channelBox);
            }

            var checkBtn = new WpfButton { Content = "저장소 확인", Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(0, 0, 0, 6), IsEnabled = !backend.IsBusy };
            checkBtn.Click += async (_, _) => await RunBusyActionAsync(async () => { await backend.CheckLoaderForHostAsync(hostKey); RenderLoadersView(); }, "저장소 확인");
            rightControls.Children.Add(checkBtn);

            var applyBtn = new WpfButton
            {
                Content = actionState.Text,
                Style = (Style)FindResource(actionState.Enabled ? "PrimaryButton" : "SecondaryButton"),
                IsEnabled = actionState.Enabled && !backend.IsBusy
            };
            applyBtn.Click += async (_, _) => await RunBusyActionAsync(async () => { await backend.ApplyLoaderForHostAsync(hostKey, chosenChannel); RenderLoadersView(); }, "로더 적용");
            rightControls.Children.Add(applyBtn);

            dock.Children.Add(rightControls);

            var leftInfo = new StackPanel();
            var titleRow = new StackPanel { Orientation = WpfOrientation.Horizontal };
            titleRow.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var isInstalledTest = status.Managed && status.Version.Contains('-');
            var chText = !status.Managed ? "미설치" : isInstalledTest ? "TEST 설치됨" : "정식 설치됨";
            var chBg = !status.Managed ? WpfColor.FromRgb(241, 245, 249) : isInstalledTest ? WpfColor.FromRgb(237, 233, 254) : WpfColor.FromRgb(220, 252, 231);
            var chFg = !status.Managed ? WpfColor.FromRgb(71, 85, 105) : isInstalledTest ? WpfColor.FromRgb(109, 40, 217) : WpfColor.FromRgb(22, 101, 52);
            titleRow.Children.Add(new Border
            {
                Background = new SolidColorBrush(chBg),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(8, 0, 0, 0),
                Child = new TextBlock { Text = chText, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = new SolidColorBrush(chFg) }
            });
            leftInfo.Children.Add(titleRow);
            leftInfo.Children.Add(new TextBlock { Text = repo, FontSize = 11, Foreground = new SolidColorBrush(WpfColor.FromRgb(100, 116, 139)), Margin = new Thickness(0, 2, 0, 6) });
            var offerSummary = offers is null
                ? "원격 버전 미확인 ('저장소 확인'을 누르면 최신 정식/TEST 버전을 비교합니다)"
                : $"원격 정식: {offers.Stable?.Version ?? "없음"}" + (backend.IsTestAllowed ? $" · 원격 TEST: {offers.Test?.Version ?? "없음"}" : "");
            var errorText = offers is null ? "" : string.Join(" / ", new[] { offers.StableError is null ? null : "정식 확인 실패: " + offers.StableError, backend.IsTestAllowed && offers.TestError is not null ? "TEST 확인 실패: " + offers.TestError : null }.Where(x => x is not null));
            var detailBody = $"{FormatLoaderStatus(status)}\n{offerSummary}\n{actionState.Detail}" + (string.IsNullOrEmpty(errorText) ? "" : $"\n오류: {errorText}");
            leftInfo.Children.Add(new TextBlock { Text = detailBody, FontSize = 12, Foreground = new SolidColorBrush(WpfColor.FromRgb(51, 65, 85)), TextWrapping = TextWrapping.Wrap });
            dock.Children.Add(leftInfo);
            card.Child = dock;
            LoadersPanel.Children.Add(card);
        }

        AddCard("Revit Native Host 로더", "RoBIM-tech/RoBIM-Revit-Addin", Catalog.RevitHost, "revit");
        AddCard("AutoCAD 로더", "RoBIM-tech/RoBIM-CAD-Loader", Catalog.Cad, "autocad");
        AddCard("Navisworks 로더", "RoBIM-tech/RoBIM-Navisworks-Addin (예정)", null, "navisworks");
    }

    private void RenderAccountView()
    {
        AccountSummaryLabel.Text = backend.AccountSummaryText;
        AccountTestCheck.IsChecked = backend.AllowPrereleaseChecked;
        AccountTestCheck.IsEnabled = backend.IsTestAllowed;
        AccountAutoLoginCheck.IsChecked = backend.AutoLoginChecked;
        AccountAutoUpdateCheck.IsChecked = backend.ManagerAutoUpdateChecked;
        AccountCardTintCheck.IsChecked = cardStatusTint;
        AccountStartupCheck.IsChecked = backend.StartWithWindowsChecked;

        var busy = backend.IsBusy;
        AccountOtherLoginBtn.IsEnabled = !busy;
        AccountSignOutBtn.IsEnabled = !busy && backend.IsSignedIn;
        CheckManagerUpdateBtn.IsEnabled = !busy && !backend.IsCheckingManagerUpdate;
        SyncManagerUpdateControls(InstallManagerUpdateBtn, AccountUpdateProgress, ManagerUpdateStatusLabel);

        var logins = backend.SavedAccountLogins;
        SavedAccountsBox.Items.Clear();
        foreach (var login in logins) SavedAccountsBox.Items.Add(login);
        if (SavedAccountsBox.Items.Count > 0) SavedAccountsBox.SelectedIndex = 0;
        SavedAccountsRow.Visibility = logins.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UseSavedAccountBtn.IsEnabled = !busy && logins.Count > 0;

        ManagerVersionLabel.Text = $"현재 버전: v{backend.ManagerProductVersion} (테스트 업데이트 수신 시 프리릴리즈 포함 확인)";
    }

    private static string FormatLoaderStatus(ToolStatus status) =>
        status.Managed ? $"설치됨 · 버전 {status.Version} ({status.Path})" : "미설치 또는 외부 설치";

    private static BitmapImage? LoadIconBitmap(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            if (path.StartsWith("res://", StringComparison.OrdinalIgnoreCase))
            {
                var name = path["res://".Length..];
                using var stream = typeof(ManagerBackend).Assembly.GetManifestResourceStream("RoBIM.Manager.Assets." + name);
                if (stream is null) return null;
                var resBmp = new BitmapImage();
                resBmp.BeginInit();
                resBmp.CacheOption = BitmapCacheOption.OnLoad;
                resBmp.StreamSource = stream;
                resBmp.EndInit();
                resBmp.Freeze();
                return resBmp;
            }
            if (!File.Exists(path)) return null;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception) { return null; }
    }

    private static bool MatchesKoreanSearch(string text, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (text.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        var chosung = GetChosung(text);
        return chosung.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetChosung(string input)
    {
        const string initials = "ㄱㄲㄴㄷㄸㄹㅁㅂㅃㅅㅆㅇㅈㅉㅊㅋㅌㅍㅎ";
        var chars = new char[input.Length];
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            chars[i] = c is >= '\uAC00' and <= '\uD7A3' ? initials[(c - 0xAC00) / (21 * 28)] : c;
        }
        return new string(chars);
    }

    private string UniqueTabName(string basis)
    {
        var name = basis;
        for (var i = 2; ribbonTabs.Any(t => t.Name == name); i++) name = $"{basis} {i}";
        return name;
    }

    private RibbonStackModel? FindParentStack(object? item) =>
        item is RibbonPlacement rp
            ? ribbonTabs.SelectMany(t => t.Panels).SelectMany(p => p.Items).OfType<RibbonStackModel>().FirstOrDefault(s => s.Children.Contains(rp))
            : null;

    private RibbonPanelModel? FindParentPanel(object? item)
    {
        foreach (var t in ribbonTabs)
            foreach (var p in t.Panels)
                if (p.Items.Contains(item!) || p.Items.OfType<RibbonStackModel>().Any(s => item is RibbonPlacement rp && s.Children.Contains(rp)))
                    return p;
        return null;
    }

    private RibbonTabModel? FindParentTab(object? item) =>
        item is RibbonTabModel tm ? tm : ribbonTabs.FirstOrDefault(t => item is RibbonPanelModel pm ? t.Panels.Contains(pm) : t.Panels.Contains(FindParentPanel(item)!));

    private void RemoveRibbonPayload(object payload)
    {
        if (payload is RibbonPanelModel pm)
        {
            foreach (var t in ribbonTabs) t.Panels.Remove(pm);
            return;
        }
        foreach (var t in ribbonTabs)
            foreach (var p in t.Panels)
            {
                p.Items.Remove(payload);
                foreach (var st in p.Items.OfType<RibbonStackModel>().ToArray())
                {
                    if (payload is RibbonPlacement rp && st.Children.Remove(rp) && st.Children.Count == 0)
                        p.Items.Remove(st);
                }
            }
    }

    private void MoveRibbonPayloadToTab(object payload, RibbonTabModel targetTab)
    {
        if (payload is RibbonTabModel) return;
        RemoveRibbonPayload(payload);
        if (payload is RibbonPanelModel pm) { targetTab.Panels.Add(pm); return; }
        if (targetTab.Panels.Count == 0) targetTab.Panels.Add(new RibbonPanelModel("도구"));
        targetTab.Panels[0].Items.Add(payload);
    }

    private void MoveRibbonPayloadToPanel(object payload, RibbonPanelModel targetPanel, object? anchor = null, bool after = false)
    {
        if (payload is RibbonTabModel) return;
        if (payload is RibbonPanelModel pm)
        {
            var destTab = FindParentTab(targetPanel);
            if (destTab is null || pm == targetPanel) return;
            var oldPanelIdx = destTab.Panels.IndexOf(pm);
            var anchorPanelIdx = destTab.Panels.IndexOf(targetPanel);
            if (oldPanelIdx >= 0 && anchorPanelIdx >= 0)
            {
                var slot = after ? anchorPanelIdx + 1 : anchorPanelIdx;
                if (slot == oldPanelIdx || slot == oldPanelIdx + 1) return;
            }
            RemoveRibbonPayload(pm);
            var idx = destTab.Panels.IndexOf(targetPanel);
            if (idx >= 0 && after) idx++;
            destTab.Panels.Insert(Math.Clamp(idx, 0, destTab.Panels.Count), pm);
            return;
        }
        if (anchor is not null)
        {
            var oldIdx = targetPanel.Items.IndexOf(payload);
            var anchorIdx = targetPanel.Items.IndexOf(anchor);
            if (oldIdx >= 0 && anchorIdx >= 0)
            {
                var slot = after ? anchorIdx + 1 : anchorIdx;
                if (slot == oldIdx || slot == oldIdx + 1) return;
            }
        }
        RemoveRibbonPayload(payload);
        var insertAt = anchor is not null ? targetPanel.Items.IndexOf(anchor) : -1;
        if (insertAt >= 0)
        {
            if (after) insertAt++;
            targetPanel.Items.Insert(Math.Clamp(insertAt, 0, targetPanel.Items.Count), payload);
        }
        else targetPanel.Items.Add(payload);
    }

    private async Task RunBusyActionAsync(Func<Task> action, string title)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(this, ex.Message, title);
        }
        finally
        {
            RefreshAllViews();
        }
    }

    private bool ConfirmDiscardRibbonChanges()
    {
        if (!ribbonDirty || currentNav != "ribbon") return true;
        var res = WpfMessageBox.Show(this, "저장하지 않은 리본 편집 내용이 있습니다. 저장하지 않고 이동합니까?", "리본 편집기", MessageBoxButton.YesNo);
        if (res != MessageBoxResult.Yes) return false;
        ribbonDirty = false;
        return true;
    }

    private void OpenCardContextMenu(WpfButton anchor, ManagerBackend.ButtonCard card, bool permitted)
    {
        var menu = new System.Windows.Controls.ContextMenu();
        menu.PlacementTarget = anchor;
        var detailsItem = new System.Windows.Controls.MenuItem { Header = "기능 설명 / 상세 정보" };
        detailsItem.Click += (_, _) => backend.ShowCardDetailsFromModern(card);
        menu.Items.Add(detailsItem);

        var checkItem = new System.Windows.Controls.MenuItem { Header = "업데이트 확인" };
        checkItem.Click += async (_, _) => await RunBusyActionAsync(() => backend.RefreshCardCatalogFromModernAsync(card), "업데이트 확인");
        menu.Items.Add(checkItem);

        if (permitted && card.Kind == ManagerBackend.ButtonKind.Native && card.Owner.Package is not null)
        {
            var stableItem = new System.Windows.Controls.MenuItem { Header = "저장소 정식 버전 설치…" };
            stableItem.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, "stable"), "정식 설치");
            menu.Items.Add(stableItem);

            if (backend.IsTestAllowed)
            {
                var testItem = new System.Windows.Controls.MenuItem { Header = "저장소 TEST 버전 설치…" };
                testItem.Click += async (_, _) => await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, "test"), "TEST 설치");
                menu.Items.Add(testItem);
            }
        }

        if (permitted && card.Kind == ManagerBackend.ButtonKind.Native)
        {
            var zipItem = new System.Windows.Controls.MenuItem { Header = "새 버전 ZIP 가져오기" };
            zipItem.Click += async (_, _) => await RunBusyActionAsync(() => backend.ImportNativeZipFromModernAsync(), "ZIP 가져오기");
            menu.Items.Add(zipItem);
        }

        if (permitted && card.Kind == ManagerBackend.ButtonKind.Cad)
        {
            var cadCfgItem = new System.Windows.Controls.MenuItem { Header = "CAD 버튼 이름·패널·순서 구성" };
            cadCfgItem.Click += async (_, _) => await RunBusyActionAsync(() => backend.ConfigureCadButtonsFromModernAsync(card), "CAD 버튼 구성");
            menu.Items.Add(cadCfgItem);
        }

        menu.Items.Add(new System.Windows.Controls.Separator());

        if (permitted && card.Kind != ManagerBackend.ButtonKind.Native)
        {
            var restoreItem = new System.Windows.Controls.MenuItem { Header = "이전 버전 복원" };
            restoreItem.Click += async (_, _) => await RunBusyActionAsync(() => backend.RestoreBackupFromModernAsync(card), "이전 버전 복원");
            menu.Items.Add(restoreItem);
        }

        var folderItem = new System.Windows.Controls.MenuItem { Header = "설치 폴더 열기" };
        folderItem.Click += (_, _) => backend.OpenCardFolderFromModern(card);
        menu.Items.Add(folderItem);

        var ghItem = new System.Windows.Controls.MenuItem { Header = "GitHub 저장소 열기" };
        ghItem.Click += (_, _) => backend.OpenCardGitHubFromModern(card);
        menu.Items.Add(ghItem);

        if (!card.Selected && (card.Owner.Status.Tool.CustomPackage || !string.IsNullOrWhiteSpace(card.ModuleId)))
        {
            var removeRepoItem = new System.Windows.Controls.MenuItem { Header = "목록에서 삭제" };
            removeRepoItem.Click += async (_, _) => await RunBusyActionAsync(() => backend.UnregisterCardRepositoryFromModernAsync(card), "목록에서 삭제");
            menu.Items.Add(removeRepoItem);
        }

        menu.PlacementTarget = anchor;
        menu.IsOpen = true;
    }

    private bool _isCardDetailClosing;
    private double _cardDetailOriginDx;
    private double _cardDetailOriginDy = 24;

    private void OnCardDetailBackdropClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        CloseCardDetailModal();
    }

    private void OnCardDetailCardMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void CloseCardDetailModal()
    {
        if (CardDetailOverlay.Visibility != Visibility.Visible || _isCardDetailClosing) return;
        _isCardDetailClosing = true;
        CardDetailOverlay.IsHitTestVisible = false;

        var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseIn };
        var dur = TimeSpan.FromMilliseconds(150);
        var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, dur) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_isCardDetailClosing)
            {
                CardDetailOverlay.Visibility = Visibility.Collapsed;
                _isCardDetailClosing = false;
            }
        };
        CardDetailOverlay.BeginAnimation(OpacityProperty, fade);

        var scale = new ScaleTransform(1.0, 1.0);
        var translate = new TranslateTransform(0, 0);
        CardDetailContainer.RenderTransformOrigin = new WpfPoint(0.5, 0.5);
        CardDetailContainer.RenderTransform = new TransformGroup { Children = { scale, translate } };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.56, dur) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(1.0, 0.56, dur) { EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(0, _cardDetailOriginDx, dur) { EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(0, _cardDetailOriginDy, dur) { EasingFunction = ease });
    }

    private void OpenCardDetailModal(ManagerBackend.ButtonCard card, FrameworkElement? sourceCard = null)
    {
        var permitted = backend.IsRepositoryPermitted(card);
        var appearance = backend.GetCardAppearance(card);
        var isLegacy = backend.IsLegacyNativeCard(card);
        var testVersion = backend.TestVersionForCard(card);
        var hasNewTest = testVersion is not null;
        var updateOffer = backend.GetUpdateOfferForCard(card);
        var hasUpdate = appearance.Update || updateOffer is not null;

        var cardBgColor = !cardStatusTint || !card.Selected
            ? WpfColor.FromRgb(255, 255, 255)
            : !permitted
                ? WpfColor.FromRgb(254, 242, 242)
                : isLegacy || hasUpdate || (card.Selected && hasNewTest)
                    ? WpfColor.FromRgb(255, 251, 235)
                    : card.SelectedChannel == "test"
                        ? WpfColor.FromRgb(245, 243, 255)
                        : WpfColor.FromRgb(236, 253, 245);
        var cardBorderColor = !cardStatusTint || !card.Selected
            ? WpfColor.FromRgb(226, 232, 240)
            : !permitted
                ? WpfColor.FromRgb(252, 165, 165)
                : isLegacy || hasUpdate || (card.Selected && hasNewTest)
                    ? WpfColor.FromRgb(252, 211, 77)
                    : card.SelectedChannel == "test"
                        ? WpfColor.FromRgb(196, 181, 253)
                        : WpfColor.FromRgb(110, 231, 183);

        CardDetailContainer.Background = new SolidColorBrush(cardBgColor);
        CardDetailContainer.BorderBrush = new SolidColorBrush(cardBorderColor);

        var root = new DockPanel { LastChildFill = true };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        DockPanel.SetDock(header, Dock.Top);
        var closeBtn = new WpfButton
        {
            Content = "✕",
            Style = (Style)FindResource("SecondaryButton"),
            Padding = new Thickness(9, 4, 9, 4),
            VerticalAlignment = VerticalAlignment.Top
        };
        closeBtn.Click += (_, _) => CloseCardDetailModal();
        DockPanel.SetDock(closeBtn, Dock.Right);
        header.Children.Add(closeBtn);

        var titleRow = new StackPanel { Orientation = WpfOrientation.Horizontal };
        var iconBox = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(WpfColor.FromRgb(241, 245, 249)), Margin = new Thickness(0, 0, 12, 0) };
        var bmp = LoadIconBitmap(card.Icon);
        if (bmp is not null)
            iconBox.Child = new System.Windows.Controls.Image { Source = bmp, Width = 30, Height = 30, Stretch = Stretch.Uniform };
        else
            iconBox.Child = new TextBlock { Text = card.Title.Length > 0 ? card.Title[..1] : "R", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(WpfColor.FromRgb(30, 91, 166)), HorizontalAlignment = WpfHorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(iconBox);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = card.Title, FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(WpfColor.FromRgb(15, 23, 42)), TextWrapping = TextWrapping.Wrap, MaxWidth = 400 });
        titleStack.Children.Add(new TextBlock { Text = $"{card.Group} · {card.ReleaseLabel}", FontSize = 12, Foreground = new SolidColorBrush(WpfColor.FromRgb(100, 116, 139)), Margin = new Thickness(0, 2, 0, 0) });
        titleRow.Children.Add(titleStack);
        header.Children.Add(titleRow);
        root.Children.Add(header);

        var bottom = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        var statusLabel = card.Selected
            ? (hasUpdate ? $"▲ {card.SelectedVersion} → {updateOffer?.Version ?? "업데이트"}" : $"● 설치됨 · {card.SelectedVersion}")
            : (card.Channel == "test" ? "◆ TEST 제공" : "○ 미설치");
        var statusText = new TextBlock { Text = statusLabel, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(WpfColor.FromRgb(51, 65, 85)), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(statusText, Dock.Left);
        bottom.Children.Add(statusText);

        var btnStack = new StackPanel { Orientation = WpfOrientation.Horizontal, HorizontalAlignment = WpfHorizontalAlignment.Right };
        if (permitted && card.Kind != ManagerBackend.ButtonKind.Discover)
        {
            if (isLegacy)
            {
                var convBtn = new WpfButton { Content = "전환하기", Style = (Style)FindResource("PrimaryButton"), IsEnabled = !backend.IsBusy };
                convBtn.Click += async (_, _) => { CardDetailOverlay.Visibility = Visibility.Collapsed; await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true), "Reload 방식 전환"); };
                btnStack.Children.Add(convBtn);
            }
            else
            {
                if (hasUpdate)
                {
                    var targetChannel = updateOffer?.Channel is "test" or "stable" ? updateOffer.Channel : (card.SelectedChannel == "test" ? "test" : "stable");
                    var updLabel = targetChannel == "stable" && card.SelectedChannel == "test" ? "정식 업데이트" : "업데이트";
                    var updBtn = new WpfButton { Content = updLabel, Style = (Style)FindResource("PrimaryButton"), Margin = new Thickness(0, 0, 6, 0), IsEnabled = !backend.IsBusy };
                    updBtn.Click += async (_, _) => { CardDetailOverlay.Visibility = Visibility.Collapsed; await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, targetChannel), "도구 업데이트"); };
                    btnStack.Children.Add(updBtn);
                }
                if (!card.Selected)
                {
                    var instBtn = new WpfButton { Content = card.Channel == "test" ? "TEST 설치" : "설치하기", Style = (Style)FindResource("PrimaryButton"), IsEnabled = !backend.IsBusy };
                    instBtn.Click += async (_, _) => { CardDetailOverlay.Visibility = Visibility.Collapsed; await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, card.Channel == "test" ? "test" : "stable"), "도구 설치"); };
                    btnStack.Children.Add(instBtn);
                }
                else
                {
                    if (hasNewTest && card.SelectedChannel != "test")
                    {
                        var testBtn = new WpfButton { Content = "TEST 설치", ToolTip = $"TEST {testVersion} 버전으로 전환", Style = (Style)FindResource("SecondaryButton"), Margin = new Thickness(0, 0, 6, 0), IsEnabled = !backend.IsBusy };
                        testBtn.Click += async (_, _) => { CardDetailOverlay.Visibility = Visibility.Collapsed; await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, true, "test"), "TEST 설치"); };
                        btnStack.Children.Add(testBtn);
                    }
                    var remBtn = new WpfButton { Content = "제거", Style = (Style)FindResource("SecondaryButton"), IsEnabled = !backend.IsBusy };
                    remBtn.Click += async (_, _) => { CardDetailOverlay.Visibility = Visibility.Collapsed; await RunBusyActionAsync(() => backend.ToggleCardFromModernAsync(card, false), "도구 제거"); };
                    btnStack.Children.Add(remBtn);
                }
            }
        }
        bottom.Children.Add(btnStack);
        root.Children.Add(bottom);

        var bodyScroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 290, Padding = new Thickness(0, 0, 6, 0) };
        var bodyStack = new StackPanel();
        bodyStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(card.Description) ? "등록된 설명이 없습니다." : card.Description,
            FontSize = 13.5,
            LineHeight = 21,
            Foreground = new SolidColorBrush(WpfColor.FromRgb(30, 41, 59)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });
        if (backend.IsTestAllowed)
        {
            bodyStack.Children.Add(new Border
            {
                Background = new SolidColorBrush(WpfColor.FromRgb(248, 250, 252)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Child = new TextBlock
                {
                    Text = $"상태: {card.Message}\n버전 안내: {card.ReleaseDetail}",
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105)),
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }
        bodyScroller.Content = bodyStack;
        root.Children.Add(bodyScroller);

        CardDetailContainer.Child = root;
        _isCardDetailClosing = false;
        CardDetailOverlay.BeginAnimation(OpacityProperty, null);
        CardDetailOverlay.IsHitTestVisible = true;
        CardDetailOverlay.Opacity = 0;
        CardDetailOverlay.Visibility = Visibility.Visible;

        double dx = 0, dy = 24;
        if (sourceCard is not null && sourceCard.IsLoaded && ActualWidth > 0 && ActualHeight > 0)
        {
            var pt = sourceCard.TransformToVisual(this).Transform(new WpfPoint(sourceCard.ActualWidth / 2, sourceCard.ActualHeight / 2));
            dx = pt.X - ActualWidth / 2;
            dy = pt.Y - ActualHeight / 2;
        }
        _cardDetailOriginDx = dx;
        _cardDetailOriginDy = dy;

        var scale = new ScaleTransform(0.56, 0.56);
        var translate = new TranslateTransform(dx, dy);
        CardDetailContainer.RenderTransformOrigin = new WpfPoint(0.5, 0.5);
        CardDetailContainer.RenderTransform = new TransformGroup { Children = { scale, translate } };

        var easeOut = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(220);
        CardDetailOverlay.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = easeOut });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new System.Windows.Media.Animation.DoubleAnimation(0.56, 1.0, dur) { EasingFunction = easeOut });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new System.Windows.Media.Animation.DoubleAnimation(0.56, 1.0, dur) { EasingFunction = easeOut });
        translate.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(dx, 0, dur) { EasingFunction = easeOut });
        translate.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(dy, 0, dur) { EasingFunction = easeOut });
    }

    private void ShowLogsDialog()
    {
        var win = new Window
        {
            Title = "작업 기록",
            Width = 820,
            Height = 460,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = WpfBrushes.White
        };
        win.Content = new System.Windows.Controls.TextBox
        {
            Text = string.IsNullOrWhiteSpace(backend.LogsText) ? "기록된 작업 로그가 없습니다." : backend.LogsText,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Malgun Gothic"),
            FontSize = 12,
            Padding = new Thickness(12),
            BorderThickness = new Thickness(0)
        };
        win.ShowDialog();
    }

    private Task ShowModernDeviceLoginAsync(GitHubDeviceCode code, CancellationTokenSource cancellation, Func<Task> completeLogin)
    {
        return Dispatcher.InvokeAsync(async () =>
        {
            Exception? failure = null;
            var dialog = new Window
            {
                Title = "GitHub 로그인",
                Width = 520,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                Background = WpfBrushes.White,
                FontFamily = FontFamily
            };
            if (IsVisible) dialog.Owner = this;

            var root = new StackPanel { Margin = new Thickness(24) };
            root.Children.Add(new TextBlock
            {
                Text = "브라우저에서 아래 코드를 입력하고\nRoBIM Add-in Manager 로그인을 승인하세요.",
                FontSize = 14,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(15, 23, 42)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });

            var codeRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var copyBtn = new WpfButton
            {
                Content = "코드 복사",
                Style = (Style)FindResource("SecondaryButton"),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            copyBtn.Click += (_, _) =>
            {
                System.Windows.Clipboard.SetText(code.UserCode);
                copyBtn.Content = "복사됨";
            };
            DockPanel.SetDock(copyBtn, Dock.Right);
            codeRow.Children.Add(copyBtn);
            codeRow.Children.Add(new System.Windows.Controls.TextBox
            {
                Text = code.UserCode,
                IsReadOnly = true,
                TextAlignment = TextAlignment.Center,
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(10, 8, 10, 8),
                Background = new SolidColorBrush(WpfColor.FromRgb(248, 250, 252)),
                BorderBrush = new SolidColorBrush(WpfColor.FromRgb(203, 213, 225)),
                Foreground = new SolidColorBrush(WpfColor.FromRgb(30, 64, 175))
            });
            root.Children.Add(codeRow);

            var openBtn = new WpfButton
            {
                Content = "GitHub 인증 페이지 열기",
                Style = (Style)FindResource("PrimaryButton"),
                Padding = new Thickness(14, 9, 14, 9),
                HorizontalAlignment = WpfHorizontalAlignment.Left
            };
            openBtn.Click += (_, _) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(code.VerificationUri.AbsoluteUri) { UseShellExecute = true });
            root.Children.Add(openBtn);

            var pollingStatus = new TextBlock
            {
                Text = "브라우저 승인 결과를 기다리고 있습니다. 승인 후 이 창은 자동으로 닫힙니다.",
                FontSize = 12,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(71, 85, 105)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 14, 0, 14)
            };
            root.Children.Add(pollingStatus);
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            var ticker = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            ticker.Tick += (_, _) =>
            {
                var seconds = (int)elapsed.Elapsed.TotalSeconds;
                pollingStatus.Text = $"GitHub 승인 결과 확인 중 · {seconds}초 경과. " +
                    (seconds < 30 ? "이 창은 자동으로 닫힙니다." : "브라우저에서 이 창의 코드로 승인했는지 확인하세요.");
            };

            var cancelBtn = new WpfButton
            {
                Content = "취소",
                Style = (Style)FindResource("SecondaryButton"),
                HorizontalAlignment = WpfHorizontalAlignment.Left,
                IsCancel = true
            };
            cancelBtn.Click += (_, _) => dialog.Close();
            root.Children.Add(cancelBtn);

            dialog.Content = root;
            dialog.Closing += (_, _) => { ticker.Stop(); cancellation.Cancel(); };
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Loaded += async (_, _) =>
            {
                try
                {
                    ticker.Start();
                    await completeLogin();
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    if (dialog.IsLoaded) dialog.Close();
                    tcs.TrySetResult();
                }
            };
            dialog.ShowDialog();
            await tcs.Task;
            if (failure is not null) throw failure;
        }).Task.Unwrap();
    }

    private void OnSelectHostRevit(object sender, RoutedEventArgs e) { if (!ConfirmDiscardRibbonChanges()) return; currentHost = "revit"; LoadRibbonState(); RefreshAllViews(); }
    private void OnSelectHostCad(object sender, RoutedEventArgs e) { if (!ConfirmDiscardRibbonChanges()) return; currentHost = "autocad"; LoadRibbonState(); RefreshAllViews(); }
    private void OnSelectHostNavis(object sender, RoutedEventArgs e) { if (!ConfirmDiscardRibbonChanges()) return; currentHost = "navisworks"; LoadRibbonState(); RefreshAllViews(); }
    private void OnSelectNavTools(object sender, RoutedEventArgs e) { if (!ConfirmDiscardRibbonChanges()) return; currentNav = "tools"; RefreshAllViews(); }
    private void OnSelectNavRibbon(object sender, RoutedEventArgs e) { currentNav = "ribbon"; LoadRibbonState(); RefreshAllViews(); }
    private void OnSelectNavLoaders(object sender, RoutedEventArgs e) { if (!ConfirmDiscardRibbonChanges()) return; currentNav = "loaders"; RefreshAllViews(); }
    private void OnSelectNavAccount(object sender, RoutedEventArgs e) { if (!ConfirmDiscardRibbonChanges()) return; currentNav = "account"; RefreshAllViews(); }

    private void OnRefreshMenu(object sender, RoutedEventArgs e)
    {
        var menu = RefreshMenuBtn.ContextMenu!;
        menu.PlacementTarget = HeaderRefreshBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void OnRefreshClicked(object sender, RoutedEventArgs e) => await RefreshView(false);
    private async void OnFullRefreshClicked(object sender, RoutedEventArgs e) => await RefreshView(true);
    private async Task RefreshView(bool full)
    {
        await RunBusyActionAsync(async () =>
        {
            if (currentNav == "loaders")
            {
                await backend.CheckLoaderForHostAsync("revit");
                await backend.CheckLoaderForHostAsync("autocad");
            }
            else
            {
                await backend.RefreshAllAsync(full ? null : currentHost);
                if (currentNav == "ribbon" && !ribbonDirty) LoadRibbonState();
            }
        }, "새로고침");
    }
    private async void OnBatchUpdateClicked(object sender, RoutedEventArgs e) => await RunBusyActionAsync(() => backend.RunBatchUpdateForHostAsync(currentHost), "일괄 업데이트");
    private void OnShowLogsClicked(object sender, RoutedEventArgs e) => ShowLogsDialog();
    private void OnManualReloadClicked(object sender, RoutedEventArgs e) => backend.RequestManualRevitReloadFromModern();
    private async void OnConfigureCadButtonsClicked(object sender, RoutedEventArgs e) => await RunBusyActionAsync(() => backend.ConfigureCadButtonsFromModernAsync(), "CAD 버튼 구성");
    private async void OnImportZipClicked(object sender, RoutedEventArgs e)
    {
        await RunBusyActionAsync(() => currentHost == "autocad" ? backend.ImportCadZipFromModernAsync() : backend.ImportNativeZipFromModernAsync(), "ZIP 가져오기");
    }

    private void OnToolFilterChanged(object sender, TextChangedEventArgs e) { if (IsLoaded && !syncUi) RenderToolsView(); }
    private void OnToolSortChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded && !syncUi) RenderToolsView(); }
    private void OnFilterAll(object sender, RoutedEventArgs e) { toolFilter = "all"; RenderToolsView(); }
    private void OnFilterInstalled(object sender, RoutedEventArgs e) { toolFilter = "installed"; RenderToolsView(); }
    private void OnFilterStable(object sender, RoutedEventArgs e) { toolFilter = "stable"; RenderToolsView(); }
    private void OnFilterTest(object sender, RoutedEventArgs e) { toolFilter = "test"; RenderToolsView(); }
    private void OnFilterUninstalled(object sender, RoutedEventArgs e) { toolFilter = "uninstalled"; RenderToolsView(); }
    private void OnFilterUpdate(object sender, RoutedEventArgs e) { toolFilter = "update"; RenderToolsView(); }

    private void OnRibbonStripDragOver(object sender, WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent("RoBIM.RibbonItem")) return;
        var pt = e.GetPosition(RibbonStripScroller);
        const double edge = 48;
        if (pt.X < edge)
            RibbonStripScroller.ScrollToHorizontalOffset(Math.Max(0, RibbonStripScroller.HorizontalOffset - 22));
        else if (pt.X > RibbonStripScroller.ViewportWidth - edge)
            RibbonStripScroller.ScrollToHorizontalOffset(Math.Min(RibbonStripScroller.ScrollableWidth, RibbonStripScroller.HorizontalOffset + 22));
    }

    private void OnRibbonStripMouseWheel(object sender, MouseWheelEventArgs e)
    {
        RibbonStripScroller.ScrollToHorizontalOffset(RibbonStripScroller.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void OnRibbonBankSearchChanged(object sender, TextChangedEventArgs e) { if (IsLoaded && !syncUi) RefreshRibbonBank(); }
    private void OnRibbonBankMouseDown(object sender, MouseButtonEventArgs e) => dragStartPoint = e.GetPosition(null);
    private void OnRibbonBankMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || RibbonBankList.SelectedItem is not ListBoxItem { Tag: RibbonTool tool }) return;
        var diff = e.GetPosition(null) - dragStartPoint;
        if (Math.Abs(diff.X) > 6 || Math.Abs(diff.Y) > 6)
        {
            var rp = new RibbonPlacement(tool.Id, tool.Title);
            StartRibbonDrag(RibbonBankList, rp);
        }
    }

    private bool IsPlacedInRibbon(object? payload) => payload switch
    {
        RibbonPanelModel pm => ribbonTabs.Any(t => t.Panels.Contains(pm)),
        RibbonStackModel st => ribbonTabs.SelectMany(t => t.Panels).Any(p => p.Items.Contains(st)),
        RibbonPlacement rp => ribbonTabs.SelectMany(t => t.Panels).Any(p => p.Items.Contains(rp) || p.Items.OfType<RibbonStackModel>().Any(s => s.Children.Contains(rp))),
        _ => false
    };

    private void OnRibbonBankDragOver(object sender, WpfDragEventArgs e)
    {
        var payload = e.Data.GetDataPresent("RoBIM.RibbonItem") ? e.Data.GetData("RoBIM.RibbonItem") : null;
        if (!IsPlacedInRibbon(payload))
        {
            e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = System.Windows.DragDropEffects.Move;
        RibbonBankList.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(59, 130, 246));
        e.Handled = true;
    }

    private void OnRibbonBankDragLeave(object sender, WpfDragEventArgs e)
    {
        RibbonBankList.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240));
    }

    private void OnRibbonBankDrop(object sender, WpfDragEventArgs e)
    {
        RibbonBankList.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(226, 232, 240));
        if (!e.Data.GetDataPresent("RoBIM.RibbonItem")) return;
        var payload = e.Data.GetData("RoBIM.RibbonItem");
        if (payload is null || !IsPlacedInRibbon(payload)) return;
        RemoveRibbonPayload(payload);
        if (ReferenceEquals(selectedRibbonItem, payload)) selectedRibbonItem = null;
        ribbonDirty = true;
        RenderRibbonView();
        e.Handled = true;
    }

    private static TreeViewItem? FindTreeViewItemUnder(DependencyObject? source)
    {
        while (source is not null && source is not TreeViewItem)
            source = VisualTreeHelper.GetParent(source);
        return source as TreeViewItem;
    }

    private void OnRibbonTreeMouseDown(object sender, MouseButtonEventArgs e)
    {
        dragStartPoint = e.GetPosition(null);
        dragPayload = FindTreeViewItemUnder(e.OriginalSource as DependencyObject)?.Tag;
    }

    private void OnRibbonTreeMouseMove(object sender, WpfMouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || dragPayload is null) return;
        var diff = e.GetPosition(null) - dragStartPoint;
        if (Math.Abs(diff.X) > 6 || Math.Abs(diff.Y) > 6)
        {
            var payload = dragPayload;
            dragPayload = null;
            StartRibbonDrag(RibbonTree, payload);
        }
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindDescendantScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    private void OnRibbonTreeDragOver(object sender, WpfDragEventArgs e)
    {
        if (!e.Data.GetDataPresent("RoBIM.RibbonItem")) { e.Effects = System.Windows.DragDropEffects.None; e.Handled = true; return; }
        e.Effects = System.Windows.DragDropEffects.Move;

        if (FindDescendantScrollViewer(RibbonTree) is { } sv)
        {
            var treePt = e.GetPosition(RibbonTree);
            const double edge = 36;
            if (treePt.Y < edge) sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - 16));
            else if (treePt.Y > RibbonTree.ActualHeight - edge) sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, sv.VerticalOffset + 16));
        }

        var tvi = FindTreeViewItemUnder(e.OriginalSource as DependencyObject);
        ClearTreeDragHighlight();
        if (tvi is not null && !ReferenceEquals(tvi.Tag, activeDragPayload))
        {
            highlightedTreeTarget = tvi;
            var pos = e.GetPosition(tvi);
            var h = Math.Max(22, Math.Min(28, tvi.ActualHeight));
            if (tvi.Tag is RibbonPlacement)
            {
                treeInsertAfter = pos.Y >= h / 2;
                tvi.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(37, 99, 235));
                tvi.BorderThickness = treeInsertAfter ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
            }
            else if (tvi.Tag is RibbonPanelModel && activeDragPayload is RibbonPanelModel)
            {
                treeInsertAfter = pos.Y >= h / 2;
                tvi.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(37, 99, 235));
                tvi.BorderThickness = treeInsertAfter ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
            }
            else
            {
                treeInsertAfter = false;
                tvi.Background = new SolidColorBrush(WpfColor.FromRgb(219, 234, 254));
                tvi.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(37, 99, 235));
                tvi.BorderThickness = new Thickness(1);
            }
        }
        e.Handled = true;
    }

    private void OnRibbonTreeDragLeave(object sender, WpfDragEventArgs e) => ClearTreeDragHighlight();

    private void OnRibbonTreeDrop(object sender, WpfDragEventArgs e)
    {
        var after = treeInsertAfter;
        ClearTreeDragHighlight();
        if (e.Data.GetData("RoBIM.RibbonItem") is not { } payload) return;
        var targetItem = FindTreeViewItemUnder(e.OriginalSource as DependencyObject)?.Tag;
        if (targetItem is null || ReferenceEquals(targetItem, payload)) return;
        if (targetItem is RibbonTabModel targetTab)
        {
            MoveRibbonPayloadToTab(payload, targetTab);
            selectedTabIndex = ribbonTabs.IndexOf(targetTab);
        }
        else if (targetItem is RibbonPanelModel targetPanel)
        {
            MoveRibbonPayloadToPanel(payload, targetPanel, payload is RibbonPanelModel ? targetPanel : null, after);
        }
        else if (targetItem is RibbonStackModel targetStack && payload is RibbonPlacement child && child.Kind != "Separator" && targetStack.Children.Count < targetStack.Rows)
        {
            RemoveRibbonPayload(child);
            targetStack.Children.Add(child);
        }
        else if (targetItem is RibbonPlacement targetPlacement && FindParentStack(targetPlacement) is { } parentSt && payload is RibbonPlacement stackChild && stackChild.Kind != "Separator" && (parentSt.Children.Contains(stackChild) || parentSt.Children.Count < parentSt.Rows))
        {
            RemoveRibbonPayload(stackChild);
            var idx = parentSt.Children.IndexOf(targetPlacement);
            if (idx >= 0 && after) idx++;
            if (idx >= 0 && idx <= parentSt.Children.Count) parentSt.Children.Insert(idx, stackChild);
            else parentSt.Children.Add(stackChild);
        }
        else if (targetItem is RibbonPlacement targetPlacement2 && FindParentPanel(targetPlacement2) is { } parentPanel)
        {
            MoveRibbonPayloadToPanel(payload, parentPanel, targetPlacement2, after);
        }
        ribbonDirty = true;
        RenderRibbonView();
        e.Handled = true;
    }

    private void InsertNearSelection(RibbonPanelModel panel, object item)
    {
        var anchor = FindParentStack(selectedRibbonItem) as object ?? selectedRibbonItem;
        var idx = anchor is not null ? panel.Items.IndexOf(anchor) : -1;
        if (idx >= 0) panel.Items.Insert(idx + 1, item);
        else panel.Items.Add(item);
    }

    private void OnRibbonBankDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RibbonBankList.SelectedItem is not ListBoxItem { Tag: RibbonTool tool }) return;
        var tab = ribbonTabs[selectedTabIndex];
        if (tab.Panels.Count == 0) tab.Panels.Add(new RibbonPanelModel("도구"));
        var targetPanel = FindParentPanel(selectedRibbonItem) ?? tab.Panels[0];
        var rp = new RibbonPlacement(tool.Id, tool.Title);
        InsertNearSelection(targetPanel, rp);
        selectedRibbonItem = rp;
        ribbonDirty = true;
        RenderRibbonView();
    }

    private void OnRibbonTreeSelected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (syncUi || e.NewValue is not TreeViewItem tvi) return;
        selectedRibbonItem = tvi.Tag;
        if (FindParentTab(selectedRibbonItem) is { } tab) selectedTabIndex = ribbonTabs.IndexOf(tab);
        syncUi = true;
        try
        {
            RenderRibbonTabsAndStrip();
            RefreshRibbonInspector();
        }
        finally { syncUi = false; }
    }

    private void OnRibbonTreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindTreeViewItemUnder(e.OriginalSource as DependencyObject) is { Tag: not null } tvi)
        {
            e.Handled = true;
            BeginInlineRename(tvi, tvi.Tag);
            return;
        }
        if (RibbonCaptionBox.IsEnabled)
        {
            RibbonCaptionBox.Focus();
            RibbonCaptionBox.SelectAll();
        }
    }

    private void OnRenameNodeClicked(object sender, RoutedEventArgs e)
    {
        var text = RibbonCaptionBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text) || selectedRibbonItem is null) return;
        CommitRibbonRename(selectedRibbonItem, text);
    }

    private void OnArrangementChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncUi || RibbonArrangementBox.SelectedIndex < 0) return;
        var rows = RibbonArrangementBox.SelectedIndex == 0 ? 0 : RibbonArrangementBox.SelectedIndex + 1;
        if (selectedRibbonItem is RibbonStackModel st)
        {
            var panel = FindParentPanel(st);
            if (panel is null) return;
            if (rows == 0)
            {
                var idx = panel.Items.IndexOf(st);
                panel.Items.RemoveAt(idx);
                for (var i = 0; i < st.Children.Count; i++)
                    panel.Items.Insert(idx + i, st.Children[i]);
                selectedRibbonItem = st.Children.FirstOrDefault() ?? (object)panel;
            }
            else
            {
                st.Rows = rows;
            }
            ribbonDirty = true;
            RenderRibbonView();
        }
        else if (selectedRibbonItem is RibbonPlacement rp && rp.Kind != "Separator")
        {
            var panel = FindParentPanel(rp);
            if (panel is null) return;
            var parentSt = FindParentStack(rp);
            if (parentSt is not null)
            {
                if (rows == 0)
                {
                    var stIdx = panel.Items.IndexOf(parentSt);
                    parentSt.Children.Remove(rp);
                    if (parentSt.Children.Count == 0) panel.Items.RemoveAt(stIdx);
                    else stIdx++;
                    panel.Items.Insert(Math.Clamp(stIdx, 0, panel.Items.Count), rp);
                }
                else
                {
                    parentSt.Rows = rows;
                }
                ribbonDirty = true;
                RenderRibbonView();
            }
            else if (rows > 0)
            {
                var idx = panel.Items.IndexOf(rp);
                var newStack = new RibbonStackModel("stack-" + Guid.NewGuid().ToString("N"), rows);
                newStack.Children.Add(rp);
                panel.Items[idx] = newStack;
                ribbonDirty = true;
                RenderRibbonView();
            }
        }
    }

    private void OnQuickMoveTabClicked(object sender, RoutedEventArgs e)
    {
        if (selectedRibbonItem is null || RibbonMoveTabBox.SelectedIndex < 0 || RibbonMoveTabBox.SelectedIndex >= ribbonTabs.Count) return;
        MoveRibbonPayloadToTab(selectedRibbonItem, ribbonTabs[RibbonMoveTabBox.SelectedIndex]);
        selectedTabIndex = RibbonMoveTabBox.SelectedIndex;
        ribbonDirty = true;
        RenderRibbonView();
    }

    private void OnAddStack2(object sender, RoutedEventArgs e) => AddStackToCurrentPanel(2);
    private void OnAddStack3(object sender, RoutedEventArgs e) => AddStackToCurrentPanel(3);
    private void AddStackToCurrentPanel(int rows)
    {
        var tab = ribbonTabs[selectedTabIndex];
        var panel = FindParentPanel(selectedRibbonItem) ?? tab.Panels.FirstOrDefault() ?? new RibbonPanelModel("도구");
        if (!tab.Panels.Contains(panel)) tab.Panels.Add(panel);
        var st = new RibbonStackModel("stack-" + Guid.NewGuid().ToString("N"), rows);
        InsertNearSelection(panel, st);
        selectedRibbonItem = st;
        ribbonDirty = true;
        RenderRibbonView();
    }

    private void OnAddPanel(object sender, RoutedEventArgs e)
    {
        var tab = ribbonTabs[selectedTabIndex];
        var panel = new RibbonPanelModel("새 패널 " + (tab.Panels.Count + 1));
        tab.Panels.Add(panel);
        selectedRibbonItem = panel;
        ribbonDirty = true;
        RenderRibbonView();
    }

    private void OnAddSeparator(object sender, RoutedEventArgs e)
    {
        var tab = ribbonTabs[selectedTabIndex];
        var panel = FindParentPanel(selectedRibbonItem) ?? tab.Panels.FirstOrDefault();
        if (panel is null) return;
        var sep = new RibbonPlacement("separator:" + Guid.NewGuid().ToString("N"), "구분선", Kind: "Separator");
        InsertNearSelection(panel, sep);
        selectedRibbonItem = sep;
        ribbonDirty = true;
        RenderRibbonView();
    }

    private void OnMoveUp(object sender, RoutedEventArgs e) => MoveSelectedRibbonItem(-1);
    private void OnMoveDown(object sender, RoutedEventArgs e) => MoveSelectedRibbonItem(1);
    private void MoveSelectedRibbonItem(int delta)
    {
        if (selectedRibbonItem is null) return;
        if (FindParentStack(selectedRibbonItem) is { } st && selectedRibbonItem is RibbonPlacement rp)
        {
            var i = st.Children.IndexOf(rp);
            var n = i + delta;
            if (n >= 0 && n < st.Children.Count) { st.Children.RemoveAt(i); st.Children.Insert(n, rp); ribbonDirty = true; RenderRibbonView(); }
            return;
        }
        var panel = FindParentPanel(selectedRibbonItem);
        if (panel is not null && selectedRibbonItem != panel)
        {
            var i = panel.Items.IndexOf(selectedRibbonItem);
            var n = i + delta;
            if (n >= 0 && n < panel.Items.Count) { panel.Items.RemoveAt(i); panel.Items.Insert(n, selectedRibbonItem); ribbonDirty = true; RenderRibbonView(); }
        }
    }

    private void OnDeleteNode(object sender, RoutedEventArgs e)
    {
        if (selectedRibbonItem is null) return;
        if (selectedRibbonItem is RibbonTabModel tm)
        {
            if (ribbonTabs.Count <= 1) return;
            ribbonTabs.Remove(tm);
            selectedTabIndex = Math.Clamp(selectedTabIndex, 0, ribbonTabs.Count - 1);
            selectedRibbonItem = ribbonTabs[selectedTabIndex];
        }
        else
        {
            RemoveRibbonPayload(selectedRibbonItem);
            selectedRibbonItem = null;
        }
        ribbonDirty = true;
        RenderRibbonView();
    }

    private void OnRibbonReloadFromDisk(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardRibbonChanges()) return;
        LoadRibbonState();
        RenderRibbonView();
    }

    private void OnRibbonDefaults(object sender, RoutedEventArgs e)
    {
        if (WpfMessageBox.Show(this, "편집 중인 배치를 기본 위치로 되돌립니까?", "기본 배치", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        var hostName = currentHost == "autocad" ? "AutoCAD" : currentHost == "navisworks" ? "Navisworks" : "Revit";
        var defaults = RibbonLayouts.Defaults(hostName, ribbonTools);
        ribbonTabs.Clear();
        foreach (var t in defaults.Tabs)
        {
            var tm = new RibbonTabModel(t.Name);
            foreach (var p in t.Panels)
            {
                var pm = new RibbonPanelModel(p.Name);
                PopulatePanelFromLayout(pm, p);
                tm.Panels.Add(pm);
            }
            ribbonTabs.Add(tm);
        }
        if (ribbonTabs.Count == 0) ribbonTabs.Add(new RibbonTabModel("RoBIM 도구"));
        selectedTabIndex = 0;
        selectedRibbonItem = ribbonTabs[0];
        ribbonDirty = true;
        RenderRibbonView();
    }

    private async void OnRibbonRecoverSessions(object sender, RoutedEventArgs e) => await RunBusyActionAsync(() => backend.ReprepareRevitSessionsFromModernAsync(), "현재 Revit에 다시 준비");

    private void OnRibbonCheckResult(object sender, RoutedEventArgs e)
    {
        var result = new RibbonLayouts(backend.CorePaths).RevitResult();
        WpfMessageBox.Show(this, result, "리본 적용 결과 확인");
    }

    private void OnRibbonExportSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            var layout = SnapshotRibbonLayout();
            var hostName = currentHost == "autocad" ? "AutoCAD" : currentHost == "navisworks" ? "Navisworks" : "Revit";
            var picker = new Microsoft.Win32.SaveFileDialog
            {
                Title = "리본 세팅 저장",
                Filter = "RoBIM 리본 세팅 (*.json)|*.json",
                FileName = $"robim-ribbon-{hostName.ToLowerInvariant()}.json"
            };
            if (picker.ShowDialog(this) != true) return;
            var json = System.Text.Json.JsonSerializer.Serialize(layout, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(picker.FileName, json);
            BottomStatusText.Text = "리본 세팅을 파일로 저장했습니다.";
        }
        catch (Exception ex) { WpfMessageBox.Show(this, ex.Message, "리본 세팅 저장"); }
    }

    private void OnRibbonImportSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!ConfirmDiscardRibbonChanges()) return;
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "리본 세팅 불러오기",
                Filter = "RoBIM 리본 세팅 (*.json)|*.json"
            };
            if (picker.ShowDialog(this) != true) return;
            var loaded = System.Text.Json.JsonSerializer.Deserialize<RibbonLayout>(File.ReadAllText(picker.FileName))
                ?? throw new IOException("리본 세팅 파일을 읽을 수 없습니다.");
            var hostName = currentHost == "autocad" ? "AutoCAD" : currentHost == "navisworks" ? "Navisworks" : "Revit";
            var normalized = loaded with { Host = hostName };
            RibbonLayouts.Validate(normalized);

            ribbonTabs.Clear();
            foreach (var tab in normalized.Tabs)
            {
                var tm = new RibbonTabModel(tab.Name);
                foreach (var panel in tab.Panels)
                {
                    var pm = new RibbonPanelModel(panel.Name);
                    PopulatePanelFromLayout(pm, panel);
                    tm.Panels.Add(pm);
                }
                ribbonTabs.Add(tm);
            }
            if (ribbonTabs.Count == 0) ribbonTabs.Add(new RibbonTabModel("RoBIM 도구"));
            selectedTabIndex = 0;
            selectedRibbonItem = ribbonTabs[0];
            ribbonDirty = true;
            RenderRibbonView();
            BottomStatusText.Text = "리본 세팅을 불러왔습니다. '적용'을 누르면 반영됩니다.";
        }
        catch (Exception ex) { WpfMessageBox.Show(this, ex.Message, "리본 세팅 불러오기"); }
    }

    private async void OnRibbonApply(object sender, RoutedEventArgs e)
    {
        try
        {
            var layout = SnapshotRibbonLayout();
            BottomStatusText.Text = await backend.SaveAndApplyRibbonForHostAsync(currentHost, layout);
            ribbonDirty = false;
        }
        catch (Exception ex) { WpfMessageBox.Show(this, ex.Message, "리본 적용"); }
    }

    private async void OnAccountSignIn(object sender, RoutedEventArgs e) => await RunBusyActionAsync(() => backend.SignInOrRefreshFromModernAsync(), "GitHub 연결");
    private async void OnAccountOtherLogin(object sender, RoutedEventArgs e) => await RunBusyActionAsync(() => backend.LoginOtherGitHubFromModernAsync(), "GitHub 로그인");
    private async void OnUseSavedAccount(object sender, RoutedEventArgs e)
    {
        var loginName = SavedAccountsBox.SelectedItem as string ?? "";
        await RunBusyActionAsync(() => backend.UseSavedAccountFromModernAsync(loginName), "계정 전환");
    }
    private void OnAccountOpenGitHub(object sender, RoutedEventArgs e) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://github.com/RoBIM-tech") { UseShellExecute = true });
    private void OnAccountSignOut(object sender, RoutedEventArgs e) { backend.SignOutFromModern(); RefreshAllViews(); }
    private async void OnCheckManagerUpdate(object sender, RoutedEventArgs e) => await RunBusyActionAsync(() => backend.CheckManagerUpdateFromModernAsync(), "Manager 업데이트 확인");
    private async void OnInstallManagerTest(object sender, RoutedEventArgs e) =>
        await RunBusyActionAsync(() => backend.InstallManagerUpdateFromModernAsync(test: true), "Manager TEST 설치");
    private async void OnInstallManagerUpdate(object sender, RoutedEventArgs e)
    {
        if (backend.IsManagerUpdateReadyToRestart)
        {
            try { backend.ApplyReadyManagerUpdateNow(); }
            catch (Exception ex) { WpfMessageBox.Show(this, ex.Message, "Manager 업데이트"); }
            return;
        }
        await RunBusyActionAsync(() => backend.InstallManagerUpdateFromModernAsync(), "Manager 업데이트");
    }
    private void OnLoginAutoCheckChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || syncUi) return;
        backend.SetAutoLoginOption(LoginAutoLoginCheck.IsChecked == true);
        RefreshAllViews();
    }

    private void LoadUiPreferences()
    {
        try
        {
            var file = Path.Combine(backend.CorePaths.Data, "ui-prefs.json");
            if (!File.Exists(file)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            if (doc.RootElement.TryGetProperty("cardTint", out var v) && v.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
                cardStatusTint = v.GetBoolean();
        }
        catch (Exception) { }
    }

    private void SaveUiPreferences()
    {
        try
        {
            Directory.CreateDirectory(backend.CorePaths.Data);
            var file = Path.Combine(backend.CorePaths.Data, "ui-prefs.json");
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new { cardTint = cardStatusTint }));
        }
        catch (Exception) { }
    }

    private void OnCardTintChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || syncUi) return;
        cardStatusTint = AccountCardTintCheck.IsChecked == true;
        SaveUiPreferences();
        RefreshAllViews();
    }

    private void OnOptionChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || syncUi) return;
        backend.SetAllowPrereleaseOption(AccountTestCheck.IsChecked == true);
        backend.SetAutoLoginOption(AccountAutoLoginCheck.IsChecked == true);
        backend.SetManagerAutoUpdateOption(AccountAutoUpdateCheck.IsChecked == true);
        backend.SetStartWithWindowsOption(AccountStartupCheck.IsChecked == true);
        RefreshAllViews();
    }
}
