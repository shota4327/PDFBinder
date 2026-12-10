# 配布バイナリ発行のデフォルトをフレームワーク依存版のみに変更 検証報告 (Issue #262)

配布用バイナリのビルドスクリプト（`build.ps1`）および運用ルール（`GEMINI.md`）・ドキュメントにおいて、明示的な指示がない限り「フレームワーク依存版（`framework-dependent`）」のみをビルドするよう既定動作を変更し、動作検証を完了しました。

---

## 1. 変更ファイル一覧

- [`build.ps1`](file:///c:/Git/PDFBinder/build.ps1)
  - `-Target` パラメータのデフォルト値を `"all"` から `"framework-dependent"` へ変更し、Usage コメントを更新しました。
  - 完了サマリー表示について、今回の `$Target` で実際にビルドした種別のみを出力するよう条件分岐を修正しました。
- [`GEMINI.md`](file:///c:/Git/PDFBinder/GEMINI.md)
  - 3.1節「マージ完了時の配布バイナリ自動発行（必須）」を更新し、通常時はフレームワーク依存版のみをビルドし、自己完結版（`dist/self-contained/PDFBinder.exe`）はユーザーからの明示的な指示がある場合のみ `-Target self-contained` または `-Target all` でビルドする運用を明文化しました。
- [`README.md`](file:///c:/Git/PDFBinder/README.md)
  - 「配布バイナリの発行」セクションのコマンド例を新しい既定動作（`.\build.ps1` がフレームワーク依存版のみ発行）に合わせて更新しました。
- [`Directory.Build.props`](file:///c:/Git/PDFBinder/Directory.Build.props) & [`CHANGELOG.md`](file:///c:/Git/PDFBinder/CHANGELOG.md)
  - パッチバージョンを `0.21.0` → `0.21.1`（4項目すべて）へ更新し、変更履歴を追記しました。

---

## 2. 検証結果

### 2.1 `build.ps1` 引数なし実行テスト
- **コマンド**: `powershell -ExecutionPolicy Bypass -File .\build.ps1`
- **実行結果**: 成功（終了コード 0、所要時間: 18 s）
- **確認事項**:
  - `Target: framework-dependent` として実行され、`[Framework-Dependent]` のみがパブリッシュされました（自己完結版はビルドされず）。
  - 完了サマリーにフレームワーク依存版のみ（`dist\PDFBinder.exe`: `0.52 MB`、20ファイル、合計 `22.97 MB`）が出力されることを確認しました。

### 2.2 `dotnet build` 確認
- **実行結果**: 成功（警告: 0、エラー: 0）
