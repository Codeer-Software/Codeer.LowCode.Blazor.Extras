using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ChatClient;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.DesignKnowledge;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.AI.SemanticSearch;
using Codeer.LowCode.Blazor.Repository.Data;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.Mcp
{
    /// <summary>
    /// アプリのデータを MCP (Model Context Protocol) のクライアントに出すための道具の束。
    /// 設計の参照 (list_modules / describe_module)、レコードの参照 (find_records / get_record / aggregate_records / cross_tab)、
    /// 意味検索 (search_records。<see cref="SemanticSearchService"/> を渡し、設計に SemanticSearchField があるとき) を、接続したユーザーの権限で動かす。
    /// 行の読み出しと集計は本体の ModuleDataIO を通るので、モジュールの閲覧権限・行の条件・項目の読み取り権限・論理削除が画面と同じに効く
    /// (道具の中身は <see cref="ModuleDataAccessAgent"/> が AI チャットで使うものと同じ)。
    /// <para>
    /// このクラスは MCP の通信も認証も持たない。ホストが MCP のエンドポイントで認証したユーザーの Id を渡して道具を作り、MCP のサーバーに載せる:
    /// </para>
    /// <code>
    /// var tools = new ModuleDataMcpTools(
    ///     userId => { var ds = new DataService(userId); return Task.FromResult(new ModuleDataAccessScope(ds.ModuleDataIO, ds, ds.DbAccess)); },
    ///     () => AppDesign.Store.GetDesignData(),
    ///     new ModuleDataAccessOptions());
    /// //リクエストごと: tools.CreateTools(userId) の各 AIFunction を MCP の道具にする
    /// </code>
    /// </summary>
    public sealed class ModuleDataMcpTools
    {
        readonly IAIChatToolSet[] _toolSets;
        readonly ILogger? _logger;

        /// <param name="openScope">ユーザー Id → そのユーザーの権限を持つ ModuleDataIO (<see cref="ModuleDataAccessScope"/>)。道具の呼び出しごとに開いて閉じる</param>
        /// <param name="design">デザイン定義の取り方 (ホットリロードで変わるので都度呼ぶ)</param>
        /// <param name="options">行数・グループ数・結果の文字数の上限と DB の負荷の上限 (会話の設定は使わない)</param>
        /// <param name="loggerFactory">道具の呼び出しの実行ログの出力先 (監査ログではない)。null ならログなし</param>
        /// <param name="semanticSearch">意味検索の入口 (保存時の索引付けに使っているものと同じ)。null なら意味検索なし</param>
        /// <param name="designForFront">
        /// 現在のユーザー (ユーザーモジュールの行。無ければ null) → そのユーザーへ画面用に送るデザイン。渡すと、クライアントに見せる設計 (list_modules / describe_module) は
        /// そのユーザーのブラウザが受け取るものと同じ範囲になる。null なら <paramref name="design"/> から DB の名前を除いて見せる
        /// </param>
        public ModuleDataMcpTools(Func<string, Task<ModuleDataAccessScope>> openScope, Func<DesignData?> design, ModuleDataAccessOptions options,
            ILoggerFactory? loggerFactory = null, SemanticSearchService? semanticSearch = null, Func<ModuleData?, DesignData?>? designForFront = null)
        {
            _logger = loggerFactory?.CreateLogger<ModuleDataMcpTools>();
            _toolSets =
            [
                designForFront == null
                    ? new DesignKnowledgeToolSet(design, documents: null, showDbNames: false)
                    : new DesignKnowledgeToolSet(async context =>
                    {
                        await using var scope = await openScope(context.Request.UserName);
                        return designForFront(await scope.ModuleDataIO.AuthorizationChecker.GetCurrentUserAsync());
                    }, documents: null, showDbNames: false),
                new ModuleDataAccessToolSet(openScope, design, options, semanticSearch == null ? null : semanticSearch.GetProvider),
            ];
        }

        /// <summary>道具の使い方の説明 (MCP のサーバーの instructions に入れる)。</summary>
        public string GetInstructions()
        {
            var context = CreateContext(string.Empty, CancellationToken.None);
            return string.Join(Environment.NewLine, _toolSets.Select(e => e.GetInstructions(context).Trim()).Where(e => e.Length > 0));
        }

        /// <summary>
        /// そのユーザーの権限で動く道具を作る。リクエストごとに作る (道具は作ったときのユーザーと中断の合図を持つ)。
        /// userId は認証済みのユーザーの Id (ユーザーモジュールの行の Id)。
        /// </summary>
        public IReadOnlyList<AIFunction> CreateTools(string userId, CancellationToken cancellationToken = default)
        {
            var context = CreateContext(userId, cancellationToken);
            return _toolSets.SelectMany(e => e.CreateTools(context)).OfType<AIFunction>().Select(e => (AIFunction)new TextResultFunction(e)).ToList();
        }

        //道具の結果 (文章・JSON の文字列) を、JSON の文字列として包み直さずにそのまま返す (包むと引用符とエスケープが付き、日本語が \uXXXX になる)
        sealed class TextResultFunction(AIFunction inner) : DelegatingAIFunction(inner)
        {
            protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
            {
                var result = await base.InvokeCoreAsync(arguments, cancellationToken);
                return result is JsonElement { ValueKind: JsonValueKind.String } text ? text.GetString() : result;
            }
        }

        AIChatToolContext CreateContext(string userId, CancellationToken cancellationToken)
            => new(new AIChatAgentRequest { UserName = userId, ConversationId = "mcp" }, NoProgress.Instance, cancellationToken, _logger);

        sealed class NoProgress : IAIChatProgress
        {
            public static readonly NoProgress Instance = new();
            public void Report(string progressText) { }
            public void ReportPartial(AIChatReply partialReply) { }
        }
    }
}
