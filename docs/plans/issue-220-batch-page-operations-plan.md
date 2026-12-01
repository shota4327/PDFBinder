# Issue #220 実装計画: ページ追加・結合時の $O(N^2)$ ページ番号更新とUIイベント多重発火の改善（一括操作化）

## 概要
多ページPDFの初回読み込み時、および既存ドキュメントへのPDF結合・挿入・全ページ置換時に、1ページずつ `ObservableCollection<PdfPageModel>` を操作することで発生している以下のボトルネックを解消します。

1. **読み込み時・一括操作時の $O(N^2)$ ページ番号振り直しループ**
2. **UIバインド中のドキュメントに対する $N$ 回の `CollectionChanged` / `PropertyChanged` / `CanExecuteChanged` 多重発火（Notification Storm）**

既存プロジェクト内で詳細ビュー向けに導入済みの `BulkObservableCollection<T>` を `PDFBinder.Core` へ移設・拡張し、`PdfDocumentModel`・`PdfService`・`UndoRedoService`・`MainViewModel` を一括操作対応へ刷新します。

---

## 変更方針と詳細設計

### 1. `BulkObservableCollection<T>` の Core 移設と範囲操作メソッド拡張
- **移動元**: `src/PDFBinder.App/Helpers/BulkObservableCollection.cs`（削除）
- **移動先**: `src/PDFBinder.Core/Helpers/BulkObservableCollection.cs`（新規作成・名前空間 `PDFBinder.Core.Helpers`）
- **追加・拡張メソッド**:
  - `AddRange(IEnumerable<T> items)`: 要素が空の場合は何もしない。内部 `Items` へ一括追加し、`Count`・`Item[]`・単一の `NotifyCollectionChangedAction.Reset` を発火。
  - `InsertRange(int index, IEnumerable<T> items)`: 要素が空の場合は何もしない。範囲外インデックスは `ArgumentOutOfRangeException`。`Items` が `List<T>` の場合は `List<T>.InsertRange` により $O(N+M)$ で挿入し、単一の `Reset` を発火。
  - `RemoveRange(IEnumerable<T> items)`: 対象要素を `HashSet<T>` 等を用いて効率的に削除し、1件以上削除された場合のみ単一の `Reset` を発火。削除件数を返却。
  - `ReplaceAll(IEnumerable<T> items)`: 既存メソッドを維持。
- **参照更新**:
  - `src/PDFBinder.App/ViewModels/DetailEditorViewModel.cs` の `using` を `PDFBinder.Core.Helpers` へ更新。
  - `tests/PDFBinder.Tests/Helpers/BulkObservableCollectionTests.cs` の `using` を更新し、新メソッドのテストを追加。

> [!NOTE]
> WPF の `ListCollectionView`（`ItemsControl` のバインディング先）は複数要素を含む `Add` / `Remove` アクションで `NotSupportedException` を送出するため、単一の `NotifyCollectionChangedAction.Reset` を発火する方式を採用します。`VirtualizingPanelBase` は既に `Reset` アクションに対応済みです。

---

### 2. `PdfDocumentModel` への一括操作メソッド導入
- **対象ファイル**: `src/PDFBinder.Core/Models/PdfDocumentModel.cs`
- **バッキングコレクション変更**:
  - 内部フィールドを `private readonly BulkObservableCollection<PdfPageModel> _pages = new();` とし、公開プロパティ `public ObservableCollection<PdfPageModel> Pages => _pages;` として完全な後方互換性を維持。
- **追加メソッド**:
  - `AddPagesRange(IEnumerable<PdfPageModel> pages)`
    - 引数・各要素の null チェック。空コレクションの場合は通知せず早期リターン。
    - 追加対象ページの `PropertyChanged += OnPagePropertyChanged` を購読した上で `_pages.AddRange(...)` を呼び出し。
  - `InsertPagesRange(int index, IEnumerable<PdfPageModel> pages)`
    - 引数・各要素の null チェック。空コレクションの場合は早期リターン。
    - `InsertPage` と同様に `index < 0 || index > _pages.Count` の場合は末尾へ正規化。
    - 追加対象ページの `PropertyChanged += OnPagePropertyChanged` を購読した上で `_pages.InsertRange(...)` を呼び出し。
  - `RemovePagesRange(IEnumerable<PdfPageModel> pages)`
    - 引数 null チェック。実際に `_pages` に存在する対象ページのみ `PropertyChanged -= OnPagePropertyChanged` を解除し、`_pages.RemoveRange(...)` を呼び出し（削除件数を返却）。
  - `ReplaceAllPages(IEnumerable<PdfPageModel> pages)`
    - 既存全ページの `PropertyChanged -= OnPagePropertyChanged` を解除し、新ページ群の `PropertyChanged += OnPagePropertyChanged` を購読した上で `_pages.ReplaceAll(...)` を呼び出し。
- **イベント購読の安全性**:
  - `Reset` 通知時は `e.OldItems` / `e.NewItems` が `null` のため、`OnPagesCollectionChanged` での重複購読は発生せず、`UpdatePageNumbers()`（$O(N)$）と `IsModified = true` が最後に**1回だけ**実行されます。

---

### 3. `PdfService` の一括操作化
- **対象ファイル**: `src/PDFBinder.Core/Services/PdfService.cs`
- **`ParseDocumentModel`**:
  - ループ内で `List<PdfPageModel>` に全ページを蓄積し、ループ終了後に `model.AddPagesRange(pages)` を1回だけ呼び出すよう変更（$O(N^2) \to O(N)$）。
- **`AppendDocumentAsync`**:
  - `foreach` での `targetDoc.InsertPage(...)` ループを廃止し、`importedDoc.Pages` をリスト化して `importedDoc.Clear()` で元ドキュメントのイベント購読を解除した後、`targetDoc.InsertPagesRange(targetIndex, pagesToInsert)` を1回だけ呼び出すよう変更。

---

### 4. `UndoRedoService` および `MainViewModel` の一括操作化・通知重複解消
- **対象ファイル**: `src/PDFBinder.Core/Services/UndoRedoService.cs`
  - `InsertPagesCommand`:
    - `Execute()` を `_doc.InsertPagesRange(_startIndex, _pages)` に変更。
    - `Undo()` を `_doc.RemovePagesRange(_pages)` に変更。
  - `ReplaceAllPagesCommand`:
    - `Execute()` を `_doc.ReplaceAllPages(_newPages)` に変更。
    - `Undo()` を `_doc.ReplaceAllPages(_oldPages)` に変更（従来の `Pages.Clear()` による購読リークも同時に解消）。
- **対象ファイル**: `src/PDFBinder.App/ViewModels/MainViewModel.cs`
  - `OnDocumentPagesCollectionChanged` と `OnDocumentPropertyChanged`（`PageCount` 変更時）で `UpdateDocumentPageProperties()` が二重実行されている箇所を整理し、1回のコレクション変更につきプロパティ・コマンド通知が重複発火しないように最適化。

---

### 5. バージョンおよびドキュメント更新
- `Directory.Build.props`: パッチバージョンを `0.19.0` → `0.19.1` へ更新。
- `CHANGELOG.md`: エンドユーザー向け表記で `## [0.19.1]` セクションを追加。

---

## 検証計画

### 単体テストの追加・拡充
1. `tests/PDFBinder.Tests/Helpers/BulkObservableCollectionTests.cs`:
   - `AddRange` / `InsertRange` / `RemoveRange` の正常系・空コレクション・境界値・null 引数・単一 `Reset` 通知発火の検証。
2. `tests/PDFBinder.Tests/PdfDocumentModelBatchTests.cs`（新規作成）:
   - `AddPagesRange` / `InsertPagesRange` / `RemovePagesRange` / `ReplaceAllPages` のページ番号整合性、`IsModified` 伝播、削除・置換後の `PropertyChanged` 購読解除、`CollectionChanged` が1回のみ発火することの検証。
3. `tests/PDFBinder.Tests/PdfServiceTests.cs`:
   - 多ページPDF（例: 200ページ）の `LoadDocumentAsync` 検証。
   - `AppendDocumentAsync` 実行時に `targetDoc.Pages.CollectionChanged` が1回のみ発火すること、ページ番号・`IsModified` が正確であることの検証。
4. `tests/PDFBinder.Tests/UndoRedoServiceTests.cs`:
   - `InsertPagesCommand` / `ReplaceAllPagesCommand` の Execute / Undo / Redo 時の単一通知および状態整合性の検証。

### ビルド・テスト実行
- `dotnet test` で全テスト（既存＋新規）が 100% PASS することを確認。
- `dotnet build` が警告・エラーなしで成功することを確認。
