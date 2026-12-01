using System.Windows.Controls;

namespace PDFBinder.App.Views;

/// <summary>
/// エラーおよび警告メッセージを表示するインアプリ・モーダルオーバーレイコントロール。
/// </summary>
public partial class ErrorDialogOverlayControl : UserControl
{
    /// <summary>
    /// <see cref="ErrorDialogOverlayControl"/> クラスの新しいインスタンスを初期化します。
    /// </summary>
    public ErrorDialogOverlayControl()
    {
        InitializeComponent();
    }
}
