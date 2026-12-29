# Codeer.LowCode.Blazor.Extras

> **セキュリティのお知らせ (2026-11):** 旧版の問題を修正した版 (Extras 0.29.0 / Extras.Server 0.30.0) を公開しています。詳細は [GHSA-xc7q-chrv-mc7m](https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Manual/security/advisories/GHSA-xc7q-chrv-mc7m) を参照してください。

[Elaphos](https://github.com/Codeer-Software/Codeer.LowCode.Blazor) (NuGet: `Codeer.LowCode.Blazor`) に高機能UIコンポーネントと、
アプリケーション開発でよく使うクライアント/サーバーサービスを追加する拡張ライブラリです。
ソースは MIT で公開しているため、動作を変えたい場合はクラスを丸ごと差し替えたり、ソースをコピーして改変できます。

[![NuGet](https://img.shields.io/nuget/v/Codeer.LowCode.Blazor.Extras)](https://www.nuget.org/packages/Codeer.LowCode.Blazor.Extras)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

## パッケージ構成

| パッケージ | 内容 |
|---|---|
| Codeer.LowCode.Blazor.Extras | 拡張フィールド (メール送信・承認フロー・編集履歴・一括ファイル入出力を含む)、スクリプトオブジェクト (Excel / WebApi / Toaster / BulkFileReader / BulkFileTransferService / Clipboard)、クライアントサービス |
| Codeer.LowCode.Blazor.Extras.Designer | デザイナ統合 (ツールボックス登録・AI 用ドキュメント登録) |
| Codeer.LowCode.Blazor.Extras.Server | サーバーサービス (認証: ID/パスワード照合・外部 IdP・二要素認証 / メール送信 / 承認フローエンジン / 編集履歴の記録 / 一括ファイル入出力 (CSV・固定長・列マッピング・値の変換) / AI チャット・意味検索 / AI ドキュメント解析 / ファイルストレージ (ファイルシステム / Azure Blob / Amazon S3) / 監査ログ / ASP.NET Core ヘルパ) |

## 提供フィールド

| フィールド | 説明 |
|---|---|
| [CalendarField](docs/CalendarField.md) | 月・週・日表示のカレンダー。イベントの表示・追加・編集が可能 |
| [GanttField](docs/GanttField.md) | SVGベースのガントチャート。タスクのドラッグ移動・リサイズ、依存関係の管理が可能 |
| [TaskBoardField](docs/TaskBoardField.md) | カンバンボード。ドラッグ&ドロップでステータス変更が可能 |
| [CrossTabField](docs/CrossTabField.md) | クロス集計表。行の項目 × 列の項目 で件数・合計・平均などを集計して表示 (集計はサーバー側・権限は一覧と同じ) |
| [RichTextField](docs/RichTextField.md) | 書式付きテキストエディタ。太字・色・リンクなどのHTMLフォーマットに対応 |
| [MarkdownField](docs/MarkdownField.md) | Markdown エディタ / ビューア。Markdown をプレーンテキストのまま保存し、閲覧時は HTML に描画。ツールバーとプレビュー (タブ / 左右並び) 付き。生 HTML は無効化 (外部ライブラリ Markdig を使用) |
| [TagField](docs/TagField.md) | タグ入力。チップ表示・× で外す・打った文字を含むタグをよく使われている順に候補に出す (サーバーで集計)。タグはタグを付けるモジュールごとのタグ付けのテーブルに持つ (タグを付けたレコードの Id + タグ名。マスタは無い)。レコードの保存で一緒に保存。検索条件では「すべて含む / いずれかを含む」で絞り込める (SQL で判定)。一覧の列にも置ける。Tools > タグのセットアップ (CLI `tag-setup`) でモジュールと DDL を生成。契約フィールド: TagLinkContractField |
| [ColorPickerField](docs/ColorPickerField.md) | カラーピッカー。HTML5ネイティブカラーピッカーで色をHEX文字列として保存 |
| [MarkerListField](docs/MarkerListField.md) | 画像上にマーカー(ピン)を配置・操作するフィールド |
| [QrCodeField](docs/QrCodeField.md) | 文字列をQRコード画像として表示する表示専用フィールド (外部ライブラリ QRCoder を使用) |
| [JobTriggerField](docs/JobTriggerField.md) | ジョブトリガー。ボタン (またはスクリプトの `Run()`) でサーバーのジョブ (C# のバッチ処理) を実行し、画面の内容を渡して結果を通知する。同期 / 非同期 (起動したらすぐ戻り、結果はスクリプトの `GetJobStatus` で問い合わせる)。同じジョブを重ねて動かすかをデザインで決める (`AllowsConcurrentRuns`)。実行できるのはこのフィールドに書けるユーザー。サーバー側は Extras.Server の JobTriggerApi / JobRuntime ([ジョブ](docs/Jobs.md)) |
| [WebApiField](docs/WebApiField.md) | 外部の Web API の呼び出し。ボタン (またはスクリプトの `Execute()`) でサーバーが接続先 (appsettings の `WebApi`) の API を呼び、結果 (状態コード・JSON) を返す。URL と認証のキーはサーバーだけが持つ。認証は None / ApiKey / Bearer / Basic / OAuth2 クライアントクレデンシャルと独自の方式 (IWebApiAuthenticator)。呼べるのはこのフィールドに書けるユーザー |
| [ProgressField](docs/ProgressField.md) | 進捗率を横バー / 半円メーターで表示する表示専用フィールド。値・色を別フィールドから参照 |
| [ExcelReportButtonField](docs/ExcelReportButtonField.md) | テンプレート Excel のセル (`$フィールド名.Value`) を自モジュールの値で置き換えて xlsx / PDF でダウンロードするボタン。スクリプト不要 |
| [ClipboardCopyButtonField](docs/ClipboardCopyButtonField.md) | 押すと文字列をクリップボードにコピーするボタン。コピー元は同じモジュールの TextField の値か固定文字列。スクリプト不要 |
| [JsonTransferField](docs/JsonTransferField.md) | 置いた画面のデータを JSON でまとめて取り出す・まとめて入れる部品。ボタンはコピーと貼り付け。その画面の JSON の書き方をダウンロードするボタンも出せる。設定なし・スクリプト不要 |
| [AppMetadataField](docs/AppMetadataField.md) | アプリ全体のメタデータ (画面の一覧・画面ごとの項目の並び・項目のスキーマ・画面の操作のしかた) を、まとめて zip でダウンロードするボタン。業務の資料のフォルダを一緒に入れることもできる。ヘルプや設定の画面などに 1 つ置く |
| [BulkFileTransferButtonField](docs/BulkFileTransfer.md#bulkfiletransferbuttonfield-一括ファイル転送ボタン) | 詳細画面に置く一括ダウンロード / 一括更新ボタン。対象は同じ画面の検索フィールドか一覧の条件 |
| [CsvFileFormatField](docs/BulkFileTransfer.md#csvfileformatfield-csvファイル形式) | 一括ダウンロード / 一括更新のファイル形式を CSV (エンコーディング・区切り文字指定) や固定長にする設定用フィールド (UI なし) |
| [FileColumnMappingField](docs/BulkFileTransfer.md#filecolumnmappingfield-ファイル列マッピング) | 一括ダウンロード / 一括更新の列構成を相手仕様 (列の並び・列名・固定値・固定長の列幅) にする設定用フィールド (UI なし) |
| [FileValueConversionField](docs/BulkFileTransfer.md#filevalueconversionfield-ファイル値変換) | 一括ダウンロード / 一括更新で、フィールドの値を変換表モジュールで引き当てる (リンクを名前で出し入れする・コード変換) 設定用フィールド (UI なし) |
| [FileStorage](docs/FileStorage.md) | FileField のファイル保存先。FileSystem / Azure Blob / Amazon S3 (S3互換含む) と独自プロバイダ |
| [EnterFocusMoveField](docs/EnterFocusMoveField.md) | Enterキーでモジュール内の次の入力要素にフォーカスを移動させるユーティリティフィールド |
| [LoginAccountContractField](Source/Codeer.LowCode.Blazor.Extras.Designer/FieldDocs/LoginAccountContractFieldDesign.md) | ユーザーモジュールに置く契約フィールド。ログイン ID・外部 IdP の突き合わせ・有効フラグ・表示名・メール二要素の送信先・パスワード入力欄を役割で、パスワード照合用の列と認証アプリ (TOTP) の列を宣言する。サーバーのログイン処理はこの契約だけを見る ([認証の全体像](docs/Authentication.md)) |
| [二要素認証](docs/TwoFactorLogin.md) | LoginAccountContractField の TOTP 列 (認証アプリ) か TwoFactorEmail (メールのワンタイムコード) を設定すると、パスワード成功後に 6 桁コードの入力を求める (Extras.Server の TotpLogin / EmailOtpLogin) |
| [MCP サーバー](docs/McpServer.md) | Claude などの MCP のクライアントが、ログインした人の権限でアプリのデータを読み書きするための道具の入口 |
| [レコード API](docs/RestApi.md) | アプリのレコードを、ログインした人の権限で読み書きする REST の API。一覧・集計・追加・更新・upsert・削除・一括・添付と、アプリの説明 (モジュールと項目・OpenAPI)。ほかのシステムとの連携に使う |
| [認可サーバー](docs/OAuthServer.md) | 外部のプログラム (MCP のクライアント・ほかのシステムとの連携) に、アプリのユーザーの権限で動くアクセストークンを発行する OAuth 2.1 の認可サーバー |
| [ApiAccessField](Source/Codeer.LowCode.Blazor.Extras.Designer/FieldDocs/ApiAccessFieldDesign.md) | 外から (REST API・MCP) のアクセスを人ごとに許す設定。ユーザーモジュールに置き、つなぎ方 (キー・ログイン)・口 (REST・MCP)・書き込みをチェックで決める (使う役割だけ指定すればよい。指定しない役割は誰にも許さない)。詳細画面では、キー (クライアント ID と秘密) を発行・作り直しするボタンになる ([使い方](docs/OAuthServer.md#人ごとの許可)) |
| [TotpResetButtonField](Source/Codeer.LowCode.Blazor.Extras.Designer/FieldDocs/TotpResetButtonFieldDesign.md) | 表示中のユーザーの認証アプリ (TOTP) 登録を解除するボタン (管理者用)。ユーザーモジュールの詳細画面に置く。通常の保存と同じ権限で制御される |
| [MyTotpResetButtonField](Source/Codeer.LowCode.Blazor.Extras.Designer/FieldDocs/MyTotpResetButtonFieldDesign.md) | ログイン中の自分の認証アプリ登録を解除するボタン (本人用)。設定画面などどのモジュールにも置ける |
| [SessionRevokeButtonField](Source/Codeer.LowCode.Blazor.Extras.Designer/FieldDocs/SessionRevokeButtonFieldDesign.md) | 表示中のユーザーを全端末からログアウトさせるボタン (管理者用)。ユーザーモジュールの詳細画面に置く。通常の保存と同じ権限で制御される |
| [PasswordHashField](docs/PasswordHashField.md) | パスワードを Submit 時にハッシュ + ソルトへ変換して DB に書き込む補助フィールド (サーバサイド実装が必要)。ログインユーザーモジュールでは LoginAccountContractField の PasswordField で代替できる |
| [OrientationLockField](docs/OrientationLockField.md) | タッチ端末で画面の向き(横/縦)が指定と異なるとき、全画面オーバーレイで回転を促すフィールド |
| [AITextAnalyzerField](docs/AITextAnalyzerField.md) | 帳票ファイルや自由テキストを AI で解析し、モジュールのフィールドへ自動入力する入力補助フィールド (Azure OpenAI + Document Intelligence を使用) |
| [AIChatField](docs/AIChatField.md) | AI (サーバー側の Agent) とのチャット UI。送信→ポーリングで返事を受け取り HTML で表示する。Agent は名前で選び (`Agent` プロパティ)、標準で `RawDataAccessAgent` (Microsoft.Extensions.AI の IChatClient で会話し、DB を SQL で読んで集計・SVG グラフで答える) と `ModuleDataAccessAgent` (ログインユーザーの権限でレコードを読み、本体の集計 API で集計・クロス集計) を用意 |
| [SemanticSearchField](docs/SemanticSearchField.md) | 行を「内容の意味で探せる」ようにする補助フィールド (UI なし)。保存のたびにサーバーが保存した行を「表示名: 値」の文章にし、埋め込みベクトルと一緒に書き込み専用の列に保存する。AIChatField の `RawDataAccessAgent` が `search_records` で「似た事例」を探し、AI の SQL の中でも `{embed:…}` で意味の近さを使える。距離計算は DB のベクトル検索 (PostgreSQL pgvector / SQL Server 2025) が行う = 対応 DB 限定 (サーバサイド実装が必要)。同じ文章の列でキーワード検索 (語をすべて含む行に絞る。埋め込み不要・どの DB でも) もできる (`KeywordSearch`) |

### 一覧の見出しに置く部品

一覧レイアウトの見出しセルの「プロコード」(`ListElementComponent`) に指定して使う部品です。

| 部品 | 説明 |
|---|---|
| SelectAllCheckBoxListElementComponent | チェックボックス列の見出しに出す全選択チェックボックス。クリックすると、その見出しの列のフィールド (`FieldName`。BooleanField) を全行まとめて ON / OFF する。見出しは幅 40 程度の固定幅・「リサイズ」なし・「ユーザーソート」なしにするのが定番。JSON では `Codeer.LowCode.Blazor.Extras.Components.SelectAllCheckBoxListElementComponent` を指定する |

## 認証 (ログイン)

Elaphos 本体が持つのは認可だけで、認証 (ログイン) はライブラリに含まれません。認証はホストアプリの担当で、その実装をこの Extras が MIT で提供します。
セッションは Cookie、ログインアカウントの宣言はユーザーモジュールの契約フィールド。パスワード / Entra ID / Google / AWS Cognito / OpenID Connect / 二要素認証のどれでログインしても、本体の認可 (CurrentUser・モジュール / 行 / PageFrame の条件) は変わりません。

| ドキュメント | 内容 |
|---|---|
| [認証の全体像](docs/Authentication.md) | 本体 (認可) とホスト・Extras (認証) の役割分担、部品の一覧、ホストに入っているもの |
| [外部ログイン](docs/ExternalLogin.md) | Entra ID / Google / AWS Cognito / 汎用 OpenID Connect。appsettings だけで有効化。MAUI 対応 |
| [二要素認証](docs/TwoFactorLogin.md) | 認証アプリ (TOTP) とメールのワンタイムコード。解除ボタン |
| [LoginAccountContractField](Source/Codeer.LowCode.Blazor.Extras.Designer/FieldDocs/LoginAccountContractFieldDesign.md) | ユーザーモジュールに置く契約フィールドの仕様 |
| [サーバー API の権限チェック](docs/ServerApiAuthorization.md) | メール送信・一斉送信・承認・AI チャット・AI 帳票解析・意味検索の再索引の API は、呼び出し元のフィールドが今のユーザーに見えるときだけ応じる。フィールドごとに何を見て何を見ないかの一覧 |

## 業務機能

| 機能 | 説明 |
|---|---|
| [メール送信](docs/Mail.md) | MailField (単発送信ボタン) / BulkMailField (名簿への一斉送信) / 送信履歴 / プレビュー。宛先・文面はレコードの値から組み立てる。契約フィールド: BulkMailRecipientContractField (一斉送信の宛先) / MailHistoryContractField・MailHistoryDetailContractField (送信履歴) |
| [MailSender](docs/MailSender.md) | 担当者本人のアカウント (Gmail / Microsoft 365 / SMTP) 名義で送る Windows アプリ (`Tools/MailSender` をビルドして使う)。Web のプレビュー HTML を開いて送信。トークンは本人の PC にだけ置く。Web アプリのシステム送信者用トークンの発行にも使う |
| [承認フロー](docs/ApprovalFlow.md) | ApprovalFlowField を申請書に置くだけで申請・承認・却下・差し戻し・取り下げ・再申請・回覧。承認データは通常のモジュール。状態遷移はサーバーが検証。履歴だけを別の場所に出す ApprovalHistoryField。契約フィールド: ApprovalFlowContractField / ApprovalMemberContractField / ApprovalHistoryContractField |
| [監査ログ](docs/AuditLog.md) | いつ・誰が・どこから・何に・何をして・どうなったかをサーバーが WebAPI ごとに記録する。フィールド不要で appsettings だけで有効化。DB / JSON Lines ファイルへ出力、失敗・権限拒否も記録、保持期限で自動削除、監査ログのテーブルはアプリ経路から追記専用 (サーバサイド実装が必要) |
| [編集履歴](docs/EditHistory.md) | EditHistoryField をモジュールに置くと保存 (作成・更新・削除) ごとにレコード全体 (明細込み) のスナップショットが履歴モジュールへ記録される。詳細画面に版の一覧 (変更フィールドの 旧 → 新)・「この版を表示」・「この版に置き換える」(フォームへ反映して保存で確定)・削除したレコードの復活。履歴は通常のモジュール = 閲覧権限は履歴モジュールの設定で、版の内容は読む人の権限に合わせて返される (サーバサイド実装が必要)。履歴モジュールに置く EditHistoryContractField (契約) / EditHistoryUndeleteButtonField (削除したレコードの復活ボタン) |

いずれもデザイナの **Tools > メールのセットアップ / 承認フローのセットアップ / 編集履歴のセットアップ / 監査ログのセットアップ / タグのセットアップ** (または CLI の `mail-setup` / `approval-setup` / `edit-history-setup` / `audit-log-setup` / `tag-setup`) で
必要なモジュール群 (監査ログは閲覧モジュールとテーブル作成 DDL) を生成できます。

## スクリプトオブジェクト

スクリプト (*.mod.cs) から利用できるサービス・型です。`ExtrasClientInitializer.Initialize` で一括登録されます。

| オブジェクト | 説明 |
|---|---|
| Excel | Excel ファイルの読み書き・テンプレートへの値書き込み・xlsx / PDF ダウンロード |
| WebApiService | 外部 API への HTTP リクエスト (Get / Post / Put / Delete) |
| Toaster | トースト通知の表示 (Success / Info / Warn / Error) |
| Clipboard | `Clipboard.Copy(文字列)` で文字列をクリップボードにコピー (成功なら true)。HTTPS か localhost で、ユーザー操作の中から呼んだときだけ成功する。[ClipboardCopyButtonField](docs/ClipboardCopyButtonField.md#スクリプト-api) |
| BulkFileReader | `new BulkFileReader<モジュール名>()`。ファイルを選ばせ、そのモジュールの一括ファイル入出力の定義 (CSV / 固定長 / 列マッピング / 値の変換) で解析して行を返す (DB には書かない)。[一括ファイル入出力](docs/BulkFileTransfer.md#スクリプト) |
| BulkFileTransferService | 検索条件や加工済みの行で一括ダウンロード (Download)、加工済みの行を 1 トランザクションで一括保存 (Submit)。[一括ファイル入出力](docs/BulkFileTransfer.md#スクリプト) |

各オブジェクトの正確なシグネチャと使用例は、デザイナの入力補完、またはデザイナ CLI の
`script-catalog` サブコマンドが生成するカタログで確認できます。

## クライアントサービス

アプリテンプレートの DI に登録して使う実装です。インターフェース (`IHttpService` / `IToastService` 等) で
登録するため、自前実装への丸ごと差し替えができます。

- HttpService — ローディング表示・エラー通知付きの HTTP 通信ラッパー
- UIService — ファイルダウンロード・通知トースト
- Logger — ブラウザコンソール + トースト通知のロガー
- ToastService — Sotsera.Blazor.Toaster ベースのトースト実装
- LocalizeService — TSV リソースによるローカライズ

## サーバーサービス (Codeer.LowCode.Blazor.Extras.Server)

- AITextAnalyzeService — Azure Document Intelligence + Azure OpenAI による帳票・テキスト解析 (AITextAnalyzerField のサーバー側)
- AI チャット — AIChatService (AIChatField の受け口。送信をバックグラウンドの Agent に渡し、ポーリングに状態を返す) と標準 Agent の RawDataAccessAgent (アプリの設計を読み、DB を SQL で読んで集計・グラフで答える)・ModuleDataAccessAgent (ログインユーザーの権限で本体を通して読み、集計 API で集計・クロス集計)。独自の Agent は IAIChatAgent で追加。[AIChatField](docs/AIChatField.md)
- 意味検索 — SemanticSearchService (SemanticSearchField のサーバー側。保存時に行の文章へ埋め込みベクトルを付け、再索引をジョブで実行し、AI チャットに search_records ツールを提供)。埋め込みモデルは IEmbeddingProvider (Azure OpenAI 実装を同梱。独自実装で差し替え可)。類似度の計算は DB 側 (PostgreSQL pgvector / SQL Server 2025)。[SemanticSearchField](docs/SemanticSearchField.md)
- 認証 — LoginAccountStore (ID/パスワード照合・ユーザー行の解決) / 外部 IdP (OidcLoginProvider と Entra / Google / Cognito 実装) / TotpLogin・EmailOtpLogin (二要素認証) / PasswordHashingModuleDataIO (行を書くときのパスワードのハッシュ化。`CustomizedModuleDataIO` がこれを継承)。[認証の全体像](docs/Authentication.md)
- メール送信 — MailDispatcher (テンプレート解決・一斉送信・送信履歴) と SMTP / Microsoft Graph / SendGrid / Gmail API 送信。独自の送信手段は IMailSender で追加
- 承認フロー — ApprovalEngine (状態遷移の検証と実行)
- 編集履歴 — EditHistoryRecorder (本体の IO インターセプタ。`ModuleDataIO` の派生 (テンプレートの `CustomizedModuleDataIO`) で `AddInterceptor(new EditHistoryRecorder(designData))` と登録すると、保存時の記録・復活と、版の内容を読む人の権限に落とす処理の両方に効く)。[編集履歴](docs/EditHistory.md)
- 一括ファイル入出力 — BulkFileTransfer (一覧の一括ダウンロード / 一括更新とスクリプトの入出力の処理本体。ModuleDataController から移譲する)、CsvUtils (CSV の生成 / 解析)。[一括ファイル入出力](docs/BulkFileTransfer.md)
- StorageAccess / TemporaryFileManager — ファイルストレージ (ファイルシステム / Azure Blob / Amazon S3 (S3 互換含む)。独自の保存先は IFileStorage で追加) と一時ファイル管理。[FileStorage](docs/FileStorage.md)
- CustomFontResolver — Excel PDF 変換用のフォントリゾルバ
- ホストの部品 — DesignDataStore (配置された App.zip の読み込み・差し替えの検知・版 (SHA-256))、AddLowCodeLocalization (Accept-Language で ja-JP / 中立を切り替えるリクエストローカライズの登録)
- 監査ログ — AuditLogger (いつ・誰が・どこから・何に・何をして・どうなったかを WebAPI ごとに 1 レコード記録。DB / JSON Lines ファイルへ。Strict/BestEffort・保持期限・追記専用の保護)。appsettings だけで有効化。[監査ログ](docs/AuditLog.md)
- ジョブ (バッチ) — JobTriggerApi / JobTriggerTracker (画面から起動を受ける・同時実行の判定・状態) と JobRuntime (ホストのジョブを別プロセスで動かす親と子。画面のボタン (JobTriggerField) とコマンドライン `job <ジョブ名>` の両方の土台。約束 = 引数・標準入力・環境変数・終了コード・UTF-8。非同期のジョブの状態は IDistributedCache)。[ジョブ](docs/Jobs.md)
- 外部 Web API — WebApiApi (WebApiField のサーバー側。接続先の設定 WebApiSettings で外部の API を呼ぶ。送り先は BaseUrl の配下だけ・リダイレクトは追わない。認証は IWebApiAuthenticator で差し替え)。[WebApiField](docs/WebApiField.md)
- Web ヘルパ — ETag 付きファイル応答 (FileWithETag)、ホットリロード (HotReloadHub / FileWatcherService)

## セットアップ

新しいアプリテンプレートで作成したプロジェクトには最初から組み込まれています。
既存プロジェクトに追加する場合は以下の手順で設定してください。

### 1. NuGet パッケージのインストール

| インストール先プロジェクト | パッケージ名 |
|---|---|
| LowCodeApp.Client.Shared | Codeer.LowCode.Blazor.Extras |
| LowCodeApp.Designer | Codeer.LowCode.Blazor.Extras.Designer |
| LowCodeApp.Server (サーバーサービスを使う場合) | Codeer.LowCode.Blazor.Extras.Server |

### 2. コードの修正

#### LowCodeApp.Client.Shared

`Services/AppInfoService.cs` の `AppInfoService` コンストラクタに以下のコードを追加してください。

```csharp
using Codeer.LowCode.Blazor.Extras;

// フィールドのみ使う場合
ExtrasClientInitializer.Initialize(this);

// スクリプトオブジェクト (Excel / WebApi / Toaster) も使う場合
ExtrasClientInitializer.Initialize(this, http, logger, toaster);
```

メール送信・ジョブ・外部 Web API・承認フロー・AI チャット・意味検索の再索引・自分の認証アプリ解除ボタン・Excel PDF 変換・AI 解析は、サーバーの共通の API
(`ExtrasTransport.EndPoint`。既定 `/api/extras`) に送るので、クライアント側の設定は要りません。

スクリプトの一括ファイル入出力を使う場合は、エンドポイント URL を起動時に設定します
(受け口は本体の `ModuleDataController`。URL はアプリのコントローラに合わせて変更してください)。

```csharp
using Codeer.LowCode.Blazor.Extras.ScriptObjects;

BulkFileReader.ParseFileEndPoint = "/api/module_data/parse_file";
BulkFileTransferService.ListFileByDataEndPoint = "/api/module_data/list_file_by_data";
BulkFileTransferService.BulkSubmitEndPoint = "/api/module_data/bulk_submit";
```

機能ごとの専用コントローラで受ける従来の結線 (`MailTransport.SendMailEndPoint` / `ApprovalTransport.EndPointBase` / `JobTriggerField.EndPoint` / `AIChatField.EndPoint` / `SemanticSearchField.EndPoint` / `TotpResetClient.StatusEndPoint`・`ResetEndPoint` / `Excel.ConvertPdfEndPoint` / `AITextAnalyzerField.FileToModuleDataEndPoint`・`TextToModuleDataEndPoint` を設定する) も引き続き動きます。設定した機能はそちらを使います。

#### LowCodeApp.Server

`Program.cs` に以下のコードを追加してください。

```csharp
using Codeer.LowCode.Blazor.Extras;

ExtrasServerInitializer.Initialize();
```

メール送信・ジョブ・外部 Web API・承認フロー・メンションの通知メール・AI チャット・意味検索の再索引・自分の認証アプリ解除ボタン・Excel PDF 変換・AI 解析を使う場合は、共通の API の受け口
`Controllers/ExtrasController.cs` (`POST api/extras`) と、出す機能の対応表 `Extras/ExtrasApiTable.cs` が必要です。
新しいアプリテンプレート (Cookie) には含まれています。対応表には Extras.Server の機能を 1 行ずつ並べ、並べていない機能の要求は 404 になります。

```csharp
//Extras/ExtrasApiTable.cs
public static ExtrasApi Create() => new()
{
    Handlers =
    {
        new MailApi(SystemConfig.Instance.Mail, MailSenderTable.Create),       //メール (送信インフラの対応表 MailSenderTable)
        new JobTriggerApi(JobRuntimeHost.Names),                                           //ジョブ
        new WebApiApi(SystemConfig.Instance.WebApi),                           //外部 Web API (接続先は appsettings の WebApi)
        new ApprovalApi(SystemConfig.Instance.Mail, MailSenderTable.Create),   //承認フロー (通知メール)
        new MentionApi(SystemConfig.Instance.Mail, MailSenderTable.Create, userId => ...), //メンションの通知メール (RichTextField。メール以外の届け方は 4 つ目に対応表)
        new AIChatApi(AIChatAgentTable.Service),                               //AI チャット
        new SemanticSearchApi(SemanticSearchTable.Service, userId => ...),     //意味検索の再索引
        new TotpApi(SystemConfig.Instance.TotpLogin),                          //自分の認証アプリの解除
        new ExcelApi(),                                                        //Excel → PDF
        new AITextAnalyzeApi(SystemConfig.Instance.AISettings),                //AI 文書解析
    },
};
```

`ExtrasController` は `[Authorize, AutoValidateAntiforgeryToken]` を付けた POST 1 本で、`DataService` から組んだ `ExtrasApiContext` (ModuleDataIO・デザイン・DB 接続・ユーザー Id) を `ExtrasApi.ExecuteAsync` に渡します。
メール・承認フローの詳細は [メール送信](docs/Mail.md) / [承認フロー](docs/ApprovalFlow.md) を参照してください。

一括ファイル入出力 (CSV / 固定長 / 列マッピング / 値の変換) を使う場合は、`ModuleDataController` の `list_file` / `submit_by_file` を `BulkFileTransfer` に移譲し、スクリプト用の `list_file_by_data` / `bulk_submit` / `parse_file` を足します。新しいアプリテンプレートには含まれています。詳細は [一括ファイル入出力](docs/BulkFileTransfer.md#ホスト側の結線) を参照してください。

AI チャット・意味検索を使う場合は、`ExtrasApiTable` に並べる `AIChatApi` / `SemanticSearchApi` に渡す対応表
(Agent 名 → Agent の `AIChatAgentTable`、埋め込みプロバイダの呼び名 → 実装の `SemanticSearchTable`) をアプリが持ちます。
新しいアプリテンプレート (Cookie) には含まれています。モデルの接続先は appsettings の `AISettings` (チャット) と `SemanticSearch` / `AzureOpenAIEmbedding` (埋め込み) で、
未設定なら AI チャットの Agent と意味検索は使えないだけでアプリは動きます。詳細は [AIChatField](docs/AIChatField.md) / [SemanticSearchField](docs/SemanticSearchField.md) を参照してください。

#### LowCodeApp.Designer

`App.xaml.cs` に以下のコードを追加してください。

```csharp
using Codeer.LowCode.Blazor.Extras.Designer;

// OnStartup メソッド内 (base.OnStartup(e) より前)
ExtrasDesignerInitializer.Initialize(BlazorRuntime);

// base.OnStartup(e) の後 (Tools メニュー: 承認フローのセットアップ / メールのセットアップ / 編集履歴のセットアップ)
ExtrasDesignerInitializer.Setup(DesignerEnvironment);
```

セットアップメニューは承認フロー・メール履歴・編集履歴・監査ログ・タグに必要なモジュール群をテンプレートから生成し、
API アクセス許可ではログインユーザーのモジュールに許可の項目を足します。DDL (表を作る・列を足す) の提示 (その場で実行可) と次にやることの案内まで行います
(headless CLI の `approval-setup` / `mail-setup` / `edit-history-setup` / `audit-log-setup` / `tag-setup` / `api-access-setup` verb からも同じ生成を実行できます)。

### 3. セットアップ完了

以上でセットアップは完了です。Designer から Extras のフィールドが配置できるようになります。

## カスタマイズ

ソースは MIT で公開しています。動作を変えたい場合は次のいずれかで対応できます。

- インターフェースで登録するサービス (`IHttpService` / `IToastService` / `ITemporaryFileManager` 等) は、自前実装を DI 登録して丸ごと差し替える
- それ以外のクラスは、このリポジトリのソースをコピーしてアプリ内で改変し、元のクラスの代わりに使う

## 各フィールドの詳細

各フィールドの詳しい説明は以下のドキュメントを参照してください。

- [CalendarField - カレンダー](docs/CalendarField.md)
- [GanttField - ガントチャート](docs/GanttField.md)
- [TaskBoardField - カンバンボード](docs/TaskBoardField.md)
- [CrossTabField - クロス集計](docs/CrossTabField.md)
- [RichTextField - リッチテキストエディタ](docs/RichTextField.md)
- [MarkdownField - Markdown エディタ / ビューア](docs/MarkdownField.md)
- [TagField - タグ入力](docs/TagField.md)
- [ColorPickerField - カラーピッカー](docs/ColorPickerField.md)
- [MarkerListField - 画像マーカー](docs/MarkerListField.md)
- [QrCodeField - QRコード](docs/QrCodeField.md)
- [ProgressField - 進捗バー / メーター](docs/ProgressField.md)
- [EnterFocusMoveField - Enterキーでフォーカス移動](docs/EnterFocusMoveField.md)
- [ExcelReportButtonField - Excel 帳票ボタン](docs/ExcelReportButtonField.md)
- [ClipboardCopyButtonField - クリップボードコピーボタン](docs/ClipboardCopyButtonField.md)
- [JsonTransferField - JSON 入出力](docs/JsonTransferField.md)
- [AppMetadataField - アプリのメタデータ](docs/AppMetadataField.md)
- [一括ファイル入出力 (CsvFileFormatField / FileColumnMappingField / FileValueConversionField / BulkFileTransferButtonField)](docs/BulkFileTransfer.md)
- [FileStorage - ファイルの保存先](docs/FileStorage.md)
- [認証の全体像 (ログインアカウント契約 / パスワード / 外部 IdP / 二要素認証)](docs/Authentication.md)
- [外部ログイン (Entra ID / Google / AWS Cognito / OpenID Connect)](docs/ExternalLogin.md)
- [二要素認証 (認証アプリ TOTP / メールのワンタイムコード)](docs/TwoFactorLogin.md)
- [サーバー API の権限チェック (メール / 承認 / AI のフィールド起点 API)](docs/ServerApiAuthorization.md)
- [PasswordHashField - パスワードハッシュ](docs/PasswordHashField.md)
- [OrientationLockField - 画面の向き制御](docs/OrientationLockField.md)
- [AITextAnalyzerField - AI 帳票解析](docs/AITextAnalyzerField.md)
- [AIChatField - AI チャット](docs/AIChatField.md)
- [SemanticSearchField - 意味検索 (AI)](docs/SemanticSearchField.md)
- [メール送信 (MailField / BulkMailField)](docs/Mail.md)
- [MailSender - 担当者本人のアカウント名義でメールを送る](docs/MailSender.md)
- [承認フロー (ApprovalFlowField)](docs/ApprovalFlow.md)
- [編集履歴 (EditHistoryField)](docs/EditHistory.md)

## CSS カスタマイズ

各フィールドの見た目はCSSで自由にカスタマイズできます。詳しくは **[CSS カスタマイズガイド](docs/CSS-Customization.md)** を参照してください。

## ライセンス

[MIT License](LICENSE)

### 使用している OSS

各パッケージが NuGet 参照で取り込む第三者ライブラリとそのライセンスです (Microsoft.* / Azure.* / System.* の Microsoft 製パッケージはすべて MIT)。
いずれも商用利用・再配布が可能なライセンスで、NuGet パッケージ自体がライセンス文を同梱しているため、利用側で追加の手続きは要りません。

| パッケージ | ライブラリ | ライセンス | 用途 |
|---|---|---|---|
| Codeer.LowCode.Blazor.Extras | [Markdig](https://github.com/xoofx/markdig) | BSD-2-Clause | MarkdownField の描画 |
| Codeer.LowCode.Blazor.Extras | [QRCoder](https://github.com/codebude/QRCoder) | MIT | QrCodeField の QR 生成 |
| Codeer.LowCode.Blazor.Extras | [DOMPurify](https://github.com/cure53/DOMPurify) 3.4.17 | MPL-2.0 または Apache-2.0 | RichTextField / MarkdownField / AIChatField の HTML の消毒。NuGet 参照ではなく静的ファイル (wwwroot/lib/dompurify) として同梱し、ライセンス文も同じ場所に置いている |
| Codeer.LowCode.Blazor.Extras | [Sotsera.Blazor.Toaster](https://github.com/sotsera/sotsera.blazor.toaster) | MIT | トースト通知 (ToastService) |
| Codeer.LowCode.Blazor.Extras / .Server | [Excel.Report.PDF](https://github.com/Codeer-Software/Excel.Report.PDF) (Codeer) | MIT | Excel の読み書き・PDF 変換。推移的に [ClosedXML](https://github.com/ClosedXML/ClosedXML) (MIT)、[PdfSharp](https://github.com/empira/PDFsharp) (MIT)、[SixLabors.Fonts](https://github.com/SixLabors/Fonts) 1.0 (Apache-2.0) を含む |
| Codeer.LowCode.Blazor.Extras.Server | [MailKit](https://github.com/jstedfast/MailKit) | MIT | SMTP 送信 |
| Codeer.LowCode.Blazor.Extras.Server | [AWSSDK.S3](https://github.com/aws/aws-sdk-net) | Apache-2.0 | FileField の S3 保存先 |
| Codeer.LowCode.Blazor.Extras.Server | Azure.AI.FormRecognizer / Azure.AI.OpenAI / Azure.Identity / Azure.Storage.Blobs | MIT | AI 帳票解析、Azure Blob 保存先、Entra ID |
| Codeer.LowCode.Blazor.Extras.Server | Microsoft.AspNetCore.Authentication.OpenIdConnect | MIT | 外部ログイン |
| Codeer.LowCode.Blazor.Extras.SeleniumDrivers | Codeer.LowCode.Blazor.SeleniumDrivers (Codeer) | MIT | 本体フィールドのドライバ |

本体 (Codeer.LowCode.Blazor / .Designer) は Codeer の商用ライセンスです。
