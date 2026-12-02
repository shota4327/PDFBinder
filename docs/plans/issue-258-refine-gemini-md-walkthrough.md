# Walkthrough - Issue #258: GEMINI.md の開発・運用ルールの整合性改善と最新仕様への同期

## 概要
プロジェクト開発・コーディング原則を定義する [`GEMINI.md`](file:///c:/Git/PDFBinder/GEMINI.md) について、現行のツール仕様および `v0.20.1` 時点の実装状況との整合性を高め、ルール間の矛盾や記述重複を解消しました。あわせて関連ドキュメントおよびプロジェクトバージョン（`0.20.1` → `0.20.2`）を同期しています。

---

## 変更内容

### 1. 開発規約の整理・整合性改善（[`GEMINI.md`](file:///c:/Git/PDFBinder/GEMINI.md)）
1. **PR・Issue 作成規則の統一（第1章）**:
   - シェル経由でのファイル書き込み禁止ルールとの矛盾を解消するため、単一引用符ヒアストリングに関する記述を削除し、必ず `write_file` ツールでスクラッチディレクトリ（`<Artifact Directory>/scratch/` 配下）に UTF-8 マークダウンファイルを作成して `--body-file` で渡す方式へ一本化しました。
2. **改行コード統一ルールの例外補足（第2章）**:
   - リポジトリ内のテキストファイルは原則 `.gitattributes`（`eol=lf`）で LF に統一する一方、`*.sln` の `eol=crlf` 等 `.gitattributes` で明示的に例外指定されたファイルはその指定に従う旨を明記しました。
3. **バージョン更新対象プロパティと更新回数の明確化（第3.1節）**:
   - `Directory.Build.props` の `<Version>`, `<InformationalVersion>`（`X.Y.Z` 形式）および `<AssemblyVersion>`, `<FileVersion>`（`X.Y.Z.0` 形式）の 4 項目すべてを漏れなく同期更新するルールを明文化しました。
   - 「1つの PR につき分岐元 `master` の最新バージョンを基準として 1 回のみインクリメントし、同一ブランチ内の追加改修時は再インクリメントせず `CHANGELOG.md` に追記・統合する」というインクリメント回数の原則を追記しました。
4. **ファイル操作ツール名の現行名称への統一（第3.3節）**:
   - 旧ツール名（`write_to_file`, `replace_file_content`）の表記を現行ツール名（`read_file`, `write_file`, `edit_file`）へ統一しました。
5. **ドメイン機能・仕様の基本原則の整理（第4章）**:
   - 個別 UI 仕様の二重管理による陳腐化を防ぐため、詳細仕様の参照先を正本 [`docs/basic_design.md`](file:///c:/Git/PDFBinder/docs/basic_design.md) および [`docs/PROJECT.md`](file:///c:/Git/PDFBinder/docs/PROJECT.md) に集約しつつ、`v0.20` 時点の主要設計原則（PDF・JPEG/PNG 直接編集と相互書き出し、非破壊・ロック回避、パスワード暗号化およびメタデータ保持、グリッド整理・詳細手書きエディタ・見開き表示、GDI ベクター＋ラスターハイブリッド高速印刷・面付け、単一インスタンス・複数タブ・ウィンドウ切り離し・完全ポータブル設定、OSS ライセンス厳守、アプリアイコン正本）を 5 項目に整理しました。
6. **`CHANGELOG.md` 記述ルールの統合（第5章）およびテスト表記の統一（第6章）**:
   - 第5章の `CHANGELOG.md` 項目について、第3.1節と重複していた記述を統合し、第3.1節を参照する簡潔な表記へ整理しました。
   - 第6章の単体テスト表記を `xUnit`（`tests/PDFBinder.Tests`）に統一しました。

### 2. 関連ドキュメントおよびバージョンの同期
- **[`docs/basic_design.md`](file:///c:/Git/PDFBinder/docs/basic_design.md)**: 第11章「バージョン管理およびリリース運用仕様」に `Directory.Build.props` の 4 項目一括同期更新と 1 PR あたり 1 回インクリメントの原則を追記しました。
- **[`docs/PROJECT.md`](file:///c:/Git/PDFBinder/docs/PROJECT.md)**: 機能 `F03` の備考欄に Issue #258 での開発規約・最新仕様同期を追記しました。
- **[`Directory.Build.props`](file:///c:/Git/PDFBinder/Directory.Build.props)**: ドキュメント更新に伴うパッチバージョン更新として `0.20.1` → `0.20.2`（`AssemblyVersion` / `FileVersion` は `0.20.2.0`）へ 4 項目を更新しました。
- **[`CHANGELOG.md`](file:///c:/Git/PDFBinder/CHANGELOG.md)**: 最上部に空の `## [Unreleased]` を残し、その直下に `## [0.20.2] - 2026-12-02` セクションを追加しました。

---

## 検証結果

### 1. 単体テスト（`dotnet test`）
```text
成功!   -失敗:     0、合格:   859、スキップ:     0、合計:   859、期間: 7 s - PDFBinder.Tests.dll (net10.0)
```
- 全 859 件の単体テストがすべて合格（失敗 0、スキップ 0）。

### 2. ソリューションビルド（`dotnet build`）
```text
ビルドに成功しました。
    0 個の警告
    0 エラー
```
- 警告 0 件、エラー 0 件でビルド成功。
