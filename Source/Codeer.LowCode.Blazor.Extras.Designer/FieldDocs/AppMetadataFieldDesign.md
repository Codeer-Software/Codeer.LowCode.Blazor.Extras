## Design

アプリ全体のメタデータを 1 つの zip (`app-metadata.zip`) でダウンロードするボタンです。中は、画面の一覧 (`app-metadata.md`)・モジュールごとの画面の並びと項目のスキーマ (`modules/モジュール名.md`)・説明の読み方と画面の操作のしかた (`operation-guide.md`)。値を持たず、保存にも載りません。

- 内容は、設計とログインしている人の権限から自動で作られる。画面や項目の説明を手で書く必要は無い
- アプリを更新したら、利用者がダウンロードし直す
- 画面のデータを入れる・取り出すのは JsonTransferField。ファイルにある JSON の見本は、JsonTransferField がそのまま受ける形

### 置き方

- モジュールの詳細レイアウトに 1 つ置く。どこに置いても内容は同じ。押すのはたまになので、ヘルプや設定の画面が向いている
- どの画面からでも押せるようにするときは、ページフレームの `Header.ModuleName` (またはサイドバー) に使うモジュールに置く
- 一覧の行のレイアウトには置かない

### デザイナー設定プロパティ

| プロパティ | 型 | 必須 | 説明 |
|---|---|---|---|
| Name | string | ○ | フィールド名 |
| Text | string | | ボタンの文字。既定は空 (文字を出さない) |
| Icon | string | | ボタンのアイコン (本体のボタンと同じ指定)。既定は `bi bi-file-earmark-zip`。空にするとアイコンを出さない |
| Variant | ButtonVariant | | ボタンの色と形 (本体のボタンと同じ)。既定は `OutlineSecondary` |
| GuideResource | string | | 業務の説明の Markdown。`Resources` からの相対パス。`app-metadata.md` の先頭に載る |
| ResourceFolder | string | | 一緒に入れるフォルダ。`Resources` からの相対パス (例: `Manuals`)。指定すると、フォルダがその名前のまま (サブフォルダも) 同じ zip に入る。既定は空 |
| ModuleNames | List\<string\> | | 載せるモジュール名。空なら、その人が使えるモジュールの全部。一覧の行・埋め込みのモジュールは自動で付く。載せるものを減らすだけで、隠す設定ではない |

`GuideResource` のファイルには、設計から分からない業務の決まりだけを短く書く (状態の進め方・番号の付け方・自動で計算されない項目など)。画面から読めるファイルなので、見せてはいけないことは書かない。

`ResourceFolder` のフォルダには、業務の資料・手順書・見本を置く。ダウンロードした人の全員に同じものが渡るので、見せてはいけない資料は置かない。自動で作られるファイルと同じ名前のファイルは入らない。

スクリプトで隠した・読み取り専用にした項目は、普通の項目として出る。どんなときに隠れるかなどは、`GuideResource` か `ResourceFolder` の資料に書いて補う。書かせたくない項目は、モジュールの権限か PermissionField で絞る (設計そのものは利用者のブラウザに送られるので、秘密を設計に書かない)。

設計チェック: `ModuleNames` のモジュールが無い / `GuideResource` のファイルが無い / `ResourceFolder` のフォルダにファイルが無い。

### 説明を分かりやすくする設計

- フィールドの `DisplayName` が `label` に、ページフレームのリンクの `Title` がモジュールの呼び名になる
- 決まった値だけの項目は SelectField / RadioGroupField にする (候補が全部載る)
- データを JSON でまとめて入れる画面には JsonTransferField も置く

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

外枠は `data-system="app-metadata"`、ボタンは `data-system="app-metadata-download"` 属性を持ちます。
