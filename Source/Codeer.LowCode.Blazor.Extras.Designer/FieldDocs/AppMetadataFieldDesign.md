## Design

アプリの説明 (モジュールの一覧・項目の意味・入れられる値・データの JSON の見本) を、ブラウザを操作する AI に渡す部品です。値を持たず、保存にも載りません。

- ページの中の JavaScript `window.appMetadata` の `guide()` (最初に読む Markdown) / `modules()` (一覧) / `describe(module?)` (項目の説明と `jsonTemplate`。省くと今開いているページのモジュール) で読む
- ボタンを押すと、同じ内容をクリップボードに書く (人が AI のチャットに貼る)
- 内容は、設計とログインしている人の権限から自動で作られる。モジュールや項目の説明を手で書く必要は無い
- 画面のデータを入れる・取り出すのは JsonTransferField。`describe()` の `jsonTemplate` は JsonTransferField がそのまま受ける形

### 置き方

- どの画面でも使えるようにするには、ページフレームの `Header.ModuleName` (またはサイドバー) に使うモジュールの詳細レイアウトに 1 つ置く。普通の画面の詳細レイアウトにも置ける。両方に置くときは、後から出たもの (ふつうは本文の側) が答えるので、`GuideResource` と `ModuleNames` を同じにする
- 詳細レイアウトに置かないと、JavaScript も使えない。見た目を変えたくないときは、置いたうえで `ShowButton` を false にする
- 一覧の行のレイアウトには置かない

### デザイナー設定プロパティ

| プロパティ | 型 | 必須 | 説明 |
|---|---|---|---|
| Name | string | ○ | フィールド名 |
| ShowButton | bool | | ボタンを出す。既定は true。false でも JavaScript は使える |
| Text | string | | ボタンの文字。既定は空 (文字を出さない) |
| Icon | string | | ボタンのアイコン (本体のボタンと同じ指定)。既定は `bi bi-robot`。空にするとアイコンを出さない |
| Variant | ButtonVariant | | ボタンの色と形 (本体のボタンと同じ)。既定は `OutlineSecondary` |
| GuideResource | string | | 業務の説明の Markdown。`Resources` からの相対パス。`guide()` の先頭に載る |
| ModuleNames | List\<string\> | | 一覧に出すモジュール名。空なら、その人が使えるモジュールの全部。一覧を短くするだけで、隠す設定ではない |

`GuideResource` のファイルには、設計から分からない業務の決まりだけを短く書く (状態の進め方・番号の付け方・自動で計算されない項目など)。画面から読めるファイルなので、見せてはいけないことは書かない。

スクリプトで隠した・読み取り専用にした項目は、説明では普通の項目として出る。AI からも守りたい項目は、モジュールの権限か PermissionField で絞る (設計そのものは利用者のブラウザに送られるので、秘密を設計に書かない)。

設計チェック: `ModuleNames` のモジュールが無い / `GuideResource` のファイルが無い。

### 説明を分かりやすくする設計

- フィールドの `DisplayName` が `label` に、ページフレームのリンクの `Title` がモジュールの呼び名になる
- 決まった値だけの項目は SelectField / RadioGroupField にする (候補が全部載る)
- AI に JSON で入れさせたい画面には JsonTransferField も置く

### モジュール JSON 例

```json
{
  "GuideResource": "AppGuide.md",
  "Name": "AppMetadata",
  "TypeFullName": "Codeer.LowCode.Blazor.Extras.Designs.AppMetadataFieldDesign"
}
```

## Script

スクリプトから呼ぶメンバーは無い。

## CSS

### CSS カスタマイズ

外枠は `data-system="app-metadata"`、ボタンは `data-system="app-metadata-copy"` 属性を持ちます。
