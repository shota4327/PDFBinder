# 直線描画時のShiftキー45度角度スナップ機能 実装計画 (Issue #158)

詳細エディタの直線描画機能において、`Shift` キーを押しながらドラッグ（または描画中に `Shift` キーを押下・解放）した際に、直線の角度を 45度単位（0°, 45°, 90°, 135°, 180°, 225°, 270°, 315°）へリアルタイムにスナップする機能を追加するための実装計画です。

---

## 1. 概要・目的

- **対象機能**: 詳細エディタの直線描画機能（`IsStraightLineActive == true`：直線ツール選択時、およびペン／蛍光ペン選択中の直線トグル有効時）。
- **目的**: 下線（アンダーライン）、取り消し線、枠線、対角線などを手書きする際、`Shift` キーを押すだけで正確な水平線・垂直線・45度斜め線を直感的に描画できるようにし、操作性を向上させます。

---

## 2. 設計方針・変更内容

### 2.1 スナップ計算ヘルパーの新規作成
- **対象ファイル**: [`src/PDFBinder.App/Helpers/StraightLineSnapHelper.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Helpers/StraightLineSnapHelper.cs)
- **責務分離（SRP）とテスト容易性**: 角度スナップ計算ロジックを純粋関数 `public static Point SnapTo45Degrees(Point start, Point rawEnd)` として独立させます。
- **アルゴリズム**:
  1. `dx = rawEnd.X - start.X`、`dy = rawEnd.Y - start.Y` を算出し、ともに `0` の場合は `start` をそのまま返します。
  2. `Math.Atan2(dy, dx)` を `45°`（`Math.PI / 4.0`）単位で丸め、8方向（0°, 45°, 90°, 135°, 180°, 225°, 270°, 315°）のセクターを決定します。
  3. 各方向への**正射影（直交射影）**を用いて終点座標を算出します：
     - 水平方向（0° / 180°）: `X = rawEnd.X`, `Y = start.Y`
     - 垂直方向（90° / 270°）: `X = start.X`, `Y = rawEnd.Y`
     - 斜め45度方向（45° / 135° / 225° / 315°）: 単位方向ベクトル $(u_x, u_y) = (\pm \frac{1}{\sqrt{2}}, \pm \frac{1}{\sqrt{2}})$ に対する内積を用いた正射影 $t = (dx \cdot u_x + dy \cdot u_y)$（すなわち $x, y$ 成分の移動量として $\frac{dx \pm dy}{2}$）を用いて、三角関数特有の浮動小数点誤差を抑えつつカーソル位置に直交する正確な終点座標を算出します。

### 2.2 `EditorInkCanvas` の直線描画・Shiftキー追従改修
- **対象ファイル**: [`src/PDFBinder.App/Controls/EditorInkCanvas.cs`](file:///c:/Git/PDFBinder/src/PDFBinder.App/Controls/EditorInkCanvas.cs)
- 既存コードへの影響を最小限に留め（最小差分原則）、以下の通り改修します。
  1. **生座標とキーボードイベントホストの保持**:
     - `private Point? _rawLineEndPoint;`：スナップ適用前の生のポインタ終点座標を保持します。
     - `private Window? _lineDrawingKeyHostWindow;`：ドラッグ中のみ親 `Window` の `PreviewKeyDown` / `PreviewKeyUp` を購読・解除するための参照を保持します。
  2. **`OnPreviewMouseDown`（描画開始）**:
     - 直線描画開始時に `_lineStartPoint = pos; _rawLineEndPoint = pos; _currentLinePoint = pos;` を設定します。
     - `AttachLineDrawingKeyHandlers()` により親 `Window` の `PreviewKeyDown` / `PreviewKeyUp` を購読し、他コントロールにフォーカスがあっても描画中の `Shift` 押下・解放を確実に検知できるようにします。
  3. **`OnPreviewMouseMove`（リアルタイムプレビュー更新）**:
     - `_rawLineEndPoint = e.GetPosition(this);` を更新し、`UpdateCurrentLinePoint()` を呼び出して `IsShiftKeyPressed()` の状態に応じて `StraightLineSnapHelper.SnapTo45Degrees` を適用した座標を `_currentLinePoint` へ反映し、`InvalidateVisual()` でプレビューを再描画します。
  4. **`OnWindowPreviewKeyDown` / `OnWindowPreviewKeyUp`（描画中のキー切り替え追従）**:
     - `_isDrawingLine` 中に `Key.LeftShift` または `Key.RightShift` の押下・解放を検知したら、マウスを動かさなくても即座に `UpdateCurrentLinePoint()` と `InvalidateVisual()` を実行し、スナップ有効／無効をリアルタイムに切り替えます。
  5. **`OnPreviewMouseUp`（確定・コミット）**:
     - `_rawLineEndPoint` が保持されている場合は、確定時点の最新の `Shift` 状態でスナップ済み終点座標を算出して確定します（既存単体テスト互換のため、`_rawLineEndPoint` が `null` の場合は従来の `_currentLinePoint.Value` にフォールバックします）。
     - `DetachLineDrawingKeyHandlers()` で親ウィンドウのイベント購読を確実に解除した上で `CommitStraightLine(start, end)` を実行します。
  6. **`OnLostMouseCapture` / `OnUnloaded`（キャンセル・メモリリーク防止）**:
     - `_rawLineEndPoint = null;` のクリアと `DetachLineDrawingKeyHandlers()` の呼び出しを確実に行い、イベントハンドラーの残留によるメモリリークを防止します。
  7. **テスト用フックの用意**:
     - `internal Func<bool>? IsShiftKeyPressedOverrideForTesting` および `internal void UpdateLineEndPointForTesting(Point rawEndPoint)` 等を用意し、STAスレッド単体テストで `Shift` 押下・途中切り替え・解放・コミットの一連の挙動を安定して検証できるようにします。

### 2.3 単体テストの追加・拡充
- **対象ファイル**: [`tests/PDFBinder.Tests/DetailEditorStraightLineTests.cs`](file:///c:/Git/PDFBinder/tests/PDFBinder.Tests/DetailEditorStraightLineTests.cs)
- 以下のテストケースを追加します：
  1. `StraightLineSnapHelper.SnapTo45Degrees` の全8方向（0°, 45°, 90°, 135°, 180°, 225°, 270°, 315°）スナップ精度テスト。
  2. セクター境界付近（例: 22° / 23° 付近）の角度スナップ判定テストおよび始点＝終点（長さ 0）の境界テスト。
  3. `EditorInkCanvas` で `Shift` キー押下状態での直線描画・プレビュー座標（`_currentLinePoint`）およびコミット座標の検証。
  4. 描画途中の `Shift` キー押下 ⇔ 解放切り替えによるリアルタイム座標追従（マウス座標固定のまま即座にスナップ状態が切り替わること）の検証。
  5. 既存テスト（Issue #156 のクラッシュ防止・単クリックドット描画・キャプチャ喪失キャンセル等）の回帰確認。

### 2.4 バージョンおよびプロジェクトドキュメントの同期更新（実装フェーズで実施）
- [`Directory.Build.props`](file:///c:/Git/PDFBinder/Directory.Build.props): 新機能追加のためマイナーバージョンを `0.20.3` → `0.21.0`（`<Version>`, `<AssemblyVersion>`, `<FileVersion>`, `<InformationalVersion>` の4項目すべて）へ更新します。
- [`CHANGELOG.md`](file:///c:/Git/PDFBinder/CHANGELOG.md): `## [0.21.0]` セクションを確定し、エンドユーザー向けの簡潔な機能説明を追加した上で最上部に空の `## [Unreleased]` を維持します。
- [`docs/basic_design.md`](file:///c:/Git/PDFBinder/docs/basic_design.md)、[`docs/PROJECT.md`](file:///c:/Git/PDFBinder/docs/PROJECT.md)、[`README.md`](file:///c:/Git/PDFBinder/README.md): 直線ツールの `Shift` キーによる 45度角度スナップ仕様を反映します。

---

## 3. 検証手順

1. `dotnet test` を実行し、追加した単体テストを含む全テストが 100% PASS することを確認します。
2. `dotnet build` を実行し、コンパイルエラー・警告なくビルドが成功することを確認します。
