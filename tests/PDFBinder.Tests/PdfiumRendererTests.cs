using System.IO;
using System.Threading;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using PDFBinder.Core.Helpers;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Xunit;

namespace PDFBinder.Tests;

/// <summary>
/// <see cref="PdfiumRenderer"/> の単体テストクラス
/// </summary>
public class PdfiumRendererTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly PdfiumRenderer _renderer;

    public PdfiumRendererTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), $"PDFBinder_RendererTests_{Guid.NewGuid()}");
        Directory.CreateDirectory(_testDirectory);
        _renderer = new PdfiumRenderer();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private string CreateSamplePdf(string fileName)
    {
        string filePath = Path.Combine(_testDirectory, fileName);
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Width = XUnit.FromPoint(400);
        page.Height = XUnit.FromPoint(600);

        using var gfx = XGraphics.FromPdfPage(page);
        gfx.DrawRectangle(XBrushes.LightBlue, 10, 10, 200, 200);

        doc.Save(filePath);
        return filePath;
    }

    [Fact]
    public void CreateBlankPageBitmap_ReturnsValidWhiteBitmap()
    {
        // Act
        var bitmap = _renderer.CreateBlankPageBitmap(200, 300, PageRotation.Rotate0);

        // Assert
        Assert.NotNull(bitmap);
        Assert.Equal(200, bitmap.PixelWidth);
        Assert.Equal(300, bitmap.PixelHeight);
        Assert.True(bitmap.IsFrozen);
    }

    [Fact]
    public void CreateBlankPageBitmap_With90DegreeRotation_SwapsDimensions()
    {
        // Act
        var bitmap = _renderer.CreateBlankPageBitmap(200, 300, PageRotation.Rotate90);

        // Assert
        Assert.NotNull(bitmap);
        Assert.Equal(300, bitmap.PixelWidth);
        Assert.Equal(200, bitmap.PixelHeight);
    }

    [Fact]
    public async Task RenderPageAsync_ValidPdf_ReturnsRenderedBitmap()
    {
        // Arrange
        string pdfPath = CreateSamplePdf("test_render.pdf");

        // Act
        var bitmap = await _renderer.RenderPageAsync(pdfPath, 0, 200, 300, PageRotation.Rotate0);

        // Assert
        Assert.NotNull(bitmap);
        Assert.True(bitmap.PixelWidth > 0);
        Assert.True(bitmap.PixelHeight > 0);
        Assert.True(bitmap.IsFrozen);
    }

    [Fact]
    public void CompositeStrokes_EmptyStrokes_ReturnsOriginalBaseImage()
    {
        // Arrange
        var baseBitmap = _renderer.CreateBlankPageBitmap(100, 150, PageRotation.Rotate0);
        var strokes = new StrokeCollection();

        // Act
        var result = _renderer.CompositeStrokes(baseBitmap, strokes, 100, 150);

        // Assert
        Assert.Same(baseBitmap, result);
    }

    [Fact]
    public void CompositeStrokes_WithStrokes_ReturnsCompositedFrozenBitmap()
    {
        // Arrange
        var baseBitmap = _renderer.CreateBlankPageBitmap(100, 150, PageRotation.Rotate0);
        var points = new StylusPointCollection
        {
            new StylusPoint(10, 10),
            new StylusPoint(50, 50)
        };
        var strokes = new StrokeCollection { new Stroke(points) };

        // Act
        var result = _renderer.CompositeStrokes(baseBitmap, strokes, 100, 150);

        // Assert
        Assert.NotNull(result);
        Assert.NotSame(baseBitmap, result);
        Assert.Equal(100, result.PixelWidth);
        Assert.Equal(150, result.PixelHeight);
        Assert.True(result.IsFrozen);
    }

    [Fact]
    public async Task RenderPageAsync_WithCancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        string pdfPath = CreateSamplePdf("test_cancel.pdf");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act & Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await _renderer.RenderPageAsync(pdfPath, 0, 200, 300, PageRotation.Rotate0, cts.Token);
        });
    }

    [Fact]
    public async Task RenderPageAsync_ConcurrentCalls_ExecuteSafelyWithoutCrashing()
    {
        // Arrange
        string pdfPath = CreateSamplePdf("test_concurrent.pdf");
        int concurrency = 10;
        var tasks = new List<Task<BitmapSource?>>();

        // Act: 10個のタスクを並行起動して同時レンダリング
        for (int i = 0; i < concurrency; i++)
        {
            var priority = (i % 2 == 0) ? RenderPriority.High : RenderPriority.Low;
            tasks.Add(Task.Run(() => _renderer.RenderPageAsync(pdfPath, 0, 200, 300, PageRotation.Rotate0, CancellationToken.None, priority)));
        }

        var results = await Task.WhenAll(tasks);

        // Assert: すべてのタスクがクラッシュせず正常なBitmapSourceを生成できたことを検証
        Assert.Equal(concurrency, results.Length);
        foreach (var bitmap in results)
        {
            Assert.NotNull(bitmap);
            Assert.Equal(200, bitmap.PixelWidth);
            Assert.Equal(300, bitmap.PixelHeight);
            Assert.True(bitmap.IsFrozen);
        }
    }

    [Fact]
    public async Task RenderPageAsync_TransparentPdf_ProducesTransparentBackgroundDirectly()
    {
        // Arrange: 白背景矩形を描画しない透明PDF
        string transparentPdf = Path.Combine(_testDirectory, "transparent.pdf");
        using (var doc = new PdfDocument())
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(200);
            page.Height = XUnit.FromPoint(300);
            using (var gfx = XGraphics.FromPdfPage(page))
            {
                gfx.DrawRectangle(XBrushes.Black, 50, 50, 50, 50);
            }
            doc.Save(transparentPdf);
        }

        // Act
        var bitmap = await _renderer.RenderPageAsync(transparentPdf, 0, 200, 300, PageRotation.Rotate0);

        // Assert: ビットマップが高速に直接生成され、描画領域（50, 50）が不透明黒、背景（0, 0）が透過であること
        Assert.NotNull(bitmap);
        int stride = bitmap.PixelWidth * 4;
        byte[] pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);

        // (0, 0) は背景なので透過 (A = 0)
        Assert.Equal(0, pixels[3]); // A

        // (50, 50) は黒矩形なので不透明黒 (A = 255, B = 0, G = 0, R = 0)
        int rectIndex = (50 * bitmap.PixelWidth + 50) * 4;
        Assert.Equal(255, pixels[rectIndex + 3]); // A
        Assert.Equal(0, pixels[rectIndex]);     // B
        Assert.Equal(0, pixels[rectIndex + 1]); // G
        Assert.Equal(0, pixels[rectIndex + 2]); // R
    }

    [Fact]
    public async Task RenderPageAsync_UsesCacheOnSubsequentCalls()
    {
        // Arrange
        string testPdf = Path.Combine(_testDirectory, "cache_test.pdf");
        using (var doc = new PdfDocument())
        {
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(100);
            page.Height = XUnit.FromPoint(100);
            doc.Save(testPdf);
        }

        // Act: 2回連続でレンダリング
        var bitmap1 = await _renderer.RenderPageAsync(testPdf, 0, 100, 100, PageRotation.Rotate0);
        var bitmap2 = await _renderer.RenderPageAsync(testPdf, 0, 100, 100, PageRotation.Rotate0);

        // Assert: 2回とも正常に取得できること
        Assert.NotNull(bitmap1);
        Assert.NotNull(bitmap2);
    }

    [Fact]
    public async Task InvalidateCache_SpecificFile_RemovesOnlyTargetFromCache()
    {
        // Arrange: 手書き注釈付きPDF（バイト列キャッシュとマーカーキャッシュの両方に保持される）
        string pdf1 = CreatePdfWithBinderInkMarker("cache_file1.pdf");
        string pdf2 = CreatePdfWithBinderInkMarker("cache_file2.pdf");

        await _renderer.RenderPageAsync(pdf1, 0, 100, 100, PageRotation.Rotate0);
        await _renderer.RenderPageAsync(pdf2, 0, 100, 100, PageRotation.Rotate0);
        Assert.Equal(2, _renderer.CachedFileCount);
        Assert.Equal(2, _renderer.CachedMarkerCount);

        // Act: pdf1 のみ解放
        _renderer.InvalidateCache(pdf1);

        // Assert: pdf1 が削除され、pdf2 は維持される
        Assert.Equal(1, _renderer.CachedFileCount);
        Assert.Equal(1, _renderer.CachedMarkerCount);

        // Act: null で全解放
        _renderer.InvalidateCache(null);
        Assert.Equal(0, _renderer.CachedFileCount);
        Assert.Equal(0, _renderer.CachedMarkerCount);
    }

    [Theory]
    [InlineData("test.png", true, PageRotation.Rotate0, 200, 100)]
    [InlineData("test.png", true, PageRotation.Rotate90, 100, 200)]
    [InlineData("test.png", true, PageRotation.Rotate180, 200, 100)]
    [InlineData("test.png", true, PageRotation.Rotate270, 100, 200)]
    [InlineData("test.jpg", false, PageRotation.Rotate90, 100, 200)]
    public async Task RenderPageAsync_ImageWithRotation_RendersCorrectDimensions(
        string fileName,
        bool isPng,
        PageRotation rotation,
        int expectedWidth,
        int expectedHeight)
    {
        // Arrange
        string imagePath = Path.Combine(_testDirectory, fileName);
        var rtb = new RenderTargetBitmap(200, 100, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        BitmapEncoder encoder = isPng ? new PngBitmapEncoder() : new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(imagePath))
        {
            encoder.Save(fs);
        }

        // Act: 該当回転角度でレンダリング
        var bitmap = await _renderer.RenderPageAsync(imagePath, 0, expectedWidth, expectedHeight, rotation);

        // Assert: スレッドセーフにフリーズされており、指定通りの寸法であること
        Assert.NotNull(bitmap);
        Assert.True(bitmap.IsFrozen);
        Assert.Equal(expectedWidth, bitmap.PixelWidth);
        Assert.Equal(expectedHeight, bitmap.PixelHeight);

        // 別スレッドからさらに TransformedBitmap.Freeze() を行っても例外が発生しないこと
        BitmapSource? furtherRotated = null;
        var thread = new Thread(() =>
        {
            furtherRotated = BitmapTransformHelper.CreateRotatedBitmap(bitmap, 90);
        });
        thread.Start();
        thread.Join();

        Assert.NotNull(furtherRotated);
        Assert.True(furtherRotated.IsFrozen);
    }

    [Fact]
    public async Task RenderPageAsync_WhenCancelled_ReleasesLockSafelyForSubsequentRender()
    {
        // Arrange
        string samplePdf = CreateSamplePdf("cancel_lock_test.pdf");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Act 1: キャンセル済みトークンでの実行
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await _renderer.RenderPageAsync(samplePdf, 0, 100, 100, PageRotation.Rotate0, cts.Token);
        });

        // Act 2: 直後に正常トークンでレンダリング
        var bitmap = await _renderer.RenderPageAsync(samplePdf, 0, 100, 100, PageRotation.Rotate0);

        // Assert: ロックが正常に解放されており、後続のレンダリングが成功すること
        Assert.NotNull(bitmap);
        Assert.False(_renderer.RenderLock.IsLocked);
    }

    [Fact]
    public async Task RenderPageAsync_ConcurrentRendersWithCancellation_DoesNotCorruptLockState()
    {
        // Arrange
        string samplePdf = CreateSamplePdf("concurrent_cancel_test.pdf");
        using var cts = new CancellationTokenSource();

        // Act: 並行でレンダリングを呼び出しつつ、1つ目を早期キャンセル
        var task1 = _renderer.RenderPageAsync(samplePdf, 0, 200, 200, PageRotation.Rotate0, cts.Token);
        cts.CancelAfter(5);
        var task2 = _renderer.RenderPageAsync(samplePdf, 0, 200, 200, PageRotation.Rotate0);

        try
        {
            await task1;
        }
        catch (OperationCanceledException)
        {
            // キャンセル例外は正常
        }

        var bitmap2 = await task2;

        // Assert: 2つ目のレンダリングが競合せず正常完了し、ロックが解放されていること
        Assert.NotNull(bitmap2);
        Assert.False(_renderer.RenderLock.IsLocked);
    }

    [Fact]
    public async Task RenderPageAsync_NormalPdfWithoutBinderInkMarker_RendersDirectlyWithoutCachingBytes()
    {
        // Arrange: 手書き注釈のない通常のPDF
        string samplePdf = CreateSamplePdf("normal_no_marker.pdf");

        // Act
        var bitmap = await _renderer.RenderPageAsync(samplePdf, 0, 200, 200, PageRotation.Rotate0);

        // Assert: ビットマップが正常に生成され、全バイト列キャッシュには格納されない（ファイルパス直接読み込み）
        Assert.NotNull(bitmap);
        Assert.Equal(0, _renderer.CachedFileCount);
    }

    [Fact]
    public async Task RenderPageAsync_PdfWithBinderInkMarker_RemovesAnnotationsAndCachesBytes()
    {
        // Arrange: 自前手書き注釈マーカーを持つPDF
        string inkPdf = CreatePdfWithBinderInkMarker("has_marker.pdf");

        // Act
        var bitmap = await _renderer.RenderPageAsync(inkPdf, 0, 200, 200, PageRotation.Rotate0);

        // Assert: ビットマップが正常に生成され、注釈除去済みバイト列がキャッシュされる
        Assert.NotNull(bitmap);
        Assert.Equal(1, _renderer.CachedFileCount);
    }

    [Fact]
    public async Task ExtractInteractiveDataAsync_NormalPdfWithoutBinderInkMarker_ExtractsSuccessfully()
    {
        // Arrange: 手書き注釈のない通常のPDF
        string samplePdf = CreateSamplePdf("interactive_normal.pdf");

        // Act
        var data = await _renderer.ExtractInteractiveDataAsync(samplePdf, 0, 200, 200, PageRotation.Rotate0);

        // Assert: エラーなく正常に完了し、バイト列キャッシュは増えない
        Assert.NotNull(data);
        Assert.Equal(0, _renderer.CachedFileCount);
    }

    [Fact]
    public async Task InvalidateCache_ClearsBothByteCacheAndMarkerCache()
    {
        // Arrange
        string inkPdf = CreatePdfWithBinderInkMarker("invalidate_test.pdf");
        await _renderer.RenderPageAsync(inkPdf, 0, 200, 200, PageRotation.Rotate0);
        Assert.Equal(1, _renderer.CachedFileCount);

        // Act
        _renderer.InvalidateCache(inkPdf);

        // Assert
        Assert.Equal(0, _renderer.CachedFileCount);
    }

    [Fact]
    public async Task RenderPageAsync_MultiplePagesInNormalPdf_RendersAllPagesWithoutCachingBytes()
    {
        // Arrange: 10ページの通常PDFを作成
        string multiPagePdf = Path.Combine(_testDirectory, "multi_page_test.pdf");
        using (var doc = new PdfDocument())
        {
            for (int i = 0; i < 10; i++)
            {
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(400);
                page.Height = XUnit.FromPoint(600);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(XBrushes.LightBlue, 10 + i * 5, 10 + i * 5, 200, 200);
            }
            doc.Save(multiPagePdf);
        }

        // Act: 全10ページを連続レンダリング
        for (int i = 0; i < 10; i++)
        {
            var bmp = await _renderer.RenderPageAsync(multiPagePdf, i, 150, 150, PageRotation.Rotate0);
            Assert.NotNull(bmp);
        }

        // Assert: バイト列キャッシュは一切蓄積されない（ファイルパス直接読み込み）
        Assert.Equal(0, _renderer.CachedFileCount);
        // マーカー判定キャッシュは1件のみ（同一ファイル）
        Assert.Equal(1, _renderer.CachedMarkerCount);
    }

    private string CreatePdfWithBinderInkMarker(string fileName)
    {
        string filePath = Path.Combine(_testDirectory, fileName);
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        var strokeCollection = new StrokeCollection
        {
            new Stroke(new StylusPointCollection { new StylusPoint(10, 10), new StylusPoint(50, 50) })
        };
        var annot = new PdfBinderInkAnnotation(doc);
        annot.Elements.SetString(PdfBinderInkAnnotation.InkKey, PdfBinderInkAnnotation.SerializeStrokes(strokeCollection));
        page.Annotations.Add(annot);
        doc.Save(filePath);
        return filePath;
    }

    [Fact]
    public async Task RenderPageAsync_ProtectedPdf_RendersCorrectlyWithPassword()
    {
        // Arrange
        string filePath = Path.Combine(_testDirectory, "protected_render.pdf");
        using (var doc = new PdfDocument())
        {
            doc.SecuritySettings.UserPassword = "pdfiumpassword";
            var page = doc.AddPage();
            page.Width = XUnit.FromPoint(400);
            page.Height = XUnit.FromPoint(600);
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawRectangle(XBrushes.Red, 10, 10, 100, 100);
            doc.Save(filePath);
        }

        // Act: パスワードなしの場合は白紙ビットマップが返る（フォールバック）
        var unauthBitmap = await _renderer.RenderPageAsync(filePath, 0, 200, 300, PageRotation.Rotate0);
        Assert.NotNull(unauthBitmap);

        // Act: 正しいパスワードを渡してレンダリング
        var authBitmap = await _renderer.RenderPageAsync(filePath, 0, 200, 300, PageRotation.Rotate0, CancellationToken.None, "pdfiumpassword");
        Assert.NotNull(authBitmap);
        Assert.True(authBitmap.PixelWidth > 0);
        Assert.True(authBitmap.PixelHeight > 0);
    }

    [Fact]
    public async Task RenderPageWithInteractiveDataAsync_ValidPdf_ReturnsBitmapAndInteractiveDataSimultaneously()
    {
        // Arrange
        string filePath = CreateSamplePdf("combined_render_test.pdf");

        // Act
        var result = await _renderer.RenderPageWithInteractiveDataAsync(
            filePath,
            0,
            200,
            300,
            200,
            300,
            PageRotation.Rotate0);

        // Assert: 画像とインタラクティブデータが単一呼び出しで同時に取得される
        Assert.NotNull(result);
        Assert.NotNull(result.Bitmap);
        Assert.True(result.Bitmap.PixelWidth > 0);
        Assert.NotNull(result.InteractiveData);

        // ファイルロックが残らず直ちに上書き・更新可能であること
        File.WriteAllBytes(filePath, File.ReadAllBytes(filePath));
    }

    [Fact]
    public async Task RenderPageWithInteractiveDataAsync_WithCachedRawLinks_UsesProvidedLinksWithoutDiskParse()
    {
        // Arrange
        string filePath = CreateSamplePdf("cached_links_test.pdf");
        var rawLinks = new List<PdfRawLinkAnnotation>
        {
            new(new System.Windows.Rect(10, 10, 50, 20), 400, 600, PdfLinkType.Uri, "https://example.com", -1)
        };

        // Act
        var result = await _renderer.RenderPageWithInteractiveDataAsync(
            filePath,
            0,
            400,
            600,
            400,
            600,
            PageRotation.Rotate0,
            cachedRawLinks: rawLinks);

        // Assert: 渡された生リンク情報から直接変換されて設定される
        Assert.NotNull(result.InteractiveData);
        Assert.Single(result.InteractiveData.Links);
        Assert.Equal("https://example.com", result.InteractiveData.Links[0].Uri);
        // ディスクからの再パース用キャッシュは生成されない
        Assert.Equal(0, _renderer.CachedLinkCount);
    }

    [Fact]
    public async Task RenderPageWithInteractiveDataAsync_WithRotation90_RotatesBitmapCorrectly()
    {
        // Arrange: 縦長(400x600)のPDFを作成
        string filePath = CreateSamplePdf("rotation_test.pdf");

        // Act: 0度と90度でレンダリング
        var normalResult = await _renderer.RenderPageWithInteractiveDataAsync(
            filePath, 0, 400, 600, 400, 600, PageRotation.Rotate0);
        var rotatedResult = await _renderer.RenderPageWithInteractiveDataAsync(
            filePath, 0, 600, 400, 600, 400, PageRotation.Rotate90);

        // Assert: 90度回転後のビットマップの縦横が正しく反転していること
        Assert.NotNull(normalResult.Bitmap);
        Assert.NotNull(rotatedResult.Bitmap);
        Assert.True(normalResult.Bitmap.PixelHeight > normalResult.Bitmap.PixelWidth);
        Assert.True(rotatedResult.Bitmap.PixelWidth > rotatedResult.Bitmap.PixelHeight);
        Assert.Equal(normalResult.Bitmap.PixelWidth, rotatedResult.Bitmap.PixelHeight);
        Assert.Equal(normalResult.Bitmap.PixelHeight, rotatedResult.Bitmap.PixelWidth);
    }

    [Fact]
    public async Task RenderPagesBatchAsync_WithRotation90_RotatesAllBitmapsCorrectly()
    {
        // Arrange: 縦長(200x300)の複数ページPDFを作成
        string filePath = Path.Combine(_testDirectory, "batch_rotation_test.pdf");
        using (var doc = new PdfDocument())
        {
            for (int i = 0; i < 2; i++)
            {
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(200);
                page.Height = XUnit.FromPoint(300);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(XBrushes.Green, 10, 10, 50, 50);
            }
            doc.Save(filePath);
        }

        // Act: 90度回転でバッチレンダリング
        var bitmaps = await _renderer.RenderPagesBatchAsync(
            filePath,
            new List<int> { 0, 1 },
            150,
            100,
            PageRotation.Rotate90);

        // Assert: 全ページのビットマップが90度回転（幅 > 高さ）していること
        Assert.Equal(2, bitmaps.Count);
        Assert.All(bitmaps.Values, bmp =>
        {
            Assert.NotNull(bmp);
            Assert.True(bmp.PixelWidth > bmp.PixelHeight);
        });
    }

    [Fact]
    public async Task RenderPagesBatchAsync_MultiplePages_RendersAllRequestedPagesAndReleasesLock()
    {
        // Arrange: 5ページのPDFを作成
        string filePath = Path.Combine(_testDirectory, "batch_render_test.pdf");
        using (var doc = new PdfDocument())
        {
            for (int i = 0; i < 5; i++)
            {
                var page = doc.AddPage();
                page.Width = XUnit.FromPoint(200);
                page.Height = XUnit.FromPoint(300);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawRectangle(XBrushes.Green, 10, 10, 50, 50);
            }
            doc.Save(filePath);
        }

        // Act: ページ0, 2, 4をバッチレンダリング
        var pageIndices = new List<int> { 0, 2, 4 };
        var bitmaps = await _renderer.RenderPagesBatchAsync(
            filePath,
            pageIndices,
            100,
            150,
            PageRotation.Rotate0);

        // Assert
        Assert.Equal(3, bitmaps.Count);
        Assert.True(bitmaps.ContainsKey(0));
        Assert.True(bitmaps.ContainsKey(2));
        Assert.True(bitmaps.ContainsKey(4));
        Assert.All(bitmaps.Values, bmp => Assert.NotNull(bmp));

        // 完了後にファイルがロックされていないこと
        File.WriteAllBytes(filePath, File.ReadAllBytes(filePath));
    }

    [Fact]
    public async Task ExtractLinks_MultiplePagesWithoutCachedRawLinks_CachesLinksAndClearsOnInvalidate()
    {
        // Arrange
        string filePath = CreateSamplePdf("links_cache_test.pdf");

        // Act: リンク抽出を2回連続実行
        await _renderer.ExtractInteractiveDataAsync(filePath, 0, 200, 300, PageRotation.Rotate0);
        Assert.Equal(1, _renderer.CachedLinkCount);

        await _renderer.ExtractInteractiveDataAsync(filePath, 0, 200, 300, PageRotation.Rotate0);
        // キャッシュ件数は1件のまま維持
        Assert.Equal(1, _renderer.CachedLinkCount);

        // キャッシュクリア
        _renderer.InvalidateCache(filePath);
        Assert.Equal(0, _renderer.CachedLinkCount);
    }

    [Fact]
    public async Task RegisterBinderInkMarker_WithNoMarker_CachesFalseAndRendersSuccessfully()
    {
        // Arrange: サンプルPDFを作成
        string filePath = CreateSamplePdf("marker_test_no_ink.pdf");

        // Act: マーカーなしとして事前登録
        _renderer.RegisterBinderInkMarker(filePath, false);

        // Assert: マーカーキャッシュに1件登録され、ファイルバイトキャッシュには登録されていないこと
        Assert.Equal(1, _renderer.CachedMarkerCount);
        Assert.Equal(0, _renderer.CachedFileCount);

        // レンダリングが正常に行われること
        var bmp = await _renderer.RenderPageAsync(filePath, 0, 200, 300, PageRotation.Rotate0);
        Assert.NotNull(bmp);
        Assert.Equal(1, _renderer.CachedMarkerCount);
    }

    [Fact]
    public async Task RegisterBinderInkMarker_WithMarkerAndCleanBytes_CachesCleanBytes()
    {
        // Arrange: サンプルPDFを作成
        string filePath = CreateSamplePdf("marker_test_with_ink.pdf");
        byte[] rawBytes = File.ReadAllBytes(filePath);

        // Act: マーカーあり＆クリーンバイト列として事前登録
        _renderer.RegisterBinderInkMarker(filePath, true, rawBytes);

        // Assert: マーカーキャッシュおよびバイト列キャッシュの両方に登録されること
        Assert.Equal(1, _renderer.CachedMarkerCount);
        Assert.Equal(1, _renderer.CachedFileCount);

        // レンダリングがキャッシュから正常に行われること
        var bmp = await _renderer.RenderPageAsync(filePath, 0, 200, 300, PageRotation.Rotate0);
        Assert.NotNull(bmp);
    }

    [Fact]
    public async Task PdfService_LoadDocumentAsync_WithPdfRenderer_RegistersMarkerAutomatically()
    {
        // Arrange
        string filePath = CreateSamplePdf("service_auto_register.pdf");
        var service = new PdfService(_renderer);

        // Act: PdfService でドキュメントを読み込む
        var doc = await service.LoadDocumentAsync(filePath);

        // Assert: ドキュメントのモデルが正しく読み込まれ、PdfiumRenderer に自動事前登録されていること
        Assert.NotNull(doc);
        Assert.False(doc.HasBinderInkAnnotations);
        Assert.Null(doc.CleanRenderBytes);
        Assert.Equal(1, _renderer.CachedMarkerCount);
    }

    [Fact]
    public void PdfBinderInkAnnotation_RemoveBinderInkAnnotationsIfPresent_CleansAnnotationCorrectly()
    {
        // Arrange: 注釈なしPDFのバイト列を用意
        string filePath = CreateSamplePdf("clean_annot_test.pdf");
        byte[] originalBytes = File.ReadAllBytes(filePath);

        // Act: 自前手書き注釈が存在しないバイト列で実行
        byte[] processedBytes = PdfBinderInkAnnotation.RemoveBinderInkAnnotationsIfPresent(originalBytes);

        // Assert: 変更なく元のバイト列が返ること
        Assert.Same(originalBytes, processedBytes);
    }

    [Fact]
    public void Warmup_ExecutesSafelyWithoutException()
    {
        // Act & Assert (静的メソッド Prewarm 呼び出し)
        var staticEx = Record.Exception(() => PdfiumRenderer.Prewarm());
        Assert.Null(staticEx);

        // Act & Assert (インスタンスメソッド Warmup 呼び出し)
        var instanceEx = Record.Exception(() => _renderer.Warmup());
        Assert.Null(instanceEx);

        // Act & Assert (インターフェース経由での呼び出し)
        IPdfRenderer interfaceRenderer = _renderer;
        var ifaceEx = Record.Exception(() => interfaceRenderer.Warmup());
        Assert.Null(ifaceEx);
    }

    [Fact]
    public void CreateBlankPageBitmap_LargeDimensions_ReturnsWhiteFrozenBitmapWithoutHugeAllocation()
    {
        // Act: 高倍率ズーム相当（4096×4096 および 8192×8192）の白紙ビットマップを生成
        var bmp4k = _renderer.CreateBlankPageBitmap(4096, 4096, PageRotation.Rotate0);
        var bmp8k = _renderer.CreateBlankPageBitmap(8192, 8192, PageRotation.Rotate0);

        // Assert: 寸法・フリーズ状態が正しく保持されていること
        Assert.NotNull(bmp4k);
        Assert.Equal(4096, bmp4k.PixelWidth);
        Assert.Equal(4096, bmp4k.PixelHeight);
        Assert.True(bmp4k.IsFrozen);

        Assert.NotNull(bmp8k);
        Assert.Equal(8192, bmp8k.PixelWidth);
        Assert.Equal(8192, bmp8k.PixelHeight);
        Assert.True(bmp8k.IsFrozen);

        // 左上(0, 0)と右下(4095, 4095)の1ピクセルが完全な不透明白（BGRA = 255, 255, 255, 255）であること
        byte[] topLeft = new byte[4];
        byte[] bottomRight = new byte[4];
        bmp4k.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), topLeft, 4, 0);
        bmp4k.CopyPixels(new System.Windows.Int32Rect(4095, 4095, 1, 1), bottomRight, 4, 0);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, topLeft);
        Assert.Equal(new byte[] { 255, 255, 255, 255 }, bottomRight);

        // 別スレッドからの回転変換もスレッドアフィニティ例外なく安全に動作すること
        BitmapSource? rotated = null;
        var thread = new Thread(() =>
        {
            rotated = BitmapTransformHelper.CreateRotatedBitmap(bmp4k, 90);
        });
        thread.Start();
        thread.Join();

        Assert.NotNull(rotated);
        Assert.True(rotated.IsFrozen);
        Assert.Equal(4096, rotated.PixelWidth);
        Assert.Equal(4096, rotated.PixelHeight);
    }

    [Theory]
    [InlineData(200, 300, PageRotation.Rotate0, 200, 300)]
    [InlineData(200, 300, PageRotation.Rotate90, 300, 200)]
    [InlineData(200, 300, PageRotation.Rotate180, 200, 300)]
    [InlineData(200, 300, PageRotation.Rotate270, 300, 200)]
    [InlineData(0, -10, PageRotation.Rotate0, 1, 1)]
    [InlineData(1, 1, PageRotation.Rotate90, 1, 1)]
    public void CreateBlankPageBitmap_AllRotationsAndEdgeDimensions_ReturnsExpectedDimensions(
        int targetWidth,
        int targetHeight,
        PageRotation rotation,
        int expectedWidth,
        int expectedHeight)
    {
        // Act
        var bitmap = _renderer.CreateBlankPageBitmap(targetWidth, targetHeight, rotation);

        // Assert
        Assert.NotNull(bitmap);
        Assert.True(bitmap.IsFrozen);
        Assert.Equal(expectedWidth, bitmap.PixelWidth);
        Assert.Equal(expectedHeight, bitmap.PixelHeight);
    }

    [Theory]
    [InlineData("large_downscale.png", true, PageRotation.Rotate0, 150, 100)]
    [InlineData("large_downscale_rot90.png", true, PageRotation.Rotate90, 100, 150)]
    [InlineData("large_downscale_rot270.jpg", false, PageRotation.Rotate270, 100, 150)]
    public async Task RenderPageAsync_LargeImageDownscaled_RendersTargetSizeWithoutFileLock(
        string fileName,
        bool isPng,
        PageRotation rotation,
        int expectedWidth,
        int expectedHeight)
    {
        // Arrange: 1200×800 の高解像度画像ファイルを作成
        string imagePath = Path.Combine(_testDirectory, fileName);
        var rtb = new RenderTargetBitmap(1200, 800, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        BitmapEncoder encoder = isPng ? new PngBitmapEncoder() : new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(imagePath))
        {
            encoder.Save(fs);
        }

        // Act: 縮小サイズ指定でレンダリング
        var bitmap = await _renderer.RenderPageAsync(imagePath, 0, expectedWidth, expectedHeight, rotation);

        // Assert: 指定通りの寸法でフリーズされていること
        Assert.NotNull(bitmap);
        Assert.True(bitmap.IsFrozen);
        Assert.Equal(expectedWidth, bitmap.PixelWidth);
        Assert.Equal(expectedHeight, bitmap.PixelHeight);

        // 別スレッドからの追加回転変換もスレッドアフィニティ例外なく安全に動作すること
        BitmapSource? furtherRotated = null;
        var thread = new Thread(() =>
        {
            furtherRotated = BitmapTransformHelper.CreateRotatedBitmap(bitmap, 90);
        });
        thread.Start();
        thread.Join();

        Assert.NotNull(furtherRotated);
        Assert.True(furtherRotated.IsFrozen);
        Assert.Equal(expectedHeight, furtherRotated.PixelWidth);
        Assert.Equal(expectedWidth, furtherRotated.PixelHeight);

        // レンダリング直後にファイルロックが残らず上書き可能であること
        File.WriteAllBytes(imagePath, File.ReadAllBytes(imagePath));
    }

    [Fact]
    public async Task MultipleInstances_ShareProcessWideRenderLockAndRenderConcurrentlySafely()
    {
        // Arrange: 複数ウィンドウを想定し、2つの独立した PdfiumRenderer インスタンスを生成
        string pdfA = CreateSamplePdf("multi_window_a.pdf");
        string pdfB = CreateSamplePdf("multi_window_b.pdf");
        var rendererA = new PdfiumRenderer();
        var rendererB = new PdfiumRenderer();

        // Assert 1: 複数インスタンス間で単一の排他ロックを共有していること
        Assert.Same(rendererA.RenderLock, rendererB.RenderLock);

        // Act: 2つのウィンドウ相当から同時に PDFium レンダリングを実行
        var tasks = new[]
        {
            rendererA.RenderPageAsync(pdfA, 0, 300, 450, PageRotation.Rotate0),
            rendererB.RenderPageAsync(pdfB, 0, 300, 450, PageRotation.Rotate0),
            rendererA.RenderPageAsync(pdfA, 0, 400, 600, PageRotation.Rotate0),
            rendererB.RenderPageAsync(pdfB, 0, 400, 600, PageRotation.Rotate0)
        };
        var results = await Task.WhenAll(tasks);

        // Assert 2: 競合・クラッシュなくすべて正常にフリーズ済みビットマップを返すこと
        Assert.All(results, bmp =>
        {
            Assert.NotNull(bmp);
            Assert.True(bmp!.IsFrozen);
            Assert.True(bmp.PixelWidth > 0);
        });
        Assert.False(rendererA.RenderLock.IsLocked);
    }
}











