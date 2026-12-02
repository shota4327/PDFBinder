using System.Windows;
using PDFBinder.App.Helpers;
using Xunit;

namespace PDFBinder.Tests.Helpers;

/// <summary>
/// <see cref="WindowDropTargetHelper"/> のドラッグ閾値・領域・ウィンドウ座標判定に関する単体テスト
/// </summary>
public class WindowDropTargetHelperTests
{
    private sealed class DummyWindow
    {
        public string Name { get; }
        public DummyWindow(string name) => Name = name;
    }

    [Fact]
    public void HasExceededDragThreshold_BelowThreshold_ReturnsFalse()
    {
        var start = new Point(100, 100);
        var current = new Point(103, 98);

        Assert.False(WindowDropTargetHelper.HasExceededDragThreshold(start, current, 4, 4));
    }

    [Theory]
    [InlineData(104, 100)]
    [InlineData(96, 100)]
    [InlineData(100, 104)]
    [InlineData(100, 96)]
    public void HasExceededDragThreshold_AtOrAboveThreshold_ReturnsTrue(double x, double y)
    {
        var start = new Point(100, 100);
        var current = new Point(x, y);

        Assert.True(WindowDropTargetHelper.HasExceededDragThreshold(start, current, 4, 4));
    }

    [Fact]
    public void IsInsideRect_ChecksBoundsAndEmptyRect()
    {
        var rect = new Rect(10, 20, 100, 50);

        Assert.True(WindowDropTargetHelper.IsInsideRect(new Point(10, 20), rect));
        Assert.True(WindowDropTargetHelper.IsInsideRect(new Point(60, 45), rect));
        Assert.False(WindowDropTargetHelper.IsInsideRect(new Point(9, 45), rect));
        Assert.False(WindowDropTargetHelper.IsInsideRect(new Point(60, 71), rect));
        Assert.False(WindowDropTargetHelper.IsInsideRect(new Point(10, 20), Rect.Empty));
    }

    [Fact]
    public void FindTargetWindow_SkipsHiddenAndMinimized_ReturnsFrontmostHit()
    {
        var hidden = new DummyWindow("Hidden");
        var minimized = new DummyWindow("Minimized");
        var front = new DummyWindow("Front");
        var back = new DummyWindow("Back");

        var candidates = new[]
        {
            new WindowBoundsEntry<DummyWindow>(hidden, new Rect(0, 0, 500, 500), IsVisible: false, IsMinimized: false),
            new WindowBoundsEntry<DummyWindow>(minimized, new Rect(0, 0, 500, 500), IsVisible: true, IsMinimized: true),
            new WindowBoundsEntry<DummyWindow>(front, new Rect(100, 100, 400, 300), IsVisible: true, IsMinimized: false),
            new WindowBoundsEntry<DummyWindow>(back, new Rect(0, 0, 600, 600), IsVisible: true, IsMinimized: false),
        };

        // 重なっている領域では前面の Front が選ばれる
        Assert.Same(front, WindowDropTargetHelper.FindTargetWindow(new Point(150, 150), candidates));
        // Front の外側かつ Back の内側では Back が選ばれる
        Assert.Same(back, WindowDropTargetHelper.FindTargetWindow(new Point(50, 50), candidates));
        // 全ウィンドウの外側では null
        Assert.Null(WindowDropTargetHelper.FindTargetWindow(new Point(700, 700), candidates));
    }

    [Fact]
    public void CalculateNewWindowPosition_ClampsWithinWorkArea()
    {
        var workArea = new Rect(0, 0, 1920, 1040);

        // 通常位置
        var normal = WindowDropTargetHelper.CalculateNewWindowPosition(
            new Point(500, 300), 1100, 760, workArea);
        Assert.Equal(new Point(460, 280), normal);

        // 左上端クランプ
        var topLeft = WindowDropTargetHelper.CalculateNewWindowPosition(
            new Point(10, 5), 1100, 760, workArea);
        Assert.Equal(new Point(0, 0), topLeft);

        // 右下端クランプ
        var bottomRight = WindowDropTargetHelper.CalculateNewWindowPosition(
            new Point(1900, 1020), 1100, 760, workArea);
        Assert.Equal(new Point(820, 280), bottomRight);
    }

    [Fact]
    public void CalculateCascadedWindowPosition_OffsetsAndWrapsAtWorkAreaEdge()
    {
        var workArea = new Rect(0, 0, 1920, 1040);

        // 通常カスケード
        var normal = WindowDropTargetHelper.CalculateCascadedWindowPosition(
            new Rect(100, 100, 1100, 760), 1100, 760, workArea);
        Assert.Equal(new Point(130, 130), normal);

        // 右下に近すぎる場合は作業領域左上側に折り返し
        var wrapped = WindowDropTargetHelper.CalculateCascadedWindowPosition(
            new Rect(810, 270, 1100, 760), 1100, 760, workArea);
        Assert.Equal(new Point(30, 30), wrapped);
    }
}
