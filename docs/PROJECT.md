# PDF Binder プロジェクト進捗・機能インベントリ

本ドキュメントは、PDF Binder の機能開発状況、タスクステータス、およびリリース準備状況を追跡・管理するための台帳です。

---

## 1. プロジェクト基本情報

- **リポジトリ**: `https://github.com/shota4327/PDFBinder.git`
- **対象プラットフォーム**: Windows (x64)
- **ターゲットフレームワーク**: .NET 10.0 (`net10.0-windows`) / WPF
- **ライセンス**: MIT License (オープンソース・非商用)

---

## 2. 機能インベントリ (Feature Inventory)

| ID | 機能分類 | 機能名 | 状態 | 備考 / 担当 |
| :--- | :--- | :--- | :--- | :--- |
| **F01** | プロジェクト基盤 | ソリューション初期化 & プロジェクト分割 (.App, .Core, .Tests) | **完了** | .NET 10.0 / WPF / xUnit |
| **F02** | プロジェクト基盤 | アプリアイコン設定 (`icon.png` / `.ico`) | **完了** | Assets/icon.ico & icon.png |
| **F03** | プロジェクト基盤 | CI・コーディング規約 (`GEMINI.md`) 整備 | **完了** | 初期コミット済 / Issue #258 開発規約・最新仕様同期 |
| **F04** | プロジェクト基盤 | 単一EXE発行環境（Self-Contained & Framework-Dependent / `build.ps1`） | **完了** | `dist/PDFBinder.exe` (フレームワーク依存版: 約8.4MB) & `dist/self-contained/PDFBinder.exe` (自己完結版: 約66MB) |
| **F10** | PDF操作コア | 非破壊ドキュメント読み込み（メモリ展開/ファイルロック回避） | **完了** | PdfService (PdfSharp) |
| **F11** | PDF操作コア | ページ回転（時計回り90°、反時計回り90°、180°、手書きインク追従幾何変換、WPFネイティブ一括アフィン変換高速化、回転時FitMode自動再計算追従、回転プレビュー歪み修正、Undo/Redo同期） | **完了** | Issue #70, #106, #238 / InkTransformHelper / PdfPageModel / PdfiumRenderer |
| **F12** | PDF操作コア | ページ削除 | **完了** | PdfDocumentModel.RemovePage |
| **F13** | PDF操作コア | ページ順序入れ替え（Reordering） | **完了** | MovePageCommand / PdfDocumentModel |
| **F14** | PDF操作コア | 空白ページの追加（隣接サイズ継承 / A4標準） | **完了** | PdfService.CreateBlankPage |
| **F15** | PDF操作コア | 外部PDFの結合（Append / 任意位置挿入） | **完了** | PdfService.AppendDocumentAsync |
| **F16** | PDF操作コア | PDF分割（選択ページ抽出 / 個別1ページ分割） | **完了** | PdfService.ExportPagesAsync / SplitAll |
| **F17** | PDF操作コア | ドキュメント保存（上書き保存 / 別名で保存、非表示レイヤー・しおり・表示設定・文書情報メタデータ保持・統合） | **完了** | Issue #232 / SafeReplaceFile アトミック保存 & PdfMetadataHelper |
| **F18** | PDF操作コア / UI | 未保存変更確認ダイアログ（終了時・別ファイルオープン時の保存確認、手書き既存ファイル復元後の変更検知、モダンインアプリオーバーレイ） | **完了** | Issue #49, #54, #111 / インアプリオーバーレイ & OnClosing |
| **F19** | PDF操作コア / 起動 | 起動時コマンドライン引数処理および単一インスタンス管理（「プログラムから開く」・関連付け起動時の同一ウィンドウ新タブ統合・IPC通信・最前面復元・最大化状態およびウィンドウサイズ保持・--new-windowオプション・複数ウィンドウ統合管理） | **完了** | Issue #83, #123, #200 / SingleInstanceManager, CommandLineArgsHelper, WindowActivationHelper & App.OnStartup |
| **F20** | レンダリング | PDFiumによる高精細サムネイル生成（最大3200%ズーム対応・720x1008px事前レンダリング・高DPI対応） | **完了** | PdfiumRenderer (Docnet.Core) |
| **F21** | レンダリング | 手書きストローク（InkStrokes）のサムネイル縮小合成反映 | **完了** | Issue #21 / CompositeStrokes |
| **F30** | UI・グリッド俯瞰 | ページタイル状グリッド一覧表示（仮想化・カードUI） | **完了** | GridView.xaml |
| **F31** | UI・グリッド俯瞰 | ドラッグ＆ドロップによるページ並び替え | **完了** | DragDrop.DoDragDrop / MovePage |
| **F32** | UI・ファイル操作 | 外部PDFのドラッグ＆ドロップ共通化（詳細・グリッド両ビュー対応、共通ドロップ案内オーバーレイ表示） | **完了** | Issue #23 追加改修-2 / MainWindow |
| **F33** | UI・グリッド俯瞰 | 複数選択・一括操作（回転・削除・分割） | **完了** | CheckBox / Batch commands |
| **F34** | UI・グリッド俯瞰 / 手書き詳細 | Undo / Redo（ページ操作・全手書き操作統合、タイトルバークイックアクセス配置、動的ツールチップ、別ページ自動スクロール、履歴上限200件） | **完了** | Issue #50 / UndoRedoService, InkUndoCommands, EditorInkCanvas / Ctrl+Z, Ctrl+Y |
| **F35** | UI・グリッド俯瞰 | メインヘッダーツールバー刷新（リボンタブ化・手書きツール統合・太さ刷新・ツール並び替え・移動デフォルト化） | **完了** | Issue #3, #7, #15, #17, #93, #94 |
| **F40** | 手書き詳細 | ページダブルクリックでの詳細エディタ切り替え（216 DPI高解像度化） | **完了** | DetailEditorView.xaml / Issue #21 |
| **F41** | 手書き詳細 | ペンツール（色・太さ変更・現在値強調・独立状態保持） | **完了** | Issue #26 / DetailEditorViewModel |
| **F42** | 手書き詳細 | 蛍光ペンツール（半透明描画・時系列重なり順保持・重ね塗り濃色化・専用太さプリセット・現在値強調・独立状態保持） | **完了** | Issue #26, #108 / DetailEditorViewModel & EditorInkCanvas |
| **F43** | 手書き詳細 | 消しゴムツール（ストローク消し / 部分消し切替・部分消し太さ変更・独立状態保持） | **完了** | Issue #26 / DetailEditorViewModel & EraserShape |
| **F44** | 手書き詳細 | 直線トグル描画（ペン・蛍光ペン連動トグル化・十字カーソルプレビュー） | **完了** | Issue #25 / IsStraightLine & CommitStraightLine |
| **F36** | UI・タイトルバー | タイトルバー廃止とタブバー統合（Chrome/Edgeスタイル・WindowChrome） | **完了** | Issue #28 / WindowChrome |
| **F45** | 手書き詳細 | ズーム（拡大縮小）＆パン（手のひら／移動ツール、初期デフォルトツール化、50%〜3200%適応型スナップズーム、最大レンダリング解像度8192px拡張） | **完了** | Issue #60, #93 / ScaleTransform & ZoomSnapSteps |
| **F46** | 手書き詳細 | 手書きストロークの再編集可能保存・復元（アピアランス付き注釈 /AP ＋ ISFメタデータ埋め込み＆他社注釈分離背景描画） | **完了** | Issue #89 / PdfBinderInkAnnotation & PdfService |
| **F47** | 手書き詳細 | パームリジェクション & タッチ操作（1本指パン・2本指ピンチズーム・周囲余白エリアおよびページ跨ぎ対応・自動スクロール抑止・タッチスロップ・タッチ描画遮断・移動ツールタッチ昇格競合解消） | **完了** | Issue #9, #13, #41, #46, #127, #197 / DetailTouchTracker & EditorInkCanvas |
| **F22** | レンダリング | スキャンPDF対応（差分回転レンダリング・Docnet正規化・手書き座標逆変換） | **完了** | Issue #34 |
| **F23** | レンダリング | 詳細ビューのズーム連動動的レンダリング（デバウンス・高品質補間・縮小細線保護） | **完了** | Issue #24 |
| **F24** | レンダリング | 詳細ビューの選択的動的レンダリング（初回先頭10ページ制限、単一表示前後1ページ制限、600%超現在ページ限定、連続表示可視ページ限定） | **完了** | Issue #95 |
| **F37** | UI・表示設定 | 表示オプション（100%、ウィンドウにあわせる、幅にあわせる、動的リサイズ追従、スクロールバー幅および余白補正、ファイル切り替え時・サイズ変更時の表示モード別拡大率連動・保持） | **完了** | Issue #52, #65, #200 / DetailViewFitMode & MainViewModel |
| **F38** | UI・ステータスバー | 高機能ステータスバー刷新・半透明オーバーレイ化・表示内容厳選（半透明ダーク `#E61E293B`（不透明度90%）、高さ約5px拡大 MinHeight 42px、ボタン・入力欄拡大、単一・連続表示時のステータスバー重複回避・スクロールバー誤出現防止、ページ移動 `< ページ 1 / 2 >`、ズームコントロール `[-] 100% [+]`、拡大率クリックによる表示モード順繰り切り替え（100%→ウィンドウ→幅）、重複ページ通知削除、エラー・警告のインアプリモーダルダイアログ昇格） | **完了** | Issue #52, #63, #77, #91, #154 / MainWindow & DetailEditor |
| **F39** | UI・表示設定 | 連続表示・単ページ表示切り替え機能（初期値: 単一ページ、ホイールページめくり、拡大率固定制御、PageUp/PageDown、高速ホイール追従・Delta累積、O(log N)二分探索可視判定・デバウンス最適化） | **完了** | Issue #61, #73, #223 / DetailPageViewMode, ViewportLayoutHelper |
| **F48** | UI・ショートカット | フォーカス非依存のショートカット保証および矢印キー（↑↓←→）ページ送り対応 | **完了** | Issue #78 / OnPreviewKeyDown & NoAutoScrollScrollViewer |
| **F49** | 手書き詳細 | 筆圧ON/OFFトグル（ペンツール連動・デフォルトOFF均一線・直線連動無効化・状態保持） | **完了** | Issue #88 / IsPenPressureEnabled & IgnorePressure |
| **F51** | UI・ウィンドウ管理 | 前回終了時のウィンドウサイズ・最大化状態復元（`settings.json`、画面作業領域自動調整、外部モニター・ディスプレイ構成別プロファイル記憶・復元） | **完了** | Issue #53, #173 / SettingsService, DisplayProfileService & WindowBoundsHelper |
| **F50** | テスト・品質 | コアロジックの単体テスト自動化（xUnit 単体テスト全件PASS） | **完了** | PDFBinder.Tests |
| **F52** | UI・デザイン | アイコンを Google Fonts (Material Symbols Outlined) に完全刷新・内包化（オフライン動作・Apache-2.0） | **完了** | Issue #62 / MainWindow, GridView, DetailEditorView |
| **F54** | 手書き詳細 / インタラクティブ | テキスト選択・コピーおよびリンク機能（ドラッグ選択、Ctrl+C、右クリックコピー、URLブラウザ起動、ページジャンプ、インタラクティブオーバーレイ） | **完了** | Issue #96 / InteractiveOverlayCanvas & PdfiumRenderer |
| **F53** | UI・デザイン | スレート／ネイビー系ダークテーマへの完全移行（常時ダーク・PDF原本用紙白地保持・カスタムスリムスクロールバー） | **完了** | Issue #91 / App.xaml, MainWindow, GridView, DetailEditorView |
| **F55** | UI・レンダリング | ピクセル整合レンダリング＆テキスト整形最適化（UseLayoutRounding / TextFormattingMode=Display / ClearType / BaseFont継承） | **完了** | Issue #102 / MainWindow, GridView, DetailEditorView, App.xaml |
| **F56** | 手書き詳細 | 拡大縮小連動ペンホバープレビューカーソル（通常ペン・蛍光ペン・部分消しゴムのズーム倍率連動動的プレビュー、WYSIWYG、最小3px・最大128pxクランプ、メモリ内DIBカーソル生成・キャッシュ） | **完了** | Issue #107 / PenCursorHelper & EditorInkCanvas |
| **F57** | UI・ファイル管理 | 複数ファイルを開いて切り替える機能（タイトルバー中央プルダウンUI、個別終了・保存確認、独立Undo/Redo＆表示状態保持、複数起動統合、プレビュー・拡大率・スクロール位置完全保持 #214） | **完了** | Issue #51, #214 / DocumentSession & MainViewModel |
| **F58** | UI・印刷 | 印刷機能（インアプリ・オーバーレイ、左右2分割レイアウト、リアルタイムプレビュー、Fit/N-up/冊子中綴じ面付け、プリンター印刷設定ダイアログ連携・DEVMODE同期・保持、96 DPI原寸等倍印刷、System.Printing統合） | **完了** | Issue #45, #130, #132 / WpfPrintService, PrinterDevModeHelper & PrintViewModel |
| **F59** | レンダリング / 安定化 | PDFium排他・優先度制御（PriorityAsyncLock）、ページ高速切替デバウンス、サムネイル仮プレビューによるフリーズ・クラッシュ防止 | **完了** | Issue #118 / PriorityAsyncLock, PdfiumRenderer & DetailEditor |
| **F60** | PDF操作コア / UI | ページ分割機能（表示向き長辺2等分分割、A3→A4等、手書きストローク境界切断・引き継ぎ、Undo/Redo対応） | **完了** | Issue #137 / StrokeSplitHelper & ReplaceAllPagesCommand |
| **F61** | UI・グリッド俯瞰 | グリッド表示でのドラッグ中マウスホイールスクロール＆オートスクロール（ページ並び替え・外部PDF挿入・ラバーバンド選択対応、上下端40px可変速度自動スクロール、ドラッグ中ズーム抑止） | **完了** | Issue #142 / AutoScroller & DragMouseWheelHook |
| **F62** | UI・モーダル共通化 | バージョン情報インアプリオーバーレイ化＆モーダルUIスタイル共通化（`ModalBackdropGridStyle`, `ModalCardBorderStyle`、保存確認・印刷・バージョン情報のUI共通化、`AboutOverlayControl`、背景クリック対応） | **完了** | Issue #149 / App.xaml, AboutOverlayControl & MainWindow |
| **F63** | UI・スクロール操作 | 浮遊オーバーレイスクロールバー＆ステータスバー重複解消（横・縦スクロールバーのステータスバー直上42px浮遊配置、背後コンテンツ通過維持、Shift+ホイール横スクロール） | **完了** | Issue #140 / App.xaml, DetailEditorView & GridView |
| **F64** | UI・リボンタブ | リボンタブ表記を「PDF編集」から「編集」に一般化変更 | **完了** | Issue #167 / MainWindow.xaml |
| **F65** | 画像編集コア / UI | 画像データ（JPEG/PNG）の直接編集・回転・手書きアノテーション・元形式保存およびPDFエクスポート対応（元解像度・DPI保持、手書き高精細合成、画像専用セッション管理、機能グレーアウト、スレッド安全なビットマップ生成） | **完了** | Issue #167, #170 / ImageService, DocumentKind, MainViewModel, PdfiumRenderer |
| **F66** | 手書き詳細 / インタラクティブ | 行単位・ストリーム順テキスト範囲選択（Y座標優先行スナップ、余白ドラッグスナップ、行切り替わり改行自動挿入、行単位一体ハイライト矩形結合） | **完了** | Issue #98 / TextSelectionHelper, PageInteractiveData, InteractiveOverlayCanvas |
| **F67** | 手書き詳細 | 直線ツール選択時のカーソル表示改善（ペン/蛍光ペンの太さ・色・透明度連動円形プレビュー、上下左右に十字線（クロスヘア）常時表示、ズーム・太さ追従） | **完了** | Issue #168 / PenCursorHelper & EditorInkCanvas |
| **F68** | レンダリング / 手書き詳細 | 詳細エディタ表示中の前後10ページサムネイル先行生成（距離優先順バックグラウンド直列生成、デバウンス制御、サイレント実行、仮プレビュー白飛び抑止＆グリッド復帰高速化） | **完了** | Issue #186 / MainViewModel & DetailViewThumbnailsTests |
| **F69** | メモリ管理 / レンダリング | メモリ管理・リソース解放の最適化とリーク解消（詳細エディタ動的背景アンロード・前後3ページ保持・手書き線画保護・サムネイル480x672px適正化・ドキュメント終了時明示解放・バックグラウンドGC） | **完了** | Issue #191 / DetailEditorViewModel, DocumentSession, MainViewModel |
| **F70** | レンダリング / 手書き詳細 | 詳細エディタ 4 段階優先順位パイプライン（現在高解像度 → 前後10サムネイル → 前後高解像度 → 先頭50サムネイル未生成分距離優先生成、順序保証・中断再開制御） | **完了** | Issue #191 追加改修-2 / DetailEditorViewModel, MainViewModel |
| **F71** | UI・印刷 | 印刷ジョブ名へのファイル名反映（{ファイル名} - PDFBinder）＆バックグラウンドSTA非同期スプール送信によるフリーズ完全解消・ステータスバー進捗連携・多重印刷キューイング・アプリ終了待機オーバーレイダイアログ | **完了** | Issue #190 / WpfPrintService, BackgroundPrintQueueService, PrintViewModel, MainViewModel |
| **F72** | UI・詳細手書き | 詳細エディタでの透過背景PDF文字影・滲み解消（高解像度画像読み込み完了時の仮プレビューサムネイル自動非表示・文字二重露光根絶・GPUオーバードロー削減） | **完了** | Issue #194 / DetailEditorView.xaml |
| **F73** | UI・印刷 | バックグラウンド印刷完了時の正確な残数通知＆終了待機ダイアログ未終了バグ解消（`_currentJob` 状態管理、残数0通知是正、二重セーフティ閉塞、ステータスバー自動復帰） | **完了** | Issue #196 / BackgroundPrintQueueService, MainViewModel |
| **F74** | PDF操作コア / UI | PDFからJPEG/PNGへの画像書き出し機能（インアプリ確認ダイアログ、フォーマット選択、200/300/400/600 DPI解像度指定、ページ範囲指定、1ページ/複数ページ連番保存、進捗表示、高DPI JPEG書き出し時のクリッピング修正） | **完了** | Issue #30, #207 / ImageExportService, ExportImagesViewModel, MainViewModel |
| **F75** | パフォーマンス / レンダリング | 起動・表示パフォーマンス改善および不具合修正（白矩形挿入撤廃による直描画化、サニタイズキャッシュ、高DPI表示ボケ解消、サムネイル生成重複・エラーフラグ是正、単一インスタンスリソースリーク解消、単一EXE展開圧縮オフ高速化） | **完了** | Issue #204 / PdfiumRenderer, PdfService, DetailEditorViewModel, MainViewModel, SingleInstanceManager, build.ps1 |
| **F76** | PDF操作コア / UI | パスワード保護PDF対応（対話的パスワード入力ダイアログ、伏せ字/平文表示切り替え、インラインエラー・再試行、結合時パスワード入力、暗号化保護維持上書き保存・抽出・分割、Docnet/PdfSharp連携） | **完了** | Issue #33 / PdfService, PdfiumRenderer, PasswordPromptDialog & MainViewModel |
| **F77** | UI・印刷 / パフォーマンス | 印刷品質の向上およびプリンター送信高速化（用紙サイズ・向き・スロット寸法・元PDFページ比率に完全連動した動的300 DPI解像度計算、可逆圧縮PNGストリームによるスプールデータ80〜90%軽量化・XPSシリアライズ高速化・プリンタ送信時間短縮） | **完了** | Issue #206 / WpfPrintService, PrintViewModel, MainViewModel |
| **F78** | パフォーマンス / レンダリング | 詳細ビューのページめくり・初期表示およびサムネイル生成の高速化（PDFファイル重複オープン・解析の解消、生リンク注釈保持による再パース完全排除、サムネイルバッチレンダリング） | **完了** | Issue #219 / PdfiumRenderer, PdfLinkHelper, MainViewModel |
| **F79** | パフォーマンス / 読み込み | PDFオープン直後の重複ファイル全量読み込み＆全バイト走査（ScanStreamForMarker）の排除（LoadDocumentAsync時のマーカー事前登録、手書き注釈除去済みクリーンバイト列保持によるディスク再読み込み排除、1ページ目表示高速化） | **完了** | Issue #218 / PdfiumRenderer, PdfService, PdfBinderInkAnnotation, PdfDocumentModel, MainViewModel |
| **F80** | パフォーマンス / レンダリング | ドキュメントオープン時の詳細ビュー初期描画パイプラインの二重起動・ロック競合の解消（ApplyFitMode重複呼び出し撤廃、初期描画とサムネイル統合パイプラインの一本化、0ms即時起動による最速表示） | **完了** | Issue #221 / DetailEditorViewModel, MainViewModel |
| **F81** | パフォーマンス / 起動 | PDFiumネイティブライブラリのコールドスタート遅延解消（事前初期化・バックグラウンドプリウォーム、初回PDFオープン時の1ページ目表示高速化） | **完了** | Issue #215 / PdfiumRenderer, IPdfRenderer, App.xaml.cs |
| **F84** | UI・ウィンドウ管理 | アクティブウィンドウへのOSアクセントカラー連動縁取り（DWM API/レジストリ自動取得、設定変更リアルタイム追従、非アクティブ時枠線切替、最大化時0px非表示） | **完了** | Issue #236 / SystemAccentColorHelper & MainWindow |
| **F85** | PDF操作コア / UI | 画像書き出し時のPNG出力において白背景を原則化し「背景を透過にする」オプションを追加（デフォルト白背景合成、透過PNG選択可能、JPEG連動無効化、プレビュー用紙の市松模様表示） | **完了** | Issue #243 / ImageExportService, ImageExportSettings, ExportImagesViewModel, MainWindow |
| **F86** | UI・印刷 / パフォーマンス | 印刷の大幅高速化（Win32 GDI + PDFium 直接ベクター印刷と 24bpp 非透過 GDI ラスター印刷のハイブリッド化、「画像として印刷」オプション、インク付きページ自動ラスター切替＆ベクター失敗時自動フォールバック、即時プレビュークローズ＆1シート単位ストリーミング送信、シート進捗リアルタイム表示） | **完了** | Issue #249 / GdiPrintService, PdfiumNativePrint, GdiBitmapConverter, PrinterDevModeHelper, BackgroundPrintQueueService, PrintViewModel, MainViewModel |
| **F87** | UI・表示設定 / PDF解析 | 見開き表示機能（単一見開き・見開き連続、表紙単独表示・左/右綴じ切替、見開き時左右独立手書き＆テキスト選択・フィット計算・UI仮想化・右綴じ左右矢印反転）および PDF 初期表示フラグ（`/PageLayout`・`/ViewerPreferences` `/Direction`）の読み込み自動反映 | **完了** | Issue #251 / PdfPageLayout, PdfReadingDirection, PdfMetadataHelper, SpreadLayoutHelper, DetailSpreadRowViewModel, DetailEditorViewModel, DetailEditorView, MainWindow |
| **F88** | パフォーマンス / 起動 | `MainWindow.xaml` の非表示モーダルオーバーレイ7種（保存確認・印刷設定・画像書き出し・バージョン情報・エラー通知・印刷待機・パスワード入力）の `UserControl` 分離および `ContentControl` + `DataTrigger` による遅延生成・アンロード化（起動時の初期Visual Tree軽量化） | **完了** | Issue #217 / MainWindow & `*OverlayControl` (7種) |
| **F89** | UI・ウィンドウ管理 | 新しいウィンドウ対応（表示タブ「新しいウィンドウ」ボタン / `Ctrl+N`、ファイル選択プルダウンからのドラッグ＆ドロップによる別ウィンドウ切り離し・他ウィンドウ統合・単一ファイル時の元ウィンドウ自動終了および自ウィンドウ移動、未保存編集・履歴引き継ぎ、直近アクティブウィンドウへの新規オープン、クロスウィンドウ重複オープン抑止） | **完了** | Issue #176 / WindowActivationHelper, WindowDropTargetHelper, MainViewModel, MainWindow, App.xaml.cs |
| **F90** | パフォーマンス / レンダリング | グリッドビューにおけるサムネイル生成範囲の限定（表示範囲および前後15ページのみを生成対象とし、画面内最優先・前後距離順の優先度付き生成、150msスクロール追従デバウンスによる大規模PDFのメモリ・CPU負荷大幅削減） | **完了** | Issue #187 / ThumbnailGridLayoutCalculator, VirtualizingThumbnailWrapPanel, GridView, MainViewModel |
| **F91** | 手書き詳細 | 直線描画時のShiftキー45度角度スナップ（水平・垂直・45度斜め線への正射影スナップ、リアルタイムプレビュー、描画中のShiftキー切替即時追従） | **完了** | Issue #158 / StraightLineSnapHelper & EditorInkCanvas |

---

## 3. マイルストーン計画

- **M1: 初期基盤＆PDFコア操作確立 (Issue #1)**
  - ソリューション構成の作成、NuGetパッケージ設定
  - `PDFBinder.Core` 実装（回転、並び替え、削除、結合、分割、白紙追加、保存）
  - xUnit 単体テスト全件作成＆パス
- **M2: グリッド俯瞰ビューの実装**
  - サムネイル生成、グリッド一覧、ドラッグ＆ドロップ並び替え、ツールバー連携
- **M3: 詳細手書きエディタの実装**
  - InkCanvas統合、ペン・蛍光ペン・消しゴム・直線ツール、ズーム・パン、PDF合成保存
- **M4: ポリッシュ＆OSSリリース準備**
  - Windows 11 Fluentスタイリング、ポータブル単一exe出力確認、ドキュメント整備
