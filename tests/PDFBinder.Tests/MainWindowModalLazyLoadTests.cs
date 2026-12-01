using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PDFBinder.App;
using PDFBinder.App.ViewModels;
using PDFBinder.App.Views;
using PDFBinder.Core.Models;
using PDFBinder.Core.Services;
using Xunit;

namespace PDFBinder.Tests;

/// <summary>
/// <see cref="MainWindow"/> におけるモーダルオーバーレイ群（全7種）の遅延生成・アンロード動作を検証する単体テスト。
/// </summary>
public class MainWindowModalLazyLoadTests
{
    private static readonly Type[] AllModalOverlayTypes =
    [
        typeof(SaveConfirmationOverlayControl),
        typeof(PrintDialogOverlayControl),
        typeof(ExportImagesOverlayControl),
        typeof(AboutOverlayControl),
        typeof(ErrorDialogOverlayControl),
        typeof(PrintWaitOverlayControl),
        typeof(PasswordPromptOverlayControl)
    ];

    [Fact]
    public void MainWindow_OnStartup_ShouldNotInstantiateAnyModalOverlayControls()
    {
        RunOnStaThread(() =>
        {
            var window = CreateTestMainWindow();
            try
            {
                var root = LayoutMainWindowContent(window);

                foreach (var overlayType in AllModalOverlayTypes)
                {
                    var found = FindVisualDescendant(root, overlayType);
                    Assert.Null(found);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_WhenEachSimpleModalFlagToggled_ShouldLazyLoadAndUnloadOverlayControl()
    {
        RunOnStaThread(() =>
        {
            var window = CreateTestMainWindow();
            try
            {
                var root = LayoutMainWindowContent(window);
                var vm = Assert.IsType<MainViewModel>(window.DataContext);

                // 1. 未保存確認ダイアログ
                AssertLazyLifecycle(root, typeof(SaveConfirmationOverlayControl),
                    () => vm.IsSaveConfirmationVisible = true,
                    () => vm.IsSaveConfirmationVisible = false,
                    vm);

                // 2. バージョン情報ダイアログ
                AssertLazyLifecycle(root, typeof(AboutOverlayControl),
                    () => vm.IsAboutDialogVisible = true,
                    () => vm.IsAboutDialogVisible = false,
                    vm);

                // 3. エラー・警告通知ダイアログ
                AssertLazyLifecycle(root, typeof(ErrorDialogOverlayControl),
                    () => vm.ShowErrorDialog("テストエラー", "テストメッセージ"),
                    () => vm.CloseErrorDialog(),
                    vm);

                // 4. 印刷タスク待機ダイアログ
                AssertLazyLifecycle(root, typeof(PrintWaitOverlayControl),
                    () => vm.IsPrintWaitDialogVisible = true,
                    () => vm.IsPrintWaitDialogVisible = false,
                    vm);

                // 5. パスワード入力ダイアログ
                AssertLazyLifecycle(root, typeof(PasswordPromptOverlayControl),
                    () => vm.IsPasswordPromptVisible = true,
                    () => vm.IsPasswordPromptVisible = false,
                    vm);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_WhenPrintAndExportDialogsOpened_ShouldLazyLoadWithChildViewModelsAndUnloadOnClose()
    {
        RunOnStaThread(() =>
        {
            var window = CreateTestMainWindow();
            try
            {
                var root = LayoutMainWindowContent(window);
                var vm = Assert.IsType<MainViewModel>(window.DataContext);
                vm.AddBlankPageCommand.Execute(null);

                // 6. 印刷設定・プレビュー確認ダイアログ
                Assert.Null(FindVisualDescendant(root, typeof(PrintDialogOverlayControl)));
                vm.ShowPrintDialog();
                RefreshLayout(root);

                var printOverlay = FindVisualDescendant(root, typeof(PrintDialogOverlayControl)) as FrameworkElement;
                Assert.NotNull(printOverlay);
                Assert.Same(vm.PrintViewModel, printOverlay.DataContext);

                vm.ClosePrintDialog();
                RefreshLayout(root);
                Assert.Null(FindVisualDescendant(root, typeof(PrintDialogOverlayControl)));

                // 7. 画像書き出し設定・プレビュー確認ダイアログ
                Assert.Null(FindVisualDescendant(root, typeof(ExportImagesOverlayControl)));
                vm.ShowExportImagesDialog();
                RefreshLayout(root);

                var exportOverlay = FindVisualDescendant(root, typeof(ExportImagesOverlayControl)) as FrameworkElement;
                Assert.NotNull(exportOverlay);
                Assert.Same(vm.ExportImagesViewModel, exportOverlay.DataContext);

                vm.CloseExportImagesDialog();
                RefreshLayout(root);
                Assert.Null(FindVisualDescendant(root, typeof(ExportImagesOverlayControl)));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void PasswordPromptOverlayControl_WhenPasswordInputChanged_ShouldSyncMaskedAndPlainBoxes()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfApplication();
            var vm = new MainViewModel
            {
                IsPasswordInputMasked = true
            };
            var control = new PasswordPromptOverlayControl
            {
                DataContext = vm
            };

            var passwordBox = Assert.IsType<PasswordBox>(control.FindName("PasswordInputBox"));
            var plainTextBox = Assert.IsType<TextBox>(control.FindName("PasswordPlainTextBox"));

            // 伏せ字入力 -> ViewModel へ同期
            passwordBox.Password = "secret123";
            Assert.Equal("secret123", vm.PasswordPromptInput);

            // 平文表示へ切替 -> 平文編集が PasswordBox へ同期
            vm.IsPasswordInputMasked = false;
            plainTextBox.Text = "updated456";
            Assert.Equal("updated456", passwordBox.Password);
        });
    }

    private static void AssertLazyLifecycle(
        FrameworkElement root,
        Type overlayType,
        Action openAction,
        Action closeAction,
        object expectedDataContext)
    {
        Assert.Null(FindVisualDescendant(root, overlayType));

        openAction();
        RefreshLayout(root);

        var overlay = FindVisualDescendant(root, overlayType) as FrameworkElement;
        Assert.NotNull(overlay);
        Assert.Same(expectedDataContext, overlay.DataContext);

        closeAction();
        RefreshLayout(root);

        Assert.Null(FindVisualDescendant(root, overlayType));
    }

    private static FrameworkElement LayoutMainWindowContent(MainWindow window)
    {
        var root = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        RefreshLayout(root);
        return root;
    }

    private static void RefreshLayout(FrameworkElement root)
    {
        root.Measure(new Size(1100, 760));
        root.Arrange(new Rect(0, 0, 1100, 760));
        root.UpdateLayout();
    }

    private static MainWindow CreateTestMainWindow()
    {
        EnsureWpfApplication();
        var fakeSettings = new StubSettingsService();
        return new MainWindow(fakeSettings);
    }

    private static void EnsureWpfApplication()
    {
        if (Application.Current == null)
        {
            var app = new PDFBinder.App.App
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            app.InitializeComponent();
        }
    }

    private static DependencyObject? FindVisualDescendant(DependencyObject root, Type targetType)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (targetType.IsInstanceOfType(child))
            {
                return child;
            }

            var descendant = FindVisualDescendant(child, targetType);
            if (descendant != null)
            {
                return descendant;
            }
        }

        return null;
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? caughtException = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                caughtException = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        bool finished = thread.Join(TimeSpan.FromSeconds(15));

        Assert.True(finished, "STAスレッド上のテスト実行がタイムアウトしました。");
        Assert.Null(caughtException);
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public AppSettings Load() => new()
        {
            Window = new WindowSettings { Width = 1100, Height = 760, IsMaximized = false }
        };

        public void Save(AppSettings settings)
        {
            // テスト用スタブのため保存処理を行わない
        }
    }
}
