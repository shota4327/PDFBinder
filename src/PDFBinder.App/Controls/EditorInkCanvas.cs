using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Input.StylusPlugIns;
using System.Windows.Media;
using PDFBinder.App.Helpers;
using PDFBinder.App.ViewModels;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;

namespace PDFBinder.App.Controls;

/// <summary>
/// 詳細エディタで使用する描画ツールの種類
/// </summary>
public enum EditorToolMode
{
    /// <summary>選択・移動ツール</summary>
    Select,
    /// <summary>通常ペン</summary>
    Pen,
    /// <summary>蛍光ペン（半透明）</summary>
    Highlighter,
    /// <summary>ストローク消しゴム（一筆消し）</summary>
    EraserStroke,
    /// <summary>部分消しゴム（ピクセル消し）</summary>
    EraserPoint,
    /// <summary>直線ツール</summary>
    StraightLine,
    /// <summary>手のひらツール（パン）</summary>
    Hand,
    /// <summary>テキスト選択ツール</summary>
    TextSelect
}

/// <summary>
/// 直線ツールおよび各種描画モードの切り替えに対応したカスタムInkCanvas
/// </summary>
public class EditorInkCanvas : InkCanvas
{
    public static readonly DependencyProperty PageItemProperty = DependencyProperty.Register(
        nameof(PageItem),
        typeof(DetailPageItemViewModel),
        typeof(EditorInkCanvas),
        new PropertyMetadata(null, OnPageItemChanged));

    /// <summary>バインドされている個別ページのViewModel</summary>
    public DetailPageItemViewModel? PageItem
    {
        get => (DetailPageItemViewModel?)GetValue(PageItemProperty);
        set => SetValue(PageItemProperty, value);
    }

    private static void OnPageItemChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            if (e.OldValue is DetailPageItemViewModel oldItem)
            {
                oldItem.Page.InkStrokes.StrokesChanged -= canvas.OnMasterStrokesChanged;
            }
            canvas.CancelPendingHistorySessions();
            if (e.NewValue is DetailPageItemViewModel newItem && canvas.IsLoaded)
            {
                newItem.Page.InkStrokes.StrokesChanged -= canvas.OnMasterStrokesChanged;
                newItem.Page.InkStrokes.StrokesChanged += canvas.OnMasterStrokesChanged;
            }
            canvas.SyncStrokesWithCurrentMode();
            canvas.ApplyDrawingAttributes();
            canvas.UpdateCursor();
        }
    }

    public static readonly DependencyProperty ToolModeProperty = DependencyProperty.Register(
        nameof(ToolMode),
        typeof(EditorToolMode),
        typeof(EditorInkCanvas),
        new PropertyMetadata(EditorToolMode.Pen, OnToolModeChanged));

    /// <summary>現在のツールモード</summary>
    public EditorToolMode ToolMode
    {
        get => (EditorToolMode)GetValue(ToolModeProperty);
        set => SetValue(ToolModeProperty, value);
    }

    public static readonly DependencyProperty IsStraightLineProperty = DependencyProperty.Register(
        nameof(IsStraightLine),
        typeof(bool),
        typeof(EditorInkCanvas),
        new PropertyMetadata(false, OnIsStraightLineChanged));

    /// <summary>直線描画モードが有効かどうか</summary>
    public bool IsStraightLine
    {
        get => (bool)GetValue(IsStraightLineProperty);
        set => SetValue(IsStraightLineProperty, value);
    }

    public static readonly DependencyProperty IsPenPressureEnabledProperty = DependencyProperty.Register(
        nameof(IsPenPressureEnabled),
        typeof(bool),
        typeof(EditorInkCanvas),
        new PropertyMetadata(false, OnIsPenPressureEnabledChanged));

    /// <summary>筆圧感知モードが有効かどうか</summary>
    public bool IsPenPressureEnabled
    {
        get => (bool)GetValue(IsPenPressureEnabledProperty);
        set => SetValue(IsPenPressureEnabledProperty, value);
    }

    public static readonly DependencyProperty DrawingColorProperty = DependencyProperty.Register(
        nameof(DrawingColor),
        typeof(Color),
        typeof(EditorInkCanvas),
        new PropertyMetadata(Colors.Black, OnDrawingColorChanged));

    /// <summary>ペンの描画色</summary>
    public Color DrawingColor
    {
        get => (Color)GetValue(DrawingColorProperty);
        set => SetValue(DrawingColorProperty, value);
    }

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness),
        typeof(double),
        typeof(EditorInkCanvas),
        new PropertyMetadata(1.0, OnStrokeThicknessChanged));

    /// <summary>ペンの描画太さ</summary>
    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    public static readonly DependencyProperty ZoomProperty = DependencyProperty.Register(
        nameof(Zoom),
        typeof(double),
        typeof(EditorInkCanvas),
        new PropertyMetadata(1.0, OnZoomChanged));

    /// <summary>キャンバスのズーム表示倍率</summary>
    public double Zoom
    {
        get => (double)GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, value);
    }

    private static void OnZoomChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            canvas.UpdateCursor();
        }
    }

    /// <summary>
    /// 現在直線描画モードがアクティブであるか（直線ツール選択時、またはペン/蛍光ペン選択中に直線トグルが有効な場合）
    /// </summary>
    public bool IsStraightLineActive =>
        ToolMode == EditorToolMode.StraightLine ||
        (IsStraightLine && (ToolMode == EditorToolMode.Pen || ToolMode == EditorToolMode.Highlighter));

    /// <summary>
    /// 現在筆圧感知がアクティブであるか（ペンツール選択中かつ直線モードが無効、筆圧が有効な場合）
    /// </summary>
    public bool IsPenPressureActive =>
        IsPenPressureEnabled && ToolMode == EditorToolMode.Pen && !IsStraightLine;

    private Point? _lineStartPoint;
    private Point? _rawLineEndPoint;
    private Point? _currentLinePoint;
    private bool _isDrawingLine;
    private Window? _lineDrawingKeyHostWindow;
    private Pen? _cachedLinePreviewPen;
    private Color _cachedLinePreviewColor;
    private double _cachedLinePreviewWidth;

    // 手のひら（パン）用
    private Point? _panStartPoint;
    private ScrollViewer? _parentScrollViewer;

    /// <summary>スタイラス離脱後のパーム抑制クールダウン時間（ミリ秒）</summary>
    internal const int StylusSuppressionCooldownMs = 150;

    /// <summary>1本指スクロール（パン）開始と判定する移動距離閾値（タッチスロップ）</summary>
    internal const double TouchSlopThreshold = 8.0;

    // スタイラスペン状態およびパームリジェクション管理
    private bool _isStylusTouching;
    private bool _isStylusInRange;
    private DateTime _lastStylusActivityTime = DateTime.MinValue;

    // マルチタッチ（パン・ピンチズーム）管理
    private readonly Dictionary<int, Point> _activeTouchPoints = new();
    private readonly Dictionary<int, Point> _touchStartPoints = new();
    private readonly HashSet<TouchDevice> _capturedTouchDevices = new();
    private bool _isPanningStarted;
    private double? _initialPinchDistance;
    private Point? _lastPinchCenter;

    /// <summary>現在のDynamicRendererを取得します（テスト・検証用）。</summary>
    public DynamicRenderer? CurrentDynamicRenderer => DynamicRenderer;

    public static readonly DependencyProperty IsTouchInteractingProperty = DependencyProperty.Register(
        nameof(IsTouchInteracting),
        typeof(bool),
        typeof(EditorInkCanvas),
        new PropertyMetadata(false, OnIsTouchInteractingChanged));

    /// <summary>ビューポート全域でのタッチ操作中であるか</summary>
    public bool IsTouchInteracting
    {
        get => (bool)GetValue(IsTouchInteractingProperty);
        set => SetValue(IsTouchInteractingProperty, value);
    }

    private static void OnIsTouchInteractingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            canvas.UpdateEditingMode();
        }
    }

    public EditorInkCanvas()
    {
        UseCustomCursor = true;
        DynamicRenderer = new PenOnlyDynamicRenderer();
        UpdateEditingMode();
        AddHandler(FrameworkElement.RequestBringIntoViewEvent, new RequestBringIntoViewEventHandler((_, e) => e.Handled = true), true);
        Strokes.StrokesChanged += OnCanvasStrokesChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private DetailEditorViewModel? _subscribedViewModel;
    private List<Stroke>? _eraseBeforeStrokes;
    private EditorToolMode? _erasingToolMode;
    private List<(Stroke Stroke, StylusPointCollection Points, DrawingAttributes Attributes)>? _selectionEditBeforeSnapshots;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _parentScrollViewer = null;
        SubscribeExternalInkModified();
        if (PageItem != null)
        {
            PageItem.Page.InkStrokes.StrokesChanged -= OnMasterStrokesChanged;
            PageItem.Page.InkStrokes.StrokesChanged += OnMasterStrokesChanged;
            if (IsEraserOrSelectMode(ToolMode) || PageItem.Page.InkStrokes.Count > 0)
            {
                SyncStrokesWithCurrentMode();
            }
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (PageItem != null)
        {
            PageItem.Page.InkStrokes.StrokesChanged -= OnMasterStrokesChanged;
        }
        UnsubscribeExternalInkModified();
        CancelPendingHistorySessions();
        DetachLineDrawingKeyHandlers();
        _parentScrollViewer = null;
        _isDrawingLine = false;
        _lineStartPoint = null;
        _rawLineEndPoint = null;
        _currentLinePoint = null;
        _panStartPoint = null;
    }

    private static void OnToolModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            canvas.CommitEraseSession();
            canvas._selectionEditBeforeSnapshots = null;
            canvas.UpdateEditingMode();
            canvas.SyncStrokesWithCurrentMode();
        }
    }

    private static void OnIsStraightLineChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            canvas.UpdateEditingMode();
        }
    }

    private static void OnDrawingColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            canvas.ApplyDrawingAttributes();
            canvas.UpdateCursor();
        }
    }

    private static void OnStrokeThicknessChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            canvas.ApplyDrawingAttributes();
            canvas.UpdateCursor();
        }
    }

    private static void OnIsPenPressureEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EditorInkCanvas canvas)
        {
            canvas.ApplyDrawingAttributes();
        }
    }

    /// <summary>
    /// 現在のToolModeに合わせてInkCanvasのEditingModeやカーソルを更新します。
    /// </summary>
    public void UpdateEditingMode()
    {
        if (_activeTouchPoints.Count > 0 || IsTouchInteracting)
        {
            EditingMode = InkCanvasEditingMode.None;
            return;
        }

        UseCustomCursor = ToolMode != EditorToolMode.EraserStroke;

        switch (ToolMode)
        {
            case EditorToolMode.Select:
                EditingMode = InkCanvasEditingMode.Select;
                Cursor = Cursors.Arrow;
                break;
            case EditorToolMode.Pen:
                DefaultDrawingAttributes.IsHighlighter = false;
                ApplyDrawingOrStraightLineMode();
                break;
            case EditorToolMode.Highlighter:
                DefaultDrawingAttributes.IsHighlighter = false;
                ApplyDrawingOrStraightLineMode();
                break;
            case EditorToolMode.EraserStroke:
                EditingMode = InkCanvasEditingMode.EraseByStroke;
                Cursor = PenCursorHelper.GetStrokeEraserCursor();
                break;
            case EditorToolMode.EraserPoint:
                EditingMode = InkCanvasEditingMode.EraseByPoint;
                Cursor = PenCursorHelper.GetCursor(ToolMode, DrawingColor, StrokeThickness, Zoom) ?? Cursors.Cross;
                break;
            case EditorToolMode.StraightLine:
                EditingMode = InkCanvasEditingMode.None;
                double lineThickness = StrokeThickness * GetStrokeScale();
                Cursor = PenCursorHelper.GetCursor(ToolMode, DrawingColor, lineThickness, Zoom, isStraightLine: true) ?? Cursors.Pen;
                break;
            case EditorToolMode.Hand:
                EditingMode = InkCanvasEditingMode.None;
                Cursor = Cursors.Hand;
                break;
            case EditorToolMode.TextSelect:
                EditingMode = InkCanvasEditingMode.None;
                Cursor = Cursors.IBeam;
                break;
        }

        ApplyDrawingAttributes();
    }

    /// <summary>
    /// ページの寸法および種別に応じたストロークスケーリング係数を取得します。
    /// PDFファイルでは常に 1.0 を維持し、画像ファイルの場合にのみ基準A4短辺（595pt）比率で適正化します。
    /// </summary>
    public double GetStrokeScale()
    {
        if (PageItem?.Page == null || !PageItem.Page.IsImage) return 1.0;
        const double baseDimension = 595.0; // A4標準短辺（pt）
        double minPageDim = Math.Min(PageItem.Page.Width, PageItem.Page.Height);
        if (minPageDim <= baseDimension) return 1.0;
        return minPageDim / baseDimension;
    }

    /// <summary>
    /// 現在の描画色、太さ、およびツールに応じた描画属性と消しゴム形状を設定します。
    /// 蛍光ペン時は IsHighlighter = false とし、半透明色（アルファ値 120）を設定して時系列の重なり順と重ね塗りを実現します。
    /// </summary>
    public void ApplyDrawingAttributes()
    {
        var isHighlighter = ToolMode == EditorToolMode.Highlighter;
        var color = isHighlighter
            ? Color.FromArgb(120, DrawingColor.R, DrawingColor.G, DrawingColor.B)
            : DrawingColor;

        double effectiveThickness = StrokeThickness * GetStrokeScale();

        var attr = new DrawingAttributes
        {
            Color = color,
            Width = effectiveThickness,
            Height = effectiveThickness,
            FitToCurve = true,
            IsHighlighter = false,
            IgnorePressure = !IsPenPressureActive
        };

        DefaultDrawingAttributes = attr;
        _cachedLinePreviewPen = null;

        if (ToolMode == EditorToolMode.EraserPoint)
        {
            EraserShape = new EllipseStylusShape(effectiveThickness, effectiveThickness);
        }
    }

    /// <summary>
    /// ペンまたは蛍光ペンにおいて、直線トグル状態に応じたEditingModeとCursorを設定します。
    /// </summary>
    private void ApplyDrawingOrStraightLineMode()
    {
        EditingMode = IsStraightLine ? InkCanvasEditingMode.None : InkCanvasEditingMode.Ink;
        double effectiveThickness = StrokeThickness * GetStrokeScale();
        Cursor = PenCursorHelper.GetCursor(ToolMode, DrawingColor, effectiveThickness, Zoom, IsStraightLine) ?? Cursors.Pen;
    }

    /// <summary>
    /// 現在のツール、太さ、色、ズーム倍率に基づいてカーソルを更新します。
    /// </summary>
    public void UpdateCursor()
    {
        if (PenCursorHelper.IsCircleCursorTool(ToolMode, IsStraightLineActive))
        {
            double effectiveThickness = StrokeThickness * GetStrokeScale();
            if (ToolMode == EditorToolMode.EraserPoint)
            {
                Cursor = PenCursorHelper.GetCursor(ToolMode, DrawingColor, effectiveThickness, Zoom) ?? Cursors.Cross;
            }
            else
            {
                Cursor = PenCursorHelper.GetCursor(ToolMode, DrawingColor, effectiveThickness, Zoom, IsStraightLineActive) ?? Cursors.Pen;
            }
        }
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        if (IsTouchPromotedMouseEvent(e))
        {
            e.Handled = true;
            return;
        }

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            if (ToolMode is EditorToolMode.EraserStroke or EditorToolMode.EraserPoint)
            {
                BeginEraseSession();
            }

            if (IsStraightLineActive)
            {
                var startPos = e.GetPosition(this);
                _lineStartPoint = startPos;
                _rawLineEndPoint = startPos;
                _currentLinePoint = startPos;
                _isDrawingLine = true;
                AttachLineDrawingKeyHandlers();
                CaptureMouse();
                e.Handled = true;
                return;
            }

            if (ToolMode == EditorToolMode.Hand)
            {
                _parentScrollViewer ??= FindParentScrollViewer(this);
                if (_parentScrollViewer != null)
                {
                    StartMousePan(e.GetPosition(_parentScrollViewer));
                    CaptureMouse();
                    e.Handled = true;
                    return;
                }
            }
        }

        base.OnPreviewMouseDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        if (IsTouchPromotedMouseEvent(e))
        {
            e.Handled = true;
            return;
        }

        if (_isDrawingLine && _lineStartPoint.HasValue)
        {
            _rawLineEndPoint = e.GetPosition(this);
            UpdateCurrentLinePoint(IsShiftKeyPressed());
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (ToolMode == EditorToolMode.Hand && _panStartPoint.HasValue && _parentScrollViewer != null)
        {
            ProcessMousePan(e.GetPosition(_parentScrollViewer));
            e.Handled = true;
            return;
        }

        base.OnPreviewMouseMove(e);
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        if (IsTouchPromotedMouseEvent(e))
        {
            e.Handled = true;
            return;
        }

        if (_isDrawingLine && _lineStartPoint.HasValue && _currentLinePoint.HasValue)
        {
            var start = _lineStartPoint.Value;
            var end = _rawLineEndPoint.HasValue
                ? ResolveLineEndPoint(start, _rawLineEndPoint.Value, IsShiftKeyPressed())
                : _currentLinePoint.Value;
            _isDrawingLine = false;
            _lineStartPoint = null;
            _rawLineEndPoint = null;
            _currentLinePoint = null;
            DetachLineDrawingKeyHandlers();

            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }

            CommitStraightLine(start, end);

            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (ToolMode == EditorToolMode.Hand)
        {
            EndMousePan();
            e.Handled = true;
            return;
        }

        base.OnPreviewMouseUp(e);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        CommitEraseSession();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        if (ToolMode == EditorToolMode.Hand)
        {
            EndMousePan();
        }

        if (_isDrawingLine)
        {
            _isDrawingLine = false;
            _lineStartPoint = null;
            _rawLineEndPoint = null;
            _currentLinePoint = null;
            DetachLineDrawingKeyHandlers();
            InvalidateVisual();
        }

        base.OnLostMouseCapture(e);
        CommitEraseSession();
    }

    /// <summary>
    /// 現在 Shift キーが押下されているか判定します（テスト用オーバーライド対応）。
    /// </summary>
    private bool IsShiftKeyPressed() =>
        IsShiftKeyPressedOverrideForTesting?.Invoke() ?? (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

    /// <summary>
    /// Shift キー状態に応じて直線終点座標（スナップ有無）を解決します。
    /// </summary>
    private static Point ResolveLineEndPoint(Point start, Point rawEnd, bool isShiftPressed) =>
        isShiftPressed ? StraightLineSnapHelper.SnapTo45Degrees(start, rawEnd) : rawEnd;

    /// <summary>
    /// 生終点座標と Shift キー状態をもとにプレビュー用終点座標を更新します。
    /// </summary>
    private void UpdateCurrentLinePoint(bool isShiftPressed)
    {
        if (!_lineStartPoint.HasValue || !_rawLineEndPoint.HasValue) return;
        _currentLinePoint = ResolveLineEndPoint(_lineStartPoint.Value, _rawLineEndPoint.Value, isShiftPressed);
    }

    /// <summary>
    /// 直線描画中の Shift キー切り替えを検知するため、親ウィンドウのキーボードイベントを購読します。
    /// </summary>
    private void AttachLineDrawingKeyHandlers()
    {
        DetachLineDrawingKeyHandlers();
        var hostWindow = Window.GetWindow(this);
        if (hostWindow == null) return;

        hostWindow.PreviewKeyDown += OnLineDrawingWindowPreviewKeyDown;
        hostWindow.PreviewKeyUp += OnLineDrawingWindowPreviewKeyUp;
        _lineDrawingKeyHostWindow = hostWindow;
    }

    /// <summary>
    /// 親ウィンドウへのキーボードイベント購読を解除します。
    /// </summary>
    private void DetachLineDrawingKeyHandlers()
    {
        if (_lineDrawingKeyHostWindow == null) return;

        _lineDrawingKeyHostWindow.PreviewKeyDown -= OnLineDrawingWindowPreviewKeyDown;
        _lineDrawingKeyHostWindow.PreviewKeyUp -= OnLineDrawingWindowPreviewKeyUp;
        _lineDrawingKeyHostWindow = null;
    }

    private void OnLineDrawingWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isDrawingLine || e.IsRepeat) return;
        if (e.Key is not (Key.LeftShift or Key.RightShift)) return;

        UpdateCurrentLinePoint(true);
        InvalidateVisual();
    }

    private void OnLineDrawingWindowPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!_isDrawingLine) return;
        if (e.Key is not (Key.LeftShift or Key.RightShift)) return;

        bool otherShiftPressed = e.Key == Key.LeftShift
            ? Keyboard.IsKeyDown(Key.RightShift)
            : Keyboard.IsKeyDown(Key.LeftShift);
        bool stillPressed = IsShiftKeyPressedOverrideForTesting?.Invoke() ?? otherShiftPressed;

        UpdateCurrentLinePoint(stillPressed);
        InvalidateVisual();
    }

    /// <summary>
    /// マウスイベントが手指タッチ操作または昇格されたタッチイベントに起因するものか判定します。
    /// </summary>
    internal bool IsTouchPromotedMouseEvent(MouseEventArgs e)
    {
        if (_activeTouchPoints.Count > 0 || _capturedTouchDevices.Count > 0) return true;
        if (e.StylusDevice != null && e.StylusDevice.TabletDevice?.Type == TabletDeviceType.Touch) return true;
        return false;
    }

    /// <summary>
    /// マウスによるパン（手のひらツール）操作を開始します。
    /// </summary>
    internal void StartMousePan(Point startPos)
    {
        _panStartPoint = startPos;
    }

    /// <summary>
    /// マウスによるパン（手のひらツール）の移動差分を親ScrollViewerに反映し、基準点を更新します。
    /// </summary>
    internal (double DeltaX, double DeltaY) ProcessMousePan(Point currentPos)
    {
        if (!_panStartPoint.HasValue || _parentScrollViewer == null) return (0, 0);

        double deltaX = _panStartPoint.Value.X - currentPos.X;
        double deltaY = _panStartPoint.Value.Y - currentPos.Y;

        _parentScrollViewer.ScrollToHorizontalOffset(_parentScrollViewer.HorizontalOffset + deltaX);
        _parentScrollViewer.ScrollToVerticalOffset(_parentScrollViewer.VerticalOffset + deltaY);
        _panStartPoint = currentPos;

        return (deltaX, deltaY);
    }

    /// <summary>
    /// マウスによるパン（手のひらツール）操作を終了します。
    /// </summary>
    internal void EndMousePan()
    {
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }
        _panStartPoint = null;
    }

    #region スタイラスペン・パームリジェクション処理

    protected override void OnPreviewStylusDown(StylusDownEventArgs e)
    {
        if (IsStylusDevice(e))
        {
            _isStylusTouching = true;
            _lastStylusActivityTime = DateTime.UtcNow;
            PurgeActiveTouches();
            if (ToolMode is EditorToolMode.EraserStroke or EditorToolMode.EraserPoint)
            {
                BeginEraseSession();
            }
            base.OnPreviewStylusDown(e);
        }
    }

    protected override void OnPreviewStylusMove(StylusEventArgs e)
    {
        if (IsStylusDevice(e))
        {
            _lastStylusActivityTime = DateTime.UtcNow;
            base.OnPreviewStylusMove(e);
        }
    }

    protected override void OnPreviewStylusUp(StylusEventArgs e)
    {
        if (IsStylusDevice(e))
        {
            _isStylusTouching = false;
            _lastStylusActivityTime = DateTime.UtcNow;
            base.OnPreviewStylusUp(e);
        }
    }

    protected override void OnStylusUp(StylusEventArgs e)
    {
        base.OnStylusUp(e);
        if (IsStylusDevice(e))
        {
            CommitEraseSession();
        }
    }

    protected override void OnLostStylusCapture(StylusEventArgs e)
    {
        base.OnLostStylusCapture(e);
        if (IsStylusDevice(e))
        {
            CommitEraseSession();
        }
    }

    protected override void OnStylusInAirMove(StylusEventArgs e)
    {
        if (IsStylusDevice(e))
        {
            _isStylusInRange = true;
            _lastStylusActivityTime = DateTime.UtcNow;
            PurgeActiveTouches();
        }
        base.OnStylusInAirMove(e);
    }

    protected override void OnStylusInRange(StylusEventArgs e)
    {
        if (IsStylusDevice(e))
        {
            _isStylusInRange = true;
            _lastStylusActivityTime = DateTime.UtcNow;
            PurgeActiveTouches();
        }
        base.OnStylusInRange(e);
    }

    protected override void OnStylusOutOfRange(StylusEventArgs e)
    {
        if (IsStylusDevice(e))
        {
            _isStylusInRange = false;
            _lastStylusActivityTime = DateTime.UtcNow;
        }
        base.OnStylusOutOfRange(e);
    }

    /// <summary>
    /// スタイラスペンが接地・近接（ホバー）中か判定し、タッチ操作を抑止すべきか返します。
    /// </summary>
    internal bool IsStylusSuppressed()
    {
        if (_isStylusTouching || _isStylusInRange) return true;
        return (DateTime.UtcNow - _lastStylusActivityTime).TotalMilliseconds < StylusSuppressionCooldownMs;
    }

    /// <summary>
    /// スタイラス検知時などに、残存する手指タッチおよびキャプチャを即時破棄し、描画モードを復元します。
    /// </summary>
    internal void PurgeActiveTouches()
    {
        if (_activeTouchPoints.Count > 0 || _capturedTouchDevices.Count > 0)
        {
            foreach (var device in _capturedTouchDevices.ToList())
            {
                ReleaseTouchCapture(device);
            }
            _capturedTouchDevices.Clear();
            _activeTouchPoints.Clear();
            _touchStartPoints.Clear();
            _isPanningStarted = false;
            _initialPinchDistance = null;
            _lastPinchCenter = null;
            UpdateEditingMode();
        }
    }

    internal static bool IsStylusDevice(StylusEventArgs e) =>
        e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Stylus;

    #endregion

    #region マルチタッチ（パン・ピンチズーム）処理

    protected override void OnPreviewTouchDown(TouchEventArgs e)
    {
        if (IsStylusSuppressed())
        {
            // ペン使用中の手のひら接地を完全に抑止
            e.Handled = true;
            return;
        }

        // タッチ操作中はインク収集モードを一時停止してパン・ズームに専念
        EditingMode = InkCanvasEditingMode.None;

        if (CaptureTouch(e.TouchDevice))
        {
            _capturedTouchDevices.Add(e.TouchDevice);
        }
        _parentScrollViewer ??= FindParentScrollViewer(this);

        if (_parentScrollViewer != null)
        {
            Point pos = e.GetTouchPoint(_parentScrollViewer).Position;
            _activeTouchPoints[e.TouchDevice.Id] = pos;
            _touchStartPoints[e.TouchDevice.Id] = pos;

            // タッチ点数が変化した時はピンチズームの基準点およびパン開始状態をリセット
            _isPanningStarted = false;
            _initialPinchDistance = null;
            _lastPinchCenter = null;
        }

        e.Handled = true;
    }

    protected override void OnPreviewTouchMove(TouchEventArgs e)
    {
        if (IsStylusSuppressed())
        {
            e.Handled = true;
            return;
        }

        if (!_activeTouchPoints.ContainsKey(e.TouchDevice.Id)) return;

        _parentScrollViewer ??= FindParentScrollViewer(this);
        if (_parentScrollViewer == null) return;

        Point newPos = e.GetTouchPoint(_parentScrollViewer).Position;

        if (_activeTouchPoints.Count == 1)
        {
            HandleOneFingerPan(e.TouchDevice.Id, newPos);
        }
        else if (_activeTouchPoints.Count == 2)
        {
            _activeTouchPoints[e.TouchDevice.Id] = newPos;
            HandleTwoFingerPinchZoom();
        }

        e.Handled = true;
    }

    protected override void OnPreviewTouchUp(TouchEventArgs e)
    {
        HandleTouchRelease(e.TouchDevice);
        e.Handled = true;
    }

    protected override void OnTouchLeave(TouchEventArgs e)
    {
        HandleTouchRelease(e.TouchDevice);
        base.OnTouchLeave(e);
    }

    protected override void OnLostTouchCapture(TouchEventArgs e)
    {
        HandleTouchRelease(e.TouchDevice);
        base.OnLostTouchCapture(e);
    }

    private void HandleOneFingerPan(int touchId, Point newPos)
    {
        if (_parentScrollViewer == null) return;

        // タッチスロップ判定（一定以上の移動があるまでスクロールを開始しない）
        if (!_isPanningStarted)
        {
            if (_touchStartPoints.TryGetValue(touchId, out Point startPos))
            {
                Vector diff = newPos - startPos;
                if (diff.Length < TouchSlopThreshold)
                {
                    return;
                }

                _isPanningStarted = true;
                _activeTouchPoints[touchId] = newPos;
            }
            return;
        }

        if (_activeTouchPoints.TryGetValue(touchId, out Point oldPos))
        {
            double deltaX = oldPos.X - newPos.X;
            double deltaY = oldPos.Y - newPos.Y;

            _parentScrollViewer.ScrollToHorizontalOffset(_parentScrollViewer.HorizontalOffset + deltaX);
            _parentScrollViewer.ScrollToVerticalOffset(_parentScrollViewer.VerticalOffset + deltaY);

            _activeTouchPoints[touchId] = newPos;
        }
    }

    private void HandleTwoFingerPinchZoom()
    {
        if (_parentScrollViewer == null || _activeTouchPoints.Count < 2) return;
        var vm = ResolveDetailEditorViewModel();
        if (vm == null) return;

        var points = _activeTouchPoints.Values.Take(2).ToArray();
        Point p1 = points[0];
        Point p2 = points[1];

        double currentDistance = (p1 - p2).Length;
        Point currentCenter = new((p1.X + p2.X) / 2.0, (p1.Y + p2.Y) / 2.0);

        if (_initialPinchDistance == null || _lastPinchCenter == null)
        {
            _initialPinchDistance = currentDistance;
            _lastPinchCenter = currentCenter;
            return;
        }

        var result = PinchZoomHelper.Calculate(
            vm.Zoom,
            _initialPinchDistance.Value,
            currentDistance,
            _lastPinchCenter.Value,
            currentCenter,
            _parentScrollViewer.HorizontalOffset,
            _parentScrollViewer.VerticalOffset,
            DetailEditorViewModel.MinZoom,
            DetailEditorViewModel.MaxZoom);

        vm.SetZoom(result.NewZoom);
        _parentScrollViewer.UpdateLayout();
        _parentScrollViewer.ScrollToHorizontalOffset(result.TargetHorizontalOffset);
        _parentScrollViewer.ScrollToVerticalOffset(result.TargetVerticalOffset);

        _initialPinchDistance = currentDistance;
        _lastPinchCenter = currentCenter;
    }

    private void HandleTouchRelease(TouchDevice device)
    {
        ReleaseTouchCapture(device);
        _capturedTouchDevices.Remove(device);
        _activeTouchPoints.Remove(device.Id);
        _touchStartPoints.Remove(device.Id);
        _initialPinchDistance = null;
        _lastPinchCenter = null;

        if (_activeTouchPoints.Count == 0)
        {
            _isPanningStarted = false;
            UpdateEditingMode();
            if (IsMouseCaptured)
            {
                ReleaseMouseCapture();
            }
            if (IsStylusCaptured)
            {
                ReleaseStylusCapture();
            }
        }
    }

    #region テスト用ヘルパー

    internal int ActiveTouchPointCount => _activeTouchPoints.Count;
    internal bool IsPanningStarted => _isPanningStarted;

    internal void SetStylusStateForTesting(bool isTouching, bool isInRange, DateTime? lastActivity = null)
    {
        _isStylusTouching = isTouching;
        _isStylusInRange = isInRange;
        _lastStylusActivityTime = lastActivity ?? DateTime.UtcNow;
    }

    internal void AddTouchPointForTesting(int touchId, Point pos)
    {
        _activeTouchPoints[touchId] = pos;
        _touchStartPoints[touchId] = pos;
        EditingMode = InkCanvasEditingMode.None;
    }

    internal bool ProcessOneFingerPanForTesting(int touchId, Point newPos)
    {
        if (!_isPanningStarted)
        {
            if (_touchStartPoints.TryGetValue(touchId, out Point startPos))
            {
                Vector diff = newPos - startPos;
                if (diff.Length < TouchSlopThreshold)
                {
                    return false;
                }

                _isPanningStarted = true;
                _activeTouchPoints[touchId] = newPos;
                return true;
            }
            return false;
        }

        _activeTouchPoints[touchId] = newPos;
        return true;
    }

    internal Point? PanStartPoint => _panStartPoint;
    internal void SetParentScrollViewerForTesting(ScrollViewer sv) => _parentScrollViewer = sv;

    internal bool IsDrawingLineForTesting => _isDrawingLine;
    internal Point? LineStartPointForTesting => _lineStartPoint;
    internal Point? RawLineEndPointForTesting => _rawLineEndPoint;
    internal Point? CurrentLinePointForTesting => _currentLinePoint;
    internal Pen? CachedLinePreviewPenForTesting => _cachedLinePreviewPen;
    internal Func<bool>? IsShiftKeyPressedOverrideForTesting { get; set; }
    internal Pen GetLinePreviewPenForTesting() => GetOrCreateLinePreviewPen();
    internal void ProcessLostMouseCaptureForTesting() => OnLostMouseCapture(new MouseEventArgs(Mouse.PrimaryDevice, 0));

    internal void BeginLineDrawingForTesting(Point start)
    {
        _lineStartPoint = start;
        _rawLineEndPoint = start;
        _currentLinePoint = start;
        _isDrawingLine = true;
    }

    internal void UpdateLineEndPointForTesting(Point rawEnd)
    {
        _rawLineEndPoint = rawEnd;
        UpdateCurrentLinePoint(IsShiftKeyPressed());
    }

    internal void RefreshLineSnapForTesting(bool isShiftPressed)
    {
        UpdateCurrentLinePoint(isShiftPressed);
    }

    #endregion

    #endregion

    /// <summary>
    /// 直線プレビュー用のフリーズ済みPenを取得または生成してキャッシュします。
    /// </summary>
    private Pen GetOrCreateLinePreviewPen()
    {
        var attr = DefaultDrawingAttributes;
        var color = attr.Color;
        if (attr.IsHighlighter || ToolMode == EditorToolMode.Highlighter)
        {
            color = Color.FromArgb(120, color.R, color.G, color.B);
        }

        double width = attr.Width;
        if (_cachedLinePreviewPen != null &&
            _cachedLinePreviewColor == color &&
            _cachedLinePreviewWidth == width)
        {
            return _cachedLinePreviewPen;
        }

        var brush = new SolidColorBrush(color);
        brush.Freeze();

        var pen = new Pen(brush, width)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();

        _cachedLinePreviewColor = color;
        _cachedLinePreviewWidth = width;
        _cachedLinePreviewPen = pen;
        return pen;
    }

    /// <summary>
    /// 直線プレビューを描画します。
    /// </summary>
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (_isDrawingLine && _lineStartPoint.HasValue && _currentLinePoint.HasValue)
        {
            var pen = GetOrCreateLinePreviewPen();
            dc.DrawLine(pen, _lineStartPoint.Value, _currentLinePoint.Value);
        }
    }

    #region ストロークキャッシュおよびマスターコレクション連携

    private bool _isInternalStrokeSync;

    /// <summary>
    /// 現在のツールモードに合わせて、InkCanvas内部のStrokesコレクションとページマスター・キャッシュ状態を同期します。
    /// </summary>
    public void SyncStrokesWithCurrentMode()
    {
        if (PageItem == null || _isInternalStrokeSync) return;

        _isInternalStrokeSync = true;
        try
        {
            if (IsEraserOrSelectMode(ToolMode))
            {
                // 消しゴム・選択モード: InkCanvasにストロークを展開し直接編集可能にする
                Strokes.Clear();
                foreach (var s in PageItem.Page.InkStrokes)
                {
                    Strokes.Add(s);
                }
                PageItem.StrokeCache = null; // 重複描画を防止
            }
            else
            {
                // ペン・蛍光ペン・直線モード: InkCanvas内部は空にし、確定ストロークは背面キャッシュ画像に任せる
                Strokes.Clear();
                RequestCacheUpdate();
            }
        }
        finally
        {
            _isInternalStrokeSync = false;
        }
    }

    /// <summary>
    /// 対象のツールが消しゴムまたは選択モードであるかを判定します。
    /// </summary>
    internal static bool IsEraserOrSelectMode(EditorToolMode tool) =>
        tool is EditorToolMode.EraserStroke or EditorToolMode.EraserPoint or EditorToolMode.Select;

    /// <summary>
    /// ペン描画完了時のストローク確定処理。キャッシュ分離モード時はInkCanvasを空に保ちマスターとキャッシュを即時更新します。
    /// </summary>
    protected override void OnStrokeCollected(InkCanvasStrokeCollectedEventArgs e)
    {
        if (PageItem != null && !IsEraserOrSelectMode(ToolMode))
        {
            _isInternalStrokeSync = true;
            try
            {
                Strokes.Remove(e.Stroke);
            }
            finally
            {
                _isInternalStrokeSync = false;
            }

            string description = ToolMode == EditorToolMode.Highlighter ? "蛍光ペンの描画" : "ペンの描画";
            CommitNewStroke(e.Stroke, description);
            base.OnStrokeCollected(e);
            return;
        }

        base.OnStrokeCollected(e);
    }

    /// <summary>
    /// 新規ストロークをページマスターにコミットし、キャッシュの更新と履歴登録を要求します。
    /// </summary>
    private void CommitNewStroke(Stroke stroke, string description = "手書きの描画")
    {
        if (PageItem == null) return;

        _isInternalStrokeSync = true;
        try
        {
            PageItem.Page.InkStrokes.Add(stroke);
        }
        finally
        {
            _isInternalStrokeSync = false;
        }

        RequestCacheUpdate();
        RecordInkCommand(new AddStrokeCommand(PageItem.Page, stroke, description));
    }

    /// <summary>
    /// 親ViewModelに対して現在のページのストロークキャッシュ更新を要求します。
    /// </summary>
    public void RequestCacheUpdate()
    {
        if (PageItem == null) return;
        ResolveDetailEditorViewModel()?.UpdatePageStrokeCache(PageItem);
    }

    /// <summary>
    /// InkCanvas内部のStrokes変更時イベントハンドラー（消しゴム・選択削除等のマスター同期と履歴記録）。
    /// </summary>
    private void OnCanvasStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_isInternalStrokeSync || PageItem == null) return;

        if (IsEraserOrSelectMode(ToolMode))
        {
            List<Stroke>? beforeStrokes = (ToolMode == EditorToolMode.Select && _eraseBeforeStrokes == null)
                ? PageItem.Page.InkStrokes.ToList()
                : null;

            SyncCanvasDeltaToMaster(e);

            if (beforeStrokes != null)
            {
                var afterStrokes = PageItem.Page.InkStrokes.ToList();
                if (!beforeStrokes.SequenceEqual(afterStrokes))
                {
                    string desc = e.Removed.Count > 0 && e.Added.Count == 0
                        ? "ストロークの削除"
                        : "ストロークの編集";
                    RecordInkCommand(new ReplacePageStrokesCommand(PageItem.Page, beforeStrokes, afterStrokes, desc));
                }
            }
        }
    }

    private void SyncCanvasDeltaToMaster(StrokeCollectionChangedEventArgs e)
    {
        if (PageItem == null) return;

        _isInternalStrokeSync = true;
        try
        {
            foreach (var s in e.Removed)
            {
                PageItem.Page.InkStrokes.Remove(s);
            }
            foreach (var s in e.Added)
            {
                if (!PageItem.Page.InkStrokes.Contains(s))
                {
                    PageItem.Page.InkStrokes.Add(s);
                }
            }
        }
        finally
        {
            _isInternalStrokeSync = false;
        }
    }

    /// <summary>
    /// 外部（Undo/Redoなど）によるページマスターストローク変更時のイベントハンドラー。
    /// </summary>
    private void OnMasterStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
    {
        if (_isInternalStrokeSync || PageItem == null) return;

        if (IsEraserOrSelectMode(ToolMode))
        {
            SyncStrokesWithCurrentMode();
        }
        else
        {
            RequestCacheUpdate();
        }
    }

    /// <inheritdoc/>
    protected override void OnSelectionMoving(InkCanvasSelectionEditingEventArgs e)
    {
        CaptureSelectionBeforeSnapshots();
        base.OnSelectionMoving(e);
    }

    /// <inheritdoc/>
    protected override void OnSelectionMoved(EventArgs e)
    {
        base.OnSelectionMoved(e);
        CommitSelectionTransform("ストロークの移動");
    }

    /// <inheritdoc/>
    protected override void OnSelectionResizing(InkCanvasSelectionEditingEventArgs e)
    {
        CaptureSelectionBeforeSnapshots();
        base.OnSelectionResizing(e);
    }

    /// <inheritdoc/>
    protected override void OnSelectionResized(EventArgs e)
    {
        base.OnSelectionResized(e);
        CommitSelectionTransform("ストロークのサイズ変更");
    }

    /// <inheritdoc/>
    protected override void OnSelectionChanged(EventArgs e)
    {
        base.OnSelectionChanged(e);
        _selectionEditBeforeSnapshots = null;
    }

    /// <summary>
    /// 消しゴムドラッグ開始時のページストローク状態を記録します。
    /// </summary>
    internal void BeginEraseSession()
    {
        if (PageItem == null || _eraseBeforeStrokes != null) return;
        if (ToolMode is not (EditorToolMode.EraserStroke or EditorToolMode.EraserPoint)) return;

        _eraseBeforeStrokes = PageItem.Page.InkStrokes.ToList();
        _erasingToolMode = ToolMode;
    }

    /// <summary>
    /// 消しゴムドラッグ終了時に変更有無を判定し、1操作としてUndo/Redo履歴へ登録します。
    /// </summary>
    internal void CommitEraseSession()
    {
        if (_eraseBeforeStrokes == null || PageItem == null)
        {
            _eraseBeforeStrokes = null;
            _erasingToolMode = null;
            return;
        }

        var beforeStrokes = _eraseBeforeStrokes;
        var mode = _erasingToolMode;
        _eraseBeforeStrokes = null;
        _erasingToolMode = null;

        var afterStrokes = PageItem.Page.InkStrokes.ToList();
        if (!beforeStrokes.SequenceEqual(afterStrokes))
        {
            string desc = mode == EditorToolMode.EraserStroke ? "全体消し" : "部分消し";
            RecordInkCommand(new ReplacePageStrokesCommand(PageItem.Page, beforeStrokes, afterStrokes, desc));
        }
    }

    /// <summary>
    /// 選択ツールによる移動・リサイズ開始前のストローク状態スナップショットを保存します。
    /// </summary>
    internal void CaptureSelectionBeforeSnapshots()
    {
        if (_selectionEditBeforeSnapshots != null) return;

        var selected = GetSelectedStrokes();
        if (selected.Count == 0) return;

        _selectionEditBeforeSnapshots = selected
            .Select(s => (s, s.StylusPoints.Clone(), s.DrawingAttributes.Clone()))
            .ToList();
    }

    /// <summary>
    /// 選択ツールによる移動・リサイズ確定時のUndo/Redoコマンドを履歴へ登録します。
    /// </summary>
    internal void CommitSelectionTransform(string description)
    {
        if (_selectionEditBeforeSnapshots == null || PageItem == null)
        {
            _selectionEditBeforeSnapshots = null;
            return;
        }

        var snapshots = _selectionEditBeforeSnapshots
            .Select(item => new StrokeTransformSnapshot(
                item.Stroke,
                item.Points,
                item.Attributes,
                item.Stroke.StylusPoints.Clone(),
                item.Stroke.DrawingAttributes.Clone()))
            .ToList();
        _selectionEditBeforeSnapshots = null;

        if (snapshots.Count == 0) return;

        PageItem.Page.IsModified = true;
        PageItem.Page.IsThumbnailDirty = true;
        RecordInkCommand(new TransformStrokesCommand(PageItem.Page, snapshots, description));
    }

    private void CancelPendingHistorySessions()
    {
        _eraseBeforeStrokes = null;
        _erasingToolMode = null;
        _selectionEditBeforeSnapshots = null;
    }

    private void SubscribeExternalInkModified()
    {
        var vm = ResolveDetailEditorViewModel();
        if (ReferenceEquals(_subscribedViewModel, vm)) return;

        UnsubscribeExternalInkModified();
        if (vm != null)
        {
            vm.InkStrokesExternallyModified += OnExternalInkStrokesModified;
            _subscribedViewModel = vm;
        }
    }

    private void UnsubscribeExternalInkModified()
    {
        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.InkStrokesExternallyModified -= OnExternalInkStrokesModified;
            _subscribedViewModel = null;
        }
    }

    private void OnExternalInkStrokesModified(PdfPageModel page)
    {
        if (PageItem?.Page != page) return;

        CancelPendingHistorySessions();
        if (GetSelectedStrokes().Count > 0)
        {
            Select(new StrokeCollection());
        }

        if (IsEraserOrSelectMode(ToolMode))
        {
            SyncStrokesWithCurrentMode();
        }
    }

    private void RecordInkCommand(IInkUndoableCommand command)
    {
        ResolveDetailEditorViewModel()?.RecordInkCommand(command);
    }

    private DetailEditorViewModel? ResolveDetailEditorViewModel()
    {
        return (DataContext as DetailEditorViewModel) ?? FindParentViewModel<DetailEditorViewModel>(this);
    }

    #endregion

    /// <summary>
    /// 直線をStrokeとしてコミットします。
    /// </summary>
    private void CommitStraightLine(Point start, Point end)
    {
        var points = new StylusPointCollection
        {
            new StylusPoint(start.X, start.Y),
            new StylusPoint(end.X, end.Y)
        };

        var stroke = new Stroke(points, DefaultDrawingAttributes.Clone());
        if (PageItem != null && !IsEraserOrSelectMode(ToolMode))
        {
            CommitNewStroke(stroke, "直線の描画");
        }
        else
        {
            Strokes.Add(stroke);
        }
    }

    private static ScrollViewer? FindParentScrollViewer(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is ScrollViewer sv) return sv;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindParentViewModel<T>(DependencyObject? current) where T : class
    {
        while (current != null)
        {
            if (current is FrameworkElement fe && fe.DataContext is T match)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
