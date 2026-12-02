using PDFBinder.App.Models;
using PDFBinder.App.ViewModels;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;
using Xunit;

namespace PDFBinder.Tests.ViewModels;

/// <summary>
/// 複数ウィンドウ・セッション切り離し／受け入れ・重複オープン抑止に関する単体テスト
/// </summary>
public class MainViewModelMultiWindowTests
{
    private sealed class StubPdfService : IPdfService
    {
        public int LoadCount { get; private set; }

        public Task<PdfDocumentModel> LoadDocumentAsync(string filePath)
        {
            LoadCount++;
            var doc = new PdfDocumentModel { FilePath = filePath };
            doc.AddPage(new PdfPageModel { SourceFilePath = filePath, Width = 595, Height = 842 });
            doc.IsModified = false;
            return Task.FromResult(doc);
        }

        public Task AppendDocumentAsync(PdfDocumentModel targetDocument, string sourceFilePath, int insertIndex = -1) => Task.CompletedTask;
        public Task SaveDocumentAsync(PdfDocumentModel document, string targetFilePath) => Task.CompletedTask;
        public Task ExportPagesAsync(IEnumerable<PdfPageModel> pages, string outputFilePath) => Task.CompletedTask;
        public Task<int> SplitAllPagesAsync(PdfDocumentModel document, string outputDirectory, string baseFileName) => Task.FromResult(0);
        public Task<List<PdfPageModel>> SplitPagesHalfAsync(IEnumerable<PdfPageModel> pages, CancellationToken cancellationToken = default) => Task.FromResult(new List<PdfPageModel>());
        public PdfPageModel CreateBlankPage(double width, double height) => new() { Width = width, Height = height };
    }

    private sealed class DummyUndoCommand : IUndoableCommand
    {
        public string Description => "Dummy";
        public void Execute() { }
        public void Undo() { }
    }

    [Fact]
    public void OpenNewWindowCommand_InvokesRequestOpenNewWindow()
    {
        var vm = new MainViewModel(pdfService: new StubPdfService());
        bool invoked = false;
        vm.RequestOpenNewWindow = () => invoked = true;

        vm.OpenNewWindowCommand.Execute(null);

        Assert.True(invoked);
    }

    [Fact]
    public async Task CanDetachDocument_ReturnsTrueForAnyOpenDocumentInWindow()
    {
        var vm = new MainViewModel(pdfService: new StubPdfService());
        Assert.False(vm.CanDetachDocument(null));

        await vm.OpenSingleDocumentAsync(@"C:\Docs\A.pdf");
        var sessionA = vm.ActiveSession!;
        Assert.True(vm.CanDetachDocument(sessionA));

        await vm.OpenSingleDocumentAsync(@"C:\Docs\B.pdf");
        var sessionB = vm.ActiveSession!;
        Assert.True(vm.CanDetachDocument(sessionA));
        Assert.True(vm.CanDetachDocument(sessionB));

        var foreignSession = new DocumentSession(new PdfDocumentModel { FilePath = @"C:\Docs\C.pdf" });
        Assert.False(vm.CanDetachDocument(foreignSession));
        foreignSession.Dispose();
    }

    [Fact]
    public async Task DetachLastDocument_ClearsSourceWindowWithoutDisposingAndPreservesStateInTarget()
    {
        var sourceVm = new MainViewModel(pdfService: new StubPdfService());
        await sourceVm.OpenSingleDocumentAsync(@"C:\Docs\OnlyDoc.pdf");
        var onlySession = sourceVm.ActiveSession!;
        onlySession.UndoRedoService.Execute(new DummyUndoCommand());
        onlySession.Document.IsModified = true;

        var targetVm = new MainViewModel(pdfService: new StubPdfService());
        await targetVm.OpenSingleDocumentAsync(@"C:\Docs\TargetDoc.pdf");

        // Act: 1ファイルのみのウィンドウから切り離して別ウィンドウへ統合
        bool detached = await sourceVm.DetachDocumentSessionAsync(onlySession);
        Assert.True(detached);
        Assert.Empty(sourceVm.Documents);
        Assert.Null(sourceVm.ActiveSession);
        Assert.False(sourceVm.HasModifiedDocuments);

        targetVm.AttachDocumentSession(onlySession);

        // Assert: 移動先へ統合され、未保存変更・Undo履歴が維持されていること
        Assert.Equal(2, targetVm.Documents.Count);
        Assert.Same(onlySession, targetVm.ActiveSession);
        Assert.True(onlySession.Document.IsModified);
        Assert.True(targetVm.CanUndo);
        Assert.Single(onlySession.Document.Pages);
    }

    [Fact]
    public async Task DetachAndAttachSession_PreservesModifiedStateUndoHistoryAndPages()
    {
        var sourceVm = new MainViewModel(pdfService: new StubPdfService());
        await sourceVm.OpenSingleDocumentAsync(@"C:\Docs\DocA.pdf");
        var sessionA = sourceVm.ActiveSession!;
        sessionA.UndoRedoService.Execute(new DummyUndoCommand());
        sessionA.Document.IsModified = true;
        sourceVm.IsDetailViewActive = false;

        await sourceVm.OpenSingleDocumentAsync(@"C:\Docs\DocB.pdf");
        var sessionB = sourceVm.ActiveSession!;

        // Act: DocA を切り離し、別ウィンドウの ViewModel へ移動
        bool detached = await sourceVm.DetachDocumentSessionAsync(sessionA);
        Assert.True(detached);
        Assert.Single(sourceVm.Documents);
        Assert.Same(sessionB, sourceVm.ActiveSession);

        var targetVm = new MainViewModel(pdfService: new StubPdfService());
        targetVm.AttachDocumentSession(sessionA);

        // Assert: 状態・履歴・ページがそのまま引き継がれていること
        Assert.Single(targetVm.Documents);
        Assert.Same(sessionA, targetVm.ActiveSession);
        Assert.True(sessionA.Document.IsModified);
        Assert.True(targetVm.CanUndo);
        Assert.Single(sessionA.Document.Pages);
        Assert.False(targetVm.IsDetailViewActive);
    }

    [Fact]
    public async Task DetachActiveSession_SwitchesSourceWindowToRemainingDocument()
    {
        var sourceVm = new MainViewModel(pdfService: new StubPdfService());
        await sourceVm.OpenSingleDocumentAsync(@"C:\Docs\DocA.pdf");
        var sessionA = sourceVm.ActiveSession!;
        await sourceVm.OpenSingleDocumentAsync(@"C:\Docs\DocB.pdf");
        var sessionB = sourceVm.ActiveSession!;

        bool detached = await sourceVm.DetachDocumentSessionAsync(sessionB);

        Assert.True(detached);
        Assert.Single(sourceVm.Documents);
        Assert.Same(sessionA, sourceVm.ActiveSession);
    }

    [Fact]
    public async Task AttachDocumentSession_ReplacesEmptyUntitledSession()
    {
        var targetVm = new MainViewModel(pdfService: new StubPdfService());
        var emptyUntitled = new DocumentSession(new PdfDocumentModel());
        targetVm.Documents.Add(emptyUntitled);
        targetVm.ActiveSession = emptyUntitled;

        var incomingDoc = new PdfDocumentModel { FilePath = @"C:\Docs\Incoming.pdf" };
        incomingDoc.AddPage(new PdfPageModel { SourceFilePath = @"C:\Docs\Incoming.pdf", Width = 595, Height = 842 });
        var incomingSession = new DocumentSession(incomingDoc);

        targetVm.AttachDocumentSession(incomingSession);

        Assert.Single(targetVm.Documents);
        Assert.Same(incomingSession, targetVm.ActiveSession);
    }

    [Fact]
    public async Task OpenSingleDocumentAsync_WhenOpenInOtherWindow_SkipsLoadingAndActivatesOtherWindow()
    {
        var service = new StubPdfService();
        var vm = new MainViewModel(pdfService: service);
        string? activatedPath = null;
        vm.TryActivateOpenDocumentInOtherWindow = path =>
        {
            activatedPath = path;
            return true;
        };

        await vm.OpenSingleDocumentAsync(@"C:\Docs\AlreadyOpenInOther.pdf");

        Assert.Equal(@"C:\Docs\AlreadyOpenInOther.pdf", activatedPath);
        Assert.Empty(vm.Documents);
        Assert.Equal(0, service.LoadCount);
    }

    [Fact]
    public async Task SwitchDocumentCommand_SwitchesActiveSessionBetweenOpenDocuments()
    {
        var vm = new MainViewModel(pdfService: new StubPdfService());
        await vm.OpenSingleDocumentAsync(@"C:\Docs\DocA.pdf");
        var sessionA = vm.ActiveSession!;
        await vm.OpenSingleDocumentAsync(@"C:\Docs\DocB.pdf");
        var sessionB = vm.ActiveSession!;

        Assert.Same(sessionB, vm.ActiveSession);

        vm.SwitchDocumentCommand.Execute(sessionA);
        Assert.Same(sessionA, vm.ActiveSession);
        Assert.True(sessionA.IsActive);
        Assert.False(sessionB.IsActive);

        vm.SwitchDocumentCommand.Execute(sessionB);
        Assert.Same(sessionB, vm.ActiveSession);
        Assert.True(sessionB.IsActive);
        Assert.False(sessionA.IsActive);
    }
}
