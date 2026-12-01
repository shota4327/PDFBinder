#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using PDFBinder.Core.Helpers;
using Xunit;

namespace PDFBinder.Tests.Helpers;

/// <summary>
/// <see cref="BulkObservableCollection{T}"/> の一括置換および通知回数の単体テスト
/// </summary>
public class BulkObservableCollectionTests
{
    [Fact]
    public void ReplaceAll_PopulatesAllItemsAndFiresSingleResetNotification()
    {
        var collection = new BulkObservableCollection<int> { 1, 2, 3 };
        var actions = new List<NotifyCollectionChangedAction>();
        var propertyNames = new List<string?>();

        collection.CollectionChanged += (_, e) => actions.Add(e.Action);
        ((System.ComponentModel.INotifyPropertyChanged)collection).PropertyChanged += (_, e) => propertyNames.Add(e.PropertyName);

        collection.ReplaceAll(new[] { 10, 20, 30, 40, 50 });

        Assert.Equal(new[] { 10, 20, 30, 40, 50 }, collection);
        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
        Assert.Contains("Count", propertyNames);
        Assert.Contains("Item[]", propertyNames);
    }

    [Fact]
    public void ReplaceAll_FromEmptyAndToEmpty_HandlesBoundariesCorrectly()
    {
        var collection = new BulkObservableCollection<string>();
        int eventCount = 0;
        collection.CollectionChanged += (_, _) => eventCount++;

        collection.ReplaceAll(new[] { "a", "b" });
        Assert.Equal(2, collection.Count);
        Assert.Equal(1, eventCount);

        collection.ReplaceAll(Array.Empty<string>());
        Assert.Empty(collection);
        Assert.Equal(2, eventCount);
    }

    [Fact]
    public void ReplaceAll_NullItems_ThrowsArgumentNullException()
    {
        var collection = new BulkObservableCollection<int>();
        Assert.Throws<ArgumentNullException>(() => collection.ReplaceAll(null!));
    }

    [Fact]
    public void AddRange_AppendsAllItemsAndFiresSingleResetNotification()
    {
        var collection = new BulkObservableCollection<int> { 1, 2 };
        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => actions.Add(e.Action);

        collection.AddRange(new[] { 3, 4, 5 });

        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, collection);
        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
    }

    [Fact]
    public void AddRange_EmptyItems_DoesNotFireNotification()
    {
        var collection = new BulkObservableCollection<int> { 1 };
        int eventCount = 0;
        collection.CollectionChanged += (_, _) => eventCount++;

        collection.AddRange(Array.Empty<int>());

        Assert.Equal(new[] { 1 }, collection);
        Assert.Equal(0, eventCount);
    }

    [Fact]
    public void InsertRange_InsertsAtSpecifiedIndexAndFiresSingleResetNotification()
    {
        var collection = new BulkObservableCollection<int> { 1, 5 };
        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => actions.Add(e.Action);

        collection.InsertRange(1, new[] { 2, 3, 4 });

        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, collection);
        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
    }

    [Fact]
    public void InsertRange_OutOfRangeIndex_ThrowsArgumentOutOfRangeException()
    {
        var collection = new BulkObservableCollection<int> { 1 };
        Assert.Throws<ArgumentOutOfRangeException>(() => collection.InsertRange(-1, new[] { 2 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => collection.InsertRange(2, new[] { 2 }));
    }

    [Fact]
    public void RemoveRange_RemovesMatchingItemsAndFiresSingleResetNotification()
    {
        var collection = new BulkObservableCollection<int> { 1, 2, 3, 4, 5 };
        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, e) => actions.Add(e.Action);

        int removed = collection.RemoveRange(new[] { 2, 4, 99 });

        Assert.Equal(2, removed);
        Assert.Equal(new[] { 1, 3, 5 }, collection);
        Assert.Single(actions);
        Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
    }

    [Fact]
    public void RemoveRange_NoMatchingItems_DoesNotFireNotification()
    {
        var collection = new BulkObservableCollection<int> { 1, 2 };
        int eventCount = 0;
        collection.CollectionChanged += (_, _) => eventCount++;

        int removed = collection.RemoveRange(new[] { 99, 100 });

        Assert.Equal(0, removed);
        Assert.Equal(0, eventCount);
    }
}
