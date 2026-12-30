# Codeer.LowCode.Blazor.Extras - Project Guide

## プロジェクト概要

Elaphos 向けの拡張フィールドライブラリ。
製品名は Elaphos (NuGet のパッケージ ID・名前空間・リポジトリ名は `Codeer.LowCode.Blazor` のまま)。
カレンダー、ガントチャート、カンバンボードなど、ローコードフレームワークに高機能UIコンポーネントを追加する。
NuGetパッケージ `Codeer.LowCode.Blazor.Extras` (MIT) として配布。

- **リポジトリ**: https://github.com/Codeer-Software/Codeer.LowCode.Blazor.Extras
- **ターゲット**: .NET 8.0
- **言語**: C# (Nullable有効, ImplicitUsings有効)
- **ライセンス**: MIT
- **本体リポジトリ**: `Codeer.LowCode.Blazor` のソース (参照用、直接編集しない)。手元での場所はマシンごとに違うので、`CLAUDE.local.md` (コミットしない) に書く。無ければ場所をユーザーに尋ねる
- **ほかのリポジトリ**: https://github.com/Codeer-Software の下 (Starter / Designer.Standard / Manual / DbAccess)。手元での場所は同じく `CLAUDE.local.md`

## リポジトリ構成

```
Codeer.LowCode.Blazor.Extras/
├── Source/
│   ├── Codeer.LowCode.Blazor.Extras/              # メインライブラリ (Razor Class Library)
│   │   ├── Components/                              # Blazor UIコンポーネント (.razor + .razor.css)
│   │   ├── Designs/                                 # フィールドデザインクラス (JSON定義)
│   │   ├── Fields/                                  # ランタイムフィールドクラス
│   │   ├── Data/                                    # フィールドのデータクラス
│   │   ├── Properties/                              # Resources(.ja-JP).resx (デザイナの表示名・設計チェックの文言)
│   │   └── wwwroot/                                 # JS interop・CSS
│   ├── Codeer.LowCode.Blazor.Extras.Server/       # サーバー側の機能 (ExtrasApi・AI・監査ログ・編集履歴・ジョブ・認証)
│   ├── Codeer.LowCode.Blazor.Extras.Designer/     # デザイナ拡張 (プロパティの編集部品・セットアップ) と AI 向けの文書
│   │   ├── FieldDocs/                               # フィールドごとの AI 向け文書 (XxxFieldDesign.md)
│   │   ├── ScriptObjectDocs/                        # スクリプトのオブジェクトの AI 向け文書
│   │   ├── ListElementComponentDocs/                # 一覧の要素の部品の AI 向け文書
│   │   ├── SpecDocs/                                # フィールドの無い機能の AI 向け文書
│   │   └── Setup/                                   # セットアップ (Tools メニューと CLI)
│   ├── Codeer.LowCode.Blazor.Extras.SeleniumDrivers/  # e2e テスト用のドライバ (XxxFieldDriver.cs)
│   ├── Codeer.LowCode.Blazor.Extras.Test/         # テスト (Test.JobHost はジョブのテスト用の最小ホスト)
│   └── Example/                                   # 動作確認用サンプル
│       ├── Extras/                                  # アプリ (Extras.sln。Server / Client / Designer)
│       ├── Design/                                  # デザイン (Modules/*.mod.json・*.mod.cs)
│       └── SampleData/                              # DB を空から作る SQL と Setup
├── docs/                                          # 利用者向けの文書 (Xxx.md・Xxx-CSS-Customization.md)
├── Document/                                      # 仕様書・TODO (メール・承認フローなど)
├── Tools/                                         # 補助ツール (MailSender)
└── LICENSE, README.md
```

AI 向けの文書 (`Extras.Designer` の 4 フォルダ) は Extras.Designer のアセンブリに埋め込まれ、デザイナの ai-refresh が CCFD (デザインを作る Claude Code) に配る。**CCFD が Extras のフィールド・機能について知る経路はこれだけ** (`docs/` は配られない)。

## 依存関係

```xml
<PackageReference Include="Codeer.LowCode.Blazor" Version="1.2.45" />
<PackageReference Include="Microsoft.AspNetCore.WebUtilities" Version="8.0.8" />
<PackageReference Include="Microsoft.AspNetCore.Components.WebAssembly" Version="8.0.8" />
<PackageReference Include="Microsoft.Extensions.Http" Version="8.0.0" />
```

本体 `Codeer.LowCode.Blazor` はNuGetパッケージとして参照。

## ビルド

```bash
dotnet build Source/Codeer.LowCode.Blazor.Extras/Codeer.LowCode.Blazor.Extras.csproj
```

`GeneratePackageOnBuild: True` でビルド時にNuGetパッケージを自動生成。

## 共通の API (ExtrasTransport / ExtrasApi)

Extras の機能 (メール・ジョブ・承認・メンションの通知・AI チャット・意味検索の再索引・自分の認証アプリの解除・Excel → PDF・AI 文書解析) がホストと話す口は 1 本。各機能の節の「結線」はここを指す。

- **クライアント** (Extras `Api/`): `ExtrasTransport` (static)。`EndPoint` (既定 "/api/extras") へ `ExtrasRequest {Feature, Action, Payload (操作ごとの要求の JSON)}` を POST し、`ExtrasResponse {Payload}` を受ける。HTTP を使わないホストは `Handler` (`Func<ExtrasRequest, Task<ExtrasResponse?>>`) を設定する。機能名・操作名は各機能の `XxxApiNames` (Mail: Send / SendBulkSearch / Preview / PreviewBulkSearch、Job: Run / Status、Approval: Execute、Mention: Notify、AIChat: Send / Status / Cancel、SemanticSearch: Reindex / Status / Cancel、Totp: Status / Reset、Excel: ConvertPdf、AITextAnalyze: AnalyzeFile / AnalyzeText)。ファイルの本文は要求の `byte[]` (JSON では base64) で運ぶ
- **サーバー** (Extras.Server `Api/`): `ExtrasApi` の `Handlers` に `IExtrasApiHandler` を並べ、`ExecuteAsync(ExtrasRequest, ExtrasApiContext)` が Feature で振り分ける (並べていない機能は null = ホストは 404)。`ExtrasApiContext` = ModuleDataIO / DesignData / DbAccess / UserId (必須) / Logger / Audit。ハンドラ = `MailApi(MailConfig, Func<string, IMailSender?>)` / `JobTriggerApi(IReadOnlyCollection<string> jobNames)` か `JobTriggerApi(Func<IEnumerable<string>> jobNames, Func<string, string, string, JobTriggerProcessType, Task<JobRuntimeResult>> run)` / `ApprovalApi(MailConfig, Func<string, IMailSender?>)` / `MentionApi(MailConfig, Func<string, IMailSender?>, Func<string userId, MentionMailScope>? = null)` (メール以外の届け方を使うなら 4 つ目に対応表 `Func<string, IPersonalNotifier?>`) / `AIChatApi(AIChatService)` / `SemanticSearchApi(SemanticSearchService, Func<string userId, SemanticSearchReindexScope>)` / `TotpApi(TotpLoginSettings)` / `ExcelApi()` (変換は Excel.Report.PDF。フォントの `GlobalFontSettings.FontResolver` はホストの Program.cs が置く) / `AITextAnalyzeApi(AISettings)` (中身は AITextAnalyzeService。権限・デザインの拒否はそのまま、モデル側の失敗は "AI analysis failed. Retrying may succeed.")。要求は `ExtrasApi.ReadPayload<T>` で読み、知らない操作は `ExtrasApi.UnknownAction` の例外
- **監査ログ**: 分類はハンドラの `GetAuditCategory(action)` (旧 Controller の `[Audit]` 属性に当たる)、操作名は "機能.操作" (例 "Mail.Send")。試行の行は `ExtrasApi` が実行前に `AuditContext.StartAsync` で書く (前段 = 属性の分類で書いていなければ)。対象・失敗はハンドラが `context.Audit` に入れる。Excel.ConvertPdf は Export、Mention.Notify は Export、AITextAnalyze は Other
- **ホスト (Starter Cookie)**: `Controllers/ExtrasController.cs` (`[Authorize, AutoValidateAntiforgeryToken]`・`POST api/extras`。`ExtrasApiTable.Create()` の ExtrasApi に DataService から組んだ ExtrasApiContext を渡す) + `Extras/ExtrasApiTable.cs` (Handlers に 8 行)。クライアントの ServiceInitializer にこれらの機能の EndPoint 代入は無い。デスクトップ (Wpf / WinForms) は従来のフック (`MailTransport.Handler` / `XxxCoreAsync`) のままで、`ExtrasTransport.EndPoint = string.Empty` にして HTTP に出さない
- **互換 (旧結線はそのまま動く)**: MailTransport は `Handler` か `SendMailEndPoint` が設定されていれば専用ルート。JobTriggerField は `RunCoreAsync` → `EndPoint` → 共通の口。Approval (`ApprovalTransport.EndPointBase`) / AIChat (`AIChatField.EndPoint`。デスクトップは `SendCoreAsync`) / SemanticSearch (`SemanticSearchField.EndPoint`。デスクトップは `ReindexCoreAsync`) / Totp (`TotpResetClient.StatusEndPoint`・`ResetEndPoint`) は専用の EndPoint が設定されていればそちら、空なら共通の口。Excel は `ConvertPdf` (差し替え) → `ConvertPdfEndPoint` → 共通の口。AITextAnalyzerField は `FileToModuleDataCoreAsync` / `TextToModuleDataCoreAsync` (差し替え) → `FileToModuleDataEndPoint` / `TextToModuleDataEndPoint` → 共通の口
- **共通の口に乗らないもの**: 一括ファイル入出力 (`BulkFileReader.ParseFileEndPoint` / `BulkFileTransferService.ListFileByDataEndPoint` / `BulkSubmitEndPoint`。受け口は本体の ModuleDataController) と本体の ModuleDataController。ServiceInitializer に残る EndPoint 代入はこの 3 行だけ
- **テスト**: `Test/Api/ExtrasApiTest`

## 既存フィールド

すべて実装済み。各フィールドのユーザー向け詳細は `docs/Xxx.md` を参照。

### 表示・可視化系

#### CalendarField - カレンダー
- **状態**: 実装済み (docs/CalendarField.md)
- **機能**: 月・週・日表示のカレンダー。イベントの表示・追加・編集、モジュールデータとの連携
- **インターフェース**: `IDisplayName`, `ISearchResultsViewFieldDesign`, `IFillHeightFieldDesign`
- **ファイル**: `Designs/CalendarFieldDesign.cs`, `Fields/CalendarField.cs`, `Components/CalendarFieldComponent.razor`

#### GanttField - ガントチャート
- **状態**: 実装済み (docs/GanttField.md)
- **機能**: SVGベースのガントチャート。タスクのドラッグ移動・リサイズ、依存関係の管理。表示は基準日 (`_baseDate`) を含む日/週/月 = CalendarField と同じ持ち方 (今日/前へ/次へ は基準日を動かし、表示の切り替えは変えない。開始日の計算は `GetViewStartOf` の 1 か所。スクリプトの ViewStart はそのまま開始日 + 基準日。テスト `Test/Fields/GanttViewStartTest`)
- **インターフェース**: `IDisplayName`, `ISearchResultsViewFieldDesign`, `IFillHeightFieldDesign`
- **ファイル**: `Designs/GanttFieldDesign.cs`, `Fields/GanttField.cs`, `Components/GanttFieldComponent.razor`

#### TaskBoardField - カンバンボード
- **状態**: 実装済み (docs/TaskBoardField.md)
- **機能**: カンバンボード。ドラッグ&ドロップでステータス変更
- **インターフェース**: `IDisplayName`, `ISearchResultsViewFieldDesign`, `IFillHeightFieldDesign`
- **ファイル**: `Designs/TaskBoardFieldDesign.cs`, `Fields/TaskBoardField.cs`, `Components/TaskBoardFieldComponent.razor`

#### CrossTabField - クロス集計
- **状態**: 実装済み (docs/CrossTabField.md)。本体の集計 API (`ModuleDataIO.AggregateAsync` / `IModuleDataService.AggregateAsync` / `CrossTabBuilder` / スクリプトの `ModuleAggregator`) の上に乗る「集計定義を受け取って行 × 列の表を描くだけ」の部品。集計・権限・SQL・クロス表の形 (CrossTab) は本体の持ち物
- **機能**: 行・列 (複数可・日付は年/四半期/月/週/日)、値 (件数/重複を除いた件数/合計/平均/最小/最大)、行ごと・列ごとの合計と総計、割合表示、値で絞り込み・並べ替え・表示件数の上限。定義は設計 (Setting) か、スクリプトの `Show(aggregator[, rowCount])`。`CanCustomize` で利用者が自分用に変えられる (表の右上の「集計のカスタマイズ」ボタン (エラー時も出る) / `ShowCustomDialog()` → Blazor の CrossTabSettingEditor。保存は localStorage「モジュール名.フィールド名」= ListField のカラムカスタマイズと同じ。読み込み時は `ReconcileSetting` で今の設計に合わせ、OK 時は `ValidateSetting` で検査)。チームで共有する集計は設計に書く
- **インターフェース**: `IDisplayName`, `ISearchResultsViewFieldDesign`, `IFillHeightFieldDesign`
- **ファイル**: `Designs/CrossTabFieldDesign.cs`, `Designs/CrossTabSetting.cs`, `Fields/CrossTabField.cs`, `Fields/CrossTabCell.cs`, `Components/CrossTabFieldComponent.razor`。デザイナの設定ダイアログは Extras.Designer `Controls/CrossTabSettingPropertyControl`
- リンク越しの項目の解決 (`CrossTabFieldDesign.ResolveField`) は LinkField / ModuleField / モジュール参照の SelectField をたどる Extras 側の実装 (`LinkTargetModuleName`。本体の解決は internal のため使わない)

#### MarkerListField - 画像マーカー
- **状態**: 実装済み (docs/MarkerListField.md)
- **機能**: 画像上にマーカー(ピン)を配置・操作。クリック/ダブルクリックイベント
- **インターフェース**: `ISearchResultsViewFieldDesign`, `IDataDependentField`, `IFillHeightFieldDesign`
- **ファイル**: `Designs/MarkerListFieldDesign.cs`, `Fields/MarkerListField.cs`, `Components/MarkerListFieldComponent.razor`

#### QrCodeField - QRコード
- **状態**: 実装済み (docs/QrCodeField.md)
- **機能**: 文字列をQRコード画像として表示する表示専用フィールド。参照フィールド(`SourceField`)の値、固定文字列(`Text`)、またはスクリプト(`Field.Text`)で内容を設定。ECCレベル・前景/背景色を指定可能
- **依存**: `QRCoder` (MIT, 純C#・System.Drawing非依存)。C#側でPNGを生成し base64 data URI で `<img>` 表示 (JS不要)
- **インターフェース**: `IDataDependentField` (`SourceField` 変更に自動追従)
- **ファイル**: `Designs/QrCodeFieldDesign.cs`, `Fields/QrCodeField.cs`, `Fields/QrCodeEccLevel.cs`, `Components/QrCodeFieldComponent.razor`

#### ProgressField - 進捗バー
- **状態**: 実装済み (docs/ProgressField.md)
- **機能**: 進捗率をガント風の角丸バーで表示する**表示専用**フィールド。値は別フィールド(`ValueField`)から、色も別フィールド(`ColorField`)または固定色(`BarColor`)から取得。進捗率をバー上に重ねて表示 (`ShowValueLabel` でON/OFF)、文字色は背景色に対する YIQ コントラスト色を自動選択 (Ganttと同じ)。リストに入れて各行の進捗表示に使える
- **インターフェース**: `IDataDependentField` (`ValueField`/`ColorField` の変更に自動追従)
- **ファイル**: `Designs/ProgressFieldDesign.cs`, `Fields/ProgressField.cs`, `Components/ProgressFieldComponent.razor`

### 入力系 (値を持つ / `ValueFieldDesignBase`)

#### RichTextField - リッチテキストエディタ
- **状態**: 実装済み (docs/RichTextField.md)
- **機能**: 書式付きテキストエディタ。太字・色・リンクなどのHTMLフォーマットに対応
- **メンション**: 仕様の正本は docs/RichTextField.md「メンション」(経緯・計測の数値・待ち時間の方針もそちら。CCFD 向けは Extras.Designer FieldDocs/RichTextFieldDesign.md)。本文に `<span class="mention" data-mention-id="Id">@名前</span>` / `data-mention-all` (全員) を埋め込むだけで、アプリの中の記録は無い。通知はメール (段階 4・実装済み 2026-12-04 = 下の「メンションの通知メール」) と、ホストが差し込むメール以外の届け方 (2026-12-14 = 下の「メンションのメール以外の届け方」)。段階 5 (通知のページ) より後は将来の拡張案 = 作ると決めていない (docs/MentionNotification.md の「リリースの方針」。段階 6 = スマートフォン・7 = 外部アプリ・8 = リアルタイムも同じ文書)。候補の設定は 3 つ: `MentionListField` (同じモジュールの全体設定に置いた ListField。**空でなければメンションを使う** = 有効・無効の設定は無い。`RichTextFieldDesign.UsesMention`) / `MentionDisplayNameField` (表示名) / `MentionDisplayNameSubField` (サブ表示名 = 表示名の横に小さく出す・絞り込みにも使う・表示名が空の人はこの値。ログイン ID ではない。Example は Email)。後ろの 2 つは一覧が読むモジュールの項目名で、デザイナの候補は出せない (本体の `ModuleMember` は「別のフィールドが指すモジュール」を表せない = 手入力 + 設計チェック `:5`)。誰が候補になるかは一覧の検索条件と一覧が読むモジュールの権限 (`@` を打っている人の通常の一覧読み) で設計者が決める = **候補を出して本文に埋め込むまでは、メンション専用のサーバーの処理は無い** (ホストの結線なし・デスクトップもそのまま動く。通知メールだけ `MentionApi` が要る)。設計チェック `RichTextFieldDesign:1`〜`:12` (一覧が空でないときだけ。`:8` / `:9` は通知メール。`:11` / `:12` はメール以外の届け方。`:10` = 表示名・サブ表示名・アドレスの項目が値を持つフィールド (`ValueFieldDesignBase` の派生) でない = 画面の `RichTextField.Text` もサーバーの `MailVariableResolver.GetValueText` も項目の `Value` を読む。内容は docs の表。番号は固定)。`ChangeName` は一覧の名前と、一覧が読むモジュールの項目名に追従。スクリプト `MentionedIds` / `MentionsAll` (`Fields/MentionHtml`)。消毒 (`safe-html.js`) は richtext だけ class `mention` と span の `data-mention-id` / `data-mention-all` を残す
- **メンションの候補の読み方** (`RichTextField.GetMentionCandidatesAsync(text)` → `MentionCandidates {HasPeople, Items}`。候補の型 `MentionCandidate {Id, DisplayName, DisplayNameSub}` も含めて internal = 画面とテストだけが使う): 一覧の `ReloadAsync` は呼ばず、一覧からは検索条件 (`ListField.GetSearchCondition()`。行のレイアウトの項目だけ読む指定済み) だけを借りて `Services.ModuleDataService.GetListAsync` で RichTextField が読み、`_mentionPeople` に持つ = 行ごとの Module を作らない・**一覧フィールドの行 (`ListField.Rows`) は空のまま**・読んだ候補は一覧にもほかの RichTextField にも共有しない (共有する形は未着手)。読むのは最初の `@` と、検索条件 (JSON にして比べる) が前回と変わったときだけ。読んでも行が無かった・例外になった条件は `_mentionFailedCondition` に覚え、同じ条件のままなら `@` を打ち直したとき (打った文字が空) にだけ読み直す (Web のホストは通信の失敗が空の結果で返り「該当者なし」と見分けられない)。読んでいる間の問い合わせは同じ読み込みを待つ (`_mentionLoading`)。`ReloadAsync` がしていた判定は自前: 一覧のモジュールを読めない人は問い合わせない (`ModuleDesign.HasUserReadPermission`)・条件に仮 Id があれば読まない。絞り込みは手元の候補に表示名かサブ表示名の部分一致・一覧の並びのまま先頭 10 件 (`MentionCandidateLimit`)・打った文字は 50 文字まで (`MaxMentionTextLength` = JS の `MAX_MENTION_QUERY`)。「全員」は一覧に人がいて、打った文字が表記の先頭と一致するときだけ画面側 (`RichTextFieldComponent.OnMentionQuery`) が足す
  - **★候補が出ない原因で設計チェックに出ないもの**: 一覧をレイアウトに置いた / 一覧の行のレイアウトに表示名の項目を置き忘れた (一覧は行のレイアウトの項目だけ読む。本体の `SetLayoutFilter` が internal で確かめられない) / 一覧の `AllowLoad` が false / 未保存のレコードの仮 Id が条件に入る
  - **画面 (`wwwroot/richtext-interop.js`)**: 行頭か空白の後の `@` / `＠` で `OnMentionQuery` (変換中は判定せず compositionend で)。候補が見えている間だけ ↑↓ Enter Tab Esc を奪う (`setMentionVisible`)。候補の枠は `position: fixed` で、描くたびに `placeMentionPopup` が画面に収める (下に収まらなければ上・どちらも無理なら高さを抑えて枠の中をスクロール)。★枠の mousedown は preventDefault (候補のクリックで編集欄を blur させない)。★マウスで選ぶのは mousemove (mouseenter だと、枠の中が送られて止まっているマウスの下に来た候補に選択が飛ぶ)。★候補を出したままページがスクロールして `@` が動いたら閉じる (`watchMentionScroll`。枠の中のスクロールでは閉じない)。確定は DOM で部品 + `&nbsp;` (undo には載らない)。部品は編集中だけ `contenteditable=false` で、値の HTML からは外す。CSS のクラスは `richtext-mention-popup` / `-item` / `-name` / `-sub`
  - **★テストの罠**: ユーザーのモジュール (`CurrentUserModuleDesignName`) のある設計では、クライアントの `CurrentUserData` が無いと本体 (`AuthorizationControl.CanReadByUser`) が一覧を読ませない → `DbClientServices.CurrentUserData` を入れる。読み込みの失敗の注入は `DbClientServices.ListFailure`
  - **Example**: モジュール `MentionTest` (表 `mention_tests`・サイドバー「メンション」)。全体設定に一覧 `MentionDeptUsers` (一般向けのユーザーモジュール `NormalUser`・`Dept = CurrentUser.Dept`) と `MentionAdminUsers` (`AppUser`・`Role = 管理者`) を置き、`Body` は前者 (通知メール = MailField `MentionMail`・アドレス `Email`)・`RestrictedBody` (PermissionField の読み取り条件「CurrentUser.Role = 管理者」) は後者 (使い分けの理由は docs「一覧が読むモジュール」)。Example の DB (リポジトリの外の SQLite) は `Source/Example/SampleData` の SQL だけで空から作れる: `dotnet run --project Source/Example/SampleData/Setup` (設計に表や列を足したら SQL も直す)。500 人を入れて確かめる: `dotnet run --project Source/Example/SampleData/Setup -- --mention-load` (app_users に営業部 500 人・Id 100001〜100500) → 終わったら `-- --mention-load-remove`。どちらもアプリを止めてから・一緒には指定できない
  - **★ブラウザで動かすとき**: 手元の環境 (`C:\Codeer.LowCode.Blazor.Local` の App.zip と DB) を書き換えない。リポジトリの `Source/Example/Design` を zip にした App.zip と DB のコピーを別フォルダに置き、`dotnet run --project …/Extras.Server --no-launch-profile -- --environment Development --urls http://localhost:5199 --DesignFileDirectory=… --ConnectionStrings:SampleSQLite=… --AuditLog:File:Directory=…` で起動する (デモログインはユーザーを選ぶだけ。監査ログのフォルダも上書きしないと手元に書かれる)。Visual Studio で Example を起動中は出力がロックされるので `dotnet build … --artifacts-path <別フォルダ>` → `dotnet run --no-build --artifacts-path …` (起動中のプロセスは止めない)。★`--artifacts-path` で `dotnet test` はしない (Example のデザインを相対パスで探すテストが落ちる)
  - **テスト**: `Test/Fields/RichTextMentionDbTest` (SQLite・クライアントの Module を直結) + 同じファイルの `RichTextMentionSampleDesignTest` (Example のデザイン) / `Test/Fields/MentionHtmlTest` / `Test/DesignCheck/RichTextFieldDesignCheckTest`。`dotnet test Source/Codeer.LowCode.Blazor.Extras.Test -m:1 --filter "FullyQualifiedName~Mention|FullyQualifiedName~RichTextFieldDesignCheck"`
- **メンションの通知メール (段階 4)**: 仕様の正本は docs/RichTextField.md「メンションの通知メール」(決めた理由は docs/MentionNotification.md)。保存とは別の、メンション用の API (`Mention.Notify`) で送る = 保存が成功した後に画面が呼ぶ。保存そのもの (`ModuleDataIO`・インターセプタ・DB の接続) には何も足さない。設定は RichTextField の `MentionMailField` (同じモジュールの MailField = 文面のひな型。宛先・Cc・Bcc は使わない。この MailField は MailFieldDesign の宛先必須のチェックを免れる = RichTextFieldDesign が公開の `Designs/IMailRecipientSupplierFieldDesign` (`SuppliesMailRecipient(MailField の名前)`) を実装し、MailFieldDesign は同じモジュールのフィールドにそれを問い合わせるだけ。型の名指しはしない = Extras の外のフィールドも実装できる) と `MentionMailAddressField` (一覧が読むモジュールの項目・手入力)。`UsesMentionMail` = `UsesMention` かつ `MentionMailField` が空でない。文面の専用の変数 `{MentionSender}` / `{MentionRecipient}` (名前の定数は `MentionApi` の private。HTML の本文ではエスケープ)
  - **画面 (`Fields/RichTextField`)**: `GetSubmitData` (保存の要求を作るとき) に、増えた人 (今の本文にいて、開いたときの本文にいない Id) と、「全員」が新しく入ったときの宛先 (`_mentionPeople` = 最後に読んだ候補の全員) を控える (`_mentionChange`。保存の要求には何も足さない)。保存が成功したら `Mention.Notify` を出す (`NotifyMention`)。★本体は通常の保存の成功をフィールドに知らせない = 通常の保存は成功の後の読み直し (`InitializeDataAsync`。控えがあり、読み直した本文に増えた Id が入っていれば出す。控えを使うのは、それを取った保存の流れの中の読み直しだけ = `_mentionSubmitFlow` (AsyncLocal。保存が失敗した後・保存せずに `GetSubmitData` だけ呼ばれた後に、別の操作で読み直したときは出さない。★テストで `GetSubmitData` を直接呼ぶと、値がテストの流れに残る = async の関数で包む)。更新の控えはレコードの Id が同じときだけ・控えは読み直しのたびに捨てる)、自動保存は `AcceptChanges` で見分ける (本体 `Module.SubmitAfterAsync` / `SubmitAfterLightweightAsync` で確かめた)。応答は待たない (`MentionNotifying` = テスト用に送信の Task を持つ)・失敗は画面に知らせない。送る先が無い (`ExtrasTransport.CanSend` が偽 = デスクトップのテンプレート) なら出さない
  - **サーバー (Extras.Server `Mention/MentionApi` = IExtrasApiHandler)**: 要求 `MentionNotifyRequest {ModuleName, RecordId, FieldName, Ids, AllIds}` (Extras `Mention/`) はどれも画面が送る値なので確かめる: `FieldApiAuthorization.CheckWriteAsync` (書けない人は拒否) → 通知メールの設定が揃った RichTextField か → 呼んだ人の権限の一覧読みでレコードが読めるか (Id の型に合わない値は読めない扱い) → システムの権限で行を読み、`Ids` は今の本文に入っているものだけ・`AllIds` は今の本文に「全員」があるときだけ使う → 自分 (`context.UserId`) を除く → 上限 `MaxMailsPerRequest` = 500 (宛先を確かめる前の Id の数で切る。超えた分はログ) → 宛先を確かめ (ユーザーのモジュールの行・ログインアカウント契約の有効フラグ・アドレス = 一覧が読むモジュールの `MentionMailAddressField`)、承認フローの通知メールと同じ部品 (`MailTemplateEngine` / `MailVariableResolver` / `MailLinkPathLoader` のシステム読み版) で文面を作り、ここまでが要求の中。**送るのは応答を返した後 (裏)** = `StartSending` (`ExecutionContext.SuppressFlow()` + `Task.Run`・カルチャだけ引き継ぐ・要求ごとに 1 つの処理で 1 通ずつ try/catch でログだけ・要求が重なれば並んで走る)。履歴は `openScope` (ctor の 3 つ目 `Func<string userId, MentionMailScope>?`。要求の ModuleDataIO は応答の後に破棄されるので、ホストが開く) の ModuleDataIO の `CreateSystemAccess().AddAsync` (`MailApi.CreateDispatcher`)。`Mail.HistoryModuleName` が空なら開かない・設定ありで `openScope` が null ならログに 1 回出して履歴なしで送る・開けなくても送る。応答 `MentionNotifyResponse {AcceptedCount}` = 受け付けた数 (送れた数ではない)。監査ログ = 対象 `MentionMail:フィールド名` と `AddCount("MentionMail", 受け付けた数)`。裏の送信を待つ口は `MentionApi.Sending` (internal・テスト用)
  - **★確かめられないもの**: 「新しく増えたか」(要求が届く時点では保存の前の本文が無い)。書ける人が要求を出し直せば、本文にいる人へもう一度送れる。行ごとの書き込み条件も見ない (本体の `AuthorizationControl` が internal。2026-12-06 のレビューで今のままと決めた = 本体に判定の口は足さない。誰に通知が届き得るかを絞る所は、候補の一覧の条件 = 一覧の検索条件と、一覧が読むモジュールの権限。絞れるのは画面で選べる人まで = サーバーは一覧の条件を確かめないので、本文の Id を書き換えれば候補に出ない人も宛先にできる)
  - **★Id は利用者が書き換えられる** = Id の列の型に合わない値 (整数の Id に "abc") では本体が SQL を組む前に変換の例外 (FormatException / OverflowException / InvalidCastException) を出す → `ReadByIdsAsync` が 1 つずつ読み直して合わない値だけ飛ばす
  - **通知しない (割り切り)**: 画面のモジュールを通さない保存 (ジョブ・取込・一括の保存・データを直接保存するスクリプト) / 一覧のセルの中の RichTextField (親の保存で行のモジュールが作り直され、控えが残らない。★自動保存でだけは出る = 行を作り直さず `ListField.AcceptChanges` が行の `AcceptChanges` を呼ぶ。止めていない・揃えるかは未決) / 読み取り権限の無いモジュール (投函専用のフォーム。サーバーが拒否するので、画面も `HasUserReadPermission` で出さない) / ほかのモジュールと一緒に保存された側 (`Submit(ほかのモジュール)`。読み直されない) / 承認フローの新規レコードの申請 (`ApprovalFlowField.SubmitCoreAsync` は読み直さずにレコードのページへ移り、本体がページのモジュールを作り直す。保存済みのレコードの申請は同じ流れの中で読み直すので出る) / 保存の直後に画面を閉じた・通信が切れた / デスクトップのテンプレート
  - **ホストの結線は 1 行** (`ExtrasApiTable` に `new MentionApi(SystemConfig.Instance.Mail, MailSenderTable.Create, userId => { var dataService = new DataService(userId); return new MentionMailScope(dataService.ModuleDataIO, dataService); })`。3 つ目は送信履歴用で、履歴を取らないなら省ける = SemanticSearchApi と同じ形。Example は入れた)。Starter のテンプレート (Cookie・MultiTenant) は未着手 (別リポジトリ)
  - **前の案 (2026-12-03。コミットの履歴に残る)**: 保存のインターセプタ (`MentionNotifier`) + DB の接続の確定の直後に送る形。ホストに `DbAccessor` の派生クラスを書かせることになるのでやめた (docs/MentionNotification.md「送り方を変えた理由」)
  - **テスト**: `Test/Mention/MentionApiDbTest` (SQLite・クライアントの Module の保存 → 画面が出す要求を `ExtrasTransport.Handler` で `ExtrasApi` に直結 → 記録する IMailSender。画面の送信は `await Body(module).MentionNotifying` で待つ。サーバーの裏の送信は `_mentionApi.Sending` で待つ (Handler と `NotifyAsync` が待つ。応答だけ受け取るのは `RespondAsync`・送信インフラを止める栓は `_senderGate`・履歴用の接続は `UseApi(mail, OpenScope)`)。自動保存は本体の軽量 Submit (`Module.SubmitLightweightAsync`。internal なのでリフレクションで呼ぶ = `AutoSaveAsync`)。保存を待っている間の画面の操作は `_duringSave` (保存のインターセプタの中で呼ぶ)) / `Test/DesignCheck/RichTextFieldDesignCheckTest` の「通知メール」。
  - **★別件にした点 (2026-12-06 のレビュー。メンションでは対応しない・今の実装のまま)**: 通知の要求は失敗を画面に知らせないために `HttpService.AddChecker` の受け手を登録したまま応答を待つ (待つのは、サーバーが宛先を確かめてメールを作り終えるまで。送信は待たない)。`HttpService` は受け手をサービスに 1 つの一覧で持つので、通知の要求を待つ間、同じ画面のほかの通信 (保存など) の失敗も受け手に渡り、通知が出ない。原因は共有の `HttpService` の受け手の持ち方 (受け手を使う AI チャット・意味検索の再索引なども同じ) = `Document/HttpServiceエラー受け手TODO.md` に起票済み (案の比較もそちら)。**feature/mention では `HttpService` を変えない**。メンションの側の扱いは docs/MentionNotification.md「別件にした点 (通信のエラーの受け手)」
  - **ブラウザでの通し** (2026-12-04・Example・送信インフラは無い名前に差し替え `--Mail:DefaultInfraName=None` = 実際には送らない): 新規作成・更新 (増えた人だけ)・増えた人のいない保存 (要求なし)・「全員」で、保存 → 読み直し → `/api/extras` の順に要求が出て、サーバーが宛先まで確かめて送信を試みる (サーバーのログと監査ログで確認)。裏で送る形に変えた後も、新規作成の「全員」で通した (応答は受け付けた数・履歴は応答の後に、ホストが開いた接続で書かれた)。未確認 = 実際の送信インフラ・ダイアログでの保存・500 人分を確かめる時間・裏の送信が並んだときの送信インフラの制限・ホストの停止のときの送りかけ
- **メンションのメール以外の届け方 (2026-12-14)**: 仕様の正本は docs/RichTextField.md「メール以外の届け方 (Teams など)」(形と決めた理由・依頼の「決めてほしいこと」の結論は docs/MentionNotification.md「メール以外の届け方を差し込む口」。依頼の元は Connectors.M365 のリポジトリの `Docs/ExtrasNotifierRequest.md` = 末尾に回答を書いた)。**Extras が持つのは届け方を差し込む口だけ** = 外部アプリへ送る処理は Connectors のシリーズが持つ (Connectors.M365 → Extras.Server ← Connectors.Slack。Extras は Connectors を参照しない)。メールはこの口に載せ替えていない。呼ぶのはメンションだけ (型はメンション専用の名前にしていない = 承認フローからも使える)
  - **型 (Extras.Server `Notification/`・public)**: `IPersonalNotifier.SendAsync(PersonalNotification, CancellationToken)` → `PersonalNotifyResult {Status (Sent / Failed / Unknown), Message}`。`PersonalNotification` = Kind (`PersonalNotificationKinds.Mention`)・RecipientAddress・RecipientUserId / DisplayName・SenderUserId / DisplayName・ModuleName・RecordId・FieldName (本文とレコードのほかの値・要求の HttpContext や接続は渡さない)。届け方の側の約束 = 知らない Kind は送らずに `Failed` で返す (種類を増やすときの前提。docs/RichTextField.md「届け方を作る」)
  - **デザイン**: `RichTextFieldDesign.MentionNotifiers` (型 `Designs/MentionNotifiers` = `Items` に `MentionNotifierSetting {Name, AddressField}` のリストを持つ入れ物 + `ICurrentSettingsText`。★リストそのものにしない = デザイナはプロパティの型ごとに登録した編集の画面で編集する (`PropertyTypeManager.AddPropertyControl<MentionNotifiers, MentionNotifiersPropertyControl>`)。MappingColumns / TaskBoardStatuses と同じ形)。`ActiveMentionNotifiers` (internal。`UsesMention` で、名前と宛先の項目が空でないもの。★名前の前後の空白を除いた写しを返す = サーバーが対応表に渡す名前・ログ・監査ログは除いた名前。2026-12-15 のレビューの指摘: 末尾の空白は画面で見えず「対応表に無い名前」になっていた) / `UsesMentionNotification` = `UsesMentionMail` か届け方あり (画面 `RichTextField.CreateMentionChange` が要求を出す条件。要求の中身は変えていない)。設計チェック `:11` (名前が空・同じ名前が 2 つ以上。前後の空白を除いて比べる) / `:12` (宛先の項目が空・一覧が読むモジュールに無い)、値を持つフィールドでないは `:10`。指摘のメンバーは `MentionNotifiers`。`ChangeName` は宛先の項目に追従。★名前がホストの対応表にあるかは設計チェックでは分からない
  - **サーバー (`MentionApi`)**: 4 引数の ctor (多重定義。2 つ・3 つの呼び出しはそのまま) の 4 つ目 `Func<string, IPersonalNotifier?>? createNotifier`。`FindTarget` は共通の条件 + メール (無くてよい) + 届け方 (宛先の項目が一覧の読むモジュールの値を持つフィールドのものだけ) で、どちらも無ければ null。宛先の確かめ (`ReadRecipientsAsync`) はメールと共通で、メールアドレス・届け方の宛先で絞るのはその後 (`BuildMailsAsync` / `BuildNotifierJobs`)。対応表は要求の中で引く (`FindNotifier`。null・例外はログに出してその届け方だけ飛ばす・対応表なしはログに 1 回)。送るのは応答の後 = `SendAsync(job)` がメール (`SendMailsAsync`) と届け方ごとの `SendNotificationsAsync` (それぞれ Task.Run・中は 1 人ずつ・時間の上限なし・`CancellationToken.None`) を並べて待つ。`Sent` 以外・null・例外は LogError (届け方の名前・宛先のユーザー Id・Status・Message)。応答 `MentionNotifyResponse.NotifierAcceptedCount`、監査ログ = 対象 `MentionNotifier:フィールド名` と `AddCount("MentionNotifier:届け方の名前", 人数)` (メールの対象と数は、メールの設定があるときだけ)
  - **デザイナ**: Extras.Designer `Controls/MentionNotifiersPropertyControl` + `ViewModels/MentionNotifiersViewModel` (宛先の項目の候補 = 一覧が読むモジュールの値を持つフィールド。手入力も可。OK のときに `TrimNames` で名前の前後の空白を除く = 入力の途中では除かない)
  - **テスト**: `Test/Mention/MentionApiDbTest.Notifier.cs` (`MentionApiDbTest` の partial。記録する `FakeNotifier`・app_users の `teams` 列・`UseNotifiers` / `AddNotifier` / `UseNotifierOnly`) / `Test/DesignCheck/RichTextFieldDesignCheckTest` の「メール以外の届け方」/ `Test/DesignerControls/MentionNotifiersPropertyControlTest` (STA で画面を読み込む)
  - **未確認**: デザイナの編集の画面を実際に操作すること・ブラウザでの通し (Example のデザインとホストには届け方を入れていない)。実物の Teams は Connectors.M365 の側が自分の Example で確かめた (2026-12-15)
  - **頼んだ側のレビュー (2026-12-15。Connectors.M365 の `Docs/ExtrasNotifierReview.md`。決めたことは docs/MentionNotification.md「頼んだ側のレビュー」)**: 直したのは名前の前後の空白だけ。裏の送信に同時に走る数の上限が無いこと (Teams の 429 の待ちと重なると積み上がる) は今は直さない = 「届け方ごとに 1 列に並べる」を将来の候補として残した。要求の出し直しで何度でも送れることは、メールと同じ受け入れ済みの制限
- **ファイル**: `Designs/RichTextFieldDesign.cs`, `Designs/MentionNotifiers.cs`, `Fields/RichTextField.cs`, `Mention/MentionApiNames.cs` (`MentionNotifyRequest` / `MentionNotifyResponse` も同じフォルダ), `Fields/MentionCandidate.cs` (`MentionCandidates` 同居), `Fields/MentionHtml.cs`, `Data/RichTextFieldData.cs`, `Components/RichTextFieldComponent.razor`, `wwwroot/richtext-interop.js`, `Extras.SeleniumDrivers/RichTextFieldDriver.cs` (メンション = `MentionCandidates` / `Mentions` / `TypeMention` / `PickMention`。型 `RichTextMentionCandidate` / `RichTextMention` 同居)
- **★CSS の上書き**: `.razor.css` (スコープ CSS) が同じプロパティを指定している所は、クラス名だけのセレクタでは勝てない (スコープの属性の分だけ詳細度が高い)。`:root` を前に付けると同じ詳細度になり、後に読まれるデザイナの CSS が勝つ (2026-11-27 ブラウザで確認)。`docs/RichTextField-CSS-Customization.md` は全部の例をこの書き方にした (先頭の「セレクタの書き方」)。共通の `docs/CSS-Customization.md` と、ほかのフィールドの CSS の文書 (Calendar / Gantt / TaskBoard / ColorPicker) はクラス名だけの例のまま = 同じ理由で効かない可能性が高い (未確認・未修正)

#### MarkdownField - Markdown エディタ / ビューア
- **状態**: 実装済み (docs/MarkdownField.md)
- **機能**: Markdown をプレーンテキストのまま DB 列に保存し、閲覧時 (IsViewOnly) は HTML に描画。編集時はツールバー (見出し/太字/斜体/取り消し線/箇条書き/番号付き/チェックリスト/引用/リンク/コード/コードブロック/表) と `PreviewMode` (Tab=タブ切替 / Split=左右並び / None。**編集中だけの設定で、読取専用時は常にプレビュー表示**。表示名は「プレビュー（読取専用時はプレビューで表示）」= 「なし」なのに閲覧で描画されて見える誤読への対策 2026-09-08)。`MaxLength` / `Placeholder` / `ShowToolbar`。必須と最大文字数の検証。**高さの設定は持たない** (0.9.1 で Rows 撤去。JS `attach`/`autoSize` が中身に合わせて伸ばす=最小 6 行。FillAvailable の最終行や行 Height で外から高さが決まっているときは「textarea を 0 にしても .markdown-body が縮まない」で判定して伸ばさず stretch+内部スクロール。RichText と同じ振る舞い)
- **描画**: `Markdown/MarkdownRenderer` (Markdig 0.37.0、AdvancedExtensions + 単独改行を `<br>` + **`DisableHtml` で生 HTML 無効化** = 信頼できないテキストを描く前提) + リンクに target=_blank。表示 CSS は `.markdown-view ::deep`。閲覧・プレビューで共通
- **編集の同期**: textarea はローカル `_text` を oninput で持ち、blur (onchange) / ツールバー操作 / タブ切替で `Field.SetValueAsync` (キー入力ごとに OnDataChanged を起こさない)。外部からの値変更は `Field.OnDataChangedAsync` で `_text` へ戻す。ツールバーは `wwwroot/markdown-interop.js` の `applyAction` が選択範囲を書き換えて全文を返す
- **RichTextField との住み分け**: 書き手が記法を知っている人か AI なら Markdown、記法を知らない利用者なら RichText (HTML 保存)
- **未対応**: 検索条件 (SearchLayout)、一覧セル向けの 1 行表示、画像アップロード
- **スクリプト**: `Value` / `Html` / `PlainText` / `AppendLine(string)`
- **ファイル**: `Designs/MarkdownFieldDesign.cs` (enum `MarkdownPreviewMode` 同居), `Data/MarkdownFieldData.cs`, `Fields/MarkdownField.cs`, `Components/MarkdownFieldComponent.razor(.css)`, `Markdown/MarkdownRenderer.cs`, `wwwroot/markdown-interop.js`

#### TagField - タグ入力
- **状態**: 実装済み (docs/TagField.md。仕様は docs を先に書いて合意してから実装: 2026-10-07。形は 2026-10-08 に素のフィールドへ)
- **形**: タグを付けるモジュールごとにタグ付けモジュール (`TagLinkContractField`、役割 `OwnerId` = IdField / `TagName` = TextField、既定のフィールド名 `Name`)。1 行 = レコードに付いたタグ 1 つ。**タグのマスタは無い**。`TagFieldDesign : FieldDesignBase, IChildRecordsFieldDesign` / `TagField : FieldBase<TagFieldDesign>, ISearchableField, IOwnedRecordsField` (Calendar / Gantt / TaskBoard / MarkerList と同じ形。行は `ModuleCollection` / `OwnedRecordModules`、行のモジュールは `ModuleLayoutType.None`)。設定は `TagModuleName` (タグ付けモジュール) と Placeholder / IsSimpleSearchParameter / SearchMatchDefaultValue / OnDataChanged (値が変わるフィールドの標準のイベント。Calendar などと同じ)。必須の設定は無い (タグは付けなくてもよい分類。要る画面は OnValidateInput で Tags.Count を見る)。結び付きは `GetChildRecordsCondition(modules)` (本体 1.3.44) が契約の役割から組み立てる (`OwnerId.Value = Id.Value`・並び Id・`SelectFields` = Id / OwnerId / タグ名)。契約が無ければ null (本体の口の約束: 結び付きが決まらない = 子レコードを持たない。本体は null かどうかで一覧のパスかを判定する)。`TagField` は契約と結び付きをインスタンスで 1 回解決して持つ (デザイナは設計を書き換えながら使うので、デザイン側には持たない)。JSON にもデザイナにも出ない。本体はこれで検索の EXISTS・`社員.タグ` の解決・一覧の行への同梱・条件のデザインチェックを行う。データは `ListFieldData` (タグ付け行)。レコードの削除でタグ付け行を消すのは `DeleteTogether` (既定 true。従属レコードの宣言の `OwnedRecordsDesign.DeleteTogether`、本体 1.3.55 = 一覧の DeleteTogether と同じ経路で親の削除の前に 1 行ずつ消す。タグ付けモジュールの CanDelete 必須 = 設計チェック `TagFieldDesign:2`)。false なら本体は消さず DDL の外部キー (ON DELETE CASCADE) に任せる (論理削除の親のタグ行を残したいときも false)。従属レコードの宣言 (`IOwnedRecordsFieldDesign.GetOwnedRecords(modules)`、本体 1.3.45) も同じ条件を返す (編集履歴の版に入り、復元で戻る)
- **セットアップ**: `Extras.Designer/Setup/TagSetupService` (Tools › タグのセットアップ / CLI `tag-setup --target <Module>`)。名前は対象から決める (フィールド `Tags`、モジュール `<Module>Tags`、テーブルは snake_case 複数形、列 `owner_id` / `name`、データソースは対象と同じ)。同名のモジュールに契約が無ければ止める。DDL は `TagTableDdl` が 3 列の表を DB ごとに組む (本体の DDL の文字列は直さない): name = 長さ `TagField.MaxTagLength` (200) NOT NULL、SQL Server は `COLLATE Latin1_General_CS_AS_KS_WS`、MySQL は `utf8mb4_bin` で完全一致 (PostgreSQL / SQLite / Oracle は既定で区別する)。owner_id = 対象の Id 列の型 (DB の `RawDbTypeName`。文字列の型は長さが取れないので既定の長さ + 結果に案内。DB に無ければ手入力の Id は文字列、それ以外は整数)。一意 (owner_id, name) と name のインデックス、外部キー (SQLite は列に書く)
- **動き**: チップ入力 (Enter かスペースで確定、打った文字のスペース (半角・全角) で分ける。カンマは区切らずタグの一部。区切りの集合は `TagField.Separators` の 1 か所で、入力欄も JS のキー判定もそれを使う。外へ移ると打ちかけも確定、IME 中は無視、空欄で Backspace は右端を外す)。足し外しは何も書かない (レコードの保存で一緒に)。同一判定は**完全一致** (Ordinal)。タグ名は 200 文字まで (入力欄の maxlength・`Name` の MaxLength・DDL が同じ定数。超えたら足さずにエラー表示。エラーは呼び出しの始めに消し、同じ呼び出しでほかのタグが足せても残す)。候補 (`TagField.GetCandidatesAsync`) = 本体の集計 (`AggregateCondition` + `ValueGroup`・Count・件数の降順 → 名前の昇順・上位 10・`Like` 打った文字。何も打っていなければ `Like` を付けない = よく使われている上位) を 1 回。効くのはタグ付けモジュールの読み取り条件 (親の行の条件は効かない)。`TagInputComponent` はフォーカスで空欄の候補を出す (1 回だけ問い合わせて `_topCandidates` に持つ・待たない)。打った文字は 200 ms 待ってから問い合わせ、後から打った文字の結果だけ使う。サーバーの候補をそのまま出す (付いているタグを除くだけ。手元で絞り直さない。文字が変われば前の候補は捨てる)。問い合わせは文字が変わるごとに 1 回 (区切りで確定したときは `AddAsync` が残りの文字で)。`%` `_` は本体がエスケープするので、呼ぶ側は何もしない (文字のまま一致)
- **読み込み**: 詳細はタグ付け行を 1 回読む (未保存のレコードは読まない)。一覧の行・スクリプトで読んだレコードは、一覧の読み込みに同梱された行を使い、無ければ表示のためには読まない (行ごとの問い合わせは出さない)。書く (`AddTag` / `RemoveTag` / `SetTags` / 復元の `LoadOwnedRecordsAsync`) 前は、読んでいない保存済みのレコードだけ 1 回読む (知らずに足すと同じタグの行が二重になり、保存で一意インデックスのエラー)。`LoadOwnedRecordsAsync` は読んであれば今の行を返す (全件を持つ = `HoldsAllRecords`)。スクリプトの ModuleSearcher は `Select(e => e.Tags)` で同梱させる。未保存のレコード (コピー) に渡された行はタグ名だけ使って新しい行にする (コピー元の行の Id を持たない)。`GetData` はタグ付け行を返す (保存時の意味検索の文章がタグ名を読む)
- **検索**: `ISearchableField` を直接実装。子のパス `Tags.Name.Value` に、いずれか = `In`、すべて = `ContainsAll` (本体 1.3.42、SQL で判定)。値はタグ名なので条件の復元・URL 共有で問い合わせない、後から付いたタグも反映される。親の検索に `LinkFieldNames` で子のタグを置いたとき (`社員.タグ`) の `ContainsAll` は、親の子の行のタグを合わせて判定する (テスト: 会社 → 社員 → タグ。デザインはファイルから読んだときに本体が LinkFieldNames のフィールドを作るので、テストは `TagTestDesigns.Reload` で読み直す)。検索欄は本体 TextField と同じ input-group + 一致の select (`IsSimpleSearchParameter` で隠す)
- **意味検索**: TagFieldDesign が `ISemanticSearchTextSource` (Extras の意味検索の口) を実装してタグ名を「, 」で並べる (意味検索の側は型名で分岐しない)。サーバーの索引付け (保存時・再索引とも) は `GetWithOwnedRecordsAsync` の内部読みで TagField のタグ付け行を従属レコードとして付ける (本体の一覧読みの同梱は子モジュールの閲覧条件で欠けるので使わない)。タグ付けを直接書くと人の文章が作り直されない → 一括でタグを付ける画面も人のレコードを通して保存する (2026-10-06)
- **重なり順**: 候補の dropdown は `z-index 1040`、検索欄 (input-group) では Bootstrap が `.form-control` を `position: relative; z-index` の層にするので `:focus-within` で入力欄ごと前に出す。デザイン側の `GridColumn.AllowOverflow` false (`overflow: clip`) にも切られる → 置く列は はみ出しを許す
- **IME**: `wwwroot/tag-interop.js` が `isComposing` / keyCode 229 の間はキーを送らない (変換を確定する Enter でタグを作らない)。確定後の `input` / `compositionend` で区切りがあれば .NET が分ける。箱の中の mousedown は preventDefault でフォーカスを入力欄に留める (候補のクリックが blur で消えない)
- **スクリプト**: `Tags` / `AddTag` / `RemoveTag` / `SetTags` / `HasTag`、検索欄 `SearchTags` / `SearchMatch` (`TagSearchMatch` を `ExtrasClientInitializer` で登録)。内部用は `[ScriptHide]`
- **一覧のセル**: 編集できるセルではチップ + 入力欄、閲覧ならチップだけ。本体の `td.form-control-style-inline input:focus` の内側リングは、`.razor.css` で同じ `:not` 列を付けた高い詳細度のセレクタで消す (!important は使わない)
- **ファイル**: `Designs/TagFieldDesign.cs` (enum `TagSearchMatch` 同居), `Designs/TagLinkContractFieldDesign.cs`, `Fields/TagField.cs`, `Tag/TagContracts.cs` (契約の取得・タグ名の読み方), `Components/TagFieldComponent.razor` / `TagFieldSearchComponent.razor` / `TagInputComponent.razor(.css)`, `wwwroot/tag-interop.js`, `Extras.Designer/Setup/TagSetupService.cs` (+ `TagSetupWindow`, `SetupCli` の `tag-setup`), `Extras.SeleniumDrivers/TagFieldDriver.cs` (+ `TagFieldSearchDriver`), テスト `Extras.Test/Tag/` (ハーネス `Harness/DbClientServices` = クライアント Module を SQLite の ModuleDataIO に直結・集計も、`TagTestDesigns`) と `Extras.Test/Setup/TagSetupServiceTest`。Example: `TagTest` + `TagTestTags` (tag-setup 生成)、`SampleData/tag_sample.sql`

#### ColorPickerField - カラーピッカー
- **状態**: 実装済み (docs/ColorPickerField.md)
- **機能**: HTML5ネイティブカラーピッカー。色をHEX文字列として保存
- **ファイル**: `Designs/ColorPickerFieldDesign.cs`, `Fields/ColorPickerField.cs`, `Data/ColorPickerFieldData.cs`, `Components/ColorPickerFieldComponent.razor`

### ユーティリティ系 (UIなし / 補助)

#### AIChatField - AI チャット UI
- **状態**: 実装済み (docs/AIChatField.md)。サーバー側に標準 Agent (`RawDataAccessAgent`。会話エンジン `ChatClientAgent` は internal) あり。Example の既定はダミー (`Example/.../Extras.Server/AI/DummyAIChatAgent.cs`)、`RawDataAccess` は AISettings (Azure OpenAI) があるときだけ登録
- **機能**: チャット UI だけを担う。入力 (Ctrl+Enter 常に送信 / Shift+Enter 常に改行 / Enter は `SendOnEnter` 既定 true / IME 対応 / 自動伸長。Placeholder / WelcomeMessage は撤去 = 必要なら画面にラベルを置く。`.aichat-messages` は min-height 16rem で初期表示に高さ)、考え中ドット + 途中経過 + 経過秒、逐次表示、エラー + 再送、停止、新しい会話、返事のコピー。返事は HTML をそのまま描画 (SVG グラフ含む)
- **Agent の選択**: デザインの `Agent` (文字列、空 = 既定) を `AIChatSendRequest.Agent` で送り、`AIChatService` がコンストラクタで受けた対応表 `Func<string, IAIChatAgent?>` で解決 (アプリ側の静的クラス。Example は `AI/AIChatAgentTable.cs` = MailSenderTable と同型、名前ごとに Lazy で 1 つ、`Service` 静的プロパティに AIChatService)。無い名前は error。DI 登録なし。`AIChatService.Start(owner, conv, message, agentName)` (internal)
- **通信**: 既定は共通の API (`AIChat.Send` / `Status` / `Cancel`)。`AIChatField.EndPoint` を設定した専用ルートは `POST {EndPoint}` → 202 `{requestId}` → `GET {EndPoint}/{requestId}` をポーリング (最初の 10 秒は 1 秒、以後 2.5 秒) → `{status, reply, progress, error}`。`DELETE` で中断。やり取りする型は `AIChat/` (AIChatSendRequest / AIChatSendResponse / AIChatStatusResponse / AIChatJobStatus)
- **サーバー** (Extras.Server `AI/Chat/`。フォルダ = 役割: 直下 = 共有の契約と窓口 (`IAIChatAgent` / `AIChatService` / `ChatReplyHtml`)、`ChatClient/` = 内部の会話エンジン (ChatClientAgent とツールセット機構、Chart ツール。すべて internal)、`RawDataAccess/` = 専用 (Agent / Options / ToolSet / DbSchemaReader)、`DesignKnowledge/` = 設計参照ツール (DesignDescriber = DesignData の要約、DesignKnowledgeToolSet = list_modules / describe_module / read_document)。名前空間もフォルダどおり): `IAIChatAgent` / `AIChatService` (旧 AIChatJobStore。プロセス内ジョブ。プロセスに 1 つ。対応表 Func か単一 Agent を受ける。FinishedRetention / MaxRunning は init プロパティ = Options 型は無い) / `ChatReplyHtml` (Markdig で Markdown→HTML、テキストはエスケープ、HTML 素通し + target=_blank) / `ChatClientAgent` (Microsoft.Extensions.AI `IChatClient`。システムプロンプト + internal な `IAIChatToolSet` 群、会話履歴 `ConversationHistory` (鍵 = 所有者+会話ID (所有者空なら会話IDのみ)。切り詰め 3 段: 古いターンのツール呼出/結果を落とす KeepToolResultsForTurns=2 → ターン数 MaxHistoryTurns=20 → 文字数 MaxHistoryCharacters=40000。いずれもターン境界で)、FunctionInvokingChatClient で往復上限、ストリーミング → ReportPartial、Markdown→HTML→ToolSet.PostProcessHtml) / `RawDataAccess/RawDataAccessToolSet` (get_schema = `DbSchemaReader` で DB 種別ごとのカタログ問い合わせ + モジュール定義の業務名、execute_sql = 1 文 SELECT 判定 `Validate` + DbCommand 直叩き (タイムアウト・MaxRows・MaxResultChars) + ログ) / `ChatClient/ChartToolSet` + `SvgChart` (render_chart → `[[chart:N]]` プレースホルダ → 後処理で `<div class="aichat-chart"><svg>`) / `RawDataAccessAgent` (ChatClientAgent を包含して委譲 + 上 2 ツールセット。継承ではない。ChatClientAgent は sealed)
- **公開面**: public は契約 (`IAIChatAgent` / `AIChatAgentRequest` / `AIChatReply` / `AIChatReplyFormat` / `IAIChatProgress`)、窓口 (`AIChatService`。★2026-09-24 AIChatJobStore + Options を 1 型に畳んだ破壊的変更)、標準 Agent (`RawDataAccessAgent` + `RawDataAccessOptions`。意味検索は `semanticSearch: SemanticSearchService?` で受ける。会話の設定 (プロンプト・履歴上限・逐次表示) も RawDataAccessOptions に、ILoggerFactory はコンストラクタ) だけ。`ChatClientAgent` / `ChatClientAgentOptions` / `IAIChatToolSet` / `AIChatToolContext` / `RawDataAccessToolSet` / `ChartToolSet` / `SvgChart` / `ChatReplyHtml` / `ConversationHistory` は internal (テストは IVT)。独自ツールの Agent はアプリが `IAIChatAgent` を直接実装する (ToolSet を公開しない = 実装の詳細)
- **設計と文書**: 業務の意味はデザインにある。`RawDataAccessAgent(clientFactory, dbAccessorFactory, Func<DesignData?>? design, Func<IReadOnlyList<AIChatDocument>>? documents, options)`。design があれば DesignKnowledgeToolSet が付き、モデルは list_modules/describe_module で業務語→表・列・候補値・リンク・スクリプトを確かめる (QueryField の SQL は .sql ファイル＝実行エンジン専用のバッファなので出さない)。設計情報の出し方は Agent で違う (`DesignKnowledgeToolSet` の `showDbNames` / `isVisible`): DB 直版 = DB の名前を出す・読めるデータソース (`DataSourceNames`) のモジュールと表を持たないモジュールだけ (`DataSourceNames` のモジュールが設計に 1 つも無い別名構成では絞らない = `RawDataAccessAgent.HasModuleOf`。get_schema の「無ければ表名で全モジュール」と同じ規則) / 権限考慮版 = DB の名前 (データソース・表・列) と SQL 向けの注意 (論理削除の列・行の閲覧条件) を出さない。さらに `ModuleDataAccessAgent` の `designForFront` (ユーザー Id → `LoadedDesign.ForFrontDesignData` = ブラウザへ返すバイト列を本体の `ToDesignData` で読んだもの) を渡すと、AI に見せる設計そのものを「そのユーザーへ画面用に送るデザイン」にする (何を伏せるかは本体の 1 か所で決まる。1 回の返事の中では最初に取ったものを使い回す。レコードを読む側のツールはサーバーのデザインのまま)。文書 (`AIChatDocument`) の出所はホスト = デザインの `Resources/{DocumentFolder}/*.md` (フォルダは `AIChatFieldDesign.DocumentFolder` → `AIChatSendRequest.DocumentFolder` → `AIChatAgentRequest.DocumentFolder`。空 = 文書なし。読み出しは本体 1.3.32 の `DesignDataFileManager.GetResourceTexts(dir, folder, ".md", ".txt")` (App.zip の Resources/{folder} 直下) を Example / Starter の対応表が呼ぶ)。`IAIChatToolSet.GetInstructions(context)` (依頼ごとに文書が変わるためプロパティから引数付きに)。Example デザインに `Resources/AIChat/データの見方.md`。文書は合計 8000 字以下なら全文をプロンプトに入れる (実 AI 検証: 一覧だけだと read_document を呼ばず「売上」を全件合計した→全文注入で定義どおり完了分のみになった)、超えたら抜粋 200 字 + read_document
- **画面 URL**: `DesignDescriber.PageUrls` がページフレームのサイドバーリンク (Module 一致 → PageFrame/ModuleUrlSegment) から `/{frame}/{segment}` と `/{frame}/{segment}/{Id}` を組む (リンク無しはルートのフレーム、フレーム無しは省略)。list_modules と describe_module に出し、プロンプトで「行を挙げるときは詳細リンクを付ける」。`ChatReplyHtml.AddLinkTargets` は外部 (http(s)://、//) だけ target=_blank、アプリ内相対リンクは同じタブ
- **トークン節約 (2026-09-09)**: get_schema は 2 段 (引数なし = 表名+列数+モジュールの目次 / `tables` 指定 = その表だけ `table(col TYPE [説明], …)` の 1 行)。方言は `RawDataAccessToolSet.GetInstructions` に常時 (`Dialects()` = DataSource 種別のみ・接続なし)。プロンプトで順序を明示: 文書 → describe_module (表と列が出る) → 足りないときだけ get_schema。列情報は全データソース分を 10 分キャッシュ (`LoadSchemaAsync`)。ツール結果は履歴で直近 2 ターン後に落ちる
- **複数データソース**: `RawDataAccessOptions.DataSourceNames` (IList)。get_schema はデータソースごとに `## データソース X` + 方言、execute_sql は `dataSource` 引数 (1 つなら省略可)。設計の業務名は「モジュールの DataSourceName が一致するもの優先、無ければ表名で全モジュール」。意味検索 (search_records) の接続も同じ見方 (`SemanticSearchToolSet.ResolveDataSource`: 一覧にモジュールの DataSourceName があればそれ、無ければ別名 (どのモジュールも名指ししていない名前) のうち同じ DB 種別のもの。2026-09-30 別名構成で対象モジュール無しになる不具合の修正)
- **方針 (ユーザー決定 2026-09-09)**: 権限管理はライブラリで持たず DB 側の設定 / 接続文字列 (AI 用読み取り専用ユーザー・列 GRANT・ビュー) で。基本的にデータは AI に渡してよい (Azure OpenAI は学習不使用・リージョン内)。気にする顧客 (個人情報・契約・業法) には列 GRANT / ビュー / 閉域・ローカルモデルの 3 手段。docs/AIChatField.md「AI に送られるデータ」に記載。除外列オプション等は要望が出てから ★2026-10-02 監査方針確定 (ユーザー): RawDataAccess は「AI 用 DB ユーザー (個人情報を除いた / マスクしたビュー) で範囲を固定 + 監査ログの送信の行 (AIChat.Send) で利用の事実」で監査基準に対応。行単位の閲覧記録が問われるのは個人情報系だけなので範囲から外せば対象が無くなる。SQL 文の監査ログ化・読んだ行の Id は作らない (値が証跡に残る・集計 SQL では行を特定できない)。ILoggerFactory の実行ログは事故調査用。docs/AIChatField.md「監査基準への対応」+ Extras.Designer SpecDocs/AuditLog.md「聞かれたときの答え方」(CCFD 向け)
- **DB の負荷の上限 (2026-10-06)**: `RawDataAccessOptions` の `CommandTimeoutSeconds` (既定 30) / `MaxQuerySecondsPerReply` (既定 0 = 無効。予算は `QueryTimeBudget` を `AIChatToolContext.Items` に) / `MaxConcurrentQueries` (既定 0 = 無効。`QueryGate` = データソース名+上限ごとの static SemaphoreSlim) / `CancelQueryAtRowLimit` (既定 true。MaxRows 超で `command.Cancel()`、後始末の例外は打ち切り時だけ握る) / `LargeTableRows` (既定 100000。`DbSchemaReader.ReadTableStatsAsync` = カタログの行数と索引の先頭列。読めなければ空。プロンプトに大きい表を最大 30 件・目次と表指定に行数)。0 / false で無効。待たせる・断る種類 (予算・同時実行) は既定で無効 (バージョンを上げただけのアプリの動きを変えない)。SQL の書き換え (LIMIT 被せ) と EXPLAIN はしない。ホストは appsettings `AIChat:RawDataAccess` を束縛して渡す。詳細は docs/AIChatField.md「DB の負荷を抑える」
- **ModuleDataAccessAgent (0.18.0・2026-10-02)**: 権限の効く Agent。`AI/Chat/ModuleDataAccess/` = `ModuleDataAccessAgent(clientFactory, Func<string userId, Task<ModuleDataAccessScope>> openScope, Func<DesignData?> design, documents, ModuleDataAccessOptions, ILoggerFactory?)` + internal `ModuleDataAccessToolSet` (find_records / aggregate_records / cross_tab。filters は項目の比較か all / any のグループ (入れ子)・not = MultiMatchCondition の木) + `ModuleDataConverter` (AI の条件 → SearchCondition / AggregateCondition、ModuleData → 行 JSON、集計の鍵 → `{ value, text }`)。行は実行ユーザーの `ModuleDataIO.GetListAsync` で読む (UserRead / DataRead / PermissionField / 論理削除が画面と同じに効く)。ユーザー Id = `AIChatAgentRequest.UserName` (ownerKey)。スコープはツール呼び出しごとに開閉 (ホストは `new DataService(userId)` を包む)。**集計は本体の集計 API** (2026-10-06 差し替え): aggregate_records = `AggregateCondition` (ValueGroup / DateGroup (year〜hour・FiscalYearStartMonth)・AggregateMeasure (count / countDistinct / sum / avg / min / max)・Having・Sort・LimitCount = MaxGroups) → `ModuleDataIO.AggregateAsync`、cross_tab = `CrossTabBuilder.BuildAsync(condition, rows.Length, ModuleDataIO.AggregateAsync, withTotals, MaxCrossTabCells)`。読めない項目の集計は本体が拒否 (accessDenied)。並び未指定はグループの昇順 (cross_tab は行の項目だけ)。メモリ集計 (MaxAggregateRows) は廃止。**負荷の上限 (同日)**: 読み取り 4 ツール (find_records / get_record / aggregate_records / cross_tab) は `ReadAsync` の外枠を通る = `QueryTimeBudget` (MaxQuerySecondsPerReply) → `QueryGate` (MaxConcurrentQueries・鍵はモジュールの DataSourceName・RawDataAccess と共有) → `ModuleDataAccessScope.DbAccessor.CommandTimeoutSeconds` (CommandTimeoutSeconds。**core 1.3.41 の `IDbAccessor.CommandTimeoutSeconds` (既定実装 0/無視) + DbAccess 0.2.0 の DbAccessor 実装**。ホストは Scope に `ds.DbAccess` を渡す) → 時間切れ/拒否を AI 向けエラーに。既定は全部 0 (無効)。`get_record` = Id 1 件 + 子一覧 (ListField / ModuleField。子の項目はその一覧レイアウトの項目 = 本体の `SetLayoutFilter`。孫は読まない)。★罠: リンクの表示名は本体が `LinkFieldData.DisplayText` を埋めない = リンク越しフィールド ("Customer.Name" を名前に持つ列) を一緒に読んで表示名にする (`DisplayTextPath`)。無い設計では値だけ。SQLite の TEXT 日付列は DateOnly→ToString() (カルチャ依存) で文字列比較になる (core の仕様。テストは DATE 型)。読んだ行の監査ログは未対応 (SuppressFlow のためジョブに AuditContext は無い)。テスト `Test/AI/ModuleDataAccessToolSetDbTest` (SQLite 18 本 + 実 AI 1 本 Explicit)
- **意味検索を権限つきで (2026-10-06)**: core 1.3.41 の `FieldSqlMatchCondition` (抽象・FieldName) + `ISqlMatchConditionFieldDesign` (CreateWhere / CreateOrderBy) + `SqlConditionContext` (DataSourceType / Column / AddParameter) = フィールド型が自分への条件の SQL を作る口。本体は一覧検索の SQL に断片を入れ、モジュールの閲覧権限・DataRead・論理削除を外側で掛け、対象フィールドの読み取り権限 (PermissionField) を見る。メモリ評価 (IsMatch) は例外・設計の条件に置くと設計チェック `MatchConditionsExtensions:2`。Extras 0.18.0 の `SemanticMatchCondition` (Vector / MaxDistance) を `SemanticSearchFieldDesign` が実装 (pgvector `<=>` / SQL Server 2025 `VECTOR_DISTANCE`。並びは SortConditions に "Search.Value")。ベクトルは呼び出し側が作るか、Text だけ入れてサーバーの前処理に作らせる (下記)。ベクトルは SQL にパラメータで渡す (`CAST(@p AS VECTOR(n))` / `@p::vector`。リテラルだと検索ごとに SQL 文が変わりプランを毎回作り直す)。`ModuleDataAccessAgent(..., semanticSearch:)` で `search_records` (find_records と同じ行の形・近い順・score なし)。**画面の検索欄 (同日)**: 検索レイアウトに置くと `SemanticSearchSearchComponent` (文章の入力欄)。`SemanticSearchField : ISearchableField` が `FieldMatchCondition{ SemanticMatchCondition{ Text, MaxDistance = SearchMaxDistance } }` を作り、サーバーの `SemanticSearchService.Interceptor` (0.22 で ConditionInterceptor から改名・旧名は Obsolete の別名。core 1.3.41 の `IModuleDataIOInterceptor.PrepareConditionAsync`。ホストの CustomizedModuleDataIO で AddInterceptor) が Text → Vector (権限の判定の後に呼ばれる = 拒否される要求では埋め込み API を呼ばない)。並びは一覧の SortConditions に "Search.Value" を入れる (条件が無いと本体が飛ばす)。サーバーで並びを差し込むことはしない。`SearchMaxDistance` が空で、その検索レイアウトを使う一覧 (ページの一覧・SearchField の結果・LinkField の検索ダイアログ) の並びに無いと文章が効かないので設計チェック `SemanticSearchFieldDesign:3`。実 pgvector (Azure PG の Selenium 用 DB) と Azure SQL (VECTOR 型) で生 SQL 版と同じ行・同じ順、距離の上限つきの一覧と集計が同じ行を数えることを確認 (`SemanticSearchVectorDbTest`)
- **権限の考え方**: RawDataAccess は DB を生で読む。見える範囲 = `RawDataAccessOptions.DataSourceNames` の接続 (AI 用の読み取り専用 DB ユーザーを GRANT で絞る) で決める。ログインユーザーごとの行制限は効かないので、置くページの UserReadCondition で使える人を絞る。SELECT 判定は補助
- **IChatClient の作り方**: Azure OpenAI は Extras.Server `AI/AzureOpenAIClients.cs` (`ChatClientFactory(AISettings)`。埋め込みはここではなく IEmbeddingProvider へ (2026-09-24)。設定が欠けていれば null。AzureOpenAIClient は 1 つを使い回し・ApiKeyCredential) が提供 (2026-09-23。それまでは Example/Starter の AIChatAgentTable.CreateAzureOpenAI がホスト側で作っていた)。Agent / AITextAnalyzeService / SemanticSearchService 自体は Microsoft.Extensions.AI の抽象しか受け取らないので、別プロバイダはホストが同じ型を作って渡す
- **結線**: [共通の API](#共通の-api-extrastransport--extrasapi) の `AIChatApi(AIChatService)` (テンプレは ExtrasApiTable に `AIChatAgentTable.Service`)。デスクトップは `AIChatField.SendCoreAsync` フック。専用ルートは `AIChatField.EndPoint` (互換)。Example の appsettings `AIChat:RawDataAccessDataSource` (既定 SampleSQLite、`SystemConfig.AIChat`)。**テスト環境**: gitignore 済 `appsettings.AIChatTest.json` (キー入り) + プロファイル「Extras.Server (AIChatTest)」https://localhost:7469
- **会話の保持 (0.11.0)**: 会話は `AIChatConversation` (発言・会話 ID・ポーリング) として `AIChatConversationStore` (DI スコープの `Services` に ConditionalWeakTable で紐づく = ホスト登録なしでスコープと同じ寿命。鍵 `{Module}:{Field}`。静的なのは弱参照の索引だけ。★これが正式な形。Extras クライアントはホストに DI 登録を求めない = 登録必須化は既存ホストを壊す破壊的変更なのでやらない) に置き、`AIChatField` は表示だけの薄い層 (Changed/ReplyReceived の委譲、コンポーネント Dispose で `DetachAsync`)。ポーリングは会話側で続くので離脱中に返事が届く。sessionStorage は使わない (リロードで消えるのは意図)。`KeepConversation=false` なら保管庫に置かず離脱で中断。送信時の写し (`AIChatSendRequest.Transcript`: テキストのみ・直近 6 往復・4000 字) はサーバー履歴が消えたときの文脈復元用で、`ChatClientAgent` は履歴が無いときだけ `ConversationHistory.Seed`
- **複数インスタンス**: ジョブと会話履歴はプロセス内 → セッション固定 (ARR アフィニティ) 前提。必要になれば DB テーブルの共有ストアに差し替える (本体の一時ファイル表方式)
- **ローカライズ**: 画面に出る文言 (進捗・未登録エラー・グラフの「データなし」) は Extras.Server の `Properties/Resources(.ja-JP).resx`。AIChatService / SemanticSearchService が Start 時のカルチャをバックグラウンドへ引き継ぐ。モデル向けのプロンプトとツール説明は日本語の定数 (ローカライズ対象外)。リクエストのカルチャはホストの `AddLowCodeLocalization()` (Extras.Server `Web/LocalizationExtensions`。Accept-Language で ja-JP / 中立) + `UseRequestLocalization()` で決まる
- **テスト**: `Test/AI/` (AIChatServiceTest = ジョブ + 対応表の振り分け / ChatClientAgent は台本つき `FakeChatClient` / RawDataAccessToolSet は SQLite 実 DB / SvgChart)
- **インターフェース**: `IFillHeightFieldDesign` (Height=0 で親の高さに合わせる)
- **ファイル**: `Designs/AIChatFieldDesign.cs`, `Fields/AIChatField.cs`, `Components/AIChatFieldComponent.razor(.css)`, `wwwroot/aichat-interop.js`, `AIChat/*.cs`
- **意味検索 (0.14.0)**: コンストラクタ末尾の `Func<IEmbeddingProvider>? embeddingProvider` を渡し、design に SemanticSearchField (3 列あり・PostgreSQL / SQL Server) のモジュールがあれば `SemanticSearch/SemanticSearchToolSet` (internal) が付き `search_records(moduleName, query, top)` が使える (下の SemanticSearchField 参照)

#### SemanticSearchField - 意味検索 (AI / RAG)
- **状態**: 実装済み (docs/SemanticSearchField.md, Extras.Designer FieldDocs/SemanticSearchFieldDesign.md)。Example にはホスト側の結線だけ (`AI/SemanticSearchIndex.cs` = SemanticSearchService の静的な持ち物 (`Service`。プロバイダは Lazy で EmbeddingProviderTable から) + `AI/EmbeddingProviderTable.cs` / CustomizedModuleDataIO / AIChatAgentTable)。再索引 API は [共通の API](#共通の-api-extrastransport--extrasapi) の `SemanticSearchApi`。Example のデータは SQLite なので意味検索できるモジュールは置いていない (`Inquiry` は通常モジュール)
- **形**: 書き込み専用列 2 本 (`DbColumnText` 文章 / `DbColumnVector` = `[0.1,-0.2,…]` JSON 配列テキスト) + DB のベクトル型列 `DbColumnVectorSearch` (PG は `search_vector::vector` の生成列、SQL Server 2025 は VECTOR 型列にテキストから暗黙変換で書けるので `DbColumnVector` と同名)。3 列すべて必須 (`HasColumns`)。UI なし (PasswordHashField と同型。`FieldDesignBase` 直下)。本体 (core) は触らない
- **★検索は DB 側だけ (2026-09-23 決定)**: サーバーでの全行メモリ比較 (コサイン類似度) は廃止。`SemanticSearchIndexReader.SearchAsync` (`BuildSearchSql`: PG `<=>`+limit / SQL Server `VECTOR_DISTANCE('cosine')`+top、`semantic_score` = 1-距離、論理削除は `cast(col as integer)=0`) のみ。`SemanticSearchVector.SupportsDbSearch(type)` = PostgreSQL / SQLServer。それ以外の DB のモジュールは `SemanticSearchToolSet.SearchableModules` (データソース定義の種別で判定・接続しない) から外れ、AI への説明にも出ない。DB 検索の失敗は AI にエラーとして返す (フォールバック無し)。`SemanticSearchVector` (Extras 本体・internal) が保存形式 (Encode) と DB の書き方 (SupportsDbSearch / FromText / Literal / CosineDistance) を 1 か所で持つ (生 SQL の search_records・{embed:} と、SemanticSearchFieldDesign の権限つき検索の両方が使う。2026-10-06 に方言の重複を解消)
- **execute_sql の `{embed:…}`**: `RawDataAccessToolSet.SqlPreprocessor` (Func<ds, sql, ct, Task<sql>>) を RawDataAccessAgent が `SemanticSearchToolSet.ExpandEmbeddingsAsync` に結線。SELECT 判定より前に置換 (数値リテラルだけになる)。非対応 DS は例外→AI にエラー。ログは展開前の SQL。AI への説明は GetInstructions が意味検索できるモジュールごとに表・ベクトル列・方言ヒント (`DialectHint`) を列挙
- **文章**: `SemanticSearch/SemanticSearchText.Build` (Extras。作るのはサーバーだけ) が「表示名: 値」を LF 区切りで 1 行ずつ。`SourceFields` 空 = `DefaultSourceFields` (DB 列ある入力フィールド全部。Id / 論理削除 / 楽観ロック / Password / 作成更新記録 / 自身は除く)。候補値は表示名、リンクは DisplayText、日付 ISO、RichText はタグ除去。`MaxTextLength` 既定 8000
- **添付の中身の索引 (0.22.0)**: `SourceFields` に名前を書いた FileField だけ (既定の対象には入らない)。文章を作るのは Server の `SemanticSearchService.BuildTextAsync` 1 か所 (Interceptor と Reindex が呼ぶ。添付を読んで `SemanticSearchText.Build(..., attachmentTexts)` に渡す)。ストレージの添付は `FileStorages` (Func・既定 null = ファイル名だけ) があるときだけ、DB 列格納モードは行の Content。取り出しは `FileManagement/FileTextExtractors` (拡張子 → `IFileTextExtractor`。IEmbeddingProvider / IMailSender / IFileStorage と同じインターフェイス + 対応表の形。`Add` は実装の拡張子を全部登録し後勝ち・`Remove` は拡張子 1 つ・`Find` で引く。既定の実装は `FileManagement/TextExtractors/` に 1 クラスずつ: Pdf=PdfPig / Word・PowerPoint=Open XML SDK / Excel=ClosedXML キャッシュ値 / PlainText (BOM → UTF-8 厳密 → Shift_JIS) / Html タグ除去)。拡張子で先に判定して対応表に無ければ開かない。例外は警告ログで保存は止めない。1 件 `MaxFileTextLength` (既定 100000・0 = 無制限) で切る。テスト: `AI/FileTextExtractorsTest` / `SemanticSearchAttachmentDbTest`
- **★索引はサーバーが保存した行から作る (2026-10-12 ユーザー決定「仕様をシンプルに」・2026-10-13 13 回目で「変更したレコード」規則に置換)**: `SemanticSearchService.Interceptor` (`SemanticSearchInterceptor`。旧 ConditionInterceptor は Obsolete の別名) の `SubmitAsync`。★作り直す行の決め方は送信の形を読まず、本体 core 1.3.50 の `SubmitContext.ChangedRecords` (インターセプタの SubmitAsync の引数 context。この保存で変更したレコード = 本体の書き込み合流点で記録。追加は採番後の Id・内部書き込みも含む・DB 採番の一括 INSERT は含まない) で決める。規則 2 つ: (1) Add / Undelete の行は全部、Update の行は SourceFields の項目を書いたフィールドだけ。`IsBulkInsert` の行 (一括 INSERT の手入力 Id) は除く = 取込は Id の付け方によらず索引を付けない (14 回目。2026-10-15 に文章も付けないに変更) (2) SourceFields の従属宣言 (`IOwnedRecordsFieldDesign.GetOwnedRecords` の子モジュール = タグ付け行) のモジュールの行を Add/Update/Delete/Undelete したら、その親の行 (17 回目: `IsBulkInsert` の行は (1) と同じく除く = タグ付けモジュールの一括取込の親は Reindex) (★14 回目: 親は宣言の束縛 (条件の FieldVariableMatchCondition: 子の項目 = 親の項目) から子の行の値で引く。親の項目が Id ならそのまま・違えば親を検索。消す子 (送信の Delete。一覧の完全洗い替えで消える行も本体が先に Delete に直す) と更新する子 (送信の Update。16 回目: 付け替え前の親も作り直す) は next() の前に読んで親を控える。送信の主レコードで決めていた 13 回目の形は一覧の中の行 (入れ子) のタグだけ変えた保存を取りこぼしていた)。経緯: 6〜12 回目は送信の形 (Add/Update に索引データが無い行・対象フィールドを送った更新・仮 Id の付与と TemporaryIdMap・`@replace:` の解析・ExtendedData…) を読み解いていて、形が増えるたびに分岐が増え収束しなかった (13 回目で編集履歴の復活 = Add/Update 空の送信、索引データだけの更新 を取りこぼし) → 事実 (何が書かれたか) で決める形に置換。保存の前に送信の全行からこのフィールドのデータを捨てる (索引の列はサーバーだけが書く)。`next()` の後に `io.CreateSystemAccess()` の `GetWithOwnedRecordsAsync` で読み直し (従属レコードは SourceFields にある宣言だけ・論理削除した行は読めない = 索引しない)、フィールドごとにまとめて埋め込み (`EmbedForSaveAsync`。失敗は警告ログ + 文章だけ)、同じ口の `WriteWithoutSideEffectsAsync` (書き込み専用列だけの UPDATE = 更新日時・版・ExecuteSql・ホストの override を通らない) で書く。索引列の書き込み失敗は保存の失敗。★一括 INSERT の行には索引を付けない (2026-10-15 ユーザー決定。文章も付けない = ホストの `BulkAddAsync` の結線は不要。取込の後は `ReindexMissing()` = 行から文章を作り (リンク先の表示名も入る) 埋め込む。説明は「保存すればその行の索引ができる。一括取込と穴埋めは ReindexMissing()、全部作り直すのは Reindex()」の 2 文)。★インターセプタで next() の前に文章を入れる案は却下 = フィールドの書き込み権限チェックの前に索引データが入り、このフィールドに PermissionField の書き込み条件 (再索引を絞る推奨構成) を付けた人の追加が拒否される。クライアント (`Fields/SemanticSearchField`) は `IsModified = false`・`GetSubmitData` 空 = 何も送らない (`Text` プロパティ・`IDataDependentField`・設計チェック `:2` は削除)。ホスト結線は `AddInterceptor(Service.Interceptor)` (★他のインターセプタより後 = 最後に登録 = 一番内側。理由は「索引列の書き込み失敗 (= 保存の失敗) が外側の監査ログ・編集履歴の next() を通って上がる」こと。17 回目で訂正: ChangedRecords は SubmitAsync の入口で消して保存中ずっと積むので、順序を入れ替えても復活の行は拾える (外側に置けば拾える範囲はむしろ広い)。内側なので外側が next() の後に書いた行には付かない。★18 回目: 索引付けの失敗は例外で投げず結果の ExceptionMessage で返す (`SubmitAsync` の自分の処理 (保存前の親の控え・保存後の索引付け) を try で包み `Fail` へ。next() の中は包まない。権限拒否だけ型のまま上げる)。例外のままだと本体が最外で ExceptionMessage にして HTTP 200 で返すので、外側の監査ログ (`AuditContext.RecordSubmitAsync`。権限拒否しか catch していなかった) には保存が巻き戻ったのに Success で残っていた。併せて `RecordSubmitAsync` も権限拒否以外の例外を Fail にして投げ直す (今後の内側インターセプタにも効く)。保存の前の読みは送信の Id のまま (Id 手打ち変更の行は読めずに飛ぶ = 子の Id 手打ち変更と親の付け替えを同じ保存でやると旧親は作り直さない割り切り。Extras で `@replace:` を解析しない)。親の束縛は宣言の FieldVariable 条件すべて (AND)) だけ (Obsolete の `ApplyAsync(data, bool)` は何もしない。Interceptor 未登録なら警告ログを 1 回出すだけ。docs に「0.21 以前からの移行」節。14 回目)。再索引は `ModuleDataIO.CreateSystemAccess()` の GetListAsync (Id だけ) + 1 行ずつ `ReadForIndexAsync` + WriteWithoutSideEffectsAsync。文章の列は全文・`MaxTextLength` は埋め込みに渡す長さだけ (13 回目。キーワード検索は全文に当たる・添付の中身の構想と同じ線)
- **サーバー** (Extras.Server `AI/SemanticSearch/`): ★2026-09-24 ホスト向け公開型は `SemanticSearchService` 1 つ (旧 SemanticSearchIndexer + SemanticSearchReindexJobStore + Options を畳んだ。ctor `(Func<IEmbeddingProvider?> embeddingProvider, Func<DesignData> design, ILoggerFactory?)`、init プロパティ FinishedRetention / MaxRunning / ReindexPageSize / SaveEmbeddingTimeout。`SemanticSearchReindexScope` だけ別型で残る。ユーザー指示「AIChat も破壊的変更でいい・両方やって」)。一括 INSERT 用の `ApplyAsync(datas)` は 2026-10-15 に削除 (未公開。一括の行は索引の列が空のまま・取込後に ReindexMissing。bool 付き旧形式は Obsolete で何もしない)。再索引の入口は `FieldApiAuthorization.CheckWriteAsync` (core 1.3.50 の `ModuleDataIO.AuthorizationChecker.CheckFieldUserWriteAsync` = UserWriteCondition + フィールドの書き込み権限。10 回目: 読める人全員が全行の埋め込みを起こせていた。12 回目: UserWriteCondition も PermissionField も無い既定ではアプリに入れる全員が起こせるので docs は「絞るならこのフィールドに PermissionField の書き込み条件」と案内)。索引列の書き込み失敗は保存の失敗 (11 回目: best-effort にしたら実 PG で保存が黙って消えた = PG はトランザクション内の 1 文の失敗で以後が全部失敗し COMMIT が ROLLBACK になる。握れるのは埋め込みの失敗だけ)。送信に載ったこのフィールドのデータは保存の前に捨てる (索引の列はサーバーだけが書く)。再索引の合流は同じ種類のときだけ (欠損だけが走る間の全行は `SemanticSearch_ReindexMissingRunning`)。`LoggerFactory` プロパティ (ホストは Program.cs で app.Services から設定。静的に作るので ctor では渡せない)。IndexReader の表名はスキーマ付きを . で分けて引用。保存時の埋め込みは `SaveEmbeddingTimeout` (既定 15 秒) で打ち切り、タイムアウト・プロバイダの中断例外も「文章だけ保存 + 警告」(8 回目レビュー: 以前は中断例外を投げ直して保存が失敗していた)。保存時の索引付けは `Interceptor` (上記)。埋め込み失敗 / 未設定は Vector null + 警告ログ。索引付けは DB を選ばない。★16 回目: `ReadForIndexAsync` はリンク・モジュール連携 SelectField の表示名を `FillLinkDisplayTextsAsync` で埋める (内部読み `GetWithOwnedRecordsAsync` は DisplayText を埋めない = 0.20 のクライアント生成では入っていた得意先名が 0.22 の保存時索引・再索引で抜けていた。画面の LinkField と同じくリンク先を ValueVariable = 値で引く。権限は通さない)。internal `ReindexAsync(moduleDataIO, db, moduleName, missingOnly, progress, pageSize, ct)` = `moduleDataIO.CreateSystemAccess()` (メソッドの先頭で 1 回作る) の `GetListAsync` (権限を通さない内部読み = 誰が起こしても同じ文章。8 回目レビュー) でページ読み→ページ分の文章を **1 回でまとめて埋め込み**→同じ口の `WriteWithoutSideEffectsAsync` (書き込み専用列だけ。false = 消えた行は飛ばす。論理削除行は出ない。埋め込み失敗は例外)。missingOnly は `SemanticSearchIndexReader.ReadIndexedIdsAsync` (ベクトル列 not null の Id を生 SELECT) で索引済みを飛ばす。★2026-10-15: missingOnly はベクトルの無い行の文章をそのまま埋め込む (行を読み直さない・リンクを引き直さない = 保存時の埋め込み失敗の穴埋めが速い)。文章の無い行 (一括取込) だけ行から作る。`ReadUnembeddedIdsAsync` (先にベクトル無し・文章ありの Id を DB の値の型のまま控える) + `ReadUnembeddedTextsAsync` (ページごとに書く直前にその Id で文章を IN で読む = 全行の文章をメモリに持たない・再索引中に保存されてベクトルが付いた行は行から作る)。ベクトルのあるフィールドは触らない。プロバイダ無しなら文章のある行には何もしない。全行の Reindex は今までどおり行から作り直す。`SemanticSearchIndexReader` = 書き込み専用列を IDbAccessor の生 SELECT で読む (LoginAccountStore と同じ割り切り)
- **★再索引はフィールドのスクリプト (2026-09-24 ユーザー決定「ボタンのモードよりフィールドのスクリプト。権限制御もできる」)**: `Fields/SemanticSearchField` に `Reindex()` / `ReindexMissing()` / `CancelReindex()` と `IsReindexing` / `ReindexProcessed` / `ReindexTotal` / `ReindexError`、デザインに `OnReindexCompleted` (ScriptEvent・引数なし・CheckFieldFunctionExistence)。クライアントは AIChatField と同じ形: 共通の API の Reindex / Status / Cancel (専用ルートは静的 `EndPoint` = 互換) + ホストフック `ReindexCoreAsync`、開始→requestId→Status ポーリング (1 秒→2.5 秒・最大 2 時間)→`Module.ExecuteScriptAsync(OnReindexCompleted)`。DTO は `SemanticSearch/SemanticSearchReindex{Request,Response,StatusResponse}` (Status は AIChatJobStatus の値を共用)。サーバーは `SemanticSearchService` の `StartReindexAsync(owner, request, authorizeWith, openScope)` / `GetReindexStatus` / `CancelReindex` (AIChatService と同形。= FieldApiAuthorization で入口検査→Task.Run。同じモジュールの走行中ジョブには合流 (Watchers)。`SemanticSearchReindexScope(ModuleDataIO, IDbAccessor, owner)` = バックグラウンド用に host が開く実行ユーザーの ModuleDataIO+DB。Example は `DataService(string userId)` で HttpContext 無しでもユーザー固定)。ホスト結線 = ExtrasApiTable の `SemanticSearchApi(SemanticSearchTable.Service, userId => new SemanticSearchReindexScope(...))` (Example は `SemanticSearchIndex.Service`)。テスト = `Test/AI/SemanticSearchReindexTest` (SQLite・まとめ埋め込みの回数 / missingOnly / 進捗 / 合流と中断 / 入口検査)
- **★埋め込みは IEmbeddingProvider (2026-09-24 ユーザー決定「メールみたいに切り替えたい・固定ライブラリに引っ張られるな」)**: Extras.Server `AI/Embedding/` に `IEmbeddingProvider { ModelId; Dimensions; EmbedAsync(texts) }` と、プロバイダ別の設定+実装 `AzureOpenAIEmbeddingSettings/Provider` (Azure SDK) / `EmbeddingGeneratorProvider` (M.E.AI IEmbeddingGenerator のアダプタ)。★OpenAI / Ollama の実装は書いたが実 API 未検証のためユーザー指示で削除 (2026-09-24「一旦 AzureOpenAI だけでいい」)。必要になれば OpenAIEmbeddingCalls を共有して OpenAI、HttpClient で /api/embed を叩いて Ollama を足す。OpenAI 系は `OpenAIEmbeddingCalls` で 2048 件ずつ・Index で対応づけ・Dimensions>0 なら縮小指定。SemanticSearchService は `Func<IEmbeddingProvider?>` を取り (RawDataAccessAgent はプロバイダを直接受けず `SemanticSearchService` を受けて `GetProvider` を SemanticSearchToolSet に渡す。null なら search_records は出ない)、Dimensions 申告と返ったベクトル長の不一致は例外 (`CheckDimensions`)。ホストは対応表 (Starter は `SemanticSearchTable.CreateEmbeddingProvider`、Example は `EmbeddingProviderTable`。メールの MailSenderTable と同形) を appsettings の `SemanticSearch.EmbeddingProvider` の呼び名で引く (Example: SystemConfig.SemanticSearch / AzureOpenAIEmbedding セクション。AISettings と同じく appsettings.Development.json 側)。`AISettings.EmbeddingModel` と `AzureOpenAIClients.EmbeddingGeneratorFactory` は削除。テスト = `Test/AI/EmbeddingProviderTest` (設定必須・アダプタ) + `AzureOpenAIEmbeddingProviderRealTest` ([Explicit]・次元縮小 256 も確認)。FakeEmbeddingGenerator → `FakeEmbeddingProvider`
- **キーワード検索 (0.21.0・2026-10-11 ユーザー決定「全文検索フィールドは作らない。原文を持っているのだからオプションで LIKE」)**: `SemanticMatchCondition.Keywords` (空白区切り) = 文章の列 (DbColumnText) への語ごとの `like @p escape @e` の AND (`SemanticSearchFieldDesign.CreateWhere`。ベクトルと両方あれば AND・キーワードだけなら `CreateOrderBy` は null)。語の切り方は `SemanticSearch/SemanticSearchKeywords` (internal)、語ごとの LIKE は本体の `SqlConditionContext.Like` (core 1.3.49。パターンとエスケープ文字をパラメータで渡す・SQL Server は `[` も文字扱い = 本体の Like と同じ規則)。デザイン `KeywordSearch` (bool。★2026-10-12 一度 enum `SearchBoxes` (KeywordOnly = 文章の列だけの構成) にしたが「ややこしすぎる」で bool に戻し、列は常に 3 つ必須) = 検索レイアウトにキーワード欄も出す (`SemanticSearchSearchComponent`。キーワード欄は `data-role="semantic-search-keyword"`)。`SemanticSearchField.KeywordText` / `SetKeywordTextAsync`。GetMatchCondition は文章とキーワードを 1 つの SemanticMatchCondition に (文章が無ければ MaxDistance も付けない = 埋め込みを呼ばせない。Interceptor の前処理は Text が空なら触らない)。AI: `ModuleDataAccessToolSet.ToCondition` が SemanticSearchFieldDesign への `Like` を Keywords にする (他の比較はエラー)。search_records の条件の順は問わない (core 1.3.49 は同じ項目の条件のうち並べる式を返した最初のもので並べる)。★権限の仕様は 2 文だけ (2026-10-12 ユーザー決定「権限の仕様がややこしすぎる。スパッと説明して納得あって十分に使える仕様」): 検索できるかはこのフィールド自身の読み取り権限 (他のフィールドと同じ)。文章の列には SourceFields の中身がそのまま入るので、読ませたくない項目は SourceFields に入れない (入れるならこのフィールドにも同じ読み取り条件)。設計チェックは `SemanticSearchFieldDesign:4` = 対象フィールドに PermissionField の読み取り条件があるのにこのフィールドに無い (文言「{0} を SourceFields から外すか、{1} にも読み取り条件を付けてください (外したら Reindex())」) と `:5` (10 回目で追加) = 対象フィールドの読み取り条件が行の値で決まる (このフィールドの条件では代わりにならない → 外して Reindex())。条件の厳しさは見ない = 設計者の責任。「条件あり」は葉のあるものだけ (本体の IsEmpty と同じ)。`Targets` の除外モードは本体と同じく Id / 楽観ロックを対象外。やめたもの: リンク先・タグ付けモジュールの UserReadCondition の指摘 (`:5`。LinkField を読める人には表示名が見えているので LinkField 自体の読み取り条件で足りる = `ISemanticSearchTextSource.GetSemanticTextModuleNames` / `SemanticSearchText.ReferencedModuleNames` も削除)、「同じかそれより厳しい条件」「制限の違う項目が複数なら外せ」の説明。本体 `PermissionFieldDesign:4` (行データを参照する読み取り条件を付けると検索は拒否される。ExecuteSql 向け `:3` と同じ型だが向きは逆 = `:3` は素通し・検索は拒否。6 回目レビューで「適用されない」の文言を直した) は本体の一般則として残す。権限の 2 文目は「同じ読み取り条件 (CurrentUser で決まるもの)。行の値で決まる条件の項目は SourceFields から外す」。ランタイムの権限は意味検索のときから変えていない (検索条件の権限判定は静的 `AuthorizationControl.GetFieldPermissionsStatic`)。GetInstructions / DesignDescriber に案内。RawDataAccess (`SemanticSearchToolSet.GetInstructions`) には「語そのものは文章の列に LIKE」を列名つきで案内 (2026-10-11 ユーザー「足しといて」。`IndexedModules` = 3 列ありで接続が引けるモジュール全部に出す = プロバイダ無し・対応しない DB でも。search_records / `{embed:}` は `SearchableModules` = その部分集合のときだけ)。正規化 (NFKC 等) はしない = 一致は列の照合順序次第。テスト: `SemanticSearchKeywordsTest` / `SemanticSearchKeywordDbTest` (SQLite 実検索) / ConditionTest / ModuleDataAccessToolSetDbTest
- **デザインチェック**: `SemanticSearchFieldDesign:1` = 3 列必須。`:2` は欠番 (対象の一部だけ読み込む詳細レイアウトの指摘。サーバーが保存した行から作るようになり不要)。`:3` = 検索欄が一覧に効かない構成 (`KeywordSearch` が true なら出さない = キーワードだけで使う構成に直す手が無い。12 回目)。`:4` / `:5` = 上記の権限 (`:5` は同じ規則がこのフィールドも縛るなら対象外 = 本体 :4 が拒否で守る)。列存在 / SourceFields 存在もチェック。DB 種別 (対応 DB か) は DesignCheckContext に無いのでチェックしない (実行時に対象外になるだけ)
- **テスト**: `Test/AI/` (FakeEmbeddingProvider = 2-gram ハッシュ 128 次元 / SemanticSearchTextTest / SemanticSearchIndexingDbTest (SQLite・保存後の行からの索引付け (読めない人の更新も含む)・一括 INSERT は空のまま・旧 ApplyAsync は何もしない・デザインチェック) / SemanticSearchToolSetTest (接続せず判定と説明) / SemanticSearchDbSearchTest (SQL 文字列) / SemanticSearchVectorDbTest は [Explicit]・実 DB (FakeEmbedding で 保存→再索引→search_records→{embed:} SQL 実行。環境変数 SEMANTIC_SEARCH_PG_CONNECTION = pgvector 済み PG / SEMANTIC_SEARCH_MSSQL_CONNECTION = SQL Server 2025。2026-09-23 に Docker の pgvector/pgvector:pg16 と mcr.microsoft.com/mssql/server:2025-latest で両方緑 = 生成列 ::vector / VECTOR_DISTANCE / cast(is_deleted as integer) の構文確認済) / SemanticSearchRealAITest は [Explicit]・実 Azure OpenAI + pgvector PG (環境変数 AZURE_OPENAI_* と SEMANTIC_SEARCH_PG_CONNECTION))
- **ファイル**: `Designs/SemanticSearchFieldDesign.cs`, `Data/SemanticSearchFieldData.cs`, `Fields/SemanticSearchField.cs`, `Components/SemanticSearchFieldComponent.razor` (空), `SemanticSearch/SemanticSearchText.cs`, Server `AI/SemanticSearch/SemanticSearchService.cs` / `SemanticSearchInterceptor.cs`

#### EditHistoryField / EditHistoryContractField / EditHistoryUndeleteButtonField - 編集履歴
- **状態**: 実装済み (docs/EditHistory.md, Extras.Designer FieldDocs/EditHistoryFieldDesign.md + EditHistoryContractFieldDesign.md + EditHistoryUndeleteButtonFieldDesign.md)。Example とテンプレート (Starter 4 ホスト) の CustomizedModuleDataIO に結線済み。仕様の正本は docs/EditHistory.md (この節は実装の地図と、決めた理由)
- **位置づけ**: 利用者向けの変更履歴で、監査ログではない (監査ログ = 失敗や拒否・閲覧・ログインも含む記録は別機能として作る。未着手)。受け取った送信をそのまま残す役割 (Command) は一度入れて削除した (差分で足りる・スナップショットと二重)
- **構図**: 承認フローと同じ契約フィールド方式。対象モジュール側 = `EditHistoryField` (「履歴を取る」マーカー + 版一覧 UI。`HistoryModuleName` / `LayoutName` / `PageSize` / `ExcludedOwnedRecords` / `IndividuallyRecordedOwnedRecords`)、履歴モジュール側 = `EditHistoryContractField` (役割 ModuleName / DataId / ChangeType / Snapshot 必須、UserId / DateTime 任意) と `EditHistoryUndeleteButtonField` (削除の版からの復活)。`EditHistoryChangeType` は `[DesignEnum]` (Add / Update / Delete / Restore。メンバー名 = DB 保存値なので変えない)。履歴行から対象レコードを開くのは本体の AnchorTagField (ModuleVariable / IdVariable) = 専用フィールドは作らない
- **本体 (core 1.3.37) との分担**: 本体は部品、何をどう記録・表示するかは Extras。Extras はフィールドの型を見ない (一覧・埋め込み・Gantt を型で分岐しない。従属レコードの仕組みは本体の interface)
  - 従属レコードの宣言: `IOwnedRecordsFieldDesign.GetOwnedRecords(IModuleDesigns modules)` (core 1.3.45 から全デザインを受ける。結び付きを相手のモジュールの契約から組み立てるフィールドのため) → `OwnedRecordsDesign{Name, Condition, HoldsAllRecords, References, IsReferencedByOwner, DeleteTogether}`。DeleteTogether (core 1.3.55) = 親の削除で本体が一緒に消す宣言 (一覧の DeleteTogether と同じ経路。TagField が使う)。References = 行の項目のうち他の宣言の行を Id で指すもの (Gantt の依存関係 → タスク)。IsReferencedByOwner = 親が行を参照する宣言 (埋め込み。宣言が明示する。条件の形から推測しない)。本体の `ListFieldDesignBase` (DeleteTogether か CanCreate / CanUpdate / CanDelete のどれか = 親の保存に乗る一覧) と `ModuleFieldDesign` (DbColumn と ModuleName があるとき) が実装。Extras の Gantt (タスク + `フィールド名:Dependencies`) / Calendar / TaskBoard / MarkerList も実装
  - 従属レコードのデータ: `IOwnedRecordsData` (GetOwnedRows / SetOwnedRows / RemoveOwnedRows。ListFieldData と ModuleFieldData が実装) + `ModuleData.GetOwnedRows(name)`。埋め込みモジュールの版の形は ModuleFieldData (Id + Data に子の内容)
  - 従属レコードのランタイム: `IOwnedRecordsField` = 行の出し入れと表示だけの 6 メンバー (`AllowLoad` / `LoadOwnedRecordsAsync` (全部の行を返す) / `AddOwnedRecordAsync(name, id)` / `RemoveOwnedRecordAsync` / `RefreshOwnedRecordsAsync` / `ShowOwnedRecordsAsync(name, IReadOnlyList<OwnedRecordRow>)`)。足した行の内容は連動なし (SetDataWithoutInteractionAsync。行ごとのリンク先の問い合わせを起こさない = 本体 InsertRowsAsync と同じ考え)、今ある行は連動あり。本体の ListField と ModuleField、Extras の 4 フィールドが明示的実装で持つ (フィールドの公開メンバー・スクリプトには出ない)。★差し替えの手順 (行 Id の突き合わせ・内容の反映・論理削除の行の Id を保った復活・余った行の削除・孫への再帰・References の付け替え・指される宣言を先に処理) は本体 `Module.ApplyRecordAsync` の 1 か所 (2026-09-29 に各フィールドの実装から移した。理由 = 同じ手順が 3 か所にあり、Gantt の依存関係はタスクの差し替えが先に済んでいる前提という隠れた順序があった)。表示専用のモジュールは本体 `FieldBase.CreateModuleForShowAsync(data, layoutName, toRows)` (AllowLoad を止める → 内容を入れる → 従属を見せる、を 1 回で)
  - IO の拡張点: `IModuleDataIOInterceptor` (SubmitAsync(io, context, transactionData, next) = 保存を包む / GetListAsync = 読み出しの後処理。第 1 引数は `ModuleDataIO io`) と `ModuleDataIOSystemAccess` (アプリ自身 (システム) の権限で読む・書く操作 = ユーザーの認可を通さない: GetWithOwnedRecordsAsync / GetListAsync / AddAsync / UpdateAsync / WriteWithoutSideEffectsAsync)。システムの操作は `io.CreateSystemAccess()` (サーバーの機能は `ModuleDataIO.CreateSystemAccess()`) で作る。保存の状態 (TransactionId / ChangedRecords / KeepFilesOfDeletedRecords) は SubmitAsync の引数の `SubmitContext` (保存の外には無い)。読む人の権限に落とす RestrictToReadableAsync・取り消しの権限 CanUndeleteAsync・現在のユーザー・アプリアクセス・フィールドの入口検査 (GetCurrentUserAsync / CheckAppAccessAsync / CheckFieldUserRead(Write)Async) は `io.AuthorizationChecker`、ユーザーの権限で行う取り消し (UndeleteAsync / UndeleteTogetherAsync) は `io` の public (core 1.3.50)
  - 判定の部品: `ModuleDesign.UsesLogicalDelete()` / `HasUserReadPermission(services)` / `CanUndeleteByUser(services)`、`IdFieldData.IsTemporaryId`、`OwnedRecordsExtensions.IsSystemOrLinkedField`
- **結線**: ホストは `AddInterceptor(new EditHistoryRecorder(designData))` の 1 行 (`logError` は任意)。保存 (記録・復活) と読み出し (Snapshot を読む人の権限に落とす) を 1 つの実装が受けるので、片方だけ結線した状態が存在しない。ホストに追加のメソッドは要らない
- **記録 (Extras.Server `EditHistory/EditHistoryRecorder`)**: 流れは「履歴モジュールへの書き込みの拒否 → 削除の取り消し (EditHistoryUndeleter) → 計画 (Plan) を立てる → next() = 本体の保存 → 保存後の内容を内部読みして履歴モジュールへ内部 add」。ルート 1 件 = 履歴 1 行
  - 削除は next() の前に削除前の内容を読む。作成・更新は next() の後に結果の DestinationId で読む
  - 内部読み = 操作ユーザーの権限に関係なく全列・全従属 (書いた人の権限で版が欠けると、権限の弱い人の版が列を欠いて記録され、復元でその列を空にしてしまう)。`EditHistorySnapshot.FillNulls` が NULL の列を null 値で埋める (本体の読み出しは NULL の列を入れないので、無いと「その版では空だった」が残らない)
  - 履歴対象モジュールの投入は `NoTemporaryIdResolution = false` にして本体の一括 INSERT 経路を使わせない (採番 Id が返らないため)。Id 空の新規行 (一括取込) は `AssignTemporaryIdToRootAdd` で仮 Id を付けて採番 Id を得る。作成 / 更新の判定は Add 一覧にルートがあるか (`IsRootAdd`)
  - 版にしない送信: 何も保存しない送信 (`IsEmpty`) / 含めない従属レコードの行だけの送信 (`OnlyNotIncludedRows`) / ExecuteSqlField の Standalone で前後のスナップショットが同じ (`IsStandalone` + `Plan.Before`)
  - 保存後の Id が取れない・保存後のレコードが読めないときは版を作らず保存は成功させ、logError に出すだけ (仕様として割り切り。テンプレートは logError を渡していないので無音)
  - 履歴の書き込みの失敗・設計不備 (履歴モジュール / 契約なし) は結果の ExceptionMessage = ロールバック
  - Id を変えた更新は `EditHistoryUndeleter.RelinkVersionsAsync` で旧 Id の版を新 Id に付け替え
  - 変更日時は履歴モジュールの DateTime 役割フィールドの `SaveAsUtc` に従う (本体の CreatedAt と同じ。サーバーローカル固定にしない)。ミリ秒まで
  - 版番号は保存しない (記録側が採番すると、履歴を読めないユーザーの保存で狂う)
  - 添付: next() の前に `context.KeepFilesOfDeletedRecords(submitData)` (履歴を持つモジュールのレコードに触る送信)。本体の `FileFieldDataIO` が削除・差し替えで外れる添付を一時領域へ送らない
- **読み出し (`EditHistoryRecorder.GetListAsync`)**: 履歴モジュールの行の Snapshot を `io.AuthorizationChecker.RestrictToReadableAsync` で読む人の権限に落とす (落とせない・壊れている・対象を読めないなら空)。Snapshot を検索条件・並びに使った読み出しは例外で拒否 (生の内容で絞ると伏せた値を推測できる)。行条件は「レコード自身の列は版の内容・リンク越しは今のリンク先」(通常の読み出しと判定基準を揃える。リンク値を版に凍結する案は採らなかった)。判定できない条件 (版に無い一覧の 1:N) は読めない扱い
- **復活 (Extras.Server `EditHistory/EditHistoryUndeleter`・internal)**: クライアントは `EditHistoryUndeleteData{HistoryModuleName, HistoryRowId, RestoreWholeRecord}` を ModuleSubmitData.ExtendedData に載せるだけで、サーバーが版のスナップショットから戻す (版は送信の対象レコードのものに限る)
  - 復活ボタン (`RestoreWholeRecord = true`): 最新の版が Delete で、今そのレコードが無いときだけ。論理削除 = `UndeleteAsync` (ユーザー権限) + 子は `UndeleteTogetherAsync` (子の CanDelete だけ = DeleteTogether の逆)。物理削除 = `RecreateAsync` (手入力 Id / 複合 Id は元の Id、自動採番は新 Id + `RelinkVersionsAsync`。行の References は作り直した行の Id に付け替え = `ResolveReferences`・指される宣言を先に作る `OrderByReferences`)。束縛の向きは `GetBinding` (子側が Id なら親が子を参照 = 埋め込み: 子を先に用意して親の参照を付ける)。版は常に Restore
  - この版に置き換える (`RestoreWholeRecord = false`): 版を `AuthorizationChecker.RestrictToReadableAsync` で見える内容に落としてから、「今は削除中」の論理削除の行だけ `UndeleteAsync`。戻せなければ例外 = 保存失敗
  - 元 Id の再利用 (自動採番) は DB 依存 (IDENTITY_INSERT 権限・identity ALWAYS) なので採らない。物理削除の復活を機能ごと外す案は「端の仕様で利便性を削らない・条件を絞って制限を付ける」で不採用
- **従属レコードの扱い (`EditHistory/EditHistoryPolicy`)**: 含める (既定) / 除外 / 行ごと。パス = 宣言の Name をドット区切り ("Items.Details")。IsIncluded / IsIndividual / Walk / NotIncludedModules / Strip。判断は Extras だけで行い、本体は `GetWithOwnedRecordsAsync(module, id, includeOwnedRecords)` のパス選別を提供するだけ (DeleteTogether を履歴のスイッチに借りない)
  - 行ごと: 親の送信の Add / Update / Delete のうち行モジュールの分を `Plan{RowTempId | RowId}` にして行モジュールの契約へ 1 行 1 版。親削除で消える行の Delete 版は `IndividuallyRecordedDeletePlansAsync`
  - 親に EditHistoryField が無いときは、自分の EditHistoryField を持つ従属モジュールを自動で行ごと (`IndividualTargets(module, field: null)`)
  - `Walk` は同じモジュールに複数の経路で届くとき、その先に除外・行ごとの指定が無ければ中を 1 回だけ列挙する (全経路を列挙すると、明細で互いに繋がった設計で経路の数だけ膨らむ)。Recorder は設計に編集履歴が 1 つも無ければ素通し (`_usesHistory`)、行ごとの記録先はモジュールごとに 1 回だけ求める
  - `Walk` の循環停止はモジュール単位 (設計の列挙)。本体の読み出しの循環停止はレコード単位 (自己参照の従属を全深さ読む)
- **閲覧 (`Fields/EditHistoryField`)**: 初期化は件数だけ (`LoadCountAsync` = Id だけの GetList)、`ExpandAsync` で版を読む (展開状態はフィールドに残る)。版を引く条件は `EditHistoryContracts.VersionsCondition` に一本化 (Field / UndeleteButton / サーバーが同じ並びを使う。食い違うと「最新の版か」の判定が割れる)。ページの次の 1 行も同時に読み、ページ末尾の版の差分の元にする。版番号の基準は最初のページの総数で固定 (`_numberingTotal`)。読み込み中の読み直しは `_reloadPending`。自動保存は再初期化せず `AcceptChanges` だけ呼ぶので、そこで読み直す (`ReloadAfterSubmit`)。履歴モジュールを読めない人には要求しない (`HasUserReadPermission`)
- **差分 (`EditHistory/EditHistoryDiff`・`EditHistoryValues`)**: 値は文字列にできる型だけ「旧 → 新」(`IsTextSupported`)、他は JSON 比較で有無だけ。比較は全文・表示だけ 300 文字に切る。従属レコードは行 Id で突き合わせ、行は行番号で示す (行を代表する項目を推測しない)。親へのバインド条件のフィールドは行の値に出さない。項目の閲覧権限は `CanRead` (従属の行は `_ownedModules` = 空のモジュールを作って引く)
- **この版を表示**: 本体 `CreateModuleForShowAsync(snapshot, LayoutName, (declared, rows) => OwnedRecordsDisplay.Build(rows, change))` (追加 / 変更 + セル / 削除行の差し込み。孫も) → SubmitButtonField と EditHistoryField を非表示 → `ShowDialogAsync`。強調 CSS はダイアログがコンポーネントの外に描画されるので `wwwroot/edit-history.css` を `edit-history-interop.js` (ensureStyles) でページに入れる (scoped CSS では届かない)
- **この版に置き換える (`EditHistory/EditHistoryRestorer`)**: 添付ファイルと `IEditHistoryExcludedFieldDesign` の項目を外して本体 `Module.ApplyRecordAsync`。論理削除の行を Id 付きで戻したら `onRevive` → `EditHistoryField.AddPendingUndelete` → `GetSubmitData` の ExtendedData に同梱。反映数 0 ならメッセージだけ
- **対象外の宣言**: `Designs/IEditHistoryExcludedFieldDesign` (目印)。ApprovalFlowFieldDesign が実装 (承認 FK はサーバーが保存の後に書くので、差分に出すと幽霊差分になり、戻すと画面の承認状態だけ過去に戻る)。Diff と Restorer は型名でなく目印で判定
- **Extras の 4 フィールドの部品**: `Fields/OwnedRecordModules` (AddAsync = 行を 1 つ足す (新しい行 / Id のある行。どちらも親への束縛の値を入れる) / CreateForShowAsync = 表示専用の行モジュール / `ShownClassName()` = 表示専用の行の項目に出すクラス)。履歴に依存しない。★項目 (バー・予定・カード・マーカー) に行モジュールの `ClassName` を出さない (レイアウトのデザインのクラスが入っていて、通常の表示の見た目が変わる)。Gantt の `AllowLoad = false` での絞り直しは表示専用のときだけ (`_isShowingOwnedRecords`)。Gantt / Calendar / TaskBoard / MarkerList は `LoadOwnedRecordsAsync` で全件を読み直す (表示範囲しか持っていないため)。`Fields/UnsavedRecordGuard` = 未保存の親 (Module.IsNewData) では子を読みに行かない (本体の仮 Id ガードとは別。手入力 Id の新規は Id が空で、本体のガードでは止まらない)
- **設計チェック**: `EditHistoryFieldDesign:1`〜`:11` / `EditHistoryContractFieldDesign:1`〜`:3` / `EditHistoryUndeleteButtonFieldDesign:1` (一覧は docs/EditHistory.md「設計チェック」)。番号は固定 (追加は末尾・欠番は再利用しない)
- **セットアップ (Extras.Designer `Setup/EditHistorySetupService` / `EditHistorySetupWindow` / CLI `edit-history-setup`)**: テンプレート = Example の `EditHistory.mod.json` を埋め込み、名前・テーブル名・データソース・ユーザーモジュールを差し替える。enum `EditHistoryTargetModule` は空で生成
- **SeleniumDrivers**: `EditHistoryFieldDriver` / `EditHistoryVersionDriver` / `EditHistoryVersionDialogDriver` / `EditHistoryUndeleteButtonFieldDriver` (1 ファイル `EditHistoryFieldDriver.cs`)。`Versions` / `FindVersion` / `LoadMore` は未展開なら自動で開く。版の中に details を足すときは summary の指定を直下限定 (`:scope > summary`) に保つ
- **テスト**: `Test/EditHistory/*` (Diff / FieldHarness / RecorderDb / PolicyDb / ModuleField{Db,Diff,Restore,Show} / Gantt{Restore,Dependencies} / OwnedFields{Restore,Show} / OwnedDisplay / ShowVersionFlow / ApprovalField / AutoSubmitReload)、`Test/DesignCheck/EditHistory{,Policy}DesignCheckTest`、`Test/Approval/ApprovalEditHistoryDbTest`、`Test/Setup/EditHistorySetupServiceTest`、`Test/Fields/UnsavedRecordGuardTest`。e2e は tfs の SeleniumTest `Scenario/Normal/Extras/EditHistory*Test` (デザイン = SeleniumTestCookie の `Modules/EditHistory`)
  - SQLite のテスト用テーブルは日時列を DATETIME / DATE で宣言する (TEXT だと書式がカルチャで混ざり、日時順が崩れる)
  - ExecuteSqlField を持つモジュールの送信は CurrentEditingData が要る (無いと内部エラー)
- **Example のテスト用モジュール**: `Order` + `OrderItem` (明細・論理削除)、`Project` + `ProjectTask` (Gantt)、`Plan` + `PlanEvent` / `PlanCard` / `PlanMarker` (Calendar / TaskBoard / MarkerList)、履歴モジュール `EditHistory` + enum `EditHistoryTargetModule`。テーブルはローカル SQLite。承認系のモジュールは他の確認にも使うので履歴の検証には使わない
- **未対応**: 「この版に置き換える」での添付ファイルの復元 (実体は残っているので、Restorer が FileFieldData を外さなければ戻せる。要望が出たら) / 洗い替え (ReplaceMode) の一覧は行 Id が毎回変わるので差分が「削除 + 追加」に見える (記録・復元は正しい) / 自動保存の版をまとめる機能 / 保持期間の自動削除

#### JobTriggerField (ジョブトリガー) - ボタンでサーバーのジョブを実行
- **状態**: 実装済み (docs/JobTriggerField.md)。Extras 0.23.0 (2026-10-21。本体 1.3.52 から移動。本体は 1.3.53 で削除。1.3.53 で残した印 `IExecutionFieldDesign` は 1.3.54 で削除 = 本体はジョブを一切知らない)
- **構図**: `Designs/JobTriggerFieldDesign` (JobName / ShowButton / ButtonText / UseSubmitData / IsAsynchronous (起動したらすぐ戻り「開始しました」を通知。Run() は起動の成否。結果は待たない) / AllowsConcurrentRuns (既定 false。同じ JobName が実行中なら起動しない。判定はサーバーがジョブ名で) / ProcessType (enum `Designs/JobTriggerProcessType` NewProcess (既定) / InProcess。JobTriggerApi がデザインから読んでホストの実行の口に渡すだけ。分岐はホスト)。UseSubmitData が false なら JobTriggerApi はクライアントの Arguments を使わず `{}` を渡す。設計チェック :1 ジョブ名必須 / :2 モジュールの DataRead/WriteCondition は効かない / :3 このフィールドを対象にした PermissionField の行条件は効かない。行条件の判定と対象判定は `Designs/MatchConditionDesignExtensions` (SemanticSearchFieldDesign と共用)) / `Fields/JobTriggerField` (`Run()` = 入力チェック → `{"data","submit"}` の JSON → 送信 → 通知。送信は `RunCoreAsync` の差し替え → 静的 `EndPoint` (専用ルート。互換) への POST → 共通の API の Job.Run の順。どれも無ければ「このアプリではジョブを実行できません」。非同期は応答の `JobId` を `JobIds` (終わりを確かめていないもの・起動順。スクリプトで扱えるよう string[] の写し。`JobId` はその最後 = LastOrDefault、無ければ空) に持つだけで、フィールドは自動で問い合わせない。スクリプトが `GetJobStatus(jobId)` (C# は `GetJobStatusAsync(string jobId = "")`。空なら JobIds の先頭 = FirstOrDefault、それも無ければ問い合わせずに null) で 1 回ずつ問い合わせる = Job.Status (専用ルートなら `GET {EndPoint}/{jobId}`。その 1 回だけトーストを抑える) か差し替え `GetJobStatusCoreAsync` (RunCoreAsync があって無ければ null)。終わっていれば JobIds から外す。ジョブが返したデータ (Job スクリプトの `args.Result`) は、同期なら `Result` (JsonObject。Run を始めると null に戻し、成功してデータがあるときだけ入る)、非同期なら `GetJobStatus` の `Result`。分からない (404・通信失敗・問い合わせるジョブが無い・デザインモード) は null (404 = サーバーが忘れた、と差し替えの null は JobIds からも外す。通信失敗は残す)。戻り値の `JobTriggerStatusResponse` は `ExtrasClientInitializer.Initialize(app)` で AddType (スクリプトのメソッドは戻り値の型が登録されていないと見えない)) / `Jobs/JobTriggerRunRequest・JobTriggerRunResponse (Started + JobId)・JobTriggerStatusResponse (Status = enum `Jobs/JobTriggerStatus` Running/Done/Error (JSON は core の string enum 変換で名前)・Message・Error・ResultJson (返したデータの JSON。`[ScriptHide]` で補完には出さない) と、それを読んだ `Result` (JsonObject・`[JsonIgnore]`)。JobTriggerRunResponse にも ResultJson。IsRunning/Succeeded の bool は置かない (enum で足りる)。AIChatJobStatus には依存しない。enum は AddType でスクリプトに公開)` (DTO。Extras.Server の JobTriggerApi 側も同じ型。状態の問い合わせは `Jobs/JobTriggerStatusRequest`) / `Components/JobTriggerFieldComponent` (ButtonField と同じ ViewOnly 制御)
- **テスト**: `Test/Fields/JobTriggerFieldTest` (RunCoreAsync / GetJobStatusCoreAsync の偽ホスト + 記録する IUIService) / `Test/DesignCheck/JobTriggerFieldDesignCheckTest`

#### ジョブ (Jobs) - サーバー機能 (フィールド無し)
- **状態**: 実装済み (docs/Jobs.md)。Extras.Server 0.23.0 (2026-10-21)
- **構図** (Extras.Server `Jobs/`): 2 つの static クラスに分かれる。画面から起動したジョブの管理 `JobTriggerTracker` (自分の Controller で受けるホスト用に別プロセスを起動して追跡する `RunAsync` = 待つ / `StartAsync` = 起動してジョブ Id (GUID "N") を返す。どちらも失敗は `LoggerFactory` に Error。どちらも `allowConcurrent` (既定 true) が false で同じジョブ名 (大文字小文字無視) が実行中なら起動せず null (実行中の数は lock した Dictionary で数える。同期・非同期とも・起動の失敗でも減らす。プロセス内だけ)。`GetStatusAsync(jobId, userId)` = 非同期のジョブの状態 (知らない Id・別ユーザー・`Cache` 未設定は null)。状態は `Cache` (IDistributedCache。ホストが起動時に設定) にキー `"Job:" + jobId`・JSON (ユーザー Id・Status・Message・Error) で置く: 起動 (TryEnter → Launch) を同期的に済ませてから running を期限なしで書き、裏の `WatchAsync` が終了で done / error に書き換えて `FinishedRetention` (既定 30 分) の AbsoluteExpiration。書き込みの失敗は LogFailure に流して黙る。テンプレはメモリキャッシュ = 再起動で消え、複数インスタンスでは共有キャッシュ (LoginLockout と同じ)。途中で落ちたジョブは running のまま残る) と、ジョブを動かす `JobRuntime` (親側: `HostExecutable` = EntryDll の隣の apphost → single-file なら ProcessPath → 無ければ `DotnetPath` + `EntryDll`。`RunInNewProcessAsync(jobName, input, userId)` = JobTriggerApi の実行の口の形で別プロセスを動かす (成功の文言を返す・失敗は internal の `JobRuntimeProcessFailedException` (メッセージ = `JobRuntimeProcessResult.ErrorMessage`、全文は Result)・実行中として数えない・記録しない)。JobTriggerApi は実行の口を `JobTriggerTracker` の internal の `RunTrackedAsync` (同期) / `StartTrackedAsync` (非同期) で包む (実行中の数・状態・失敗の記録は RunAsync / StartAsync と共通。要求の AsyncLocal は引き継がずカルチャだけ。`JobRuntimeProcessFailedException` なら画面の文言 = ErrorMessage・記録 = Result.ToString()、それ以外の例外は最初の空でない行・記録は例外の全文。起動の失敗も同期ではジョブの失敗、非同期では Id を返した後に Error)。子側は `JobRuntime.RunFromCommandLineAsync(args, jobNames, runJob)` (UTF-8・`--stdin` を標準入力の内容に置換・終了コード 0/1/2・最後の行 = 成功の文言・返すデータがあればその直前に `#job-result:` (`JobRuntime.ResultJsonPrefix`) + JSON の 1 行・標準エラー 1 行目 = 例外のメッセージ)、結果 `JobRuntimeProcessResult` (Succeeded / Message / ResultJson / ErrorMessage / ExitCode / Output / Error)。ホストの実行の口 (JobRuntime の runJob・JobTriggerApi の run・`RunInNewProcessAsync`) が返すのは `JobRuntimeResult` (Message = 成功の文言 / ResultJson = 返すデータ。失敗は例外。JobRuntime には文言だけ返す旧形の多重定義も残す)。親子の約束は `JobRuntime` と結果の 2 つの型に閉じる。ジョブの型 (`IJob`)・DataService の組み立てはホストテンプレ (Starter Cookie `Server/Jobs/JobRuntimeHost.cs`) = 利用者が触る側
- **使う側**: Extras の `JobTriggerField` (画面のボタン → [共通の API](#共通の-api-extrastransport--extrasapi) の Job.Run → Extras.Server の `JobTriggerApi` (ホストは ExtrasApiTable に `new JobTriggerApi(() => JobRuntimeHost.Names, JobRuntimeHost.RunFromScreenAsync)`。2 つ目は実行の口 (ジョブ名・画面の内容の JSON・起動したユーザーの Id・デザインの `JobTriggerProcessType` → `JobRuntimeResult`。失敗は例外) で、別プロセスかこのプロセスの中かはホストがこの中で決める (JobTriggerApi は ProcessType を渡すだけで分岐しない)。1 引数の `new JobTriggerApi(jobNames)` は渡した一覧をそのまま持ち、ProcessType を見ず全部別プロセス = `JobRuntime.RunInNewProcessAsync`)。同時実行の判定と非同期の状態は `JobTriggerTracker`。非同期の状態は Job.Status → `JobTriggerTracker.GetStatusAsync`。null なら応答なし) と、コマンドライン / タスクスケジューラ / Azure WebJobs (`Program.cs` の `job` 分岐 → `JobRuntime`)。`new JobTriggerApi(Func<IEnumerable<string>> jobNames, run)` の一覧は起動のたびに呼ぶ (デザインの差し替えで変わる Job スクリプトがあるため)
- **Job スクリプト**: デザイナで作った Job は本体の `JobExecutor` が動かす (`GetJobNames` / `RunAsync(context, jobName, string[] args, logger)` = 名前は大文字小文字無視・無い名前も失敗の結果)。ホストは結果をジョブの約束 (成功の文言・失敗は例外) に変え、スクリプトの Logger の出し先も渡す (Extras には繋ぎを置かない)。スクリプトの `CurrentUser` = `ModuleDataIO` のユーザー (実行ユーザー)・`Invoker` = `InvokerUserId` のユーザー (起動したユーザー。null なら CurrentUser と同じ。権限には使わない)。`FileStorage` = 本体の `IJobFileStorage` (スクリプトの FileService の添付の実体の読み書き先)。`TemporaryFileManager` が実装 (`AddFileAsync` / `OpenReadAsync`) しているので、画面と同じものを渡す。テスト = `Test/Jobs/JobScriptRunTest` / `JobScriptFileTest` (ホストの約束に変える補助は `Test/Harness/JobScripts`)
- **Job スクリプトのメール・Excel・リソース** (2026-11-16): 型・サービスを足す口は本体の `JobExecutor.AddScriptTypes(Action<ScriptRuntimeTypeManager>)` (Job の登録表を作るたびに登録順に当たる = 実行・設計チェック・補完・カタログ。登録表は実行ごとなのでサービスも登録の中で new)・`GetModuleDataIO(services)` (実行中の Job の ModuleDataIO。Job でなければ null)・`JobExecutionContext.GetResource` (本体の Job の登録表に `Resources`)。登録の 1 か所 = 共有の `ScriptObjects/JobScriptTypes` (名前空間 `Codeer.LowCode.Blazor.Extras.ScriptObjects`) (`Register(manager, mail)` = `AddMail` (MailService・MailMessage・MailAttachment・MailSendResult・MailSendFailure) + `AddExcel` (Excel・ExcelCellIndex))。サーバーは各機能の登録口 `MailApi.UseInJobScripts(MailConfig, createSender)` / `ExcelApi.UseInJobScripts()` (起動時。何度呼んでも登録は 1 回・設定は後勝ち。呼ばなければその型は Job に無い。ExcelApi のほうは `Excel.ConvertPdf` が未設定なら ExcelConverter を入れる)、リソースは `JobExecutionContext.GetResource`。デザイナは `ExtrasDesignerInitializer` が `Register(m, new MailService())` (未結線 = 送ると例外)。`ScriptObjects/MailService` (`[ScriptName("Send")] SendAsync(MailMessage)`。実体は ctor の `Func<Services, MailMessage, Task<MailSendResult>>`。サーバーは `MailApi.CreateDispatcher` (internal static・MailApi と共用) で組んで `SendAsync(null, message)` = 既定の送信インフラ・DebugRedirectAllTo・履歴 (Job の ModuleDataIO の CreateSystemAccess = Job のトランザクションに入る = Job が失敗すると履歴だけ消えメールは送られたまま。docs は「Commit してから送る」))。`Excel` に `OverWrite(ModuleData)` (Module 版と同じ記法を ModuleData の項目 (ドット名は長い名前から当てる・デザインにあってデータに無い項目は CreateData の空) と FieldData のプロパティで解決。`Rows`→Children・`ChildModule`→Data の読み替え。スクリプトの変数・サービス始まり・画面のフィールドだけのメンバーは解決しない = 記号が残る) / `ToAttachment` / `ToPdfAttachment` (ConvertPdf 必須) / `ToMemoryStream` / `ToPdfMemoryStream` (`FileService.Save` に渡してレコードの添付ファイルにする。ToPdfAttachment はこれを使う)。`GetBytes` は保存先のストリームを閉じない (ClosedXML は保存先から本を読み直すので、閉じると 2 回目の保存が ObjectDisposedException)。テスト = `Test/Jobs/JobScriptMailExcelTest` (SQLite ファイル・記録する IMailSender・PDF は Arial で実変換とフック差し替えの両方。本体の登録はリフレクションで `ClearScriptTypes`、`MailApi.ResetJobScriptsForTest` / `ExcelApi.ResetJobScriptsForTest` (internal)、ConvertPdf を戻す)
- **テスト**: `Test/Jobs/` (JobRuntimeTest = 子側を同一プロセスで・JobRuntimeProcessResultTest = 結果の行の取り出し・JobRuntimeProcessTest = テスト用の最小ホスト `Codeer.LowCode.Blazor.Extras.Test.JobHost` を dotnet <dll> と apphost の両方で起動する往復。状態の置き場は時計 (ISystemClock) を差し替えた MemoryDistributedCache。Test.csproj の ProjectReference でテストの bin に出力が写る。JobTriggerApiTest = 実行の口の振り分け (別プロセスとこのプロセスの中をまたいだ同時実行の数え方)・1 引数の形・起動の失敗。JobTrackedRunTest = 実行の口を包む RunTrackedAsync / StartTrackedAsync をデリゲートで)
#### 監査ログ (AuditLog) - サーバー機能 (フィールド無し)
- **状態**: 実装済み (docs/AuditLog.md)。Extras.Server 0.17.0
- **位置づけ**: 「いつ・誰が・どこから・何に・何をして・どうなったか」を WebAPI ごとに記録する (状態を変える操作は試行+結果の 2 行)。トランザクションは業務と別 (CLB は複数 DB なので合わせられない。失敗の記録がロールバックに巻き込まれない利点)。J-SOX / ISMS の監査証跡向け。編集履歴とは別 (編集履歴 = 業務データの変更、監査ログ = 失敗・拒否・参照・ログインも含むシステム操作の記録)。値は記録しない。ハッシュチェーンは持たない (権限分離 + 外部転送で足りる)
- **構図** (Extras.Server `AuditLog/`): 保存する部品だけを持ち、何を記録するかは呼び出し側 (WebAPI の入口) が決める。`AuditEvent` (レコード) / `AuditLogger` (シングルトン。記録の規則は固定 = 分類あり (Other 以外) は全部・Other は失敗と拒否だけ・試行は `HasAttempt` の分類 (Authentication/DataWrite/Export/Admin) だけ、全 `IAuditSink` へ書く、Strict なら `AuditLogException`・BestEffort は Critical ログ) / `DatabaseAuditSink` (固定列・書き込みごとに専用の IDbAccessor・`CreateTableSql`) と `FileAuditSink` (JSON Lines `audit-{host}-{yyyyMMdd}.jsonl`) / `AuditLogMiddleware` (**UseRouting 直後・認可の前に置く** = 認可ミドルウェアの 401/403 とアンチフォージェリの 400 が見える。MVC フィルタではこれが見えない。認証は自分で解決 = 既定スキームで AuthenticateAsync。分類は `[Audit(AuditCategory)]`、無ければ Other。**二段記録** (2026-10-01 ユーザー決定「両方同期」): 操作の前に Result=Attempt の行 (`AttemptCategories`。既定 Authentication/DataWrite/Export/Admin。DataRead は付けない) → 書けなければ Strict で操作を実行しない、操作の後に結果の行。RequestId で結ぶ。後段の書き込みは `Response.OnStarting` = レスポンス先頭の前。Kestrel/IIS は未開始扱いなので Strict の失敗は例外ハンドラの 500 になる。TestServer は開始済み扱いで例外がそのまま届く) / `AuditContext` (スコープ。コントローラが対象・業務上の失敗・ログイン時のユーザーを足す) / `AuditLogHostedService` (起動 = 有効設定を Detail に・停止。Host の Dispose だけでは StopAsync は走らない) / `AuditIOInterceptor` (IO インターセプタ。保存の合流点で対象を記録 + 監査テーブルへのモジュール保存を拒否。他のインターセプタより先 = 外側に登録)
- **設定**: `AuditLog` (Enabled / FailureMode 既定 Strict だけ。★2026-10-02 ユーザー決定で Categories / AttemptCategories は削除 = 何を記録するかはコントローラの `[Audit]` が決める。★同日ユーザー「Id は残さない場合でもアクセスに来たログは残したい」で訂正: 一覧取得 (`ModuleData.GetList`) は常に `[Audit(DataRead)]`、`AuditContext.AddRead(module, page, recordIds)` = 既定 false はモジュール名の Read + `Rows=` だけ、true で行ごとの Id (テンプレ false / tfs Selenium サイト true)。RetentionDays / Purge も削除 = アプリは監査ログを消さない・`IAuditSink` は WriteAsync だけ) 。出力先は同じセクションの入れ子 `Database` (DataSourceName / Table) / `File` (Directory) (★2026-10-02 3 セクション → 1 つに統合)。有効なのに出力先が無ければ起動エラー。ホストは `AuditSinkTable` (FileStorageTable と同形) で IAuditSink の並びを組み `AddAuditLog(settings, sinks)` + `UseAuditLog()`
- **結線 (Starter Cookie)**: Controller に `[Audit]`、[共通の API](#共通の-api-extrastransport--extrasapi) はハンドラの `GetAuditCategory`。ModuleData = list (行ごと Read) / submit / submit_by_file / bulk_submit = 対象 (行ごとの Add / Update / Delete と Id)・件数・結果の ExceptionMessage → Failure は `AuditIOInterceptor` → `AuditContext.RecordSubmitAsync` (internal) が保存の合流点で記録する (コントローラは包まない。対象は保存前の送信内容から、仮 Id は結果の TemporaryIdMap/DestinationId で採番 Id に。Id の無い新規行には仮 Id を付けて引く) / list_file・list_file_by_data (Export。行の Id と Rows) / upload (DataWrite) / download (Export。添付の持ち出しは一覧のファイル出力と同じ扱い)。Account = login (LoginName を Detail・ユーザー Id は Cookie 発行時だけ = 二要素待ちの Success 行は user_id 空・二要素のコード不一致は Deny)・login_ticket・logout (Authentication)。共通の API: Mail.Send / SendBulkSearch (Export)・Mail.Preview / PreviewBulkSearch (DataRead。一斉は描いた宛先の行ごと Read を `MailPreviewBuilder` が足す)・Job.Run (DataWrite)・Approval.Execute (DataWrite・結果の TargetId)・AIChat.Send (DataRead)・SemanticSearch.Reindex (Admin)・Totp.Reset (Authentication)・Excel.ConvertPdf (Export)・AITextAnalyze.AnalyzeFile / AnalyzeText (Other)
- **外部ログインのコールバック**: IdP からの戻り (`/signin-{name}`) は認証ハンドラが処理しコントローラのアクションではない = ミドルウェアに見えないので、`ExternalLoginAuthentication` が `AuditLogger` (DI にあれば) へ直接書く。Action = `Account.ExternalLoginCallback`、成立 = Success + ユーザー Id、未登録・クレーム不備・IdP 側の失敗 = Denied (`Provider=...; Error=...`)。Strict で書けなければサインインしない。ネイティブアプリの成立は login_ticket のアクションが記録する (コールバックでは書かない = 二重に数えない)
- **DB の時刻**: `DatabaseAuditSink` は日時を Kind=Unspecified で渡す (Kind=Utc のままだと Npgsql が timestamptz で送り、timestamp 列へセッションのタイムゾーンに直して入る)
- **デザインの版** (`AuditEvent.DesignVersion` / `design_version` 列): App.zip の SHA-256。ホストが `AddAuditLog(settings, sinks, designVersion)` に `Func<HttpContext?, string>` を渡す (HttpContext あり = そのリクエストが使う版、null = 今読み込んでいる版)。ミドルウェアは前段の前に版を取り、試行と結果の 2 行に同じ値を書く。ホスト (Starter Cookie) は `RequestDesign` (スコープ) でリクエストの最初に版を 1 つに固定し、コントローラは `DataService.Design` 経由でその版だけを使う (`AppDesign.Store` (Extras.Server `Design/DesignDataStore`。版 = `LoadedDesign.Version`) から直接取らない。途中で差し替わった版が混ざるため)。プロセスの版が替わると `AuditLogger` が System の `Design.Loaded` (`Previous=前の版`) を 1 回書く (インスタンスごと)。App.zip の保管と送信者の記録はシステム外 (デザイナの送信履歴フォルダ `DeployInfo.HistoryDirectory` が `版の先頭 16 桁_UTC 日時_マシン名.zip` で保存する。送信者は記録しない = なりすましを防げない自己申告は証拠にならない)
- **DB の DDL**: MySQL の targets / detail は `longtext` (text は 64KB で行の多い対象が入らない)。SQL Server は時刻が 1/300 秒に丸まる (Dapper が DateTime を datetime で送る。実害なし)
- **監査の対象外** (2026-10-01 ユーザー決定): AI チャットの RawDataAccessAgent (execute_sql / search_records / {embed:}) は監査対象外。AI 用 DB ユーザーの生 SQL で行制限が効かず、ジョブ実行で読んだ行を Id で残せないため。★2026-10-02 ユーザー「使ったログは残る想定」で訂正: AIChat Send は `[Audit(DataRead)]` (3 ホスト) + `AIChatService.StartAsync` が `AuditContext.Current` に対象 (モジュール・`AIChat:フィールド名`) と `Agent=名前` ((default) = 空) を足す = 誰がどの画面でどの Agent に聞いたかは残る。残らないのは発言と Agent が読んだ行だけ。AI チャットの「監査ログ」という言葉は「実行ログ (ILogger)」に改めた。方針: 監査が要る環境向けに、実行ユーザーの ModuleDataIO 経由で読む制御の効いた Agent を作る (search_records も SearchCondition + GetListAsync に。ジョブは Start 時点のユーザー・RequestId・版で AuditLogger に直書き)
- **権限拒否は Denied** (2026-10-02): 本体 1.3.38 の `LowCodeAccessDeniedException` (権限で拒否する全箇所が投げる派生型。文言は同じ) をミドルウェア (例外 → Denied) と `AuditContext.RecordSubmitAsync` (catch → Deny + rethrow。本体 `SubmitWithoutInterceptorsAsync` はこの型だけインターセプタまで上げ、`SubmitAsync` が同じ形の ExceptionMessage にする) が見る = `result = 'Denied'` で権限外アクセスの試行を文言に依存せず引ける。Extras.Server は core 1.3.38 を直接参照。★2026-10-13 (意味検索 18 回目): `RecordSubmitAsync` は権限拒否以外の例外も catch → Fail + rethrow。内側のインターセプタ (編集履歴・意味検索) が投げた例外は本体 `SubmitAsync` が最外で ExceptionMessage (HTTP 200) にするのでミドルウェアには届かず、付けないと保存が巻き戻ったのに Success で残る
- **対象と件数** (2026-10-01): 触ったレコードは経路によらず Id で残す。`AuditContext.Current` (AsyncLocal。ミドルウェアが入れる。リクエスト外は null。リクエストから起動するジョブ (SemanticSearchService / AIChatService の Task.Run) は `ExecutionContext.SuppressFlow()` で引き継がない = 応答済みのリクエストの記録に書き足さない) から、引数で持ち回れない処理 (インターセプタ・BulkFileTransfer・Mail) が `AddTarget` / `AddCount` (Detail 先頭に `名前=件数`) / `AddNote` (`File=取込ファイルの SHA-256`) を足す = 公開メソッドに監査用の引数を足さない。1 レコードの対象は `AuditLogger.MaxTargetsPerRecord` = 500 件までで、超えたら同じ RequestId の続きの行 (`AuditResult.Continued`。切り捨てない)。本体の一括 INSERT (`BulkAddThreshold` 以上の純追加) は採番 Id を返さない → その Add は Id 無しでモジュールごとに 1 件 + 件数 (監査のために一括 INSERT を止めない。編集履歴と違い全モジュールが対象なので)。メールは送信元レコード + 件数、一斉送信は宛先の行を Id で (`MailTo`。アドレスは残さない)。ListField の完全洗い替えで消える行も行ごとの Delete (本体が保存の入口で Id に直す。core の SearchDelete は廃止)
- **テストの罠**: `AuditContext.Current` (AsyncLocal) を async の SetUp で入れてもテスト本体には伝わらない → 各テストの先頭で同期のヘルパーから入れる
- **セットアップ (Extras.Designer `Setup/AuditLogSetupService` / `AuditLogSetupWindow` / CLI `audit-log-setup`)**: テンプレート = Example の `AuditLog.mod.json` (固定列の閲覧モジュール。日時は SaveAsUtc・分類/結果は候補付き Select・操作者はユーザーリンク・誰も書けない保護条件) を埋め込み、名前・テーブル名・データソース・ユーザーモジュールを差し替える。DDL はモジュールからではなく `AuditLogTableDdl` (Extras.Designer 内。`DatabaseAuditSink.CreateTableSql` / `CreateIndexSql` の複製。Designer は Server を参照しないため。同一性は `Test/Setup/AuditLogSetupServiceTest` が 5 DB で検証) = テーブル + `occurred_at_utc` のインデックス。テーブルが既にあれば DDL を出さない。FieldDocs は無い (フィールドが無いのでフィールドカタログには載らない)。代わりに **`SpecDocs/AuditLog.md` を `SpecDocCatalog` に登録** (`ExtrasSpecDocs`。埋め込み `Codeer.LowCode.Blazor.Extras.Designer.SpecDocs.*.md`) し、ai-refresh が CCFD の `_specs/AuditLog.md` に書き出す = CCFD はこれで「監査ログ = サーバー機能・自作しない・audit-log-setup で生成・appsettings はユーザー」を知る。CLI の記述は `Test/Setup/AuditLogSpecDocTest` が SetupCli のオプション名と突き合わせる。Standard の許可リストに verb あり
- **未対応**: MultiTenant ホストの Controller
- **テスト**: `Test/AuditLog/` (Logger の記録規則/Strict/BestEffort、File/Database (SQLite) Sink、TableGuard、TestServer でミドルウェア 10 本、bulk_submit の対象と失敗)、外部ログインのコールバックは `Test/Auth/ExternalLoginFlowTest` の Audit_*。MVC はテストクラス内にネストしたコントローラを見つけないのでトップレベルに置く。セットアップは `Test/Setup/AuditLogSetupServiceTest`

#### JsonTransferField - JSON 入出力
- **状態**: 実装済み (docs/JsonTransferField.md, Extras.Designer FieldDocs/JsonTransferFieldDesign.md)。設定はボタンの見た目だけ (`Action` = Both (既定・コピーと貼り付け) / Copy / Paste / Schema / All、`CopyText` / `CopyIcon` / `PasteText` / `PasteIcon` / `SchemaText` / `SchemaIcon` = 書いたとおりに出す (★「空なら既定」にしない = アイコンだけ・文字だけにできなくなる。既定は文字が空・アイコンに値 = アイコンだけのボタン。title / aria-label に「JSON コピー」「JSON 貼り付け」)、`Variant` = 本体の `ButtonVariant`・既定 OutlineSecondary)。離して置く・色を別にするときは、ボタン 1 つのフィールドを並べる。値を持たない・サーバーの処理なし (ホストの結線なし)
- **機能**: 置いたモジュールのデータを JSON で出し入れする。コピーはクリップボード (書けなければ `ComponentDialog` の入力欄に出す)。貼り付けはいつも `ComponentDialog` の入力欄 (クリップボードを読みに行くとブラウザが許可を求める・断る)。★入力欄には今の JSON を全部選んだ状態で入れておく = 貼れば置き換わり、クリップボードを読めなくても、ここで今の内容を読める
- **★ページの中の JavaScript の口は持たない** (0.42.0 の `window.jsonTransfer` は廃止。2026-12-26 ユーザー決定): JS の実行は会社の設定などで止められることがある。操作はボタンだけで、CSS セレクタとボタンの名前を文書に載せる
- **スキーマ** (`CreateSchemaAsync`): その画面のモジュールと、行・埋め込みのモジュールの説明。AppMetadataField と同じ `Metadata/AppDocument` が作る (モジュールの分は同じ内容)
- **JSON の形**: モジュールのデータ (`ModuleData`) そのまま = `JsonConverterEx.SerializeObject(Module.GetData())`。Extras で別の形に直さない (フィールドの型ごとの対応表を持たない = 本体・Extras・カスタムのフィールドが全部そのまま通る。2026-12-25 ユーザー決定)
- **入れる (`JsonTransferField.SetJsonAsync`)**: 先に確かめて、合わなければ何も変えずに理由を返す (`CanApply` が偽 = `IsEnabled` が false・モジュールが表示専用 (編集履歴の復元と同じ条件)・前の反映の途中 / モジュール名が違う / 項目ごとの null (本体は「空にする」と読み、参照するだけの一覧なら全部の行を消す) / 画面に無いフィールド名・項目のデータの型 (`Design.CreateData()` の型) と違う = `Check` がモジュールの設計と突き合わせる。従属レコードの宣言を辿って行の中まで・場所つきの名前 `Items[0].Qty` で返す。本体は型の違うデータを例外にせず値を空にし、無い名前は黙って飛ばすので、先に見ないと `ok` で返ってしまう) → 添付 (`FileFieldData`) を行の中まで外す → `TrimAsync` (下) → 本体 `Module.ApplyRecordAsync(data, null)` (編集履歴の復元と同じ差し替えの手順。システムの項目・リンク越し・書き込み権限なし・参照するだけの一覧は本体が飛ばす)。保存はしない。反映 0 件は失敗として返す
  - ★本体の規則のままでは困る所は、本体に渡す前にデータから外す。外す所は `TrimAsync` の 1 か所 (理由つきで並べてある。足すときもここ)。レビューのたびに「出した JSON をそのまま入れただけで壊れる」経路が見つかった所なので、変えるときは `出したJSONをそのまま入れても何も変わらない` (変更なし・送信なし・読み出しなし) を先に見る
  - 今の値と同じ項目は外す (`IsSame` = JSON にして比べる。本体の値の項目は同じ値なら `SetDataAsync` が何もしないが、そのガードを持たないフィールドもある)。行が今あるものと同じ一覧 (足す行・外す行・入れる項目が無い) は一覧ごと外す (本体は差し替えの最後に必ず `RefreshOwnedRecordsAsync` を呼び、TagField はそこで変更が無くても `OnDataChanged` を上げる)。同じものだけだった JSON は成功で返す。★今ある行に当てた行のデータからは、同じ値の項目を外さない (`isRow`): 本体は値の項目を先に入れるので、一覧の条件が見ている項目を変えた JSON では連動で一覧が読み直され、行は新しい行として足される。外してあると中身の欠けた行が足される
  - 従属レコードの行のデータは、画面に出ているもの (`IsInLayout`) だけを出し入れする (出すときも入れるときも・行の中まで)。レイアウトに置いていない一覧は行を読み込んでいないので `GetData` が空の一覧を返す。それを入れると本体は行を読んで「JSON に無い行」として全部外す (= 取り出した JSON をそのまま入れただけで子の行が全部削除になる)。出す前には、JSON に出る従属レコード (`GetData()` が `IOwnedRecordsData` のもの) を行の中まで読んでおく (`LoadShownRecordsAsync`。行の中の TagField など。★データを持たない Calendar / Gantt / TaskBoard / MarkerList は読まない = これらの `LoadOwnedRecordsAsync` は無条件に読み直して未保存の変更を捨てる)
  - 全部の行を持っていない一覧 (宣言の `HoldsAllRecords` が false) は入れない (2 ページ目で入れると、今のページの行を全部外して JSON の行を新しい行として足す)。SearchField で絞り込んだ一覧は見分けられない (文書に書いてある)
  - 新しく足す行 (今ある行と Id で突き合わない行。未保存の行も) の中の行のデータは外す (行のモジュールがまだ無いので、出ているか・埋め込みの付け替えにならないかを確かめられない)。取り出したときのままの一覧は入れない (`IsSameRowsAsync`。貼り付けの欄に今の JSON が入っているので、ほかの項目だけ書き換えて入れるのが普通の操作)。一覧を書き換えたときは、未保存の行は末尾に作り直される
  - サーバーだけが書く項目 (`IEditHistoryExcludedFieldDesign` = ApprovalFlowField の参照) は外す (今ある行はフィールドから、新しく足す行は行のモジュールの設計から。編集履歴の復元と同じ。入れると画面の承認の操作が別のフローへ向く)
  - 入れる前に外すもの (`TrimAsync` の forApply): 従属レコードとして宣言されていない行のデータ (DbColumn の無い ModuleField は本体が値として `SetDataAsync` する = 中を確かめられず、中の一覧は今の行を全部消して作り直す。参照するだけの一覧・データオーナーの一覧は本体も飛ばす)、ドット名の従属レコード (リンク越しの一覧。本体は従属レコードを名前で除かない)、親が参照する行 (`IsReferencedByOwner` = ModuleField) の Id (違う Id を書くと本体は参照を付け替える)、書き込み権限のない項目 (本体も飛ばすが、残すとその違いを変更ありに数えて、変わっていない一覧まで差し替えの対象になる)
  - 取り出す方 (コピーのボタン) は `IsEnabled` / 表示専用を見ない (書けないレコードを無効にするアプリ設定 `WritePermissionDeniedBehavior.Disabled` でも読める)。入れる方だけ `CanApply`
  - `CreateData()` が null なのに従属レコードを宣言するフィールド (Gantt / Calendar / TaskBoard / MarkerList) の行は出し入れしない (`GetData` に出ない・書けば型違いで断る。文書に書いてある)
  - 反映の途中の例外 (連動のスクリプトなど) だけは、途中まで反映したまま理由を返す (`JsonTransfer_Failed`)
  - 一覧の差し替えは一覧の CanCreate / CanUpdate / CanDelete を 1 つずつは見ない (本体の `ApplyRecordAsync` の規則 = 編集履歴の復元と同じ。文書に書いてある。Extras の側で一覧の型を見て断ることはしていない)。データオーナーの一覧は従属レコードの宣言が無いので入らない
  - スクリプトのメンバーは無い (`GetJsonAsync` / `SetJsonAsync` は internal。スクリプトは本体の `this.ToJsonObject()` / `SetJsonObject`)
- **ダイアログ**: 入力欄は別の部品 `JsonTransferTextArea` (親を描き直すと `ComponentDialog` がフォーカスを外す)。開いたら入力欄が自分でフォーカスを入れて全部選ぶ (親の描画の順に頼らない。`wwwroot/jsontransfer-interop.js` の `focusText`。★`ComponentDialog` は親が描き直されるたびにフォーカスを外し、開いた直後にも 1 回起きる = 入れるだけでは外れるので、直後 1 秒の間に行き先なしで外されたら入れ直す)。クリップボードに書くのはスクリプトの `Clipboard` と共通 (読む処理は持たない)
- **ファイル**: `Designs/JsonTransferFieldDesign.cs`, `Fields/JsonTransferField.cs` (`JsonTransferResult` 同居), `Components/JsonTransferFieldComponent.razor`, `Components/JsonTransferTextArea.razor`, `wwwroot/jsontransfer-interop.js`, `Extras.SeleniumDrivers/JsonTransferFieldDriver.cs`。Example: `JsonTransferTest` (サイドバー「JsonTransfer」)。テスト: `Test/Fields/JsonTransferFieldTest`

#### AppMetadataField - アプリのメタデータ
- **状態**: 実装済み (docs/AppMetadataField.md, Extras.Designer FieldDocs/AppMetadataFieldDesign.md)
- **目的 (2026-12-26 ユーザー決定)**: アプリ全体の情報 (どの画面に何があるか・項目のスキーマ・画面の操作のしかた) を、人がたまに一度にダウンロードして取得する。MCP・API は使わない。ページの中の JavaScript の口・クリップボードへのコピーは持たない
- **★読む相手・使い道を限る言い方を書かない** (「AI 用」「AI エージェントに渡す」など。画面の文字・生成するファイル・docs・リリースノートの全部): ただのメタデータで、人が読んで操作してもよい。用途を書くと特許に触れるおそれがある (2026-12-26 ユーザー決定)
- **ファイル (いつも `app-metadata.zip`)**: `app-metadata.md` (画面の一覧 = ページフレームのメニュー → アドレス → モジュール・モジュールの一覧)・`operation-guide.md` (説明の読み方・操作のしかた。先頭の節は「データを入れるときは、まず JSON 貼り付け」= `AppMetadata_JsonFirst`。JsonTransferField のスキーマの先頭にも同じ節)・`modules/{モジュール名}.md` (画面の並び + 項目のスキーマ + 押すもの + JSON の見本)・`ResourceFolder` の中身。作るのは `Metadata/AppDocument` (JsonTransferField のスキーマと共用) と `Metadata/ScreenDocument` (画面)。項目 1 つを 1 行の JSON にする (行で検索できるように)。値を持たない・保存に載らない。サーバーに聞くのは `GuideResource` のファイルと `ResourceFolder` の中身だけ
- **画面のスキーマ** (`ScreenDocument`): `DetailLayouts` / `ListLayouts` / `SearchLayouts` の全部を、置いてある順に Markdown の箇条書きにする (1 行 = 画面の 1 行・タブと折りたたみは字下げ)。載せるのは `AppMetadataBuilder.FindPlacedAsync` が返す項目だけ (リンク越しは、辿ったモジュールと項目の全部を現在のユーザーが読めるとき)。値を持たない項目の種類はフィールドの型の名前から取る (型ごとの表を持たない)。アドレスと使うレイアウトは `ModulePages.OpenPages`。画面の情報は MCP・レコード API のメタデータには載せない (2026-12-26 ユーザー決定)
- **どのモジュールの画面かが分かるようにする**: 節ごとに CSS セレクタの行 (`CSS:`。1 件の画面 = `data-module`・一覧の画面 = `list-module`・ダイアログ = `data-module-design`。どのページで使うレイアウトかは `ModulePages.OpenPages`)、リンクの `→` は相手を選ぶ画面に出るモジュールとレイアウト。画面の要素 → モジュール → 見る節の表は `AppMetadata_Guide` の先頭。本体の目印 (上の属性・`ok-button`・`expander`・`search`・`clear`) を変えたら、ここも直す
- **一緒に入れるフォルダ** (`ResourceFolder`・2026-12-26 ユーザーの案): `Resources` の中のフォルダを、その名前のまま zip に入れる (`AppMetadataField.CreateFileAsync`。同じ名前なら作った方)。フォルダの一覧は本体の `IAppInfoService.GetResourcePathsAsync` (core 1.4.12 から。既定の実装は null = ホストが対応していない) で、ホストの `api/module_data/resource_paths` → `DesignDataStore.GetResourcePaths`。1 つでも読めなければ、足りないまま渡さず知らせる。中身は権限で変わらない (`Resources` は画面から読める場所)
- **内容**: サーバーのメタデータ API と同じ `Metadata/AppMetadataBuilder`。権限の判定だけがブラウザ版 (`Metadata/ClientMetadataAccess`)。★モジュールは本体の公開の `HasUserReadPermission` (書き込みは条件を入れ替えた設計で聞く)、項目は、権限の設定と名前だけを写した空のモジュールを本体に作らせて `FieldBase.HasUserReadPermission` / `HasUserWritePermission` を読む (独自の条件判定を書かない)。実際のモジュールは作らない (初期化のスクリプトと一覧の読み出しが動く)。`Services` を新しく作るときに画面の `IUIService` を渡さない (`UIService` は最後の `Services` を覚えるので、画面のダイアログが壊れる)
- **JSON の見本** (`Metadata/JsonTemplate`): 書ける項目のうち `JsonTransferField.SetJsonAsync` が実際に入れるものだけ。入る・入らないは JsonTransferField の `TrimAsync` と同じ (そちらを変えたらここも)
- **操作の手順** (リソース `AppMetadata_Guide` = 画面の開き方と目印・`AppMetadata_ModuleGuide` = 項目の読み方・JSON の入れ方・保存): 本体の目印 (`data-module`・`data-name`・`data-system`) の CSS セレクタと、画面に出る名前の両方で書く。短く保ち、内部用語・DB の名前を書かない。本体の目印を変えたらここも。変えたら実ブラウザで手順のとおりに動かす
- **URL** (`ModulePages.Urls`): 開けるページの無いモジュールは null (API・ブラウザ・MCP・AI チャットで共通。推測の URL を組まない)
- **ModuleNames** は載せるものを減らすだけ (行・埋め込みのモジュールは自動で付く。守りは権限)
- **設計チェック**: `GuideResource` の有無は `AppMetadataFieldDesign.ResourceExists`、`ResourceFolder` は `ResourceFolderExists` (Extras.Designer の初期化が、デザイナの `IAppInfoService` を結線する。headless でも効く)
- **速さ**: 押されるまで作らない。大きいアプリの最初の 1 回は、本体が設計を初めて読み解く時間が掛かる。20 モジュールごとに描画へ譲る
- **ファイル**: `Designs/AppMetadataFieldDesign.cs`, `Fields/AppMetadataField.cs`, `Components/AppMetadataFieldComponent.razor`, `Metadata/{ClientMetadataAccess,JsonTemplate,AppDocument,ScreenDocument}.cs`, `Extras.SeleniumDrivers/AppMetadataFieldDriver.cs`。Example: ヘッダーの `AppMetadataBar` とサイドバー「AppMetadata (受注)」(`AppMetadataTest`)・`Resources/AppGuide.md`。テスト: `Test/RestApi/RestApiMetadataTest.AppMetadataField.cs` (API が返すものとの突き合わせ・見本を入れて保存)

#### EnterFocusMoveField - Enterキーでフォーカス移動
- **状態**: 実装済み (docs/EnterFocusMoveField.md)
- **機能**: モジュール内で Enter キー押下時に次の入力要素にフォーカスを移動 (末尾→先頭ループ、tabindex尊重、IME対応)
- **UI**: なし (デザインモードでのみ `EnterFocusMove` ラベルを表示)
- **JS interop**: `wwwroot/enterfocusmove-interop.js` でモジュールルート (`[data-module]` / `[data-module-design]`) に keydown をバインド
- **除外**: `<textarea>`, `contenteditable`, `data-consumes-enter` 属性を持つ要素, Submit ボタン
- **ファイル**: `Designs/EnterFocusMoveFieldDesign.cs`, `Fields/EnterFocusMoveField.cs`, `Components/EnterFocusMoveFieldComponent.razor`, `wwwroot/enterfocusmove-interop.js`

#### LoginAccountContractField - ログインアカウント契約
- **状態**: 実装済み (Extras.Designer FieldDocs/LoginAccountContractFieldDesign.md)
- **機能**: ユーザーモジュール (CurrentUserModule) に置き、行がログインアカウントとしてどう振る舞うかを宣言する契約フィールド。役割 (フィールド参照): LoginName (必須) / ExternalLoginName (外部 IdP の突き合わせ。空なら LoginName) / IsActive (偽なら拒否) / DisplayName (Cookie の Name と TOTP の QR) / TwoFactorEmail (メール二要素の送信先)。ログイン用の書き込み専用列: DbColumnPasswordHash + Salt (照合用。空 = パスワードログイン無し)、DbColumnTotp* 3 列 (認証アプリの二要素。空 = 無効)。テンプレートのログイン (Extras.Server `PasswordLogin` = 検証の流れ 1 回呼び: 契約の確認 → `LoginLockout` → `LoginAccountStore.VerifyPasswordAsync` → `TotpLogin` / `EmailOtpLogin` → 結果 `PasswordLoginResult{Status(NotAvailable/Locked/Unauthorized/TwoFactor/Ok), Account(Ok だけ), Response(クライアントへそのまま), Detail, IsDenied}`。HTTP・監査・Cookie はホストの AccountController。★2026-10-30 ホストの Login 80 行をここへ) はこの契約だけを見る。PasswordHashField は「書く側」として別に置く
- **セッションの印 (ログイン済み Cookie の失効。SecurityStamp と同じ考え)**: 書き込み専用列 `DbColumnSessionStamp` (`[DbColumn(SessionStamp, IsWriteOnly = true)]` = DDL 生成に載る。TEXT。空 = 照合しない = 従来どおり。デザインチェックは列の存在だけ。`HasSessionStamp`)。値は `Services/SessionStamp.Create()` (サーバーだけが作る)。ログインで `LoginAccountStore` が行の印を読み (NULL なら採番 = 移行スクリプト不要)、`LoginPrincipal.Create(..., sessionStamp)` が `session_stamp` クレームに積む。リクエストごとに `LoginSessionValidation.ValidatePrincipalAsync` (ホストが Cookie の OnValidatePrincipal から呼ぶ) が `IsSessionValidAsync` で主キー 1 行を読んで照合 (キャッシュ無し = 遅延ゼロ・複数インスタンスでも DB が正本)。行無し・停止・不一致・印の無い Cookie は RejectPrincipal + SignOut (401・Cookie 削除。列を足した時点で全員再ログイン)、DB 障害は例外のまま 500 (Cookie は消さない)
- **印の書き換え (= 全端末の Cookie 失効)**: パスワード変更 (契約の PasswordField → `ApplyPasswordHash` が契約のデータに新しい印も入れる・戻り値 bool / 同じ表の別モジュールの PasswordHashField → `PasswordHashingModuleDataIO` が `RevokeSessionsAsync`)、ユーザーモジュールの保存で IsActive 偽 (同上。同じトランザクション)、管理者による全端末ログアウト (SessionRevokeButtonField が印を NULL に。次のログインで採番)。表示名だけの保存では変えない。保証は「書き換えた保存のコミット後の次の認証チェックから拒否」(全端末一括・処理中のリクエストは止めない・新しいログインは止めない)。外部 IdP は `ExternalLoginUser.SessionStamp`、モバイルチケットも本人確認時の印を持つ。直接 SQL でパスワード / 有効フラグを変えるときは印も新しい乱数に (契約)
- **ファイル**: `Designs/LoginAccountContractFieldDesign.cs` (`ContractFieldDesignBase` 派生。UI 無し)、`Data/LoginAccountContractFieldData.cs` (PasswordHash / PasswordSalt / SessionStamp)、`Services/SessionStamp.cs`、Extras.Server `Auth/LoginSessionValidation.cs`

#### EmailOtpLogin - 二要素認証 (メールのワンタイムコード)
- **状態**: 実装済み (docs/TwoFactorLogin.md)。Extras.Server `Auth/EmailOtpLogin.cs` (フィールドは無し)
- **機能**: LoginAccountContractField の TwoFactorEmail (送信先フィールド) を設定するとパスワード成功後に 6 桁コードをメールで送り入力を求める。コードはサーバーのキャッシュ (IDistributedCache) に有効期限付き。試行超過で破棄。契約の TOTP 列があれば認証アプリ優先
- **設定**: appsettings `EmailOtpLogin` (MailInfraName / Subject / Body / CodeLifetimeMinutes / MaxAttempts、すべて任意)

#### TotpResetButtonField - 認証アプリ解除ボタン (管理者用)
- **状態**: 実装済み (Extras.Designer FieldDocs/TotpResetButtonFieldDesign.md)
- **機能**: ログインユーザーモジュールの詳細画面に置き、表示中の行のユーザーの認証アプリ (TOTP) 登録を解除する。TOTP の 3 列を `DbColumn(IsWriteOnly)` で持ち、解除は「3 列を空にするデータ」を通常の Submit で書く (SubmitButtonField と同じく Module.SubmitAsync)。権限は CLB の権限モデル (UserWrite / DataWrite 条件) がそのまま効くのでサーバーに専用の入口は無い。列は契約と同じでなければならない (デザインチェック)。登録済みかは表示しない (書き込み専用列は SELECT されない)
- **ファイル**: `Designs/TotpResetButtonFieldDesign.cs`, `Data/TotpResetButtonFieldData.cs`, `Fields/TotpResetButtonField.cs`, `Components/TotpResetButtonFieldComponent.razor`

#### SessionRevokeButtonField - 全端末ログアウトボタン (管理者用)
- **状態**: 実装済み (Extras.Designer FieldDocs/SessionRevokeButtonFieldDesign.md)
- **機能**: ログインユーザーモジュールの詳細画面に置き、表示中の行のユーザーを全端末からログアウトさせる。セッションの印の列を `DbColumn(IsWriteOnly)` で持ち、「印を NULL にするデータ」を通常の Submit で書く (TotpResetButtonField と同じ形。Module.SubmitAsync)。印が NULL の行は照合で落ち、次のログインで採番される。権限は CLB の権限モデル (UserWrite / DataWrite 条件) がそのまま効くのでサーバーに専用の入口は無い。列は契約の DbColumnSessionStamp と同じでなければならない (デザインチェック)
- **ファイル**: `Designs/SessionRevokeButtonFieldDesign.cs`, `Data/SessionRevokeButtonFieldData.cs`, `Fields/SessionRevokeButtonField.cs`, `Components/SessionRevokeButtonFieldComponent.razor`

#### MyTotpResetButtonField - 自分の認証アプリ解除ボタン
- **状態**: 実装済み (Extras.Designer FieldDocs/MyTotpResetButtonFieldDesign.md)
- **機能**: ログイン中の自分の認証アプリ (TOTP) 登録を解除するボタン。表示中の行とは無関係で、どのモジュールにも置ける (設定画面・マイページ)。状態はサーバー問い合わせ (列は書き込み専用)
- **結線**: [共通の API](#共通の-api-extrastransport--extrasapi) の `TotpApi(TotpLoginSettings)` (Totp.Status / Reset。ログイン中のユーザーが対象)。専用ルートは `TotpResetClient.StatusEndPoint` / `ResetEndPoint` (互換)
- **ファイル**: `Designs/MyTotpResetButtonFieldDesign.cs`, `Fields/MyTotpResetButtonField.cs`, `Fields/TotpResetClient.cs`, `Components/MyTotpResetButtonFieldComponent.razor`

#### MCP サーバー (フィールドなし。Extras.Server `Mcp/` と `Auth/OAuth/`)
- **状態**: 実装済み・未公開 (docs/McpServer.md)。Cookie のホストだけ
- **道具の入口** `Mcp/ModuleDataMcpTools`: AI チャットの `DesignKnowledgeToolSet` + `ModuleDataAccessToolSet` (internal の `IAIChatToolSet`) を、チャットを通さずに `AIFunction` で出す。`CreateTools(HttpContext)` が接続したユーザーの権限で動く道具 (`ModuleDataMcpTool` = `AIFunction` + Title / IsReadOnly / IsDestructive の印) を返す (結果は文字列のまま返す。JSON の文字列として包むと引用符とエスケープが付く)。書く道具 (`RecordWriteTools`) は data.write のスコープがある接続にだけ入れ、中身はレコード API の `RecordWriter`。Controller を通らないので監査は道具の呼び出しごとに自分で二段に書く (`AuditLog/AuditOperation` = ミドルウェアと共用)。MCP の SDK には依存しない (SDK は net10 以降なのでホストが参照し、`McpServerTool.Create(function, options)` で道具にする)
- **業務の説明**: `documents` (AI チャットの補足文書と同じ `AIChatDocument`) → `GetInstructions` に全文か抜粋 + 道具 `read_document`
- **認可サーバー** `Auth/OAuth/OAuthServer` (docs/OAuthServer.md): MCP と連携用の API の両方の口 (`OAuthResource`) を守る。OpenIddict を保存なし (degraded mode) + Data Protection で使う。DB の表を足さない (ホストは EF Core も ASP.NET Identity も持たない)
  - クライアント: 自分で登録 = 登録の内容を Data Protection で保護した文字列がクライアント ID (`OAuthDynamicClientId`)。前もって登録 = `OAuthServerSettings.Clients` (`OAuthRegisteredClient` が起動時に検証)。表示 (`GetClient`) は、名乗った名前だけだと前もって登録した ID と紛れるので、自分で登録した方には戻り先のホストを付ける (認可で実際に使った戻り先。人が許可したトークンはその戻り先をクレーム `oauth_redirect_uri` で持ち、設定から外すとその戻り先で取ったトークンだけが止まる = `IsGrantAllowed`)
  - 誰に何を認めるか = `OAuthGrant` (口の種類ごとの可否 + スコープ)。`FindGrantAsync` が決める: 前もって登録したクライアントは登録の内容 (設定は全部の口 + `Scopes`・キーは持ち主の許可)、自分で登録したクライアントはログインした人の許可 (`ApiAccessStore.FindByUserIdAsync` の AllowLogin)。デザインに ApiAccessField が無い・ホストが `ApiAccessStore` を渡さないなら `OAuthGrant.All`。認可・トークンの要求・口の呼び出しのどれでも今の値を見る
  - 画面で発行したキー = `ApiAccessStore` (下の ApiAccessField)。`FindClientAsync` は 設定 → `cli_` の ID ならユーザーの表 → 自分で登録 の順に探す。AllowKey がオフの人のキーは無いものとして扱う。行は要求のたびに読み、トークンに入れた印 (秘密のハッシュ + 持ち主の Id) と照合する (チェック・削除・作り直しが発行済みのトークンにも効く)
  - クライアントの認証は `OAuthClientAuthentication` が全部見る: 保存なしの OpenIddict は、秘密を見ず、証明の JWT は鍵を引けずに必ず断る。そのため `ProcessAuthentication` の `ValidateRequiredTokens` の後で自前で検証して `ValidateClientAssertion` を切る
  - スコープと resource も自前 (`FindRequestedResources` / `OAuthGrant.IssuedScopes`)。`OAuthResource` は口のパスと種類 (`OAuthResourceKind.Rest` / `Mcp`) だけを持ち、口ごとのスコープの上限は無い。OpenIddict の `ValidateScopes` / `ValidateResourceParameter` は外してある (知らないスコープ 1 つで要求の全体を断る・形の悪い resource を invalid_target で返さない)。`Validate〜` の段階の Reject は戻り先へ返らず、`Handle〜` の段階なら返るので、invalid_scope / invalid_target は Handle で出す
  - 系列 (1 回の認可から続くトークン全部) の番号をトークンに入れ、使用済みと失効を `OAuthTokenStore` (`IDistributedCache`) に置く。`OAuthBearerHandler` が要求のたびに 宛先・クライアント・系列・セッションの印 (`LoginAccountStore.IsSessionValidAsync`) と、人ごとの許可 (つなぎ方・その口の種類。外れていれば 401) を見て、スコープを今認めている分に絞る (書く口は 403)。キャッシュの失敗は例外のまま上げる (通さない)
  - client_credentials のユーザーは、キーなら持ち主の Id (`LoginAccountStore.SignInByUserIdAsync`)、設定のクライアントならジョブと同じ `ServiceAccounts` から引く。印が空のユーザーには採番する (`LoginAccountStore.SignInByLoginNameAsync`)
  - 認証スキーム `OAuthBearer` は `ReadPolicy` / `WritePolicy` だけが使う (既定のスキームは Cookie のまま = トークンで画面用の API には入れない)
- **テスト**: `Extras.Test/Auth/OAuthServerFlowTest` (認可コードの通し)・`OAuthServerResourceTest` (宛先・スコープ・更新・失効)・`OAuthServerClientTest` (前もって登録したクライアント)・`ApiAccessFieldTest` (人ごとの許可とキー)。土台は `OAuthServerTestBase` (TestServer)。`AI/ModuleDataAccessToolSetDbTest` の MCP の道具・`RestApi/RecordMcpToolsTest` (書く道具と監査)

#### ApiAccessField - 外からのアクセスの、人ごとの許可
- **状態**: 実装済み・未公開 (docs/OAuthServer.md「人ごとの許可」「キーを発行する」, Extras.Designer FieldDocs/ApiAccessFieldDesign.md)
- **機能**: 外から (REST API・MCP。まとめて「API」と呼ぶ) のアクセスを人ごとに許す設定。ログインユーザーのモジュールに置く (1 行 = 1 人・アプリに 1 つ)。許可は役割 (キー・ログイン / REST・MCP / 書き込み) に指定した BooleanField の値。役割は使うものだけ指定する: 空の役割は誰にも許さない (書き込みが空なら誰も読むだけ)・つなぎ方と口は 1 つずつ要る (デザインチェック `:6`)・同じ BooleanField を複数の役割に指定してよい・`ClientIdField` と `DbColumnSecretHash` が必須 (`:1`) なのは `AllowKeyField` を指定したときだけ (指定しなければ発行のボタンは出ず、サーバーも ID と秘密の列を読まない)。人でない相手には、その連携のためのユーザーを作ってキーを発行する (キーは 1 人に 1 つ・持ち主の権限で動く)
- **キーの発行**: 発行のボタンが ID と秘密を作り、通常の保存で ID と秘密の SHA-256 だけを送る (権限はモジュールの条件がそのまま効く・専用の入口は無い)。秘密は成功した直後のダイアログで 1 回だけ出す
- **ID を TextField にしている理由**: 書き込み専用の列を持つフィールドは、フィールドごと読み出しに出ない (`SelectSqlCreator` がフィールド単位で外す)。同じフィールドに ID も持たせると、開き直した画面が発行済みと分からず ID を作り直す
- **発行済みかは押したときに保存済みの行を読んで決める** (`ReadClientIdAsync`)。画面に ID を置いていない・開いた後にほかの画面で発行した行でも ID を変えないため。新規の行に写ってきた ID は使わない
- **保存が false・例外のときは「発行できたか分からない」と案内する** (`ApiAccess_SaveUnknown`)。本体の `Module.SubmitAsync` は、サーバーが断った・通信の失敗・保存の後の読み直しの失敗を区別せずに false (読み直しの通信の失敗は例外) で返す。保存されていれば前の秘密はもう使えない
- **サーバー**: `Auth/OAuth/ApiAccessStore` が表を直接読む (トークンを出すときは利用者がまだいない)。論理削除の条件・SQL の方言は `LoginAccountStore` と共用。デザインの誤り (2 つ以上置いた・役割の列が無い等) は読むときの例外にする (人ごとの許可を見ない、設定のクライアントは止めない)。チェックの NULL は許していない
- **守り**: 許可の項目を本人が書き換えられると自分に許可を出せる・キーをほかの人が作り直せるとその人として動ける → 役割に指定した許可の項目・クライアント ID・ApiAccessField 自身と、その条件が見る CurrentUser の項目 (管理者の印。Id 以外。条件をたどって全部) を、書き込み条件を持つ PermissionField の対象にする。守られていない項目ごとにデザインチェックのエラー (`:3`)。守りに数えるのは CurrentUser の項目だけを見る条件 (行の値を見る条件は、新しい行では素通しになり、「その行が管理者か」の意味にもなる)。UserWriteCondition に有効な条件があれば、このチェックはしない (行ごと絞っている)。本人が自分の行を編集できる設計のまま置ける。ログインユーザーのモジュールに置けないのは、読み取り条件を持つ PermissionField だけ (本体の `PermissionFieldDesign:1`。書き込み条件だけのものは本体 1.4.12 から置ける)
- **セットアップ** (`Setup/ApiAccessSetupService` / `ApiAccessSetupWindow` / CLI `api-access-setup`): モジュールは作らず、ログインユーザーのモジュール (`CurrentUserModuleDesignName`。未設定なら書く前に例外) に、選んだ許可の分のフィールド (全部なら 8 つ: `AllowApiKey`・`AllowApiLogin`・`AllowRestApi`・`AllowMcp`・`AllowApiWrite`・`ApiClientId`・`ApiAccess`・`ApiAccessPermission`) を足し、列を足す DDL を返す。選ぶのは `ApiAccessSetupOptions` の `UseKey`・`UseLogin`・`UseRest`・`UseMcp`・`UseWrite` (画面はチェック 5 つ・CLI は `--items key,login,rest,mcp,write`。既定は全部)。選ばなかったものは項目を作らず役割を空にする・キーが無ければ `ApiClientId`・秘密の列・一意の索引を作らない・つなぎ方も口も 1 つずつなら、つなぎ方の項目を作らず口の項目を両方の役割に指定する (`--items login,mcp` = MCP を読むだけ・チェック 1 つ)・つなぎ方か口が 0 なら書く前に例外。テンプレートは無く、コードで組む。レイアウト・PageFrame・UserWriteCondition には触らない。`ApiAccessPermission` (対象は足したほかの項目の全部 + 指定した管理者の項目・書き込み条件だけ) の条件は、管理者の項目 (`--admin-field`) があればそれがオンの人・無ければ「誰も満たさない」。書き込み条件が見る項目 (管理者の印) も同じ条件で守る (本人が自分を管理者にしてから許可を出せないように。条件を自分で書くときは、条件が見る項目も対象に足す)。`ApiClientId` の `TextEditEmptyType` は Null (長さ 0 の文字だと 2 人目で一意の索引に当たる)。クライアント ID の一意の索引は、未発行の行 (NULL) が何行あってもよい形で張る (SQL Server は絞り込み付き)
- **Example**: `AppUser` にセットアップ (全部を選んだとき) と同じ 8 つを置いてある。`ApiAccessPermission` の条件は Role が管理者の人で、条件が見る Role も対象に入れてある (列は `SampleData/base_tables.sql` と `Setup/Program.cs` の `addedColumns`)
- **ファイル**: `Designs/ApiAccessFieldDesign.cs`, `Data/ApiAccessFieldData.cs`, `Fields/ApiAccessField.cs` (`ApiAccessCredential` 同居), `Components/ApiAccessFieldComponent.razor`, `Components/ApiAccessCredentialView.razor`
- **テスト**: `Extras.Test/Auth/ApiAccessFieldTest` (発行からトークン・口まで。PostgreSQL は環境変数 `API_ACCESS_PG_CONNECTION` があるとき)・`ApiAccessLoginTest` (ログインして許可する流れ)・`Setup/ApiAccessSetupServiceTest`

#### レコード API (フィールドなし。Extras.Server `RestApi/`)
- **状態**: 実装済み・未公開 (docs/RestApi.md = 利用者向けの仕様。形・code・上限はここが正)
- **公開する型**: `RestApiEndpoints.MapRestApi(path, http => new RestApiService(...))` (口を開く。ルート・読む口と書く口のポリシー (`OAuthServer.ReadPolicy` / `WritePolicy`)・監査の分類と名前 (`AuditAttribute` + internal の `AuditActionName` をエンドポイントのメタデータに付け、`AuditLogMiddleware` が Controller のアクションと同じ形で記録する)・無い口の 404 をここで決める。戻り値にホストが `RequireRateLimiting` などを足す)・`RestApiService` (公開はコンストラクタだけ。口 1 つに internal のメソッド 1 つ。`HttpContext` を受けて `IResult` を返し、例外は投げない)・`RestApiOptions`。ホストに Controller は置かない (★2026-12-29 ユーザー決定: サーバーだけで完結し画面から呼ばない口なので MCP と同じ「ホストは 1 行で開くだけ」にする。Controller だとルートが文書 (openapi.json) と二重管理になり、口を足しても既存のアプリに届かない)
- **権限は本体だけ**: 読むのは全部、公開の `ModuleDataIO.GetListAsync` / `AggregateAsync`、書くのは `SubmitWithTransactionAsync` 1 回。版の読み直し・子の行の所属の確認・upsert のキー検索も `GetListAsync`。`CreateSystemAccess` は使わない
- **部品**: `RecordRequests` (要求の JSON)・`RecordReader` (読む。値が空の項目と権限で落ちた項目は、空の値を足した写しに `RestrictToReadableAsync` を当てて見分ける。そのために条件が見る項目も一緒に読む)・`RecordWriter` (REST と MCP の書き込みの全部。操作の一覧 → 誤りを全部集める → 画面の保存と同じ形の `ModuleSubmitData`)・`RecordValues` (値と JSON・版)・`ChildRecords` (子の一覧の設定と、条件への親の値の束縛)・`JsonNodes`・`RecordFiles` (添付の札。中身を DB の列に入れる添付は札を使わず、本文に base64 で書く = 失効の印などと同じ `IDistributedCache` に大きいものを預けない)・`RecordCursor`
- **条件・並び・集計の指定**は AI の道具と共用 (`AI/Chat/ModuleDataAccess/RecordQuery`・`RecordQueryBuilder`。誤りの文言だけ別。REST は strict = 黙って読み替えない)
- **更新は今の行を全部読んでから組み立てる**: 変わらない値を落とす・版を比べる・ExecuteSql と JSON の項目のあるモジュールに編集中の内容 (`CurrentEditingData`) を渡すため。書けない項目 (システムの項目・リンク越し) も今の値と同じなら変更なしとして通す (読めない項目は一律 read_only = 値を当てさせない)
- **要求の文字から再帰する所には段の上限**: fields の一覧と埋め込みは `RecordSelection.MaxRecordDepth`、条件・書き込みの入れ子は JSON の 64 段
- 楽観ロックの列が空の行 (版を増やす方式で追加した直後) にも、空であることを表す版を返す
- 作り直す行 (完全洗い替え等) の添付: 論理削除のモジュールは消した行が実体を持ち続けるので、新しい行には複製 (`FileFieldDataIO.CopyFileAsync`) を入れる
- **メタデータ** (`GET me` / `modules` / `modules/{module}` / `openapi.json`): 部品は Extras の `Metadata/` (internal。ブラウザでも使うのでサーバーの型に依存しない)
  - `FieldRules` (項目の区分・値の型・制約) / `ChildRecords` / `JsonNodes` は、読み書き (`RecordValues` / `RecordReader` / `RecordWriter`) とメタデータの両方が使う。判定を足すときはここに足す (片方だけに書くと、説明と実際の動きが食い違う)
  - `AppMetadataBuilder` が説明を作る。権限は `IMetadataAccess` に聞く (サーバーの実装 `MetadataAccess` = 本体の `AuthorizationChecker`)。使えないモジュールは、リンク先・一覧の相手としても名前を出さない。項目の権限は、当たる PermissionField の組ごとに 1 度だけ聞く (本体の判定が重い。対象の決め方は本体の internal の `GetTargetFieldNames` なので、1 項目ずつ聞いた答えと同じになることをテストで突き合わせる)
  - ★`includesScreens`: レコード API と MCP は false = レコードを持つモジュールと、読み書きできる項目だけ (画面だけのモジュール・ボタン・保存されない項目・`hasRecords`・`list.paged` は出さない)。画面の説明を載せるのは AppMetadataField とアプリの中の AI チャットだけ。`url` はレコードを開くリンクとして、どこにも載せる
  - 絞るのは「その人に使えるものだけを説明する」ためで、秘密を守る仕組みではない (設計はブラウザに送られている)
  - 値の書き方をこちらで決められない項目 (`FieldRules.IsOpaque` = 値の項目で `IConfirmCopyFieldDesign.NeedCopy` が false。コネクターの添付) は `other`・読むだけ
  - `OpenApiBuilder` は設計を見ず、説明だけから文書を作る。スキーマは名前で参照するので、モジュールが互いを指していても止まる
  - ETag は応答の内容のハッシュ (設計・権限・言語のどれが変わっても変わる)
  - AI の道具 (`DesignDescriber`) も、権限考慮版では同じ説明から制約を書く
  - 突き合わせのテスト `RestApi/RestApiMetadataTest`: 型を一通り持つモジュールで、説明 = 実際の読み書き・送信用の設計からでも同じ・OpenAPI の検査・実際の応答と本文がスキーマに合う。項目の型を足したらここに足す
- **テスト**: `Extras.Test/RestApi/` (SQLite の実 DB)

#### LoginAccountContractField のパスワード書き込み (2026-09-07)
- 契約の `PasswordField` (同モジュールの PasswordField 参照) を指定すると、`PasswordHashHelper.ApplyPasswordHash` が契約のデータ (`LoginAccountContractFieldData` = PasswordHash / PasswordSalt。印の列があれば新しい SessionStamp も) を差し込み、本体が契約の書き込み専用列へ書く。ユーザーモジュールに PasswordHashField は不要 (併用はデザインチェック エラー・ヘルパーも契約を優先)
- TOTP の 3 列は契約の列名プロパティだけ (DbColumn 属性なし)。本体の書き込みは「送られたフィールドの DbColumn メンバーを全部書く」ので、同じデータに載せるとパスワード保存で NULL 上書きされるため。`ContractFieldDesignBase.GetRoleProperties` は CandidateType.DbColumn のプロパティを役割から除外する

#### PasswordHashField - パスワードハッシュ
- **状態**: 実装済み (docs/PasswordHashField.md)
- **機能**: 平文 `PasswordField` を Submit 時にハッシュ+ソルトへ変換し、2つのDBカラムへ書き込む書き込み専用フィールド。UIなし
- **要件**: サーバ側で `CustomizedModuleDataIO` が `PasswordHashingModuleDataIO` (Extras.Server `Auth/`。本体の行書き込み `AddAsync` / `UpdateAsync` / `BulkAddAsync` を override して `PasswordHashHelper.ApplyPasswordHash(...)` を呼ぶ `ModuleDataIO` 派生) を継承するのが必須 (テンプレートは継承済み。Helper は Extras 本体に同梱)。行を書く直前の変換なので、保存だけでなくシステム権限の内部書き込み (`ModuleDataIOSystemAccess`・ホストの `AddSystemRecordAsync`) も通り、本体のフィールド書き込み権限の検査の後に入る (ハッシュ列の書き込み権限は見ない。ユーザーが書くのは PasswordField)。自前で override して ApplyPasswordHash を呼ぶ形も動く
- **ファイル**: `Designs/PasswordHashFieldDesign.cs`, `Fields/PasswordHashField.cs`, `Data/PasswordHashFieldData.cs`, `Components/PasswordHashFieldComponent.razor`

#### OrientationLockField - 画面の向き制御
- **状態**: 実装済み (docs/OrientationLockField.md)
- **機能**: タッチ端末で画面の向き(横/縦)が指定と異なるとき、全画面オーバーレイで回転を促す。CSSメディアクエリ (`pointer: coarse`) のみで制御 (JS不要)
- **UI**: デザインモードでは `OrientationLock (...)` プレースホルダを表示
- **ファイル**: `Designs/OrientationLockFieldDesign.cs`, `Fields/OrientationLockField.cs`, `Components/OrientationLockFieldComponent.razor`

### 実験済みプロトタイプ (Experiments/)
- **タスクガントチャート** (`TaskGantt.razor`): SVGベース、ドラッグ移動/リサイズ、タスク依存線、スナップ。→ `GanttField` として製品化済み
- **設備稼働ガントチャート** (`DeviceStateGantt.razor`): SVGベース、ステータス色分け(正常/警告/異常)、時間軸

---

## フィールド型の実装パターン

### ファイル構成

Extrasでは以下の3ファイル構成が基本 (データなしフィールドの場合):

| ファイル | 配置先 | 役割 |
|---|---|---|
| `XxxFieldDesign.cs` | `Designs/` | デザイン時定義 (JSON永続化) |
| `XxxField.cs` | `Fields/` | ランタイムロジック |
| `XxxFieldComponent.razor` | `Components/` | Blazor UI + `.razor.css` |

値を持つフィールドは `Data/XxxFieldData.cs` も必要 (4ファイル構成。データクラスは `Data/` に配置)。

### ★フィールドを足す・変えるときに一緒に直す所

コードだけ直して終わりにしない。プロパティ・スクリプトのメンバー・設計チェック・CSS のクラス・画面の操作を足す・変える・消すたびに、次を上から確かめる (当てはまらない行は飛ばす)。

| 直す所 | 読む人 | 直すとき |
|---|---|---|
| `Extras.Designer/FieldDocs/XxxFieldDesign.md` | CCFD (AI がデザインを作るとき) | プロパティ・設計チェック・スクリプトのメンバー・置き方の制約が変わった。**新しいフィールドなら新しく作る**。書くのは設定のしかたと制約だけ (経緯・計測の数値は書かない)。設計チェックで分からず「動かない」だけになる置き方は必ず書く |
| `Extras.Designer/ScriptObjectDocs/Xxx.md` | CCFD | スクリプトに公開するオブジェクト (フィールド以外) を足した・変えた |
| `Extras.Designer/SpecDocs/Xxx.md` | CCFD | フィールドの無い機能 (サーバー機能・セットアップ) を足した・変えた |
| `docs/Xxx.md` | 利用者 | 仕様が変わった (仕様の正本)。同じ文書の中の古い記述も探して直す |
| `docs/Xxx-CSS-Customization.md` | 利用者 (見た目を変える人) | CSS のクラスを足した・改名した |
| `Properties/Resources.resx` / `Resources.ja-JP.resx` / `Resources.Designer.cs` | デザイナの利用者 | プロパティの表示名・設計チェックの文言・画面の文言 (3 ファイルを揃える) |
| `Extras.SeleniumDrivers/XxxFieldDriver.cs` | e2e テスト | 画面の操作・要素の構造・クラスが変わった |
| `Source/Example/Design/Modules/*.mod.json` | Example・テスト | プロパティを改名した・消した (JSON のキー)。表や列を足したら `Source/Example/SampleData` の SQL も |
| `README.md` のフィールド一覧 | 利用者 | フィールドを足した |
| この `CLAUDE.md` の該当の節 | 次の作業者 | 実装の地図と罠だけを書く (経緯・数値・確認の記録は `docs/` に) |

改名・削除のあとは、古い名前を `git grep` で探して 0 件にする (上の文書と JSON も対象)。

### 名前空間

```
Codeer.LowCode.Blazor.Extras.Designs     # デザインクラス
Codeer.LowCode.Blazor.Extras.Fields      # ランタイムクラス
Codeer.LowCode.Blazor.Extras.Components  # Blazorコンポーネント
```

### デザインクラスのテンプレート

```csharp
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.DesignLogic.Refactor;
using Codeer.LowCode.Blazor.Extras.Components;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Designs
{
    public class XxxFieldDesign() : FieldDesignBase(typeof(XxxFieldDesign).FullName!)
    {
        // デザイナーで設定可能なプロパティ
        [Designer(CandidateType = CandidateType.Field)]
        public string SomeField { get; set; } = string.Empty;

        [Designer(CandidateType = CandidateType.ScriptEvent)]
        public string OnSomeEvent { get; set; } = string.Empty;

        public override string GetWebComponentTypeFullName() => typeof(XxxFieldComponent).FullName!;
        public override string GetSearchWebComponentTypeFullName() => string.Empty;
        public override string GetSearchControlTypeFullName() => string.Empty;
        public override FieldDataBase? CreateData() => null;
        public override FieldBase CreateField() => new XxxField(this);

        public override List<DesignCheckInfo> CheckDesign(DesignCheckContext context)
        {
            var result = base.CheckDesign(context);
            // フィールド参照の存在チェック
            context.CheckFieldFieldExistence(Name, nameof(SomeField), SomeField).AddTo(result);
            return result;
        }

        public override RenameResult ChangeName(RenameContext context)
            => context.Builder(base.ChangeName(context))
                .AddField(SomeField, x => SomeField = x)
                .Build();
    }
}
```

### ランタイムクラスのテンプレート

```csharp
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Script;

namespace Codeer.LowCode.Blazor.Extras.Fields
{
    public class XxxField(XxxFieldDesign design) : FieldBase<XxxFieldDesign>(design)
    {
        public override bool IsModified => false;
        public override FieldDataBase? GetData() => null;
        public override FieldSubmitData GetSubmitData() => new();
        public override Task SetDataAsync(FieldDataBase? fieldDataBase) => Task.CompletedTask;

        [ScriptHide]
        public override async Task InitializeDataAsync(FieldDataBase? fieldDataBase)
        {
            // 初期化ロジック
        }
    }
}
```

### Blazorコンポーネントのテンプレート

```razor
@using Codeer.LowCode.Blazor.Components
@using Codeer.LowCode.Blazor.Extras.Fields
@inherits FieldComponentBase<XxxField>

<div>
  <!-- UI実装 -->
</div>

@code {
    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();
    }
}
```

## 本体の主要クラス階層 (参照情報)

### フィールドデザイン基底クラス

```
FieldDesignBase                        # 全フィールドの基底 (データなし)
├── ValueFieldDesignBase               # 値を持つフィールド
│   └── DbValueFieldDesignBase         # DB列にマッピングされるフィールド
└── ListFieldDesignBase                # リスト系フィールド
```

### フィールドランタイム基底クラス

```
FieldBase : IUIContext                 # 全フィールドの基底
└── FieldBase<TDesign>                 # デザイン型付き
    └── ValueFieldBase<TDesign, TData, TValue>  # 値あり (Source/Current/IsModified)
```

### 主要インターフェース

- **`ISearchResultsViewFieldDesign`** - 検索条件を持つフィールドデザイン (`SearchCondition`)
- **`ISearchResultsViewField`** - 検索結果を表示するフィールド (`SetAdditionalConditionAsync`, `ReloadAsync`)
- **`IDataDependentField`** - 他フィールドのデータに依存するフィールド (`GetDependencyFields()`)
- **`IDisplayName`** - 表示名を持つフィールド

### 本体の主要フィールド型 (参照用)

TextField, NumberField, BooleanField, DateField, DateTimeField, TimeField,
SelectField, RadioGroupField, LinkField, IdField, FileField,
ListField, DetailListField, TileListField, SearchField,
ButtonField, SubmitButtonField, LabelField, ImageViewerField,
ModuleField, ProCodeField, ExecuteSqlField, QueryField

### データフロー

```
ModuleData → Module.InitializeDataAsync() → Field.InitializeDataAsync()
→ ユーザー操作
→ GetSubmitData() → ModuleDataService.SaveAsync()
```

### 子モジュール操作 (カレンダー等で使用)

```csharp
// 検索してモジュール一覧取得
var items = await this.GetChildModulesAsync(searchCondition, ModuleLayoutType.Detail, layoutName);

// 新規モジュール作成
var mod = await this.CreateChildModuleAsync(moduleName, ModuleLayoutType.Detail, layoutName);

// ダイアログ表示
var result = await mod.ShowDialogAsync("OK", "Cancel");

// 保存
await mod.SubmitAsync();
```

## Designer属性の使い方

```csharp
[Designer]                                          // 基本プロパティ (デザイナーUIに表示)
[Designer(Scope = DesignerScope.All)]               // 全スコープで表示
[Designer(CandidateType = CandidateType.Field)]     // フィールド名の候補リスト
[Designer(CandidateType = CandidateType.ScriptEvent)]  // スクリプトイベント
[Designer(CandidateType = CandidateType.DetailLayout)] // DetailLayout候補
[Designer(CandidateType = CandidateType.Resource)]  // リソースパス候補

[ModuleMember(Member = "...")]                      // どのモジュールのメンバーか
[TargetFieldType(Types = [typeof(TextFieldDesign)])] // 対象フィールド型を制限
[Layout(ModuleNameMember = "...")]                  // レイアウト候補のモジュール指定
[ScriptMethod(ArgumentTypes = ["string"], ArgumentNames = ["id"])]  // スクリプトイベントの引数定義
```

## Script関連属性

```csharp
[ScriptHide]                           // スクリプトから非表示
[ScriptName("Reload")]                 // スクリプト内での名前 (メソッド名からAsyncを除く等)
[ScriptMethodToProperty("Value")]      // 非同期メソッドをプロパティとして公開
```

## コード規約

- **privateフィールド**: `_camelCase`
- **publicプロパティ**: `PascalCase`
- **非同期メソッド**: `Async` サフィックス
- C#: インデント4スペース / Razor, CSS: インデント2スペース
- 改行: CRLF、末尾改行あり
- コードビハインドファイルは使わない (`.razor` 内の `@code {}` に記述)
- CSSスコープファイル (`.razor.css`) を各コンポーネントに配置

## 本体ソースの参照先

フィールド実装の参考にする場合、本体ソースは以下から読める (本体リポジトリの場所は `CLAUDE.local.md`):

```
<本体リポジトリ>\Source\Codeer.LowCode.Blazor\
├── Repository\Design\          # デザインクラスの実装例
├── OperatingModel\             # ランタイムクラスの実装例
├── Components\Fields\          # Blazorコンポーネントの実装例
├── Repository\Data\            # データクラスの実装例
└── DataIO\                     # FieldBase拡張メソッド (GetChildModulesAsync等)
```

特に参考になるファイル:
- `ListField` 系: `ListFieldDesignBase.cs`, `ListField.cs`, `ListFieldComponent.razor`
- `CalendarField` の元になったパターン: `ISearchResultsViewField` の実装

## 今後追加予定のフィールド

(ガントチャート / カンバンボード / リッチテキストエディタ は実装済み。「既存フィールド」参照)

- **チャート/ダッシュボード** (ChartField) - 各種グラフ表示
- **署名パッド** (SignatureField) - 手書き署名キャプチャ
- **地図** (MapField) - 位置データ可視化
