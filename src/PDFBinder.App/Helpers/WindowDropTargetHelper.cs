#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;

namespace PDFBinder.App.Helpers;

/// <summary>
/// ドロップ先候補ウィンドウの領域情報を表すレコード構造体
/// </summary>
/// <typeparam name="T">ウィンドウ識別子型</typeparam>
/// <param name="Window">ウィンドウインスタンス</param>
/// <param name="Bounds">スクリーン座標系（DIP）のウィンドウ外接矩形</param>
/// <param name="IsVisible">表示中かどうか</param>
/// <param name="IsMinimized">最小化されているかどうか</param>
public readonly record struct WindowBoundsEntry<T>(T Window, Rect Bounds, bool IsVisible, bool IsMinimized);

/// <summary>
/// タブ／プルダウンからのドラッグ＆ドロップによる別ウィンドウ化および既存ウィンドウ移動の座標判定ヘルパー
/// </summary>
public static class WindowDropTargetHelper
{
    /// <summary>
    /// マウスの移動距離がドラッグ開始の閾値を超えたかどうかを判定します。
    /// </summary>
    /// <param name="startPoint">押下開始座標</param>
    /// <param name="currentPoint">現在の座標</param>
    /// <param name="minHorizontalDistance">水平方向の最小ドラッグ開始距離</param>
    /// <param name="minVerticalDistance">垂直方向の最小ドラッグ開始距離</param>
    /// <returns>ドラッグ開始閾値を超えた場合は true</returns>
    public static bool HasExceededDragThreshold(
        Point startPoint,
        Point currentPoint,
        double minHorizontalDistance,
        double minVerticalDistance)
    {
        return Math.Abs(currentPoint.X - startPoint.X) >= minHorizontalDistance ||
               Math.Abs(currentPoint.Y - startPoint.Y) >= minVerticalDistance;
    }

    /// <summary>
    /// 指定した座標が矩形領域内に含まれるかどうかを判定します。
    /// </summary>
    /// <param name="point">判定対象座標</param>
    /// <param name="rect">判定対象矩形</param>
    /// <returns>矩形内に含まれる場合は true</returns>
    public static bool IsInsideRect(Point point, Rect rect)
    {
        return !rect.IsEmpty && rect.Contains(point);
    }

    /// <summary>
    /// ドロップ座標上に存在する最前面の有効な既存ウィンドウを検索します。
    /// </summary>
    /// <typeparam name="T">ウィンドウ型</typeparam>
    /// <param name="dropPoint">ドロップ位置（DIP）</param>
    /// <param name="candidates">直近アクティブ順（前面優先）に並んだ候補ウィンドウ一覧</param>
    /// <returns>ヒットしたウィンドウ、該当なしの場合は null</returns>
    public static T? FindTargetWindow<T>(Point dropPoint, IEnumerable<WindowBoundsEntry<T>> candidates) where T : class
    {
        foreach (var entry in candidates)
        {
            if (!entry.IsVisible || entry.IsMinimized || entry.Bounds.IsEmpty)
            {
                continue;
            }

            if (entry.Bounds.Contains(dropPoint))
            {
                return entry.Window;
            }
        }

        return null;
    }

    /// <summary>
    /// ドロップ位置を基準に、作業領域内に収まる新規ウィンドウの表示位置（左上座標）を計算します。
    /// </summary>
    /// <param name="dropPoint">ドロップ位置（DIP）</param>
    /// <param name="windowWidth">新規ウィンドウの幅</param>
    /// <param name="windowHeight">新規ウィンドウの高さ</param>
    /// <param name="workArea">モニター作業領域</param>
    /// <param name="cursorOffsetX">カーソル位置からのX方向オフセット</param>
    /// <param name="cursorOffsetY">カーソル位置からのY方向オフセット</param>
    /// <returns>クランプ済みのウィンドウ左上座標</returns>
    public static Point CalculateNewWindowPosition(
        Point dropPoint,
        double windowWidth,
        double windowHeight,
        Rect workArea,
        double cursorOffsetX = 40.0,
        double cursorOffsetY = 20.0)
    {
        double desiredLeft = dropPoint.X - cursorOffsetX;
        double desiredTop = dropPoint.Y - cursorOffsetY;

        double maxLeft = Math.Max(workArea.Left, workArea.Right - windowWidth);
        double maxTop = Math.Max(workArea.Top, workArea.Bottom - windowHeight);

        double left = Math.Clamp(desiredLeft, workArea.Left, maxLeft);
        double top = Math.Clamp(desiredTop, workArea.Top, maxTop);

        return new Point(left, top);
    }

    /// <summary>
    /// 元ウィンドウの位置からカスケード（少しずらした位置）配置した新規ウィンドウの座標を計算します。
    /// </summary>
    /// <param name="sourceBounds">元ウィンドウの領域</param>
    /// <param name="windowWidth">新規ウィンドウの幅</param>
    /// <param name="windowHeight">新規ウィンドウの高さ</param>
    /// <param name="workArea">モニター作業領域</param>
    /// <param name="offset">カスケードオフセット量</param>
    /// <returns>作業領域内に収められたカスケード座標</returns>
    public static Point CalculateCascadedWindowPosition(
        Rect sourceBounds,
        double windowWidth,
        double windowHeight,
        Rect workArea,
        double offset = 30.0)
    {
        double left = sourceBounds.Left + offset;
        double top = sourceBounds.Top + offset;

        double maxLeft = Math.Max(workArea.Left, workArea.Right - windowWidth);
        double maxTop = Math.Max(workArea.Top, workArea.Bottom - windowHeight);

        if (left > maxLeft)
        {
            left = Math.Clamp(workArea.Left + offset, workArea.Left, maxLeft);
        }

        if (top > maxTop)
        {
            top = Math.Clamp(workArea.Top + offset, workArea.Top, maxTop);
        }

        left = Math.Clamp(left, workArea.Left, maxLeft);
        top = Math.Clamp(top, workArea.Top, maxTop);

        return new Point(left, top);
    }
}
