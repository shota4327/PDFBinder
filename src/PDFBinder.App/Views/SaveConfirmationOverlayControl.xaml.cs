using System.Windows.Controls;

namespace PDFBinder.App.Views;

/// <summary>
/// 未保存変更の保存確認を行うインアプリ・モーダルオーバーレイコントロール。
/// </summary>
public partial class SaveConfirmationOverlayControl : UserControl
{
    /// <summary>
    /// <see cref="SaveConfirmationOverlayControl"/> クラスの新しいインスタンスを初期化します。
    /// </summary>
    public SaveConfirmationOverlayControl()
    {
        InitializeComponent();
    }
}
