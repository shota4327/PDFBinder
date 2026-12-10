# Issue #50 実装計画: もとに戻す/やり直しを手書きにも対応させる

## 1. 背景と目的
現在、PDF Binder の「元に戻す（Ctrl+Z）」「やり直す（Ctrl+Y）」はページ操作（回転・削除・並び替え・白紙追加・分割など）のみに対応しており、詳細エディタでの手書き操作には対応していない。また、ボタンが「編集」タブの末尾にしか配置されていないため、手書き作業中にボタンから操作するにはタブを行き来する必要がある。

本タスク（Issue #50）では、以下の2点を実現する。
1. **タイトルバー左側のクイックアクセス配置**により、どのタブ（編集・手書き・表示）にいても1クリックで「元に戻す / やり直す」を実行できるようにする。
2. **すべての手書き操作をドキュメント単位の `UndoRedoService` に統合**し、ページ操作と手書き操作を時系列順に元に戻す／やり直すことができるようにする。

---

## 2. 設計方針（決定事項）

| 項目 | 決定仕様 |
| --- | --- |
| **UI配置** | タイトルバー左側へクイックアクセスツールバー方式で常設：`[アプリアイコン] [↩][↪] \| [編集][手書き][表示]` |
| **編集タブ内ボタン** | 重複を避けるため、「編集」タブ末尾の「元に戻す」「やり直す」ボタンと直前の区切り線を削除 |
| **履歴スタック** | ドキュメント単位の `UndoRedoService` にページ操作と手書き操作を統合（時系列順） |
| **対象手書き操作** | ペン描画、蛍光ペン描画、直線描画、全体消しゴム、部分消しゴム、選択ツールでの移動・リサイズ・削除（`Delete`）のすべて |
| **操作の粒度** | ペン・蛍光ペン・直線は 1画＝1操作。全体消し・部分消し・選択移動・選択リサイズは **1ドラッグ（ペンダウン〜ペンアップ）＝1操作** としてまとめる |
| **別ページの挙動** | 詳細ビュー表示中に対象ページが現在表示範囲外の場合は自動でそのページへスクロール／移動。グリッドビュー表示中はビューを切り替えずサムネイルのみ更新 |
| **ツールチップ** | 履歴がある場合は次の操作名を表示（例: `元に戻す: ペンの描画 (Ctrl+Z)`）。履歴がない時は `元に戻す (Ctrl+Z)`（無効時もホバー表示） |
| **履歴保持上限** | `100` 件 → **`200` 件** に拡張 |

---

## 3. 変更対象ファイルと詳細設計

### 3.1 Core 層: 履歴サービス拡張と手書きコマンド群

#### [MODIFY] `src/PDFBinder.Core/Services/IUndoRedoService.cs`
- `IUndoRedoService` に以下を追加:
  - `string? NextUndoDescription { get; }`
  - `string? NextRedoDescription { get; }`
  - `IUndoableCommand? PeekUndo();`
  - `IUndoableCommand? PeekRedo();`
  - `void Record(IUndoableCommand command);`（すでに実行済みの操作をコマンドとして履歴スタックへ積むメソッド。WPF `InkCanvas` がインタラクティブに変更を適用済みの消しゴム・選択移動・リサイズ・削除操作で使用）

#### [MODIFY] `src/PDFBinder.Core/Services/UndoRedoService.cs`
- `MaxHistoryCount` を `100` から `public const int MaxHistoryCount = 200;` に変更。
- `NextUndoDescription`, `NextRedoDescription`, `PeekUndo()`, `PeekRedo()`, `Record(IUndoableCommand command)` を実装。
- `Execute(IUndoableCommand command)` は `command.Execute()` 実行後に `Record(command)` を呼ぶ構成に整理。

#### [NEW] `src/PDFBinder.Core/Services/InkUndoCommands.cs`
- 手書き系コマンドを識別するためのインターフェース `IInkUndoableCommand : IUndoableCommand` を定義:
  - `PdfPageModel TargetPage { get; }`
- 以下の 3 つのコマンドを実装（単一責任原則・30〜50行目安を遵守）:
  1. **`AddStrokeCommand`**: ペン・蛍光ペン・直線描画用
     - `Execute()`: `TargetPage.InkStrokes` にストロークを追加（未登録時）
     - `Undo()`: `TargetPage.InkStrokes` からストロークを削除
  2. **`ReplacePageStrokesCommand`**: 全体消し・部分消し・選択削除（`Delete` 等）用
     - 操作前後の `List<Stroke>`（Z順序を完全保持）を保持
     - `Execute()` / `Undo()`: `TargetPage.InkStrokes` を対象リストで置換（重複発火を最小化し順序を維持）
  3. **`TransformStrokesCommand`**: 選択ツールでの移動・リサイズ用
     - 対象ストロークごとの `(Stroke Stroke, StylusPointCollection BeforePoints, DrawingAttributes BeforeAttributes, StylusPointCollection AfterPoints, DrawingAttributes AfterAttributes)` を保持
     - `Execute()` / `Undo()`: 対象ストロークの `StylusPoints` と `DrawingAttributes` をクローン復元し、`TargetPage.IsModified = true` および `TargetPage.IsThumbnailDirty = true` を設定

---

### 3.2 App 層（ViewModel / Model）: セッション連携・動的ツールチップ・ビュー更新制御

#### [MODIFY] `src/PDFBinder.App/Models/DocumentSession.cs`
- コンストラクタ内で `DetailEditor.UndoRedoService ??= UndoRedoService;` を設定し、どの生成経路でもセッションの `UndoRedoService` が `DetailEditor` に接続されるようにする。

#### [MODIFY] `src/PDFBinder.App/ViewModels/DetailEditorViewModel.cs`
- 未使用の旧フィールド `_strokeUndoStack`, `_strokeRedoStack`, `_canUndoStroke`, `_canRedoStroke` を削除。
- `public IUndoRedoService? UndoRedoService { get; set; }` を追加。
- `public event Action<PdfPageModel>? InkStrokesExternallyModified;` を追加（`TransformStrokesCommand` 等で `StrokesChanged` が発火しないインプレース変更時も `EditorInkCanvas` とキャッシュを確実に同期するため）。
- `public void RecordInkCommand(IInkUndoableCommand command)` を追加（`UndoRedoService?.Record(command)` を呼び出す）。
- `public void NotifyInkExternallyModified(PdfPageModel page)` を追加:
  - 対象ページの `DetailPageItemViewModel` に対してキャッシュ更新（消しゴム／選択モードでない場合）を行い、`InkStrokesExternallyModified?.Invoke(page)` を発火。
- `public bool IsPageCurrentlyVisible(PdfPageModel page)` を追加:
  - `SinglePage`: `CurrentPage == page`
  - `TwoPage`: `CurrentSpreadRow?.LeftPage?.Page == page || CurrentSpreadRow?.RightPage?.Page == page`
  - `Continuous` / `TwoPageContinuous`: `VisiblePagesProvider` がある場合は表示中ページ一覧に `page` が含まれるか判定、未設定時は `CurrentPage == page`

#### [MODIFY] `src/PDFBinder.App/ViewModels/MainViewModel.cs`
- `CreateDocumentSession` で生成した `DetailEditorViewModel` に `UndoRedoService` を連携。
- 動的ツールチップ用プロパティを追加:
  - `UndoToolTip`: `CurrentUndoRedoService.NextUndoDescription` がある場合は `$"元に戻す: {desc} (Ctrl+Z)"`、なければ `"元に戻す (Ctrl+Z)"`
  - `RedoToolTip`: `CurrentUndoRedoService.NextRedoDescription` がある場合は `$"やり直す: {desc} (Ctrl+Y)"`、なければ `"やり直す (Ctrl+Y)"`
  - `CanUndo` / `CanRedo` の通知箇所（`ActiveSession` 切替、`StateChanged`、`NotifySessionStateChanged`）すべてで `UndoToolTip` / `RedoToolTip` の変更通知を発火。
- `Undo()` / `Redo()` を改修:
  - `CanUndo` / `CanRedo` が `false` の場合は早期リターン。
  - 実行前に `PeekUndo()` / `PeekRedo()` でコマンドを取得し、`IInkUndoableCommand` かどうかで後処理を分岐:
    - **手書きコマンドの場合**:
      - `DetailEditor?.InitializeDocument(Document)` は呼ばない（全体再構築やスクロール位置リセットを防止）。
      - `DetailEditor?.NotifyInkExternallyModified(inkCmd.TargetPage)` で対象ページのキャッシュおよび `EditorInkCanvas` を即時更新。
      - `IsDetailViewActive == true` の場合、対象ページが `Document.Pages` に含まれ、かつ `!DetailEditor.IsPageCurrentlyVisible(inkCmd.TargetPage)` であれば `DetailEditor.ScrollToPage(inkCmd.TargetPage)` で自動移動。
      - グリッドビュー・詳細ビュー問わず、対象ページのサムネイルを非同期更新（`_ = UpdatePageThumbnailAsync(inkCmd.TargetPage)`）。グリッドビュー時はビューを強制切替しない。
      - `StatusMessage` に操作名を反映（例: `$"操作を取り消しました（{inkCmd.Description}）。"`）。
    - **ページ操作コマンドの場合**: 従来どおりの処理を維持。

---

### 3.3 App 層（Controls）: `EditorInkCanvas` での全手書き操作キャプチャ

#### [MODIFY] `src/PDFBinder.App/Controls/EditorInkCanvas.cs`
- `DetailEditorViewModel.InkStrokesExternallyModified` を `OnLoaded` / `OnUnloaded` で安全に購読・解除し、対象ページの通知を受けたら `SyncStrokesWithCurrentMode()`（選択ボックスの残留を防ぐため選択解除も含む）または `RequestCacheUpdate()` を実行。
- 各手書き操作の記録処理を追加（30〜50行以内の小さなプライベートメソッドへ分割）:
  1. **ペン・蛍光ペン描画（`OnStrokeCollected` → `CommitNewStroke`）**:
     - マスターへの追加後、`AddStrokeCommand`（説明: 蛍光ペン時は `"蛍光ペンの描画"`、ペン時は `"ペンの描画"`）を `RecordInkCommand` で登録。
  2. **直線描画（`CommitStraightLine`）**:
     - `CommitNewStroke` 経由で `AddStrokeCommand`（説明: `"直線の描画"`）を登録。
  3. **全体消し・部分消し（1ドラッグ＝1操作）**:
     - `BeginEraseSession()`: `OnPreviewMouseDown` / `OnPreviewStylusDown`（`EraserStroke` / `EraserPoint` 時、未開始の場合）で操作前の `PageItem.Page.InkStrokes.ToList()` をスナップショット保存。
     - `CommitEraseSession()`: `OnMouseUp` / `OnStylusUp`（`base` 呼び出し後）および `OnLostMouseCapture` / `OnLostStylusCapture` で、操作前後でストローク列に変化がある場合のみ `ReplacePageStrokesCommand`（説明: `"全体消し"` / `"部分消し"`）を登録。
     - `OnUnloaded` / `OnToolModeChanged` で未確定セッションを安全にクリーンアップ。
  4. **選択ツールでの削除（`Delete` キー等）**:
     - `OnCanvasStrokesChanged` において `ToolMode == EditorToolMode.Select` かつ `!_isErasingSession` で変更が発生した場合、変更前後のスナップショットで `ReplacePageStrokesCommand`（説明: `"ストロークの削除"` / `"ストロークの編集"`）を登録。
  5. **選択ツールでの移動・リサイズ（1ドラッグ＝1操作）**:
     - `OnSelectionMoving` / `OnSelectionResizing`: ドラッグ初回のみ、選択中ストロークごとの `StylusPoints.Clone()` と `DrawingAttributes.Clone()` をスナップショット保存。
     - `OnSelectionMoved` / `OnSelectionResized`: `base` 呼び出し後、変更後の座標・属性を取得し、`TransformStrokesCommand`（説明: `"ストロークの移動"` / `"ストロークのサイズ変更"`）を登録。あわせて `PageItem.Page.IsModified = true` / `IsThumbnailDirty = true` を設定。
     - テスト用内部ヘルパーメソッドも必要に応じて整備。

---

### 3.4 App 層（UI / XAML）: タイトルバーへのクイックアクセス配置

#### [MODIFY] `src/PDFBinder.App/App.xaml`
- タイトルバー用のコンパクトなボタンスタイル `TitleBarQuickAccessButtonStyle` を追加:
  - サイズ `28x28`、`CornerRadius="4"`、ダークテーマのホバー／押下／無効表示、`Focusable="False"`、`ToolTipService.ShowOnDisabled="True"`。

#### [MODIFY] `src/PDFBinder.App/MainWindow.xaml`
- 最上段タイトルバー左側（`Grid.Row="0"`）の並びを `[アプリアイコン] [↩][↪] | [編集][手書き][表示]` に変更。
  - クイックアクセスボタン群に `WindowChrome.IsHitTestVisibleInChrome="True"` を設定し、ドラッグ領域と競合しないようにする。
  - `Command="{Binding UndoCommand}"` / `IsEnabled="{Binding CanUndo}"` / `ToolTip="{Binding UndoToolTip}"`（`Redo` も同様）をバインド。
- 「編集」タブ（`Grid.Row="1"`）末尾の区切り線と「元に戻す」「やり直す」ボタンを削除。

---

### 3.5 ドキュメント・バージョン管理（実装完了時）
- `docs/basic_design.md`: タイトルバーのクイックアクセス配置、手書き Undo/Redo 統合仕様、履歴上限 200 件を反映。
- `docs/PROJECT.md`: 機能インベントリの更新。
- `Directory.Build.props`: 機能改善（手書き Undo/Redo 対応・UI 刷新）のためマイナーバージョンまたはパッチバージョンを 1 回インクリメント（4項目同期更新）。
- `CHANGELOG.md`: エンドユーザー向けリリースノートを更新。
- `docs/plans/issue-50-ink-undo-redo-walkthrough.md`: 検証報告を作成。

---

## 4. 検証計画

### 自動テスト（xUnit）
新規テストファイル `tests/PDFBinder.Tests/InkUndoRedoTests.cs` を追加し、以下を網羅する:
1. `UndoRedoService` の履歴上限が 200 件であること、`Record` / `PeekUndo` / `PeekRedo` / `NextUndoDescription` / `NextRedoDescription` が正しく動作すること。
2. `AddStrokeCommand` の Execute / Undo / Redo（追加・取消・再適用）。
3. `ReplacePageStrokesCommand` の Undo / Redo（全体消し・部分消し・選択削除を模擬し、Z順序が保持されること）。
4. `TransformStrokesCommand` の Undo / Redo（移動・リサイズ後の座標・太さ復元および `IsModified` / `IsThumbnailDirty` 設定）。
5. ページ操作（回転など）と手書き操作を混在させた時系列 Undo / Redo の整合性。
6. `MainViewModel.Undo` / `Redo` において:
   - 手書きコマンド実行時に `UndoToolTip` / `RedoToolTip` が操作名付きで更新されること。
   - 詳細ビューで別ページの手書きを Undo/Redo した際に対象ページへ `ScrollToPageRequested` が発火すること。
   - 現在表示中ページの手書きを Undo/Redo した際は不要な全体再構築が行われず、スクロール移動も発火しないこと。
   - グリッドビュー時は `IsDetailViewActive` が `false` のまま維持されること。
7. 既存テスト全件（`dotnet test`）がパスし、リグレッションがないこと。

### 手動確認チェックリスト（ユーザー確認用）
- タイトルバー左側に `[アイコン] [↩][↪] | [編集][手書き][表示]` が綺麗に並び、最小ウィンドウ幅（750px）でも中央のファイル切り替えプルダウンと重ならないこと。
- どのタブにいてもタイトルバーの `↩` / `↪` を1クリックで実行でき、ホバー時に次の操作名がツールチップ表示されること。
- ペン・蛍光ペン・直線・全体消し・部分消し・選択（移動／リサイズ／Delete）のすべてが `Ctrl+Z` / `Ctrl+Y` およびボタンで正しく元に戻せる・やり直せること。
- 別ページで描いた後にページ移動してから `Ctrl+Z` を押すと、対象ページへ自動移動して変化が確認できること。
