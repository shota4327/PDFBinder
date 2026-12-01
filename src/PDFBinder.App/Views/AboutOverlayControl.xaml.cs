using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using PDFBinder.App.Services;
using PDFBinder.App.ViewModels;

namespace PDFBinder.App.Views;

/// <summary>
/// アプリケーションのバージョンおよびライセンス情報を表示するインアプリ・オーバーレイコントロール。
/// </summary>
public partial class AboutOverlayControl : UserControl
{
    /// <summary>
    /// <see cref="AboutOverlayControl"/> クラスの新しいインスタンスを初期化します。
    /// </summary>
    public AboutOverlayControl()
    {
        InitializeComponent();
        VersionTextBlock.Text = AppVersionHelper.DisplayVersion;
    }

    /// <summary>
    /// ハイパーリンクのクリックイベントハンドラー（既定のブラウザでURLを開く）。
    /// </summary>
    private void OnRequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = e.Uri.AbsoluteUri,
                UseShellExecute = true
            });
            e.Handled = true;
        }
        catch
        {
            // ブラウザ起動失敗時は静かに無視
        }
    }

    /// <summary>
    /// バージョン情報ダイアログの背景（暗転部分）クリック時にダイアログを閉じます。
    /// </summary>
    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.CloseAboutCommand.Execute(null);
        }
    }

    /// <summary>
    /// バージョン情報ダイアログのカード本体クリック時にイベントのバブリングを防止します。
    /// </summary>
    private void OnCardMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }
}
