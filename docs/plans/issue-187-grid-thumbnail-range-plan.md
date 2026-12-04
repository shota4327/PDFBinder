# 実装計画: グリッドビューにおけるサムネイル生成範囲の限定（表示範囲および前後15ページ） (Issue #187)

## 1. 概要・背景
現在、グリッドビュー（サムネイル一覧表示）では、ドキュメント内の全未生成ページ（1ページ目から最終ページまで）を上限なく直列生成している。そのため、500ページなどの大規模な PDF を開いた際に全件生成による膨大なメモリ消費（約 1.5GB 以上）や長時間の処理待ちが発生する課題がある。

本タスク（Issue #187）では、グリッドビューにおけるサムネイル生成対象を「現在画面（ビューポート）内に表示されているページ範囲およびその前後 15 ページ」に限定し、スクロール操作に追従したデバウンス付き動的生成と表示領域最優先のスケジューリングを導入することで、メモリ消費と CPU 負荷を大幅に削減する。

---

## 2. 設計・仕様方針

1. **生成対象範囲の限定**
   - 現在ビューポート内に表示されているページ範囲（`visibleFirstIndex..visibleLastIndex`）と、その前後 15 ページ（`GridViewThumbnailBufferPages = 15`）のみを生成対象とする。
   - 表示範囲外かつ前後 15 ページより外側の遠いページは、スクロール等で近づくまで生成しない。

2. **処理優先度**
   - 第1優先: 画面内に見えているページ（`visibleFirstIndex..visibleLastIndex` の昇順）のうち、未生成（`Thumbnail == null`）または要再生成（`IsThumbnailDirty == true`）のページ。
   - 第2優先: 前後 15 ページのバッファ領域（距離 `d = 1..15` ごとに前方 `visibleLastIndex + d` → 後方 `visibleFirstIndex - d` の交互順）のうち、未生成または `IsThumbnailDirty == true` のページ。

3. **スクロール追従とデバウンス**
   - `ScrollViewer` のスクロール操作・ビューポート変更・レイアウト変更に応じて現在の可視ページ範囲を算出して ViewModel へ通知する。
   - 縦スクロール移動時はデバウンス（`GridViewThumbnailScrollDebounceMs = 150` ms）を設け、高速スクロール中は旧タスクのキャンセルによって無駄な描画を抑制し、停止後に最新の表示位置を基準として生成を開始する。

---

## 3. 変更対象ファイルと実装内容

### 3.1 `src/PDFBinder.App/Helpers/ThumbnailGridLayoutCalculator.cs`
- バッファ行や余白高さを含まない、純粋なビューポート可視範囲（`verticalOffset` ～ `verticalOffset + viewportHeight` に交差する行のページ範囲）を二分探索で算出する `CalculateVisibleRange(double verticalOffset, double viewportHeight)` メソッドを追加する。

### 3.2 `src/PDFBinder.App/Controls/VirtualizingThumbnailWrapPanel.cs`
- `AttachedScrollViewer` の `VerticalOffset` / `ViewportHeight` と `_layout` を用いて現在の可視ページ範囲 `(int FirstIndex, int LastIndex)` を返す `CalculateVisibleRange()` メソッドを追加する。

### 3.3 `src/PDFBinder.App/ViewModels/MainViewModel.cs`
- 以下の定数を追加する:
  - `GridViewThumbnailBufferPages = 15`
  - `GridViewThumbnailScrollDebounceMs = 150`
  - `GridViewFallbackVisiblePageCount = 20`
- 現在のグリッド可視範囲（`_gridVisibleFirstIndex`, `_gridVisibleLastIndex`）を保持し、ドキュメント切り替え時に初期値へリセットする。
- 優先度付きターゲット算出メソッド `GetGridViewTargetPages(int visibleFirstIndex, int visibleLastIndex, int bufferPages = GridViewThumbnailBufferPages)` を追加する:
  - 第1優先で画面内（`visibleFirstIndex..visibleLastIndex` の昇順）の未生成・ダーティなページを収集する。
  - 第2優先で前後 15 ページのバッファを距離順（`d = 1..bufferPages` について前方 `last + d` → 後方 `first - d` の交互順）で収集する。
  - 範囲外の遠いページは対象外とする。
- `UpdateGridVisibleRange(int firstIndex, int lastIndex, int debounceMs = GridViewThumbnailScrollDebounceMs)` を追加する:
  - 可視範囲を更新し、グリッドビュー表示中（`!IsDetailViewActive`）であれば進行中タスクを適切に制御しつつ、範囲内に未生成・ダーティなページがある場合に `EnsureThumbnailsGeneratedAsync(debounceMs)` をスケジュールする。
- `EnsureThumbnailsGeneratedAsync(int debounceMs = 0)` および `RunEnsureThumbnailsAsync(...)` を改修する:
  - デフォルト引数 `debounceMs = 0` により既存呼び出しとの後方互換性を維持する。
  - デバウンス待機（`Task.Delay(debounceMs, token)`）後に最新の可視範囲から `GetGridViewTargetPages(...)` で対象を取得して順次生成する。高速スクロール中は旧タスクのキャンセルにより無駄な生成を抑止する。
- 既存の全件生成箇所を統一する:
  - `AppendDocumentAsync` 内の `_ = GenerateThumbnailsAsync(prevCount);` を `_ = EnsureThumbnailsGeneratedAsync();` に統一し、不要になった `GenerateThumbnailsAsync` / `UpdatePagesThumbnailsBatchAsync` の扱いを整理する。
  - `RotateSelected` でグリッドビュー表示中に大量ページが回転された場合も、`RotatePageCommand` による `IsThumbnailDirty = true` 設定を確認した上で `EnsureThumbnailsGeneratedAsync()` による範囲限定再生成へ統一し、全ページ回転時の全件一括生成を防止する。

### 3.4 `src/PDFBinder.App/Views/GridView.xaml` & `src/PDFBinder.App/Views/GridView.xaml.cs`
- `GridScrollViewer` の `ScrollChanged` イベントを購読（`OnGridScrollChanged`）する。
- スクロール移動・ビューポートサイズ変化・レイアウト変化（ズーム・ドキュメント変更・ページ増減）を検知し、`VirtualizingThumbnailWrapPanel.CalculateVisibleRange()` で算出した可視範囲を `ViewModel.UpdateGridVisibleRange(...)` へ通知する。
- 縦スクロール移動時はデバウンスあり（`GridViewThumbnailScrollDebounceMs`）、初回表示やレイアウト変化時は即時または短いデバウンスで開始する。
- グリッドビューへの切り替え時および `Loaded` 時にも現在の可視範囲を同期する。

### 3.5 ドキュメント同期更新（実装完了時）
- `docs/basic_design.md`: グリッドビューのサムネイル生成仕様（表示範囲＋前後15ページ限定、優先順位、デバウンス追従）を反映する。
- `docs/PROJECT.md`: 機能インベントリのステータス・記述を最新化する。
- `CHANGELOG.md`: エンドユーザー向け表現で変更点を追記する（内部のクラス名・ファイル名・実装詳細は記載しない）。

---

## 4. 検証・テスト計画

1. **単体テストの追加 (`tests/PDFBinder.Tests/GridViewThumbnailRangeTests.cs`)**
   - `ThumbnailGridLayoutCalculator.CalculateVisibleRange` の正常系・境界値テスト。
   - `MainViewModel.GetGridViewTargetPages` の範囲限定（前後15ページ外を除外）、優先順位（画面内最優先→前後距離順）、生成済みスキップ、`IsThumbnailDirty` 再生成、先頭/末尾/少数ページ境界テスト。
   - `UpdateGridVisibleRange` / `EnsureThumbnailsGeneratedAsync` の大規模ページ数（100ページ等）での範囲限定生成、スクロール追従、高速スクロール時のデバウンス・キャンセル検証。
2. **ビルド・全テスト検証**
   - `dotnet test`: 全単体テストが 100% PASS（失敗 0件）すること。
   - `dotnet build`: ビルドが警告およびエラー 0件で成功すること。
