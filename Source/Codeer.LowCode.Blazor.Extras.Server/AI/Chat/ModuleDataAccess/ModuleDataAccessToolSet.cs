using Codeer.LowCode.Blazor.Aggregation;
using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.SemanticSearch;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ChatClient;
using Codeer.LowCode.Blazor.Extras.Server.AI.Embedding;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.RawDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using static Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess.RecordQuery;

namespace Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess
{
    /// <summary>
    /// AI にアプリのレコードを「実行ユーザーの権限で」読ませるツール群: <c>find_records</c> (条件・並び・件数を指定して行を返す)、
    /// <c>aggregate_records</c> (本体の集計 API <see cref="ModuleDataIO.AggregateAsync"/> で DB 側に GROUP BY させる)、
    /// <c>cross_tab</c> (行 × 列のクロス表。<see cref="CrossTabBuilder"/> で合計も別クエリで取る)。どれも本体の ModuleDataIO を通るので、
    /// モジュールの閲覧権限 (UserRead)・行の条件 (DataRead)・項目の読み取り権限 (PermissionField)・論理削除・アプリアクセス条件が画面と同じに効く。
    /// SQL は書かせない (生 SQL で DB を読むのは <see cref="RawDataAccess.RawDataAccessToolSet"/>)。
    /// <para>
    /// 行を読む ModuleDataIO はツール呼び出しごとに <see cref="ModuleDataAccessScope"/> として開いて閉じる (バックグラウンド実行のためリクエストの寿命に乗れない)。
    /// 誰の権限で開くかは依頼のユーザー (<see cref="AIChatAgentRequest.UserName"/> = AIChatService.StartAsync の ownerKey) で決まる。
    /// </para>
    /// </summary>
    internal sealed class ModuleDataAccessToolSet : IAIChatToolSet
    {
        readonly Func<string, Task<ModuleDataAccessScope>> _openScope;
        readonly Func<DesignData?> _design;
        readonly ModuleDataAccessOptions _options;
        readonly Func<IEmbeddingProvider?>? _embeddingProvider;

        /// <param name="openScope">ユーザー Id → そのユーザーの権限を持つ ModuleDataIO (ツール呼び出しごとに開いて閉じる)</param>
        /// <param name="design">デザイン定義 (ホットリロードで変わるので都度取る)。項目の型と候補値の解決に使う</param>
        /// <param name="embeddingProvider">意味検索 (search_records) の質問を埋め込むプロバイダ (索引付けと同じもの)。null か、返すものが null なら意味検索は付かない</param>
        public ModuleDataAccessToolSet(Func<string, Task<ModuleDataAccessScope>> openScope, Func<DesignData?> design, ModuleDataAccessOptions options,
            Func<IEmbeddingProvider?>? embeddingProvider = null)
        {
            _openScope = openScope;
            _design = design;
            _options = options;
            _embeddingProvider = embeddingProvider;
        }

        //意味検索できるモジュール: 表を持ち、文章・ベクトル・ベクトル検索の列が揃った SemanticSearchField があるもの (DB がベクトル検索に対応するかは実行時に分かる)。
        //キーワード検索 (filter の Like) も同じフィールド (埋め込みプロバイダ・DB 種別を問わない)
        static List<(ModuleDesign Module, SemanticSearchFieldDesign Field)> SemanticModules(DesignData design)
            => design.Modules.GetModuleNames().Select(design.Modules.Find)
                .Where(m => m != null && !string.IsNullOrEmpty(m.DbTable))
                .SelectMany(m => m!.Fields.OfType<SemanticSearchFieldDesign>().Where(f => f.HasColumns).Take(1).Select(f => (m!, f)))
                .ToList();

        IEmbeddingProvider? Provider() => _embeddingProvider?.Invoke();

        public string GetInstructions(AIChatToolContext context)
        {
            var sb = new StringBuilder();
            sb.AppendLine("アプリのレコードを読むことができます (find_records / aggregate_records / cross_tab)。読めるのは、今のユーザーがアプリの画面で見られるレコードと項目だけです (モジュールの閲覧権限・行の条件・項目の読み取り権限が効きます。削除済みの行は出ません)。");
            sb.AppendLine("- 権限が無いモジュールや項目を読むとエラー (error と accessDenied=true) になります。そのときは読めなかったことをユーザーに伝えてください。別の経路で読もうとしないこと。");
            sb.AppendLine("- 絞り込みは filter に項目の比較 ({ field, comparison, value }) を並べます (すべて満たす = AND)。OR や、AND と OR の組み合わせは、条件の代わりにグループ ({ or: [...] } / { and: [...] }) を置きます (入れ子可)。not: true で否定できます。value の代わりに otherField に項目を書くと、同じレコードの項目どうし (例: 実績が予定より大きい) や、一覧の行の項目とその一覧を持つレコードの項目 (例: 期限日より後に届いた明細のある受注) を比べられます。空の項目はどの大小の比較にも notEqual にも当たらないので、含めるときは { field, value: null } を or で足します。");
            sb.AppendLine("- 一覧の行の項目への条件は「当てはまる行がある」です。すべて満たす条件 (and と、filter に並べた条件) で同じ一覧の行の項目を指すと、同じ 1 行が全部を満たすことを表します (例: Items.Product = 机 と Items.Quantity >= 2 で、数量 2 以上の机の行がある)。別々の行でよい「机の行と椅子の行の両方がある」は containsAll ({ field: Items.Product, comparison: containsAll, value: [机, 椅子] })。notEqual は「違う行がある」なので、「机の行が無い」は { field: Items.Product, value: 机, not: true } と書きます (行が 1 つも無いレコードも当てはまります)。");
            sb.AppendLine("- 手順: まず補足文書と describe_module で項目名・候補値・リンクを確かめ、それから find_records / aggregate_records / cross_tab を呼びます。項目は describe_module に出るフィールド名で指定します (DB の列名ではありません)。リンク先の項目は「リンクの項目名.項目名」(例: Customer.Name。その先のリンクも Customer.Region.Name) で、条件では一覧の行の項目も「一覧の項目名.項目名」(例: Items.Product) で書けます。SQL は書けません。");
            sb.AppendLine("- 候補値のある項目 (状態など) は、条件にコード (候補値の左側) を使います。結果では { value, text } の形で値と表示名の両方が返ります。");
            sb.AppendLine("- 件数・合計・平均・最小・最大・値の種類数は aggregate_records で求めてください (DB が計算します)。行を取って自分で足し算しないこと。groupBy で項目ごとに分け、日付は year / quarter / month / week / day / hour でまとめられます。having で集計後の絞り込み (合計が N 以上など)、sort と limit で上位 N 件 (例: 売上の多い得意先 10 件 = sort [{ target: measure, index: 0, descending: true }], limit 10)。その上位だけを別の項目でさらに分けるときは withinGroupsOf を使います。");
            sb.AppendLine($"- 行と列の 2 方向で見たい表 (担当者 × 月など) は cross_tab で求めてください。行と列の見出し・セル・行ごとの合計・列ごとの合計・総計が揃って返るので、そのまま Markdown の表にします (合計は DB で別に集計した正しい値です。セルを足して作らないこと)。表のセル数の上限は {_options.MaxCrossTabCells} です。");
            sb.AppendLine($"- find_records は 1 回に最大 {_options.MaxRows} 行です。fields で必要な項目だけに絞ると結果が小さくなります。続きは page を進めて取ります (totalCount と pageCount が返ります)。");
            sb.AppendLine($"- aggregate_records は 1 回に最大 {_options.MaxGroups} グループです (limited=true なら続きがあります。並びを指定して必要な分だけ取ってください)。");
            //モジュールと項目の名前は並べない (この説明は誰にでも同じものが渡る。どれが当たるかは、読める人にだけ describe_module が出す)
            var design = _design();
            var semantic = design == null || Provider() == null ? new() : SemanticModules(design);
            if (semantic.Count > 0)
            {
                sb.AppendLine("- describe_module に「意味検索の項目」が出るモジュールは、search_records で内容の意味で探せます (似ている順。filter で普通の条件と組み合わせられます)。「似た事例」「〜のような問い合わせ」のように内容で探す質問は Like ではなく search_records を使ってください。結果は近い順に並んでいますが、本当に関係があるかは中身を読んで判断してください。");
            }
            //キーワード検索は同じモジュール (文章の列への LIKE なので埋め込みプロバイダは要らない)
            var keyword = design == null ? new() : SemanticModules(design);
            if (keyword.Count > 0)
            {
                sb.AppendLine("- describe_module に「意味検索の項目」が出るモジュールは、その項目に Like でスペース区切りのキーワードを指定すると、文章にした全項目 (リンク先の表示名も) を横断して「すべての語を含む行」に絞れます (品番・人名・番号など語そのもので探すとき。find_records / aggregate_records / cross_tab / search_records の filter で使えます。どの項目に入っているか分からないときはこちら)。");
            }
            sb.AppendLine("- 1 件の内容を子一覧 (明細など) ごと見たいときは get_record (モジュール名と Id) を使います。find_records は子一覧を返しません。");
            if (_options.CommandTimeoutSeconds > 0)
                sb.AppendLine($"- 1 回の読み取りは {_options.CommandTimeoutSeconds} 秒で打ち切られます。時間切れになったら同じ指定を繰り返さず、条件で絞るか、日付の単位を大きくしてください。");
            sb.AppendLine("- 個々の行を挙げるときは describe_module の「画面 URL」と行の Id で詳細ページへの Markdown リンクを付けられます (「画面 URL」に詳細の無いモジュールには付けません)。");
            sb.AppendLine("- 結果は Markdown の表で示し、続けて短い解釈を書いてください。数値はツールの結果に基づくもの以外を書かないこと。");
            if (!string.IsNullOrWhiteSpace(_options.AdditionalInstructions)) sb.AppendLine().Append(_options.AdditionalInstructions.Trim());
            return sb.ToString();
        }

        public IEnumerable<AITool> CreateTools(AIChatToolContext context)
        {
            yield return AIFunctionFactory.Create(
                ([Description("モジュール名 (list_modules の名前)。")] string moduleName,
                 [Description("このツール呼び出しで何を調べるかを一文で (ユーザーに進捗として表示される)。")] string purpose,
                 [Description("絞り込み条件 (すべて満たす行)。項目の比較か、グループ (and / or。入れ子可)。省略で全行。")] Filter[]? filter = null,
                 [Description("並び順 (先頭が優先)。")] Sort[]? sort = null,
                 [Description("返す項目名 (省略で全項目。Id は常に返る)。")] string[]? fields = null,
                 [Description("1 ページの行数 (上限あり)。")] int? limit = null,
                 [Description("ページ番号 (0 始まり)。")] int page = 0)
                    => FindRecordsAsync(moduleName, purpose, filter, sort, fields, limit, page, context),
                "find_records",
                "モジュールのレコードを、今のユーザーの権限で読んで返す (条件・並び・項目・ページ指定)。結果は rows (項目名 → 値。選択・リンクは { value, text }) と totalCount / pageCount。");
            yield return AIFunctionFactory.Create(
                ([Description("モジュール名 (list_modules の名前)。")] string moduleName,
                 [Description("このツール呼び出しで何を調べるかを一文で (ユーザーに進捗として表示される)。")] string purpose,
                 [Description("レコードの Id。")] string id)
                    => GetRecordAsync(moduleName, purpose, id, context),
                "get_record",
                "Id で 1 件のレコードを、今のユーザーの権限で子一覧 (ListField / ModuleField) ごと読んで返す。結果は row (項目名 → 値) と children (子一覧名 → { module, rowCount, rows })。");
            var design = _design();
            if (design != null && Provider() != null && SemanticModules(design).Count > 0)
            {
                yield return AIFunctionFactory.Create(
                    ([Description("探すモジュール名 (describe_module に意味検索の項目が出るモジュール)。")] string moduleName,
                     [Description("このツール呼び出しで何を調べるかを一文で (ユーザーに進捗として表示される)。")] string purpose,
                     [Description("探したい内容 (自然文でよい。ユーザーの言葉をそのまま、または要点を補って)。")] string query,
                     [Description("返す件数 (既定 5。上限あり)。")] int top = 5,
                     [Description("一緒に掛ける絞り込み条件 (すべて満たす行)。find_records と同じ書き方。省略可。")] Filter[]? filter = null,
                     [Description("返す項目名 (省略で全項目。Id は常に返る)。")] string[]? fields = null)
                        => SearchRecordsAsync(moduleName, purpose, query, top, filter, fields, context),
                    "search_records",
                    "モジュールの行を、今のユーザーの権限で内容の意味で探し、似ている順に返す (DB のベクトル検索)。結果は rows (find_records と同じ形) を近い順に。");
            }
            yield return AIFunctionFactory.Create(
                ([Description("モジュール名 (list_modules の名前)。")] string moduleName,
                 [Description("このツール呼び出しで何を調べるかを一文で (ユーザーに進捗として表示される)。")] string purpose,
                 [Description("集計値 (1 つ以上)。")] Measure[] measures,
                 [Description("絞り込み条件 (すべて満たす行)。項目の比較か、グループ (and / or。入れ子可)。省略で全行。")] Filter[]? filter = null,
                 [Description("グループ化する項目 (省略で全体を 1 グループ)。")] GroupBy[]? groupBy = null,
                 [Description("集計後の絞り込み (全部を満たすグループだけ)。")] Having[]? having = null,
                 [Description("並び順 (先頭が優先)。省略するとグループ化した項目の昇順。")] AggregateOrder[]? sort = null,
                 [Description("返すグループ数の上限 (上限あり)。")] int? limit = null,
                 [Description("集計する行を、別の集計が返すグループの行だけに絞る (例: 合計の上位 10 社だけの、月ごとの合計)。省略可。")] GroupSelection? withinGroupsOf = null)
                    => AggregateRecordsAsync(moduleName, purpose, measures, filter, groupBy, having, sort, limit, withinGroupsOf, context),
                "aggregate_records",
                "条件に合うレコードを今のユーザーの権限で DB 側で集計する (件数・値の種類数・合計・平均・最小・最大。項目でグループ化、日付は単位でまとめ、集計後の絞り込み・並び・上限を指定できる)。結果は groups (key と集計値) と totalCount / groupCount / limited。");
            yield return AIFunctionFactory.Create(
                ([Description("モジュール名 (list_modules の名前)。")] string moduleName,
                 [Description("このツール呼び出しで何を調べるかを一文で (ユーザーに進捗として表示される)。")] string purpose,
                 [Description("行にする項目 (1 つ以上)。")] GroupBy[] rows,
                 [Description("集計値 (1 つ以上)。")] Measure[] measures,
                 [Description("列にする項目。省略すると行だけの表。")] GroupBy[]? columns = null,
                 [Description("絞り込み条件 (すべて満たす行)。項目の比較か、グループ (and / or。入れ子可)。省略で全行。")] Filter[]? filter = null,
                 [Description("集計後の絞り込み (行の小計に掛かる)。")] Having[]? having = null,
                 [Description("行の並び (group の index は rows の番号。measure なら行の小計で並ぶ)。省略すると行の項目の昇順。")] AggregateOrder[]? sort = null,
                 [Description("表に出す行の数の上限 (上限あり)。")] int? limit = null,
                 [Description("行ごとの合計・列ごとの合計・総計を付けるか (既定 true)。")] bool withTotals = true)
                    => CrossTabAsync(moduleName, purpose, rows, columns, measures, filter, having, sort, limit, withTotals, context),
                "cross_tab",
                "条件に合うレコードを今のユーザーの権限で行 × 列のクロス表に集計する (DB 側で集計。合計も別に集計した正しい値)。結果は rows / columns (見出し)、cells[集計値名][行][列]、rowTotals / columnTotals / grandTotals、totalCount / groupCount / limited。");
        }

        async Task<string> FindRecordsAsync(string moduleName, string purpose, Filter[]? filter, Sort[]? sort, string[]? fields, int? limit, int page, AIChatToolContext context)
        {
            var design = _design();
            var module = design?.Modules.Find((moduleName ?? string.Empty).Trim());
            if (design == null || module == null) return Error(ModuleNotFound(moduleName));

            var builder = new RecordQueryBuilder(design, module);
            page = Math.Max(0, page);

            context.Progress.Report(string.IsNullOrWhiteSpace(purpose) ? Resources.AIChat_ReadingRecords : purpose.Trim());
            context.Logger?.LogInformation("AIChat ModuleDataAccess find_records by {User} (conversation {Conversation}): module={Module} filters={Filters} page={Page}",
                context.Request.UserName, context.Request.ConversationId, module.Name, filter?.Length ?? 0, page);

            return await ReadAsync(module, "find_records", context, builder, async scope =>
            {
                var condition = builder.BuildCondition(filter);
                condition.SortConditions = builder.BuildSorts(sort);
                condition.SelectFields = SelectFields(design, module, (fields ?? Array.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)));
                condition.LimitCount = Math.Clamp(limit ?? _options.MaxRows, 1, _options.MaxRows);
                var result = await scope.ModuleDataIO.GetListAsync(condition, page);
                var rows = result.Items.Select(e => ModuleDataConverter.ToRow(design, module, e)).ToList();
                return Serialize(new Dictionary<string, object?>
                {
                    ["module"] = module.Name,
                    ["totalCount"] = result.TotalCount,
                    ["pageCount"] = result.PageCount,
                    ["page"] = page,
                    ["rowCount"] = rows.Count,
                    ["truncated"] = false,
                    ["rows"] = rows,
                }, rows);
            });
        }

        async Task<string> SearchRecordsAsync(string moduleName, string purpose, string query, int top, Filter[]? filter, string[]? fields, AIChatToolContext context)
        {
            var design = _design();
            var provider = Provider();
            var semantic = design == null || provider == null ? new() : SemanticModules(design);
            var target = semantic.FirstOrDefault(e => string.Equals(e.Module.Name, (moduleName ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
            //意味検索できるモジュールの名前は並べない (読めないモジュールの名前も入る)
            var notSearchable = $"モジュール '{moduleName}' は意味検索できません。describe_module に意味検索の項目が出るモジュールで使えます。";
            //意味検索できるモジュールかは、権限の判定の後に答える (読めないモジュールには、どちらでも同じ答え)
            var module = target.Module ?? design?.Modules.Find((moduleName ?? string.Empty).Trim());
            if (design == null || provider == null || module == null) return Error(notSearchable);

            var builder = new RecordQueryBuilder(design, module);

            context.Progress.Report(string.IsNullOrWhiteSpace(purpose) ? Resources.AIChat_SearchingRecords : purpose.Trim());
            context.Logger?.LogInformation("AIChat ModuleDataAccess search_records by {User} (conversation {Conversation}): module={Module} query={Query} filters={Filters}",
                context.Request.UserName, context.Request.ConversationId, module.Name, query, filter?.Length ?? 0);

            return await ReadAsync(module, "search_records", context, builder, async scope =>
            {
                if (target.Module == null) return Error(notSearchable);
                if (string.IsNullOrWhiteSpace(query)) return Error("query が空です。");
                var condition = builder.BuildCondition(filter);
                condition.SelectFields = SelectFields(design, module, (fields ?? Array.Empty<string>()).Where(f => !string.IsNullOrWhiteSpace(f)));
                condition.LimitCount = Math.Clamp(top, 1, _options.MaxRows);
                //近い順 (距離の昇順)。並べる式は SemanticSearchField が作る
                condition.SortConditions.Add(new SortCondition { Variable = ModuleDataConverter.ToVariable(target.Field.Name) });

                float[] vector;
                try
                {
                    vector = (await provider.EmbedAsync(new[] { query }, context.CancellationToken))[0];
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    //埋め込みプロバイダの文言は返さない (詳細はログ)
                    context.Logger?.LogWarning(e, "AIChat ModuleDataAccess search_records embedding failed");
                    return Error(e is LowCodeException ? e.Message : "探したい内容の埋め込みに失敗しました (サーバーの側の問題です)。同じ指定を繰り返さないでください。");
                }
                var semanticCondition = new SemanticMatchCondition { FieldName = target.Field.Name, Vector = vector };
                condition.Condition = condition.Condition == null ? semanticCondition : MultiMatchCondition.And(condition.Condition, semanticCondition);

                var result = await scope.ModuleDataIO.GetListAsync(condition, 0);
                var rows = result.Items.Select(e => ModuleDataConverter.ToRow(design, module, e)).ToList();
                return Serialize(new Dictionary<string, object?>
                {
                    ["module"] = module.Name,
                    ["rowCount"] = rows.Count,
                    ["truncated"] = false,
                    ["rows"] = rows,
                }, rows);
            });
        }

        async Task<string> GetRecordAsync(string moduleName, string purpose, string id, AIChatToolContext context)
        {
            var design = _design();
            var module = design?.Modules.Find((moduleName ?? string.Empty).Trim());
            if (design == null || module == null) return Error(ModuleNotFound(moduleName));

            context.Progress.Report(string.IsNullOrWhiteSpace(purpose) ? Resources.AIChat_ReadingRecords : purpose.Trim());
            context.Logger?.LogInformation("AIChat ModuleDataAccess get_record by {User} (conversation {Conversation}): module={Module} id={Id}", context.Request.UserName, context.Request.ConversationId, module.Name, id);

            return await ReadAsync(module, "get_record", context, null, async scope =>
            {
                if (string.IsNullOrWhiteSpace(id)) return Error("id を指定してください。");
                return (await ReadRecordAsync(scope.ModuleDataIO, design, module, id))?.Json
                    ?? Error($"モジュール '{module.Name}' に Id '{id}' のレコードは無いか、今のユーザーには読めません。");
            });
        }

        /// <summary>
        /// get_record がこのレコードの行の全部を返せる子の一覧か (行を丸ごと入れ替える一覧を、返らなかった行ごと書き換えさせないため)。
        /// get_record と同じ結果を組み立てて見る。get_record が失敗するレコード (子の一覧がモジュールの最大件数を超えるなど) は false。
        /// </summary>
        public async Task<Func<string, bool>> FindWholeListsAsync(ModuleDataIO io, DesignData design, ModuleDesign module, string id)
        {
            Dictionary<string, object?>? children;
            try
            {
                children = (await ReadRecordAsync(io, design, module, id))?.Children;
            }
            catch (LowCodeException e) when (e is not LowCodeAccessDeniedException)
            {
                children = null;
            }
            //行を返さない一覧 (件数上限つき) は truncated を持たない。children に無い一覧は、行が無いか読めない
            return name => children != null && (children.GetValueOrDefault(name) is not Dictionary<string, object?> list || list.GetValueOrDefault("truncated") is false);
        }

        //get_record の結果。レコードが無い・読めないなら null
        async Task<(string Json, Dictionary<string, object?> Children)?> ReadRecordAsync(ModuleDataIO io, DesignData design, ModuleDesign module, string id)
        {
            var condition = new SearchCondition(module.Name)
            {
                Condition = new FieldValueMatchCondition { SearchTargetVariable = ModuleDataConverter.ToVariable(SystemFieldNames.Id), Comparison = MatchComparison.Equal, Value = MultiTypeValue.Create(id.Trim()) },
                LimitCount = 1,
            };
            //値の項目 + 子一覧 (ListField / ModuleField)。孫 (子一覧の中の子一覧) は読まない
            condition.SelectFields = SelectFields(design, module, Enumerable.Empty<string>())
                .Concat(module.Fields.OfType<OptimisticLockingFieldDesign>().Select(f => f.Name))
                .Concat(module.Fields.Where(f => f is ListFieldDesignBase or ModuleFieldDesign).Select(f => f.Name)).Distinct().ToList();

            var result = await io.GetListAsync(condition, 0);
            var data = result.Items.FirstOrDefault();
            if (data == null) return null;

            var children = new Dictionary<string, object?>();
            var childLists = new List<Dictionary<string, object?>>();
            //件数上限 (ページング) のある一覧は本体が親と一緒に読まない (画面もページで読む)。無いものとして返すと AI が「明細は無い」と誤るので、読み方を添える
            //載せるのは、行を返す一覧と同じく読めるものだけ (一覧の項目を読めること・行のモジュールを読めること)。リンク先の一覧の写し (ドット名) は載せない
            var access = new MetadataAccess(io.AuthorizationChecker);
            var pagedLists = module.Fields.OfType<ListFieldDesignBase>().Where(f => !f.Name.Contains('.') && f.SearchCondition.LimitCount != null).ToList();
            var denied = pagedLists.Count == 0 ? new HashSet<string>() : await new RecordReader(io, design, _options.MaxRows).FindDeniedAsync(module, data, pagedLists.Select(f => f.Name).ToList());
            foreach (var paged in pagedLists)
            {
                if (denied.Contains(paged.Name) || design.Modules.Find(paged.SearchCondition.ModuleName) is not { } rowModule || !await access.CanReadAsync(rowModule)) continue;
                children[paged.Name] = new Dictionary<string, object?>
                {
                    ["module"] = paged.SearchCondition.ModuleName,
                    ["rowCount"] = null,
                    ["note"] = $"件数が多い一覧なのでここには含めていません。find_records でモジュール '{paged.SearchCondition.ModuleName}' をこのレコードの Id で絞って読んでください。",
                };
            }
            foreach (var (name, field) in data.Fields)
            {
                switch (field)
                {
                    case ListFieldData list:
                    {
                        var childModule = design.Modules.Find((module.Fields.FirstOrDefault(f => f.Name == name) as ListFieldDesignBase)?.SearchCondition.ModuleName ?? string.Empty);
                        //行のモジュールを読めない人には、本体が空の一覧を返す。モジュールの名前を出さないよう、一覧ごと載せない
                        if (childModule != null && !await access.CanReadAsync(childModule)) break;
                        var entry = new Dictionary<string, object?>
                        {
                            ["module"] = childModule?.Name,
                            ["rowCount"] = list.Children.Count,
                            ["truncated"] = list.Children.Count > _options.MaxRows,
                            ["rows"] = list.Children.Take(_options.MaxRows).Select(c => ToVersionedRow(design, childModule, c)).ToList(),
                        };
                        children[name] = entry;
                        childLists.Add(entry);
                        break;
                    }
                    case ModuleFieldData child when !string.IsNullOrEmpty(child.Id):
                    {
                        var childModule = design.Modules.Find((module.Fields.FirstOrDefault(f => f.Name == name) as ModuleFieldDesign)?.ModuleName ?? string.Empty);
                        children[name] = new Dictionary<string, object?>
                        {
                            ["module"] = childModule?.Name,
                            ["id"] = child.Id,
                            ["row"] = ToVersionedRow(design, childModule, child.Data),
                        };
                        break;
                    }
                }
            }
            var payload = new Dictionary<string, object?>
            {
                ["module"] = module.Name,
                ["id"] = id.Trim(),
                ["row"] = ModuleDataConverter.ToRow(design, module, data),
                ["children"] = children,
            };
            if (RecordValues.Version(module, data) is { } version) payload["version"] = version;
            //結果が大きすぎれば、いちばん行の多い子一覧から半分に減らす (他のツールと同じ歯止め)
            while (true)
            {
                var json = JsonSerializer.Serialize(payload);
                if (json.Length <= _options.MaxResultChars) return (json, children);
                var largest = childLists.OrderByDescending(e => ((List<Dictionary<string, object?>>)e["rows"]!).Count).FirstOrDefault();
                if (largest == null) return (json, children);
                var rows = (List<Dictionary<string, object?>>)largest["rows"]!;
                if (rows.Count == 0) return (json, children);
                rows.RemoveRange(rows.Count / 2, rows.Count - rows.Count / 2);
                largest["truncated"] = true;
            }
        }

        //子の行と、更新に使う版 (楽観ロックのあるモジュールだけ)
        static Dictionary<string, object?> ToVersionedRow(DesignData design, ModuleDesign? module, ModuleData data)
        {
            var row = ModuleDataConverter.ToRow(design, module, data);
            if (module != null && data.Fields.ContainsKey(SystemFieldNames.OptimisticLocking) && RecordValues.Version(module, data) is { } version) row.TryAdd("version", version);
            return row;
        }

        //レコードを読むツールの共通の外枠: 1 返事の時間予算 → 同時実行の上限 → スコープを開いて (タイムアウトを入れて) 本体を呼ぶ → 権限拒否・時間切れを AI 向けのエラーに
        //指定の組み立て (項目の有無・型の誤りを文言で返す) は body の中でする: 読めないモジュールは、その前に権限で断る (指定が合っていても誤っていても同じ答え)
        async Task<string> ReadAsync(ModuleDesign module, string tool, AIChatToolContext context, RecordQueryBuilder? builder, Func<ModuleDataAccessScope, Task<string>> body)
        {
            var budget = QueryTimeBudget.Of(context.Items, _options.MaxQuerySecondsPerReply);
            if (budget.IsExhausted)
            {
                context.Logger?.LogWarning("AIChat ModuleDataAccess query time budget exhausted for {User} (conversation {Conversation})", context.Request.UserName, context.Request.ConversationId);
                return Error($"この返事でレコードの読み取りに使える時間 ({budget.LimitSeconds} 秒) を使い切りました。これ以上読まずに、ここまでの結果で答えてください。");
            }
            using var slot = await QueryGate.EnterAsync(module.DataSourceName ?? string.Empty, _options.MaxConcurrentQueries, _options.CommandTimeoutSeconds, context.CancellationToken);
            if (slot == null)
            {
                context.Logger?.LogWarning("AIChat ModuleDataAccess gate wait timed out on {DataSource}", module.DataSourceName);
                return Error("データベースが混み合っています。少し待ってからもう一度試してください。");
            }

            var timeout = budget.CommandTimeoutSeconds(_options.CommandTimeoutSeconds);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await using var scope = await _openScope(context.Request.UserName);
                if (scope.DbAccessor != null && timeout > 0) scope.DbAccessor.CommandTimeoutSeconds = timeout;
                await scope.ModuleDataIO.AuthorizationChecker.CheckAppAccessAsync();
                await CheckModuleReadAsync(scope.ModuleDataIO.AuthorizationChecker, module);
                var result = await body(scope);
                context.Logger?.LogInformation("AIChat ModuleDataAccess {Tool} done by {User} on {Module}: {ElapsedMs} ms", tool, context.Request.UserName, module.Name, stopwatch.ElapsedMilliseconds);
                return result;
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested) { throw; }
            catch (LowCodeAccessDeniedException e)
            {
                context.Logger?.LogWarning("AIChat ModuleDataAccess denied for {User}: {Module} {Message}", context.Request.UserName, module.Name, e.Message);
                return Error(e.Message, accessDenied: true);
            }
            catch (RecordQueryException e)
            {
                return Error(RecordQueryTexts.ForAI(e));
            }
            catch (Exception e)
            {
                var timedOut = timeout > 0 && stopwatch.Elapsed >= TimeSpan.FromSeconds(timeout) - TimeSpan.FromMilliseconds(500);
                //DB のエラー文 (表・列の名前や値が入る) は返さない。詳細はログ
                context.Logger?.LogWarning(e, "AIChat ModuleDataAccess {Tool} failed on {Module}: {ElapsedMs} ms, timedOut={TimedOut}", tool, module.Name, stopwatch.ElapsedMilliseconds, timedOut);
                if (timedOut) return Error($"{timeout} 秒で時間切れになりました。同じ指定を繰り返さず、条件で絞るか、日付の単位を大きくするか、limit を減らしてください。");
                //本体が利用者向けに作った文言
                if (e is LowCodeException) return Error(e.Message);
                //項目どうしの比較は列をそのまま比べるので、値の型が同じでも列の型が違うと DB が断る。指定の側で直せる誤りとして返す (レコード API と同じ)
                if (e is DbException { IsTransient: false } && builder?.ComparesFields == true)
                    return Error("DB が検索を実行できませんでした。otherField で比べる項目どうしの、列の型が同じか確かめてください。");
                return Error("レコードの読み取りに失敗しました (サーバーの側の問題です)。同じ指定を繰り返さないでください。");
            }
            finally
            {
                budget.Add(stopwatch.Elapsed);
            }
        }

        async Task<string> AggregateRecordsAsync(string moduleName, string purpose, Measure[] measures, Filter[]? filter,
            GroupBy[]? groupBy, Having[]? having, AggregateOrder[]? sort, int? limit, GroupSelection? withinGroupsOf, AIChatToolContext context)
        {
            var design = _design();
            var module = design?.Modules.Find((moduleName ?? string.Empty).Trim());
            if (design == null || module == null) return Error(ModuleNotFound(moduleName));

            var builder = new RecordQueryBuilder(design, module);

            context.Progress.Report(string.IsNullOrWhiteSpace(purpose) ? Resources.AIChat_Aggregating : purpose.Trim());

            return await ReadAsync(module, "aggregate_records", context, builder, async scope =>
            {
                var condition = builder.BuildAggregateCondition(filter, groupBy, measures, having, sort, limit, _options.MaxGroups, _options.FiscalYearStartMonth);
                condition.WithinGroupsOf = builder.BuildGroupSelection(withinGroupsOf, _options.FiscalYearStartMonth);
                context.Logger?.LogInformation("AIChat ModuleDataAccess aggregate_records by {User} (conversation {Conversation}): module={Module} filters={Filters} groupBy={GroupBy} measures={Measures}",
                    context.Request.UserName, context.Request.ConversationId, module.Name, filter?.Length ?? 0,
                    string.Join(",", condition.Groups.Select(g => g.Variable)), string.Join(",", condition.Measures.Select(builder.MeasureName)));

                var result = await scope.ModuleDataIO.AggregateAsync(condition);

                var groups = result.Rows.Select(row =>
                {
                    var json = new Dictionary<string, object?>();
                    if (condition.Groups.Count > 0)
                        json["key"] = condition.Groups.Select((g, i) => (Name: ModuleDataConverter.ToName(design, module, g.Variable), Value: ModuleDataConverter.KeyToJson(row.Keys[i], g, design, module)))
                            .ToDictionary(e => e.Name, e => e.Value);
                    for (var i = 0; i < condition.Measures.Count; i++) json[builder.MeasureName(condition.Measures[i])] = ModuleDataConverter.ToJsonValue(ModuleDataConverter.ToTyped(row.Value(i), ModuleDataConverter.FindPath(design, module, condition.Measures[i].Variable)));
                    return json;
                }).ToList();
                return Serialize(new Dictionary<string, object?>
                {
                    ["module"] = module.Name,
                    ["totalCount"] = result.TotalCount,
                    ["groupCount"] = result.GroupCount,
                    ["limited"] = result.IsLimited,
                    ["truncated"] = false,
                    ["groups"] = groups,
                }, groups);
            });
        }

        async Task<string> CrossTabAsync(string moduleName, string purpose, GroupBy[] rows, GroupBy[]? columns, Measure[] measures, Filter[]? filter,
            Having[]? having, AggregateOrder[]? sort, int? limit, bool withTotals, AIChatToolContext context)
        {
            var design = _design();
            var module = design?.Modules.Find((moduleName ?? string.Empty).Trim());
            if (design == null || module == null) return Error(ModuleNotFound(moduleName));
            var rowGroups = (rows ?? Array.Empty<GroupBy>()).Where(g => g != null && !string.IsNullOrWhiteSpace(g.Field)).ToArray();
            var columnGroups = (columns ?? Array.Empty<GroupBy>()).Where(g => g != null && !string.IsNullOrWhiteSpace(g.Field)).ToArray();

            var builder = new RecordQueryBuilder(design, module);

            context.Progress.Report(string.IsNullOrWhiteSpace(purpose) ? Resources.AIChat_Aggregating : purpose.Trim());

            return await ReadAsync(module, "cross_tab", context, builder, async scope =>
            {
                if (rowGroups.Length == 0) return Error("rows (行にする項目) を 1 つ以上指定してください。");
                //sort の group の番号は rows の番号 (列の並びは CrossTabBuilder が列の項目の順にする)。指定が無ければ行の項目の昇順
                var condition = builder.BuildAggregateCondition(filter, rowGroups.Concat(columnGroups).ToArray(), measures, having, sort, limit, _options.MaxGroups, _options.FiscalYearStartMonth);
                if (sort?.Any(s => s != null) == true)
                {
                    if (condition.SortConditions.Any(s => s.Target == AggregateSortTarget.Group && s.Index >= rowGroups.Length))
                        return Error("sort の group の index は rows の番号です (列は項目の順に並びます)。");
                }
                else
                {
                    condition.SortConditions.RemoveAll(s => s.Index >= rowGroups.Length);
                }
                context.Logger?.LogInformation("AIChat ModuleDataAccess cross_tab by {User} (conversation {Conversation}): module={Module} filters={Filters} rows={Rows} columns={Columns} measures={Measures}",
                    context.Request.UserName, context.Request.ConversationId, module.Name, filter?.Length ?? 0,
                    string.Join(",", condition.Groups.Take(rowGroups.Length).Select(g => g.Variable)), string.Join(",", condition.Groups.Skip(rowGroups.Length).Select(g => g.Variable)),
                    string.Join(",", condition.Measures.Select(builder.MeasureName)));

                var table = await CrossTabBuilder.BuildAsync(condition, rowGroups.Length, scope.ModuleDataIO.AggregateAsync, withTotals, _options.MaxCrossTabCells);
                if (table == null) return Error("集計に失敗しました。");

                var rowGroupList = condition.Groups.Take(rowGroups.Length).ToList();
                var columnGroupList = condition.Groups.Skip(rowGroups.Length).ToList();
                var measureNames = condition.Measures.Select(builder.MeasureName).ToList();
                var measurePaths = condition.Measures.Select(m => ModuleDataConverter.FindPath(design, module, m.Variable)).ToList();
                var payload = new Dictionary<string, object?>
                {
                    ["module"] = module.Name,
                    ["rows"] = table.Rows.Select(r => AxisToJson(r, rowGroupList, design, module)).ToList(),
                    ["columns"] = columnGroupList.Count == 0 ? new List<object?>() : table.Columns.Select(c => AxisToJson(c, columnGroupList, design, module)).ToList(),
                    ["measures"] = measureNames,
                    //列の軸が無い表は列が 1 つ (鍵なし) なので、セルは [行] だけにする
                    ["cells"] = measureNames.Select((name, m) => (name, cells: columnGroupList.Count == 0
                            ? table.Cells[m].Select(r => ModuleDataConverter.ToJsonValue(ModuleDataConverter.ToTyped(r[0].GetValue(), measurePaths[m]))).ToList()
                            : (object)table.Cells[m].Select(r => r.Select(c => ModuleDataConverter.ToJsonValue(ModuleDataConverter.ToTyped(c.GetValue(), measurePaths[m]))).ToList()).ToList()))
                        .ToDictionary(e => e.name, e => (object?)e.cells),
                    ["totalCount"] = table.TotalCount,
                    ["groupCount"] = table.GroupCount,
                    ["limited"] = table.IsLimited,
                };
                if (table.HasTotals)
                {
                    if (columnGroupList.Count > 0)
                    {
                        payload["rowTotals"] = measureNames.Select((name, m) => (name, totals: table.RowTotals[m].Select(v => ModuleDataConverter.ToJsonValue(ModuleDataConverter.ToTyped(v.GetValue(), measurePaths[m]))).ToList())).ToDictionary(e => e.name, e => (object?)e.totals);
                        payload["columnTotals"] = measureNames.Select((name, m) => (name, totals: table.ColumnTotals[m].Select(v => ModuleDataConverter.ToJsonValue(ModuleDataConverter.ToTyped(v.GetValue(), measurePaths[m]))).ToList())).ToDictionary(e => e.name, e => (object?)e.totals);
                    }
                    payload["grandTotals"] = measureNames.Select((name, m) => (name, total: ModuleDataConverter.ToJsonValue(ModuleDataConverter.ToTyped(table.GrandTotals[m].GetValue(), measurePaths[m])))).ToDictionary(e => e.name, e => e.total);
                }
                var json = JsonSerializer.Serialize(payload);
                if (json.Length > _options.MaxResultChars)
                    return Error($"表が大きすぎます ({table.Rows.Count} 行 × {table.Columns.Count} 列)。条件で絞るか、日付の単位を大きくするか、limit で行を減らしてください。");
                return json;
            });
        }

        //軸の値 1 つ (複数の軸を重ねたときは鍵が複数) を { key: { 項目: 値 }, text } に
        static Dictionary<string, object?> AxisToJson(CrossTabAxisValue axis, List<AggregateGroup> groups, DesignData design, ModuleDesign module)
        {
            var key = groups.Select((g, i) => (Name: ModuleDataConverter.ToName(design, module, g.Variable), Value: ModuleDataConverter.KeyToJson(axis.Keys[i], g, design, module))).ToDictionary(e => e.Name, e => e.Value);
            var text = string.Join(" / ", key.Values.Select(v => v is Dictionary<string, object?> d && d.TryGetValue("text", out var t) ? Convert.ToString(t, CultureInfo.InvariantCulture) : v == null ? string.Empty : Convert.ToString(v, CultureInfo.InvariantCulture)));
            return new Dictionary<string, object?> { ["key"] = key, ["text"] = text };
        }

        //読む項目。指定が無ければ DB 列を持つ全項目 (子一覧は除く)。Id は常に。指定に無い項目があれば例外 (メッセージを AI に返す)。
        //選択・リンクの表示名は、モジュールにあるリンク越しフィールド ("Customer.Name") を一緒に読んだときだけ分かるので足す
        static List<string> SelectFields(DesignData design, ModuleDesign module, IEnumerable<string> requested)
        {
            //値を複数持つ項目は、中の値を指されても項目ごと読む
            var names = requested.Select(f => ModuleDataConverter.FindPath(design, module, f) is { Member: not null } path ? path.Name : ModuleDataConverter.ToFieldName(f)).Where(f => f.Length > 0).Distinct().ToList();
            //無い項目 (表示名で頼んだ等) を黙って落とすと、AI は値が無いと受け取る。条件と同じく項目名を確かめるよう返す
            foreach (var name in names)
            {
                if (new RecordQueryBuilder(design, module).FindOrThrow(name, "fields").ThroughRecords) throw new RecordQueryException(RecordQueryError.UnknownField, "fields", name, module.Name);
            }
            if (names.Count == 0) names = module.Fields.Where(f => f is DbValueFieldDesignBase || FieldRules.IsMultiple(f) && !FieldRules.IsOpaque(f) && FieldRules.IsReadable(module, f)).Select(f => f.Name).ToList();
            if (!names.Contains(SystemFieldNames.Id)) names.Insert(0, SystemFieldNames.Id);
            foreach (var name in names.ToList())
            {
                var path = ModuleDataConverter.DisplayTextPath(design, module, name);
                if (path != null && !names.Contains(path)) names.Add(path);
            }
            return names;
        }

        //モジュールを読めなければ、本体が断るときと同じ例外 (行は読まない。list_modules / describe_module の MetadataAccess と同じ聞き方)
        static async Task CheckModuleReadAsync(AuthorizationChecker checker, ModuleDesign module)
        {
            try
            {
                //項目の権限のあるモジュールは、無い名前で聞く (モジュールの判定だけを通す)
                await checker.CheckFieldUserReadAsync(module.Name, module.Fields.OfType<PermissionFieldDesign>().Any() ? string.Empty : module.Fields.FirstOrDefault()?.Name ?? string.Empty);
            }
            catch (LowCodeException e) when (e is not LowCodeAccessDeniedException)
            {
            }
        }

        static string ModuleNotFound(string? moduleName) => $"モジュール '{moduleName}' はありません。list_modules で名前を確かめてください。";

        static string Error(string message, bool accessDenied = false)
            => JsonSerializer.Serialize(accessDenied ? new { error = message, accessDenied = true } : (object)new { error = message });

        //結果が大きすぎれば行を半分に減らす (RawDataAccess と同じ歯止め)
        string Serialize(Dictionary<string, object?> payload, List<Dictionary<string, object?>> rows)
        {
            while (true)
            {
                var json = JsonSerializer.Serialize(payload);
                if (json.Length <= _options.MaxResultChars || rows.Count == 0) return json;
                rows.RemoveRange(rows.Count / 2, rows.Count - rows.Count / 2);
                payload["truncated"] = true;
                if (payload.ContainsKey("rowCount")) payload["rowCount"] = rows.Count;
            }
        }
    }
}
