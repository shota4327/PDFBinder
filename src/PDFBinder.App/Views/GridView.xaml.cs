using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using PDFBinder.App.Controls;
using PDFBinder.App.Helpers;
using PDFBinder.App.ViewModels;
using PDFBinder.Core.Models;

namespace PDFBinder.App.Views;

/// <summary>
/// PDFページのサムネイル一覧、範囲選択、およびドラッグ＆ドロップ並び替え・挿入を行うグリッドビュー
/// </summary>
public partial class GridView : UserControl
{
    private Point? _dragStartPoint;
    private PdfPageModel? _draggedPage;
    private int _anchorPageIndex = -1;
    private DragAdorner? _dragAdorner;
    private readonly List<PdfPageModel> _draggedPages = new();
    private VirtualizingThumbnailWrapPanel? _wrapPanel;
    private int? _currentDropTargetIndex;
    private Rect _lastIndicatorRect = Rect.Empty;

    private bool _isDragging;
    private bool _isExternalDragOver;
    private readonly AutoScroller _autoScroller;
    private readonly DragMouseWheelHook _mouseWheelHook;

    private bool _isRubberBandActive;
    private Point _rubberBandStart;
    private readonly RubberBandSelectionTracker _rubberBandTracker = new();
    private GridLayoutCache? _layoutCache;
    private PdfDocumentModel? _cachedLayoutDocument;

    public GridView()
    {
        InitializeComponent();

        _autoScroller = new AutoScroller(GridScrollViewer);
        _autoScroller.Scrolled += OnDragScrolled;

        _mouseWheelHook = new DragMouseWheelHook();
        _mouseWheelHook.MouseWheelRotated += HandleDragMouseWheel;

        Loaded += OnGridViewLoaded;
        IsVisibleChanged += OnGridViewIsVisibleChanged;

        Unloaded += (s, e) =>
        {
            _autoScroller.Stop();
            _mouseWheelHook.Dispose();
            _isRubberBandActive = false;
            _rubberBandTracker.Reset();
            ClearDraggedFlags();
            _wrapPanel = null;
            InvalidateLayoutCache();
        };
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    #region 表示範囲追従サムネイル生成

    /// <summary>
    /// グリッドビュー読み込み完了時に現在の表示範囲を同期します。
    /// </summary>
    private void OnGridViewLoaded(object sender, RoutedEventArgs e)
    {
        ScheduleSyncVisibleRange();
    }

    /// <summary>
    /// グリッドビューの表示切り替え時に現在の表示範囲を同期します。
    /// </summary>
    private void OnGridViewIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            ScheduleSyncVisibleRange();
        }
    }

    private void ScheduleSyncVisibleRange()
    {
        var vm = ViewModel;
        if (!IsVisible || vm == null || vm.IsDetailViewActive || vm.Document.Pages.Count == 0)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => NotifyVisibleRange(0));
    }

    /// <summary>
    /// グリッドのスクロールやビューポート変化を検知し、表示中ページのサムネイル生成範囲を更新します。
    /// </summary>
    private void OnGridScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        var vm = ViewModel;
        if (vm == null || vm.IsDetailViewActive || vm.Document.Pages.Count == 0)
        {
            return;
        }

        if (Math.Abs(e.VerticalChange) < 0.001 &&
            Math.Abs(e.ViewportHeightChange) < 0.001 &&
            Math.Abs(e.ViewportWidthChange) < 0.001 &&
            Math.Abs(e.ExtentHeightChange) < 0.001 &&
            Math.Abs(e.ExtentWidthChange) < 0.001)
        {
            return;
        }

        int debounceMs = Math.Abs(e.VerticalChange) >= 0.001
            ? MainViewModel.GridViewThumbnailScrollDebounceMs
            : 0;
        NotifyVisibleRange(debounceMs);
    }

    private void NotifyVisibleRange(int debounceMs)
    {
        var vm = ViewModel;
        if (vm == null || vm.IsDetailViewActive || vm.Document.Pages.Count == 0)
        {
            return;
        }

        (int FirstIndex, int LastIndex) visibleRange;
        var wrapPanel = FindWrapPanel();
        if (wrapPanel != null && wrapPanel.CurrentLayout.Count == vm.Document.Pages.Count)
        {
            visibleRange = wrapPanel.CalculateVisibleRange();
        }
        else if (GridScrollViewer.ViewportWidth > 0)
        {
            var layout = ThumbnailGridLayoutCalculator.Build(
                vm.Document.Pages,
                GridScrollViewer.ViewportWidth,
                vm.ThumbnailSize);
            visibleRange = layout.CalculateVisibleRange(
                GridScrollViewer.VerticalOffset,
                GridScrollViewer.ViewportHeight);
        }
        else
        {
            return;
        }

        if (visibleRange.FirstIndex >= 0 && visibleRange.LastIndex >= visibleRange.FirstIndex)
        {
            _ = vm.UpdateGridVisibleRange(visibleRange.FirstIndex, visibleRange.LastIndex, debounceMs);
        }
    }

    #endregion

    #region サムネイルのマウス操作・選択処理

    /// <summary>
    /// サムネイル押下時の選択処理およびドラッグ準備を行います。
    /// </summary>
    private void OnPageMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement elem || elem.DataContext is not PdfPageModel page || ViewModel == null)
            return;

        if (e.ClickCount == 2)
        {
            ViewModel.OpenPageDetailCommand.Execute(page);
            e.Handled = true;
            return;
        }

        _dragStartPoint = e.GetPosition(this);
        _draggedPage = page;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (shift && _anchorPageIndex >= 0)
        {
            int targetIdx = ViewModel.Document.Pages.IndexOf(page);
            SelectRange(_anchorPageIndex, targetIdx);
        }
        else if (ctrl)
        {
            page.IsSelected = !page.IsSelected;
            _anchorPageIndex = ViewModel.Document.Pages.IndexOf(page);
        }
        else
        {
            // 既に選択済みのアイテムをクリックした場合は、複数ドラッグを妨げないよう
            // ドラッグ不成立時のMouseUpで単一選択へ切り替えます。
            if (!page.IsSelected)
            {
                ClearSelectionExcept(page);
            }
            _anchorPageIndex = ViewModel.Document.Pages.IndexOf(page);
        }

        e.Handled = true;
    }

    /// <summary>
    /// サムネイル解放時の選択クリーンアップを行います。
    /// </summary>
    private void OnPageMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement elem && elem.DataContext is PdfPageModel page && ViewModel != null)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

            // ドラッグを行わずに選択済みアイテムを単一クリックした場合、そのアイテムのみを選択
            if (!ctrl && !shift && page.IsSelected)
            {
                if (ViewModel.Document.Pages.Count(p => p.IsSelected) > 1)
                {
                    ClearSelectionExcept(page);
                }
            }
        }

        _dragStartPoint = null;
        _draggedPage = null;
    }

    /// <summary>
    /// サムネイル上でのマウス移動を検知し、ドラッグを開始します。
    /// </summary>
    private void OnPageMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragStartPoint.HasValue || _draggedPage == null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point current = e.GetPosition(this);
        Vector diff = _dragStartPoint.Value - current;

        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var page = _draggedPage;
            _dragStartPoint = null;
            _draggedPage = null;
            StartDrag(page, (FrameworkElement)sender);
        }
    }

    /// <summary>
    /// 指定ページ以外のすべての選択を解除します。
    /// </summary>
    private void ClearSelectionExcept(PdfPageModel targetPage)
    {
        if (ViewModel == null) return;
        foreach (var p in ViewModel.Document.Pages)
        {
            p.IsSelected = (p == targetPage);
        }
    }

    /// <summary>
    /// 指定範囲のインデックスにあるページをすべて選択状態にします。
    /// </summary>
    private void SelectRange(int fromIndex, int toIndex)
    {
        if (ViewModel == null) return;
        int min = Math.Min(fromIndex, toIndex);
        int max = Math.Max(fromIndex, toIndex);

        for (int i = 0; i < ViewModel.Document.Pages.Count; i++)
        {
            ViewModel.Document.Pages[i].IsSelected = (i >= min && i <= max);
        }
    }

    #endregion

    #region ドラッグ＆ドロップ（並び替え・外部PDF挿入）

    /// <summary>
    /// ページドラッグを開始し、浮遊アドーナーの表示とドラッグ元の半透明化を行います。
    /// </summary>
    private void StartDrag(PdfPageModel page, FrameworkElement sourceElement)
    {
        if (ViewModel == null) return;

        var pagesToMove = page.IsSelected
            ? ViewModel.Document.Pages.Where(p => p.IsSelected).ToList()
            : new List<PdfPageModel> { page };

        // ドラッグ元のサムネイルモデルを半透明状態へ設定（コンテナリサイクル安全）
        ClearDraggedFlags();
        foreach (var p in pagesToMove)
        {
            p.IsBeingDragged = true;
            _draggedPages.Add(p);
        }

        // 浮遊プレビュー用アドーナーを生成・配置
        var preview = CreateDragPreview(page, pagesToMove.Count);
        var adornerLayer = AdornerLayer.GetAdornerLayer(this);
        if (adornerLayer != null)
        {
            _dragAdorner = new DragAdorner(this, preview, new Point(12, 12));
            adornerLayer.Add(_dragAdorner);
        }

        var data = new DataObject("PdfPages", pagesToMove);
        _isDragging = true;
        _mouseWheelHook.StartHook();
        try
        {
            DragDrop.DoDragDrop(sourceElement, data, DragDropEffects.Move);
        }
        finally
        {
            _isDragging = false;
            _mouseWheelHook.StopHook();
            _autoScroller.Stop();
            EndDrag();
        }
    }

    /// <summary>
    /// ドラッグ操作を終了し、浮遊アドーナーと半透明表示を元に戻します。
    /// </summary>
    private void EndDrag()
    {
        if (_dragAdorner != null)
        {
            AdornerLayer.GetAdornerLayer(this)?.Remove(_dragAdorner);
            _dragAdorner = null;
        }

        ClearDraggedFlags();

        HideInsertionIndicator();
        InvalidateLayoutCache();
        _dragStartPoint = null;
        _draggedPage = null;
    }

    /// <summary>
    /// ドラッグ中の半透明状態フラグをすべて解除します。
    /// </summary>
    private void ClearDraggedFlags()
    {
        foreach (var p in _draggedPages)
        {
            p.IsBeingDragged = false;
        }
        _draggedPages.Clear();
    }

    /// <summary>
    /// ドラッグ中またはラバーバンド選択中のスクロール発生時に表示・選択を追従更新します。
    /// </summary>
    private void OnDragScrolled()
    {
        if (_isRubberBandActive)
        {
            UpdateRubberBandSelection(Mouse.GetPosition(ItemsHostGrid));
        }
        else if (_isDragging || _isExternalDragOver)
        {
            var hostPos = Mouse.GetPosition(ItemsHostGrid);
            UpdateInsertionIndicator(hostPos);
        }
    }

    /// <summary>
    /// ドラッグ中のマウスホイール回転に応じてグリッドをスクロールします。
    /// </summary>
    private void HandleDragMouseWheel(int delta)
    {
        // 1ノッチ（120単位）あたり約48ピクセルスクロール
        double scrollAmount = -Math.Sign(delta) * 48.0;
        double newOffset = Math.Clamp(GridScrollViewer.VerticalOffset + scrollAmount, 0, GridScrollViewer.ScrollableHeight);
        if (Math.Abs(newOffset - GridScrollViewer.VerticalOffset) > 0.001)
        {
            GridScrollViewer.ScrollToVerticalOffset(newOffset);
            OnDragScrolled();
        }
    }

    /// <summary>
    /// ドラッグ浮遊プレビュー用のUI要素を生成します。
    /// </summary>
    private FrameworkElement CreateDragPreview(PdfPageModel page, int count)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderBrush = (Brush)FindResource("AccentBrush"),
            BorderThickness = new Thickness(2),
            Background = (Brush)FindResource("SurfaceBackgroundBrush"),
            Effect = new DropShadowEffect
            {
                BlurRadius = 14,
                ShadowDepth = 5,
                Direction = 270,
                Opacity = 0.6,
                Color = Colors.Black
            },
            LayoutTransform = new ScaleTransform(1.04, 1.04)
        };

        var grid = new Grid();
        var img = new Image
        {
            Source = page.Thumbnail,
            Width = 130,
            Stretch = Stretch.Uniform
        };
        grid.Children.Add(img);

        if (count > 1)
        {
            var badge = new Border
            {
                Background = (Brush)FindResource("AccentBrush"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0)
            };
            badge.Child = new TextBlock
            {
                Text = $"{count}",
                Foreground = Brushes.White,
                FontSize = 11,
                FontWeight = FontWeights.Bold
            };
            grid.Children.Add(badge);
        }

        border.Child = grid;
        return border;
    }

    /// <summary>
    /// グリッド上でのドラッグ移動中の挿入バー更新および浮遊アドーナー位置追従を行います。
    /// </summary>
    private void OnGridDragOver(object sender, DragEventArgs e)
    {
        var hostPos = e.GetPosition(ItemsHostGrid);
        _dragAdorner?.UpdatePosition(e.GetPosition(this));

        // ドラッグ中の端部オートスクロール判定
        var scrollViewerPos = e.GetPosition(GridScrollViewer);
        _autoScroller.UpdatePointerPosition(scrollViewerPos);

        if (e.Data.GetDataPresent("PdfPages"))
        {
            e.Effects = DragDropEffects.Move;
            UpdateInsertionIndicator(hostPos);
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Any(IsSupportedFile))
            {
                if (!_isDragging && !_isExternalDragOver)
                {
                    _isExternalDragOver = true;
                    _mouseWheelHook.AttachThreadFilter();
                }

                e.Effects = DragDropEffects.Copy;
                UpdateInsertionIndicator(hostPos);
                e.Handled = true;
            }
        }
    }

    private static bool IsSupportedFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string ext = System.IO.Path.GetExtension(path);
        return string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// ドラッグがグリッド外へ出た場合の処理を行います。
    /// </summary>
    private void OnGridDragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (pos.X < 0 || pos.Y < 0 || pos.X >= ActualWidth || pos.Y >= ActualHeight)
        {
            _autoScroller.Stop();
            if (_isExternalDragOver)
            {
                _isExternalDragOver = false;
                _mouseWheelHook.StopHook();
            }
            HideInsertionIndicator();
            InvalidateLayoutCache();
        }
    }

    /// <summary>
    /// グリッド上へのドロップを処理します（ページ並び替えまたは外部PDF挿入）。
    /// </summary>
    private async void OnGridDrop(object sender, DragEventArgs e)
    {
        _autoScroller.Stop();
        if (_isExternalDragOver)
        {
            _isExternalDragOver = false;
            _mouseWheelHook.StopHook();
        }

        int targetIndex = _currentDropTargetIndex ?? (ViewModel?.Document.Pages.Count ?? 0);
        HideInsertionIndicator();
        InvalidateLayoutCache();

        if (e.Data.GetDataPresent("PdfPages") && ViewModel != null)
        {
            if (e.Data.GetData("PdfPages") is IReadOnlyList<PdfPageModel> pagesToMove)
            {
                ViewModel.MovePages(pagesToMove, targetIndex);
                e.Handled = true;
            }
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) && ViewModel != null)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                await ViewModel.InsertPdfFilesAsync(files, targetIndex);
                e.Handled = true;
            }
        }
    }

    /// <summary>
    /// 現在のレイアウトシグネチャに対応する座標キャッシュを取得し、未生成または変化時のみ再構築します。
    /// </summary>
    private GridLayoutCache EnsureLayoutCache()
    {
        var vm = ViewModel;
        if (vm == null)
        {
            return GridLayoutCache.Build(Array.Empty<GridItemBounds>(), default);
        }

        int count = vm.Document.Pages.Count;
        var signature = new GridLayoutSignature(
            count,
            ThumbnailItemsControl.ActualWidth,
            ThumbnailItemsControl.ActualHeight,
            vm.ThumbnailSize);

        if (_layoutCache != null &&
            ReferenceEquals(_cachedLayoutDocument, vm.Document) &&
            _layoutCache.Signature == signature)
        {
            return _layoutCache;
        }

        var wrapPanel = FindWrapPanel();
        var itemBounds = wrapPanel != null && wrapPanel.CurrentLayout.Count == count
            ? wrapPanel.BuildAllItemBounds(ItemsHostGrid)
            : CollectRealizedItemBounds(count);

        _cachedLayoutDocument = vm.Document;
        _layoutCache = GridLayoutCache.Build(itemBounds, signature);
        return _layoutCache;
    }

    private List<GridItemBounds> CollectRealizedItemBounds(int count)
    {
        var itemBounds = new List<GridItemBounds>(count);
        for (int i = 0; i < count; i++)
        {
            if (ThumbnailItemsControl.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement container)
            {
                var pos = container.TranslatePoint(new Point(0, 0), ItemsHostGrid);
                itemBounds.Add(new GridItemBounds(i, new Rect(pos, container.RenderSize)));
            }
        }
        return itemBounds;
    }

    private VirtualizingThumbnailWrapPanel? FindWrapPanel()
    {
        if (_wrapPanel != null && PresentationSource.FromVisual(_wrapPanel) != null)
        {
            return _wrapPanel;
        }

        _wrapPanel = FindVisualChild<VirtualizingThumbnailWrapPanel>(ThumbnailItemsControl);
        return _wrapPanel;
    }

    private static T? FindVisualChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindVisualChild<T>(child);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    /// <summary>
    /// 保持しているグリッドレイアウトキャッシュを無効化します。
    /// </summary>
    private void InvalidateLayoutCache()
    {
        _layoutCache = null;
        _cachedLayoutDocument = null;
    }

    /// <summary>
    /// 現在のマウス座標に基づいてドロップ挿入先のページインデックスと表示矩形を算出します。
    /// </summary>
    private (int TargetIndex, Rect BarRect) CalculateInsertionTarget(Point mousePos)
    {
        int count = ViewModel?.Document.Pages.Count ?? 0;
        if (count == 0)
        {
            return (0, GridLayoutCache.EmptyDocumentBarRect);
        }

        return EnsureLayoutCache().CalculateInsertionTarget(mousePos, count);
    }

    /// <summary>
    /// 挿入位置インジケーター（青い縦バー）の位置を更新して表示します。
    /// </summary>
    private void UpdateInsertionIndicator(Point mousePos)
    {
        var (targetIndex, barRect) = CalculateInsertionTarget(mousePos);
        if (_currentDropTargetIndex == targetIndex &&
            _lastIndicatorRect == barRect &&
            InsertionIndicator.Visibility == Visibility.Visible)
        {
            return;
        }

        _currentDropTargetIndex = targetIndex;
        _lastIndicatorRect = barRect;

        InsertionIndicator.Margin = new Thickness(barRect.X, barRect.Y, 0, 0);
        InsertionIndicator.Height = barRect.Height;
        if (InsertionIndicator.Visibility != Visibility.Visible)
        {
            InsertionIndicator.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// 挿入位置インジケーターを非表示にします。
    /// </summary>
    private void HideInsertionIndicator()
    {
        InsertionIndicator.Visibility = Visibility.Collapsed;
        _currentDropTargetIndex = null;
        _lastIndicatorRect = Rect.Empty;
    }

    #endregion

    #region ラバーバンド矩形選択（余白ドラッグ複数選択）

    /// <summary>
    /// 指定された依存関係オブジェクトから祖先の PageBorder を探索します。
    /// </summary>
    private static Border? FindPageBorder(object? originalSource)
    {
        var dep = originalSource as DependencyObject;
        while (dep != null)
        {
            if (dep is Border border && border.Name == "PageBorder" && border.DataContext is PdfPageModel)
            {
                return border;
            }
            dep = VisualTreeHelper.GetParent(dep);
        }
        return null;
    }

    /// <summary>
    /// グリッド全体のプレビュー押下を検知し、サムネイル以外の余白クリックであれば全選択解除および矩形選択ドラッグを開始します。
    /// </summary>
    private void OnGridPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;

        // サムネイル上のクリックであればサムネイル側の処理に委ねる
        if (FindPageBorder(e.OriginalSource) != null) return;

        if (ViewModel == null) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (!ctrl && !shift)
        {
            foreach (var p in ViewModel.Document.Pages)
            {
                if (p.IsSelected)
                {
                    p.IsSelected = false;
                }
            }
        }

        _isRubberBandActive = true;
        _rubberBandStart = e.GetPosition(ItemsHostGrid);
        InvalidateLayoutCache();
        _rubberBandTracker.Begin(ViewModel.Document.Pages);

        Canvas.SetLeft(RubberBandBorder, _rubberBandStart.X);
        Canvas.SetTop(RubberBandBorder, _rubberBandStart.Y);
        RubberBandBorder.Width = 0;
        RubberBandBorder.Height = 0;
        RubberBandBorder.Visibility = Visibility.Visible;

        GridScrollViewer.CaptureMouse();
        e.Handled = true;
    }

    /// <summary>
    /// 矩形選択ドラッグ中の選択ボックス描画および接触アイテムの選択更新を行います。
    /// </summary>
    private void OnGridPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isRubberBandActive || ViewModel == null) return;

        var current = e.GetPosition(ItemsHostGrid);
        UpdateRubberBandSelection(current);

        var scrollViewerPos = e.GetPosition(GridScrollViewer);
        _autoScroller.UpdatePointerPosition(scrollViewerPos);

        e.Handled = true;
    }

    /// <summary>
    /// 指定された座標に基づいてラバーバンド矩形を描画し、接触するページの選択状態を更新します。
    /// </summary>
    private void UpdateRubberBandSelection(Point current)
    {
        if (ViewModel == null) return;

        double x = Math.Min(_rubberBandStart.X, current.X);
        double y = Math.Min(_rubberBandStart.Y, current.Y);
        double width = Math.Abs(current.X - _rubberBandStart.X);
        double height = Math.Abs(current.Y - _rubberBandStart.Y);

        Canvas.SetLeft(RubberBandBorder, x);
        Canvas.SetTop(RubberBandBorder, y);
        RubberBandBorder.Width = width;
        RubberBandBorder.Height = height;

        var selectionRect = new Rect(x, y, width, height);
        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var cache = EnsureLayoutCache();
        _rubberBandTracker.Update(cache, selectionRect, ctrl, ViewModel.Document.Pages);
    }

    /// <summary>
    /// 矩形選択ドラッグを終了します。
    /// </summary>
    private void OnGridPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isRubberBandActive)
        {
            EndRubberBandSelection();
            e.Handled = true;
        }
    }

    /// <summary>
    /// マウスキャプチャ喪失時（ウィンドウ切替等）に矩形選択セッションを確実に終了します。
    /// </summary>
    private void OnGridLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isRubberBandActive)
        {
            EndRubberBandSelection();
        }
    }

    /// <summary>
    /// 矩形選択セッションの終了およびキャッシュ・トラッカーの解放を行います。
    /// </summary>
    private void EndRubberBandSelection()
    {
        _autoScroller.Stop();
        _isRubberBandActive = false;
        _rubberBandTracker.Reset();
        InvalidateLayoutCache();
        RubberBandBorder.Visibility = Visibility.Collapsed;
        if (GridScrollViewer.IsMouseCaptured)
        {
            GridScrollViewer.ReleaseMouseCapture();
        }
    }

    /// <summary>
    /// マウスホイール操作を先行検知し、ドラッグ中は縦スクロール、通常時かつCtrlキー押下時はサムネイルのズームを実行します。
    /// </summary>
    private void OnGridPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // ドラッグ中またはラバーバンド選択中はCtrl押下時でもズームを抑止し、通常の縦スクロールを実行
        if (_isRubberBandActive || _isDragging || _isExternalDragOver)
        {
            HandleDragMouseWheel(e.Delta);
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && ViewModel != null)
        {
            if (e.Delta > 0)
            {
                if (ViewModel.CanZoomInThumbnail)
                {
                    ViewModel.ZoomInThumbnailCommand.Execute(null);
                }
            }
            else if (e.Delta < 0)
            {
                if (ViewModel.CanZoomOutThumbnail)
                {
                    ViewModel.ZoomOutThumbnailCommand.Execute(null);
                }
            }
            e.Handled = true;
        }
    }

    #endregion
}
