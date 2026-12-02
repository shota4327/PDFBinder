# [追加検証報告] Issue #176: 単一ファイル表示時のプルダウンドラッグ移動・他ウィンドウ統合対応

## 実装概要

追加ご要望に基づき、開いているファイルが 1 件のみのウィンドウからでもファイル選択プルダウン経由でドラッグ操作を行えるよう拡張しました。

### 1. 単一ファイル時の切り離し許可と空ウィンドウ化制御
- [MainViewModel.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/ViewModels/MainViewModel.cs) の `CanDetachDocument` を 1 ファイル以上（対象セッションがウィンドウ内に存在する）で `true` を返すよう変更しました。
- `DetachDocumentSessionAsync` にて最後の 1 件を切り離した際、`ActiveSession = null` へ安全に遷移し、元ウィンドウ側の未保存フラグ（`HasModifiedDocuments`）が残らないようにしました。

### 2. 他ウィンドウへの統合＋元ウィンドウ自動終了、および自ウィンドウ移動
- [MainWindow.xaml.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs) の `CompleteDocumentDragAsync` を拡張しました:
  - **別ウィンドウ上へドロップした場合**: セッション（未保存変更・手書きインク・Undo/Redo 履歴・表示状態を保持）をドロップ先の既存ウィンドウへ統合して最前面化し、移動元が 1 ファイルのみだった場合は元ウィンドウを自動的に `Close()` します。
  - **別ウィンドウが存在しない場所へドロップした場合（1 ファイルのみ表示中）**: 新規ウィンドウを作成せず、`MoveCurrentWindowToDropPoint` により現在のウィンドウ自体をドロップ位置へ移動します（最大化中であれば通常表示に復元して配置）。
  - ドラッグ中のプレビュー案内テキストも、1 ファイルのみ表示中かつ他ウィンドウ外の場合は「ウィンドウを移動」と表示するよう動的に切り替えました。
- [MainWindow.xaml.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/MainWindow.xaml.cs) および [App.xaml.cs](file:///c:/Git/PDFBinder/src/PDFBinder.App/App.xaml.cs) に `ResolveDropBoundsArea` を導入し、マルチモニター環境でサブモニター側へドロップした際も仮想スクリーン領域基準で自然に配置できるようにしました。

### 3. テスト・ドキュメント同期
- [MainViewModelMultiWindowTests.cs](file:///c:/Git/PDFBinder/tests/PDFBinder.Tests/ViewModels/MainViewModelMultiWindowTests.cs) に単一ファイル時の `CanDetachDocument` および `DetachLastDocument_ClearsSourceWindowWithoutDisposingAndPreservesStateInTarget` テストを追加しました。
- [CHANGELOG.md](file:///c:/Git/PDFBinder/CHANGELOG.md)、[basic_design.md](file:///c:/Git/PDFBinder/docs/basic_design.md)、[README.md](file:///c:/Git/PDFBinder/README.md)、[PROJECT.md](file:///c:/Git/PDFBinder/docs/PROJECT.md) を最新仕様へ同期しました。

---

## 検証結果

### 自動テスト (`dotnet test`)
- 実行コマンド: `dotnet test`
- 結果: **全 858 件合格（失敗: 0、スキップ: 0）**

### ビルド検証 (`dotnet build`)
- 実行コマンド: `dotnet build`
- 結果: **成功（警告: 0、エラー: 0）**
