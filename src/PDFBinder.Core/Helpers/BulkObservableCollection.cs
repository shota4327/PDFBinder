#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace PDFBinder.Core.Helpers;

/// <summary>
/// 大量要素の一括追加・挿入・削除・置換時に単一の <see cref="NotifyCollectionChangedAction.Reset"/> 通知のみを発火し、
/// UIバインディングおよびコンテナ生成の通知負荷を最小化する監視可能コレクション。
/// </summary>
/// <typeparam name="T">要素の型</typeparam>
public class BulkObservableCollection<T> : ObservableCollection<T>
{
    /// <summary>
    /// 指定された要素群をコレクション末尾へ一括追加し、単一の Reset 通知を発火します。
    /// 要素が空の場合は通知を発火しません。
    /// </summary>
    /// <param name="items">追加する要素一覧</param>
    public void AddRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var itemList = MaterializeItems(items);
        if (itemList.Count == 0)
        {
            return;
        }

        CheckReentrancy();

        if (Items is List<T> list)
        {
            list.AddRange(itemList);
        }
        else
        {
            foreach (var item in itemList)
            {
                Items.Add(item);
            }
        }

        NotifyReset();
    }

    /// <summary>
    /// 指定されたインデックス位置に要素群を一括挿入し、単一の Reset 通知を発火します。
    /// 要素が空の場合は通知を発火しません。
    /// </summary>
    /// <param name="index">挿入先インデックス（0 以上 <see cref="Collection{T}.Count"/> 以下）</param>
    /// <param name="items">挿入する要素一覧</param>
    public void InsertRange(int index, IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (index < 0 || index > Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "挿入インデックスが範囲外です。");
        }

        var itemList = MaterializeItems(items);
        if (itemList.Count == 0)
        {
            return;
        }

        CheckReentrancy();

        if (Items is List<T> list)
        {
            list.InsertRange(index, itemList);
        }
        else
        {
            int insertAt = index;
            foreach (var item in itemList)
            {
                Items.Insert(insertAt++, item);
            }
        }

        NotifyReset();
    }

    /// <summary>
    /// 指定された要素群をコレクションから一括削除し、1件以上削除された場合のみ単一の Reset 通知を発火します。
    /// </summary>
    /// <param name="items">削除する要素一覧</param>
    /// <returns>実際に削除された要素数</returns>
    public int RemoveRange(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var targetSet = new HashSet<T>(items);
        if (targetSet.Count == 0 || Count == 0)
        {
            return 0;
        }

        CheckReentrancy();

        int removedCount;
        if (Items is List<T> list)
        {
            removedCount = list.RemoveAll(targetSet.Contains);
        }
        else
        {
            removedCount = 0;
            for (int i = Items.Count - 1; i >= 0; i--)
            {
                if (targetSet.Contains(Items[i]))
                {
                    Items.RemoveAt(i);
                    removedCount++;
                }
            }
        }

        if (removedCount > 0)
        {
            NotifyReset();
        }

        return removedCount;
    }

    /// <summary>
    /// コレクションの内容を指定された要素群で一括置換し、単一の Reset 通知を発火します。
    /// </summary>
    /// <param name="items">置換後の新しい要素一覧</param>
    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var itemList = MaterializeItems(items);
        CheckReentrancy();

        Items.Clear();
        if (Items is List<T> list)
        {
            list.AddRange(itemList);
        }
        else
        {
            foreach (var item in itemList)
            {
                Items.Add(item);
            }
        }

        NotifyReset();
    }

    /// <summary>
    /// 反復処理中の自己変更を防ぐため、必要に応じて要素一覧をリストへ実体化します。
    /// </summary>
    private static List<T> MaterializeItems(IEnumerable<T> items)
    {
        return items is ICollection<T> collection
            ? new List<T>(collection)
            : new List<T>(items);
    }

    /// <summary>
    /// Count・インデクサおよび Reset コレクション変更通知を一括発火します。
    /// </summary>
    private void NotifyReset()
    {
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
