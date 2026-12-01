using System.IO;
using System.Windows.Ink;
using System.Windows.Input;
using PDFBinder.Core.Exceptions;
using PDFBinder.Core.Helpers;
using PDFBinder.Core.Models;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace PDFBinder.Core.Services;

/// <summary>
/// PDFの読み込み・構造編集・結合・分割・保存を提供するサービス実装
/// </summary>
public class PdfService : IPdfService
{
    private readonly IPdfRenderer? _pdfRenderer;

    /// <summary>
    /// 新しい <see cref="PdfService"/> クラスのインスタンスを初期化します。
    /// </summary>
    /// <param name="pdfRenderer">レンダリングサービス（省略可能）。連携することでPDF読み込み時にマーカー情報を自動事前登録します。</param>
    public PdfService(IPdfRenderer? pdfRenderer = null)
    {
        _pdfRenderer = pdfRenderer;
    }

    /// <inheritdoc/>
    public Task<PdfDocumentModel> LoadDocumentAsync(string filePath) => LoadDocumentAsync(filePath, null);

    /// <inheritdoc/>
    public async Task<PdfDocumentModel> LoadDocumentAsync(string filePath, string? password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("指定されたPDFファイルが見つかりません。", filePath);
        }

        byte[] fileBytes = await File.ReadAllBytesAsync(filePath);
        var model = await Task.Run(() => ParseDocumentModel(filePath, fileBytes, password));
        if (!string.IsNullOrEmpty(model.FilePath))
        {
            _pdfRenderer?.RegisterBinderInkMarker(model.FilePath, model.HasBinderInkAnnotations, model.CleanRenderBytes);
        }
        return model;
    }

    /// <summary>
    /// PDFバイト列からドキュメントモデルを解析・構築します（バックグラウンド処理用）。
    /// </summary>
    private static PdfDocumentModel ParseDocumentModel(string filePath, byte[] fileBytes, string? password = null)
    {
        using var stream = new MemoryStream(fileBytes);
        PdfDocument pdfDoc;
        try
        {
            pdfDoc = string.IsNullOrEmpty(password)
                ? PdfReader.Open(stream, PdfDocumentOpenMode.Import)
                : PdfReader.Open(stream, password, PdfDocumentOpenMode.Import);
        }
        catch (PdfReaderException ex)
        {
            throw new PdfPasswordRequiredException(
                "パスワードで保護されたPDFです。開くにはパスワードを入力してください。",
                filePath: filePath,
                isInvalidPassword: !string.IsNullOrEmpty(password),
                innerException: ex);
        }

        using (pdfDoc)
        {
            var (initialPageLayout, readingDirection) = PdfMetadataHelper.ReadDisplaySettings(pdfDoc);
            var model = new PdfDocumentModel
            {
                FilePath = filePath,
                DocumentPassword = password,
                IsModified = false,
                InitialPageLayout = initialPageLayout,
                ReadingDirection = readingDirection
            };

            var pages = new List<PdfPageModel>(pdfDoc.PageCount);
            for (int i = 0; i < pdfDoc.PageCount; i++)
            {
                var pdfPage = pdfDoc.Pages[i];
                var pageRotation = PageRotationExtensions.FromDegrees(pdfPage.Rotate);
                var rawLinks = PdfLinkHelper.ExtractRawLinks(pdfPage, pdfDoc);
                var pageModel = new PdfPageModel
                {
                    SourceFilePath = filePath,
                    SourcePassword = password,
                    OriginalPageIndex = i,
                    Width = GetEffectivePageSize(pdfPage).Width,
                    Height = GetEffectivePageSize(pdfPage).Height,
                    OriginalRotation = pageRotation,
                    Rotation = pageRotation,
                    RawLinks = rawLinks
                };
                RestoreInkStrokesIfPresent(pdfPage, pageModel);
                if (pageModel.InkStrokes.Count > 0)
                {
                    pageModel.HasSourceBinderInkAnnotation = true;
                    model.HasBinderInkAnnotations = true;
                }
                pages.Add(pageModel);
            }

            model.AddPagesRange(pages);

            if (model.HasBinderInkAnnotations)
            {
                model.CleanRenderBytes = PdfBinderInkAnnotation.RemoveBinderInkAnnotationsIfPresent(fileBytes, password);
            }

            model.ResetModifiedState();
            return model;
        }
    }

    /// <inheritdoc/>
    public Task AppendDocumentAsync(PdfDocumentModel targetDoc, string filePath, int insertIndex = -1)
        => AppendDocumentAsync(targetDoc, filePath, insertIndex, null);

    /// <inheritdoc/>
    public async Task AppendDocumentAsync(PdfDocumentModel targetDoc, string filePath, int insertIndex, string? password)
    {
        ArgumentNullException.ThrowIfNull(targetDoc);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var importedDoc = await LoadDocumentAsync(filePath, password);
        int targetIndex = (insertIndex < 0 || insertIndex > targetDoc.Pages.Count)
            ? targetDoc.Pages.Count
            : insertIndex;

        var pagesToInsert = importedDoc.Pages.ToList();
        importedDoc.Clear();
        targetDoc.InsertPagesRange(targetIndex, pagesToInsert);
    }

    /// <inheritdoc/>
    public PdfPageModel CreateBlankPage(double width = 595.28, double height = 841.89)
    {
        return new PdfPageModel
        {
            SourceFilePath = null,
            OriginalPageIndex = -1,
            Width = width,
            Height = height,
            Rotation = PageRotation.Rotate0
        };
    }

    /// <inheritdoc/>
    public async Task SaveDocumentAsync(PdfDocumentModel doc, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        // 一時ファイルパスに安全に保存
        string tempPath = Path.Combine(
            Path.GetDirectoryName(outputPath) ?? Path.GetTempPath(),
            $"{Guid.NewGuid()}.tmp");

        try
        {
            await Task.Run(() => BuildAndSavePdf(doc.Pages, tempPath, doc.DocumentPassword));
            SafeReplaceFile(tempPath, outputPath);
            doc.FilePath = outputPath;

            // 保存後のファイル構成に合わせて全ページの参照元情報を再インデックス
            for (int i = 0; i < doc.Pages.Count; i++)
            {
                var page = doc.Pages[i];
                page.SourceFilePath = outputPath;
                page.SourcePassword = doc.DocumentPassword;
                page.OriginalPageIndex = i;
                page.OriginalRotation = page.Rotation;
            }

            doc.ResetModifiedState();
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    /// <inheritdoc/>
    public Task ExportPagesAsync(IEnumerable<PdfPageModel> pages, string outputPath)
        => ExportPagesAsync(pages, outputPath, null);

    /// <inheritdoc/>
    public async Task ExportPagesAsync(IEnumerable<PdfPageModel> pages, string outputPath, string? password)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var pageList = pages.ToList();
        if (pageList.Count == 0)
        {
            throw new InvalidOperationException("エクスポートするページが指定されていません。");
        }

        // 引数で明示的に指定されていない場合、含まれるページのSourcePasswordがあればそれを継承
        string? effectivePassword = password ?? pageList.FirstOrDefault(p => !string.IsNullOrEmpty(p.SourcePassword))?.SourcePassword;

        await Task.Run(() => BuildAndSavePdf(pageList, outputPath, effectivePassword));
    }

    /// <inheritdoc/>
    public async Task<int> SplitAllPagesAsync(PdfDocumentModel doc, string outputDirectory, string baseFileName)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        if (!Directory.Exists(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        string cleanBaseName = Path.GetFileNameWithoutExtension(baseFileName);
        int count = 0;

        for (int i = 0; i < doc.Pages.Count; i++)
        {
            var singlePage = new[] { doc.Pages[i] };
            string outFileName = $"{cleanBaseName}_page_{i + 1:D3}.pdf";
            string outPath = Path.Combine(outputDirectory, outFileName);

            await ExportPagesAsync(singlePage, outPath, doc.DocumentPassword);
            count++;
        }

        return count;
    }

    /// <summary>
    /// ページリストから新しいPDFドキュメントを構築し指定パスに書き出します。
    /// </summary>
    private void BuildAndSavePdf(IEnumerable<PdfPageModel> pages, string destinationPath, string? password = null)
    {
        using var outputDoc = new PdfDocument();
        if (!string.IsNullOrEmpty(password))
        {
            outputDoc.SecuritySettings.UserPassword = password;
        }
        var sourceCache = new Dictionary<string, PdfDocument>();

        try
        {
            foreach (var pageModel in pages)
            {
                AppendPageToDocument(outputDoc, pageModel, sourceCache);
            }
            var pageList = pages as IReadOnlyList<PdfPageModel> ?? pages.ToList();
            PdfMetadataHelper.TransferMetadata(outputDoc, pageList, sourceCache);
            outputDoc.Save(destinationPath);
        }
        finally
        {
            foreach (var doc in sourceCache.Values)
            {
                doc.Dispose();
            }
        }
    }

    /// <summary>
    /// 単一ページモデルを構築中のPDFドキュメントに追加し、回転および手書きを描画します。
    /// </summary>
    private void AppendPageToDocument(
        PdfDocument outputDoc,
        PdfPageModel pageModel,
        Dictionary<string, PdfDocument> sourceCache)
    {
        PdfPage destPage;

        if (pageModel.IsBlankPage)
        {
            destPage = outputDoc.AddPage();
            destPage.Width = XUnit.FromPoint(pageModel.Width);
            destPage.Height = XUnit.FromPoint(pageModel.Height);
        }
        else
        {
            string sourcePath = pageModel.SourceFilePath!;
            string cacheKey = $"{sourcePath}::{pageModel.SourcePassword}";
            if (!sourceCache.TryGetValue(cacheKey, out var sourceDoc))
            {
                byte[] bytes = File.ReadAllBytes(sourcePath);
                var stream = new MemoryStream(bytes);
                sourceDoc = string.IsNullOrEmpty(pageModel.SourcePassword)
                    ? PdfReader.Open(stream, PdfDocumentOpenMode.Import)
                    : PdfReader.Open(stream, pageModel.SourcePassword, PdfDocumentOpenMode.Import);
                sourceCache[cacheKey] = sourceDoc;
            }

            destPage = outputDoc.AddPage(sourceDoc.Pages[pageModel.OriginalPageIndex]);
        }

        destPage.Rotate = (int)pageModel.Rotation;
        AttachInkAnnotationToPage(outputDoc, destPage, pageModel.InkStrokes, pageModel.Rotation);
    }

    /// <summary>
    /// PDFページに手書き注釈を設定します。既存の自前注釈はクリーンアップし、最新ストロークが存在する場合は新設します。
    /// </summary>
    internal static void AttachInkAnnotationToPage(
        PdfDocument outputDoc,
        PdfPage page,
        StrokeCollection? strokes,
        PageRotation rotation)
    {
        PdfBinderInkAnnotation.RemoveBinderInkAnnotations(page);

        if (strokes == null || strokes.Count == 0)
        {
            return;
        }

        var (pageWidth, pageHeight) = GetEffectivePageSize(page);
        var cropBox = page.CropBox;

        var annot = new PdfBinderInkAnnotation(outputDoc);
        annot.Elements.SetRectangle("/Rect", cropBox);
        annot.Elements.SetString(PdfBinderInkAnnotation.InkKey, PdfBinderInkAnnotation.SerializeStrokes(strokes));
        annot.Elements["/AP"] = PdfBinderInkAnnotation.CreateAppearanceStream(
            outputDoc, strokes, rotation, pageWidth, pageHeight);

        page.Annotations.Add(annot);
    }

    /// <summary>
    /// ページ内の PDF Binder 専用手書き注釈からストロークを復元します。
    /// </summary>
    private static void RestoreInkStrokesIfPresent(PdfPage pdfPage, PdfPageModel pageModel)
    {
        for (int i = 0; i < pdfPage.Annotations.Count; i++)
        {
            var annot = pdfPage.Annotations[i];
            if (annot != null && annot.Elements.ContainsKey(PdfBinderInkAnnotation.InkKey))
            {
                string? base64 = annot.Elements.GetString(PdfBinderInkAnnotation.InkKey);
                if (!string.IsNullOrWhiteSpace(base64))
                {
                    var restoredStrokes = PdfBinderInkAnnotation.DeserializeStrokes(base64);
                    pageModel.InkStrokes.Clear();
                    pageModel.InkStrokes.Add(restoredStrokes);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// ファイルをアトミックかつ安全に置換します。
    /// </summary>
    internal static void SafeReplaceFile(string sourceTempFile, string targetFile)
    {
        if (File.Exists(targetFile))
        {
            File.Replace(sourceTempFile, targetFile, null);
        }
        else
        {
            File.Move(sourceTempFile, targetFile);
        }
    }

    /// <inheritdoc/>
    public async Task<List<PdfPageModel>> SplitPagesHalfAsync(
        IEnumerable<PdfPageModel> pages,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var pageList = pages.ToList();
        if (pageList.Count == 0)
        {
            return new List<PdfPageModel>();
        }

        return await Task.Run(() => SplitPagesInternal(pageList, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// 各ページを半分に分割し、新しいページモデル群を生成します。
    /// </summary>
    private static List<PdfPageModel> SplitPagesInternal(
        List<PdfPageModel> pages,
        CancellationToken cancellationToken)
    {
        var resultPages = new List<PdfPageModel>(pages.Count * 2);
        string tempDir = Path.Combine(Path.GetTempPath(), "PDFBinder", "splits");
        Directory.CreateDirectory(tempDir);
        string tempSplitPdfPath = Path.Combine(tempDir, $"{Guid.NewGuid()}.pdf");

        var sourceCache = new Dictionary<string, PdfDocument>();
        PdfDocument? splitDoc = null;
        try
        {
            foreach (var page in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ProcessSinglePageSplit(page, ref splitDoc, tempSplitPdfPath, sourceCache, resultPages);
            }

            if (splitDoc != null)
            {
                splitDoc.Save(tempSplitPdfPath);
            }
        }
        finally
        {
            splitDoc?.Dispose();
            foreach (var doc in sourceCache.Values)
            {
                doc.Dispose();
            }
        }

        for (int i = 0; i < resultPages.Count; i++)
        {
            resultPages[i].PageNumber = i + 1;
        }

        return resultPages;
    }

    /// <summary>
    /// 単一ページの分割処理（白紙または実PDF）を行い結果リストに追加します。
    /// </summary>
    private static void ProcessSinglePageSplit(
        PdfPageModel page,
        ref PdfDocument? splitDoc,
        string tempSplitPdfPath,
        Dictionary<string, PdfDocument> sourceCache,
        List<PdfPageModel> resultPages)
    {
        bool isLandscape = page.DisplayWidth >= page.DisplayHeight;
        double splitOffset = isLandscape ? page.DisplayWidth / 2 : page.DisplayHeight / 2;
        var (strokes1, strokes2) = StrokeSplitHelper.SplitStrokes(page.InkStrokes, isLandscape, splitOffset);

        if (page.IsBlankPage)
        {
            double blankW = isLandscape ? page.DisplayWidth / 2 : page.DisplayWidth;
            double blankH = isLandscape ? page.DisplayHeight : page.DisplayHeight / 2;
            resultPages.Add(CreateSplitBlankPage(blankW, blankH, strokes1));
            resultPages.Add(CreateSplitBlankPage(blankW, blankH, strokes2));
            return;
        }

        splitDoc ??= new PdfDocument();
        string sourcePath = page.SourceFilePath!;
        if (!sourceCache.TryGetValue(sourcePath, out var sourceDoc))
        {
            byte[] bytes = File.ReadAllBytes(sourcePath);
            sourceDoc = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
            sourceCache[sourcePath] = sourceDoc;
        }

        var srcPage = sourceDoc.Pages[page.OriginalPageIndex];
        var (box1, box2) = CalculateCropBoxes(srcPage.Width.Point, srcPage.Height.Point, page.Rotation, isLandscape);

        int pageIndex1 = splitDoc.PageCount;
        var p1 = splitDoc.AddPage(srcPage);
        p1.CropBox = box1;
        p1.MediaBox = box1;

        int pageIndex2 = pageIndex1 + 1;
        var p2 = splitDoc.AddPage(srcPage);
        p2.CropBox = box2;
        p2.MediaBox = box2;

        resultPages.Add(CreateSplitPdfPage(box1.Width, box1.Height, page.Rotation, page.OriginalRotation, tempSplitPdfPath, pageIndex1, strokes1));
        resultPages.Add(CreateSplitPdfPage(box2.Width, box2.Height, page.Rotation, page.OriginalRotation, tempSplitPdfPath, pageIndex2, strokes2));
    }

    /// <summary>
    /// 分割後の白紙ページモデルを作成します。
    /// </summary>
    private static PdfPageModel CreateSplitBlankPage(double width, double height, StrokeCollection strokes)
    {
        return new PdfPageModel
        {
            SourceFilePath = null,
            OriginalPageIndex = -1,
            Width = width,
            Height = height,
            Rotation = PageRotation.Rotate0,
            OriginalRotation = PageRotation.Rotate0,
            InkStrokes = strokes,
            IsModified = true,
            IsThumbnailDirty = true
        };
    }

    /// <summary>
    /// 分割後の実PDFページモデルを作成します。
    /// </summary>
    private static PdfPageModel CreateSplitPdfPage(
        double width,
        double height,
        PageRotation rotation,
        PageRotation originalRotation,
        string filePath,
        int pageIndex,
        StrokeCollection strokes)
    {
        return new PdfPageModel
        {
            SourceFilePath = filePath,
            OriginalPageIndex = pageIndex,
            Width = width,
            Height = height,
            Rotation = rotation,
            OriginalRotation = originalRotation,
            InkStrokes = strokes,
            IsModified = true,
            IsThumbnailDirty = true
        };
    }

    /// <summary>
    /// PDFページの有効な表示寸法（CropBox優先、未定義または無効時はMediaBox）を取得します。
    /// </summary>
    internal static (double Width, double Height) GetEffectivePageSize(PdfPage pdfPage)
    {
        ArgumentNullException.ThrowIfNull(pdfPage);

        var cropBox = pdfPage.CropBox;
        double cropWidth = Math.Abs(cropBox.Width);
        double cropHeight = Math.Abs(cropBox.Height);

        if (cropWidth > 0 && cropHeight > 0)
        {
            return (cropWidth, cropHeight);
        }

        return (pdfPage.Width.Point, pdfPage.Height.Point);
    }

    /// 画面の表示向きとページの回転角度に基づいて、切り出す CropBox 領域を算出します。
    /// </summary>
    private static (PdfRectangle Box1, PdfRectangle Box2) CalculateCropBoxes(
        double w,
        double h,
        PageRotation rotation,
        bool isLandscape)
    {
        if (isLandscape)
        {
            return rotation switch
            {
                PageRotation.Rotate0 => (new PdfRectangle(new XPoint(0, 0), new XPoint(w / 2, h)), new PdfRectangle(new XPoint(w / 2, 0), new XPoint(w, h))),
                PageRotation.Rotate90 => (new PdfRectangle(new XPoint(0, 0), new XPoint(w, h / 2)), new PdfRectangle(new XPoint(0, h / 2), new XPoint(w, h))),
                PageRotation.Rotate180 => (new PdfRectangle(new XPoint(w / 2, 0), new XPoint(w, h)), new PdfRectangle(new XPoint(0, 0), new XPoint(w / 2, h))),
                PageRotation.Rotate270 => (new PdfRectangle(new XPoint(0, h / 2), new XPoint(w, h)), new PdfRectangle(new XPoint(0, 0), new XPoint(w, h / 2))),
                _ => (new PdfRectangle(new XPoint(0, 0), new XPoint(w / 2, h)), new PdfRectangle(new XPoint(w / 2, 0), new XPoint(w, h)))
            };
        }

        return rotation switch
        {
            PageRotation.Rotate0 => (new PdfRectangle(new XPoint(0, h / 2), new XPoint(w, h)), new PdfRectangle(new XPoint(0, 0), new XPoint(w, h / 2))),
            PageRotation.Rotate90 => (new PdfRectangle(new XPoint(w / 2, 0), new XPoint(w, h)), new PdfRectangle(new XPoint(0, 0), new XPoint(w / 2, h))),
            PageRotation.Rotate180 => (new PdfRectangle(new XPoint(0, 0), new XPoint(w, h / 2)), new PdfRectangle(new XPoint(0, h / 2), new XPoint(w, h))),
            PageRotation.Rotate270 => (new PdfRectangle(new XPoint(0, 0), new XPoint(w / 2, h)), new PdfRectangle(new XPoint(w / 2, 0), new XPoint(w, h))),
            _ => (new PdfRectangle(new XPoint(0, h / 2), new XPoint(w, h)), new PdfRectangle(new XPoint(0, 0), new XPoint(w, h / 2)))
        };
    }
}
