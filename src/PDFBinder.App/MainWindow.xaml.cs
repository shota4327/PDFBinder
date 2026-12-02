using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PDFBinder.App.Helpers;
using PDFBinder.App.Models;
using PDFBinder.App.Services;
using PDFBinder.App.ViewModels;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;

namespace PDFBinder.App;

/// <summary>
/// アプリケーションのメインウィンドウ
/// </summary>
public partial class MainWindow : Window
{
    private readonly ISettingsService _settingsService;
    private readonly IDisplayProfileService _displayProfileService;
    private bool _isClosingConfirmed;
    private bool _isSettingsSaved;

    // ファイル選択プルダウンからのドラッグ切り離し状態
    private const double DocumentDragThresholdDip = 10.0;
    private DocumentSession? _dragCandidateSession;
    private Point _dragStartScreenDip;
    private Rect _dropdownScreenBoundsDip;
    private bool _isDraggingDocument;
    private Window? _dragPreviewWindow;
    private TextBlock? _dragPreviewHintText;
    private DispatcherTimer? _dragTrackingTimer;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    private const int VkLbutton = 0x01;
    private const int VkRbutton = 0x02;
    private const int VkEscape = 0x1B;
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    /// <summary>
    /// <see cref="MainWindow"/> の新しいインスタンスを初期化します。
    /// </summary>
    /// <param name="settingsService">設定サービス（テスト用DI、未指定時は既定の SettingsService）</param>
    /// <param name="displayProfileService">ディスプレイプロファイルサービス（テスト用DI、未指定時は既定の DisplayProfileService）</param>
    public MainWindow(ISettingsService? settingsService = null, IDisplayProfileService? displayProfileService = null)
    {
        _settingsService = settingsService ?? new SettingsService();
        _displayProfileService = displayProfileService ?? new DisplayProfileService();

        InitializeComponent();
        var vm = new MainViewModel();
        DataContext = vm;
        vm.RequestCloseWindow = OnViewModelRequestCloseWindow;
        vm.RequestOpenNewWindow = OnViewModelRequestOpenNewWindow;
        vm.TryActivateOpenDocumentInOtherWindow = filePath =>
            WindowActivationHelper.TryActivateWindowWithDocument(filePath, excludeWindow: this);

        CommandBindings.Add(new CommandBinding(SystemCommands.MinimizeWindowCommand, (s, e) => SystemCommands.MinimizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.MaximizeWindowCommand, (s, e) => SystemCommands.MaximizeWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.RestoreWindowCommand, (s, e) => SystemCommands.RestoreWindow(this)));
        CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (s, e) => SystemCommands.CloseWindow(this)));

        StateChanged += OnWindowStateChanged;

        RestoreWindowSettings();
        if (WindowState != WindowState.Minimized)
        {
            PreviousWindowState = WindowState;
        }
        WindowActivationHelper.RegisterWindow(this);
    }

    /// <summary>
    /// ViewModel からのウィンドウ終了要求を受け取り、確認済みフラグを立ててウィンドウを閉じます。
    /// </summary>
    private void OnViewModelRequestCloseWindow()
    {
        _isClosingConfirmed = true;
        SaveWindowSettings();
        Close();
    }

    /// <summary>
    /// ViewModel からの新規ウィンドウ作成要求を受け取り、空の新しいウィンドウを開きます。
    /// </summary>
    private void OnViewModelRequestOpenNewWindow()
    {
        App.OpenNewEmptyWindow(this);
    }

    /// <summary>
    /// キー入力を先行検知し、フォーカス位置に関わらずショートカットキーの確実な実行を制御します。
    /// </summary>
    /// <summary>
    /// ウィンドウの Win32 ハンドル作成時にシステムアクセントカラーの初期化および変更監視フックを登録します。
    /// </summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        SystemAccentColorHelper.Initialize(this);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        if (DataContext is not MainViewModel vm) return;

        // 0. パスワード入力ダイアログのキー制御
        if (HandlePasswordPromptKeyDown(vm, e)) return;

        // 1. エラー・警告通知ダイアログのキー制御
        if (HandleErrorDialogKeyDown(vm, e)) return;

        // 2. 保存確認ダイアログのキー制御
        if (HandleSaveConfirmationKeyDown(vm, e)) return;

        // 2. 印刷タスク待機ダイアログのキー制御
        if (HandlePrintWaitDialogKeyDown(vm, e)) return;

        // 3. 印刷確認ダイアログのキー制御
        if (HandlePrintDialogKeyDown(vm, e)) return;

        // 4. バージョン情報ダイアログのキー制御
        if (HandleAboutDialogKeyDown(vm, e)) return;

        // 3. テキストボックス編集中（ページ番号入力欄等）は、文字入力・カーソル移動・削除を優先
        if (Keyboard.FocusedElement is TextBoxBase || e.OriginalSource is TextBoxBase)
        {
            return;
        }

        // 3. 詳細ビューでのページ移動（PgUp/PgDn/矢印キー）
        if (HandlePageNavigationKeyDown(vm, e)) return;

        // 4. その他のグローバルショートカット（Window.InputBindings）
        HandleGlobalInputBindingsKeyDown(vm, e);
    }

    /// <summary>
    /// パスワード入力ダイアログ表示中のキーボード操作（Enterによる決定、Escによるキャンセル等）を先行処理します。
    /// </summary>
    private static bool HandlePasswordPromptKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        if (!vm.IsPasswordPromptVisible) return false;

        if (e.Key == Key.Enter)
        {
            vm.ConfirmPasswordPrompt();
            e.Handled = true;
            return true;
        }

        if (e.Key == Key.Escape)
        {
            vm.CancelPasswordPrompt();
            e.Handled = true;
            return true;
        }

        // パスワード入力ダイアログ表示中は、ダイアログ操作以外のグローバルショートカットキーを抑止
        if (Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Delete)
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// エラー・警告通知ダイアログ表示中のキーボード操作（Enter/Esc/Spaceによる閉じる等）を先行処理します。
    /// </summary>
    private static bool HandleErrorDialogKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        if (!vm.IsErrorDialogVisible) return false;

        if (e.Key is Key.Escape or Key.Enter or Key.Space)
        {
            vm.CloseErrorDialog();
            e.Handled = true;
            return true;
        }

        // エラー・警告通知ダイアログ表示中は、ダイアログ操作以外のグローバルショートカットキーを抑止
        if (Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Delete)
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 保存確認ダイアログ表示中のキーボード操作（Escによるキャンセル等）を先行処理します。
    /// </summary>
    private static bool HandleSaveConfirmationKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        if (!vm.IsSaveConfirmationVisible) return false;

        if (e.Key == Key.Escape)
        {
            vm.ConfirmSave(SaveConfirmationResult.Cancel);
            e.Handled = true;
            return true;
        }

        // 保存確認ダイアログ表示中は、ダイアログ操作以外のグローバルショートカットキーを抑止
        if (Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Delete)
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 印刷タスク待機ダイアログ表示中のキーボード操作（Escによるキャンセル等）を先行処理します。
    /// </summary>
    private static bool HandlePrintWaitDialogKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        if (!vm.IsPrintWaitDialogVisible) return false;

        if (e.Key == Key.Escape)
        {
            vm.CancelPrintWaitCommand.Execute(null);
            e.Handled = true;
            return true;
        }

        // 印刷待機ダイアログ表示中は、ダイアログ操作以外のグローバルショートカットキーを抑止
        if (Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Delete)
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 印刷確認ダイアログ表示中のキーボード操作（Escによるキャンセル等）を先行処理します。
    /// </summary>
    private static bool HandlePrintDialogKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        if (!vm.IsPrintDialogVisible) return false;

        if (e.Key == Key.Escape)
        {
            vm.ClosePrintDialogCommand.Execute(null);
            e.Handled = true;
            return true;
        }

        // 印刷ダイアログ表示中は、ダイアログ操作以外のグローバルショートカットキーを抑止
        if (Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Delete)
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// バージョン情報ダイアログ表示中のキーボード操作（Escによる閉じる等）を先行処理します。
    /// </summary>
    private static bool HandleAboutDialogKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        if (!vm.IsAboutDialogVisible) return false;

        if (e.Key == Key.Escape)
        {
            vm.CloseAboutCommand.Execute(null);
            e.Handled = true;
            return true;
        }

        // バージョン情報ダイアログ表示中は、ダイアログ操作以外のグローバルショートカットキーを抑止
        if (Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.Delete)
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 詳細ビューにおけるPgUp/PgDnおよび矢印キー（↑↓←→）によるページ移動を先行処理します。
    /// </summary>
    private static bool HandlePageNavigationKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (HandlePageNavigation(vm, key, modifiers))
        {
            e.Handled = true;
            return true;
        }

        // 右綴じ見開き時は Left/Right の意味が Window.InputBindings の既定方向と逆になるため、
        // 端ページ到達で移動不可の場合も InputBindings へフォールバックさせずに消費する
        if (vm.IsDetailViewActive &&
            modifiers == ModifierKeys.None &&
            vm.DetailEditor is { IsTwoPageMode: true, IsRightToLeft: true } &&
            key is Key.Left or Key.Right)
        {
            e.Handled = true;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 指定されたキーおよび修飾キーをもとにページ移動コマンドを実行可能か判定し、実行します（テスト可能な静的ヘルパー）。
    /// 右綴じ見開き時は左右矢印キー（← / →）の移動方向を読み順に合わせて反転します。
    /// </summary>
    internal static bool HandlePageNavigation(MainViewModel vm, Key key, ModifierKeys modifiers)
    {
        if (modifiers != ModifierKeys.None) return false;

        bool reverseLeftRight = vm.DetailEditor is { IsTwoPageMode: true, IsRightToLeft: true };
        bool requestPrevious = key is Key.PageUp or Key.Up ||
                               (key == Key.Left && !reverseLeftRight) ||
                               (key == Key.Right && reverseLeftRight);
        bool requestNext = key is Key.PageDown or Key.Down ||
                           (key == Key.Right && !reverseLeftRight) ||
                           (key == Key.Left && reverseLeftRight);

        if (requestPrevious && vm.CanGoToPreviousPage)
        {
            vm.GoToPreviousPageCommand.Execute(null);
            return true;
        }

        if (requestNext && vm.CanGoToNextPage)
        {
            vm.GoToNextPageCommand.Execute(null);
            return true;
        }

        return false;
    }

    /// <summary>
    /// ウィンドウのInputBindingsに定義されたショートカットを先行実行し、子コントロールによる消費を防ぎます。
    /// </summary>
    private bool HandleGlobalInputBindingsKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;

        // 選択ツールでインクストロークが選択されている場合は、ストローク消去を優先するためDeleteキーをパススルー
        if (key == Key.Delete && modifiers == ModifierKeys.None && vm.IsDetailViewActive)
        {
            if (Keyboard.FocusedElement is InkCanvas inkCanvas && inkCanvas.GetSelectedStrokes().Count > 0)
            {
                return false;
            }
        }

        foreach (InputBinding ib in InputBindings)
        {
            if (ib is KeyBinding kb && kb.Key == key && kb.Modifiers == modifiers)
            {
                if (kb.Command != null && kb.Command.CanExecute(kb.CommandParameter))
                {
                    kb.Command.Execute(kb.CommandParameter);
                    e.Handled = true;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 設定情報から現在のディスプレイ環境に応じたウィンドウサイズおよび最大化状態を復元します。
    /// </summary>
    private void RestoreWindowSettings()
    {
        var settings = _settingsService.Load();
        var effective = _displayProfileService.ResolveEffectiveWindowSettings(settings);

        var workArea = SystemParameters.WorkArea;
        var (adjustedWidth, adjustedHeight) = WindowBoundsHelper.AdjustBounds(
            effective.Width,
            effective.Height,
            workArea.Width,
            workArea.Height,
            MinWidth,
            MinHeight);

        Width = adjustedWidth;
        Height = adjustedHeight;

        if (effective.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    /// <summary>
    /// 現在のウィンドウサイズおよび最大化状態を設定情報（ディスプレイプロファイル別および共通設定）へ保存します。
    /// </summary>
    private void SaveWindowSettings()
    {
        if (_isSettingsSaved) return;
        _isSettingsSaved = true;

        var settings = _settingsService.Load() ?? new AppSettings();
        settings.Window ??= new WindowSettings();
        settings.DisplayProfiles ??= new Dictionary<string, WindowSettings>();

        var currentSettings = CaptureCurrentWindowSettings();

        // 共通フォールバック設定を更新
        settings.Window.Width = currentSettings.Width;
        settings.Window.Height = currentSettings.Height;
        settings.Window.IsMaximized = currentSettings.IsMaximized;

        // 現在のディスプレイプロファイル別設定を更新
        var profileKey = _displayProfileService.GetCurrentProfileKey();
        settings.DisplayProfiles[profileKey] = currentSettings;

        _settingsService.Save(settings);
    }

    /// <summary>
    /// 現在のウィンドウの表示状態（幅・高さ・最大化状態）を取得します。
    /// </summary>
    private WindowSettings CaptureCurrentWindowSettings()
    {
        var current = new WindowSettings();

        if (WindowState == WindowState.Maximized)
        {
            current.IsMaximized = true;
            var bounds = RestoreBounds;
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                current.Width = bounds.Width;
                current.Height = bounds.Height;
            }
        }
        else if (WindowState == WindowState.Normal)
        {
            current.IsMaximized = false;
            current.Width = ActualWidth > 0 ? ActualWidth : Width;
            current.Height = ActualHeight > 0 ? ActualHeight : Height;
        }
        else // 最小化時
        {
            current.IsMaximized = false;
            var bounds = RestoreBounds;
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                current.Width = bounds.Width;
                current.Height = bounds.Height;
            }
        }

        return current;
    }

    /// <summary>
    /// ウィンドウ終了時に未保存の変更や実行中の印刷タスクがある場合、確認・待機ダイアログを表示して終了処理を制御します。
    /// </summary>
    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);

        if (_isClosingConfirmed)
        {
            SaveWindowSettings();
            return;
        }

        if (DataContext is not MainViewModel vm)
        {
            SaveWindowSettings();
            return;
        }

        // 1. 未保存変更の確認（優先順位1）
        if (vm.HasModifiedDocuments)
        {
            // 既に確認ダイアログが表示中の場合は多重呼び出しを防止
            if (vm.IsSaveConfirmationVisible)
            {
                e.Cancel = true;
                return;
            }

            // 未保存変更があるため一旦ウィンドウクローズをキャンセルし、順次確認を実施
            e.Cancel = true;

            bool canClose = await vm.ConfirmSaveAllAsync();
            if (!canClose)
            {
                return;
            }

            // 未保存変更の処理完了後、印刷タスク残存を確認
            if (vm.HasActivePrintTasks)
            {
                vm.ShowPrintWaitDialog();
                return;
            }

            _isClosingConfirmed = true;
            SaveWindowSettings();
            Close();
            return;
        }

        // 2. 印刷タスク残存の確認（優先順位2）
        if (vm.HasActivePrintTasks)
        {
            e.Cancel = true;
            vm.ShowPrintWaitDialog();
            return;
        }

        // 未保存変更も印刷タスクもない場合はそのまま自然にクローズ
        SaveWindowSettings();
    }

    private void OnFileDropdownItemClick(object sender, RoutedEventArgs e)
    {
        if (_isDraggingDocument) return;

        _dragCandidateSession = null;
        if (FindName("FileDropdownToggle") is System.Windows.Controls.Primitives.ToggleButton toggle)
        {
            toggle.IsChecked = false;
        }
    }

    private void OnFileDropdownCloseClick(object sender, RoutedEventArgs e)
    {
        _dragCandidateSession = null;
        if (FindName("FileDropdownToggle") is System.Windows.Controls.Primitives.ToggleButton toggle)
        {
            toggle.IsChecked = false;
        }
    }

    private void OnFileDropdownPopupClosed(object? sender, EventArgs e)
    {
        if (!_isDraggingDocument)
        {
            _dragCandidateSession = null;
        }
    }

    /// <summary>
    /// ファイル選択プルダウン項目での左ボタン押下時にドラッグ開始候補を記録します。
    /// 通常クリックによるファイル切り替えを妨げないよう、ボタン本来のクリック処理には干渉しません。
    /// </summary>
    private void OnFileDropdownItemPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DocumentSession session } &&
            DataContext is MainViewModel vm &&
            vm.CanDetachDocument(session))
        {
            _dragCandidateSession = session;
            _dragStartScreenDip = GetCursorPositionDip();
            _dropdownScreenBoundsDip = FileDropdownPopupBorder is Visual borderVisual
                ? GetElementScreenBoundsDip(borderVisual)
                : Rect.Empty;
        }
        else
        {
            _dragCandidateSession = null;
        }
    }

    /// <summary>
    /// ファイル選択プルダウン項目でのドラッグ移動量が閾値を超えた場合、OLE ドラッグ＆ドロップを開始します。
    /// </summary>
    private void OnFileDropdownItemPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isDraggingDocument || _dragCandidateSession == null) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragCandidateSession = null;
            return;
        }

        var currentDip = GetCursorPositionDip();
        double thresholdX = Math.Max(DocumentDragThresholdDip, SystemParameters.MinimumHorizontalDragDistance);
        double thresholdY = Math.Max(DocumentDragThresholdDip, SystemParameters.MinimumVerticalDragDistance);

        if (WindowDropTargetHelper.HasExceededDragThreshold(
                _dragStartScreenDip,
                currentDip,
                thresholdX,
                thresholdY))
        {
            var session = _dragCandidateSession;
            if (sender is UIElement el && el.IsMouseCaptured)
            {
                el.ReleaseMouseCapture();
            }
            e.Handled = true;
            BeginDocumentDrag(session, currentDip);
        }
    }

    /// <summary>
    /// ポップアップを閉じ、タイマーベースの軽量ドラッグ追跡を開始します。
    /// OLE のモーダルループやマウスキャプチャに依存しないため、ウィンドウ内外問わずボタン解放を即座に検知します。
    /// </summary>
    private void BeginDocumentDrag(DocumentSession session, Point currentDip)
    {
        StopDocumentDragTracking();

        _isDraggingDocument = true;
        _dragCandidateSession = null;

        if (FindName("FileDropdownToggle") is ToggleButton toggle)
        {
            toggle.IsChecked = false;
        }

        if (!IsPrimaryMouseButtonDown())
        {
            _isDraggingDocument = false;
            var dropPointDip = GetCursorPositionDip();
            _ = Dispatcher.InvokeAsync(
                async () => await CompleteDocumentDragAsync(session, dropPointDip),
                DispatcherPriority.Normal);
            return;
        }

        CreateDragPreviewWindow(session, currentDip);
        UpdateDragPreviewPositionAndHint(currentDip);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += async (_, _) => await OnDocumentDragTrackingTickAsync(session);
        _dragTrackingTimer = timer;
        timer.Start();
    }

    /// <summary>
    /// ドラッグ追跡中のフレームごとの位置更新・Escキャンセル・ボタン解放完了を処理します。
    /// </summary>
    private async Task OnDocumentDragTrackingTickAsync(DocumentSession session)
    {
        if (!_isDraggingDocument)
        {
            StopDocumentDragTracking();
            return;
        }

        if (IsEscapeKeyDown())
        {
            StopDocumentDragTracking();
            return;
        }

        var currentDip = GetCursorPositionDip();
        if (!IsPrimaryMouseButtonDown())
        {
            StopDocumentDragTracking();
            await CompleteDocumentDragAsync(session, currentDip);
            return;
        }

        UpdateDragPreviewPositionAndHint(currentDip);
    }

    /// <summary>
    /// ドラッグ追跡タイマーとフローティングプレビューウィンドウを確実に停止・破棄します。
    /// </summary>
    private void StopDocumentDragTracking()
    {
        _isDraggingDocument = false;

        if (_dragTrackingTimer != null)
        {
            _dragTrackingTimer.Stop();
            _dragTrackingTimer = null;
        }

        if (_dragPreviewWindow != null)
        {
            var preview = _dragPreviewWindow;
            _dragPreviewWindow = null;
            _dragPreviewHintText = null;
            try
            {
                preview.Hide();
                preview.Close();
            }
            catch
            {
                // 既に閉じられている場合は無視
            }
        }
        else
        {
            _dragPreviewHintText = null;
        }
    }

    private static bool IsPrimaryMouseButtonDown()
    {
        int primaryKey = SystemParameters.SwapButtons ? VkRbutton : VkLbutton;
        return (GetAsyncKeyState(primaryKey) & 0x8000) != 0;
    }

    private static bool IsEscapeKeyDown()
    {
        return (GetAsyncKeyState(VkEscape) & 0x8000) != 0;
    }

    private void UpdateDragPreviewPositionAndHint(Point currentDip)
    {
        if (_dragPreviewWindow != null)
        {
            _dragPreviewWindow.Left = currentDip.X + 14;
            _dragPreviewWindow.Top = currentDip.Y + 14;
        }

        if (_dragPreviewHintText != null)
        {
            if (WindowDropTargetHelper.IsInsideRect(currentDip, _dropdownScreenBoundsDip))
            {
                _dragPreviewHintText.Text = "キャンセル";
            }
            else if (FindOtherTargetWindow(currentDip) != null)
            {
                _dragPreviewHintText.Text = "このウィンドウへ移動";
            }
            else if (DataContext is MainViewModel vm && vm.Documents.Count <= 1)
            {
                _dragPreviewHintText.Text = "ウィンドウを移動";
            }
            else
            {
                _dragPreviewHintText.Text = "新しいウィンドウで開く";
            }
        }
    }

    /// <summary>
    /// ドラッグ中の半透明フローティングプレビューウィンドウを生成して表示します。
    /// </summary>
    private void CreateDragPreviewWindow(DocumentSession session, Point currentDip)
    {
        var iconFont = TryFindResource("IconFontFamily") as FontFamily ?? FontFamily;
        var surfaceBg = TryFindResource("SurfaceBackgroundBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(37, 37, 38));
        var accentBrush = TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;
        var textPrimary = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.White;
        var textSecondary = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.LightGray;

        _dragPreviewHintText = new TextBlock
        {
            Text = "新しいウィンドウで開く",
            FontSize = 11,
            Foreground = textSecondary,
            Margin = new Thickness(0, 2, 0, 0)
        };

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(new TextBlock
        {
            Text = "\uE873",
            FontFamily = iconFont,
            FontSize = 18,
            Foreground = accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });

        var textStack = new StackPanel();
        textStack.Children.Add(new TextBlock
        {
            Text = session.DisplayTitle,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = textPrimary,
            MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        textStack.Children.Add(_dragPreviewHintText);
        panel.Children.Add(textStack);

        var card = new Border
        {
            Background = surfaceBg,
            BorderBrush = accentBrush,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 12, 8),
            Opacity = 0.92,
            Child = panel
        };

        var previewWindow = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Topmost = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            IsHitTestVisible = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = card,
            Left = currentDip.X + 14,
            Top = currentDip.Y + 14
        };
        previewWindow.SourceInitialized += (_, _) =>
        {
            var previewHwnd = new WindowInteropHelper(previewWindow).Handle;
            if (previewHwnd != IntPtr.Zero)
            {
                int exStyle = GetWindowLong(previewHwnd, GwlExStyle);
                SetWindowLong(previewHwnd, GwlExStyle, exStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);
            }
        };
        _dragPreviewWindow = previewWindow;
        previewWindow.Show();
    }

    /// <summary>
    /// ドロップ位置に応じて、キャンセル・既存ウィンドウへの統合（元ウィンドウ自動終了含む）・新規ウィンドウ作成・自ウィンドウ移動を実行します。
    /// </summary>
    private async Task CompleteDocumentDragAsync(DocumentSession session, Point dropPointDip)
    {
        if (DataContext is not MainViewModel vm) return;
        if (WindowDropTargetHelper.IsInsideRect(dropPointDip, _dropdownScreenBoundsDip)) return;

        var targetWindow = FindOtherTargetWindow(dropPointDip);
        if (targetWindow?.DataContext is MainViewModel targetVm)
        {
            bool isLastDocument = vm.Documents.Count <= 1;
            bool detached = await vm.DetachDocumentSessionAsync(session);
            if (!detached) return;

            targetVm.AttachDocumentSession(session);
            WindowActivationHelper.BringToForeground(targetWindow);

            if (isLastDocument)
            {
                Close();
            }
            return;
        }

        // 1ファイルのみ開いている状態で別ウィンドウ外へドロップした場合は、自ウィンドウ自体を移動
        if (vm.Documents.Count <= 1)
        {
            MoveCurrentWindowToDropPoint(dropPointDip);
            return;
        }

        bool detachedToNew = await vm.DetachDocumentSessionAsync(session);
        if (!detachedToNew) return;

        App.OpenWindowWithSession(session, dropPointDip);
    }

    /// <summary>
    /// 現在のウィンドウをドロップ位置へ移動します（最大化中は通常表示に復元してから配置）。
    /// </summary>
    private void MoveCurrentWindowToDropPoint(Point dropPointDip)
    {
        double targetWidth = WindowState == WindowState.Maximized && RestoreBounds.Width > 0
            ? RestoreBounds.Width
            : (ActualWidth > 0 ? ActualWidth : Width);
        double targetHeight = WindowState == WindowState.Maximized && RestoreBounds.Height > 0
            ? RestoreBounds.Height
            : (ActualHeight > 0 ? ActualHeight : Height);

        if (WindowState == WindowState.Maximized)
        {
            WindowState = WindowState.Normal;
        }

        var boundsArea = ResolveDropBoundsArea(dropPointDip);
        var pos = WindowDropTargetHelper.CalculateNewWindowPosition(
            dropPointDip,
            targetWidth,
            targetHeight,
            boundsArea);

        Left = pos.X;
        Top = pos.Y;
        WindowActivationHelper.BringToForeground(this);
    }

    internal static Rect ResolveDropBoundsArea(Point dropPointDip)
    {
        var workArea = SystemParameters.WorkArea;
        if (WindowDropTargetHelper.IsInsideRect(dropPointDip, workArea))
        {
            return workArea;
        }

        return new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
    }

    private MainWindow? FindOtherTargetWindow(Point pointDip)
    {
        var entries = WindowActivationHelper.GetOpenWindows()
            .Where(w => !ReferenceEquals(w, this))
            .Select(w => new WindowBoundsEntry<MainWindow>(
                w,
                GetWindowBoundsDip(w),
                w.IsVisible,
                w.WindowState == WindowState.Minimized));

        return WindowDropTargetHelper.FindTargetWindow(pointDip, entries);
    }

    private Point GetCursorPositionDip()
    {
        if (!GetCursorPos(out var pt)) return new Point(0, 0);
        var transform = GetTransformFromDevice(this);
        return transform.Transform(new Point(pt.X, pt.Y));
    }

    private static Rect GetElementScreenBoundsDip(Visual visual)
    {
        if (visual is not FrameworkElement fe || !fe.IsVisible) return Rect.Empty;

        try
        {
            var topLeftPhysical = fe.PointToScreen(new Point(0, 0));
            var bottomRightPhysical = fe.PointToScreen(new Point(fe.ActualWidth, fe.ActualHeight));
            var transform = GetTransformFromDevice(visual);
            var topLeft = transform.Transform(topLeftPhysical);
            var bottomRight = transform.Transform(bottomRightPhysical);
            return new Rect(topLeft, bottomRight);
        }
        catch
        {
            return Rect.Empty;
        }
    }

    private static Rect GetWindowBoundsDip(MainWindow window)
    {
        if (!window.IsVisible || window.WindowState == WindowState.Minimized) return Rect.Empty;

        try
        {
            var topLeftPhysical = window.PointToScreen(new Point(0, 0));
            var transform = GetTransformFromDevice(window);
            var topLeft = transform.Transform(topLeftPhysical);
            double width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
            double height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
            return new Rect(topLeft.X, topLeft.Y, width, height);
        }
        catch
        {
            return new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
        }
    }

    private static Matrix GetTransformFromDevice(Visual visual)
    {
        return PresentationSource.FromVisual(visual)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
    }

    /// <summary>
    /// タイトルバー中央のファイル切り替えポップアップをトグルボタンの中央揃えで配置します。
    /// </summary>
    private CustomPopupPlacement[] OnFileDropdownPopupPlacement(Size popupSize, Size targetSize, Point offset)
    {
        return CalculateFileDropdownPopupPlacement(popupSize, targetSize, offset);
    }

    /// <summary>
    /// ポップアップがトグルボタンの中央下部に揃う座標を計算します（テスト用ヘルパー）。
    /// </summary>
    internal static CustomPopupPlacement[] CalculateFileDropdownPopupPlacement(Size popupSize, Size targetSize, Point offset)
    {
        // トグルボタンの中心とポップアップの中心が一致するように X 座標をオフセット
        double x = (targetSize.Width - popupSize.Width) / 2.0;
        double y = targetSize.Height + 2.0;
        return [new CustomPopupPlacement(new Point(x, y), PopupPrimaryAxis.Horizontal)];
    }

    /// <summary>
    /// ウィンドウが閉じられた際の最終処理を行います。
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        StopDocumentDragTracking();
        SaveWindowSettings();
        if (_displayProfileService is IDisposable disposableProfileService)
        {
            disposableProfileService.Dispose();
        }
    }

    /// <summary>
    /// 最小化される直前のウィンドウ状態（通常表示または最大化）
    /// </summary>
    public WindowState PreviousWindowState { get; private set; } = WindowState.Normal;

    /// <summary>
    /// ウィンドウ状態の変更を検知し、最大化/復元ボタンのグリフとツールチップを更新します。
    /// </summary>
    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
        {
            PreviousWindowState = WindowState;
        }

        if (WindowState == WindowState.Maximized)
        {
            MaximizeRestoreGlyph.Text = "\uE3E0";
            MaximizeRestoreButton.ToolTip = "元に戻す";
        }
        else
        {
            MaximizeRestoreGlyph.Text = "\uE3C6";
            MaximizeRestoreButton.ToolTip = "最大化";
        }
    }

    /// <summary>
    /// 最大化/復元ボタンのクリックを処理します。
    /// </summary>
    private void OnMaximizeRestoreClicked(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    /// <summary>
    /// メイン領域へのドラッグ進入時の処理を行います。
    /// </summary>
    private void OnMainAreaDragEnter(object sender, DragEventArgs e)
    {
        UpdateDragState(e);
    }

    /// <summary>
    /// メイン領域上でのドラッグ移動中の処理を行います。
    /// </summary>
    private void OnMainAreaDragOver(object sender, DragEventArgs e)
    {
        UpdateDragState(e);
    }

    /// <summary>
    /// ドラッグ離脱時の処理を行います。
    /// </summary>
    private void OnMainAreaDragLeave(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsDragOver = false;
        }
    }

    /// <summary>
    /// メイン領域への外部ファイルドロップを処理します。
    /// </summary>
    private async void OnMainAreaDrop(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsDragOver = false;

            // グリッドビュー表示中かつページが存在し、PDFが含まれる場合は、GridView 側の OnGridDrop に委ねる
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                bool hasPdf = files != null && files.Any(f => f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
                if (!vm.IsDetailViewActive && vm.Document.Pages.Count > 0 && hasPdf)
                {
                    return;
                }

                await vm.HandleFileDropAsync(files);
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// ドラッグ中のデータ種別を判定し、ドロップ効果およびオーバーレイ表示状態を更新します。
    /// </summary>
    private void UpdateDragState(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && DataContext is MainViewModel vm)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            bool hasSupportedFile = files != null && files.Any(IsSupportedDropFile);
            if (hasSupportedFile)
            {
                e.Effects = DragDropEffects.Copy;
                // 詳細ビュー表示中のみ全画面ドロップオーバーレイを表示
                if (vm.Document.Pages.Count > 0 && vm.IsDetailViewActive)
                {
                    vm.IsDragOver = true;
                    e.Handled = true;
                }
                else
                {
                    vm.IsDragOver = false;
                }
                return;
            }
        }

        e.Effects = DragDropEffects.None;
        if (DataContext is MainViewModel vmReset)
        {
            vmReset.IsDragOver = false;
        }
    }

    private static bool IsSupportedDropFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = System.IO.Path.GetExtension(path);
        return string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase);
    }


    /// <summary>
    /// ステータスバーのページ番号入力欄でのEnterキー押下時にバインディングを更新してフォーカスを外します。
    /// </summary>
    private void OnPageNumberTextBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && sender is System.Windows.Controls.TextBox tb)
        {
            var binding = tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty);
            binding?.UpdateSource();
            tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        }
    }

    /// <summary>
    /// タイトルバーのアプリアイコンクリック時にプルダウン（コンテキストメニュー）を表示します。
    /// </summary>
    private void OnAppIconButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.ContextMenu != null)
        {
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.Placement = PlacementMode.Bottom;
            button.ContextMenu.IsOpen = true;
        }
    }
}