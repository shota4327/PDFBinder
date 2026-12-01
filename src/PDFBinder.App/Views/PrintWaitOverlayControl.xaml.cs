using System.Windows.Controls;

namespace PDFBinder.App.Views;

/// <summary>
/// バックグラウンド印刷タスクの完了を待機するインアプリ・モーダルオーバーレイコントロール。
/// </summary>
public partial class PrintWaitOverlayControl : UserControl
{
    /// <summary>
    /// <see cref="PrintWaitOverlayControl"/> クラスの新しいインスタンスを初期化します。
    /// </summary>
    public PrintWaitOverlayControl()
    {
        InitializeComponent();
    }
}
