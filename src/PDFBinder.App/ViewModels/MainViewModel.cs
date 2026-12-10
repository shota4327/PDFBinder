using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PDFBinder.App.Helpers;
using PDFBinder.App.Models;
using PDFBinder.App.Services;
using PDFBinder.Core.Exceptions;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;

namespace PDFBinder.App.ViewModels;

/// <summary>
/// アプリケーション全体のメインViewModel
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly IPdfService _pdfService;
    private readonly IPdfRenderer _pdfRenderer;
    private readonly IUndoRedoService _undoRedoService;
    private readonly IPrintService _printService;
    private readonly IImageService _imageService;
    private readonly IImageExportService _imageExportService;
    private readonly IBackgroundPrintQueueService _printQueueService;
    private readonly PrintSettings _persistentPrintSettings = new();
    private readonly ImageExportSettings _persistentImageExportSettings = new();
    private CancellationTokenSource? _thumbnailCts;
    private Task? _thumbnailTask;
    private CancellationTokenSource? _statusResetCts;
    private int _gridVisibleFirstIndex;
    private int _gridVisibleLastIndex = GridViewFallbackVisiblePageCount - 1;

    /// <summary>
    /// 現在進行中のサムネイル生成タスクを取得します（単体テスト・待機検証用）。
    /// </summary>
    internal Task? CurrentThumbnailTask => _thumbnailTask;

    /// <summary>
    /// グリッドビューでのページ構造変更により詳細エディタの再同期が必要かどうか
    /// </summary>
    private bool _isDetailEditorDirty;

    /// <summary>
    /// 詳細エディタの再同期が必要かどうかを取得します（単体テスト検証用）。
    /// </summary>
    internal bool IsDetailEditorDirty => _isDetailEditorDirty;

    /// <summary>開いているすべてのドキュメントセッション</summary>
    public ObservableCollection<DocumentSession> Documents { get; } = new();

    /// <summary>現在アクティブなドキュメントセッション</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayFileName))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(HasOpenDocuments))]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    [NotifyPropertyChangedFor(nameof(CanRedo))]
    [NotifyPropertyChangedFor(nameof(UndoToolTip))]
    [NotifyPropertyChangedFor(nameof(RedoToolTip))]
    private DocumentSession? _activeSession;

    /// <summary>開いているドキュメントが存在するかどうか</summary>
    public bool HasOpenDocuments => Documents.Count > 0 && ActiveSession != null;

    /// <summary>複数ドキュメントを開いているかどうか（2件以上）</summary>
    public bool HasMultipleOpenDocuments => Documents.Count > 1;

    /// <summary>他に開いているドキュメント数を示すバッジ文字列（例: "+2"）。1件以下の場合は空文字。</summary>
    public string AdditionalOpenDocumentsBadgeText => Documents.Count > 1
        ? $"+{Documents.Count - 1}"
        : string.Empty;

    /// <summary>タイトルバーに表示するウィンドウタイトル</summary>
    public string WindowTitle => ActiveSession != null
        ? $"{ActiveSession.DisplayTitle} - PDF Binder"
        : "PDF Binder";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayFileName))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(HasOpenDocuments))]
    private PdfDocumentModel _document = new();

    /// <summary>
    /// タイトルバー中央に表示するファイル名を取得します。
    /// 未読み込み時は空文字を返します。
    /// </summary>
    public string DisplayFileName
    {
        get
        {
            if (ActiveSession != null)
            {
                if (!string.IsNullOrEmpty(ActiveSession.Document.FilePath))
                {
                    return Path.GetFileName(ActiveSession.Document.FilePath);
                }
                if (ActiveSession.Document.Pages.Count > 0)
                {
                    return ActiveSession.Document.FileName;
                }
                return string.Empty;
            }

            if (!string.IsNullOrEmpty(Document.FilePath))
            {
                return Path.GetFileName(Document.FilePath);
            }
            if (Document.Pages.Count > 0)
            {
                return Document.FileName;
            }
            return string.Empty;
        }
    }

    [ObservableProperty]
    private bool _isDetailViewActive = true;

    /// <summary>
    /// 現在選択中のリボンタブのインデックス（0: PDF編集, 1: 手書き, 2: 表示）
    /// </summary>
    [ObservableProperty]
    private int _selectedRibbonTabIndex = 0;

    [ObservableProperty]
    private DetailEditorViewModel? _detailEditor;

    [ObservableProperty]
    private string _statusMessage = "PDFファイルを開くか、ドラッグ＆ドロップしてください。";

    /// <summary>
    /// 外部ファイルドラッグ中にドロップ案内オーバーレイを表示するかどうか
    /// </summary>
    [ObservableProperty]
    private bool _isDragOver;

    /// <summary>
    /// 印刷確認ダイアログ（インアプリオーバーレイ）を表示するかどうか
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExecutePrint))]
    private bool _isPrintDialogVisible;

    /// <summary>
    /// 印刷タスク待機ダイアログ（インアプリオーバーレイ）を表示するかどうか
    /// </summary>
    [ObservableProperty]
    private bool _isPrintWaitDialogVisible;

    /// <summary>
    /// 画像書き出しダイアログ（インアプリオーバーレイ）を表示するかどうか
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExportImages))]
    private bool _isExportImagesDialogVisible;

    /// <summary>
    /// 印刷タスク待機ダイアログ内の進捗状況テキスト
    /// </summary>
    [ObservableProperty]
    private string _printWaitTaskStatusText = string.Empty;

    /// <summary>
    /// バックグラウンドで送信中の印刷タスクが存在するかどうか
    /// </summary>
    public bool HasActivePrintTasks => _printQueueService.HasActiveJobs;

    /// <summary>
    /// ウィンドウ終了要求デリゲート（印刷待機完了時などの自動終了用）
    /// </summary>
    public Action? RequestCloseWindow { get; set; }

    /// <summary>
    /// 空の新しいウィンドウを開く要求デリゲート
    /// </summary>
    public Action? RequestOpenNewWindow { get; set; }

    /// <summary>
    /// 別ウィンドウで既に開いているファイルを最前面でアクティブ化するデリゲート
    /// </summary>
    public Func<string, bool>? TryActivateOpenDocumentInOtherWindow { get; set; }

    /// <summary>
    /// バージョン情報ダイアログ（インアプリオーバーレイ）を表示するかどうか
    /// </summary>
    [ObservableProperty]
    private bool _isAboutDialogVisible;

    /// <summary>
    /// エラー・警告ダイアログ（インアプリオーバーレイ）を表示するかどうか
    /// </summary>
    [ObservableProperty]
    private bool _isErrorDialogVisible;

    /// <summary>
    /// エラー・警告ダイアログのタイトル
    /// </summary>
    [ObservableProperty]
    private string _errorDialogTitle = string.Empty;

    /// <summary>
    /// エラー・警告ダイアログのメッセージ本文
    /// </summary>
    [ObservableProperty]
    private string _errorDialogMessage = string.Empty;

    /// <summary>
    /// 現在表示中の印刷ダイアログViewModel
    /// </summary>
    [ObservableProperty]
    private PrintViewModel? _printViewModel;

    /// <summary>
    /// 現在表示中の画像書き出しダイアログViewModel
    /// </summary>
    [ObservableProperty]
    private ExportImagesViewModel? _exportImagesViewModel;

    /// <summary>
    /// サムネイル基準サイズ（初期値 = 220px）
    /// </summary>
    public const double DefaultThumbnailSize = 220.0;

    /// <summary>
    /// サムネイル最小表示倍率（50%）
    /// </summary>
    public const double MinThumbnailZoom = 0.5;

    /// <summary>
    /// サムネイル最小表示サイズ（px、基準サイズの50%）
    /// </summary>
    public const double MinThumbnailSize = DefaultThumbnailSize * MinThumbnailZoom;

    /// <summary>
    /// サムネイル最大表示サイズ（px、基準サイズの3200%）
    /// </summary>
    public const double MaxThumbnailSize = DefaultThumbnailSize * ZoomHelper.MaxZoom;

    /// <summary>
    /// サムネイル拡大縮小ステップ幅（px、旧実装互換用）
    /// </summary>
    public const double ThumbnailSizeStep = 20.0;

    /// <summary>
    /// サムネイル生成基準幅（px）。高倍率ズームや4K/高DPI環境でも鮮明に表示しつつメモリを抑制します。
    /// </summary>
    public const int ThumbnailRenderWidth = 480;

    /// <summary>
    /// サムネイル生成基準高さ（px）。縦横比約1:1.4に基づきます。
    /// </summary>
    public const int ThumbnailRenderHeight = 672;

    /// <summary>
    /// ドキュメント初期読み込み時に先行生成する先頭ページ数（先頭50ページ）
    /// </summary>
    public const int InitialPreloadThumbnailPageCount = 50;

    /// <summary>
    /// 詳細エディタ表示中に先行生成するサムネイルの前後ページ半径（前後10ページ）
    /// </summary>
    public const int DetailViewThumbnailWindowRadius = 10;

    /// <summary>
    /// グリッドビューで表示範囲の前後に先行生成するサムネイルのバッファページ数（前後15ページ）
    /// </summary>
    public const int GridViewThumbnailBufferPages = 15;

    /// <summary>
    /// グリッドビューの高速スクロール時にサムネイル生成を遅延させるデバウンス時間（ミリ秒）
    /// </summary>
    public const int GridViewThumbnailScrollDebounceMs = 150;

    /// <summary>
    /// ビューポート情報未確定時のグリッド初期表示ページ数（フォールバック用）
    /// </summary>
    public const int GridViewFallbackVisiblePageCount = 20;

    [ObservableProperty]
    private double _thumbnailSize = DefaultThumbnailSize;

    /// <summary>
    /// サムネイルをさらに拡大可能かどうかを取得します。
    /// </summary>
    public bool CanZoomInThumbnail => ThumbnailSize < MaxThumbnailSize - 0.01;

    /// <summary>
    /// サムネイルをさらに縮小可能かどうかを取得します。
    /// </summary>
    public bool CanZoomOutThumbnail => ThumbnailSize > MinThumbnailSize + 0.01;

    partial void OnThumbnailSizeChanged(double value)
    {
        ZoomInThumbnailCommand.NotifyCanExecuteChanged();
        ZoomOutThumbnailCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CurrentZoomText));
        OnPropertyChanged(nameof(CanZoomIn));
        OnPropertyChanged(nameof(CanZoomOut));
    }

    partial void OnIsDetailViewActiveChanged(bool value)
    {
        if (IsImageDocumentActive && !value)
        {
            IsDetailViewActive = true;
            return;
        }

        if (!value)
        {
            // グリッドビューに切り替わった場合、詳細ビューパイプラインおよび動的レンダリングを即座に中断
            try
            {
                _thumbnailCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 既に破棄されている場合は無視
            }
            DetailEditor?.CancelDynamicRender();

            // 1. 手書きタブ（1）を開いていた場合は表示タブ（2）へ自動切り替え
            if (SelectedRibbonTabIndex == 1)
            {
                SelectedRibbonTabIndex = 2;
            }

            // 2. 未生成または編集済みのサムネイルがあればオンデマンド生成
            _ = EnsureThumbnailsGeneratedAsync();
        }
        else
        {
            if (_isDetailEditorDirty)
            {
                var target = Document.Pages.FirstOrDefault(p => p.IsSelected) ?? Document.Pages.FirstOrDefault();
                SyncDetailEditorIfDirty(target);
            }
            else if (DetailEditor != null && DetailEditor.FitMode != DetailViewFitMode.None)
            {
                DetailEditor.ApplyFitMode();
            }

            // 詳細ビューへ切り替わった場合、4段階優先レンダリングパイプラインをスケジュール
            _ = ScheduleDetailViewPipelineAsync();
        }

        OnPropertyChanged(nameof(CurrentZoomText));
        OnPropertyChanged(nameof(CanZoomIn));
        OnPropertyChanged(nameof(CanZoomOut));
        OnPropertyChanged(nameof(CanGoToPreviousPage));
        OnPropertyChanged(nameof(CanGoToNextPage));
        OnPropertyChanged(nameof(CanNavigatePages));
        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 現在のアクティブビューに応じた拡大率表示文字列を取得します。
    /// </summary>
    public string CurrentZoomText => IsDetailViewActive
        ? (DetailEditor != null ? $"{DetailEditor.Zoom:P0}" : "100%")
        : $"{(ThumbnailSize / DefaultThumbnailSize):P0}";

    /// <summary>
    /// 現在のビューでさらに拡大可能かどうかを取得します。
    /// </summary>
    public bool CanZoomIn => IsDetailViewActive
        ? (DetailEditor != null && DetailEditor.Zoom < DetailEditorViewModel.MaxZoom)
        : CanZoomInThumbnail;

    /// <summary>
    /// 現在のビューでさらに縮小可能かどうかを取得します。
    /// </summary>
    public bool CanZoomOut => IsDetailViewActive
        ? (DetailEditor != null && DetailEditor.Zoom > DetailEditorViewModel.MinZoom)
        : CanZoomOutThumbnail;

    /// <summary>
    /// 現在のアクティブビューを1段階拡大します。
    /// </summary>
    [RelayCommand]
    public void ZoomIn()
    {
        if (IsDetailViewActive)
        {
            DetailEditor?.ZoomInCommand.Execute(null);
        }
        else
        {
            ZoomInThumbnail();
        }
        OnPropertyChanged(nameof(CurrentZoomText));
        OnPropertyChanged(nameof(CanZoomIn));
        OnPropertyChanged(nameof(CanZoomOut));
    }

    /// <summary>
    /// 現在のアクティブビューを1段階縮小します。
    /// </summary>
    [RelayCommand]
    public void ZoomOut()
    {
        if (IsDetailViewActive)
        {
            DetailEditor?.ZoomOutCommand.Execute(null);
        }
        else
        {
            ZoomOutThumbnail();
        }
        OnPropertyChanged(nameof(CurrentZoomText));
        OnPropertyChanged(nameof(CanZoomIn));
        OnPropertyChanged(nameof(CanZoomOut));
    }

    /// <summary>
    /// 現在のアクティブビューの拡大率を等倍（100% / 標準サイズ）にリセットします。
    /// </summary>
    [RelayCommand]
    public void ZoomReset()
    {
        if (IsDetailViewActive)
        {
            DetailEditor?.ZoomResetCommand.Execute(null);
        }
        else
        {
            ThumbnailSize = DefaultThumbnailSize;
        }
        OnPropertyChanged(nameof(CurrentZoomText));
        OnPropertyChanged(nameof(CanZoomIn));
        OnPropertyChanged(nameof(CanZoomOut));
    }

    /// <summary>
    /// ステータスバーの拡大率クリック時に、詳細ビューでは表示モードを順繰り切り替え（100% → ウィンドウ → 幅）、
    /// グリッドビューでは標準サイズ（100%）にリセットします。
    /// </summary>
    [RelayCommand]
    public void CycleZoomMode()
    {
        if (IsDetailViewActive)
        {
            DetailEditor?.CycleFitModeCommand.Execute(null);
        }
        else
        {
            ThumbnailSize = DefaultThumbnailSize;
        }
        OnPropertyChanged(nameof(CurrentZoomText));
        OnPropertyChanged(nameof(CanZoomIn));
        OnPropertyChanged(nameof(CanZoomOut));
    }

    /// <summary>
    /// サムネイル表示サイズを1段階拡大します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanZoomInThumbnail))]
    public void ZoomInThumbnail()
    {
        double currentZoom = ThumbnailSize / DefaultThumbnailSize;
        double nextZoom = ZoomHelper.GetNextZoomIn(currentZoom);
        ThumbnailSize = Math.Round(nextZoom * DefaultThumbnailSize, 2);
    }

    /// <summary>
    /// サムネイル表示サイズを1段階縮小します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanZoomOutThumbnail))]
    public void ZoomOutThumbnail()
    {
        double currentZoom = ThumbnailSize / DefaultThumbnailSize;
        double nextZoom = Math.Max(MinThumbnailZoom, ZoomHelper.GetNextZoomOut(currentZoom));
        ThumbnailSize = Math.Round(nextZoom * DefaultThumbnailSize, 2);
    }

    /// <summary>
    /// 前のページへ移動可能かどうかを取得します（詳細ビューかつ先頭ページ以外）。
    /// </summary>
    public bool CanGoToPreviousPage => IsDetailViewActive && !IsImageDocumentActive && (DetailEditor?.CanGoToPreviousPage ?? false);

    /// <summary>
    /// 次のページへ移動可能かどうかを取得します（詳細ビューかつ末尾ページ以外）。
    /// </summary>
    public bool CanGoToNextPage => IsDetailViewActive && !IsImageDocumentActive && (DetailEditor?.CanGoToNextPage ?? false);

    /// <summary>
    /// ページ移動操作が可能かどうかを取得します（詳細ビューかつ複数ページ存在）。
    /// </summary>
    public bool CanNavigatePages => IsDetailViewActive && !IsImageDocumentActive && Document.PageCount > 1;

    /// <summary>現在アクティブなドキュメントが画像ファイルかどうかを取得します。</summary>
    public bool IsImageDocumentActive => ActiveSession?.IsImage ?? false;

    /// <summary>外部ドキュメントを結合・追加可能かどうかを取得します。</summary>
    public bool CanAppendDocument => HasOpenDocuments && !IsImageDocumentActive;

    /// <summary>白紙ページを追加可能かどうかを取得します。</summary>
    public bool CanAddBlankPage => !IsImageDocumentActive;

    /// <summary>選択ページを抽出可能かどうかを取得します。</summary>
    public bool CanExportSelectedPages => HasOpenDocuments && !IsImageDocumentActive;

    /// <summary>全ページを一括分割可能かどうかを取得します。</summary>
    public bool CanSplitAllPages => HasOpenDocuments && !IsImageDocumentActive && Document.PageCount > 0;

    /// <summary>全ページを半分に分割可能かどうかを取得します。</summary>
    public bool CanSplitPagesHalf => HasOpenDocuments && !IsImageDocumentActive && Document.PageCount > 0;

    /// <summary>選択ページを削除可能かどうかを取得します。</summary>
    public bool CanDeleteSelectedPages => HasOpenDocuments && !IsImageDocumentActive && Document.PageCount > 1;

    /// <summary>詳細/グリッド表示モードを切り替え可能かどうかを取得します。</summary>
    public bool CanToggleViewMode => !IsImageDocumentActive;

    /// <summary>連続スクロールおよび見開き表示を切り替え可能かどうかを取得します。</summary>
    public bool CanToggleContinuousScroll => !IsImageDocumentActive;

    /// <summary>見開きオプション（表紙単独・右綴じ）を操作可能かどうかを取得します。</summary>
    public bool CanConfigureSpreadOptions => CanToggleContinuousScroll && (DetailEditor?.IsTwoPageMode ?? false);

    /// <summary>
    /// 現在表示中のページ番号（1-based）を取得または設定します。
    /// </summary>
    public int CurrentPageNumber
    {
        get => DetailEditor?.CurrentPageNumber ?? (Document.PageCount > 0 ? 1 : 0);
        set
        {
            if (DetailEditor != null && value != DetailEditor.CurrentPageNumber)
            {
                DetailEditor.CurrentPageNumber = value;
                OnPropertyChanged(nameof(CurrentPageNumber));
            }
        }
    }

    /// <summary>
    /// 1つ前のページへ移動します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGoToPreviousPage))]
    public void GoToPreviousPage()
    {
        DetailEditor?.GoToPreviousPageCommand.Execute(null);
    }

    /// <summary>
    /// 1つ次のページへ移動します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGoToNextPage))]
    public void GoToNextPage()
    {
        DetailEditor?.GoToNextPageCommand.Execute(null);
    }

    /// <summary>
    /// 指定された表示フィットモードを設定します。
    /// </summary>
    [RelayCommand]
    public void SetFitMode(DetailViewFitMode mode)
    {
        DetailEditor?.SetFitMode(mode);
    }

    [ObservableProperty]
    private bool _isLoading;

    public IUndoRedoService CurrentUndoRedoService => ActiveSession?.UndoRedoService ?? _undoRedoService;

    public bool CanUndo => CurrentUndoRedoService.CanUndo;
    public bool CanRedo => CurrentUndoRedoService.CanRedo;

    /// <summary>「元に戻す」ボタンのツールチップ文字列</summary>
    public string UndoToolTip => CurrentUndoRedoService.NextUndoDescription is { Length: > 0 } desc
        ? $"元に戻す: {desc} (Ctrl+Z)"
        : "元に戻す (Ctrl+Z)";

    /// <summary>「やり直す」ボタンのツールチップ文字列</summary>
    public string RedoToolTip => CurrentUndoRedoService.NextRedoDescription is { Length: > 0 } desc
        ? $"やり直す: {desc} (Ctrl+Y)"
        : "やり直す (Ctrl+Y)";

    /// <summary>
    /// 未保存の変更を持つドキュメントが1つ以上存在するかどうかを取得します。
    /// </summary>
    public bool HasModifiedDocuments => Documents.Any(d => d.Document.IsModified && d.Document.Pages.Count > 0);

    public MainViewModel(
        IPdfService? pdfService = null,
        IPdfRenderer? pdfRenderer = null,
        IUndoRedoService? undoRedoService = null,
        IPrintService? printService = null,
        IImageService? imageService = null,
        IBackgroundPrintQueueService? printQueueService = null,
        IImageExportService? imageExportService = null)
    {
        _pdfRenderer = pdfRenderer ?? new PdfiumRenderer();
        _pdfService = pdfService ?? new PdfService(_pdfRenderer);
        _undoRedoService = undoRedoService ?? new UndoRedoService();
        _printService = printService ?? new GdiPrintService(_pdfRenderer);
        _imageService = imageService ?? new ImageService();
        _printQueueService = printQueueService ?? new BackgroundPrintQueueService(_printService);
        _imageExportService = imageExportService ?? new ImageExportService();

        _printQueueService.ActiveJobCountChanged += OnPrintQueueCountChanged;
        _printQueueService.JobProgressChanged += OnPrintJobProgressChanged;
        _printQueueService.JobCompleted += OnPrintJobCompleted;

        _detailEditor = new DetailEditorViewModel(_pdfRenderer, _document);
        _detailEditor.UndoRedoService = _undoRedoService;
        _detailEditor.PipelineExecutionHandler = delayMs => ScheduleDetailViewPipelineAsync(delayMs);
        _detailEditor.PropertyChanged += OnDetailEditorPropertyChanged;

        _document.PropertyChanged += OnDocumentPropertyChanged;
        _document.Pages.CollectionChanged += OnDocumentPagesCollectionChanged;

        _undoRedoService.StateChanged += (s, e) =>
        {
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            OnPropertyChanged(nameof(UndoToolTip));
            OnPropertyChanged(nameof(RedoToolTip));
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            UpdateDocumentPageProperties();
        };

        Documents.CollectionChanged += (s, e) =>
        {
            OnPropertyChanged(nameof(HasOpenDocuments));
            OnPropertyChanged(nameof(HasMultipleOpenDocuments));
            OnPropertyChanged(nameof(AdditionalOpenDocumentsBadgeText));
            OnPropertyChanged(nameof(WindowTitle));
        };
    }

    /// <summary>
    /// ドキュメント専用の DetailEditorViewModel を備えた新規セッションを生成します。
    /// </summary>
    private DocumentSession CreateDocumentSession(PdfDocumentModel document, IUndoRedoService? undoRedoService = null)
    {
        var resolvedUndoRedo = undoRedoService ?? new UndoRedoService();
        var editor = new DetailEditorViewModel(
            _pdfRenderer,
            document,
            autoLoadBackground: false,
            applyDocumentDisplaySettings: true);
        if (DetailEditor != null && DetailEditor.ViewportWidth > 0 && DetailEditor.ViewportHeight > 0)
        {
            editor.UpdateViewportSize(DetailEditor.ViewportWidth, DetailEditor.ViewportHeight);
        }
        editor.UndoRedoService = resolvedUndoRedo;
        editor.PipelineExecutionHandler = delayMs => ScheduleDetailViewPipelineAsync(delayMs);
        editor.PropertyChanged += OnDetailEditorPropertyChanged;
        return new DocumentSession(document, resolvedUndoRedo, editor, _pdfRenderer);
    }

    private void OnDetailEditorPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DetailEditorViewModel.FitMode))
        {
            OnPropertyChanged(nameof(CurrentZoomText));
        }
        else if (e.PropertyName == nameof(DetailEditorViewModel.Zoom))
        {
            OnPropertyChanged(nameof(CurrentZoomText));
            OnPropertyChanged(nameof(CanZoomIn));
            OnPropertyChanged(nameof(CanZoomOut));
        }
        else if (e.PropertyName == nameof(DetailEditorViewModel.CanGoToPreviousPage))
        {
            OnPropertyChanged(nameof(CanGoToPreviousPage));
            GoToPreviousPageCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(DetailEditorViewModel.CanGoToNextPage))
        {
            OnPropertyChanged(nameof(CanGoToNextPage));
            GoToNextPageCommand.NotifyCanExecuteChanged();
        }
        else if (e.PropertyName == nameof(DetailEditorViewModel.CurrentPageNumber))
        {
            OnPropertyChanged(nameof(CurrentPageNumber));
        }
        else if (e.PropertyName == nameof(DetailEditorViewModel.PageViewMode))
        {
            OnPropertyChanged(nameof(CanConfigureSpreadOptions));
        }
    }

    partial void OnActiveSessionChanged(DocumentSession? oldValue, DocumentSession? newValue)
    {
        _gridVisibleFirstIndex = 0;
        _gridVisibleLastIndex = GridViewFallbackVisiblePageCount - 1;

        if (oldValue != null)
        {
            oldValue.IsActive = false;
            oldValue.IsDetailViewActive = IsDetailViewActive;
            oldValue.SelectedRibbonTabIndex = SelectedRibbonTabIndex;
            oldValue.UndoRedoService.StateChanged -= OnSessionUndoRedoStateChanged;
            oldValue.PropertyChanged -= OnSessionPropertyChanged;
            if (oldValue.DetailEditor != null)
            {
                oldValue.DetailEditor.PropertyChanged -= OnDetailEditorPropertyChanged;
            }
        }

        if (newValue != null)
        {
            newValue.IsActive = true;
            newValue.UndoRedoService.StateChanged += OnSessionUndoRedoStateChanged;
            newValue.PropertyChanged += OnSessionPropertyChanged;

            if (newValue.IsImage)
            {
                newValue.DetailEditor.PageViewMode = DetailPageViewMode.SinglePage;
            }

            IsDetailViewActive = newValue.IsImage || newValue.IsDetailViewActive;
            SelectedRibbonTabIndex = newValue.SelectedRibbonTabIndex;

            newValue.DetailEditor.SetPdfRenderer(_pdfRenderer);

            var prevEditor = oldValue?.DetailEditor ?? DetailEditor;
            if (prevEditor != null && prevEditor.ViewportWidth > 0 && prevEditor.ViewportHeight > 0)
            {
                newValue.DetailEditor.UpdateViewportSize(
                    prevEditor.ViewportWidth,
                    prevEditor.ViewportHeight);
            }

            newValue.DetailEditor.PipelineExecutionHandler = delayMs => ScheduleDetailViewPipelineAsync(delayMs);
            newValue.DetailEditor.PropertyChanged += OnDetailEditorPropertyChanged;

            DetailEditor = newValue.DetailEditor;

            if (Document != newValue.Document)
            {
                Document = newValue.Document;
            }

            if (IsDetailViewActive)
            {
                _ = ScheduleDetailViewPipelineAsync(debounceMs: 0);
            }
            else
            {
                _ = EnsureThumbnailsGeneratedAsync();
            }
        }
        else
        {
            Document = new PdfDocumentModel();
            DetailEditor = new DetailEditorViewModel(_pdfRenderer, Document)
            {
                UndoRedoService = _undoRedoService
            };
            IsDetailViewActive = true;
            SelectedRibbonTabIndex = 0;
        }

        NotifySessionStateChanged();
    }

    private void OnSessionUndoRedoStateChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoToolTip));
        OnPropertyChanged(nameof(RedoToolTip));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        UpdateDocumentPageProperties();
    }

    private void OnSessionPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentSession.DisplayTitle) ||
            e.PropertyName == nameof(DocumentSession.FullPathOrTitle) ||
            e.PropertyName == nameof(DocumentSession.IsImage))
        {
            OnPropertyChanged(nameof(DisplayFileName));
            OnPropertyChanged(nameof(WindowTitle));
            NotifySessionStateChanged();
        }
    }

    private void NotifySessionStateChanged()
    {
        OnPropertyChanged(nameof(DisplayFileName));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(HasOpenDocuments));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoToolTip));
        OnPropertyChanged(nameof(RedoToolTip));
        OnPropertyChanged(nameof(IsImageDocumentActive));
        OnPropertyChanged(nameof(CanAppendDocument));
        OnPropertyChanged(nameof(CanAddBlankPage));
        OnPropertyChanged(nameof(CanExportSelectedPages));
        OnPropertyChanged(nameof(CanSplitAllPages));
        OnPropertyChanged(nameof(CanSplitPagesHalf));
        OnPropertyChanged(nameof(CanDeleteSelectedPages));
        OnPropertyChanged(nameof(CanToggleViewMode));
        OnPropertyChanged(nameof(CanToggleContinuousScroll));
        OnPropertyChanged(nameof(CanConfigureSpreadOptions));
        OnPropertyChanged(nameof(CanGoToPreviousPage));
        OnPropertyChanged(nameof(CanGoToNextPage));
        OnPropertyChanged(nameof(CanNavigatePages));

        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        AppendDocumentCommand.NotifyCanExecuteChanged();
        AddBlankPageCommand.NotifyCanExecuteChanged();
        ExportSelectedPagesCommand.NotifyCanExecuteChanged();
        SplitAllPagesCommand.NotifyCanExecuteChanged();
        SplitPagesHalfCommand.NotifyCanExecuteChanged();
        DeleteSelectedPagesCommand.NotifyCanExecuteChanged();
        ClosePageDetailCommand.NotifyCanExecuteChanged();
        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();
    }

    partial void OnDocumentChanged(PdfDocumentModel? oldValue, PdfDocumentModel newValue)
    {
        if (oldValue != null)
        {
            oldValue.PropertyChanged -= OnDocumentPropertyChanged;
            oldValue.Pages.CollectionChanged -= OnDocumentPagesCollectionChanged;
        }
        newValue.PropertyChanged += OnDocumentPropertyChanged;
        newValue.Pages.CollectionChanged += OnDocumentPagesCollectionChanged;

        if (ActiveSession?.Document != newValue)
        {
            var matchedSession = Documents.FirstOrDefault(s => s.Document == newValue);
            if (matchedSession != null)
            {
                ActiveSession = matchedSession;
            }
            else if (!string.IsNullOrEmpty(newValue.FilePath) || newValue.Pages.Count > 0)
            {
                var newSession = CreateDocumentSession(newValue);
                Documents.Add(newSession);
                ActiveSession = newSession;
            }
        }

        OnPropertyChanged(nameof(DisplayFileName));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(HasOpenDocuments));
        UpdateDocumentPageProperties();
    }

    private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfDocumentModel.FilePath) ||
            e.PropertyName == nameof(PdfDocumentModel.FileName) ||
            e.PropertyName == nameof(PdfDocumentModel.IsModified))
        {
            OnPropertyChanged(nameof(DisplayFileName));
            OnPropertyChanged(nameof(WindowTitle));
        }
        else if (e.PropertyName == nameof(PdfDocumentModel.PageCount))
        {
            UpdateDocumentPageProperties();
        }
    }

    private void OnDocumentPagesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        // PageCount 変更通知（OnDocumentPropertyChanged）側で UpdateDocumentPageProperties が実行されるため、
        // ここではタイトル表示の更新のみを行いコマンド・プロパティ通知の二重発火を防止する。
        OnPropertyChanged(nameof(DisplayFileName));
        OnPropertyChanged(nameof(WindowTitle));
    }

    /// <summary>
    /// ドキュメントのページ数やページ構成の変更に伴い、ナビゲーションおよび各操作コマンドの状態を再評価・通知します。
    /// </summary>
    private void UpdateDocumentPageProperties()
    {
        UpdateDocumentNavigationProperties();

        OnPropertyChanged(nameof(CanSplitAllPages));
        OnPropertyChanged(nameof(CanSplitPagesHalf));
        OnPropertyChanged(nameof(CanDeleteSelectedPages));
        OnPropertyChanged(nameof(CanAddBlankPage));
        OnPropertyChanged(nameof(CanExportSelectedPages));
        OnPropertyChanged(nameof(CanAppendDocument));

        SplitAllPagesCommand.NotifyCanExecuteChanged();
        SplitPagesHalfCommand.NotifyCanExecuteChanged();
        DeleteSelectedPagesCommand.NotifyCanExecuteChanged();
        AddBlankPageCommand.NotifyCanExecuteChanged();
        ExportSelectedPagesCommand.NotifyCanExecuteChanged();
        AppendDocumentCommand.NotifyCanExecuteChanged();
    }

    private void UpdateDocumentNavigationProperties()
    {
        OnPropertyChanged(nameof(CanNavigatePages));
        OnPropertyChanged(nameof(CanGoToPreviousPage));
        OnPropertyChanged(nameof(CanGoToNextPage));
        OnPropertyChanged(nameof(CurrentPageNumber));
        OnPropertyChanged(nameof(CanExecutePrint));
        OnPropertyChanged(nameof(CanExportImages));
        GoToPreviousPageCommand.NotifyCanExecuteChanged();
        GoToNextPageCommand.NotifyCanExecuteChanged();
        ShowPrintDialogCommand.NotifyCanExecuteChanged();
        ShowExportImagesDialogCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 指定されたドキュメントセッションへ表示を切り替えます。
    /// </summary>
    [RelayCommand]
    public void SwitchDocument(DocumentSession? session)
    {
        if (session == null || session == ActiveSession) return;
        if (!Documents.Contains(session)) return;

        ActiveSession = session;
        StatusMessage = $"{session.Document.FileName} に切り替えました。";
    }

    /// <summary>
    /// 空の新しいウィンドウを開きます。
    /// </summary>
    [RelayCommand]
    public void OpenNewWindow()
    {
        RequestOpenNewWindow?.Invoke();
    }

    /// <summary>
    /// 指定されたドキュメントセッションをドラッグ切り離し・移動可能かどうかを判定します。
    /// 1ファイルのみ開いている場合も別ウィンドウへの統合・ウィンドウ移動のため有効とします。
    /// </summary>
    /// <param name="session">対象のドキュメントセッション</param>
    /// <returns>対象セッションがこのウィンドウに属する場合は true</returns>
    public bool CanDetachDocument(DocumentSession? session)
    {
        return session != null && Documents.Contains(session);
    }

    /// <summary>
    /// 指定されたドキュメントセッションを破棄せずに現在のウィンドウから切り離します。
    /// 最後の1件を切り離した場合は <see cref="ActiveSession"/> を null にします。
    /// </summary>
    /// <param name="session">切り離すドキュメントセッション</param>
    /// <returns>切り離しに成功した場合は true</returns>
    public async Task<bool> DetachDocumentSessionAsync(DocumentSession session)
    {
        if (!CanDetachDocument(session)) return false;

        await CancelAndAwaitThumbnailsAsync();
        DetailEditor?.CancelDynamicRender();
        session.DetailEditor.CancelDynamicRender();

        int targetIndex = Documents.IndexOf(session);
        bool wasActive = (ActiveSession == session);

        if (wasActive)
        {
            session.IsDetailViewActive = IsDetailViewActive;
            session.SelectedRibbonTabIndex = SelectedRibbonTabIndex;
        }

        // 元のViewModelからのイベント購読を確実に解除（セッション自体は破棄しない）
        session.UndoRedoService.StateChanged -= OnSessionUndoRedoStateChanged;
        session.PropertyChanged -= OnSessionPropertyChanged;
        session.DetailEditor.PropertyChanged -= OnDetailEditorPropertyChanged;
        session.DetailEditor.PipelineExecutionHandler = null;

        Documents.Remove(session);

        if (wasActive)
        {
            if (Documents.Count > 0)
            {
                int nextIndex = Math.Clamp(targetIndex, 0, Documents.Count - 1);
                ActiveSession = Documents[nextIndex];
            }
            else
            {
                ActiveSession = null;
            }
        }

        InvalidateRendererCacheIfUnreferenced(session.Document.FilePath);
        StatusMessage = Documents.Count > 0
            ? $"{session.Document.FileName} を別ウィンドウへ移動しました。"
            : string.Empty;
        return true;
    }

    /// <summary>
    /// 他ウィンドウから切り離されたドキュメントセッションを現在のウィンドウへ受け入れ、アクティブ化します。
    /// </summary>
    /// <param name="session">受け入れるドキュメントセッション</param>
    public void AttachDocumentSession(DocumentSession session)
    {
        if (session == null) return;

        if (Documents.Contains(session))
        {
            ActiveSession = session;
            return;
        }

        if (!string.IsNullOrEmpty(session.Document.FilePath))
        {
            _pdfRenderer.RegisterBinderInkMarker(
                session.Document.FilePath,
                session.Document.HasBinderInkAnnotations,
                session.Document.CleanRenderBytes);
        }

        var emptyUntitled = Documents.FirstOrDefault(d =>
            string.IsNullOrEmpty(d.Document.FilePath) &&
            d.Document.Pages.Count == 0 &&
            !d.Document.IsModified);
        if (emptyUntitled != null)
        {
            Documents.Remove(emptyUntitled);
        }

        Documents.Add(session);
        ActiveSession = session;
        StatusMessage = $"{session.Document.FileName} を表示しました。";
    }

    private void InvalidateRendererCacheIfUnreferenced(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return;

        string targetFullPath;
        try
        {
            targetFullPath = Path.GetFullPath(filePath);
        }
        catch
        {
            targetFullPath = filePath;
        }

        bool isReferencedByOther = Documents.Any(d =>
            !string.IsNullOrEmpty(d.Document.FilePath) &&
            string.Equals(Path.GetFullPath(d.Document.FilePath), targetFullPath, StringComparison.OrdinalIgnoreCase));

        if (!isReferencedByOther)
        {
            _pdfRenderer.InvalidateCache(filePath);
        }
    }

    /// <summary>
    /// 指定されたドキュメントセッション（省略時はアクティブセッション）を閉じます。
    /// 未保存の変更がある場合は保存確認を行います。
    /// </summary>
    [RelayCommand]
    public async Task<bool> CloseDocumentAsync(DocumentSession? session = null)
    {
        var target = session ?? ActiveSession;
        if (target == null || !Documents.Contains(target)) return true;

        if (target.Document.IsModified && target.Document.Pages.Count > 0)
        {
            ActiveSession = target;
            var choice = await PromptSaveConfirmationAsync(target.Document.FileName);
            if (choice == SaveConfirmationResult.Cancel)
            {
                return false;
            }
            if (choice == SaveConfirmationResult.Save)
            {
                bool saved = await SaveDocumentSessionAsync(target);
                if (!saved)
                {
                    return false;
                }
            }
        }

        // 進行中のバックグラウンドサムネイルタスクを安全に中断・待機
        await CancelAndAwaitThumbnailsAsync();
        DetailEditor?.CancelDynamicRender();
        target.DetailEditor.CancelDynamicRender();

        int targetIndex = Documents.IndexOf(target);
        bool wasActive = (ActiveSession == target);

        Documents.Remove(target);

        if (wasActive)
        {
            if (Documents.Count > 0)
            {
                int nextIndex = Math.Clamp(targetIndex, 0, Documents.Count - 1);
                ActiveSession = Documents[nextIndex];
            }
            else
            {
                ActiveSession = null;
            }
        }

        // アクティブ参照から切り離された安全な状態で明示解放
        target.Dispose();

        // 閉じたファイルのレンダラーキャッシュを解放（他のドキュメントで参照されていない場合）
        if (!string.IsNullOrEmpty(target.Document.FilePath))
        {
            string targetFullPath;
            try
            {
                targetFullPath = Path.GetFullPath(target.Document.FilePath);
            }
            catch
            {
                targetFullPath = target.Document.FilePath;
            }

            bool isReferencedByOther = Documents.Any(d =>
                !string.IsNullOrEmpty(d.Document.FilePath) &&
                string.Equals(Path.GetFullPath(d.Document.FilePath), targetFullPath, StringComparison.OrdinalIgnoreCase));

            if (!isReferencedByOther)
            {
                _pdfRenderer.InvalidateCache(target.Document.FilePath);
            }
        }

        if (Documents.Count == 0)
        {
            _pdfRenderer.InvalidateCache(null);
            DetailEditor?.InitializeDocument(new PdfDocumentModel());
        }

        StatusMessage = Documents.Count > 0
            ? $"{target.Document.FileName} を閉じました。"
            : "すべてのドキュメントを閉じました。";

        return true;
    }

    /// <summary>
    /// アプリケーション終了時などに、変更のある全ドキュメントの保存確認を順次実行します。
    /// </summary>
    public async Task<bool> ConfirmSaveAllAsync()
    {
        var modifiedSessions = Documents.Where(d => d.Document.IsModified && d.Document.Pages.Count > 0).ToList();
        foreach (var session in modifiedSessions)
        {
            ActiveSession = session;
            var choice = await PromptSaveConfirmationAsync(session.Document.FileName);
            if (choice == SaveConfirmationResult.Cancel)
            {
                return false;
            }
            if (choice == SaveConfirmationResult.Save)
            {
                bool saved = await SaveDocumentSessionAsync(session);
                if (!saved)
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// PDFまたは画像ファイルを開きます。複数選択された場合は別ドキュメントとして順次追加します。
    /// </summary>
    [RelayCommand]
    public async Task OpenDocumentAsync(string? filePath = null)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            var dialog = new OpenFileDialog
            {
                Filter = "対応ファイル (*.pdf;*.jpg;*.jpeg;*.png)|*.pdf;*.jpg;*.jpeg;*.png|PDFファイル (*.pdf)|*.pdf|画像ファイル (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png|すべてのファイル (*.*)|*.*",
                Title = "ファイルを開く",
                Multiselect = true
            };

            if (dialog.ShowDialog() != true) return;

            foreach (var file in dialog.FileNames)
            {
                await OpenSingleDocumentAsync(file);
            }
            return;
        }

        await OpenSingleDocumentAsync(filePath);
    }

    /// <summary>
    /// 単一のPDFまたは画像ファイルを読み込み、新規ドキュメントセッションとして追加・アクティブ化します。
    /// 既に開かれているファイルの場合は、既存のセッションへ切り替えます。
    /// </summary>
    public async Task OpenSingleDocumentAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch
        {
            fullPath = filePath;
        }

        var existing = Documents.FirstOrDefault(d =>
            !string.IsNullOrEmpty(d.Document.FilePath) &&
            string.Equals(Path.GetFullPath(d.Document.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            ActiveSession = existing;
            StatusMessage = $"{existing.Document.FileName} を表示しました。";
            return;
        }

        if (TryActivateOpenDocumentInOtherWindow?.Invoke(fullPath) == true)
        {
            return;
        }

        try
        {
            IsLoading = true;
            bool isImage = _imageService.IsSupportedImage(filePath);
            StatusMessage = isImage ? "画像を読み込んでいます..." : "PDFを読み込んでいます...";

            PdfDocumentModel doc;
            if (isImage)
            {
                doc = await _imageService.LoadImageDocumentAsync(filePath);
            }
            else
            {
                var loadedDoc = await LoadDocumentWithPasswordPromptAsync(filePath);
                if (loadedDoc == null)
                {
                    StatusMessage = "読み込みをキャンセルしました。";
                    return;
                }
                doc = loadedDoc;
                if (!string.IsNullOrEmpty(doc.FilePath))
                {
                    _pdfRenderer.RegisterBinderInkMarker(doc.FilePath, doc.HasBinderInkAnnotations, doc.CleanRenderBytes);
                }
            }

            var session = CreateDocumentSession(doc);

            // 未編集かつ0ページの「名称未設定」セッションが存在する場合はそれを除去
            var emptyUntitled = Documents.FirstOrDefault(d =>
                string.IsNullOrEmpty(d.Document.FilePath) &&
                d.Document.Pages.Count == 0 &&
                !d.Document.IsModified);
            if (emptyUntitled != null)
            {
                Documents.Remove(emptyUntitled);
            }

            Documents.Add(session);
            ActiveSession = session;
            StatusMessage = isImage
                ? $"{doc.FileName} を読み込みました。"
                : $"{doc.FileName} を読み込みました（全 {doc.PageCount} ページ）";
        }
        catch (Exception ex)
        {
            ShowErrorDialog("ファイル読み込みエラー", $"ファイルの読み込み中にエラーが発生しました:\n{ex.Message}", "読み込みに失敗しました。");
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// パスワード付きPDFの認証を対話的に行いながらドキュメントを読み込みます。
    /// キャンセルされた場合は null を返します。
    /// </summary>
    public async Task<PdfDocumentModel?> LoadDocumentWithPasswordPromptAsync(string filePath)
    {
        string fileName = Path.GetFileName(filePath);
        string? password = null;
        string? errorMessage = null;

        while (true)
        {
            try
            {
                return await _pdfService.LoadDocumentAsync(filePath, password);
            }
            catch (PdfPasswordRequiredException ex)
            {
                errorMessage = ex.IsInvalidPassword ? "パスワードが正しくありません。再度入力してください。" : null;
                password = await PromptPasswordAsync(fileName, errorMessage);
                if (password == null)
                {
                    return null;
                }
            }
        }
    }

    /// <summary>
    /// 外部PDFを現在のアクティブドキュメントの末尾または任意の位置に結合・追加します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAppendDocument))]
    public async Task AppendDocumentAsync(string? filePath = null)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            var dialog = new OpenFileDialog
            {
                Filter = "PDFファイル (*.pdf)|*.pdf|すべてのファイル (*.*)|*.*",
                Title = "結合するPDFファイルを選択"
            };

            if (dialog.ShowDialog() != true) return;
            filePath = dialog.FileName;
        }

        if (ActiveSession == null || Documents.Count == 0)
        {
            await OpenSingleDocumentAsync(filePath);
            return;
        }

        try
        {
            IsLoading = true;
            StatusMessage = "PDFを追加・結合しています...";

            int prevCount = Document.PageCount;
            await _pdfService.AppendDocumentAsync(Document, filePath);

            if (!IsDetailViewActive)
            {
                MarkDetailEditorDirty();
                _ = EnsureThumbnailsGeneratedAsync();
            }
            else
            {
                DetailEditor?.InitializeDocument(Document);
            }
            StatusMessage = $"{Path.GetFileName(filePath)} を結合しました（合計 {Document.PageCount} ページ）";
        }
        catch (Exception ex)
        {
            ShowErrorDialog("PDF結合エラー", $"PDFの結合中にエラーが発生しました:\n{ex.Message}", "結合に失敗しました。");
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// ドロップされた外部ファイル群（PDFまたは画像ファイル）を別ドキュメントとして順次開きます。
    /// </summary>
    /// <param name="filePaths">ドロップされたファイルパス一覧</param>
    public async Task HandleFileDropAsync(IEnumerable<string>? filePaths)
    {
        if (filePaths == null) return;

        var supportedFiles = filePaths
            .Where(f => !string.IsNullOrWhiteSpace(f) &&
                        (f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ||
                         _imageService.IsSupportedImage(f)))
            .ToList();

        if (supportedFiles.Count == 0) return;

        foreach (var file in supportedFiles)
        {
            await OpenSingleDocumentAsync(file);
        }
    }

    /// <summary>
    /// 外部PDFファイル群の全ページを指定したインデックス位置に挿入・結合します（Undo/Redo対応）。
    /// ドロップされたファイル群に画像が含まれる場合は、画像は新規ドキュメントとして独立して開きます。
    /// </summary>
    /// <param name="filePaths">ファイルパス一覧</param>
    /// <param name="insertIndex">挿入先インデックス（0始まり）</param>
    public async Task InsertPdfFilesAsync(IEnumerable<string>? filePaths, int insertIndex)
    {
        if (filePaths == null) return;

        var targetSession = ActiveSession;
        var targetDoc = targetSession?.Document ?? Document;
        bool isTargetImage = targetSession?.IsImage ?? false;

        var imageFiles = filePaths
            .Where(f => !string.IsNullOrWhiteSpace(f) && _imageService.IsSupportedImage(f))
            .ToList();

        var pdfFiles = filePaths
            .Where(f => !string.IsNullOrWhiteSpace(f) && f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 画像ファイルは常に独立した新規ドキュメントとして開く
        foreach (var img in imageFiles)
        {
            await OpenSingleDocumentAsync(img);
        }

        if (pdfFiles.Count == 0) return;

        if (targetSession == null || Documents.Count == 0 || isTargetImage)
        {
            await HandleFileDropAsync(pdfFiles);
            return;
        }

        try
        {
            IsLoading = true;
            StatusMessage = "PDFページを挿入しています...";

            var pagesToInsert = new List<PdfPageModel>();
            foreach (var file in pdfFiles)
            {
                var importedDoc = await LoadDocumentWithPasswordPromptAsync(file);
                if (importedDoc == null)
                {
                    continue;
                }
                var importedPages = importedDoc.Pages.ToList();
                importedDoc.Clear();
                pagesToInsert.AddRange(importedPages);
            }

            if (pagesToInsert.Count == 0) return;

            int targetIdx = Math.Clamp(insertIndex, 0, targetDoc.Pages.Count);
            var cmd = new InsertPagesCommand(targetDoc, pagesToInsert, targetIdx);
            targetSession.UndoRedoService.Execute(cmd);

            if (ActiveSession == targetSession)
            {
                if (!IsDetailViewActive)
                {
                    MarkDetailEditorDirty();
                    _ = EnsureThumbnailsGeneratedAsync();
                }
                else
                {
                    DetailEditor?.InitializeDocument(targetDoc);
                    _ = ScheduleDetailViewThumbnailsAsync();
                }
            }
            StatusMessage = $"{pdfFiles.Count} 件のファイルから {pagesToInsert.Count} ページを挿入しました。";
            if (ActiveSession == targetSession)
            {
                UpdateDocumentPageProperties();
            }
        }
        catch (Exception ex)
        {
            ShowErrorDialog("PDF挿入エラー", $"PDFページの挿入中にエラーが発生しました:\n{ex.Message}", "挿入に失敗しました。");
        }
        finally
        {
            IsLoading = false;
        }
    }


    [ObservableProperty]
    private bool _isSaveConfirmationVisible;

    [ObservableProperty]
    private string _saveConfirmationFileName = string.Empty;

    private TaskCompletionSource<SaveConfirmationResult>? _saveConfirmationTcs;

    /// <summary>
    /// 未保存の変更が存在する場合に保存を確認するダイアログ表示用デリゲート。
    /// 引数はファイル名、戻り値はユーザー選択結果。
    /// テスト時にモック可能。nullの場合はインアプリオーバーレイを表示します。
    /// </summary>
    public Func<string, SaveConfirmationResult>? ConfirmSavePrompt { get; set; }

    /// <summary>
    /// 未保存変更の保存確認ダイアログ（インアプリオーバーレイ）を表示し、ユーザーの選択結果を非同期に取得します。
    /// </summary>
    public async Task<SaveConfirmationResult> PromptSaveConfirmationAsync(string fileName)
    {
        if (ConfirmSavePrompt != null)
        {
            return ConfirmSavePrompt(fileName);
        }

        SaveConfirmationFileName = fileName;
        IsSaveConfirmationVisible = true;

        _saveConfirmationTcs = new TaskCompletionSource<SaveConfirmationResult>();
        return await _saveConfirmationTcs.Task;
    }

    /// <summary>
    /// 保存確認ダイアログのユーザー選択を確定し、オーバーレイを閉じます。
    /// </summary>
    [RelayCommand]
    public void ConfirmSave(SaveConfirmationResult result)
    {
        IsSaveConfirmationVisible = false;
        _saveConfirmationTcs?.TrySetResult(result);
        _saveConfirmationTcs = null;
    }

    /// <summary>
    /// 保存確認ダイアログをキャンセルして閉じます。
    /// </summary>
    [RelayCommand]
    public void CancelSaveConfirmation()
    {
        if (IsSaveConfirmationVisible)
        {
            ConfirmSave(SaveConfirmationResult.Cancel);
        }
    }

    [ObservableProperty]
    private bool _isPasswordPromptVisible;

    [ObservableProperty]
    private string _passwordPromptFileName = string.Empty;

    [ObservableProperty]
    private string _passwordPromptInput = string.Empty;

    [ObservableProperty]
    private string? _passwordPromptErrorMessage;

    [ObservableProperty]
    private bool _isPasswordInputMasked = true;

    private TaskCompletionSource<string?>? _passwordPromptTcs;

    /// <summary>
    /// パスワード付きPDFのパスワード入力ダイアログ表示用デリゲート。
    /// 引数は (ファイル名, エラーメッセージ)、戻り値は入力パスワード（キャンセル時はnull）。
    /// テスト時にモック可能。nullの場合はインアプリオーバーレイを表示します。
    /// </summary>
    public Func<string, string?, Task<string?>>? PromptPasswordCallback { get; set; }

    /// <summary>
    /// パスワード入力ダイアログ（インアプリオーバーレイ）を表示し、ユーザーの入力結果を非同期に取得します。
    /// </summary>
    public async Task<string?> PromptPasswordAsync(string fileName, string? errorMessage = null)
    {
        if (PromptPasswordCallback != null)
        {
            return await PromptPasswordCallback(fileName, errorMessage);
        }

        PasswordPromptFileName = fileName;
        PasswordPromptInput = string.Empty;
        PasswordPromptErrorMessage = errorMessage;
        IsPasswordInputMasked = true;
        IsPasswordPromptVisible = true;

        _passwordPromptTcs = new TaskCompletionSource<string?>();
        return await _passwordPromptTcs.Task;
    }

    /// <summary>
    /// パスワード入力ダイアログでパスワードを確定します。
    /// </summary>
    [RelayCommand]
    public void ConfirmPasswordPrompt()
    {
        IsPasswordPromptVisible = false;
        _passwordPromptTcs?.TrySetResult(PasswordPromptInput);
        _passwordPromptTcs = null;
    }

    /// <summary>
    /// パスワード入力ダイアログをキャンセルして閉じます。
    /// </summary>
    [RelayCommand]
    public void CancelPasswordPrompt()
    {
        if (IsPasswordPromptVisible)
        {
            IsPasswordPromptVisible = false;
            _passwordPromptTcs?.TrySetResult(null);
            _passwordPromptTcs = null;
        }
    }

    /// <summary>
    /// パスワード入力欄の伏せ字（マスク）表示／平文表示を切り替えます。
    /// </summary>
    [RelayCommand]
    public void TogglePasswordMask()
    {
        IsPasswordInputMasked = !IsPasswordInputMasked;
    }

    /// <summary>
    /// 未保存変更の保存確認ダイアログを表示し、ユーザーの選択結果を取得します（同期フォールバック用）。
    /// </summary>
    public SaveConfirmationResult PromptSaveConfirmation(string fileName)
    {
        if (ConfirmSavePrompt != null)
        {
            return ConfirmSavePrompt(fileName);
        }

        var owner = Application.Current?.MainWindow;
        var result = (owner != null && owner.IsVisible)
            ? MessageBox.Show(owner, $"{fileName} への変更内容を保存しますか？", "PDF Binder", MessageBoxButton.YesNoCancel, MessageBoxImage.Question)
            : MessageBox.Show($"{fileName} への変更内容を保存しますか？", "PDF Binder", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        return result switch
        {
            MessageBoxResult.Yes => SaveConfirmationResult.Save,
            MessageBoxResult.No => SaveConfirmationResult.Discard,
            _ => SaveConfirmationResult.Cancel
        };
    }

    /// <summary>
    /// 未保存の変更がある場合に保存確認を行い、後続処理（別ファイル読み込みや終了）を続行してよいかを判定します。
    /// </summary>
    /// <returns>続行可能な場合はtrue、キャンセルまたは保存失敗により中断すべき場合はfalse</returns>
    public async Task<bool> ConfirmSaveAndProceedAsync()
    {
        if (!Document.IsModified || Document.Pages.Count == 0)
        {
            return true;
        }

        var choice = await PromptSaveConfirmationAsync(Document.FileName);
        switch (choice)
        {
            case SaveConfirmationResult.Cancel:
                return false;

            case SaveConfirmationResult.Discard:
                return true;

            case SaveConfirmationResult.Save:
                return await SaveDocumentAsync();

            default:
                return false;
        }
    }

    /// <summary>
    /// 上書き保存を実行します。
    /// </summary>
    /// <returns>保存に成功した場合はtrue、キャンセルまたは失敗した場合はfalse</returns>
    [RelayCommand]
    public async Task<bool> SaveDocumentAsync() => await SaveDocumentSessionAsync(ActiveSession);

    /// <summary>
    /// 名前を付けて保存を実行します。
    /// </summary>
    /// <returns>保存に成功した場合はtrue、キャンセルまたは失敗した場合はfalse</returns>
    [RelayCommand]
    public async Task<bool> SaveDocumentAsAsync() => await SaveDocumentAsSessionAsync(ActiveSession);

    /// <summary>
    /// 指定されたセッション（未指定時はアクティブセッションまたは現在のDocument）を上書き保存します。
    /// </summary>
    public async Task<bool> SaveDocumentSessionAsync(DocumentSession? session = null)
    {
        var targetDoc = session?.Document ?? ActiveSession?.Document ?? Document;

        if (string.IsNullOrEmpty(targetDoc.FilePath))
        {
            return await SaveDocumentAsSessionAsync(session);
        }

        return await ExecuteSaveForDocumentAsync(targetDoc, targetDoc.FilePath);
    }

    /// <summary>
    /// 指定されたセッション（未指定時はアクティブセッションまたは現在のDocument）を名前を付けて保存します。
    /// </summary>
    public async Task<bool> SaveDocumentAsSessionAsync(DocumentSession? session = null)
    {
        var targetDoc = session?.Document ?? ActiveSession?.Document ?? Document;

        var dialog = new SaveFileDialog();
        if (targetDoc.IsImage)
        {
            dialog.Filter = "JPEG画像 (*.jpg;*.jpeg)|*.jpg;*.jpeg|PNG画像 (*.png)|*.png|PDFファイル (*.pdf)|*.pdf";
            dialog.Title = "画像を保存";
            dialog.FileName = targetDoc.FileName;
            string ext = Path.GetExtension(targetDoc.FileName);
            if (string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase))
            {
                dialog.FilterIndex = 1;
            }
            else
            {
                dialog.FilterIndex = 2;
            }
        }
        else
        {
            dialog.Filter = "PDFファイル (*.pdf)|*.pdf";
            dialog.Title = "PDFファイルを保存";
            dialog.FileName = targetDoc.FileName;
        }

        if (dialog.ShowDialog() != true) return false;
        return await ExecuteSaveForDocumentAsync(targetDoc, dialog.FileName);
    }

    private async Task<bool> ExecuteSaveAsync(string targetPath)
    {
        return await ExecuteSaveForDocumentAsync(Document, targetPath);
    }

    private async Task<bool> ExecuteSaveForDocumentAsync(PdfDocumentModel doc, string targetPath)
    {
        try
        {
            IsLoading = true;
            StatusMessage = "保存しています...";

            string ext = Path.GetExtension(targetPath);
            if (doc.IsImage)
            {
                if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    await _imageService.SaveImageAsPdfAsync(doc, targetPath);
                    doc.DocumentKind = DocumentKind.Pdf;
                }
                else
                {
                    await _imageService.SaveImageAsync(doc, targetPath);
                }
            }
            else
            {
                await _pdfService.SaveDocumentAsync(doc, targetPath);
            }

            doc.FilePath = targetPath;
            doc.IsModified = false;
            _pdfRenderer.InvalidateCache(targetPath);
            if (!doc.IsImage)
            {
                bool hasInk = doc.Pages.Any(p => p.InkStrokes.Count > 0);
                doc.HasBinderInkAnnotations = hasInk;
                _pdfRenderer.RegisterBinderInkMarker(targetPath, hasInk);
            }
            StatusMessage = $"保存しました: {targetPath}";
            NotifySessionStateChanged();
            return true;
        }
        catch (Exception ex)
        {
            ShowErrorDialog("保存エラー", $"ファイルの保存中にエラーが発生しました:\n{ex.Message}", "保存に失敗しました。");
            return false;
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// 白紙ページを追加します。ドキュメント未読み込み時は新規「名称未設定.pdf」を作成します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAddBlankPage))]
    public void AddBlankPage()
    {
        if (ActiveSession == null || Documents.Count == 0)
        {
            var newDoc = new PdfDocumentModel();
            var blankPage = _pdfService.CreateBlankPage(595.28, 841.89);
            var session = CreateDocumentSession(newDoc);
            Documents.Add(session);
            ActiveSession = session;

            var insertCmd = new InsertPageCommand(newDoc, blankPage, 0);
            session.UndoRedoService.Execute(insertCmd);

            DetailEditor?.InitializeDocument(newDoc, blankPage);
            StatusMessage = "白紙ページを追加しました。";
            UpdateDocumentPageProperties();
            return;
        }

        var selected = Document.Pages.FirstOrDefault(p => p.IsSelected) ?? (IsDetailViewActive ? DetailEditor?.CurrentPage : null);
        double w = selected?.Width ?? 595.28;
        double h = selected?.Height ?? 841.89;

        var blank = _pdfService.CreateBlankPage(w, h);
        int insertIdx = selected != null ? Document.Pages.IndexOf(selected) + 1 : Document.Pages.Count;

        var cmd = new InsertPageCommand(Document, blank, insertIdx);
        CurrentUndoRedoService.Execute(cmd);

        if (!IsDetailViewActive)
        {
            blank.Thumbnail = _pdfRenderer.CreateBlankPageBitmap(ThumbnailRenderWidth, ThumbnailRenderHeight, blank.Rotation);
            MarkDetailEditorDirty();
        }
        else
        {
            DetailEditor?.InitializeDocument(Document, blank);
        }
        StatusMessage = "白紙ページを追加しました。";
        UpdateDocumentPageProperties();
    }

    /// <summary>
    /// 選択中のページ（または全ページ）を時計回りに90度回転します。
    /// </summary>
    [RelayCommand]
    public void RotateClockwise() => RotateSelected(p => p.Rotation.RotateClockwise());

    /// <summary>
    /// 選択中のページ（または全ページ）を反時計回りに90度回転します。
    /// </summary>
    [RelayCommand]
    public void RotateCounterClockwise() => RotateSelected(p => p.Rotation.RotateCounterClockwise());

    private void RotateSelected(Func<PdfPageModel, PageRotation> nextRotation)
    {
        var targets = Document.Pages.Where(p => p.IsSelected).ToList();
        if (targets.Count == 0 && IsDetailViewActive && DetailEditor?.CurrentPage != null)
        {
            targets = new List<PdfPageModel> { DetailEditor.CurrentPage };
        }
        else if (targets.Count == 0 && Document.Pages.Count > 0)
        {
            targets = Document.Pages.ToList();
        }

        var commands = new List<IUndoableCommand>();
        foreach (var page in targets)
        {
            var oldRot = page.Rotation;
            var newRot = nextRotation(page);
            commands.Add(new RotatePageCommand(page, oldRot, newRot));
        }

        if (commands.Count > 0)
        {
            CurrentUndoRedoService.Execute(new CompositeUndoableCommand(commands, "ページの回転"));
            if (!IsDetailViewActive)
            {
                MarkDetailEditorDirty();
                _ = EnsureThumbnailsGeneratedAsync();
            }
            else
            {
                DetailEditor?.OnPageDimensionsChanged();
                _ = DetailEditor?.ScheduleDynamicRender(immediate: true);
                _ = ScheduleDetailViewThumbnailsAsync();
            }
            StatusMessage = $"{targets.Count} ページを回転しました。";
        }
    }

    /// <summary>
    /// 選択中のページを削除します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteSelectedPages))]
    public void DeleteSelectedPages()
    {
        var targets = Document.Pages.Where(p => p.IsSelected).ToList();
        if (targets.Count == 0 && IsDetailViewActive && DetailEditor?.CurrentPage != null)
        {
            targets = new List<PdfPageModel> { DetailEditor.CurrentPage };
        }
        if (targets.Count == 0) return;

        // グリッドビューでの削除時は進行中のサムネイルタスクを即時キャンセル
        if (!IsDetailViewActive)
        {
            _thumbnailCts?.Cancel();
        }

        var commands = new List<IUndoableCommand>();
        foreach (var page in targets)
        {
            int idx = Document.Pages.IndexOf(page);
            commands.Add(new RemovePageCommand(Document, page, idx));
        }

        CurrentUndoRedoService.Execute(new CompositeUndoableCommand(commands, "ページの削除"));

        if (!IsDetailViewActive)
        {
            MarkDetailEditorDirty();
            _ = EnsureThumbnailsGeneratedAsync();
        }
        else
        {
            DetailEditor?.InitializeDocument(Document);
        }

        StatusMessage = $"{targets.Count} ページを削除しました。";
        UpdateDocumentPageProperties();
    }

    /// <summary>
    /// 選択したページを別PDFファイルとして抽出（分割）します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExportSelectedPages))]
    public async Task ExportSelectedPagesAsync()
    {
        var targets = Document.Pages.Where(p => p.IsSelected).ToList();
        if (targets.Count == 0)
        {
            ShowErrorDialog("ページ未選択", "エクスポートするページを選択してください。", "エクスポートが中止されました。");
            return;
        }

        var dialog = new SaveFileDialog
        {
            Filter = "PDFファイル (*.pdf)|*.pdf",
            Title = "選択したページを保存",
            FileName = $"{Path.GetFileNameWithoutExtension(Document.FileName)}_抽出.pdf"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            IsLoading = true;
            StatusMessage = "抽出したページを保存しています...";
            await _pdfService.ExportPagesAsync(targets, dialog.FileName);
            StatusMessage = $"{targets.Count} ページを書き出しました: {dialog.FileName}";
        }
        catch (Exception ex)
        {
            ShowErrorDialog("エクスポートエラー", $"ページの書き出し中にエラーが発生しました:\n{ex.Message}", "エクスポートに失敗しました。");
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// 全ページを1ページずつの個別PDFに一括分割します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSplitAllPages))]
    public async Task SplitAllPagesAsync()
    {
        if (Document.Pages.Count == 0) return;

        var dialog = new OpenFolderDialog
        {
            Title = "分割先フォルダの選択"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            IsLoading = true;
            StatusMessage = "全ページを分割しています...";
            int count = await _pdfService.SplitAllPagesAsync(Document, dialog.FolderName, Document.FileName);
            StatusMessage = $"{count} 件の個別PDFに分割しました: {dialog.FolderName}";
        }
        catch (Exception ex)
        {
            ShowErrorDialog("分割エラー", $"全ページの分割中にエラーが発生しました:\n{ex.Message}", "分割に失敗しました。");
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// ドキュメントの全ページをそれぞれ半分のサイズ（横長なら左右、縦長なら上下）に2分割します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSplitPagesHalf))]
    public async Task SplitPagesHalfAsync()
    {
        if (Document.Pages.Count == 0) return;

        try
        {
            IsLoading = true;
            StatusMessage = "進行中のサムネイル生成を中断しています...";

            // 進行中のサムネイル生成タスクをその時点までで安全に終了し、完了を待機
            await CancelAndAwaitThumbnailsAsync();

            StatusMessage = "ページを分割しています...";

            var oldPages = Document.Pages.ToList();
            var newPages = await _pdfService.SplitPagesHalfAsync(oldPages);

            var cmd = new ReplaceAllPagesCommand(Document, oldPages, newPages);
            _undoRedoService.Execute(cmd);

            if (IsDetailViewActive)
            {
                DetailEditor?.InitializeDocument(Document);
                _ = DetailEditor?.ScheduleDynamicRender(immediate: true);
            }
            else
            {
                MarkDetailEditorDirty();
                await EnsureThumbnailsGeneratedAsync();
            }

            StatusMessage = $"全 {oldPages.Count} ページを {newPages.Count} ページに分割しました。";
            UpdateDocumentPageProperties();
        }
        catch (Exception ex)
        {
            ShowErrorDialog("ページ分割エラー", $"ページの分割中にエラーが発生しました:\n{ex.Message}", "分割に失敗しました。");
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// ページの並び替えを実行し、アンドゥ履歴に記録します。
    /// </summary>
    public void MovePage(int oldIndex, int newIndex)
    {
        if (oldIndex == newIndex) return;
        var cmd = new MovePageCommand(Document, oldIndex, newIndex);
        CurrentUndoRedoService.Execute(cmd);
        MarkDetailEditorDirty();
        StatusMessage = $"ページ {oldIndex + 1} を {newIndex + 1} へ移動しました。";
    }

    /// <summary>
    /// 指定されたページリストを指定した挿入位置へ一括移動します（Undo/Redo対応）。
    /// </summary>
    /// <param name="pagesToMove">移動対象のページ一覧</param>
    /// <param name="targetIndex">挿入先インデックス</param>
    public void MovePages(IReadOnlyList<PdfPageModel> pagesToMove, int targetIndex)
    {
        if (pagesToMove == null || pagesToMove.Count == 0) return;

        var currentPages = Document.Pages.ToList();
        var remaining = currentPages.Where(p => !pagesToMove.Contains(p)).ToList();

        int boundedTarget = Math.Clamp(targetIndex, 0, currentPages.Count);
        int selectedBeforeTarget = currentPages.Take(boundedTarget).Count(pagesToMove.Contains);
        int effectiveIndex = Math.Clamp(boundedTarget - selectedBeforeTarget, 0, remaining.Count);

        var newOrder = new List<PdfPageModel>(remaining);
        newOrder.InsertRange(effectiveIndex, pagesToMove);

        if (currentPages.SequenceEqual(newOrder)) return;

        var cmd = new ReorderPagesCommand(Document, currentPages, newOrder);
        CurrentUndoRedoService.Execute(cmd);
        MarkDetailEditorDirty();
        StatusMessage = $"{pagesToMove.Count} ページを並び替えました。";
    }


    /// <summary>
    /// グリッドビューでの構造変更（並び替え・削除・追加等）に伴い、詳細エディタのレンダリングタスクを中断し要再同期フラグを立てます。
    /// </summary>
    private void MarkDetailEditorDirty()
    {
        _isDetailEditorDirty = true;
        DetailEditor?.CancelDynamicRender();
    }

    /// <summary>
    /// グリッドビューでの変更により詳細エディタが非同期状態になっている場合、最新のドキュメント構成で再同期します。
    /// </summary>
    private void SyncDetailEditorIfDirty(PdfPageModel? preferredPage = null)
    {
        if (DetailEditor == null) return;
        _isDetailEditorDirty = false;
        DetailEditor.InitializeDocument(Document, preferredPage);
    }

    /// <summary>
    /// ページ詳細エディタを開き、指定ページへスクロールします。
    /// </summary>
    [RelayCommand]
    public void OpenPageDetail(PdfPageModel page)
    {
        IsDetailViewActive = true;
        if (_isDetailEditorDirty || (DetailEditor != null && DetailEditor.Pages.Count != Document.Pages.Count))
        {
            SyncDetailEditorIfDirty(page);
        }
        else
        {
            DetailEditor?.ScrollToPage(page);
        }
        SelectedRibbonTabIndex = 1;
    }

    /// <summary>
    /// ページ詳細エディタを閉じ、グリッドビューに戻ります。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanClosePageDetail))]
    public void ClosePageDetail()
    {
        if (IsImageDocumentActive) return;
        IsDetailViewActive = false;
        StatusMessage = "グリッド表示に戻りました。";
    }

    /// <summary>ページ詳細エディタを閉じてグリッド表示に戻れるかどうか</summary>
    public bool CanClosePageDetail => !IsImageDocumentActive;

    /// <summary>
    /// 進行中のサムネイル生成タスクをその時点までで安全に中断し、完了を待機します。
    /// </summary>
    public async Task CancelAndAwaitThumbnailsAsync()
    {
        var cts = _thumbnailCts;
        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 既に破棄されている場合は安全に無視
            }
        }

        var task = _thumbnailTask;
        if (task != null)
        {
            try
            {
                // 1秒の安全タイムアウトを設けてタスク完了を待機し、無限待機・ハングを防止
                await Task.WhenAny(task, Task.Delay(1000));
            }
            catch (OperationCanceledException)
            {
                // 中断例外は正常系として受け入れ
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"サムネイル中断待機例外: {ex.Message}");
            }
        }

        _thumbnailTask = null;
        _thumbnailCts = null;
    }

    /// <summary>
    /// グリッドビューの現在表示されているページ範囲を更新し、対象範囲（表示範囲＋前後15ページ）の
    /// サムネイル生成をスケジュールします。
    /// </summary>
    /// <param name="firstIndex">表示中の先頭ページインデックス（0始まり）</param>
    /// <param name="lastIndex">表示中の末尾ページインデックス（0始まり）</param>
    /// <param name="debounceMs">スクロール停止待機デバウンス時間（ミリ秒）</param>
    /// <returns>スケジューリングされた生成タスク</returns>
    public Task UpdateGridVisibleRange(int firstIndex, int lastIndex, int debounceMs = GridViewThumbnailScrollDebounceMs)
    {
        if (firstIndex < 0 || lastIndex < 0 || Document.Pages.Count == 0)
        {
            return Task.CompletedTask;
        }

        int clampedFirst = Math.Clamp(firstIndex, 0, Document.Pages.Count - 1);
        int clampedLast = Math.Clamp(lastIndex, clampedFirst, Document.Pages.Count - 1);
        bool rangeChanged = clampedFirst != _gridVisibleFirstIndex || clampedLast != _gridVisibleLastIndex;

        _gridVisibleFirstIndex = clampedFirst;
        _gridVisibleLastIndex = clampedLast;

        if (IsDetailViewActive)
        {
            return Task.CompletedTask;
        }

        var targets = GetGridViewTargetPages(clampedFirst, clampedLast, GridViewThumbnailBufferPages);
        if (targets.Count == 0)
        {
            if (rangeChanged)
            {
                try
                {
                    _thumbnailCts?.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 既に破棄されている場合は無視
                }
            }

            return Task.CompletedTask;
        }

        if (!rangeChanged && _thumbnailTask != null && !_thumbnailTask.IsCompleted)
        {
            return _thumbnailTask;
        }

        return EnsureThumbnailsGeneratedAsync(debounceMs);
    }

    /// <summary>
    /// グリッドビューにおける表示範囲および前後バッファ範囲のサムネイル生成対象（優先度順）を取得します。
    /// 画面内に見えているページを昇順で最優先とし、続いて前後バッファ範囲を距離順（前方優先）で収集します。
    /// </summary>
    /// <param name="visibleFirstIndex">現在表示中の先頭ページインデックス（0始まり）</param>
    /// <param name="visibleLastIndex">現在表示中の末尾ページインデックス（0始まり）</param>
    /// <param name="bufferPages">表示範囲の前後に追加するバッファページ数（デフォルト15ページ）</param>
    /// <returns>生成優先度順に並んだ未生成またはダーティなページリスト</returns>
    public List<PdfPageModel> GetGridViewTargetPages(
        int visibleFirstIndex,
        int visibleLastIndex,
        int bufferPages = GridViewThumbnailBufferPages)
    {
        var targets = new List<PdfPageModel>();
        int count = Document.Pages.Count;
        if (count == 0)
        {
            return targets;
        }

        int first = Math.Clamp(visibleFirstIndex, 0, count - 1);
        int last = Math.Clamp(visibleLastIndex, first, count - 1);
        int safeBuffer = Math.Max(0, bufferPages);

        // 第1優先: 画面内に表示されているページを先頭から順に収集
        for (int i = first; i <= last; i++)
        {
            var page = Document.Pages[i];
            if (page.Thumbnail == null || page.IsThumbnailDirty)
            {
                targets.Add(page);
            }
        }

        // 第2優先: 表示範囲の前後バッファを距離の近い順（前方→後方の交互順）で収集
        for (int distance = 1; distance <= safeBuffer; distance++)
        {
            int nextIdx = last + distance;
            if (nextIdx < count)
            {
                var nextPage = Document.Pages[nextIdx];
                if (nextPage.Thumbnail == null || nextPage.IsThumbnailDirty)
                {
                    targets.Add(nextPage);
                }
            }

            int prevIdx = first - distance;
            if (prevIdx >= 0)
            {
                var prevPage = Document.Pages[prevIdx];
                if (prevPage.Thumbnail == null || prevPage.IsThumbnailDirty)
                {
                    targets.Add(prevPage);
                }
            }
        }

        return targets;
    }

    /// <summary>
    /// グリッド表示に必要なサムネイル（現在表示範囲＋前後15ページ）のうち、
    /// 未生成または変更されたページを非同期で生成します。
    /// 既存の生成タスクが動作中の場合は中断してから新タスクを開始します。
    /// </summary>
    /// <param name="debounceMs">生成開始までのデバウンス待機時間（ミリ秒）</param>
    public Task EnsureThumbnailsGeneratedAsync(int debounceMs = 0)
    {
        var targets = GetGridViewTargetPages(_gridVisibleFirstIndex, _gridVisibleLastIndex, GridViewThumbnailBufferPages);
        var oldCts = _thumbnailCts;
        try
        {
            oldCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 既に破棄されている場合は無視
        }

        if (targets.Count == 0)
        {
            return Task.CompletedTask;
        }

        var newCts = new CancellationTokenSource();
        _thumbnailCts = newCts;

        var task = RunEnsureThumbnailsAsync(newCts, debounceMs);
        _thumbnailTask = task;
        return task;
    }

    /// <summary>
    /// サムネイル生成ループを実行し、デバウンス待機後に最新の表示範囲から各ページをレンダリングします。
    /// 中断要求があった場合はその時点で終了します。
    /// </summary>
    private async Task RunEnsureThumbnailsAsync(CancellationTokenSource cts, int debounceMs)
    {
        var token = cts.Token;
        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, token);
            }

            token.ThrowIfCancellationRequested();
            var targets = GetGridViewTargetPages(_gridVisibleFirstIndex, _gridVisibleLastIndex, GridViewThumbnailBufferPages);
            if (targets.Count == 0)
            {
                return;
            }

            IsLoading = true;
            StatusMessage = "サムネイルを生成しています...";

            foreach (var page in targets)
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                if (await UpdatePageThumbnailAsync(page, token))
                {
                    page.IsThumbnailDirty = false;
                }
            }

            if (!token.IsCancellationRequested && StatusMessage == "サムネイルを生成しています...")
            {
                StatusMessage = string.Empty;
            }
        }
        catch (OperationCanceledException)
        {
            // 中断時はその時点で静かに終了
        }
        catch (Exception ex)
        {
            ShowErrorDialog("サムネイル生成エラー", $"サムネイルの生成中にエラーが発生しました:\n{ex.Message}", "サムネイル生成に失敗しました。");
        }
        finally
        {
            if (ReferenceEquals(_thumbnailCts, cts))
            {
                IsLoading = false;
                _thumbnailTask = null;
            }
        }
    }

    /// <summary>
    /// 詳細エディタでの現在ページを中心とした前後10ページのサムネイル生成対象（距離優先順）を取得します。
    /// </summary>
    /// <param name="currentIndex">現在表示中のページインデックス（0始まり）</param>
    /// <param name="radius">対象とする前後ページ半径（デフォルトはDetailViewThumbnailWindowRadius: 10）</param>
    /// <returns>現在ページから近い順（0, +1, -1, +2, -2...）で未生成またはダーティなページリスト</returns>
    public List<PdfPageModel> GetDetailViewTargetPages(int currentIndex, int radius = DetailViewThumbnailWindowRadius)
    {
        var targets = new List<PdfPageModel>();
        if (Document.Pages.Count == 0) return targets;

        int clampedIndex = Math.Clamp(currentIndex, 0, Document.Pages.Count - 1);

        for (int distance = 0; distance <= radius; distance++)
        {
            // 前方（+distance）
            int nextIdx = clampedIndex + distance;
            if (nextIdx < Document.Pages.Count)
            {
                var page = Document.Pages[nextIdx];
                if (page.Thumbnail == null || page.IsThumbnailDirty)
                {
                    targets.Add(page);
                }
            }

            // 後方（-distance）: distance == 0 のときは重複するためスキップ
            if (distance > 0)
            {
                int prevIdx = clampedIndex - distance;
                if (prevIdx >= 0)
                {
                    var page = Document.Pages[prevIdx];
                    if (page.Thumbnail == null || page.IsThumbnailDirty)
                    {
                        targets.Add(page);
                    }
                }
            }
        }

        return targets;
    }

    /// <summary>
    /// ドキュメント初期読み込み時に先行生成する先頭50ページのサムネイル生成対象を取得します。
    /// </summary>
    /// <returns>先頭から最大50ページのうち、未生成またはダーティなページのリスト</returns>
    public List<PdfPageModel> GetInitialPreloadTargetPages()
    {
        var targets = new List<PdfPageModel>();
        if (Document.Pages.Count == 0) return targets;

        int count = Math.Min(Document.Pages.Count, InitialPreloadThumbnailPageCount);
        for (int i = 0; i < count; i++)
        {
            var page = Document.Pages[i];
            if (page.Thumbnail == null || page.IsThumbnailDirty)
            {
                targets.Add(page);
            }
        }

        return targets;
    }

    /// <summary>
    /// 先頭50ページのうち、現在ページの前後10ページ範囲外（または未生成のまま残った分）の
    /// サムネイル生成対象を、現在地からの距離優先順で取得します（Step 4用）。
    /// </summary>
    /// <param name="currentIndex">現在表示中のページインデックス（0始まり）</param>
    /// <param name="maxPageCount">対象とする先頭最大ページ数（デフォルト50）</param>
    /// <returns>現在地から近い順（距離昇順、同距離は前方優先）の未生成ページリスト</returns>
    public List<PdfPageModel> GetRemainingPreloadTargetPages(int currentIndex, int maxPageCount = 50)
    {
        var targets = new List<PdfPageModel>();
        if (Document.Pages.Count == 0) return targets;

        int limit = Math.Min(Document.Pages.Count, maxPageCount);
        int clampedIndex = Math.Clamp(currentIndex, 0, Document.Pages.Count - 1);

        var candidates = new List<(PdfPageModel page, int distance, int index)>();
        for (int i = 0; i < limit; i++)
        {
            var page = Document.Pages[i];
            if (page.Thumbnail == null || page.IsThumbnailDirty)
            {
                int dist = Math.Abs(i - clampedIndex);
                candidates.Add((page, dist, i));
            }
        }

        // 距離が近い順、同距離なら前方（インデックスが大きい方）を優先
        return candidates
            .OrderBy(c => c.distance)
            .ThenByDescending(c => c.index)
            .Select(c => c.page)
            .ToList();
    }

    /// <summary>
    /// Step 2: 現在ページの前後10ページのサムネイルを距離優先順で生成します。
    /// </summary>
    public async Task GenerateWindowThumbnailsAsync(int currentIndex, int radius, CancellationToken token)
    {
        var targets = GetDetailViewTargetPages(currentIndex, radius);
        foreach (var page in targets)
        {
            token.ThrowIfCancellationRequested();
            if (await UpdatePageThumbnailAsync(page, token))
            {
                page.IsThumbnailDirty = false;
            }
        }
    }

    /// <summary>
    /// Step 4: 先頭50ページのうち、Step 2の対象外となった未生成サムネイルを現在地からの距離優先順で生成します。
    /// </summary>
    public async Task GenerateRemainingPreloadThumbnailsAsync(int currentIndex, int maxPageCount, CancellationToken token)
    {
        var targets = GetRemainingPreloadTargetPages(currentIndex, maxPageCount);
        foreach (var page in targets)
        {
            token.ThrowIfCancellationRequested();
            if (!IsDetailViewActive) return;

            if (await UpdatePageThumbnailAsync(page, token))
            {
                page.IsThumbnailDirty = false;
            }
        }
    }

    /// <summary>
    /// 詳細エディタ表示時における 4 段階優先順位パイプラインを実行します。
    /// 1. 現在表示中ページの高解像度背景（Step 1）
    /// 2. 前後10ページのサムネイル（Step 2）
    /// 3. 前後ページの高解像度背景（Step 3）
    /// 4. 先頭50ページのサムネイル未生成分（Step 4）
    /// </summary>
    public async Task RunDetailViewPipelineAsync(int currentIndex, CancellationTokenSource cts, int debounceMs = 0)
    {
        var token = cts.Token;
        try
        {
            if (debounceMs > 0)
            {
                await Task.Delay(debounceMs, token);
            }

            token.ThrowIfCancellationRequested();
            if (!IsDetailViewActive || DetailEditor == null || Document.Pages.Count == 0) return;

            // Step 1: 現在表示中ページの高解像度背景
            await DetailEditor.RenderPrimaryPagesAsync(token);

            token.ThrowIfCancellationRequested();
            if (!IsDetailViewActive) return;

            // Step 2: 前後10ページのサムネイル
            await GenerateWindowThumbnailsAsync(currentIndex, DetailViewThumbnailWindowRadius, token);

            token.ThrowIfCancellationRequested();
            if (!IsDetailViewActive || DetailEditor == null) return;

            // Step 3: 前後ページの高解像度背景
            await DetailEditor.RenderSecondaryNeighborPagesAsync(token);

            token.ThrowIfCancellationRequested();
            if (!IsDetailViewActive) return;

            // Step 4: 先頭50ページの未生成サムネイル
            await GenerateRemainingPreloadThumbnailsAsync(currentIndex, InitialPreloadThumbnailPageCount, token);
        }
        catch (OperationCanceledException)
        {
            // 中断時はその時点で静かに終了
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DetailViewPipeline error: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_thumbnailCts, cts))
            {
                _thumbnailTask = null;
            }
        }
    }

    /// <summary>
    /// 詳細ビューの 4 段階優先レンダリングパイプラインをスケジュールします。
    /// 実行中のパイプラインがあれば即座にキャンセルして新しいタスクを開始します。
    /// </summary>
    public Task ScheduleDetailViewPipelineAsync(int debounceMs = 0)
    {
        if (!IsDetailViewActive || Document.Pages.Count == 0)
        {
            return Task.CompletedTask;
        }

        var oldCts = _thumbnailCts;
        try
        {
            oldCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 既に破棄されている場合は無視
        }

        var newCts = new CancellationTokenSource();
        _thumbnailCts = newCts;

        int currentIdx = DetailEditor?.CurrentPageIndex ?? 0;
        var task = RunDetailViewPipelineAsync(currentIdx, newCts, debounceMs);
        _thumbnailTask = task;
        return task;
    }

    /// <summary>
    /// ドキュメント初期読み込み時に、詳細ビューの 4 段階優先パイプラインをバックグラウンドで開始します。
    /// </summary>
    public Task ScheduleInitialThumbnailsAsync(int debounceMs = 250)
    {
        return ScheduleDetailViewPipelineAsync(debounceMs);
    }

    /// <summary>
    /// 詳細エディタ表示中に、詳細ビューの 4 段階優先パイプラインをバックグラウンドで開始します。
    /// </summary>
    public Task ScheduleDetailViewThumbnailsAsync(int debounceMs = 250)
    {
        return ScheduleDetailViewPipelineAsync(debounceMs);
    }

    [RelayCommand]
    public void Undo()
    {
        if (!CurrentUndoRedoService.CanUndo) return;

        var command = CurrentUndoRedoService.PeekUndo();
        CurrentUndoRedoService.Undo();

        if (command is IInkUndoableCommand inkCmd)
        {
            HandleInkUndoRedoPostAction(inkCmd, isUndo: true);
            return;
        }

        HandlePageUndoRedoPostAction();
        StatusMessage = "操作を取り消しました。";
    }

    [RelayCommand]
    public void Redo()
    {
        if (!CurrentUndoRedoService.CanRedo) return;

        var command = CurrentUndoRedoService.PeekRedo();
        CurrentUndoRedoService.Redo();

        if (command is IInkUndoableCommand inkCmd)
        {
            HandleInkUndoRedoPostAction(inkCmd, isUndo: false);
            return;
        }

        HandlePageUndoRedoPostAction();
        StatusMessage = "操作をやり直しました。";
    }

    private void HandleInkUndoRedoPostAction(IInkUndoableCommand inkCmd, bool isUndo)
    {
        DetailEditor?.NotifyInkExternallyModified(inkCmd.TargetPage);

        if (Document.Pages.Contains(inkCmd.TargetPage))
        {
            if (IsDetailViewActive && DetailEditor != null && !DetailEditor.IsPageCurrentlyVisible(inkCmd.TargetPage))
            {
                DetailEditor.ScrollToPage(inkCmd.TargetPage);
            }

            _ = RefreshSinglePageThumbnailSafeAsync(inkCmd.TargetPage);
        }

        StatusMessage = isUndo
            ? $"操作を取り消しました（{inkCmd.Description}）。"
            : $"操作をやり直しました（{inkCmd.Description}）。";
    }

    private void HandlePageUndoRedoPostAction()
    {
        if (!IsDetailViewActive)
        {
            MarkDetailEditorDirty();
            _ = EnsureThumbnailsGeneratedAsync();
        }
        else
        {
            DetailEditor?.InitializeDocument(Document);
            DetailEditor?.OnPageDimensionsChanged();
            _ = DetailEditor?.ScheduleDynamicRender(immediate: true);
        }
    }

    private async Task RefreshSinglePageThumbnailSafeAsync(PdfPageModel page)
    {
        try
        {
            if (await UpdatePageThumbnailAsync(page))
            {
                page.IsThumbnailDirty = false;
            }
        }
        catch (Exception)
        {
            // バックグラウンドサムネイル更新失敗時はグリッド再表示時の通常再生成に委ねる
        }
    }

    /// <summary>
    /// 単一ページのサムネイル画像をレンダリングし、手書きストロークが存在する場合は合成して設定します。
    /// </summary>
    private async Task<bool> UpdatePageThumbnailAsync(PdfPageModel page, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return false;

        BitmapSource? baseBitmap;
        if (string.IsNullOrEmpty(page.SourceFilePath))
        {
            baseBitmap = _pdfRenderer.CreateBlankPageBitmap(
                ThumbnailRenderWidth,
                ThumbnailRenderHeight,
                page.Rotation);
        }
        else
        {
            baseBitmap = await _pdfRenderer.RenderPageAsync(
                page.SourceFilePath,
                page.OriginalPageIndex,
                ThumbnailRenderWidth,
                ThumbnailRenderHeight,
                page.RenderRotation,
                cancellationToken,
                RenderPriority.Low,
                page.SourcePassword);
        }

        if (cancellationToken.IsCancellationRequested || baseBitmap == null) return false;

        if (page.InkStrokes.Count > 0)
        {
            page.Thumbnail = _pdfRenderer.CompositeStrokes(
                baseBitmap,
                page.InkStrokes,
                page.DisplayWidth,
                page.DisplayHeight);
        }
        else
        {
            page.Thumbnail = baseBitmap;
        }

        return true;
    }

    /// <summary>
    /// 印刷コマンドが実行可能かどうかを取得します。
    /// </summary>
    public bool CanExecutePrint => Document.Pages.Count > 0 && !IsPrintDialogVisible;

    /// <summary>
    /// 印刷確認ダイアログ（インアプリオーバーレイ）を表示します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecutePrint))]
    public void ShowPrintDialog()
    {
        if (Document.Pages.Count == 0) return;

        int currentIdx = DetailEditor != null ? DetailEditor.CurrentPageIndex : 0;
        if (currentIdx < 0 || currentIdx >= Document.Pages.Count)
        {
            currentIdx = 0;
        }

        string docTitle = ActiveSession?.Document?.FileName ?? Document.FileName;
        var pageDimensions = Document.Pages.Select(p => (p.DisplayWidth, p.DisplayHeight)).ToList();
        PrintViewModel = new PrintViewModel(
            _printService,
            _persistentPrintSettings,
            Document.Pages.Count,
            currentIdx,
            (idx, w, h, ct) => RenderPageWithInkAsync(idx, w, h, ct),
            (idx, w, h, ct) => RenderPageWithInkAsync(idx, w, h, ct),
            pageDimensions,
            docTitle,
            BuildPrintPageSources);

        PrintViewModel.RequestClose += OnPrintDialogRequestClose;
        PrintViewModel.SpoolRequested += OnPrintSpoolRequested;
        IsPrintDialogVisible = true;
    }

    /// <summary>
    /// 印刷確認ダイアログを閉じます。
    /// </summary>
    [RelayCommand]
    public void ClosePrintDialog()
    {
        PrintViewModel?.CancelCommand.Execute(null);
    }

    /// <summary>
    /// 印刷ダイアログからの終了通知を処理します。
    /// </summary>
    private void OnPrintDialogRequestClose(bool printed)
    {
        IsPrintDialogVisible = false;
        if (PrintViewModel != null)
        {
            PrintViewModel.RequestClose -= OnPrintDialogRequestClose;
            PrintViewModel.SpoolRequested -= OnPrintSpoolRequested;
            PrintViewModel.Cleanup();
            PrintViewModel = null;
        }
    }

    /// <summary>
    /// 画像書き出しコマンドが実行可能かどうかを取得します。
    /// </summary>
    public bool CanExportImages => Document.Pages.Count > 0 && !IsExportImagesDialogVisible;

    /// <summary>
    /// 画像書き出しダイアログ（インアプリオーバーレイ）を表示します。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExportImages))]
    public void ShowExportImagesDialog()
    {
        if (Document.Pages.Count == 0) return;

        int currentIdx = DetailEditor != null ? DetailEditor.CurrentPageIndex : 0;
        if (currentIdx < 0 || currentIdx >= Document.Pages.Count)
        {
            currentIdx = 0;
        }

        string docTitle = ActiveSession?.Document?.FileName ?? Document.FileName;
        ExportImagesViewModel = new ExportImagesViewModel(
            _imageExportService,
            _persistentImageExportSettings,
            Document.Pages.Count,
            currentIdx,
            (idx, w, h, ct) => RenderPageWithInkAsync(idx, w, h, ct),
            (idx, w, h, ct) => RenderPageWithInkAsync(idx, w, h, ct),
            idx => (Document.Pages[idx].DisplayWidth, Document.Pages[idx].DisplayHeight),
            docTitle);

        ExportImagesViewModel.RequestClose += OnExportImagesDialogRequestClose;
        IsExportImagesDialogVisible = true;
    }

    /// <summary>
    /// 画像書き出しダイアログを閉じます。
    /// </summary>
    [RelayCommand]
    public void CloseExportImagesDialog()
    {
        ExportImagesViewModel?.CancelCommand.Execute(null);
    }

    /// <summary>
    /// 画像書き出しダイアログからの終了通知を処理します。
    /// </summary>
    private void OnExportImagesDialogRequestClose(bool success, int count, string? path)
    {
        IsExportImagesDialogVisible = false;
        if (ExportImagesViewModel != null)
        {
            ExportImagesViewModel.RequestClose -= OnExportImagesDialogRequestClose;
            ExportImagesViewModel.Cleanup();
            ExportImagesViewModel = null;
        }

        if (success && !string.IsNullOrEmpty(path))
        {
            StatusMessage = $"{count} 件の画像を書き出しました: {path}";
        }
    }

    /// <summary>
    /// 現在のドキュメント全ページから印刷用の不変スナップショット一覧を生成します。
    /// </summary>
    private IReadOnlyList<PrintPageSource> BuildPrintPageSources()
        => Document.Pages.Select(PrintPageSource.FromPageModel).ToList();

    /// <summary>
    /// 印刷プレビュー画面からのバックグラウンドスプール要求を処理します。
    /// </summary>
    private void OnPrintSpoolRequested(object? sender, PrintSpoolEventArgs e)
    {
        var job = e.IsStreamingJob
            ? new PrintSpoolJob(e.JobName, e.Settings, e.Sheets!, e.PageSources!)
            : new PrintSpoolJob(e.JobName, e.Settings, e.PreparedSheets);
        _printQueueService.Enqueue(job);
    }

    /// <summary>
    /// バックグラウンド印刷ジョブのシート送信進捗通知を処理し、ステータス表示を更新します。
    /// </summary>
    private void OnPrintJobProgressChanged(PrintSpoolJob job, int currentSheet, int totalSheets)
    {
        RunOnUi(() =>
        {
            int count = _printQueueService.ActiveJobCount;
            if (count == 0) return;

            string text = count <= 1
                ? $"プリンターへ送信中... ({currentSheet} / {totalSheets})"
                : $"プリンターへ送信中... ({currentSheet} / {totalSheets}・残り {count} 件)";
            StatusMessage = text;
            PrintWaitTaskStatusText = text;
        });
    }

    /// <summary>
    /// バックグラウンド印刷キューの残ジョブ数変更通知を処理します。
    /// </summary>
    private void OnPrintQueueCountChanged(int count)
    {
        RunOnUi(() =>
        {
            if (count > 0)
            {
                string text = count == 1 ? "プリンターへ送信中..." : $"プリンターへ送信中... (残り {count} 件)";
                StatusMessage = text;
                PrintWaitTaskStatusText = text;
            }
            else if (IsPrintWaitDialogVisible)
            {
                // 残数0通知受信時における待機ダイアログ閉塞・終了要求の二重セーフティ
                IsPrintWaitDialogVisible = false;
                RequestCloseWindow?.Invoke();
            }
        });
    }

    /// <summary>
    /// バックグラウンド印刷ジョブの完了通知を処理します。
    /// </summary>
    private void OnPrintJobCompleted(PrintSpoolJob job, bool success, string? errorMessage)
    {
        RunOnUi(() =>
        {
            if (!success)
            {
                ShowErrorDialog("印刷エラー", $"プリンターへの印刷データ送信中にエラーが発生しました:\n{errorMessage ?? "不明なエラー"}", "印刷に失敗しました。");
            }
            else if (_printQueueService.ActiveJobCount == 0)
            {
                StatusMessage = "印刷データを送信しました";
                ScheduleStatusMessageReset(3000);
            }

            if (IsPrintWaitDialogVisible && _printQueueService.ActiveJobCount == 0)
            {
                IsPrintWaitDialogVisible = false;
                RequestCloseWindow?.Invoke();
            }
        });
    }

    /// <summary>
    /// 指定ミリ秒後にステータスバーの送信完了メッセージを自動クリアします。
    /// </summary>
    private void ScheduleStatusMessageReset(int delayMs)
    {
        _statusResetCts?.Cancel();
        _statusResetCts?.Dispose();
        _statusResetCts = new CancellationTokenSource();
        var ct = _statusResetCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, ct);
                if (!ct.IsCancellationRequested)
                {
                    RunOnUi(() =>
                    {
                        if (StatusMessage == "印刷データを送信しました")
                        {
                            StatusMessage = string.Empty;
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, ct);
    }

    /// <summary>
    /// 印刷タスク待機ダイアログを表示します。
    /// </summary>
    public void ShowPrintWaitDialog()
    {
        int count = _printQueueService.ActiveJobCount;
        PrintWaitTaskStatusText = count <= 1 ? "プリンターへ送信中..." : $"プリンターへ送信中... (残り {count} 件)";
        IsPrintWaitDialogVisible = true;
    }

    /// <summary>
    /// 印刷タスク待機ダイアログを閉じ、アプリ終了をキャンセルして通常画面へ復帰します。
    /// </summary>
    [RelayCommand]
    public void CancelPrintWait()
    {
        IsPrintWaitDialogVisible = false;
    }

    /// <summary>
    /// UI スレッド連携デリゲート（単体テスト等での即時実行オーバーライド用）
    /// </summary>
    internal Action<Action>? UiDispatcherOverride { get; set; }

    /// <summary>
    /// UI スレッド上で安全にアクションを実行します。
    /// </summary>
    private void RunOnUi(Action action)
    {
        if (UiDispatcherOverride != null)
        {
            UiDispatcherOverride(action);
            return;
        }

        var app = Application.Current;
        if (app == null || app.Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            app.Dispatcher.InvokeAsync(action);
        }
    }

    /// <summary>
    /// 手書きストロークを合成した指定サイズのページビットマップを生成します。
    /// </summary>
    private async Task<BitmapSource?> RenderPageWithInkAsync(
        int pageIndex,
        int width,
        int height,
        CancellationToken ct)
    {
        if (pageIndex < 0 || pageIndex >= Document.Pages.Count) return null;
        var page = Document.Pages[pageIndex];

        BitmapSource? baseBitmap;
        if (string.IsNullOrEmpty(page.SourceFilePath))
        {
            baseBitmap = _pdfRenderer.CreateBlankPageBitmap(width, height, page.Rotation);
        }
        else
        {
            baseBitmap = await _pdfRenderer.RenderPageAsync(
                page.SourceFilePath,
                page.OriginalPageIndex,
                width,
                height,
                page.RenderRotation,
                ct,
                RenderPriority.Normal,
                page.SourcePassword);
        }

        if (baseBitmap != null && page.InkStrokes.Count > 0)
        {
            return _pdfRenderer.CompositeStrokes(baseBitmap, page.InkStrokes, page.DisplayWidth, page.DisplayHeight);
        }

        return baseBitmap;
    }

    /// <summary>
    /// バージョン情報（About画面）を表示するための外部デリゲート（単体テスト・差し替え用）。
    /// </summary>
    public Action? ShowAboutDialogAction { get; set; }

    /// <summary>
    /// アプリケーションのバージョン情報ダイアログ（インアプリ・オーバーレイ）を表示します。
    /// </summary>
    [RelayCommand]
    public void ShowAbout()
    {
        if (ShowAboutDialogAction != null)
        {
            ShowAboutDialogAction();
            return;
        }

        IsAboutDialogVisible = true;
    }

    /// <summary>
    /// アプリケーションのバージョン情報ダイアログ（インアプリ・オーバーレイ）を閉じます。
    /// </summary>
    [RelayCommand]
    public void CloseAbout()
    {
        IsAboutDialogVisible = false;
    }

    /// <summary>
    /// エラー・警告ダイアログ表示の外部デリゲート（単体テスト・検証用）。(title, message)
    /// </summary>
    public Action<string, string>? ShowErrorPrompt { get; set; }

    /// <summary>
    /// エラーまたは警告ダイアログ（インアプリ・オーバーレイ）を表示し、必要に応じてステータスバーを更新します。
    /// </summary>
    /// <param name="title">ダイアログのタイトル</param>
    /// <param name="message">ダイアログのメッセージ詳細</param>
    /// <param name="statusSummary">ステータスバーに表示する簡潔な失敗文言（省略時は変更なし）</param>
    public void ShowErrorDialog(string title, string message, string? statusSummary = null)
    {
        if (statusSummary != null)
        {
            StatusMessage = statusSummary;
        }

        ErrorDialogTitle = title;
        ErrorDialogMessage = message;
        IsErrorDialogVisible = true;

        ShowErrorPrompt?.Invoke(title, message);
    }

    /// <summary>
    /// エラー・警告ダイアログ（インアプリ・オーバーレイ）を閉じます。
    /// </summary>
    [RelayCommand]
    public void CloseErrorDialog()
    {
        IsErrorDialogVisible = false;
    }
}

