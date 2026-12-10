# Walkthrough: Issue #50 もとに戻す/やり直しを手書きにも対応させる

## 1. 実装概要
Issue #50 に対応し、詳細エディタにおけるすべての手書き操作（ペン描画・蛍光ペン描画・直線描画・全体消し・部分消し・選択移動/リサイズ/削除）をドキュメント単位の Undo / Redo 履歴へ統合し、タイトルバー左側へクイックアクセスボタンとして常時配置しました。

---

## 2. 主な変更内容

### 2.1 Core 層: Undo / Redo 拡張と手書きコマンド
- **`src/PDFBinder.Core/Services/IUndoRedoService.cs`** / **`UndoRedoService.cs`**:
  - 履歴の最大保持件数（`MaxHistoryCount`）を `100` から `200` に拡張しました。
  - すでに適用済みの操作をそのまま履歴へ積む `Record(IUndoableCommand)`、直近コマンド参照用の `PeekUndo()` / `PeekRedo()`、動的ツールチップ表示用の `NextUndoDescription` / `NextRedoDescription` を追加しました。
- **`src/PDFBinder.Core/Services/InkUndoCommands.cs`（新規）**:
  - 手書き用コマンド識別インターフェース `IInkUndoableCommand`（`TargetPage` を保持）を定義しました。
  - `AddStrokeCommand`（ペン・蛍光ペン・直線描画の追加/取消）、`ReplacePageStrokesCommand`（全体消し・部分消し・選択削除時の Z 順序保持置換）、`TransformStrokesCommand`（選択移動・サイズ変更の座標および属性復元・`IsModified` / `IsThumbnailDirty` 更新）を実装しました。

### 2.2 App 層 ViewModel / Model: 履歴統合とビュー追従
- **`src/PDFBinder.App/Models/DocumentSession.cs`**:
  - セッション生成時に `DetailEditor.UndoRedoService` へドキュメント専用の `UndoRedoService` が確実に接続されるよう統一しました。
- **`src/PDFBinder.App/ViewModels/DetailEditorViewModel.cs`**:
  - 未使用だった旧ストローク履歴フィールド（`_strokeUndoStack`, `_strokeRedoStack`, `CanUndoStroke`, `CanRedoStroke`）を削除しました。
  - `UndoRedoService`、`InkStrokesExternallyModified` イベント、`RecordInkCommand`、`NotifyInkExternallyModified`、`IsPageCurrentlyVisible` を追加しました。
- **`src/PDFBinder.App/ViewModels/MainViewModel.cs`**:
  - 次の操作名を動的に反映する `UndoToolTip` / `RedoToolTip` プロパティを追加しました（例: `元に戻す: ペンの描画 (Ctrl+Z)`）。
  - `Undo()` / `Redo()` で `IInkUndoableCommand` を判定し、詳細ビュー全体をリセットすることなく対象ページのストロークキャッシュ・`EditorInkCanvas`・サムネイルを更新するようにしました。
  - 詳細ビュー表示中に現在表示範囲外（別ページ）の手書き操作を Undo / Redo した場合は、対象ページへ自動でスクロール／移動します（グリッドビュー時は一覧表示を維持したままサムネイルを更新）。

### 2.3 `EditorInkCanvas` での全手書き操作キャプチャ
- **`src/PDFBinder.App/Controls/EditorInkCanvas.cs`**:
  - **描画（ペン・蛍光ペン・直線）**: `CommitNewStroke` 経由で `AddStrokeCommand` を記録します。
  - **消しゴム（全体消し・部分消し）**: `BeginEraseSession` / `CommitEraseSession` により、ペンダウン〜ペンアップの 1 ドラッグ操作を 1 つの `ReplacePageStrokesCommand` にまとめて記録します。
  - **選択ツール（削除・移動・サイズ変更）**: `Delete` キー等による削除は `OnCanvasStrokesChanged` で `ReplacePageStrokesCommand` として記録し、移動・リサイズは `OnSelectionMoving` / `OnSelectionMoved` および `OnSelectionResizing` / `OnSelectionResized` で 1 ドラッグを 1 つの `TransformStrokesCommand` として記録します。
  - 外部（Undo / Redo）変更通知 `InkStrokesExternallyModified` を購読し、選択枠の解除とキャンバス／キャッシュ同期を行います。

### 2.4 タイトルバーへのクイックアクセス配置（UI / XAML）
- **`src/PDFBinder.App/App.xaml`**:
  - タイトルバー用の `TitleBarQuickAccessButtonStyle`（28×28、無効時もツールチップ表示有効）を追加しました。
- **`src/PDFBinder.App/MainWindow.xaml`**:
  - タイトルバー左側を `[アイコン] [↩][↪] | [編集][手書き][表示]` の並びに変更し、`QuickAccessUndoButton` / `QuickAccessRedoButton` に `UndoToolTip` / `RedoToolTip` をバインドしました。
  - 「編集」タブ末尾の重複していた「元に戻す」「やり直す」ボタンおよび直前の区切り線を削除しました。

### 2.5 ドキュメント・バージョン・テスト
- **`tests/PDFBinder.Tests/InkUndoRedoTests.cs`（新規）**:
  - 200 件上限、`Record` / `Peek` / `Description`、`AddStrokeCommand`、`ReplacePageStrokesCommand`、`TransformStrokesCommand`、ページ操作と手書き操作の時系列混在、動的ツールチップ、別ページ自動スクロール、グリッドビュー維持、消しゴム 1 ドラッグ集約、選択変形復元、タイトルバーボタン存在確認の計 10 件のテストを追加しました。
- **`Directory.Build.props`** / **`CHANGELOG.md`** / **`docs/basic_design.md`** / **`docs/PROJECT.md`**:
  - バージョンを `0.21.1` → `0.22.0` へ更新し、リリースノート・基本設計書・機能インベントリを同期しました。

---

## 3. 検証結果

### ビルド検証
- `dotnet build --no-restore -p:UseSharedCompilation=false -m:1`: **成功**（0 警告、0 エラー）

### 単体テスト（xUnit）
- 新規テスト `InkUndoRedoTests`（10 件）: **10 / 10 成功**
- 全単体テスト `dotnet test tests\PDFBinder.Tests\PDFBinder.Tests.csproj --no-build`: **合計 892 件、合格 892、失敗 0、スキップ 0**

---

## 4. 手動確認チェックリスト（ユーザー確認用）
- [ ] タイトルバー左側に `[アイコン] [↩][↪] | [編集][手書き][表示]` が収まり、最小ウィンドウ幅（750px）でも中央のファイル切り替えプルダウンと重ならないこと
- [ ] どのタブ（「編集」「手書き」「表示」）を開いていてもタイトルバーの `↩` / `↪` を 1 クリックで操作でき、ホバー時に次の操作名がツールチップ表示されること
- [ ] ペン・蛍光ペン・直線・全体消し・部分消し・選択（移動／リサイズ／`Delete`）のすべてが `Ctrl+Z` / `Ctrl+Y` およびボタンで元に戻せる・やり直せること
- [ ] ページ操作（回転・削除など）と手書き操作を混在させても時系列順に戻る・やり直せること
- [ ] 別ページに手書きしてから別ページへ移動し、`Ctrl+Z` を押すと対象ページへ自動移動して変化が確認できること
