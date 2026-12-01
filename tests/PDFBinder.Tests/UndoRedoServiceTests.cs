using PDFBinder.Core.Models;
using PDFBinder.Core.Services;
using Xunit;

namespace PDFBinder.Tests;

/// <summary>
/// <see cref="UndoRedoService"/> の単体テストクラス
/// </summary>
public class UndoRedoServiceTests
{
    [Fact]
    public void ExecuteAndUndo_RotateCommand_RestoresOriginalRotation()
    {
        // Arrange
        var service = new UndoRedoService();
        var page = new PdfPageModel { Rotation = PageRotation.Rotate0 };
        var cmd = new RotatePageCommand(page, PageRotation.Rotate0, PageRotation.Rotate90);

        // Act
        service.Execute(cmd);
        Assert.Equal(PageRotation.Rotate90, page.Rotation);
        Assert.True(service.CanUndo);
        Assert.False(service.CanRedo);

        service.Undo();

        // Assert
        Assert.Equal(PageRotation.Rotate0, page.Rotation);
        Assert.False(service.CanUndo);
        Assert.True(service.CanRedo);

        service.Redo();
        Assert.Equal(PageRotation.Rotate90, page.Rotation);
    }

    [Fact]
    public void ExecuteAndUndo_MovePageCommand_RestoresOriginalOrder()
    {
        // Arrange
        var service = new UndoRedoService();
        var doc = new PdfDocumentModel();
        var p1 = new PdfPageModel { OriginalPageIndex = 0 };
        var p2 = new PdfPageModel { OriginalPageIndex = 1 };
        doc.AddPage(p1);
        doc.AddPage(p2);

        var cmd = new MovePageCommand(doc, 0, 1);

        // Act
        service.Execute(cmd);
        Assert.Equal(p2, doc.Pages[0]);
        Assert.Equal(p1, doc.Pages[1]);

        service.Undo();

        // Assert
        Assert.Equal(p1, doc.Pages[0]);
        Assert.Equal(p2, doc.Pages[1]);
    }

    [Fact]
    public void ExecuteAndUndo_RemovePageCommand_RestoresRemovedPage()
    {
        // Arrange
        var service = new UndoRedoService();
        var doc = new PdfDocumentModel();
        var p1 = new PdfPageModel();
        var p2 = new PdfPageModel();
        doc.AddPage(p1);
        doc.AddPage(p2);

        var cmd = new RemovePageCommand(doc, p1, 0);

        // Act
        service.Execute(cmd);
        Assert.Single(doc.Pages);
        Assert.Equal(p2, doc.Pages[0]);

        service.Undo();

        // Assert
        Assert.Equal(2, doc.Pages.Count);
        Assert.Equal(p1, doc.Pages[0]);
    }

    [Fact]
    public void ExecuteAndUndo_InsertPagesCommand_UsesBatchNotification()
    {
        // Arrange
        var service = new UndoRedoService();
        var doc = new PdfDocumentModel();
        var existing = new[] { new PdfPageModel(), new PdfPageModel() };
        doc.AddPagesRange(existing);

        var inserted = new[] { new PdfPageModel(), new PdfPageModel(), new PdfPageModel() };
        var cmd = new InsertPagesCommand(doc, inserted, 1);

        int eventCount = 0;
        doc.Pages.CollectionChanged += (_, _) => eventCount++;

        // Act: Execute
        service.Execute(cmd);

        Assert.Equal(5, doc.PageCount);
        Assert.Equal(1, eventCount);
        Assert.Same(existing[0], doc.Pages[0]);
        Assert.Same(inserted[0], doc.Pages[1]);
        Assert.Same(inserted[2], doc.Pages[3]);
        Assert.Same(existing[1], doc.Pages[4]);
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(i + 1, doc.Pages[i].PageNumber);
        }

        // Act: Undo
        service.Undo();

        Assert.Equal(2, doc.PageCount);
        Assert.Equal(2, eventCount);
        Assert.Same(existing[0], doc.Pages[0]);
        Assert.Same(existing[1], doc.Pages[1]);
        Assert.Equal(1, doc.Pages[0].PageNumber);
        Assert.Equal(2, doc.Pages[1].PageNumber);

        // Act: Redo
        service.Redo();

        Assert.Equal(5, doc.PageCount);
        Assert.Equal(3, eventCount);
    }

    [Fact]
    public void ExecuteAndUndo_ReplaceAllPagesCommand_UsesBatchNotificationAndManagesSubscriptions()
    {
        // Arrange
        var service = new UndoRedoService();
        var doc = new PdfDocumentModel();
        var oldPages = new[] { new PdfPageModel(), new PdfPageModel() };
        var newPages = new[] { new PdfPageModel(), new PdfPageModel(), new PdfPageModel(), new PdfPageModel() };
        doc.AddPagesRange(oldPages);
        doc.ResetModifiedState();

        var cmd = new ReplaceAllPagesCommand(doc, oldPages, newPages);
        int eventCount = 0;
        doc.Pages.CollectionChanged += (_, _) => eventCount++;

        // Act: Execute
        service.Execute(cmd);

        Assert.Equal(4, doc.PageCount);
        Assert.Equal(1, eventCount);
        Assert.Equal(4, doc.Pages[3].PageNumber);

        // 旧ページのイベント購読が解除されていること
        doc.ResetModifiedState();
        oldPages[0].IsModified = true;
        Assert.False(doc.IsModified);

        // Act: Undo
        service.Undo();

        Assert.Equal(2, doc.PageCount);
        Assert.Equal(2, eventCount);
        Assert.Equal(2, doc.Pages[1].PageNumber);

        // 復元された旧ページが再購読されていること
        doc.ResetModifiedState();
        oldPages[0].IsModified = true;
        Assert.True(doc.IsModified);
    }
}
