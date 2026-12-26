## Design

アプリの説明 (モジュールの一覧・項目の意味・入れられる値・データの JSON の見本・画面の操作のしかた) を、1 つのファイル (`app-guide.md`) でダウンロードするボタンです。利用者が、ブラウザを操作する AI エージェントのフォルダにそのファイルを置いて使います。値を持たず、保存にも載りません。

- 内容は、設計とログインしている人の権限から自動で作られる。モジュールや項目の説明を手で書く必要は無い
- アプリを更新したら、利用者がダウンロードし直す
- 画面のデータを入れる・取り出すのは JsonTransferField。ファイルにある JSON の見本は、JsonTransferField がそのまま受ける形

### 置き方

- モジュールの詳細レイアウトに 1 つ置く。どこに置いても内容は同じ。押すのは最初の 1 回とアプリの更新のときだけなので、ヘルプや設定の画面が向いている
- どの画面からでも押せるようにするときは、ページフレームの `Header.ModuleName` (またはサイドバー) に使うモジュールに置く
- 一覧の行のレイアウトには置かない

### デザイナー設定プロパティ

| プロパティ | 型 | 必須 | 説明 |
|---|---|---|---|
| Name | string | ○ | フィールド名 |
| Text | string | | ボタンの文字。既定は空 (文字を出さない) |
| Icon | string | | ボタンのアイコン (本体のボタンと同じ指定)。既定は `bi bi-robot`。空にするとアイコンを出さない |
| Variant | ButtonVariant | | ボタンの色と形 (本体のボタンと同じ)。既定は `OutlineSecondary` |
| GuideResource | string | | 業務の説明の Markdown。`Resources` からの相対パス。ファイルの先頭に載る |
| ResourceFolder | string | | 一緒に入れるフォルダ。`Resources` からの相対パス (例: `AIKit`)。指定すると、説明のファイルとフォルダの中身 (サブフォルダも) を合わせた zip (`app-guide.zip`) になる。既定は空 (説明のファイルだけ) |
| ModuleNames | List\<string\> | | 載せるモジュール名。空なら、その人が使えるモジュールの全部。一覧の行・埋め込みのモジュールは自動で付く。ファイルを短くするだけで、隠す設定ではない |

`GuideResource` のファイルには、設計から分からない業務の決まりだけを短く書く (状態の進め方・番号の付け方・自動で計算されない項目など)。画面から読めるファイルなので、見せてはいけないことは書かない。

`ResourceFolder` のフォルダには、AI への指示 (`CLAUDE.md`・`AGENTS.md` など。「最初に `app-guide.md` を読む」と書く)・業務の資料・見本を置く。ダウンロードした人の全員に同じものが渡るので、見せてはいけない資料は置かない。フォルダの中の `app-guide.md` は入らない (自動で作られる方が入る)。

スクリプトで隠した・読み取り専用にした項目は、説明では普通の項目として出る。AI からも守りたい項目は、モジュールの権限か PermissionField で絞る (設計そのものは利用者のブラウザに送られるので、秘密を設計に書かない)。

設計チェック: `ModuleNames` のモジュールが無い / `GuideResource` のファイルが無い / `ResourceFolder` のフォルダにファイルが無い。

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

外枠は `data-system="app-metadata"`、ボタンは `data-system="app-metadata-download"` 属性を持ちます。
