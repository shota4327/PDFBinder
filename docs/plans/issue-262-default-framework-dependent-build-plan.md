# 配布バイナリ発行のデフォルトをフレームワーク依存版のみに変更 実装計画 (Issue #262)

配布用バイナリのビルドスクリプト（`build.ps1`）および関連ドキュメント・開発運用ルールにおいて、明示的な指示がない限り「フレームワーク依存版（`framework-dependent`）」のみをビルドするよう既定動作を変更するための実装計画です。

---

## 1. 概要・目的

- **現状の課題**: `build.ps1` のデフォルト `-Target` が `"all"` になっており、通常の発行時にサイズが大きく時間のかかる自己完結版（`self-contained`）も毎回ビルドされていました。
- **変更方針**: デフォルトの発行対象を軽量・高速起動なフレームワーク依存版（`framework-dependent`）のみに変更し、自己完結版は明示的な指示や `-Target` 指定がある場合のみビルドする運用に統一します。

---

## 2. 変更内容

1. [`build.ps1`](file:///c:/Git/PDFBinder/build.ps1)
   - パラメータ `-Target` の既定値を `"all"` から `"framework-dependent"` へ変更します。
   - ヘッダーの Usage コメントを新しいデフォルト挙動に合わせて更新します。
   - 完了サマリー表示において、実際に今回の `$Target` でビルドした対象のみを表示するよう条件を修正します。
2. [`GEMINI.md`](file:///c:/Git/PDFBinder/GEMINI.md)
   - 3.1節「マージ完了時の配布バイナリ自動発行（必須）」を更新し、通常時はフレームワーク依存版（`dist/`）のみをビルドし、自己完結版（`dist/self-contained/PDFBinder.exe`）はユーザーからの明示的な指示がある場合のみ `-Target self-contained` または `-Target all` でビルドするルールへ改訂します。
3. [`README.md`](file:///c:/Git/PDFBinder/README.md)
   - 「配布バイナリの発行」セクションのコマンド例・コメントを、`.\build.ps1` がフレームワーク依存版のみ発行（デフォルト）となる仕様に合わせて更新します。
4. [`Directory.Build.props`](file:///c:/Git/PDFBinder/Directory.Build.props) & [`CHANGELOG.md`](file:///c:/Git/PDFBinder/CHANGELOG.md)
   - パッチバージョンを `0.21.0` → `0.21.1`（4項目すべて）へ更新し、`CHANGELOG.md` に変更履歴を追記します。

---

## 3. 検証手順

1. 引数なしで `powershell -ExecutionPolicy Bypass -File .\build.ps1` を実行し、`Target: framework-dependent` としてフレームワーク依存版のみがビルド・サマリー表示され、エラーなく完了することを確認します。
2. `dotnet build` を実行し、バージョン `0.21.1` で警告・エラーなくビルド成功することを確認します。
