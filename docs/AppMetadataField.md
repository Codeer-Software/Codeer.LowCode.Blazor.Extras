# AppMetadataField - アプリのメタデータ

アプリ全体のメタデータをまとめてダウンロードするボタンです。どの画面に何があるか・項目の型や候補・画面の操作のしかたが、Markdown のファイルに分かれて 1 つの zip (`app-metadata.zip`) に入ります。

設計と、ログインしている人の権限から作られるので、手で書く必要はありません。アプリの資料として読む・別の道具に読み込ませるなど、使い道は決まっていません。

## 使い方 (利用者)

1. ボタンを押して、`app-metadata.zip` をダウンロードする
2. 展開して、`app-metadata.md` から見る

アプリが更新されたら、取り直して入れ替えます。`app-metadata.md` の先頭に、作った日時が入っています。

## 置き方 (設計者)

モジュールの詳細レイアウトに 1 つ置きます。どこに置いても、内容は同じです。押すのはたまになので、ヘルプや設定の画面が向いています。どの画面からでも押せるようにしたいときは、ページフレームのヘッダーやサイドバーに使うモジュールに置きます。

データを JSON でまとめて入れる画面には、[JsonTransferField](JsonTransferField.md) も置きます。

## デザイナー設定プロパティ

| プロパティ | 型 | 既定 | 説明 |
|---|---|---|---|
| Text | string | (空) | ボタンの文字。空なら文字を出しません |
| Icon | string | bi bi-file-earmark-zip | ボタンのアイコン。空ならアイコンを出しません |
| Variant | ButtonVariant | OutlineSecondary | ボタンの色と形 (本体のボタンと同じ) |
| GuideResource | string | (空) | 業務の説明。`Resources` に置いた Markdown のファイル。`app-metadata.md` の先頭にそのまま載ります |
| ResourceFolder | string | (空) | 一緒に入れるフォルダ。`Resources` からの相対パス (例: `Manuals`)。指定すると、フォルダの中身 (サブフォルダも) が同じ zip に入ります |
| ModuleNames | List\<string\> | (空) | 載せるモジュール。空なら、使えるモジュールの全部。載せたモジュールの一覧の行・埋め込みのモジュールは、書かなくても付きます |

`ModuleNames` は、載せるものを減らすための設定です。隠すための設定ではありません。

### 業務の説明に書くこと

設計から分からないことだけを、短く書きます。項目の名前・型・候補は自動で載るので要りません。

```md
# 受注管理

- 受注は「見積中」で登録し、注文書が届いたら「受注」にします
- 受注番号は `ORD-` と 4 桁の数字です
- 「金額」は明細の 数量 × 単価 の合計です。明細を変えたら入れ直します
```

このファイルは、ほかの `Resources` のファイルと同じく、画面から読めるものです。見せてはいけないことは書きません。[MCP](McpServer.md) にも同じ説明を渡すには、MCP に渡すフォルダの中のファイルを指定します。

### 一緒に入れるフォルダ

業務の資料や手順書を、メタデータと一緒に配れます。`Resources` にフォルダを作って、中に置きます。

```
Resources/
  Manuals/
    受注の手順.md
    見本/
      注文書の例.pdf
```

`ResourceFolder` を `Manuals` にすると、zip の中は次のようになります。フォルダは、その名前のまま入ります (`Docs/Manuals` を指定したときも `Manuals`)。

```
app-metadata.md          自動で作られるファイル
operation-guide.md       〃
modules/Order.md         〃 (モジュールごと)
Manuals/受注の手順.md
Manuals/見本/注文書の例.pdf
```

- 入っているファイルの名前は、`app-metadata.md` にも載ります
- 自動で作られるファイルと同じ名前のファイルは入りません (自動で作られる方が入ります)
- フォルダの中身は、ダウンロードした人の全員に同じものが渡ります。権限で変わるのは、自動で作られるファイルだけです。`Resources` はアプリに入れる人なら誰でも読める場所なので、見せてはいけない資料は置きません
- フォルダを読めないときは、足りないまま渡さず、理由を知らせてダウンロードしません

ホスト (アプリのサーバーと画面のプログラム) に、フォルダの一覧を返す処理が要ります。今のテンプレートには入っています。前からあるアプリでは、次の 2 つを足します。

```csharp
// サーバー: ModuleDataController
[HttpGet("resource_paths")]
public IReadOnlyList<string> GetResourcePaths(string? folder)
    => AppDesign.Store.GetResourcePaths(folder ?? string.Empty);

// 画面: AppInfoService
public async Task<IReadOnlyList<string>?> GetResourcePathsAsync(string folder)
    => await _http.GetFromJsonAsync<List<string>>($"api/module_data/resource_paths?folder={Uri.EscapeDataString(folder)}");
```

同じ `AppInfoService` の `GetResourceAsync` も、次の形にします (名前に `&`・`#`・`+` などの記号のあるファイルを読む・無いファイルを空のファイルと見分ける)。

```csharp
public async Task<MemoryStream?> GetResourceAsync(string resourcePath)
{
    var result = await _http.GetAsync($"api/module_data/resource?resource={Uri.EscapeDataString(resourcePath)}", false);
    if (result?.Content.Headers.ContentType == null) return null;
    return (MemoryStream)await result.Content.ReadAsStreamAsync();
}
```

## ファイルの内容

| ファイル | 内容 |
|---|---|
| `app-metadata.md` | アプリのアドレス・作った日時・業務の説明・画面の一覧 (メニューの場所と名前 → アドレス → モジュール)・モジュールの一覧 (名前・呼び名・アドレス・できること) |
| `operation-guide.md` | データを入れるときは、まず「JSON 貼り付け」のボタンがあるかを見ること (先頭の節。あれば入力欄を 1 つずつ調べない)。今出ている画面やダイアログがどのモジュールのものかの見分け方。画面の操作のしかた (画面の開き方・一覧の検索・リンクの相手の選び方・JSON での入れ方・値の書き方・保存)。説明の読み方 |
| `modules/モジュール名.md` | モジュールごとの、画面と項目 |

モジュールのファイルには、次のものが入ります。

- **開くアドレス**: 一覧と 1 件の画面のアドレス・使うレイアウト・一覧の画面のボタン (新規作成など)
- **1 件の画面・一覧の列・検索欄**: レイアウトごとに、置いてあるものを画面の並びの順で書いたもの。保存されない画面だけの項目・ボタン・ラベル・リンク先の項目も載ります。見出しの下に、その節の項目を指す CSS セレクタがあります (画面・ダイアログ・一覧の画面で違います)
- **項目**: レコードとして保存される項目のスキーマ (型・必須・候補・リンク先など)
- **押すもの**: 1 件の画面のボタンと、その CSS セレクタ
- **JSON の見本**

画面の書き方の例です。1 行が画面の 1 行で、` ｜ ` が横の区切りです。

```md
## 1 件の画面

CSS: 1 件の画面 `[data-module='Order'] [data-name='項目名']` ｜ ダイアログ `[data-module-design='Order'] [data-name='項目名']`

- `OrderNo` 受注番号 [text] ｜ `OrderDate` 受注日 [date]
- `Customer` 得意先 [link] → `Customer` 一覧の列 / 検索欄 ｜ `Customer.Phone` 電話番号 [text, 読み取り専用]
- タブ「明細」
  - `Details` [List] → `OrderDetail` 一覧の列
- タブ「備考」
  - `Note` 備考 [text]
- `Save` 登録 [SubmitButton]

## 検索欄

CSS: 一覧の画面 `[list-module='Order'] [data-system='search-field'] [data-name='項目名']` ｜ 検索 `[list-module='Order'] [data-system='search-field'] [data-system='search']` ｜ 条件を消す `[list-module='Order'] [data-system='search-field'] [data-system='clear']`

- `OrderNo` 受注番号 [text]
```

`→` は、その中に出るモジュールです。リンクの `→` は、相手を選ぶ画面に出るものです。

項目の説明の形は、レコード API の `GET /api/v1/modules/{module}` と同じです。項目の意味は [レコード API の文書](RestApi.md) にあります。

### JSON の見本

JsonTransferField がそのまま受ける形の見本です。値は全部 `null` で、一覧には行が 1 つ入っています。

- 載るのは、その人が書けて、JSON で入る項目だけです。載らないもの: 読み取り専用の項目・Id などのシステムの項目・添付ファイル (コネクターの添付など `type` が `other` の項目も)・行を親のレコードの中に持つ一覧・ページで読む一覧と最大読み込み件数のある一覧・行の中の一覧と埋め込み
- 親への結び付きのように自動で入る項目 (`list.presetFields`) は、行の見本に載りません
- 設計から作るので、レイアウトに置いていない一覧も載ります (画面に無い一覧は、入れても反映されません)
- レコードとして保存される項目だけです。書ける項目が 1 つも無いモジュールには見本がありません

## 権限と、サーバーの API との違い

- 読めないモジュールと項目は出ません。書けない項目は `readOnly` になります。判定は、本体が画面で使っているものと同じです。権限の違う人どうしでは内容が違うので、使う本人がダウンロードします
- **秘密を守る仕組みではありません。** その人に使えるものだけを説明するために絞っています。画面の設計 (モジュール・項目・スクリプト) は、画面を動かすために利用者のブラウザに送られているので、設計の中には見せてはいけないことを書きません。データを守るのは、読み書きのときにサーバーが見る権限です
- スクリプトで隠した・読み取り専用にした項目は、普通の項目として出ます。どんなときに隠れるかなどは、業務の説明 (`GuideResource`) か一緒に入れるフォルダの資料に書いて補います。書かせたくない項目は、モジュールの権限か PermissionField で絞ります
- レコードの内容で変わる条件は、`conditional` (書けるかはレコードによる) と出ます
- DB の表や列の名前は出ません。レコードの中身も入りません
- 項目の説明は、レコード API が同じ人に返すものと同じです。ここにだけあるのは、画面の情報です: 画面の一覧・画面ごとの並び・画面だけのモジュール・レコードを持つかの印 (`hasRecords`)・画面でページに分かれる一覧の印 (`list.paged`)・押すもの・JSON の見本
- `title` と `url` は、自分に送られたページフレームだけから作ります (その人が開けないページフレームにしか画面が無いモジュールは、API では `url` があり、ここにはありません)
- サーバーに聞くのは、`GuideResource` のファイルと `ResourceFolder` のフォルダの中身だけです

## モジュールの多いアプリ

ボタンを押したときに作るので、置いてあるだけでは画面の表示に影響しません。モジュールが数百あるアプリでは、最初の 1 回に時間が掛かり (全部のモジュールの設計を読み解くため)、全体の量も多くなります。要るモジュールが決まっているなら、`ModuleNames` で絞ります。

## 設計チェック

- `ModuleNames` のモジュールが無い
- `GuideResource` のファイルが無い
- `ResourceFolder` のフォルダにファイルが無い

## CSS カスタマイズ

外枠は `data-system="app-metadata"`、ボタンは `data-system="app-metadata-download"` を持ちます。
