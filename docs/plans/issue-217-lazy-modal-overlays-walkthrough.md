# 検証報告（Walkthrough）: MainWindow.xaml における非表示モーダルオーバーレイ群の遅延生成（Issue #217）

## 1. 実施した変更内容

### 1.1 モーダルオーバーレイ7種の `UserControl` 分離
[`MainWindow.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml) に直書きされていた7種類のインアプリ・モーダルオーバーレイを、`src/PDFBinder.App/Views/` 配下の独立した `UserControl` として統一構成で切り出しました。

- 新規作成（6種）:
  - [`SaveConfirmationOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/SaveConfirmationOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/SaveConfirmationOverlayControl.xaml.cs): 未保存変更確認ダイアログ
  - [`PrintDialogOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/PrintDialogOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/PrintDialogOverlayControl.xaml.cs): 印刷設定・プレビュー確認ダイアログ
  - [`ExportImagesOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/ExportImagesOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/ExportImagesOverlayControl.xaml.cs): 画像書き出し設定・プレビュー確認ダイアログ
  - [`ErrorDialogOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/ErrorDialogOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/ErrorDialogOverlayControl.xaml.cs): エラー・警告通知ダイアログ
  - [`PrintWaitOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/PrintWaitOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/PrintWaitOverlayControl.xaml.cs): 印刷タスク待機ダイアログ
  - [`PasswordPromptOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/PasswordPromptOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/PasswordPromptOverlayControl.xaml.cs): パスワード入力ダイアログ（`Loaded` 時の初期クリア＆フォーカス移動、および伏せ字/平文同期ハンドラーを内包）
- 既存更新（1種）:
  - [`AboutOverlayControl.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/AboutOverlayControl.xaml) / [`.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Views/AboutOverlayControl.xaml.cs): 暗転背景 `Grid` および背景クリックによるクローズ／カードクリックのバブリング抑止処理をコンポーネント内へ統合

### 1.2 `MainWindow.xaml` / `MainWindow.xaml.cs` の遅延生成化と責務分離
- [`MainWindow.xaml`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml):
  - 約680行あった直書きモーダル7種を、`ContentControl` + `Style.Triggers`（`DataTrigger`）構成へ置換（約500行削減）。
  - 非表示時は `Visibility="Collapsed"` / `Content="{x:Null}"` / `ContentTemplate="{x:Null}"` とし、表示フラグが `True` の間のみ対象 `*OverlayControl` をオンデマンド生成、非表示復帰時は Visual Tree からアンロードする遅延生成構造を実現。
- [`MainWindow.xaml.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs):
  - 各コンポーネントへ移設したイベントハンドラー5件（バージョン情報背景クリック2件、パスワード入力制御3件）を削除し、単一責任を徹底。

### 1.3 単体テスト追加
- [`MainWindowModalLazyLoadTests.cs`](file:///c:/Git/PDFBinder/tests/PDFBinder.Tests/MainWindowModalLazyLoadTests.cs) を新規作成し、以下4件のSTA単体テストを追加:
  1. `MainWindow_OnStartup_ShouldNotInstantiateAnyModalOverlayControls`: 起動直後の Visual Tree に7種の `*OverlayControl` が一切存在しないことを検証
  2. `MainWindow_WhenEachSimpleModalFlagToggled_ShouldLazyLoadAndUnloadOverlayControl`: 保存確認・バージョン情報・エラー通知・印刷待機・パスワード入力の5種について、表示フラグONで遅延生成＋正しい `DataContext` バインド、OFFでアンロードされることを検証
  3. `MainWindow_WhenPrintAndExportDialogsOpened_ShouldLazyLoadWithChildViewModelsAndUnloadOnClose`: 印刷設定・画像書き出しの2種について、`ShowPrintDialog()` / `ShowExportImagesDialog()` 実行時のみ対応する子 ViewModel とともに遅延生成され、クローズ時にアンロードされることを検証
  4. `PasswordPromptOverlayControl_WhenPasswordInputChanged_ShouldSyncMaskedAndPlainBoxes`: パスワード入力コントロールの伏せ字／平文同期を検証

### 1.4 バージョン・ドキュメント同期
- [`Directory.Build.props`](file:///c:/Git/PDFBinder/Directory.Build.props): バージョンを `0.19.1` → `0.19.2` に更新
- [`CHANGELOG.md`](file:///c:/Git/PDFBinder/CHANGELOG.md): `## [0.19.2] - 2026-12-01` セクションを追加
- [`docs/basic_design.md`](file:///c:/Git/PDFBinder/docs/basic_design.md): セクション 6.10 に遅延生成アーキテクチャ仕様を追記
- [`docs/PROJECT.md`](file:///c:/Git/PDFBinder/docs/PROJECT.md): 機能インベントリに `F88` を追加

---

## 2. 検証結果

| 検証項目 | コマンド | 結果 |
|---|---|---|
| 新規単体テスト（遅延生成・同期） | `dotnet test --filter MainWindowModalLazyLoadTests` | **PASS**（4 / 4 合格、失敗 0、スキップ 0） |
| 全単体テストスイート | `dotnet test --no-build` | **PASS**（840 / 840 合格、失敗 0、スキップ 0） |
| 最終ビルド（`0.19.2` 更新後） | `dotnet build` | **成功**（警告 0、エラー 0） |
