namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>レコード API (<see cref="RestApiService"/>) の上限と、ホストが決めること。</summary>
    public sealed class RestApiOptions
    {
        /// <summary>アプリの名前 (GET me と OpenAPI の表題に出す)。</summary>
        public string? ApplicationName { get; set; }

        /// <summary>一覧で limit を省いたときの件数。</summary>
        public int DefaultLimit { get; set; } = 100;

        /// <summary>一覧の limit の上限。モジュールの「一度に読める最大件数」が小さければ、そちらに合わせる。</summary>
        public int MaxLimit { get; set; } = 500;

        /// <summary>1 レコードと一緒に返す子の一覧の行数の上限 (一覧ごと)。超えた一覧は応答の incomplete に名前が載る。</summary>
        public int MaxChildRecords { get; set; } = 1000;

        /// <summary>
        /// 1 回の応答で読む子の行の合計の上限 (行 × 子 × 孫の掛け算の歯止め)。一覧・埋め込みは、行が無くても 1 件と数える。超えたら 400。
        /// </summary>
        public int MaxTotalChildRecords { get; set; } = 10000;

        /// <summary>集計で返すグループ数の上限。</summary>
        public int MaxGroups { get; set; } = 1000;

        /// <summary>1 つの要求の条件 (filter。集計の withinGroupsOf の中も合わせる) に書ける、項目の比較の数の上限。超えたら 400。</summary>
        public int MaxFilterConditions { get; set; } = 100;

        /// <summary>
        /// 1 つの要求の条件に書ける、配列の値 (in / notIn / containsAll) の数の合計の上限。超えたら 400。
        /// 値は 1 つずつ SQL のパラメータになる。DB のパラメータの数の上限 (SQL Server は 2100) に収まる数にする。
        /// 意味検索の項目のキーワードの語も、1 つずつ数える。containsAll があると、名前の先頭の項目 (Tags.Name なら Tags) がそれと同じ条件について、条件の数と値の数の合計を、containsAll の値 1 つにつき 1 回ずつ余分に数える
        /// (値ごとの条件に展開され、同じ一覧のほかの条件がその数だけ複製される)。
        /// </summary>
        public int MaxFilterValues { get; set; } = 1000;

        /// <summary>batch に書ける操作の数の上限。</summary>
        public int MaxBatchOperations { get; set; } = 100;

        /// <summary>要求の本文 (JSON) の大きさの上限 (バイト)。添付のアップロードの上限は項目の設計が決める。</summary>
        public long MaxRequestBodyBytes { get; set; } = 16 * 1024 * 1024;

        /// <summary>集計の年・四半期の区切り (年度の開始月) の既定。</summary>
        public int FiscalYearStartMonth { get; set; } = 1;

        /// <summary>例外が一意制約の違反かを見分ける関数 (DB の種類ごとの例外はホストが知っている)。409 を返すのに使う。null なら 500 になる。</summary>
        public Func<Exception, bool>? IsUniqueViolation { get; set; }

        /// <summary>サーバーの失敗 (500) の原文を応答に出す。開発環境でだけ true にする。</summary>
        public bool ShowServerErrorDetail { get; set; }
    }
}
