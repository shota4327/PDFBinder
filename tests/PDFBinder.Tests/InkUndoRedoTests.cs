using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFBinder.App;
using PDFBinder.App.Controls;
using PDFBinder.App.Models;
using PDFBinder.App.ViewModels;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;
using Xunit;

namespace PDFBinder.Tests;

/// <summary>
/// 手書きインク操作の Undo / Redo およびツールバー動的状態連携の単体テスト（Issue #50）
/// </summary>
public class InkUndoRedoTests
{
    private static void RunInSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        bool finished = thread.Join(TimeSpan.FromSeconds(10));

        Assert.True(finished, "STA スレッドのテストがタイムアウトしました。");
        if (exception != null)
        {
            throw exception;
        }
    }

    private sealed class FakePdfRenderer : IPdfRenderer
    {
        public Task<BitmapSource?> RenderPageAsync(
            string? filePath,
            int pageIndex,
            int targetWidth,
            int targetHeight,
            PageRotation rotation,
            CancellationToken cancellationToken = default) => Task.FromResult<BitmapSource?>(null);

        public BitmapSource CreateBlankPageBitmap(int targetWidth, int targetHeight, PageRotation rotation)
        {
            var wb = new WriteableBitmap(Math.Max(1, targetWidth), Math.Max(1, targetHeight), 96, 96, PixelFormats.Bgra32, null);
            wb.Freeze();
            return wb;
        }

        public BitmapSource CompositeStrokes(
            BitmapSource baseImage,
            StrokeCollection strokes,
            double originalPageWidth,
            double originalPageHeight) => baseImage;

        public Task<PageInteractiveData> ExtractInteractiveDataAsync(
            string? filePath,
            int pageIndex,
            double displayWidth,
            double displayHeight,
            PageRotation rotation,
            CancellationToken cancellationToken = default) => Task.FromResult(PageInteractiveData.Empty);
    }

    private static Stroke CreateTestStroke(double x1, double y1, double x2, double y2, Color? color = null, double thickness = 2.0)
    {
        var points = new StylusPointCollection
        {
            new StylusPoint(x1, y1),
            new StylusPoint(x2, y2)
        };
        var attr = new DrawingAttributes
        {
            Color = color ?? Colors.Black,
            Width = thickness,
            Height = thickness
        };
        return new Stroke(points, attr);
    }

    [Fact]
    public void UndoRedoService_Supports200HistoryItems_AndRecordPeekDescriptions()
    {
        var service = new UndoRedoService();
        var page = new PdfPageModel();

        Assert.Equal(200, UndoRedoService.MaxHistoryCount);
        Assert.Null(service.NextUndoDescription);
        Assert.Null(service.NextRedoDescription);
        Assert.Null(service.PeekUndo());
        Assert.Null(service.PeekRedo());

        for (int i = 1; i <= 205; i++)
        {
            var stroke = CreateTestStroke(i, i, i + 10, i + 10);
            page.InkStrokes.Add(stroke);
            service.Record(new AddStrokeCommand(page, stroke, $"描画 #{i}"));
        }

        Assert.Equal("描画 #205", service.NextUndoDescription);
        Assert.IsType<AddStrokeCommand>(service.PeekUndo());

        int undoCount = 0;
        while (service.CanUndo)
        {
            service.Undo();
            undoCount++;
        }

        Assert.Equal(200, undoCount);
        Assert.Equal("描画 #6", service.NextRedoDescription);
        Assert.IsType<AddStrokeCommand>(service.PeekRedo());
    }

    [Fact]
    public void AddStrokeCommand_ExecuteUndoRedo_UpdatesPageInkStrokes()
    {
        var service = new UndoRedoService();
        var page = new PdfPageModel();
        var stroke = CreateTestStroke(10, 10, 50, 50);

        page.InkStrokes.Add(stroke);
        service.Record(new AddStrokeCommand(page, stroke, "ペンの描画"));

        Assert.Single(page.InkStrokes);

        service.Undo();
        Assert.Empty(page.InkStrokes);

        service.Redo();
        Assert.Single(page.InkStrokes);
        Assert.Same(stroke, page.InkStrokes[0]);
    }

    [Fact]
    public void ReplacePageStrokesCommand_UndoRedo_PreservesStrokeOrder()
    {
        var service = new UndoRedoService();
        var page = new PdfPageModel();
        var s1 = CreateTestStroke(0, 0, 10, 10);
        var s2 = CreateTestStroke(20, 20, 30, 30);
        var s3 = CreateTestStroke(40, 40, 50, 50);
        var s2PartA = CreateTestStroke(20, 20, 22, 22);
        var s2PartB = CreateTestStroke(28, 28, 30, 30);

        page.InkStrokes.Add(s1);
        page.InkStrokes.Add(s2);
        page.InkStrokes.Add(s3);
        var before = page.InkStrokes.ToList();

        // 中央のストロークを部分消しで2本に分割した状態を模擬
        page.InkStrokes.Clear();
        page.InkStrokes.Add(s1);
        page.InkStrokes.Add(s2PartA);
        page.InkStrokes.Add(s2PartB);
        page.InkStrokes.Add(s3);
        var after = page.InkStrokes.ToList();

        service.Record(new ReplacePageStrokesCommand(page, before, after, "部分消し"));

        // Undo で元の Z 順序 [s1, s2, s3] が復元される
        service.Undo();
        Assert.Equal(3, page.InkStrokes.Count);
        Assert.Same(s1, page.InkStrokes[0]);
        Assert.Same(s2, page.InkStrokes[1]);
        Assert.Same(s3, page.InkStrokes[2]);

        // Redo で分割後 [s1, s2PartA, s2PartB, s3] が復元される
        service.Redo();
        Assert.Equal(4, page.InkStrokes.Count);
        Assert.Same(s1, page.InkStrokes[0]);
        Assert.Same(s2PartA, page.InkStrokes[1]);
        Assert.Same(s2PartB, page.InkStrokes[2]);
        Assert.Same(s3, page.InkStrokes[3]);
    }

    [Fact]
    public void TransformStrokesCommand_UndoRedo_RestoresPointsAttributesAndDirtyFlags()
    {
        var service = new UndoRedoService();
        var page = new PdfPageModel();
        var stroke = CreateTestStroke(10, 20, 30, 40, Colors.Red, 2.0);
        page.InkStrokes.Add(stroke);
        page.IsModified = false;
        page.IsThumbnailDirty = false;

        var beforePoints = stroke.StylusPoints.Clone();
        var beforeAttr = stroke.DrawingAttributes.Clone();

        // 移動・リサイズ後を適用
        stroke.StylusPoints = new StylusPointCollection
        {
            new StylusPoint(110, 120),
            new StylusPoint(150, 180)
        };
        stroke.DrawingAttributes.Width = 6.0;
        stroke.DrawingAttributes.Height = 6.0;

        var snapshot = new StrokeTransformSnapshot(
            stroke,
            beforePoints,
            beforeAttr,
            stroke.StylusPoints.Clone(),
            stroke.DrawingAttributes.Clone());

        service.Record(new TransformStrokesCommand(page, new[] { snapshot }, "ストロークの移動"));

        // Undo で移動前の座標・太さに戻り、変更フラグが立つ
        service.Undo();
        Assert.Equal(10, stroke.StylusPoints[0].X);
        Assert.Equal(20, stroke.StylusPoints[0].Y);
        Assert.Equal(2.0, stroke.DrawingAttributes.Width);
        Assert.True(page.IsModified);
        Assert.True(page.IsThumbnailDirty);

        // Redo で移動後の座標・太さに戻る
        service.Redo();
        Assert.Equal(110, stroke.StylusPoints[0].X);
        Assert.Equal(120, stroke.StylusPoints[0].Y);
        Assert.Equal(6.0, stroke.DrawingAttributes.Width);
    }

    [Fact]
    public void MixedPageAndInkCommands_UndoRedo_MaintainsChronologicalOrder()
    {
        var service = new UndoRedoService();
        var page = new PdfPageModel { Rotation = PageRotation.Rotate0 };
        var stroke = CreateTestStroke(5, 5, 25, 25);

        page.InkStrokes.Add(stroke);
        service.Record(new AddStrokeCommand(page, stroke, "ペンの描画"));
        service.Execute(new RotatePageCommand(page, PageRotation.Rotate0, PageRotation.Rotate90));

        Assert.Equal(PageRotation.Rotate90, page.Rotation);
        Assert.Single(page.InkStrokes);

        // 1回目 Undo: 回転が戻る（手書きは残る）
        service.Undo();
        Assert.Equal(PageRotation.Rotate0, page.Rotation);
        Assert.Single(page.InkStrokes);

        // 2回目 Undo: 手書きが戻る
        service.Undo();
        Assert.Empty(page.InkStrokes);

        // 1回目 Redo: 手書きが戻る
        service.Redo();
        Assert.Single(page.InkStrokes);

        // 2回目 Redo: 回転が再適用される
        service.Redo();
        Assert.Equal(PageRotation.Rotate90, page.Rotation);
    }

    [Fact]
    public void MainViewModel_UndoRedo_UpdatesToolTips_AndAutoScrollsOnlyForOffscreenPage()
    {
        var renderer = new FakePdfRenderer();
        var vm = new MainViewModel(pdfRenderer: renderer);
        var doc = new PdfDocumentModel { FilePath = "test.pdf" };
        var page1 = new PdfPageModel { PageNumber = 1 };
        var page2 = new PdfPageModel { PageNumber = 2 };
        doc.AddPagesRange(new[] { page1, page2 });

        var session = new DocumentSession(doc, new UndoRedoService(), new DetailEditorViewModel(renderer, doc), renderer);
        vm.Documents.Add(session);
        vm.ActiveSession = session;
        vm.IsDetailViewActive = true;
        Assert.NotNull(vm.DetailEditor);

        var requestedScrollPages = new List<PdfPageModel>();
        vm.DetailEditor!.ScrollToPageRequested += p => requestedScrollPages.Add(p);

        Assert.Equal("元に戻す (Ctrl+Z)", vm.UndoToolTip);
        Assert.Equal("やり直す (Ctrl+Y)", vm.RedoToolTip);

        // 1ページ目に描画して2ページ目へ移動
        var s1 = CreateTestStroke(10, 10, 40, 40);
        page1.InkStrokes.Add(s1);
        vm.DetailEditor.RecordInkCommand(new AddStrokeCommand(page1, s1, "ペンの描画"));
        vm.DetailEditor.ScrollToPage(page2);
        requestedScrollPages.Clear();

        Assert.Equal("元に戻す: ペンの描画 (Ctrl+Z)", vm.UndoToolTip);

        // 別ページ（page1）の操作を Undo すると page1 へ自動スクロールする
        vm.UndoCommand.Execute(null);
        Assert.Empty(page1.InkStrokes);
        Assert.Single(requestedScrollPages);
        Assert.Same(page1, requestedScrollPages[0]);
        Assert.Equal("元に戻す (Ctrl+Z)", vm.UndoToolTip);
        Assert.Equal("やり直す: ペンの描画 (Ctrl+Y)", vm.RedoToolTip);

        // 現在表示中（page1）の状態で Redo しても追加スクロールは発火しない
        requestedScrollPages.Clear();
        vm.RedoCommand.Execute(null);
        Assert.Single(page1.InkStrokes);
        Assert.Empty(requestedScrollPages);
    }

    [Fact]
    public void MainViewModel_UndoInkInGridView_KeepsGridViewActive()
    {
        var renderer = new FakePdfRenderer();
        var vm = new MainViewModel(pdfRenderer: renderer);
        var doc = new PdfDocumentModel { FilePath = "grid.pdf" };
        var page1 = new PdfPageModel { PageNumber = 1 };
        doc.AddPage(page1);

        var session = new DocumentSession(doc, new UndoRedoService(), new DetailEditorViewModel(renderer, doc), renderer);
        vm.Documents.Add(session);
        vm.ActiveSession = session;
        Assert.NotNull(vm.DetailEditor);

        var s1 = CreateTestStroke(10, 10, 40, 40);
        page1.InkStrokes.Add(s1);
        vm.DetailEditor!.RecordInkCommand(new AddStrokeCommand(page1, s1, "直線の描画"));

        // グリッドビューへ切り替え後に Undo
        vm.IsDetailViewActive = false;
        vm.UndoCommand.Execute(null);

        Assert.False(vm.IsDetailViewActive);
        Assert.Empty(page1.InkStrokes);
    }

    [Fact]
    public void EditorInkCanvas_EraseSession_RecordsSingleCommandForMultiStrokeErase()
    {
        RunInSta(() =>
        {
            var renderer = new FakePdfRenderer();
            var undoRedo = new UndoRedoService();
            var doc = new PdfDocumentModel();
            var page = new PdfPageModel { Width = 500, Height = 800 };
            var s1 = CreateTestStroke(10, 10, 20, 20);
            var s2 = CreateTestStroke(30, 30, 40, 40);
            page.InkStrokes.Add(s1);
            page.InkStrokes.Add(s2);
            doc.AddPage(page);

            var detailVm = new DetailEditorViewModel(renderer, doc)
            {
                UndoRedoService = undoRedo
            };
            var pageItem = detailVm.Pages[0];
            var canvas = new EditorInkCanvas
            {
                DataContext = detailVm,
                ToolMode = EditorToolMode.EraserStroke,
                PageItem = pageItem
            };

            // 1ドラッグ中に複数回ストローク消去が発生しても 1 件のコマンドにまとまる
            canvas.BeginEraseSession();
            canvas.Strokes.Remove(s1);
            canvas.Strokes.Remove(s2);
            canvas.CommitEraseSession();

            Assert.Empty(page.InkStrokes);
            Assert.True(undoRedo.CanUndo);
            Assert.Equal("全体消し", undoRedo.NextUndoDescription);

            undoRedo.Undo();
            Assert.Equal(2, page.InkStrokes.Count);
            Assert.Same(s1, page.InkStrokes[0]);
            Assert.Same(s2, page.InkStrokes[1]);
        });
    }

    [Fact]
    public void EditorInkCanvas_SelectionTransform_RecordsCommandAndRestoresOnUndo()
    {
        RunInSta(() =>
        {
            var renderer = new FakePdfRenderer();
            var undoRedo = new UndoRedoService();
            var doc = new PdfDocumentModel();
            var page = new PdfPageModel { Width = 500, Height = 800 };
            var s1 = CreateTestStroke(10, 10, 20, 20, Colors.Blue, 3.0);
            page.InkStrokes.Add(s1);
            doc.AddPage(page);

            var detailVm = new DetailEditorViewModel(renderer, doc)
            {
                UndoRedoService = undoRedo
            };
            var canvas = new EditorInkCanvas
            {
                DataContext = detailVm,
                ToolMode = EditorToolMode.Select,
                PageItem = detailVm.Pages[0]
            };

            canvas.Select(new StrokeCollection { s1 });
            canvas.CaptureSelectionBeforeSnapshots();

            // 選択移動を模擬
            s1.StylusPoints = new StylusPointCollection
            {
                new StylusPoint(110, 110),
                new StylusPoint(120, 120)
            };
            canvas.CommitSelectionTransform("ストロークの移動");

            Assert.Equal("ストロークの移動", undoRedo.NextUndoDescription);

            undoRedo.Undo();
            Assert.Equal(10, s1.StylusPoints[0].X);
            Assert.Equal(10, s1.StylusPoints[0].Y);
        });
    }

    [Fact]
    public void MainWindow_ContainsQuickAccessUndoRedoButtonsInTitleBar()
    {
        RunInSta(() =>
        {
            if (Application.Current == null)
            {
                var app = new PDFBinder.App.App();
                app.InitializeComponent();
            }

            var window = new MainWindow();
            var undoButton = window.FindName("QuickAccessUndoButton") as Button;
            var redoButton = window.FindName("QuickAccessRedoButton") as Button;

            Assert.NotNull(undoButton);
            Assert.NotNull(redoButton);
            window.Close();
        });
    }
}
