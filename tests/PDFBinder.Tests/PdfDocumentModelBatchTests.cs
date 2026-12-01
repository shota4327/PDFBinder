#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using PDFBinder.Core.Models;
using Xunit;

namespace PDFBinder.Tests;

/// <summary>
/// <see cref="PdfDocumentModel"/> の一括ページ操作（AddPagesRange / InsertPagesRange / RemovePagesRange / ReplaceAllPages）の単体テスト
/// </summary>
public class PdfDocumentModelBatchTests
{
    private static List<PdfPageModel> CreatePages(int count)
    {
        return Enumerable.Range(0, count)
            .Select(i => new PdfPageModel { OriginalPageIndex = i, Width = 500, Height = 700 })
            .ToList();
    }

    [Fact]
    public void AddPagesRange_UpdatesPageNumbersAndFiresSingleNotification()
    {
        var doc = new PdfDocumentModel();
        var pages = CreatePages(50);
        int collectionChangedCount = 0;
        int pageCountPropertyChangedCount = 0;

        doc.Pages.CollectionChanged += (_, _) => collectionChangedCount++;
        doc.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PdfDocumentModel.PageCount))
            {
                pageCountPropertyChangedCount++;
            }
        };

        doc.AddPagesRange(pages);

        Assert.Equal(50, doc.PageCount);
        Assert.Equal(1, collectionChangedCount);
        Assert.Equal(1, pageCountPropertyChangedCount);
        Assert.True(doc.IsModified);
        for (int i = 0; i < 50; i++)
        {
            Assert.Equal(i + 1, doc.Pages[i].PageNumber);
        }
    }

    [Fact]
    public void AddPagesRange_SubscribesPagePropertyChanged()
    {
        var doc = new PdfDocumentModel();
        var pages = CreatePages(3);
        doc.AddPagesRange(pages);
        doc.ResetModifiedState();
        Assert.False(doc.IsModified);

        // 追加済みページの IsModified がドキュメントへ伝播すること
        pages[1].IsModified = true;
        Assert.True(doc.IsModified);
    }

    [Fact]
    public void AddPagesRange_EmptyCollection_DoesNotNotifyOrMarkModified()
    {
        var doc = new PdfDocumentModel();
        doc.ResetModifiedState();
        int eventCount = 0;
        doc.Pages.CollectionChanged += (_, _) => eventCount++;

        doc.AddPagesRange(Array.Empty<PdfPageModel>());

        Assert.Equal(0, doc.PageCount);
        Assert.Equal(0, eventCount);
        Assert.False(doc.IsModified);
    }

    [Fact]
    public void InsertPagesRange_InsertsAtMiddleAndReindexesOnce()
    {
        var doc = new PdfDocumentModel();
        var initial = CreatePages(3);
        doc.AddPagesRange(initial);
        doc.ResetModifiedState();

        var inserted = CreatePages(4);
        int collectionChangedCount = 0;
        doc.Pages.CollectionChanged += (_, _) => collectionChangedCount++;

        doc.InsertPagesRange(1, inserted);

        Assert.Equal(7, doc.PageCount);
        Assert.Equal(1, collectionChangedCount);
        Assert.True(doc.IsModified);
        Assert.Same(initial[0], doc.Pages[0]);
        Assert.Same(inserted[0], doc.Pages[1]);
        Assert.Same(inserted[3], doc.Pages[4]);
        Assert.Same(initial[1], doc.Pages[5]);
        Assert.Same(initial[2], doc.Pages[6]);
        for (int i = 0; i < 7; i++)
        {
            Assert.Equal(i + 1, doc.Pages[i].PageNumber);
        }
    }

    [Fact]
    public void InsertPagesRange_NegativeOrOutOfRangeIndex_AppendsToEnd()
    {
        var doc = new PdfDocumentModel();
        var initial = CreatePages(2);
        doc.AddPagesRange(initial);

        var appended1 = CreatePages(2);
        doc.InsertPagesRange(-1, appended1);
        Assert.Equal(4, doc.PageCount);
        Assert.Same(appended1[0], doc.Pages[2]);

        var appended2 = CreatePages(2);
        doc.InsertPagesRange(999, appended2);
        Assert.Equal(6, doc.PageCount);
        Assert.Same(appended2[0], doc.Pages[4]);
    }

    [Fact]
    public void RemovePagesRange_RemovesTargetsUnsubscribesEventsAndFiresSingleNotification()
    {
        var doc = new PdfDocumentModel();
        var pages = CreatePages(5);
        doc.AddPagesRange(pages);
        doc.ResetModifiedState();

        int collectionChangedCount = 0;
        doc.Pages.CollectionChanged += (_, _) => collectionChangedCount++;

        int removed = doc.RemovePagesRange(new[] { pages[1], pages[3] });

        Assert.Equal(2, removed);
        Assert.Equal(3, doc.PageCount);
        Assert.Equal(1, collectionChangedCount);
        Assert.True(doc.IsModified);
        Assert.Equal(new[] { 1, 2, 3 }, doc.Pages.Select(p => p.PageNumber).ToArray());

        // 削除されたページの IsModified 変更はドキュメントに伝播しないこと
        doc.ResetModifiedState();
        pages[1].IsModified = true;
        Assert.False(doc.IsModified);

        // 残存ページの IsModified 変更は引き続き伝播すること
        pages[0].IsModified = true;
        Assert.True(doc.IsModified);
    }

    [Fact]
    public void ReplaceAllPages_ReplacesAndUpdatesSubscriptionsWithSingleNotification()
    {
        var doc = new PdfDocumentModel();
        var oldPages = CreatePages(3);
        var newPages = CreatePages(4);
        doc.AddPagesRange(oldPages);
        doc.ResetModifiedState();

        var actions = new List<NotifyCollectionChangedAction>();
        doc.Pages.CollectionChanged += (_, e) => actions.Add(e.Action);

        doc.ReplaceAllPages(newPages);

        Assert.Equal(4, doc.PageCount);
        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
        Assert.Equal(new[] { 1, 2, 3, 4 }, doc.Pages.Select(p => p.PageNumber).ToArray());

        // 旧ページの購読は解除され、新ページが購読されていること
        doc.ResetModifiedState();
        oldPages[0].IsModified = true;
        Assert.False(doc.IsModified);

        newPages[2].IsModified = true;
        Assert.True(doc.IsModified);
    }
}
