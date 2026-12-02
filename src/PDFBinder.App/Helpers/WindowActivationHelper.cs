using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using PDFBinder.App.Models;
using PDFBinder.App.ViewModels;

namespace PDFBinder.App.Helpers;

/// <summary>
/// メインウィンドウのアクティブ履歴の追跡および安全な最前面化・フォーカス復元を行うヘルパークラス
/// </summary>
public static class WindowActivationHelper
{
    private static readonly Dictionary<MainWindow, long> WindowActivationOrder = new();
    private static readonly object LockObject = new();
    private static long _activationSequence;

    private const int SwShowMaximized = 3;
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const int AsfwAny = -1;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    /// <summary>
    /// メインウィンドウのアクティブ化イベントおよび終了イベントを購読し、履歴管理に登録します。
    /// </summary>
    /// <param name="window">対象のメインウィンドウ</param>
    public static void RegisterWindow(MainWindow window)
    {
        var order = Interlocked.Increment(ref _activationSequence);
        lock (LockObject)
        {
            WindowActivationOrder[window] = order;
        }

        window.Activated += OnWindowActivated;
        window.Closed += OnWindowClosed;
    }

    /// <summary>
    /// ウィンドウのアクティブ化イベントハンドラー
    /// </summary>
    private static void OnWindowActivated(object? sender, EventArgs e)
    {
        if (sender is not MainWindow window) return;

        var order = Interlocked.Increment(ref _activationSequence);
        lock (LockObject)
        {
            WindowActivationOrder[window] = order;
        }
    }

    /// <summary>
    /// ウィンドウのクローズイベントハンドラー
    /// </summary>
    private static void OnWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not MainWindow window) return;

        window.Activated -= OnWindowActivated;
        window.Closed -= OnWindowClosed;

        lock (LockObject)
        {
            WindowActivationOrder.Remove(window);
        }
    }

    /// <summary>
    /// 現在開いているすべてのメインウィンドウを、直近アクティブ順（新しい順）に取得します。
    /// </summary>
    /// <returns>生存しているメインウィンドウの一覧</returns>
    public static IReadOnlyList<MainWindow> GetOpenWindows()
    {
        List<MainWindow> ordered;
        lock (LockObject)
        {
            ordered = WindowActivationOrder
                .Where(kvp => kvp.Key.IsLoaded)
                .OrderByDescending(kvp => kvp.Value)
                .Select(kvp => kvp.Key)
                .ToList();
        }

        if (ordered.Count > 0)
        {
            return ordered;
        }

        return Application.Current?.Windows
            .OfType<MainWindow>()
            .Where(w => w.IsLoaded)
            .ToList() ?? new List<MainWindow>();
    }

    /// <summary>
    /// 現在開いているメインウィンドウの中で、最も直近にアクティブ（操作）されていたウィンドウを取得します。
    /// </summary>
    /// <returns>直近アクティブなメインウィンドウ（存在しない場合はnull）</returns>
    public static MainWindow? GetMostRecentActiveWindow()
    {
        return GetOpenWindows().FirstOrDefault();
    }

    /// <summary>
    /// 指定されたファイルパスを既に開いている別ウィンドウおよびドキュメントセッションを検索します。
    /// </summary>
    /// <param name="filePath">検索対象のファイルパス</param>
    /// <param name="excludeWindow">検索対象から除外するウィンドウ（省略時は全ウィンドウ対象）</param>
    /// <returns>見つかった場合はウィンドウとセッションの組、見つからない場合は null</returns>
    public static (MainWindow Window, DocumentSession Session)? FindWindowWithOpenDocument(
        string filePath,
        MainWindow? excludeWindow = null)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;

        string targetFullPath = NormalizeFullPath(filePath);

        foreach (var window in GetOpenWindows())
        {
            if (ReferenceEquals(window, excludeWindow)) continue;
            if (window.DataContext is not MainViewModel vm) continue;

            var matchedSession = vm.Documents.FirstOrDefault(d =>
                !string.IsNullOrEmpty(d.Document.FilePath) &&
                string.Equals(NormalizeFullPath(d.Document.FilePath), targetFullPath, StringComparison.OrdinalIgnoreCase));

            if (matchedSession != null)
            {
                return (window, matchedSession);
            }
        }

        return null;
    }

    /// <summary>
    /// 指定されたファイルパスが別ウィンドウで既に開かれている場合、そのウィンドウを最前面に表示し該当ファイルへ切り替えます。
    /// </summary>
    /// <param name="filePath">確認対象のファイルパス</param>
    /// <param name="excludeWindow">検索対象から除外するウィンドウ（省略時は全ウィンドウ対象）</param>
    /// <returns>既存ウィンドウでアクティブ化できた場合は true、未オープンの場合は false</returns>
    public static bool TryActivateWindowWithDocument(string filePath, MainWindow? excludeWindow = null)
    {
        var found = FindWindowWithOpenDocument(filePath, excludeWindow);
        if (found == null) return false;

        var (window, session) = found.Value;
        if (window.DataContext is MainViewModel vm)
        {
            vm.ActiveSession = session;
            vm.StatusMessage = $"{session.Document.FileName} を表示しました。";
        }

        BringToForeground(window);
        return true;
    }

    private static string NormalizeFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    /// <summary>
    /// 指定されたウィンドウの表示状態（最大化・通常表示）を維持したまま、最小化時は適切に復元し、最前面（アクティブ状態）に表示します。
    /// </summary>
    /// <param name="window">対象のウィンドウ</param>
    public static void BringToForeground(Window window)
    {
        bool wasMinimized = window.WindowState == WindowState.Minimized;
        if (wasMinimized)
        {
            // 最小化前の状態（最大化または通常表示）へ復元
            window.WindowState = (window is MainWindow mw && mw.PreviousWindowState == WindowState.Maximized)
                ? WindowState.Maximized
                : WindowState.Normal;
        }

        window.Show();
        window.Activate();

        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            if (wasMinimized)
            {
                // 最小化から復元する場合は、目標のウィンドウ状態に合わせて最大化(SW_SHOWMAXIMIZED)または通常復元(SW_RESTORE)を実行
                int showCmd = (window.WindowState == WindowState.Maximized) ? SwShowMaximized : SwRestore;
                ShowWindow(hwnd, showCmd);
            }
            else if (window.WindowState == WindowState.Maximized)
            {
                // 既に最大化表示されている場合は、SwRestore(9)を呼ぶと通常表示に縮小復元されてしまうためSwShow(5)を実行
                ShowWindow(hwnd, SwShow);
            }
            else
            {
                ShowWindow(hwnd, SwRestore);
            }

            SetForegroundWindow(hwnd);
        }

        // WPF層での一時的なTopmost切り替えによりフォーカスを確実に確立
        window.Topmost = true;
        window.Topmost = false;
        window.Focus();
    }

    /// <summary>
    /// 他のプロセスがフォアグラウンドウィンドウを設定することを許可します。
    /// IPCクライアントが終了直前に呼び出します。
    /// </summary>
    public static void GrantForegroundPermission()
    {
        try
        {
            AllowSetForegroundWindow(AsfwAny);
        }
        catch
        {
            // Win32呼び出し失敗時は安全に無視
        }
    }
}
