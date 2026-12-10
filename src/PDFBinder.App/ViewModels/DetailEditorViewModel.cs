using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PDFBinder.App.Controls;
using PDFBinder.App.Helpers;
using PDFBinder.App.Models;
using PDFBinder.Core.Helpers;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;

namespace PDFBinder.App.ViewModels;

/// <summary>
/// ページ詳細手書きエディタのViewModel
/// </summary>
public partial class DetailEditorViewModel : ObservableObject, IDisposable
{
    private IPdfRenderer _pdfRenderer;
    private readonly IStrokeCacheService _strokeCacheService;
    private readonly Action _onBackToGrid;
    private readonly Func<int, PdfPageModel?> _pageLookup;

    /// <summary>ドキュメント共有のUndo/Redo履歴サービス</summary>
    public IUndoRedoService? UndoRedoService { get; set; }

    /// <summary>外部（Undo/Redo等）によって特定ページの手書きストロークが変更された際の通知イベント</summary>
    public event Action<PdfPageModel>? InkStrokesExternallyModified;

    private CancellationTokenSource? _renderCts;
    private long _renderGeneration;
    private bool _isDisposed;
    private bool _suppressDisplayModeChangedSideEffects;

    /// <summary>
    /// ズーム操作後の動的レンダリング遅延（デバウンス）時間（ミリ秒）
    /// </summary>
    public int DebounceDelayMs { get; set; } = 150;

    /// <summary>
    /// ページ切り替え後の動的レンダリング遅延（デバウンス）時間（ミリ秒）
    /// </summary>
    public int PageSwitchDebounceDelayMs { get; set; } = 75;

    /// <summary>
    /// ポイント単位（72pt/inch）をWPF論理ピクセル（96DIP/inch）に変換する標準基準スケール係数（約1.333）
    /// </summary>
    public const double PtToDipScale = 96.0 / 72.0;

    /// <summary>
    /// （後方互換用）詳細エディタ表示用の最大高解像度スケール係数
    /// </summary>
    public const double EditorRenderScale = 3.0;

    /// <summary>レンダリング最小ピクセル寸法（極端な縮小時の下限保護）</summary>
    public const int MinRenderDimension = 200;

    /// <summary>レンダリング最大ピクセル寸法（過大メモリ確保防止の上限保護）</summary>
    public const int MaxRenderDimension = 8192;

    /// <summary>選択的レンダリングを適用する拡大率の閾値（600%超で現在ページのみに限定）</summary>
    public const double SelectiveRenderZoomThreshold = 6.0;

    /// <summary>ドキュメント初回読み込み時に先行レンダリングを行う最大ページ数（先頭4ページ）</summary>
    public const int InitialLoadMaxPageCount = 4;

    /// <summary>画面外背景画像をアンロードする際の保持ページ半径（前後3ページ）</summary>
    public const int BackgroundEvictionPageRadius = 3;

    /// <summary>連続表示モードにおいて現在画面内（ビューポート内）に見えているページを取得するプロバイダー</summary>
    public Func<IEnumerable<DetailPageItemViewModel>>? VisiblePagesProvider { get; set; }

    /// <summary>スクロールバー幅の見込み値（DIP）</summary>
    public const double ScrollBarWidth = 18.0;

    /// <summary>WPFレイアウト計算の丸め誤差によるスクロールバー誤出現を防ぐセーフティバッファ（DIP）</summary>
    public const double SafetyBuffer = 2.0;

    /// <summary>ScrollViewer の内側余白（上下左右各5px）</summary>
    public const double ScrollViewerPadding = 5.0;

    /// <summary>ページの影描画用マージン（上下左右各20px）</summary>
    public const double PageShadowMargin = 20.0;

    /// <summary>フィット計算で使用する水平方向の合計余白（Padding左右計10px + 影マージン左右計40px = 50px）</summary>
    public const double TotalHorizontalMargin = (ScrollViewerPadding + PageShadowMargin) * 2;

    /// <summary>フィット計算で使用する垂直方向の合計余白（Padding上下計10px + 影マージン上下計40px = 50px）</summary>
    public const double TotalVerticalMargin = (ScrollViewerPadding + PageShadowMargin) * 2;

    /// <summary>下部ステータスバーの高さ（オーバーレイ領域）</summary>
    public const double StatusBarHeight = 42.0;

    /// <summary>単一ページ表示時のフィット計算で使用する垂直方向の合計余白（TotalVerticalMargin 50px + ステータスバー42px = 92px）</summary>
    public const double SinglePageTotalVerticalMargin = TotalVerticalMargin + StatusBarHeight;

    private Color _penColor = Colors.Black;
    private double _penThickness = 1.0;
    private Color _highlighterColor = YellowPresetColor;
    private double _highlighterThickness = 12.0;
    private double _eraserPointThickness = 12.0;

    /// <summary>
    /// 詳細ビューの 4 段階優先レンダリングパイプラインを実行するための外部ハンドラー（MainViewModelとの連携用、引数はデバウンスミリ秒）。
    /// nullの場合は DetailEditorViewModel 単体で Step 1 および Step 3 を直接レンダリングします。
    /// </summary>
    public Func<int, Task>? PipelineExecutionHandler { get; set; }

    /// <summary>見開き表示時の左右ページ間余白（論理DIP）</summary>
    public const double SpreadPageGap = DetailSpreadRowViewModel.DefaultPageGap;

    private readonly BulkObservableCollection<DetailPageItemViewModel> _pages = new();
    private readonly BulkObservableCollection<DetailSpreadRowViewModel> _spreadRows = new();

    /// <summary>
    /// 全ページの表示状態を管理するコレクション
    /// </summary>
    public ObservableCollection<DetailPageItemViewModel> Pages => _pages;

    /// <summary>
    /// 見開き表示用の行コレクション（最大2ページ/行）
    /// </summary>
    public ObservableCollection<DetailSpreadRowViewModel> SpreadRows => _spreadRows;

    private DetailSpreadRowViewModel? _currentSpreadRow;

    /// <summary>
    /// 現在表示・選択中のページが属する見開き行を取得します。
    /// </summary>
    public DetailSpreadRowViewModel? CurrentSpreadRow
    {
        get => _currentSpreadRow;
        private set => SetProperty(ref _currentSpreadRow, value);
    }

    /// <summary>
    /// 現在表示中・操作対象のページ
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageBackground))]
    [NotifyPropertyChangedFor(nameof(CurrentPageItem))]
    [NotifyPropertyChangedFor(nameof(CurrentPageIndex))]
    [NotifyPropertyChangedFor(nameof(CanGoToPreviousPage))]
    [NotifyPropertyChangedFor(nameof(CanGoToNextPage))]
    [NotifyPropertyChangedFor(nameof(CurrentPageNumber))]
    private PdfPageModel? _currentPage;

    /// <summary>
    /// 現在表示中ページの背景画像（後方互換用）
    /// </summary>
    public BitmapSource? PageBackground
    {
        get => CurrentPageItem?.PageBackground;
        set
        {
            if (CurrentPageItem != null)
            {
                CurrentPageItem.PageBackground = value;
                OnPropertyChanged(nameof(PageBackground));
            }
        }
    }

    private DetailPageItemViewModel? _cachedCurrentPageItem;
    private int _cachedCurrentPageIndex = -1;
    private bool _isCurrentPageCacheValid;

    /// <summary>
    /// 現在アクティブなページのDetailPageItemViewModelを取得します。
    /// </summary>
    public DetailPageItemViewModel? CurrentPageItem
    {
        get
        {
            EnsureCurrentPageCache();
            return _cachedCurrentPageItem;
        }
    }

    /// <summary>
    /// 指定ページへのスクロール要求を通知するイベント
    /// </summary>
    public event Action<PdfPageModel>? ScrollToPageRequested;

    [ObservableProperty]
    private EditorToolMode _selectedTool = EditorToolMode.Hand;

    [ObservableProperty]
    private Color _selectedColor = Colors.Black;

    [ObservableProperty]
    private double _strokeThickness = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTogglePenPressure))]
    private bool _isStraightLine;

    [ObservableProperty]
    private bool _isPenPressureEnabled;

    /// <summary>
    /// ビューポート全域でのタッチ操作（パン・ピンチズーム）中であるか
    /// </summary>
    [ObservableProperty]
    private bool _isTouchInteracting;

    /// <summary>
    /// 現在のモニターのDPIスケール倍率（100%=1.0, 150%=1.5, 200%=2.0等）
    /// </summary>
    [ObservableProperty]
    private double _dpiScale = 1.0;

    partial void OnDpiScaleChanged(double value)
    {
        _ = ScheduleDynamicRender(immediate: false);
    }

    /// <summary>
    /// 直線トグルボタンを有効化できるか（ペンまたは蛍光ペン選択時のみtrue）
    /// </summary>
    public bool CanToggleStraightLine => SelectedTool == EditorToolMode.Pen || SelectedTool == EditorToolMode.Highlighter;

    /// <summary>
    /// 筆圧トグルボタンを有効化できるか（ペン選択時かつ直線モードが無効のときのみtrue）
    /// </summary>
    public bool CanTogglePenPressure => SelectedTool == EditorToolMode.Pen && !IsStraightLine;

    /// <summary>
    /// 太さプリセットを変更できるか（ペン、蛍光ペン、部分消しゴム選択時のみtrue）
    /// </summary>
    public bool CanChangeThickness => SelectedTool == EditorToolMode.Pen ||
                                      SelectedTool == EditorToolMode.Highlighter ||
                                      SelectedTool == EditorToolMode.EraserPoint;

    /// <summary>
    /// カラーパレットの色を変更できるか（ペンまたは蛍光ペン選択時のみtrue）
    /// </summary>
    public bool CanChangeColor => SelectedTool == EditorToolMode.Pen || SelectedTool == EditorToolMode.Highlighter;

    /// <summary>現在選択中のツールに応じた太さプリセット一覧</summary>
    public ObservableCollection<ThicknessPresetOption> ActiveThicknessPresets { get; } = new();

    /// <summary>最小ズーム倍率</summary>
    public const double MinZoom = ZoomHelper.MinZoom;

    /// <summary>最大ズーム倍率</summary>
    public const double MaxZoom = ZoomHelper.MaxZoom;

    /// <summary>
    /// ズームイン・ズームアウトで使用する標準スナップ目盛り倍率一覧（50%〜3200%）
    /// </summary>
    public static readonly double[] ZoomSnapSteps = ZoomHelper.ZoomSnapSteps;

    [ObservableProperty]
    private double _zoom = 1.0;

    /// <summary>黄色のプリセット・蛍光ペンデフォルト色（Tailwind Yellow 500: #EAB308）</summary>
    public static readonly Color YellowPresetColor = Color.FromRgb(0xEA, 0xB3, 0x08);

    /// <summary>カラーパレットプリセット（黒・赤・青・緑・黄）</summary>
    public ObservableCollection<Color> ColorPalette { get; } = new()
    {
        Color.FromRgb(0x00, 0x00, 0x00), // 黒
        Color.FromRgb(0xEF, 0x44, 0x44), // 赤
        Color.FromRgb(0x25, 0x63, 0xEB), // 青
        Color.FromRgb(0x16, 0xA3, 0x4A), // 緑
        YellowPresetColor                // 黄
    };

    public bool HasPreviousPage => CurrentPage != null && _pageLookup(CurrentPage.PageNumber - 2) != null;
    public bool HasNextPage => CurrentPage != null && _pageLookup(CurrentPage.PageNumber) != null;

    /// <summary>
    /// 現在アクティブなページのインデックス（0-based）を取得します。
    /// </summary>
    public int CurrentPageIndex
    {
        get
        {
            EnsureCurrentPageCache();
            return _cachedCurrentPageIndex;
        }
    }

    /// <summary>
    /// 前のページへ移動可能かどうかを取得します。
    /// </summary>
    public bool CanGoToPreviousPage => IsTwoPageMode
        ? SpreadLayoutHelper.GetPreviousSpreadPageIndex(CurrentPageIndex, Pages.Count, ShowCoverPageSeparately) >= 0
        : CurrentPageIndex > 0 || (Pages.Count <= 1 && HasPreviousPage);

    /// <summary>
    /// 次のページへ移動可能かどうかを取得します。
    /// </summary>
    public bool CanGoToNextPage => IsTwoPageMode
        ? SpreadLayoutHelper.GetNextSpreadPageIndex(CurrentPageIndex, Pages.Count, ShowCoverPageSeparately) >= 0
        : (CurrentPageIndex >= 0 && CurrentPageIndex < Pages.Count - 1) || (Pages.Count <= 1 && HasNextPage);

    /// <summary>
    /// 現在のページ番号（1-based）を取得または設定します。
    /// </summary>
    public int CurrentPageNumber
    {
        get => CurrentPage?.PageNumber ?? (Pages.Count > 0 ? 1 : 0);
        set
        {
            if (value < 1 || Pages.Count == 0) return;
            var target = Pages.FirstOrDefault(p => p.Page.PageNumber == value);
            if (target != null && target.Page != CurrentPage)
            {
                ScrollToPage(target.Page);
            }
            OnPropertyChanged(nameof(CurrentPageNumber));
        }
    }

    /// <summary>
    /// 現在の表示フィットモード
    /// </summary>
    [ObservableProperty]
    private DetailViewFitMode _fitMode = DetailViewFitMode.FitToWindow;

    partial void OnFitModeChanged(DetailViewFitMode value)
    {
        ApplyFitMode();
    }

    /// <summary>
    /// 現在のページ表示モード（単一 / 連続 / 見開き / 見開き連続）
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsContinuousMode))]
    [NotifyPropertyChangedFor(nameof(IsTwoPageMode))]
    [NotifyPropertyChangedFor(nameof(IsSingleSpreadMode))]
    [NotifyPropertyChangedFor(nameof(IsTwoPageContinuousMode))]
    [NotifyPropertyChangedFor(nameof(IsContinuousLayoutMode))]
    [NotifyPropertyChangedFor(nameof(CanGoToPreviousPage))]
    [NotifyPropertyChangedFor(nameof(CanGoToNextPage))]
    private DetailPageViewMode _pageViewMode = DetailPageViewMode.SinglePage;

    /// <summary>
    /// 見開き表示時に1ページ目（表紙）を単独で表示するかどうか
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoToPreviousPage))]
    [NotifyPropertyChangedFor(nameof(CanGoToNextPage))]
    private bool _showCoverPageSeparately = true;

    /// <summary>
    /// 見開き表示時の綴じ方向（左綴じ / 右綴じ）
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRightToLeft))]
    private PdfReadingDirection _readingDirection = PdfReadingDirection.LeftToRight;

    /// <summary>
    /// 右綴じ（右から左）見開きであるかどうかを取得または設定します。
    /// </summary>
    public bool IsRightToLeft
    {
        get => ReadingDirection == PdfReadingDirection.RightToLeft;
        set => ReadingDirection = value ? PdfReadingDirection.RightToLeft : PdfReadingDirection.LeftToRight;
    }

    /// <summary>
    /// 現在縦1列の連続スクロール表示モードであるかどうかを取得します。
    /// </summary>
    public bool IsContinuousMode => PageViewMode == DetailPageViewMode.Continuous;

    /// <summary>
    /// 見開き表示モード（見開きまたは見開き連続）であるかどうかを取得します。
    /// </summary>
    public bool IsTwoPageMode => PageViewMode is DetailPageViewMode.TwoPage or DetailPageViewMode.TwoPageContinuous;

    /// <summary>
    /// 単一見開き表示モード（見開き単位で切り替え）であるかどうかを取得します。
    /// </summary>
    public bool IsSingleSpreadMode => PageViewMode == DetailPageViewMode.TwoPage;

    /// <summary>
    /// 見開き連続表示モードであるかどうかを取得します。
    /// </summary>
    public bool IsTwoPageContinuousMode => PageViewMode == DetailPageViewMode.TwoPageContinuous;

    /// <summary>
    /// 連続スクロール系の表示モード（連続または見開き連続）であるかどうかを取得します。
    /// </summary>
    public bool IsContinuousLayoutMode => PageViewMode is DetailPageViewMode.Continuous or DetailPageViewMode.TwoPageContinuous;

    partial void OnPageViewModeChanged(DetailPageViewMode value)
    {
        if (_suppressDisplayModeChangedSideEffects) return;

        RebuildSpreadRows();

        // モード切り替え時は現在のFitModeに合わせて拡大率を再計算
        if (FitMode != DetailViewFitMode.None)
        {
            ApplyFitMode();
        }

        // 連続表示へ切り替えた場合は、現在ページ位置へスクロール移動
        if (IsContinuousLayoutMode && CurrentPage != null)
        {
            ScrollToPageRequested?.Invoke(CurrentPage);
        }

        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();
        _ = ScheduleDynamicRender(immediate: true);
    }

    partial void OnShowCoverPageSeparatelyChanged(bool value)
    {
        RefreshSpreadLayoutAfterOptionChange();
    }

    partial void OnReadingDirectionChanged(PdfReadingDirection value)
    {
        RefreshSpreadLayoutAfterOptionChange();
    }

    private void RefreshSpreadLayoutAfterOptionChange()
    {
        if (_suppressDisplayModeChangedSideEffects) return;

        RebuildSpreadRows();
        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();

        if (!IsTwoPageMode) return;

        if (FitMode != DetailViewFitMode.None)
        {
            ApplyFitMode();
        }

        if (IsTwoPageContinuousMode && CurrentPage != null)
        {
            ScrollToPageRequested?.Invoke(CurrentPage);
        }

        _ = ScheduleDynamicRender(immediate: true);
    }

    /// <summary>
    /// ページ表示モードを変更します。
    /// </summary>
    [RelayCommand]
    public void SetPageViewMode(DetailPageViewMode mode)
    {
        PageViewMode = mode;
    }

    /// <summary>
    /// スクロールビューアの表示領域幅（px）
    /// </summary>
    [ObservableProperty]
    private double _viewportWidth;

    /// <summary>
    /// スクロールビューアの表示領域高さ（px）
    /// </summary>
    [ObservableProperty]
    private double _viewportHeight;

    /// <summary>
    /// ファイル切り替え時に保持する垂直スクロールオフセット（px）
    /// </summary>
    [ObservableProperty]
    private double _savedVerticalOffset;

    /// <summary>
    /// ファイル切り替え時に保持する水平スクロールオフセット（px）
    /// </summary>
    [ObservableProperty]
    private double _savedHorizontalOffset;

    /// <summary>
    /// ドキュメントを指定して初期化するメインコンストラクタ
    /// </summary>
    public DetailEditorViewModel(
        IPdfRenderer pdfRenderer,
        PdfDocumentModel? document = null,
        IStrokeCacheService? strokeCacheService = null,
        bool autoLoadBackground = true,
        bool applyDocumentDisplaySettings = false)
    {
        _pdfRenderer = pdfRenderer;
        _strokeCacheService = strokeCacheService ?? new StrokeCacheService();
        _onBackToGrid = () => { };
        _pageLookup = _ => null;
        Pages.CollectionChanged += OnPagesCollectionChanged;

        UpdateThicknessPresets(_selectedTool);

        if (document != null && document.Pages.Count > 0)
        {
            InitializeDocument(
                document,
                autoLoadBackground: autoLoadBackground,
                applyDocumentDisplaySettings: applyDocumentDisplaySettings);
        }
    }

    /// <summary>
    /// 単一ページを対象とする初期化コンストラクタ（後方互換・単体テスト用）
    /// </summary>
    public DetailEditorViewModel(
        PdfPageModel initialPage,
        IPdfRenderer pdfRenderer,
        Action onBackToGrid,
        Func<int, PdfPageModel?> pageLookup,
        IStrokeCacheService? strokeCacheService = null)
    {
        _currentPage = initialPage;
        _pdfRenderer = pdfRenderer;
        _strokeCacheService = strokeCacheService ?? new StrokeCacheService();
        _onBackToGrid = onBackToGrid;
        _pageLookup = pageLookup;
        Pages.CollectionChanged += OnPagesCollectionChanged;

        AddPageItem(new DetailPageItemViewModel(initialPage) { IsCurrent = true });
        UpdatePageEdgeFlags();
        RebuildSpreadRows();

        UpdateThicknessPresets(_selectedTool);
        _ = LoadPageBackgroundAsync();
    }

    /// <summary>
    /// PDFドキュメントのページ構成と同期して全ページのアイテムを生成します。
    /// </summary>
    /// <param name="document">同期対象のPDFドキュメントモデル</param>
    /// <param name="preferredPage">優先してカレントページに設定するページ（省略時は直前のページやインデックスを維持）</param>
    /// <param name="preferredFitMode">適用する表示フィットモード（省略時は現在のFitModeを維持）</param>
    /// <param name="autoLoadBackground">パイプラインハンドラー不在時に即座に背景画像を先行読み込みするかどうか（既定: true）</param>
    /// <param name="applyDocumentDisplaySettings">元PDFの/PageLayout・/Directionを初期表示設定へ反映するかどうか（既定: false）</param>
    public void InitializeDocument(
        PdfDocumentModel document,
        PdfPageModel? preferredPage = null,
        DetailViewFitMode? preferredFitMode = null,
        bool autoLoadBackground = true,
        bool applyDocumentDisplaySettings = false)
    {
        var previousPage = CurrentPage;
        var previousIndex = CurrentPageIndex;
        SavedVerticalOffset = 0;
        SavedHorizontalOffset = 0;
        DisposePageItemsWithoutClear();

        if (applyDocumentDisplaySettings)
        {
            ApplyDocumentDisplaySettingsToBackingFields(document);
        }

        var newItems = new List<DetailPageItemViewModel>(document.Pages.Count);
        for (int i = 0; i < document.Pages.Count; i++)
        {
            var item = new DetailPageItemViewModel(document.Pages[i]);
            item.PageJumpRequested += OnPageJumpRequested;
            newItems.Add(item);
        }

        var targetPage = ResolveTargetPage(document, preferredPage, previousPage, previousIndex);
        for (int i = 0; i < newItems.Count; i++)
        {
            newItems[i].IsCurrent = (newItems[i].Page == targetPage);
            newItems[i].IsFirstPage = (i == 0);
            newItems[i].IsLastPage = (i == newItems.Count - 1);
        }

        _pages.ReplaceAll(newItems);
        RebuildSpreadRows();

        // プロパティ変更通知を確実に発火させ、UIバインディング（CurrentPageItem等）の更新を保証
        CurrentPage = null;
        CurrentPage = targetPage;

        if (applyDocumentDisplaySettings)
        {
            NotifyDisplayModePropertiesChanged();
        }

        OnPropertyChanged(nameof(CurrentPageItem));
        OnPropertyChanged(nameof(PageBackground));
        OnPropertyChanged(nameof(CurrentPageIndex));
        OnPropertyChanged(nameof(CurrentPageNumber));

        if (preferredFitMode.HasValue && FitMode != preferredFitMode.Value)
        {
            FitMode = preferredFitMode.Value;
        }
        else
        {
            ApplyFitMode();
        }
        if (autoLoadBackground && PipelineExecutionHandler == null)
        {
            _ = LoadInitialDocumentBackgroundAsync();
        }

        if (targetPage != null)
        {
            ScrollToPageRequested?.Invoke(targetPage);
        }
    }

    /// <summary>
    /// PDFドキュメントに記録されている初期表示フラグ（/PageLayout・/Direction）を現在の表示設定へ反映します。
    /// </summary>
    public void ApplyDocumentDisplaySettings(PdfDocumentModel document)
    {
        ArgumentNullException.ThrowIfNull(document);
        ApplyDocumentDisplaySettingsToBackingFields(document);
        RebuildSpreadRows();
        NotifyDisplayModePropertiesChanged();

        if (FitMode != DetailViewFitMode.None)
        {
            ApplyFitMode();
        }

        if (IsContinuousLayoutMode && CurrentPage != null)
        {
            ScrollToPageRequested?.Invoke(CurrentPage);
        }

        _ = ScheduleDynamicRender(immediate: true);
    }

    private void ApplyDocumentDisplaySettingsToBackingFields(PdfDocumentModel document)
    {
        _suppressDisplayModeChangedSideEffects = true;
        try
        {
            if (document.IsImage)
            {
                PageViewMode = DetailPageViewMode.SinglePage;
                ShowCoverPageSeparately = true;
                ReadingDirection = PdfReadingDirection.LeftToRight;
                return;
            }

            var (viewMode, showCover, direction) = SpreadLayoutHelper.ResolveInitialDisplaySettings(
                document.InitialPageLayout,
                document.ReadingDirection);
            PageViewMode = viewMode;
            ShowCoverPageSeparately = showCover;
            ReadingDirection = direction;
        }
        finally
        {
            _suppressDisplayModeChangedSideEffects = false;
        }
    }

    private void NotifyDisplayModePropertiesChanged()
    {
        OnPropertyChanged(nameof(PageViewMode));
        OnPropertyChanged(nameof(IsContinuousMode));
        OnPropertyChanged(nameof(IsTwoPageMode));
        OnPropertyChanged(nameof(IsSingleSpreadMode));
        OnPropertyChanged(nameof(IsTwoPageContinuousMode));
        OnPropertyChanged(nameof(IsContinuousLayoutMode));
        OnPropertyChanged(nameof(ShowCoverPageSeparately));
        OnPropertyChanged(nameof(ReadingDirection));
        OnPropertyChanged(nameof(IsRightToLeft));
        OnPropertyChanged(nameof(CanGoToPreviousPage));
        OnPropertyChanged(nameof(CanGoToNextPage));
        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 現在のページ一覧・表紙単独設定・綴じ方向から見開き行コレクションを再構築します。
    /// </summary>
    public void RebuildSpreadRows()
    {
        DisposeSpreadRowsWithoutClear();

        var definitions = SpreadLayoutHelper.BuildRows(_pages.Count, ShowCoverPageSeparately, ReadingDirection);
        var rows = new List<DetailSpreadRowViewModel>(definitions.Count);
        bool alignToSpine = IsTwoPageContinuousMode;

        foreach (var def in definitions)
        {
            var left = def.LeftPageIndex.HasValue ? _pages[def.LeftPageIndex.Value] : null;
            var right = def.RightPageIndex.HasValue ? _pages[def.RightPageIndex.Value] : null;
            var primary = _pages[def.PrimaryPageIndex];
            rows.Add(new DetailSpreadRowViewModel(def.RowIndex, left, right, primary, alignToSpine));
        }

        _spreadRows.ReplaceAll(rows);
        UpdateCurrentSpreadRow();
    }

    private void DisposeSpreadRowsWithoutClear()
    {
        foreach (var row in _spreadRows)
        {
            row.Dispose();
        }
    }

    private void UpdateCurrentSpreadRow()
    {
        if (_spreadRows.Count == 0)
        {
            CurrentSpreadRow = null;
            return;
        }

        int idx = CurrentPageIndex;
        if (idx >= 0)
        {
            int rowIndex = SpreadLayoutHelper.GetRowIndexForPage(idx, _pages.Count, ShowCoverPageSeparately);
            if (rowIndex >= 0 && rowIndex < _spreadRows.Count)
            {
                CurrentSpreadRow = _spreadRows[rowIndex];
                return;
            }
        }

        CurrentSpreadRow = _spreadRows[0];
    }

    /// <summary>
    /// ドキュメント初期化時に表示対象とすべきページを決定します。
    /// </summary>
    private static PdfPageModel? ResolveTargetPage(
        PdfDocumentModel document,
        PdfPageModel? preferredPage,
        PdfPageModel? previousPage,
        int previousIndex)
    {
        if (document.Pages.Count == 0) return null;

        if (preferredPage != null && document.Pages.Contains(preferredPage))
        {
            return preferredPage;
        }

        if (previousPage != null)
        {
            var match = document.Pages.FirstOrDefault(p => p.Id == previousPage.Id || p == previousPage);
            if (match != null) return match;
        }

        if (previousIndex >= 0)
        {
            int fallbackIndex = Math.Clamp(previousIndex - 1, 0, document.Pages.Count - 1);
            return document.Pages[fallbackIndex];
        }

        return document.Pages.FirstOrDefault();
    }

    /// <summary>
    /// ページアイテムをコレクションに追加し、イベントを購読します。
    /// </summary>
    private void AddPageItem(DetailPageItemViewModel item)
    {
        item.PageJumpRequested += OnPageJumpRequested;
        Pages.Add(item);
    }

    /// <summary>
    /// ページアイテムのイベント購読を解除してコレクションをクリアします。
    /// </summary>
    private void ClearPageItems()
    {
        DisposePageItemsWithoutClear();
        _pages.Clear();
    }

    /// <summary>
    /// 全ページアイテムのイベント購読解除およびリソース解放のみを行います（コレクションのクリアは呼び出し元で実施）。
    /// </summary>
    private void DisposePageItemsWithoutClear()
    {
        foreach (var item in _pages)
        {
            item.PageJumpRequested -= OnPageJumpRequested;
            item.Dispose();
        }
    }

    /// <summary>
    /// ページ内リンク等によるジャンプ要求を処理します。
    /// </summary>
    private void OnPageJumpRequested(int targetPageIndex)
    {
        NavigateToPageIndex(targetPageIndex);
    }

    /// <summary>
    /// 指定されたページインデックスへジャンプします。
    /// </summary>
    public void NavigateToPageIndex(int targetPageIndex)
    {
        if (targetPageIndex >= 0 && targetPageIndex < Pages.Count)
        {
            ScrollToPage(Pages[targetPageIndex].Page);
        }
    }

    /// <summary>
    /// 指定されたページへスクロールを要求し、カレントページを更新します。
    /// </summary>
    public void ScrollToPage(PdfPageModel page)
    {
        CurrentPage = page;
        foreach (var item in Pages)
        {
            item.IsCurrent = (item.Page == page);
        }
        ScrollToPageRequested?.Invoke(page);
    }

    /// <summary>
    /// Pagesコレクション変更時にカレントページキャッシュを無効化します。
    /// </summary>
    private void OnPagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _isCurrentPageCacheValid = false;
    }

    /// <summary>
    /// CurrentPageItemおよびCurrentPageIndexのキャッシュを最新状態に同期します。
    /// ページ番号をインデックスヒントとして利用し、通常時はO(1)で解決します。
    /// </summary>
    private void EnsureCurrentPageCache()
    {
        if (_isCurrentPageCacheValid) return;

        _cachedCurrentPageIndex = -1;
        _cachedCurrentPageItem = null;

        if (Pages.Count == 0)
        {
            _isCurrentPageCacheValid = true;
            return;
        }

        if (CurrentPage != null)
        {
            int hintIndex = CurrentPage.PageNumber - 1;
            if (hintIndex >= 0 && hintIndex < Pages.Count && Pages[hintIndex].Page == CurrentPage)
            {
                _cachedCurrentPageIndex = hintIndex;
                _cachedCurrentPageItem = Pages[hintIndex];
                _isCurrentPageCacheValid = true;
                return;
            }

            for (int i = 0; i < Pages.Count; i++)
            {
                if (Pages[i].Page == CurrentPage)
                {
                    _cachedCurrentPageIndex = i;
                    _cachedCurrentPageItem = Pages[i];
                    _isCurrentPageCacheValid = true;
                    return;
                }
            }
        }

        // CurrentPageがnullまたはPages内に存在しない場合は先頭要素へフォールバック（従来仕様を維持）
        _cachedCurrentPageItem = Pages[0];
        _isCurrentPageCacheValid = true;
    }

    partial void OnCurrentPageChanged(PdfPageModel? oldValue, PdfPageModel? newValue)
    {
        var previousSpreadRow = CurrentSpreadRow;
        _isCurrentPageCacheValid = false;
        if (oldValue != null)
        {
            oldValue.PropertyChanged -= OnCurrentPagePropertyChanged;
        }
        if (newValue != null)
        {
            newValue.PropertyChanged += OnCurrentPagePropertyChanged;
        }

        UpdateCurrentSpreadRow();
        bool spreadRowChanged = !ReferenceEquals(previousSpreadRow, CurrentSpreadRow);

        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(CanGoToPreviousPage));
        OnPropertyChanged(nameof(CanGoToNextPage));
        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();

        bool shouldRefitAndRender = PageViewMode == DetailPageViewMode.SinglePage ||
                                    (PageViewMode == DetailPageViewMode.TwoPage && spreadRowChanged);

        // 単一ページまたは見開き行が切り替わった場合のみ、FitMode再計算・動的レンダリングを実行
        if (shouldRefitAndRender && FitMode != DetailViewFitMode.None)
        {
            ApplyFitMode();
        }

        if (shouldRefitAndRender && newValue != null)
        {
            _ = ScheduleDynamicRender(immediate: false, isInitialLoad: false, isPageSwitch: true);
        }
    }

    private void OnCurrentPagePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfPageModel.Rotation))
        {
            OnPropertyChanged(nameof(PageBackground));
            OnPageDimensionsChanged();
        }
        else if (e.PropertyName is nameof(PdfPageModel.DisplayWidth) or nameof(PdfPageModel.DisplayHeight))
        {
            OnPageDimensionsChanged();
        }
    }

    /// <summary>
    /// 指定されたページアイテムに対して即時幾何回転プレビューを適用します。
    /// </summary>
    public void ApplyInstantRotationToPage(PdfPageModel page, int deltaDegrees)
    {
        var item = Pages.FirstOrDefault(p => p.Page == page);
        item?.ApplyInstantRotation(deltaDegrees);
        if (item == CurrentPageItem || (IsTwoPageMode && CurrentSpreadRow?.ContainsPage(page) == true))
        {
            OnPropertyChanged(nameof(PageBackground));
            OnPageDimensionsChanged();
        }
    }

    /// <summary>
    /// カレントページの寸法または回転が変更された際にFitModeを再計算します。
    /// 単一ページ表示・連続表示のいずれでも、FitModeが有効であれば用紙の新しい向きに合わせて拡大率を再計算・適用します。
    /// </summary>
    public void OnPageDimensionsChanged()
    {
        if (FitMode != DetailViewFitMode.None)
        {
            ApplyFitMode();
        }
    }

    partial void OnZoomChanged(double value)
    {
        _ = ScheduleDynamicRender(immediate: false);
    }

    /// <summary>
    /// 指定されたページ寸法およびズーム倍率から最適なレンダリングピクセル寸法を算出します。
    /// </summary>
    public (int width, int height) CalculateRenderDimensions(PdfPageModel page, double zoom)
    {
        double effectiveDpi = DpiScale > 0 ? DpiScale : 1.0;
        double scale = PtToDipScale * zoom * effectiveDpi;
        int targetWidth = Math.Clamp((int)Math.Round(page.DisplayWidth * scale), MinRenderDimension, MaxRenderDimension);
        int targetHeight = Math.Clamp((int)Math.Round(page.DisplayHeight * scale), MinRenderDimension, MaxRenderDimension);
        return (targetWidth, targetHeight);
    }

    /// <summary>
    /// 現在のズーム倍率および現在ページ寸法から最適なレンダリングピクセル寸法を算出します。
    /// </summary>
    public (int width, int height) CalculateRenderDimensions(double zoom)
    {
        var page = CurrentPage ?? Pages.FirstOrDefault()?.Page;
        if (page == null) return (MinRenderDimension, MinRenderDimension);
        return CalculateRenderDimensions(page, zoom);
    }

    /// <summary>
    /// ズームまたはページ変更に応じた動的レンダリングをスケジュールします。
    /// </summary>
    public Task ScheduleDynamicRender(bool immediate = false, bool isInitialLoad = false, bool isPageSwitch = false)
    {
        var oldCts = _renderCts;
        _renderCts = new CancellationTokenSource();
        try
        {
            oldCts?.Cancel();
        }
        catch
        {
            // キャンセル例外のハンドリング
        }

        var token = _renderCts.Token;
        long generation = Interlocked.Increment(ref _renderGeneration);

        return PerformDynamicRenderAsync(generation, token, immediate, isInitialLoad, isPageSwitch);
    }

    /// <summary>
    /// 進行中の動的レンダリングタスクを即時にキャンセルします。
    /// </summary>
    public void CancelDynamicRender()
    {
        var oldCts = _renderCts;
        _renderCts = null;
        try
        {
            oldCts?.Cancel();
            oldCts?.Dispose();
        }
        catch
        {
            // キャンセル・破棄例外のハンドリング
        }
        Interlocked.Increment(ref _renderGeneration);
    }

    /// <summary>
    /// 連続表示スクロール時の動的レンダリングをスケジュールします。
    /// View側のデバウンスタイマー完了後に呼び出されるため、既定で即時レンダリングを実行します。
    /// </summary>
    /// <param name="immediate">即座にレンダリングを開始するかどうか（既定: true）</param>
    public void ScheduleContinuousScrollRender(bool immediate = true)
    {
        if (IsContinuousLayoutMode)
        {
            _ = ScheduleDynamicRender(immediate: immediate, isInitialLoad: false);
        }
    }

    /// <summary>
    /// 現在の表示モードにおける最優先レンダリング対象ページ（Step 1）を取得します。
    /// </summary>
    public List<DetailPageItemViewModel> GetPrimaryPagesToRender()
    {
        if (Pages.Count == 0) return new List<DetailPageItemViewModel>();

        return PageViewMode switch
        {
            DetailPageViewMode.Continuous or DetailPageViewMode.TwoPageContinuous => GetContinuousModeTargetPages(),
            DetailPageViewMode.TwoPage => GetCurrentSpreadPages(),
            _ => GetCurrentSinglePageList()
        };
    }

    private List<DetailPageItemViewModel> GetCurrentSinglePageList()
    {
        var result = new List<DetailPageItemViewModel>();
        if (CurrentPageItem != null)
        {
            result.Add(CurrentPageItem);
        }
        return result;
    }

    private List<DetailPageItemViewModel> GetCurrentSpreadPages()
    {
        var result = new List<DetailPageItemViewModel>(2);
        var current = CurrentPageItem;
        if (current != null)
        {
            result.Add(current);
        }

        if (CurrentSpreadRow != null)
        {
            foreach (var pageItem in CurrentSpreadRow.GetPages())
            {
                if (pageItem != current)
                {
                    result.Add(pageItem);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// 現在の表示モードにおける周辺先読みレンダリング対象ページ（Step 3）を取得します。
    /// </summary>
    public List<DetailPageItemViewModel> GetSecondaryNeighborPagesToRender()
    {
        var result = new List<DetailPageItemViewModel>();
        if (Pages.Count == 0) return result;

        if (IsContinuousLayoutMode)
        {
            AddContinuousNeighborPages(result);
            return result;
        }

        if (Zoom <= SelectiveRenderZoomThreshold)
        {
            if (IsSingleSpreadMode)
            {
                AddSingleSpreadNeighborPages(result);
            }
            else if (CurrentPageItem != null)
            {
                int idx = Pages.IndexOf(CurrentPageItem);
                if (idx > 0) result.Add(Pages[idx - 1]);
                if (idx >= 0 && idx < Pages.Count - 1) result.Add(Pages[idx + 1]);
            }
        }

        return result;
    }

    private void AddContinuousNeighborPages(List<DetailPageItemViewModel> result)
    {
        var visible = VisiblePagesProvider?.Invoke() ?? Enumerable.Empty<DetailPageItemViewModel>();
        var visibleList = visible.Where(p => Pages.Contains(p)).ToList();
        if (visibleList.Count == 0 && CurrentPageItem != null)
        {
            visibleList.Add(CurrentPageItem);
        }

        if (!TryGetIndexRange(visibleList, out int minIdx, out int maxIdx)) return;

        int neighborCount = IsTwoPageMode ? 2 : 1;
        for (int offset = 1; offset <= neighborCount; offset++)
        {
            if (minIdx - offset >= 0) result.Add(Pages[minIdx - offset]);
            if (maxIdx + offset < Pages.Count) result.Add(Pages[maxIdx + offset]);
        }
    }

    private void AddSingleSpreadNeighborPages(List<DetailPageItemViewModel> result)
    {
        var row = CurrentSpreadRow;
        if (row == null) return;

        int rowIndex = row.RowIndex;
        if (rowIndex > 0 && rowIndex - 1 < SpreadRows.Count)
        {
            result.AddRange(SpreadRows[rowIndex - 1].GetPages());
        }
        if (rowIndex >= 0 && rowIndex + 1 < SpreadRows.Count)
        {
            result.AddRange(SpreadRows[rowIndex + 1].GetPages());
        }
    }

    /// <summary>
    /// 現在の表示モード、ズーム倍率、表示状態に基づいてレンダリング対象とすべきページ一覧を取得します。
    /// 最優先でレンダリングすべきページ（現在ページなど）を先頭に配置します。
    /// </summary>
    public List<DetailPageItemViewModel> GetTargetPagesToRender(bool isInitialLoad = false)
    {
        if (Pages.Count == 0) return new List<DetailPageItemViewModel>();

        if (isInitialLoad)
        {
            return GetInitialLoadPages();
        }

        return PageViewMode switch
        {
            DetailPageViewMode.Continuous or DetailPageViewMode.TwoPageContinuous => GetContinuousModeTargetPages(),
            DetailPageViewMode.TwoPage => GetSingleSpreadTargetPages(),
            _ => GetSinglePageModeTargetPages()
        };
    }

    /// <summary>
    /// 初回読み込み時の先行レンダリング対象ページ（最大10ページ）を取得します。
    /// </summary>
    private List<DetailPageItemViewModel> GetInitialLoadPages()
    {
        var result = new List<DetailPageItemViewModel>();
        var current = CurrentPageItem;
        if (current != null)
        {
            result.Add(current);
        }

        foreach (var item in Pages.Take(InitialLoadMaxPageCount))
        {
            if (item != current)
            {
                result.Add(item);
            }
        }

        return result;
    }

    /// <summary>
    /// 単一見開き表示モード時のレンダリング対象ページを取得します。
    /// </summary>
    private List<DetailPageItemViewModel> GetSingleSpreadTargetPages()
    {
        var result = GetCurrentSpreadPages();
        if (Zoom <= SelectiveRenderZoomThreshold)
        {
            AddSingleSpreadNeighborPages(result);
        }
        return result;
    }

    /// <summary>
    /// 単一ページ表示モード時のレンダリング対象ページを取得します。
    /// </summary>
    private List<DetailPageItemViewModel> GetSinglePageModeTargetPages()
    {
        var result = new List<DetailPageItemViewModel>();
        var current = CurrentPageItem;
        if (current == null) return result;

        result.Add(current);

        // ズーム倍率が600%以下の場合は前後1ページも先読み対象
        if (Zoom <= SelectiveRenderZoomThreshold)
        {
            int idx = Pages.IndexOf(current);
            if (idx > 0)
            {
                result.Add(Pages[idx - 1]);
            }
            if (idx >= 0 && idx < Pages.Count - 1)
            {
                result.Add(Pages[idx + 1]);
            }
        }

        return result;
    }

    /// <summary>
    /// 連続表示モード時のレンダリング対象ページ（可視ページ）を取得します。
    /// </summary>
    private List<DetailPageItemViewModel> GetContinuousModeTargetPages()
    {
        var result = new List<DetailPageItemViewModel>();
        var current = CurrentPageItem;
        if (current != null)
        {
            result.Add(current);
        }

        var visible = VisiblePagesProvider?.Invoke() ?? Enumerable.Empty<DetailPageItemViewModel>();
        foreach (var item in visible)
        {
            if (item != current && Pages.Contains(item))
            {
                result.Add(item);
            }
        }

        if (result.Count == 0 && current != null)
        {
            result.Add(current);
        }

        return result;
    }

    /// <summary>
    /// 現在の表示範囲外となったページの背景ビットマップを解放し、メモリ消費を抑制します。
    /// 単一ページモードではカレントページ前後3ページ、連続モードでは可視ページ群および前後3ページを保持します。
    /// </summary>
    internal void EvictOffscreenPageBackgrounds()
    {
        if (Pages.Count == 0) return;

        var keepSet = GetPagesToKeepInMemory();
        foreach (var item in Pages)
        {
            if (!keepSet.Contains(item) && item.PageBackground != null)
            {
                item.UnloadBackground();
            }
        }
    }

    /// <summary>
    /// メモリ上に背景画像を保持すべき対象ページのセットを算出します。
    /// </summary>
    private HashSet<DetailPageItemViewModel> GetPagesToKeepInMemory()
    {
        var keepSet = new HashSet<DetailPageItemViewModel>();
        if (IsContinuousLayoutMode)
        {
            AddContinuousKeepPages(keepSet);
        }
        else if (IsSingleSpreadMode)
        {
            AddSingleSpreadKeepPages(keepSet);
        }
        else
        {
            AddSinglePageKeepPages(keepSet);
        }
        return keepSet;
    }

    private void AddSingleSpreadKeepPages(HashSet<DetailPageItemViewModel> keepSet)
    {
        var row = CurrentSpreadRow;
        if (row == null)
        {
            AddSinglePageKeepPages(keepSet);
            return;
        }

        int startRow = Math.Max(0, row.RowIndex - BackgroundEvictionPageRadius);
        int endRow = Math.Min(SpreadRows.Count - 1, row.RowIndex + BackgroundEvictionPageRadius);
        for (int r = startRow; r <= endRow; r++)
        {
            foreach (var pageItem in SpreadRows[r].GetPages())
            {
                keepSet.Add(pageItem);
            }
        }
    }

    /// <summary>
    /// 単一ページ表示モードにおける背景保持対象ページ（カレントページ前後3ページ）をセットに追加します。
    /// </summary>
    private void AddSinglePageKeepPages(HashSet<DetailPageItemViewModel> keepSet)
    {
        var current = CurrentPageItem;
        if (current == null) return;

        int currentIdx = Pages.IndexOf(current);
        if (currentIdx < 0) return;

        int start = Math.Max(0, currentIdx - BackgroundEvictionPageRadius);
        int end = Math.Min(Pages.Count - 1, currentIdx + BackgroundEvictionPageRadius);
        for (int i = start; i <= end; i++)
        {
            keepSet.Add(Pages[i]);
        }
    }

    /// <summary>
    /// 連続表示モードにおける背景保持対象ページ（可視ページ群および前後3ページ／見開き時は3行相当）をセットに追加します。
    /// </summary>
    private void AddContinuousKeepPages(HashSet<DetailPageItemViewModel> keepSet)
    {
        var visible = VisiblePagesProvider?.Invoke() ?? Enumerable.Empty<DetailPageItemViewModel>();
        var visibleList = visible.Where(p => Pages.Contains(p)).ToList();

        if (visibleList.Count == 0 && CurrentPageItem != null)
        {
            visibleList.Add(CurrentPageItem);
        }

        if (!TryGetIndexRange(visibleList, out int minIdx, out int maxIdx)) return;

        int radius = IsTwoPageMode ? BackgroundEvictionPageRadius * 2 : BackgroundEvictionPageRadius;
        int start = Math.Max(0, minIdx - radius);
        int end = Math.Min(Pages.Count - 1, maxIdx + radius);
        for (int i = start; i <= end; i++)
        {
            keepSet.Add(Pages[i]);
        }
    }

    private bool TryGetIndexRange(IEnumerable<DetailPageItemViewModel> items, out int minIdx, out int maxIdx)
    {
        minIdx = int.MaxValue;
        maxIdx = int.MinValue;
        foreach (var item in items)
        {
            int idx = Pages.IndexOf(item);
            if (idx >= 0)
            {
                minIdx = Math.Min(minIdx, idx);
                maxIdx = Math.Max(maxIdx, idx);
            }
        }
        return minIdx <= maxIdx;
    }

    /// <summary>
    /// Step 1: 現在の表示モードにおける最優先ページ（単一: カレントページ、連続: 可視ページ群）を高解像度レンダリングします。
    /// </summary>
    public async Task RenderPrimaryPagesAsync(CancellationToken token)
    {
        var primaryPages = GetPrimaryPagesToRender();
        long gen = Volatile.Read(ref _renderGeneration);
        foreach (var pageItem in primaryPages)
        {
            token.ThrowIfCancellationRequested();
            if (gen != Volatile.Read(ref _renderGeneration)) return;
            var priority = (pageItem == CurrentPageItem) ? RenderPriority.High : RenderPriority.Low;
            await RenderPageItemAsync(pageItem, gen, token, priority);
        }
        OnPropertyChanged(nameof(PageBackground));
    }

    /// <summary>
    /// Step 3: 現在の表示モードにおける周辺先読みページ（単一: カレント前後1ページ、連続: 可視外側前後1ページ）を高解像度レンダリングします。
    /// 完了後に表示範囲外の背景画像解放（EvictOffscreenPageBackgrounds）を実施します。
    /// </summary>
    public async Task RenderSecondaryNeighborPagesAsync(CancellationToken token)
    {
        var secondaryPages = GetSecondaryNeighborPagesToRender();
        long gen = Volatile.Read(ref _renderGeneration);
        foreach (var pageItem in secondaryPages)
        {
            token.ThrowIfCancellationRequested();
            if (gen != Volatile.Read(ref _renderGeneration)) return;
            await RenderPageItemAsync(pageItem, gen, token, RenderPriority.Low);
        }
        EvictOffscreenPageBackgrounds();
    }

    private async Task PerformDynamicRenderAsync(
        long generation,
        CancellationToken token,
        bool immediate,
        bool isInitialLoad,
        bool isPageSwitch = false)
    {
        try
        {
            int delay = immediate ? 0 : (isPageSwitch ? PageSwitchDebounceDelayMs : DebounceDelayMs);
            if (PipelineExecutionHandler != null)
            {
                await PipelineExecutionHandler(delay);
                return;
            }

            if (delay > 0)
            {
                await Task.Delay(delay, token);
            }

            token.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _renderGeneration)) return;

            // ハンドラー不在時（単体テスト環境等）の直接実行フォールバック
            await RenderPrimaryPagesAsync(token);
            await RenderSecondaryNeighborPagesAsync(token);
        }
        catch (OperationCanceledException)
        {
            // キャンセル時は正常終了
        }
        catch
        {
            // レンダリング例外時もクラッシュを防止
        }
    }

    /// <summary>
    /// 個々のページアイテムに対して動的レンダリングおよびインタラクティブデータ抽出を実行します。
    /// </summary>
    private async Task RenderPageItemAsync(
        DetailPageItemViewModel item,
        long generation,
        CancellationToken token,
        RenderPriority priority = RenderPriority.Normal)
    {
        var (targetWidth, targetHeight) = CalculateRenderDimensions(item.Page, Zoom);

        // すでに目標解像度・回転でレンダリング済みの場合は無駄な再生成をスキップ
        if (item.IsRenderedAt(targetWidth, targetHeight, item.Page.RenderRotation) &&
            item.InteractiveData != null &&
            item.InteractiveData.Rotation == item.Page.RenderRotation)
        {
            return;
        }

        bool needsInteractiveData = item.InteractiveData == null || item.InteractiveData.Rotation != item.Page.RenderRotation;

        if (needsInteractiveData)
        {
            var result = await _pdfRenderer.RenderPageWithInteractiveDataAsync(
                item.Page.SourceFilePath,
                item.Page.OriginalPageIndex,
                targetWidth,
                targetHeight,
                item.Page.DisplayWidth,
                item.Page.DisplayHeight,
                item.Page.RenderRotation,
                token,
                priority,
                item.Page.SourcePassword,
                item.Page.RawLinks);

            token.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _renderGeneration)) return;

            if (result.Bitmap != null)
            {
                item.PageBackground = result.Bitmap;
                item.LastRenderedWidth = targetWidth;
                item.LastRenderedHeight = targetHeight;
                item.LastRenderedRotation = item.Page.RenderRotation;
            }
            item.InteractiveData = result.InteractiveData;
        }
        else
        {
            var rendered = await _pdfRenderer.RenderPageAsync(
                item.Page.SourceFilePath,
                item.Page.OriginalPageIndex,
                targetWidth,
                targetHeight,
                item.Page.RenderRotation,
                token,
                priority,
                item.Page.SourcePassword);

            token.ThrowIfCancellationRequested();
            if (generation != Volatile.Read(ref _renderGeneration)) return;

            if (rendered != null)
            {
                item.PageBackground = rendered;
                item.LastRenderedWidth = targetWidth;
                item.LastRenderedHeight = targetHeight;
                item.LastRenderedRotation = item.Page.RenderRotation;
            }
        }

        // 背景レンダリングと同期してストロークキャッシュも現在のズーム解像度で再生成
        UpdatePageStrokeCache(item);

    }

    /// <summary>
    /// 指定されたページアイテムの確定済み手書きストロークキャッシュを現在のズーム倍率に合わせて更新します。
    /// </summary>
    public void UpdatePageStrokeCache(DetailPageItemViewModel item)
    {
        var (targetWidth, targetHeight) = CalculateRenderDimensions(item.Page, Zoom);
        item.StrokeCache = _strokeCacheService.RenderStrokeCache(
            item.Page.InkStrokes,
            item.Page.DisplayWidth,
            item.Page.DisplayHeight,
            targetWidth,
            targetHeight);
    }

    /// <summary>
    /// すでに適用済みの手書き操作コマンドをドキュメントのUndo/Redo履歴へ登録します。
    /// </summary>
    public void RecordInkCommand(IInkUndoableCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        UndoRedoService?.Record(command);
    }

    /// <summary>
    /// 外部操作（Undo/Redoなど）による対象ページの手書き変更をキャッシュおよびキャンバスへ通知します。
    /// </summary>
    public void NotifyInkExternallyModified(PdfPageModel page)
    {
        ArgumentNullException.ThrowIfNull(page);

        var item = Pages.FirstOrDefault(p => p.Page == page);
        if (item != null)
        {
            if (EditorInkCanvas.IsEraserOrSelectMode(SelectedTool))
            {
                item.StrokeCache = null;
            }
            else
            {
                UpdatePageStrokeCache(item);
            }
        }

        InkStrokesExternallyModified?.Invoke(page);
    }

    /// <summary>
    /// 指定されたページが現在の詳細ビュー表示範囲内に見えているかどうかを判定します。
    /// </summary>
    public bool IsPageCurrentlyVisible(PdfPageModel page)
    {
        if (page == null) return false;

        return PageViewMode switch
        {
            DetailPageViewMode.TwoPage =>
                CurrentSpreadRow?.LeftPage?.Page == page ||
                CurrentSpreadRow?.RightPage?.Page == page,
            DetailPageViewMode.Continuous or DetailPageViewMode.TwoPageContinuous =>
                VisiblePagesProvider != null
                    ? VisiblePagesProvider().Any(p => p.Page == page)
                    : CurrentPage == page,
            _ => CurrentPage == page
        };
    }

    /// <summary>
    /// ドキュメント初回読み込み時に最大10ページ分を先行レンダリングします。
    /// </summary>
    public async Task LoadInitialDocumentBackgroundAsync()
    {
        await ScheduleDynamicRender(immediate: true, isInitialLoad: true);
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
    }

    /// <summary>
    /// ページの背景ビットマップを現在のズーム倍率に合わせて即座にレンダリングします。
    /// </summary>
    public async Task LoadPageBackgroundAsync()
    {
        await ScheduleDynamicRender(immediate: true, isInitialLoad: false);
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
    }

    partial void OnSelectedColorChanged(Color value)
    {
        if (SelectedTool == EditorToolMode.Pen)
        {
            _penColor = value;
        }
        else if (SelectedTool == EditorToolMode.Highlighter)
        {
            _highlighterColor = value;
        }
    }

    partial void OnStrokeThicknessChanged(double value)
    {
        if (SelectedTool == EditorToolMode.Pen)
        {
            _penThickness = value;
        }
        else if (SelectedTool == EditorToolMode.Highlighter)
        {
            _highlighterThickness = value;
        }
        else if (SelectedTool == EditorToolMode.EraserPoint)
        {
            _eraserPointThickness = value;
        }

        UpdatePresetSelection(value);
    }

    partial void OnSelectedToolChanged(EditorToolMode value)
    {
        // ツール切り替え時は直線トグルを自動的にオフへリセット
        IsStraightLine = false;
        OnPropertyChanged(nameof(CanToggleStraightLine));
        OnPropertyChanged(nameof(CanTogglePenPressure));
        OnPropertyChanged(nameof(CanChangeThickness));
        OnPropertyChanged(nameof(CanChangeColor));

        switch (value)
        {
            case EditorToolMode.Pen:
                SelectedColor = _penColor;
                StrokeThickness = _penThickness;
                break;
            case EditorToolMode.Highlighter:
                SelectedColor = _highlighterColor;
                StrokeThickness = _highlighterThickness;
                break;
            case EditorToolMode.EraserPoint:
                StrokeThickness = _eraserPointThickness;
                break;
        }

        UpdateThicknessPresets(value);
    }

    /// <summary>
    /// 指定されたツールモードに応じた太さプリセット一覧を更新します。
    /// </summary>
    private void UpdateThicknessPresets(EditorToolMode tool)
    {
        ActiveThicknessPresets.Clear();
        if (tool == EditorToolMode.Highlighter || tool == EditorToolMode.EraserPoint)
        {
            ActiveThicknessPresets.Add(new ThicknessPresetOption(8.0, 8, "太さ: 8.0px"));
            ActiveThicknessPresets.Add(new ThicknessPresetOption(12.0, 12, "太さ: 12.0px"));
            ActiveThicknessPresets.Add(new ThicknessPresetOption(16.0, 16, "太さ: 16.0px"));
            ActiveThicknessPresets.Add(new ThicknessPresetOption(24.0, 20, "太さ: 24.0px"));
        }
        else
        {
            ActiveThicknessPresets.Add(new ThicknessPresetOption(0.5, 3, "太さ: 0.5px"));
            ActiveThicknessPresets.Add(new ThicknessPresetOption(1.0, 5, "太さ: 1.0px"));
            ActiveThicknessPresets.Add(new ThicknessPresetOption(2.0, 8, "太さ: 2.0px"));
            ActiveThicknessPresets.Add(new ThicknessPresetOption(4.0, 13, "太さ: 4.0px"));
        }

        UpdatePresetSelection(StrokeThickness);
    }

    /// <summary>
    /// 現在の太さに合致するプリセットの選択状態を更新します。
    /// </summary>
    private void UpdatePresetSelection(double thickness)
    {
        foreach (var preset in ActiveThicknessPresets)
        {
            preset.IsSelected = Math.Abs(preset.Thickness - thickness) < 0.05;
        }
    }

    [RelayCommand]
    private void SelectTool(EditorToolMode tool)
    {
        SelectedTool = tool;
    }

    [RelayCommand]
    private void SelectColor(Color color)
    {
        SelectedColor = color;
    }

    /// <summary>
    /// プリセットの太さを設定します。
    /// </summary>
    [RelayCommand]
    private void SetPresetThickness(object? parameter)
    {
        if (parameter == null) return;
        if (parameter is double d)
        {
            StrokeThickness = d;
        }
        else if (double.TryParse(parameter.ToString(), System.Globalization.CultureInfo.InvariantCulture, out double parsed))
        {
            StrokeThickness = parsed;
        }
    }

    /// <summary>
    /// 使用するPDFレンダラーを設定・更新します。
    /// </summary>
    public void SetPdfRenderer(IPdfRenderer pdfRenderer)
    {
        _pdfRenderer = pdfRenderer ?? throw new ArgumentNullException(nameof(pdfRenderer));
    }

    /// <summary>
    /// ズーム倍率を直接設定します（手動ズームのためFitModeをNoneへ移行）。
    /// </summary>
    public void SetZoom(double zoom)
    {
        FitMode = DetailViewFitMode.None;
        SetZoomInternal(zoom);
    }

    /// <summary>
    /// ズーム倍率を内部的に設定します（境界値内にクランプ）。
    /// </summary>
    internal void SetZoomInternal(double zoom)
    {
        Zoom = Math.Clamp(Math.Round(zoom, 3), MinZoom, MaxZoom);
    }

    /// <summary>
    /// 表示領域サイズを更新し、アクティブなフィットモードに従って拡大率を再計算します。
    /// </summary>
    public void UpdateViewportSize(double width, double height)
    {
        bool changed = Math.Abs(ViewportWidth - width) > 1.0 || Math.Abs(ViewportHeight - height) > 1.0;
        ViewportWidth = width;
        ViewportHeight = height;
        if (changed && FitMode != DetailViewFitMode.None)
        {
            ApplyFitMode();
        }
    }

    /// <summary>
    /// 表示フィットモードを設定し、倍率を再計算します。
    /// </summary>
    [RelayCommand]
    public void SetFitMode(DetailViewFitMode mode)
    {
        FitMode = mode;
        ApplyFitMode();
    }

    /// <summary>
    /// 表示フィットモードを「100% → ウィンドウに合わせる → 幅に合わせる」の順でサイクル切り替えします。
    /// 手動ズーム等の未選択状態（None）の場合は「ウィンドウに合わせる」に切り替えます。
    /// </summary>
    [RelayCommand]
    public void CycleFitMode()
    {
        DetailViewFitMode nextMode = FitMode switch
        {
            DetailViewFitMode.ActualSize => DetailViewFitMode.FitToWindow,
            DetailViewFitMode.FitToWindow => DetailViewFitMode.FitToWidth,
            DetailViewFitMode.FitToWidth => DetailViewFitMode.ActualSize,
            _ => DetailViewFitMode.FitToWindow
        };

        SetFitMode(nextMode);
    }

    /// <summary>
    /// 現在のフィットモードに従ってズーム倍率を再計算・適用します。
    /// </summary>
    public void ApplyFitMode()
    {
        if (FitMode == DetailViewFitMode.None) return;

        if (FitMode == DetailViewFitMode.ActualSize)
        {
            SetZoomInternal(1.0);
            return;
        }

        var (refWidth, refHeight) = GetFitReferenceSize();
        if (refWidth <= 0 || refHeight <= 0 || ViewportWidth <= 0 || ViewportHeight <= 0) return;

        double availableWidth = Math.Max(50.0, ViewportWidth - TotalHorizontalMargin - SafetyBuffer);

        if (FitMode == DetailViewFitMode.FitToWindow)
        {
            double verticalMargin = IsContinuousLayoutMode
                ? TotalVerticalMargin
                : SinglePageTotalVerticalMargin;
            double availableHeight = Math.Max(50.0, ViewportHeight - verticalMargin - SafetyBuffer);
            ApplyFitToWindow(refWidth, refHeight, availableWidth, availableHeight);
        }
        else if (FitMode == DetailViewFitMode.FitToWidth)
        {
            double availableHeight = Math.Max(50.0, ViewportHeight - TotalVerticalMargin - SafetyBuffer);
            ApplyFitToWidth(refWidth, refHeight, availableWidth, availableHeight);
        }
    }

    private (double Width, double Height) GetFitReferenceSize()
    {
        if (IsTwoPageMode && CurrentSpreadRow != null)
        {
            return (CurrentSpreadRow.DisplayWidth, CurrentSpreadRow.DisplayHeight);
        }

        var page = CurrentPage ?? Pages.FirstOrDefault()?.Page;
        return page != null ? (page.DisplayWidth, page.DisplayHeight) : (0.0, 0.0);
    }

    private void ApplyFitToWindow(double refWidth, double refHeight, double availableWidth, double availableHeight)
    {
        double scaleX = availableWidth / refWidth;
        double scaleY = availableHeight / refHeight;
        SetZoomInternal(Math.Min(scaleX, scaleY));
    }

    private void ApplyFitToWidth(double refWidth, double refHeight, double availableWidth, double availableHeight)
    {
        double testScale = availableWidth / refWidth;
        bool hasVerticalScroll = CheckVerticalScrollOverflow(refHeight, testScale, availableHeight);

        if (hasVerticalScroll)
        {
            double widthWithScrollbar = Math.Max(50.0, availableWidth - ScrollBarWidth);
            SetZoomInternal(widthWithScrollbar / refWidth);
        }
        else
        {
            SetZoomInternal(testScale);
        }
    }

    private bool CheckVerticalScrollOverflow(double refHeight, double scale, double availableHeight)
    {
        if (PageViewMode == DetailPageViewMode.Continuous && Pages.Count > 1)
        {
            // 連続表示時は先頭上部・最終下部の余白を除外し、ページ間マージン (N - 1) * 30.0 のみを加算して正確に判定
            double accumulatedHeight = (Pages.Count - 1) * 30.0;
            for (int i = 0; i < Pages.Count; i++)
            {
                accumulatedHeight += Pages[i].Page.DisplayHeight;
                if (accumulatedHeight * scale > availableHeight)
                {
                    return true;
                }
            }
            return false;
        }

        if (PageViewMode == DetailPageViewMode.TwoPageContinuous && SpreadRows.Count > 1)
        {
            double accumulatedHeight = (SpreadRows.Count - 1) * 30.0;
            for (int i = 0; i < SpreadRows.Count; i++)
            {
                accumulatedHeight += SpreadRows[i].DisplayHeight;
                if (accumulatedHeight * scale > availableHeight)
                {
                    return true;
                }
            }
            return false;
        }

        return (refHeight * scale) > availableHeight;
    }

    /// <summary>
    /// 連続表示時の余白制御（先頭上部・最終下部の余白除去）用に各ページの端点フラグを更新します。
    /// </summary>
    private void UpdatePageEdgeFlags()
    {
        for (int i = 0; i < Pages.Count; i++)
        {
            Pages[i].IsFirstPage = (i == 0);
            Pages[i].IsLastPage = (i == Pages.Count - 1);
        }
    }

    /// <summary>
    /// 指定されたズーム倍率から1段階拡大した次の標準目盛り倍率を取得します。
    /// </summary>
    /// <param name="currentZoom">現在のズーム倍率</param>
    /// <returns>1段階拡大した目標ズーム倍率（最大 MaxZoom）</returns>
    public static double GetNextZoomIn(double currentZoom) => ZoomHelper.GetNextZoomIn(currentZoom);

    /// <summary>
    /// 指定されたズーム倍率から1段階縮小した前の標準目盛り倍率を取得します。
    /// </summary>
    /// <param name="currentZoom">現在のズーム倍率</param>
    /// <returns>1段階縮小した目標ズーム倍率（最小 MinZoom）</returns>
    public static double GetNextZoomOut(double currentZoom) => ZoomHelper.GetNextZoomOut(currentZoom);

    [RelayCommand]
    private void ZoomIn()
    {
        FitMode = DetailViewFitMode.None;
        SetZoomInternal(GetNextZoomIn(Zoom));
    }

    [RelayCommand]
    private void ZoomOut()
    {
        FitMode = DetailViewFitMode.None;
        SetZoomInternal(GetNextZoomOut(Zoom));
    }

    [RelayCommand]
    private void ZoomReset()
    {
        SetFitMode(DetailViewFitMode.ActualSize);
    }

    /// <summary>
    /// 1つ前のページ（見開きモード時は1つ前の見開き）へ移動します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGoToPreviousPage))]
    public void GoToPreviousPage()
    {
        if (IsTwoPageMode)
        {
            int prevSpreadIdx = SpreadLayoutHelper.GetPreviousSpreadPageIndex(CurrentPageIndex, Pages.Count, ShowCoverPageSeparately);
            if (prevSpreadIdx >= 0)
            {
                ScrollToPage(Pages[prevSpreadIdx].Page);
            }
            return;
        }

        int idx = CurrentPageIndex;
        if (idx > 0)
        {
            ScrollToPage(Pages[idx - 1].Page);
        }
        else if (HasPreviousPage && CurrentPage != null)
        {
            var prev = _pageLookup(CurrentPage.PageNumber - 2);
            if (prev != null)
            {
                CurrentPage = prev;
                _ = LoadPageBackgroundAsync();
            }
        }
    }

    /// <summary>
    /// 1つ次のページ（見開きモード時は1つ次の見開き）へ移動します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGoToNextPage))]
    public void GoToNextPage()
    {
        if (IsTwoPageMode)
        {
            int nextSpreadIdx = SpreadLayoutHelper.GetNextSpreadPageIndex(CurrentPageIndex, Pages.Count, ShowCoverPageSeparately);
            if (nextSpreadIdx >= 0)
            {
                ScrollToPage(Pages[nextSpreadIdx].Page);
            }
            return;
        }

        int idx = CurrentPageIndex;
        if (idx >= 0 && idx < Pages.Count - 1)
        {
            ScrollToPage(Pages[idx + 1].Page);
        }
        else if (HasNextPage && CurrentPage != null)
        {
            var next = _pageLookup(CurrentPage.PageNumber);
            if (next != null)
            {
                CurrentPage = next;
                _ = LoadPageBackgroundAsync();
            }
        }
    }

    [RelayCommand]
    private void BackToGrid()
    {
        _onBackToGrid();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// アンマネージリソースおよびマネージリソースを解放します。
    /// </summary>
    protected virtual void Dispose(bool disposing)
    {
        if (!_isDisposed)
        {
            if (disposing)
            {
                Pages.CollectionChanged -= OnPagesCollectionChanged;
                if (CurrentPage != null)
                {
                    CurrentPage.PropertyChanged -= OnCurrentPagePropertyChanged;
                }
                _renderCts?.Cancel();
                _renderCts?.Dispose();
                _renderCts = null;
                DisposeSpreadRowsWithoutClear();
                _spreadRows.Clear();
                ClearPageItems();
            }
            _isDisposed = true;
        }
    }
}

/// <summary>
/// ツールバーに表示する太さプリセットのオプション定義
/// </summary>
public class ThicknessPresetOption : ObservableObject
{
    /// <summary>線の太さ（px）</summary>
    public double Thickness { get; }

    /// <summary>アイコン表示用の円サイズ（幅・高さ）</summary>
    public double DotSize { get; }

    /// <summary>ツールチップテキスト</summary>
    public string ToolTip { get; }

    private bool _isSelected;
    /// <summary>現在選択されているかどうか</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ThicknessPresetOption(double thickness, double dotSize, string toolTip, bool isSelected = false)
    {
        Thickness = thickness;
        DotSize = dotSize;
        ToolTip = toolTip;
        _isSelected = isSelected;
    }
}
