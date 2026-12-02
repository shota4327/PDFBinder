# [実装計画] Issue #176: 新しいウィンドウで開くをサポート

複数PDFを並べて比較・参照・編集できるよう、表示タブへの「新しいウィンドウ」ボタン追加、タイトルバー中央のファイル選択プルダウンからのドラッグ＆ドロップによる別ウィンドウ化（または他ウィンドウへの移動）、および複数ウィンドウ環境におけるファイルオープン時のウィンドウ選択・重複オープン抑止を実装します。

## ユーザー確認・合意済み仕様

1. **表示タブ「新しいウィンドウ」ボタン**:
   - 空の新しいウィンドウを開く（新規ファイルを開く・ドラッグ＆ドロップできる状態）。
   - ショートカットキー `Ctrl+N` も割り当てる。
2. **ファイル選択プルダウンからのドラッグ切り離し**:
   - 元のウィンドウから切り離して移動する（未保存編集・インク・Undo/Redo履歴・表示状態もすべて引き継ぐ）。
   - 元のウィンドウにファイルが1つしかない場合は切り離し無効とする。
3. **ドロップ先判定（別ウィンドウ化の発動条件）**:
   - プルダウンポップアップの外へドラッグして離したら新規ウィンドウを開く。
   - 別の既存 PDF Binder ウィンドウ上にドロップした場合は、そのウィンドウへ移動（統合）する。
   - プルダウン内へ戻して離した場合や `Esc` キー押下時はキャンセルする。
4. **重複ファイルのクロスウィンドウ制御**:
   - 別ウィンドウで既に開いているファイルをエクスプローラー等（IPC経由）やファイルを開く／ドロップから再度開こうとした場合は、既に開いているウィンドウを最前面に表示し、該当ファイルへ切り替える（二重編集による上書き事故を防止）。
5. **直前に使用されていたウィンドウへのオープン**:
   - 新しいファイルを開く際は、既存の `WindowActivationHelper` による直近アクティブウィンドウ追跡を強化（単調増加シーケンス番号による厳密な順序保証）し、直前に操作されていたウィンドウで開く。

---

## 変更対象ファイルと設計詳細

### 1. ウィンドウアクティブ管理・クロスウィンドウ検索の強化
- **`src/PDFBinder.App/Helpers/WindowActivationHelper.cs`** [MODIFY]
  - アクティブ順管理を `DateTime.UtcNow` から単調増加シーケンス番号（`long`）へ改善し、短時間での連続切替時の同値タイを防止。
  - 現在開いている全 `MainWindow` の取得（`GetOpenWindows()`）および、指定パスを既に開いているウィンドウ・セッションを検索する `FindWindowWithOpenDocument(string filePath)` を追加。
  - 既存ウィンドウのアクティブ化＋該当セッション切替を行うヘルパーを提供。

### 2. ドラッグ＆ドロップ先判定・ウィンドウ座標計算ヘルパーの新規作成
- **`src/PDFBinder.App/Helpers/WindowDropTargetHelper.cs`** [NEW]
  - ドラッグ開始閾値判定（`HasExceededDragThreshold`）、ポップアップ領域内判定（`IsInsideRect`）。
  - ドロップ座標（DIP）に基づく他ウィンドウのヒットテスト判定（`FindTargetWindow`）。
  - 新規ウィンドウの表示位置計算（ドロップ位置または元ウィンドウからのカスケード位置をワークエリア内にクランプする `CalculateNewWindowPosition` / `CalculateCascadedWindowPosition`）を純粋なテスト可能ロジックとして実装。

### 3. MainViewModel へのセッション移動・新規ウィンドウ・重複チェック連携の追加
- **`src/PDFBinder.App/ViewModels/MainViewModel.cs`** [MODIFY]
  - `RequestOpenNewWindow` デリゲートおよび `[RelayCommand] OpenNewWindow()` を追加。
  - `TryActivateOpenDocumentInOtherWindow` デリゲートを追加し、`OpenSingleDocumentAsync` で同一ウィンドウ内に無い場合、他ウィンドウで既に開かれているかをチェックして重複オープンを抑止。
  - セッション移動用メソッドを追加:
    - `CanDetachDocument(DocumentSession? session)`: `Documents.Count > 1` かつ対象セッションが存在する場合のみ `true`。
    - `DetachDocumentSessionAsync(DocumentSession session)`: セッションを破棄（`Dispose`）せずにイベント購読解除・キャッシュ整理・元ウィンドウの次セッション切替を実施。
    - `AttachDocumentSession(DocumentSession session)`: `RegisterBinderInkMarker` 登録・空の名称未設定セッション置換・`Documents` 追加・アクティブ化を実施。

### 4. アプリケーションレベルのウィンドウ生成・ファイルオープン制御
- **`src/PDFBinder.App/App.xaml.cs`** [MODIFY]
  - `OpenNewEmptyWindow(MainWindow? sourceWindow = null)` および `OpenWindowWithSession(DocumentSession session, Point? dropPositionDip = null)` のウィンドウ生成・配置・最前面化メソッドを追加。
  - `OpenInExistingActiveWindowAsync` にて、各ファイルを開く前に `WindowActivationHelper.FindWindowWithOpenDocument` で既に開いているウィンドウがあればそこをアクティブ化・タブ切替し、未オープンであれば直近アクティブウィンドウで開くように改修。

### 5. UIレイアウト・ショートカット・プルダウンドラッグ対応
- **`src/PDFBinder.App/MainWindow.xaml`** [MODIFY]
  - `Window.InputBindings` に `Ctrl+N` → `OpenNewWindowCommand` を追加。
  - 「表示」タブの末尾にセパレーターと「ウィンドウ」グループを追加し、「新しいウィンドウ」ボタン（Material Symbols `&#xE89E;` `open_in_new`、ツールチップ `新しいウィンドウを開く (Ctrl+N)`）を配置。
  - タイトルバー中央の `FileDropdownPopup` 内ファイル項目ボタンにドラッグ開始検知用イベント（`PreviewMouseLeftButtonDown` / `PreviewMouseMove`）を追加。
- **`src/PDFBinder.App/MainWindow.xaml.cs`** [MODIFY]
  - `vm.RequestOpenNewWindow` および `vm.TryActivateOpenDocumentInOtherWindow` の接続。
  - ファイル選択プルダウンからのドラッグ切り離しコントローラー実装（マウスキャプチャ + カーソル追従の半透明フローティングプレビューウィンドウ表示、`Esc` キャンセル対応、ドロップ時の「ポップアップ内キャンセル / 他ウィンドウへ移動 / 新規ウィンドウ作成」振り分け）。
  - High-DPI / マルチモニター対応のため物理ピクセルと WPF DIP の変換を `PresentationSource` で適切に処理。

### 6. ドキュメント・バージョン同期
- **`Directory.Build.props`** [MODIFY]
  - 新機能追加に伴いマイナーバージョンをインクリメント（`0.19.2` → `0.20.0`）。
- **`CHANGELOG.md`** [MODIFY]
  - エンドユーザー向け記述で `## [0.20.0] - 2026-12-02` を追加（最上部に空の `## [Unreleased]` 維持）。
- **`docs/basic_design.md` / `README.md` / `docs/PROJECT.md`** [MODIFY]
  - 「新しいウィンドウ」ボタン（`Ctrl+N`）およびファイル選択プルダウンからのドラッグ切り離し仕様を同期。

### 7. 単体テストの追加
- **`tests/PDFBinder.Tests/Helpers/WindowDropTargetHelperTests.cs`** [NEW]
  - ドラッグ閾値、ポップアップ内判定、他ウィンドウヒットテスト、ワークエリアクランプ・カスケード座標計算のテスト。
- **`tests/PDFBinder.Tests/ViewModels/MainViewModelMultiWindowTests.cs`** [NEW]
  - `CanDetachDocument`（1件のみ時は `false`、2件以上は `true`）。
  - `DetachDocumentSessionAsync` / `AttachDocumentSession` によるセッション移動（未保存状態・Undo履歴・ページ状態維持、元ウィンドウの次セッション切替）。
  - `OpenNewWindowCommand`、`TryActivateOpenDocumentInOtherWindow` による重複オープン抑止のテスト。

---

## 検証計画 (Verification Plan)

### 自動テスト (Automated Tests)
- `dotnet test` を実行し、既存テストおよび新規追加テストがすべて 100% PASS することを確認。
- `dotnet build` を実行し、警告・エラーなくビルドが成功することを確認。

### 手動検証 (Manual Verification)
1. **「新しいウィンドウ」ボタン & `Ctrl+N`**:
   - 表示タブの「新しいウィンドウ」ボタンおよび `Ctrl+N` で空の新しいウィンドウが開き、ファイルのオープンやドロップが可能なことを確認。
2. **プルダウンからのドラッグ切り離し**:
   - 1ファイルのみ開いている場合はドラッグ切り離しが発生しないことを確認。
   - 2ファイル以上開いている状態でプルダウン外へドラッグ＆ドロップすると、未保存変更・Undo履歴・表示状態を保持したまま新ウィンドウへ移動することを確認。
3. **他ウィンドウへのドロップ移動 & キャンセル操作**:
   - 別の PDF Binder ウィンドウ上にドロップすると、そのウィンドウのタブへ移動することを確認。
   - プルダウン内に戻して離した場合およびドラッグ中に `Esc` キーを押した場合はキャンセルされ、元のウィンドウに留まることを確認。
4. **直近アクティブウィンドウへの新規オープン & 重複抑止**:
   - 複数ウィンドウがある状態で、直前に使用していたウィンドウ側で新規ファイルが開かれることを確認。
   - 別ウィンドウで既に開いているファイルを再度開こうとした際、重複オープンせず既存ウィンドウが最前面に表示されて該当ファイルへ切り替わることを確認。
