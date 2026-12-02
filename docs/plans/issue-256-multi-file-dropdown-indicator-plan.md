# 実装計画: 複数ファイル表示時の上部ファイル切り替えプルダウンの視認性改善 (Issue #256)

## 1. 概要・目的
現在、統合タイトルバー中央のファイル切り替えプルダウンは「ファイル名 + `▾` アイコン」のみで構成されており、1ファイルのみ開いているときと複数ファイルを開いているときで見た目が同一となっている。
本タスク（Issue #256）では、2ファイル以上を開いているときに「複数ファイルを開いていて切り替え可能である」ことが一目でわかるよう視認性を改善し、あわせてプルダウンを開いた際の一覧でも現在アクティブなファイルを判別しやすくする。

---

## 2. 決定したUIデザイン仕様

1. **上部ファイル切り替えプルダウンボタン（`FileDropdownToggle`）**
   - **1ファイルのみ開いているとき**:
     - 従来通り透明背景・枠線なしで「ファイル名 ▾」のみを表示し、控えめな見た目を維持する。
   - **複数ファイルを開いているとき（2件以上）**:
     - ボタン本体に薄い背景色（`SurfaceSecondaryBrush`: `#2D2D30`）と枠線（`SurfaceBorderBrush`: `#3E3E42`）を付与し、クリックして切り替えられるコントロールであることを明確化する。
     - ファイル名の右側に、他に開いているファイル数を示す **`+N` バッジ**（例: 3件開いていれば `+2`）をピル型（`CornerRadius="8"`、`Padding="6,1"`、`FontSize="11"`、`FontWeight="SemiBold"`）で表示する。
     - バッジ配色は落ち着いたアクセント調（背景 `SelectedItemBrush`: `#094771` ＋ 文字色 `TextPrimaryBrush`: `#F1F1F1`）とする。
   - **未保存変更（`*`）の扱い**:
     - 従来通り、表示中のファイル名末尾およびプルダウン一覧内のみに `*` を表示し、バッジは純粋に `+N` のみとする。

2. **プルダウン一覧（`FileDropdownPopup`）**
   - リスト上部のヘッダー追加等は行わずコンパクトさを維持する。
   - 現在アクティブなファイル（`IsActive == true`）の行に薄いハイライト背景（`ActiveDropdownRowBrush`: `#243442`）を適用し、チェックマークとあわせて視認性を高める。

3. **スコープ外**
   - キーボードショートカット（`Ctrl+Tab` 等）やマウスホイールによるファイル切り替え操作の追加は本タスクでは行わない。

---

## 3. 変更対象ファイルと実装内容

### 3.1 `src/PDFBinder.App/ViewModels/MainViewModel.cs`
- `HasOpenDocuments` の直後に以下の2プロパティを追加する（日本語XMLドキュメントコメント付き）:
  - `HasMultipleOpenDocuments`: `Documents.Count > 1` を返す `bool` プロパティ。
  - `AdditionalOpenDocumentsBadgeText`: `Documents.Count > 1` の場合に `"+{Documents.Count - 1}"`、1件以下の場合は `string.Empty` を返す `string` プロパティ。
- `Documents.CollectionChanged` ハンドラー内で、`HasOpenDocuments` および `WindowTitle` に加えて `HasMultipleOpenDocuments` と `AdditionalOpenDocumentsBadgeText` の `OnPropertyChanged` を発火する。

### 3.2 `src/PDFBinder.App/App.xaml`
- カラーパレット定義（`SelectedItemBrush` 付近）に `ActiveDropdownRowBrush`（`#243442`）を追加する。
- `FileDropdownToggleButtonStyle` の `<ControlTemplate.Triggers>` 内に、`HasMultipleOpenDocuments == true` 時に背景を `SurfaceSecondaryBrush`、枠線を `SurfaceBorderBrush` に設定する `<DataTrigger>` を追加する。
  - **注意**: ホバー時（`IsMouseOver`）や展開時（`IsChecked`）の視覚フィードバックが上書きされないよう、`DataTrigger` は `IsMouseOver` / `IsChecked` トリガーより**前**に配置する。

### 3.3 `src/PDFBinder.App/MainWindow.xaml`
- `FileDropdownToggle` 内のファイル名 `TextBlock` と下向き矢印 `TextBlock` の間に、`HasMultipleOpenDocuments` で表示制御される `+N` ピルバッジ（`Border` + `TextBlock`）を追加する。
- `FileDropdownPopup` 内の `ItemsControl.ItemTemplate` で、既存の `<Grid>` を `<Border CornerRadius="4" Margin="1,2">` でラップし、`IsActive == true` のときに `ActiveDropdownRowBrush` を背景に設定する `DataTrigger` 付きスタイルを適用する。

### 3.4 `tests/PDFBinder.Tests/ViewModels/MainViewModelMultiFileTests.cs`
- 以下の観点で単体テストを追加する:
  - 0件時: `HasMultipleOpenDocuments == false`、`AdditionalOpenDocumentsBadgeText == string.Empty`
  - 1件時: `HasMultipleOpenDocuments == false`、`AdditionalOpenDocumentsBadgeText == string.Empty`
  - 2件時: `HasMultipleOpenDocuments == true`、`AdditionalOpenDocumentsBadgeText == "+1"`、および2件目追加時に両プロパティの `PropertyChanged` が発火すること
  - 3件時: `HasMultipleOpenDocuments == true`、`AdditionalOpenDocumentsBadgeText == "+2"`
  - 複数件から1件へ閉じたとき: `HasMultipleOpenDocuments == false`、`AdditionalOpenDocumentsBadgeText == string.Empty` に戻り、`PropertyChanged` が発火すること
  - 1件から0件へ閉じたとき: `HasMultipleOpenDocuments == false`、`AdditionalOpenDocumentsBadgeText == string.Empty` のままであること

### 3.5 ドキュメント・バージョン・変更履歴の同期更新
- `docs/basic_design.md`: タイトルバー中央部のプルダウン仕様説明に、複数ファイル時の枠・背景強調、`+N` バッジ表示、および一覧内のアクティブ行ハイライトを追記する。
- `Directory.Build.props`: パッチバージョンを `0.20.0` → `0.20.1` に更新する。
- `CHANGELOG.md`: `## [Unreleased]` の下に `## [0.20.1] - 2026-12-02`（`### Changed`）を追加し、エンドユーザー向けの表現で変更点を記載する（内部クラス名・ファイル名・スタイル名・px寸法等は記載しない）。

---

## 4. 検証計画
実装完了後、以下を実行してすべて合格することを確認する:
1. `dotnet test`: 全単体テストが 100% PASS（失敗 0件）すること。
2. `dotnet build`: ビルドが警告・エラー 0件で成功すること。
