# [検証報告] Issue #176: 新しいウィンドウで開くをサポート

## 実装概要

Issue #176 の要件に基づき、複数ウィンドウでのドキュメント操作・比較・切り離し・統合を安全かつ直感的に行えるよう以下の機能を実装しました。

### 1. 表示タブへの「新しいウィンドウ」ボタン追加 (`Ctrl+N`)
- [MainWindow.xaml](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml) の「表示」タブ末尾に「新しいウィンドウ」ボタンを配置し、`Window.InputBindings` に `Ctrl+N` ショートカットを登録しました。
- [MainViewModel.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/ViewModels/MainViewModel.cs) に `OpenNewWindowCommand` / `RequestOpenNewWindow` デリゲートを追加し、[App.xaml.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/App.xaml.cs) の `OpenNewEmptyWindow` からカスケード配置された空の新しい `MainWindow` を開くようにしました。

### 2. ファイル選択プルダウンからのドラッグ＆ドロップ切り離し／他ウィンドウ移動
- [WindowDropTargetHelper.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/Helpers/WindowDropTargetHelper.cs) を新設し、ドラッグ開始閾値判定、ポップアップ矩形内判定、他ウィンドウのヒットテスト判定、ドロップ先／カスケード表示位置の作業領域クランプ計算を純粋ロジックとして実装しました。
- [MainWindow.xaml.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs) にプルダウン項目からのマウスドラッグ検知・カーソル追従半透明プレビューウィンドウ・`Esc` キャンセル・ドロップ振り分け処理を実装しました。
  - **1ファイルのみ開いている場合**: `CanDetachDocument` が `false` となり、誤操作による切り離しを無効化しています。
  - **2ファイル以上開いている場合**: プルダウン外へドラッグして離すと、元のウィンドウからセッション（未保存変更・手書きインク・Undo/Redo履歴・表示状態）を破棄せずに切り離し、別ウィンドウ上ならそのウィンドウへ統合、ウィンドウ外なら新規ウィンドウを作成して表示します。プルダウン内に戻して離した場合や `Esc` キー押下時はキャンセルされます。

### 3. 直近アクティブウィンドウ選択強化とクロスウィンドウ重複オープン抑止
- [WindowActivationHelper.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/Helpers/WindowActivationHelper.cs) のアクティブ履歴を単調増加シーケンス番号（`Interlocked.Increment`）による厳密な順序管理へ改善し、直前に操作されていたウィンドウへ確実に新規ファイルが開かれるようにしました。
- `FindWindowWithOpenDocument` および `TryActivateWindowWithDocument` を追加し、[App.xaml.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/App.xaml.cs)（IPC起動時）および [MainViewModel.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/ViewModels/MainViewModel.cs)（ファイルを開く／ドロップ時）の両方から、既に別ウィンドウで開いているファイルを再度開こうとした場合に重複オープンせず既存ウィンドウを最前面表示して該当ファイルへ切り替えるようにしました。

### 4. バージョン・ドキュメント・テスト同期
- [Directory.Build.props](file:///c:/Git/PDFBinder/Directory.Build.props) を `0.19.2` → `0.20.0` に更新し、[CHANGELOG.md](file:///c:/Git/PDFBinder/CHANGELOG.md)、[basic_design.md](file:///c:/Git/PDFBinder/docs/basic_design.md)、[README.md](file:///c:/Git/PDFBinder/README.md)、[PROJECT.md](file:///c:/Git/PDFBinder/docs/PROJECT.md) を最新化しました。
- [WindowDropTargetHelperTests.cs](file:///c:/Git/PDFBinder/tests/PDFBinder.Tests/Helpers/WindowDropTargetHelperTests.cs) および [MainViewModelMultiWindowTests.cs](file:///c:/Git/PDFBinder/tests/PDFBinder.Tests/ViewModels/MainViewModelMultiWindowTests.cs) を追加しました。

### 5. 実機フィードバックに基づくプルダウンドラッグ方式の修正
- 初回実装では `Popup` を閉じた直後の `MainWindow.CaptureMouse()` がポップアップ終了処理と競合して即座にキャプチャ解除され、また `FileDropdownItemButtonStyle` がフォーカス奪取して `StaysOpen="False"` のポップアップが押下瞬間に閉じる問題がありました。
- [App.xaml](file:///c:/Git/PDFBinder/src/PDFBinder.App/App.xaml) の `FileDropdownItemButtonStyle` に `Focusable="False"` を追加し、[MainWindow.xaml](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml) / [MainWindow.xaml.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs) を項目側マウスキャプチャ＋`DragDrop.DoDragDrop`（OLE ドラッグ＆ドロップ）＋`GetCursorPos`（DIP 変換）方式へ修正しました。これにより押下瞬間にプルダウンが閉じず、閾値未満のクリックでは通常のタブ切り替え、閾値以上のドラッグでは別ウィンドウ化・他ウィンドウ移動が確実に動作します。

---

## 検証結果

### 自動テスト (`dotnet test`)
- 実行コマンド: `dotnet test`
- 結果: **全 855 件合格（失敗: 0、スキップ: 0）**

### ビルド検証 (`dotnet build`)
- 実行コマンド: `dotnet build`
- 結果: **成功（警告: 0、エラー: 0）**
