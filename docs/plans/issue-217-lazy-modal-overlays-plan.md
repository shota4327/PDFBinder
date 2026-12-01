# 実装計画: MainWindow.xaml における非表示モーダルオーバーレイ群の遅延生成（Issue #217）

## 1. 背景と目的
現在 [`MainWindow.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml) には、7種類のインアプリ・モーダルオーバーレイ（約680行）が `Visibility="Collapsed"` で直接定義されています。
WPFでは要素が `Collapsed` であっても、`MainWindow` の `InitializeComponent()` 時にすべてのXAMLパース、コントロールインスタンス生成（`DropShadowEffect`、`ComboBox`、`RadioButton`、`ScrollViewer`、`PasswordBox` 等）、および初期データバインディング評価がUIスレッド上で同期的に実行されます。

本Issueでは、7種類のモーダルオーバーレイを個別の `UserControl` としてコンポーネント分離し、`MainWindow.xaml` 側で `ContentControl` + `Style.Triggers`（`DataTrigger`）による遅延生成（Lazy Instantiation）構造へ移行することで、起動時の初期 Visual Tree 構築コストと `MainWindow.xaml` / `MainWindow.xaml.cs` の肥大化を同時に削減します。

---

## 2. 設計方針

### 2.1 遅延生成の仕組み（`ContentControl` + `DataTrigger`）
`MainWindow.xaml` の各オーバーレイ領域を以下のように統一します。

- 通常時（表示フラグが `False`）:
  - `Visibility="Collapsed"`
  - `Content="{x:Null}"`
  - `ContentTemplate="{x:Null}"`
  - 子要素・`UserControl`・`DataTemplate`・バインディングは一切インスタンス化されない。
- 表示時（表示フラグが `True`）:
  - `DataTrigger` により `Visibility="Visible"`、`Content="{Binding ...}"`、`ContentTemplate`（対象 `*OverlayControl` を含む `DataTemplate`）をオンデマンド設定。
- 非表示復帰時（表示フラグが `False`）:
  - `DataTrigger` 解除により `Content` / `ContentTemplate` が `null` に戻り、Visual Tree からアンロードされてリソースを解放。

### 2.2 対象モーダルオーバーレイ一覧（全7種）

| # | ダイアログ名 | 表示フラグ | Z-Index | DataContext (`Content`) | コンポーネント（`src/PDFBinder.App/Views/`） |
|---|---|---|---|---|---|
| 1 | 未保存変更確認 | `IsSaveConfirmationVisible` | 1000 | `{Binding}` (`MainViewModel`) | `[NEW] SaveConfirmationOverlayControl` |
| 2 | 印刷設定・プレビュー確認 | `IsPrintDialogVisible` | 1001 | `{Binding PrintViewModel}` | `[NEW] PrintDialogOverlayControl` |
| 3 | 画像書き出し設定・プレビュー確認 | `IsExportImagesDialogVisible` | 1001 | `{Binding ExportImagesViewModel}` | `[NEW] ExportImagesOverlayControl` |
| 4 | バージョン情報 | `IsAboutDialogVisible` | 1002 | `{Binding}` (`MainViewModel`) | `[MODIFY] AboutOverlayControl`（暗転背景と背景クリック処理を内包） |
| 5 | エラー・警告通知 | `IsErrorDialogVisible` | 1005 | `{Binding}` (`MainViewModel`) | `[NEW] ErrorDialogOverlayControl` |
| 6 | 印刷タスク待機 | `IsPrintWaitDialogVisible` | 1006 | `{Binding}` (`MainViewModel`) | `[NEW] PrintWaitOverlayControl` |
| 7 | パスワード入力 | `IsPasswordPromptVisible` | 1007 | `{Binding}` (`MainViewModel`) | `[NEW] PasswordPromptOverlayControl`（入力同期・初期フォーカス制御を内包） |

### 2.3 イベントハンドラー・フォーカス制御の責務移譲
- **`AboutOverlayControl`**:
  - ルートに `<Grid Style="{StaticResource ModalBackdropGridStyle}" MouseDown="OnBackdropMouseDown">` を配置し、内側のカード `<Border>` に `MouseDown="OnCardMouseDown"`（`e.Handled = true`）を設定。
  - これにより [`MainWindow.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs) から `OnAboutBackdropMouseDown` / `OnAboutCardMouseDown` を削除。
- **`PasswordPromptOverlayControl`**:
  - [`MainWindow.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs) にあった `OnPasswordInputBoxPasswordChanged`、`OnPasswordPlainTextBoxTextChanged`、`OnPasswordPromptGridIsVisibleChanged` を `PasswordPromptOverlayControl.xaml.cs` へ移設。
  - 遅延生成時の初期フォーカス・入力欄クリアを確実に行うため、`Loaded` イベントで `Dispatcher.BeginInvoke(..., DispatcherPriority.Input)` により `PasswordInputBox` / `PasswordPlainTextBox` をクリアし `PasswordInputBox.Focus()` を実行。
- **キーボードショートカット（`OnPreviewKeyDown`）**:
  - [`MainWindow.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs) の各 `Handle*KeyDown` メソッドはすべて `MainViewModel` の表示フラグとコマンドのみを参照しており、`x:Name` 依存がないため既存仕様をそのまま維持。

---

## 3. 変更対象ファイル

### 新規作成（View コンポーネント）
- `src/PDFBinder.App/Views/SaveConfirmationOverlayControl.xaml` / `.xaml.cs`
- `src/PDFBinder.App/Views/PrintDialogOverlayControl.xaml` / `.xaml.cs`
- `src/PDFBinder.App/Views/ExportImagesOverlayControl.xaml` / `.xaml.cs`
- `src/PDFBinder.App/Views/ErrorDialogOverlayControl.xaml` / `.xaml.cs`
- `src/PDFBinder.App/Views/PrintWaitOverlayControl.xaml` / `.xaml.cs`
- `src/PDFBinder.App/Views/PasswordPromptOverlayControl.xaml` / `.xaml.cs`

### 既存変更
- [`src/PDFBinder.App/Views/AboutOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/AboutOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/AboutOverlayControl.xaml.cs)
  - 暗転背景 `Grid` とクリックによる閉じる制御をコンポーネント内へ統合。
- [`src/PDFBinder.App/MainWindow.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml)
  - L753–L1436 の直書きモーダル7種を、7つの遅延生成 `ContentControl` 定義へ置換。
- [`src/PDFBinder.App/MainWindow.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs)
  - 移設済みイベントハンドラー5件（バージョン情報背景クリック2件、パスワード入力制御3件）を削除。

### 単体テスト（新規追加）
- `tests/PDFBinder.Tests/MainWindowModalLazyLoadTests.cs`
  1. `MainWindow` 初期化直後に7種類の `*OverlayControl` が Visual Tree / Logical Tree 上に一切生成されていないことを検証。
  2. 各表示フラグ（全7種）を `true` に変更した時のみ対応する `*OverlayControl` が生成・表示され、正しい `DataContext` がバインドされることを検証。
  3. 各表示フラグを `false` に戻した時に `Content` / `ContentTemplate` が解除され、Visual Tree からアンロードされることを検証。
  4. `PasswordPromptOverlayControl` の伏せ字・平文パスワード同期動作を検証。

### ドキュメント・バージョン更新
- [`Directory.Build.props`](file:///c:/Git/PDFBinder/Directory.Build.props): パッチバージョンを `0.19.1` → `0.19.2` へインクリメント。
- [`CHANGELOG.md`](file:///c:/Git/PDFBinder/CHANGELOG.md): `[0.19.2]` セクションにエンドユーザー向けの改善内容（起動時の描画負荷軽減・応答性向上）を追記。
- [`docs/basic_design.md`](file:///c:/Git/PDFBinder/docs/basic_design.md) / [`docs/PROJECT.md`](file:///c:/Git/PDFBinder/docs/PROJECT.md): モーダルオーバーレイの遅延生成コンポーネント構成を最新化。

---

## 4. 検証計画
1. `dotnet test`: 新規追加テストを含む全単体テストが 100% PASS することを確認。
2. `dotnet build`: 警告およびエラーなくビルドが成功することを確認。
3. 既存の `MainWindowInitializationTests`、`StatusBarAndErrorDialogTests`、`UnsavedChangesTests`、`MainViewModelPasswordTests`、`PrintViewModelTests`、`ExportImagesViewModelTests` にリグレッションがないことを確認。
