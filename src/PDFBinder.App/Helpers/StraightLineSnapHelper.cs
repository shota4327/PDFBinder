using System.Windows;

namespace PDFBinder.App.Helpers;

/// <summary>
/// 直線描画時の角度スナップ座標を計算するヘルパークラス
/// </summary>
public static class StraightLineSnapHelper
{
    /// <summary>
    /// 始点を基準に、終点座標を最も近い45度刻み（0°, 45°, 90°, 135°, 180°, 225°, 270°, 315°）の線上へ正射影してスナップします。
    /// </summary>
    /// <param name="start">直線の始点座標</param>
    /// <param name="rawEnd">スナップ前の生終点座標</param>
    /// <returns>45度刻みにスナップされた終点座標</returns>
    public static Point SnapTo45Degrees(Point start, Point rawEnd)
    {
        double dx = rawEnd.X - start.X;
        double dy = rawEnd.Y - start.Y;
        if (dx == 0.0 && dy == 0.0)
        {
            return start;
        }

        double angle = Math.Atan2(dy, dx);
        int sector = ((int)Math.Round(angle / (Math.PI / 4.0)) % 8 + 8) % 8;

        return sector switch
        {
            0 or 4 => new Point(rawEnd.X, start.Y),
            2 or 6 => new Point(start.X, rawEnd.Y),
            1 => SnapDiagonal(start, (dx + dy) * 0.5, 1.0, 1.0),
            3 => SnapDiagonal(start, (-dx + dy) * 0.5, -1.0, 1.0),
            5 => SnapDiagonal(start, (-dx - dy) * 0.5, -1.0, -1.0),
            7 => SnapDiagonal(start, (dx - dy) * 0.5, 1.0, -1.0),
            _ => rawEnd
        };
    }

    private static Point SnapDiagonal(Point start, double delta, double signX, double signY) =>
        new(start.X + delta * signX, start.Y + delta * signY);
}
