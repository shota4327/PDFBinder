using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFBinder.App.ViewModels;

namespace PDFBinder.App.Views;

/// <summary>
/// パスワード保護されたPDFのロック解除パスワードを入力するインアプリ・モーダルオーバーレイコントロール。
/// </summary>
public partial class PasswordPromptOverlayControl : UserControl
{
    /// <summary>
    /// <see cref="PasswordPromptOverlayControl"/> クラスの新しいインスタンスを初期化します。
    /// </summary>
    public PasswordPromptOverlayControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>
    /// コントロールが読み込まれた際に入力欄を初期化し、パスワード入力ボックスへフォーカスを移動します。
    /// </summary>
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            PasswordInputBox.Password = string.Empty;
            PasswordPlainTextBox.Text = string.Empty;
            PasswordInputBox.Focus();
        }, DispatcherPriority.Input);
    }

    /// <summary>
    /// パスワード入力ボックス（伏せ字）のテキスト変更時にViewModelへ同期します。
    /// </summary>
    private void OnPasswordInputBoxPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.IsPasswordInputMasked)
        {
            vm.PasswordPromptInput = PasswordInputBox.Password;
        }
    }

    /// <summary>
    /// パスワード平文テキストボックスの変更時に伏せ字入力ボックスへ同期します。
    /// </summary>
    private void OnPasswordPlainTextBoxTextChanged(object sender, TextChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.IsPasswordInputMasked)
        {
            if (PasswordInputBox.Password != PasswordPlainTextBox.Text)
            {
                PasswordInputBox.Password = PasswordPlainTextBox.Text;
            }
        }
    }
}
