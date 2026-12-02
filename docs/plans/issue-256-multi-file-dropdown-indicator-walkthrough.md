# 検証報告 (Walkthrough): 複数ファイル表示時の上部ファイル切り替えプルダウンの視認性改善 (Issue #256)

## 1. 変更概要
複数ファイルを開いている状態で、タイトルバー中央のファイル切り替えプルダウンが「複数ファイルを開いていて切り替え可能である」と一目でわかるよう視認性を改善し、あわせてプルダウン一覧でも現在アクティブなファイル行を判別しやすくしました。

### 主な変更点
1. **ViewModel（`src/PDFBinder.App/ViewModels/MainViewModel.cs`）**
   - 2件以上のドキュメントが開かれているかを判定する `HasMultipleOpenDocuments` プロパティを追加しました。
   - 他に開いているドキュメント数を `"+N"` 形式で返す `AdditionalOpenDocumentsBadgeText` プロパティを追加しました（1件以下の場合は空文字）。
   - `Documents.CollectionChanged` イベント内で両プロパティの変更通知を発火するよう更新しました。

2. **スタイル定義（`src/PDFBinder.App/App.xaml`）**
   - プルダウン一覧のアクティブ行用ブラシ `ActiveDropdownRowBrush`（`#243442`）を追加しました。
   - `FileDropdownToggleButtonStyle` に `HasMultipleOpenDocuments == true` の `DataTrigger` を追加し、複数ファイル時のみ薄い背景（`SurfaceSecondaryBrush`）と枠線（`SurfaceBorderBrush`）を表示するようにしました（ホバー・展開状態のトリガーより前に配置し、操作時の視覚フィードバックを維持）。

3. **UIマークアップ（`src/PDFBinder.App/MainWindow.xaml`）**
   - `FileDropdownToggle` 内のファイル名と下向き矢印の間に、`HasMultipleOpenDocuments` で表示制御されるピル型 `+N` バッジ（背景 `SelectedItemBrush` `#094771`、文字色 `TextPrimaryBrush`）を追加しました。
   - `FileDropdownPopup` の各項目行を `Border` でラップし、`IsActive == true` の行に `ActiveDropdownRowBrush` のハイライト背景を適用しました。

4. **単体テスト（`tests/PDFBinder.Tests/ViewModels/MainViewModelMultiFileTests.cs`）**
   - `MultiFileDropdownIndicator_UpdatesCountAndBadgeText_AcrossOpenAndClose` を追加し、0件・1件・2件・3件およびクローズ時の `HasMultipleOpenDocuments` / `AdditionalOpenDocumentsBadgeText` と `PropertyChanged` 通知を検証しました。

5. **ドキュメント・バージョン・変更履歴**
   - `docs/basic_design.md` の統合タイトルバー中央部仕様を更新しました。
   - `Directory.Build.props` のバージョンを `0.20.0` → `0.20.1` に更新しました。
   - `CHANGELOG.md` に `0.20.1` セクションを追加しました。

---

## 2. 検証結果

| 検証項目 | コマンド | 結果 |
| --- | --- | --- |
| 単体テスト | `dotnet test` | **合格**（合計 859件 / 合格 859件 / 失敗 0件 / スキップ 0件） |
| ビルド検証 | `dotnet build` | **成功**（警告 0件 / エラー 0件） |
