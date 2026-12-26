## Design

置いた画面 (モジュール) のデータを JSON でまとめて取り出す・まとめて入れる部品です。詳細レイアウトに置くだけで使えます。

- コピーと貼り付けの 2 つのボタンが出る (コピーはクリップボードに書く。貼り付けは、今のデータの JSON が入った入力欄が開くので、書き換えるか貼る)。既定はアイコンだけのボタン
- ボタンごとの文字とアイコン、色 (`Variant`) を変えられる。離して置きたい・1 つだけ置きたいときは、`Action` を `Copy` / `Paste` / `Schema` にして、ボタン 1 つのフィールドとして置く (いくつ置いてもよい)
- `Action` を `All` か `Schema` にすると、この画面の JSON の書き方 (項目・候補値・見本) をファイルでダウンロードするボタンが出る (チャットの AI に渡して JSON を作ってもらうとき)
- 人も、ブラウザを操作する AI も、同じボタンを使う。操作のしかたは AppMetadataField のファイルとスキーマのファイルに載る
- 入れた内容は画面に反映するだけ。保存は通常の保存 (保存ボタン) で行う

画面のデータを JSON で出し入れするために、項目を 1 つずつ JSON のキーに対応させるスクリプトを書く必要はありません。このフィールドを置きます。

### デザイナー設定プロパティ

| プロパティ | 型 | 必須 | 説明 |
|---|---|---|---|
| Name | string | ○ | フィールド名 |
| Action | JsonTransferAction | | 出すボタン。`Both` (既定。コピーと貼り付けの 2 つ) / `Copy` (コピーだけ) / `Paste` (貼り付けだけ) / `Schema` (スキーマだけ) / `All` (3 つとも) |
| CopyText | string | | コピーのボタンの文字。既定は空 (文字を出さない) |
| CopyIcon | string | | コピーのボタンのアイコン (本体のボタンと同じ指定)。既定は `bi bi-clipboard`。空にするとアイコンを出さない |
| PasteText | string | | 貼り付けのボタンの文字。既定は空 (文字を出さない) |
| PasteIcon | string | | 貼り付けのボタンのアイコン。既定は `bi bi-clipboard-check`。空にするとアイコンを出さない |
| SchemaText | string | | スキーマのボタンの文字。既定は空 (文字を出さない) |
| SchemaIcon | string | | スキーマのボタンのアイコン。既定は `bi bi-file-earmark-code`。空にするとアイコンを出さない |
| Variant | ButtonVariant | | ボタンの色と形 (本体のボタンと同じ)。既定は `OutlineSecondary`。出すボタンの全部に当たる |

文字とアイコンは書いたとおりに出る (空のものは出ない)。アイコンだけ・文字だけ・両方のどれにもできる。両方を空にすると何も書いていないボタンになるので、どちらかは入れる。

設計チェックはフィールド名だけ。

### 置き方の制約

- 詳細レイアウトに置く。一覧の行のレイアウトには置かない (行の数だけボタンが出る)
- スクリプトで `IsEnabled = false` にすると、貼り付けのボタンが止まる。表示専用の画面 (モジュールの IsViewOnly) でも同じ。コピーとスキーマのボタンは使える
- 一覧の行・埋め込みモジュールの中身は、そのレイアウトに置いてあるものだけが対象 (置いていない一覧は、書いても入らない)。JSON で出し入れしたい一覧は、同じ詳細レイアウトに置く
- 対象は、置いたモジュールのデータ (フィールドの値と、一覧の行)。ほかのモジュールのデータは対象外

### JSON の形

モジュールのデータそのまま (`this.ToJsonObject()` と同じ形)。

```json
{
  "Name": "Order",
  "Fields": {
    "Title": { "Value": "見積の件", "TypeFullName": "Codeer.LowCode.Blazor.Repository.Data.TextFieldData" },
    "Amount": { "Value": 100, "TypeFullName": "Codeer.LowCode.Blazor.Repository.Data.NumberFieldData" },
    "Items": {
      "Children": [
        { "Name": "OrderItem", "Fields": { "Id": { "Value": "10", "TypeFullName": "Codeer.LowCode.Blazor.Repository.Data.IdFieldData" } } }
      ],
      "TypeFullName": "Codeer.LowCode.Blazor.Repository.Data.ListFieldData"
    }
  }
}
```

### 入れるときの規則

- JSON に書いた項目だけを入れる (書いていない項目は触らない)。値は利用者の入力と同じ扱い (変更になる・`OnDataChanged` も動く)。今の値と同じ項目は何もしない (`OnDataChanged` も動かない)。スクリプトで IsViewOnly / IsEnabled = false にした項目にも入る
- 親の保存に乗る一覧 (CanCreate / CanUpdate / CanDelete のどれかが true、または DeleteTogether が true) は、行を Id で突き合わせて差し替える (今ある行は書き換え・無い行は足す・書いていない行は外す)。一覧の CanCreate / CanUpdate / CanDelete を 1 つずつは見ない (保存できるかは、保存のときにサーバーが行のモジュールの権限で決める)。新しく足す行には値の項目だけを入れる (その行の中の一覧・埋め込みは入れない)
- 全部の行を持たない一覧 (サーバーページング = LimitCount のある一覧・MaxLoadCount のある一覧) は入れない。JSON で行を出し入れしたい一覧は、件数の制限を付けない
- 埋め込みモジュール (ModuleField で DbColumn と ModuleName があるもの) は、今指しているレコードの中の項目を入れる (指す先は変えない)
- 入れないもの: システムの項目 (Id・楽観ロックなど)・リンク越しの項目 (ドット名)・書き込み権限のない項目・参照するだけの一覧・行を親のレコードの中に持つ一覧 (IsDataOwner)・DbColumn の無い埋め込みモジュール・添付ファイル (コネクターの添付も)・承認フロー (ApprovalFlowField)・ガントチャート / カレンダー / タスクボード / マーカーの一覧の行 (取り出しもしない)
- 項目そのものを `null` にした JSON (`"Title": null`) は受け付けない (空にするのは `"Value": null`)
- `Name` が画面のモジュールと違う・画面に無いフィールド名がある・項目とデータの型が合わないときは、何も変えずに理由を知らせる (一覧の行の中も見る)

### モジュール JSON 例

```json
{
  "Name": "Json",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.JsonTransferFieldDesign"
}
```

文字つきのボタンにする例:

```json
{
  "CopyText": "JSON コピー",
  "PasteText": "JSON 貼り付け",
  "Name": "Json",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.JsonTransferFieldDesign"
}
```

コピーと貼り付けを別のボタンとして置く例 (色を 1 つずつ決める):

```json
{
  "Action": "Copy",
  "CopyText": "データを取り出す",
  "CopyIcon": "bi bi-box-arrow-up",
  "Variant": "OutlinePrimary",
  "Name": "JsonCopy",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.JsonTransferFieldDesign"
},
{
  "Action": "Paste",
  "PasteText": "データを入れる",
  "PasteIcon": "bi bi-box-arrow-in-down",
  "Variant": "Primary",
  "Name": "JsonPaste",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.JsonTransferFieldDesign"
}
```

## Script

スクリプトから呼ぶメンバーは無い。スクリプトで同じ形の JSON を扱うときは、モジュールの `this.ToJsonObject()` / `this.SetJsonObject(json)` を使う。

## CSS

### CSS カスタマイズ

外枠は `data-system="json-transfer"`、ボタンは `data-system="json-transfer-copy"` / `"json-transfer-paste"` / `"json-transfer-schema"`、ダイアログの入力欄は `data-system="json-transfer-text"` 属性を持ちます。
