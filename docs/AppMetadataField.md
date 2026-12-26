# AppMetadataField - アプリの説明 (AI 用)

アプリの構成・項目の意味・入れられる値・データの JSON の形を、ブラウザを操作する AI エージェントに渡す部品です。AI は画面を 1 つずつ探り回らずに、最初にアプリの全体を知ることができます。

- AI は、ページの中の JavaScript (`window.appMetadata`) で読みます
- 人は、ボタンを押すと同じ内容がクリップボードに入るので、AI のチャットに貼り付けて使います
- 説明は設計と、ログインしている人の権限から作られます。設計を変えれば説明も変わります
- 画面のデータの受け渡しは [JsonTransferField](JsonTransferField.md) です。組み合わせると、説明の見本 (`jsonTemplate`) に値を入れて、そのまま画面に入れられます

## 置き方

ページフレームのヘッダー (またはサイドバー) に使うモジュールの詳細レイアウトに 1 つ置きます。どの画面を開いていても使えます。普通の画面に置くこともできます (その画面が出ている間だけ使えます)。両方に置いても構いません。そのときは後から出たもの (ふつうは本文の側) が答えるので、`GuideResource` と `ModuleNames` は同じにします。

画面の見た目を変えたくないときは、`ShowButton` を false にします。何も出ませんが、JavaScript は使えます。

## デザイナー設定プロパティ

| プロパティ | 型 | 既定 | 説明 |
|---|---|---|---|
| ShowButton | bool | true | ボタンを出す。false でも JavaScript は使えます |
| Text | string | (空) | ボタンの文字。空なら文字を出しません |
| Icon | string | bi bi-robot | ボタンのアイコン。空ならアイコンを出しません |
| Variant | ButtonVariant | OutlineSecondary | ボタンの色と形 (本体のボタンと同じ) |
| GuideResource | string | (空) | 業務の説明。`Resources` に置いた Markdown のファイル。`guide()` の先頭にそのまま載ります |
| ModuleNames | List\<string\> | (空) | 一覧 (`modules()` と `guide()`) に出すモジュール。空なら、使えるモジュールの全部 |

`ModuleNames` は一覧を短くするための設定で、隠すための設定ではありません。`describe('名前')` は、一覧に無いモジュールでも、その人が使えるなら答えます。見せないことは、モジュールとフィールドの権限で決めます。

### 業務の説明に書くこと

設計から分からないことだけを、短く書きます。項目の名前・型・候補は自動で載るので要りません。

```md
# 受注管理

- 受注は「見積中」で登録し、注文書が届いたら「受注」にします
- 受注番号は `ORD-` と 4 桁の数字です
- 「金額」は明細の 数量 × 単価 の合計です。明細を変えたら入れ直します
```

このファイルは、ほかの `Resources` のファイルと同じく、画面から読めるものです。見せてはいけないことは書きません。

## ページの中の JavaScript

| 関数 | 戻り値 | 内容 |
|---|---|---|
| `appMetadata.guide()` | `Promise<string>` | 最初に読む文章 (Markdown)。業務の説明・使える関数・データの書き方・モジュールの一覧と URL |
| `appMetadata.modules()` | `Promise<object[]>` | モジュールの一覧 (項目は無い) |
| `appMetadata.describe(module?)` | `Promise<object>` | モジュールの説明と、データの JSON の見本 (`jsonTemplate`) |

`describe` の名前を省くと、今開いているページのモジュールです (フィールドをヘッダーに置いたときも、ヘッダーのモジュールではありません)。使えないモジュール・無いモジュールは、理由の付いたエラーになります。

`modules()` と `describe()` の形は、レコード API の `GET /api/v1/modules` と `GET /api/v1/modules/{module}` と同じです。項目の意味は [レコード API の文書](RestApi.md) にあります。`describe()` には `jsonTemplate` が付きます。

```js
// 受注の新規画面で (JsonTransferField も置いてある。画面が出てから)
const data = (await appMetadata.describe()).jsonTemplate;
data.Fields = { OrderNo: data.Fields.OrderNo, Status: data.Fields.Status };  // 入れる項目だけにする
data.Fields.OrderNo.Value = 'ORD-0012';
data.Fields.Status.Value = 'Ordered';                                         // candidates の value
const result = await jsonTransfer.set(data);
// 保存は、画面の保存のボタンを押す
```

### jsonTemplate

`jsonTransfer.set` がそのまま受ける形の見本です。値は全部 `null` で、一覧には行が 1 つ入っています。

- 載るのは、その人が書けて、JSON で入る項目だけです。載らないもの: 読み取り専用の項目・Id などのシステムの項目・添付ファイル・行を親のレコードの中に持つ一覧・ページで読む一覧と最大読み込み件数のある一覧・行の中の一覧と埋め込み
- Id は載りません。`idInput` が `manual` のモジュールでは、画面の Id の入力欄に入れます
- 変えない項目は消してから入れます。残すと、`null` の項目は空になります
- 一覧は、残す行を全部書きます。今ある行は `Id` と変える項目だけを書き (書かない項目は変わらない)、新しい行は `Id` を消します
- 親への結び付きのように自動で入る項目 (`list.presetFields`) は、行の見本に載りません
- 設計から作るので、レイアウトに置いていない一覧も載ります (画面に無い一覧は、入れても反映されません)
- レコードとして保存される項目だけです。画面だけの項目は、`jsonTransfer.get()` に出ます。書ける項目が 1 つも無いときは `jsonTemplate` がありません

### 使えるようになるとき

フィールドが画面に出ると `window.appMetadata` ができ、最後の 1 つが消えると無くなります。ページを読み込んだ直後は、`window.appMetadata` が現れるのを待ってから呼びます。

ヘッダーに置いたときは、`window.appMetadata` が先に使えて、本文の画面 (`window.jsonTransfer`) は後から入れ替わります。目的の画面が出るまで待つコードは、`guide()` の文章に載っています。

フィールドの外枠の要素には `data-app-metadata="await window.appMetadata.guide()"` が付いています (ページの HTML を読んだ AI への手がかり)。

## ボタン

`guide()` の文章に、今開いているページのモジュールと、その一覧・埋め込みのモジュールの説明を付けた Markdown を、クリップボードに書きます。ブラウザがクリップボードに書かせないとき (HTTPS でも localhost でもない・許可していない) は、ダイアログに出すので、そこから写します。

## 権限と、サーバーの API との違い

- 読めないモジュールと項目は出ません。書けない項目は `readOnly` になります。判定は、本体が画面で使っているものと同じです
- レコードの内容で変わる条件は、`conditional` (書けるかはレコードによる) と出ます
- DB の表や列の名前は出ません
- 内容は、レコード API が同じ人に返すものと同じです。違うのは `title` と `url` で、ブラウザは自分に送られたページフレームだけを見ます (その人が開けないページフレームにしか画面が無いモジュールは、API では `url` があり、ここにはありません)
- 説明を作るのにサーバーへの問い合わせはしません (`GuideResource` のファイルを読むときだけ)

## モジュールの多いアプリ

説明は呼ばれたときに作るので、置いてあるだけでは画面の表示に影響しません。モジュールが数百あるアプリでは、ページを開いてから最初の `guide()` / `modules()` に数秒掛かります (全部のモジュールの設計を読み解くため。画面は止まりません)。2 回目からと、`describe()` は速く返ります。

## 設計チェック

- `ModuleNames` のモジュールが無い
- `GuideResource` のファイルが無い

## CSS カスタマイズ

外枠は `data-system="app-metadata"`、ボタンは `data-system="app-metadata-copy"` を持ちます。
