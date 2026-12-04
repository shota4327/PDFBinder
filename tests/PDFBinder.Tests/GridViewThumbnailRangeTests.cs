#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFBinder.App.Helpers;
using PDFBinder.App.ViewModels;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;
using Xunit;

namespace PDFBinder.Tests;

/// <summary>
/// グリッドビューにおけるサムネイル生成範囲限定（表示範囲および前後15ページ）の単体テスト
/// </summary>
public class GridViewThumbnailRangeTests
{
    private sealed class DummyPdfRenderer : IPdfRenderer
    {
        private readonly int _renderDelayMs;
        public List<int> RenderedPageIndices { get; } = new();

        public DummyPdfRenderer(int renderDelayMs = 0)
        {
            _renderDelayMs = renderDelayMs;
        }

        public Task<BitmapSource?> RenderPageAsync(
            string? filePath,
            int pageIndex,
            int targetWidth,
            int targetHeight,
            PageRotation rotation,
            CancellationToken cancellationToken = default)
            => RenderPageAsync(filePath, pageIndex, targetWidth, targetHeight, rotation, cancellationToken, RenderPriority.Normal);

        public async Task<BitmapSource?> RenderPageAsync(
            string? filePath,
            int pageIndex,
            int targetWidth,
            int targetHeight,
            PageRotation rotation,
            CancellationToken cancellationToken,
            RenderPriority priority)
        {
            if (_renderDelayMs > 0)
            {
                await Task.Delay(_renderDelayMs, cancellationToken);
            }

            cancellationToken.ThrowIfCancellationRequested();
            lock (RenderedPageIndices)
            {
                RenderedPageIndices.Add(pageIndex);
            }
            return CreateDummyBitmap(targetWidth, targetHeight);
        }

        public BitmapSource CreateBlankPageBitmap(int targetWidth, int targetHeight, PageRotation rotation)
            => CreateDummyBitmap(targetWidth, targetHeight);

        public BitmapSource CompositeStrokes(
            BitmapSource baseImage,
            StrokeCollection strokes,
            double originalWidth,
            double originalHeight)
            => baseImage;

        public Task<PageInteractiveData> ExtractInteractiveDataAsync(
            string? filePath,
            int pageIndex,
            double displayWidth,
            double displayHeight,
            PageRotation rotation,
            CancellationToken cancellationToken = default)
            => Task.FromResult(new PageInteractiveData(
                Array.Empty<PdfTextCharacter>(),
                Array.Empty<PdfLinkAnnotation>(),
                rotation));

        public static BitmapSource CreateDummyBitmap(int width = 16, int height = 16)
        {
            int w = Math.Max(1, width);
            int h = Math.Max(1, height);
            var bitmap = BitmapSource.Create(
                w, h, 96, 96,
                PixelFormats.Bgra32, null,
                new byte[w * h * 4], w * 4);
            bitmap.Freeze();
            return bitmap;
        }
    }

    private static MainViewModel CreateGridViewModel(int pageCount, IPdfRenderer? renderer = null)
    {
        var vm = new MainViewModel(pdfRenderer: renderer ?? new DummyPdfRenderer());
        vm.IsDetailViewActive = false;

        for (int i = 0; i < pageCount; i++)
        {
            vm.Document.Pages.Add(new PdfPageModel
            {
                PageNumber = i + 1,
                SourceFilePath = @"C:\dummy.pdf",
                OriginalPageIndex = i
            });
        }

        return vm;
    }

    #region ThumbnailGridLayoutCalculator.CalculateVisibleRange テスト

    [Fact]
    public void CalculateVisibleRange_EmptyLayout_ReturnsMinusOneTuple()
    {
        var layout = ThumbnailGridLayoutCalculator.Build(
            Array.Empty<PageSizeMetric>(),
            availableWidth: 1000.0,
            thumbnailSize: 220.0);

        var (first, last) = layout.CalculateVisibleRange(0.0, 600.0);

        Assert.Equal(-1, first);
        Assert.Equal(-1, last);
    }

    [Fact]
    public void CalculateVisibleRange_TopMiddleBottom_ReturnsExactVisibleRowsWithoutBuffer()
    {
        // 4列/行（アイテム幅 250、利用可能幅 1000）、40ページ = 10行
        var pages = Enumerable.Repeat(new PageSizeMetric(600, 800), 40).ToList();
        var layout = ThumbnailGridLayoutCalculator.Build(pages, availableWidth: 1000.0, thumbnailSize: 220.0);
        Assert.Equal(10, layout.Rows.Count);
        double rowHeight = layout.Rows[0].Bottom - layout.Rows[0].Top;

        // 先頭（0〜1行目表示）
        var topRange = layout.CalculateVisibleRange(0.0, rowHeight * 1.5);
        Assert.Equal((0, 7), topRange);

        // 中央（3行目〜4行目表示）
        var midRange = layout.CalculateVisibleRange(rowHeight * 3.1, rowHeight * 1.2);
        Assert.Equal((12, 19), midRange);

        // 末尾（8行目〜9行目表示）
        var bottomRange = layout.CalculateVisibleRange(rowHeight * 8.1, rowHeight * 2.0);
        Assert.Equal((32, 39), bottomRange);
    }

    [Fact]
    public void CalculateVisibleRange_ZeroViewportHeight_UsesFallbackRange()
    {
        var pages = Enumerable.Repeat(new PageSizeMetric(600, 800), 40).ToList();
        var layout = ThumbnailGridLayoutCalculator.Build(pages, availableWidth: 1000.0, thumbnailSize: 220.0);

        var (first, last) = layout.CalculateVisibleRange(0.0, 0.0);

        Assert.Equal(0, first);
        Assert.True(last >= 0 && last < 40);
    }

    #endregion

    #region MainViewModel.GetGridViewTargetPages テスト

    [Fact]
    public void GetGridViewTargetPages_EmptyDocument_ReturnsEmpty()
    {
        var vm = new MainViewModel();
        var targets = vm.GetGridViewTargetPages(0, 10);
        Assert.Empty(targets);
    }

    [Fact]
    public void GetGridViewTargetPages_MiddleRange_LimitsToVisiblePlusMinus15PagesInPriorityOrder()
    {
        // Arrange: 100ページ、表示範囲 [50..59] -> 対象は [35..74] の40ページ
        var vm = CreateGridViewModel(100);

        // Act
        var targets = vm.GetGridViewTargetPages(50, 59);

        // Assert: 合計40ページ、0..34 および 75..99 は含まれない
        Assert.Equal(40, targets.Count);

        var expectedOrder = new List<int>();
        // 第1優先: 画面内 50..59 を昇順
        for (int i = 50; i <= 59; i++) expectedOrder.Add(i);
        // 第2優先: 前後15ページを距離順（前方→後方交互）
        for (int d = 1; d <= 15; d++)
        {
            expectedOrder.Add(59 + d);
            expectedOrder.Add(50 - d);
        }

        Assert.Equal(expectedOrder, targets.Select(p => p.OriginalPageIndex).ToList());
    }

    [Fact]
    public void GetGridViewTargetPages_BoundaryRangesAndSmallDocument_ClampsSafely()
    {
        // 先頭境界: 100ページで [0..4] -> [0..19]
        var vmLarge = CreateGridViewModel(100);
        var headTargets = vmLarge.GetGridViewTargetPages(0, 4);
        Assert.Equal(20, headTargets.Count);
        Assert.Equal(Enumerable.Range(0, 20), headTargets.Select(p => p.OriginalPageIndex).OrderBy(x => x));

        // 末尾境界: 100ページで [95..99] -> [80..99]
        var tailTargets = vmLarge.GetGridViewTargetPages(95, 99);
        Assert.Equal(20, tailTargets.Count);
        Assert.Equal(Enumerable.Range(80, 20), tailTargets.Select(p => p.OriginalPageIndex).OrderBy(x => x));

        // 15ページ未満の少数ドキュメント: 全ページ対象
        var vmSmall = CreateGridViewModel(8);
        var smallTargets = vmSmall.GetGridViewTargetPages(2, 5);
        Assert.Equal(8, smallTargets.Count);
        Assert.Equal(new[] { 2, 3, 4, 5, 6, 1, 7, 0 }, smallTargets.Select(p => p.OriginalPageIndex).ToArray());
    }

    [Fact]
    public void GetGridViewTargetPages_SkipsGeneratedAndIncludesDirtyPages()
    {
        var vm = CreateGridViewModel(50);
        var dummyBitmap = DummyPdfRenderer.CreateDummyBitmap();

        // 20..24 が表示範囲 -> 5..39 が候補
        for (int i = 5; i <= 39; i++)
        {
            vm.Document.Pages[i].Thumbnail = dummyBitmap;
        }
        // 18ページ目と22ページ目だけDirtyにする
        vm.Document.Pages[18].IsThumbnailDirty = true;
        vm.Document.Pages[22].IsThumbnailDirty = true;
        // 30ページ目だけ未生成にする
        vm.Document.Pages[30].Thumbnail = null;

        var targets = vm.GetGridViewTargetPages(20, 24);

        // 画面内Dirty(22) -> 距離1..15で近い順: +6(30) vs -2(18) -> 距離2の18が先、距離6の30が後
        Assert.Equal(new[] { 22, 18, 30 }, targets.Select(p => p.OriginalPageIndex).ToArray());
    }

    #endregion

    #region UpdateGridVisibleRange / EnsureThumbnailsGeneratedAsync 結合動作テスト

    [Fact]
    public async Task UpdateGridVisibleRange_LargeDocument_GeneratesOnlyTargetWindow()
    {
        // Arrange: 100ページのドキュメントで表示範囲 [40..44] を指定 -> [25..59] のみ生成されるべき
        var renderer = new DummyPdfRenderer();
        var vm = CreateGridViewModel(100, renderer);

        // Act
        await vm.UpdateGridVisibleRange(40, 44, debounceMs: 0);

        // Assert
        for (int i = 0; i < 100; i++)
        {
            if (i >= 25 && i <= 59)
            {
                Assert.NotNull(vm.Document.Pages[i].Thumbnail);
            }
            else
            {
                Assert.Null(vm.Document.Pages[i].Thumbnail);
            }
        }
    }

    [Fact]
    public async Task UpdateGridVisibleRange_ScrollToNewPosition_GeneratesNewWindowPages()
    {
        // Arrange
        var renderer = new DummyPdfRenderer();
        var vm = CreateGridViewModel(100, renderer);

        await vm.UpdateGridVisibleRange(0, 4, debounceMs: 0);
        Assert.NotNull(vm.Document.Pages[19].Thumbnail);
        Assert.Null(vm.Document.Pages[60].Thumbnail);

        // Act: [75..79] へスクロール -> [60..94] が追加生成される
        await vm.UpdateGridVisibleRange(75, 79, debounceMs: 0);

        // Assert
        for (int i = 60; i <= 94; i++)
        {
            Assert.NotNull(vm.Document.Pages[i].Thumbnail);
        }
        // 中間の遠いページ（20..59）および末尾範囲外（95..99）は未生成のまま
        for (int i = 20; i <= 59; i++)
        {
            Assert.Null(vm.Document.Pages[i].Thumbnail);
        }
        for (int i = 95; i < 100; i++)
        {
            Assert.Null(vm.Document.Pages[i].Thumbnail);
        }
    }

    [Fact]
    public async Task UpdateGridVisibleRange_RapidScrollingWithDebounce_CancelsIntermediateAndGeneratesLatestOnly()
    {
        // Arrange
        var renderer = new DummyPdfRenderer();
        var vm = CreateGridViewModel(120, renderer);

        // Act: 高速スクロールを模倣して連続更新し、最後のタスクのみ完了待機
        _ = vm.UpdateGridVisibleRange(0, 3, debounceMs: 120);
        await Task.Delay(20);
        _ = vm.UpdateGridVisibleRange(35, 38, debounceMs: 120);
        await Task.Delay(20);
        var finalTask = vm.UpdateGridVisibleRange(90, 93, debounceMs: 80);

        await finalTask;

        // Assert: 中間範囲 [0..18] や [20..53] はデバウンスによりキャンセルされ未生成、最終範囲 [75..108] のみ生成
        Assert.Null(vm.Document.Pages[0].Thumbnail);
        Assert.Null(vm.Document.Pages[36].Thumbnail);
        for (int i = 75; i <= 108; i++)
        {
            Assert.NotNull(vm.Document.Pages[i].Thumbnail);
        }
        Assert.Null(vm.Document.Pages[109].Thumbnail);
    }

    #endregion
}
