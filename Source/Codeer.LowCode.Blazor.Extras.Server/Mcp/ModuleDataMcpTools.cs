using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ChatClient;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.DesignKnowledge;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.AI.SemanticSearch;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Codeer.LowCode.Blazor.Repository.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.Mcp
{
    /// <summary>
    /// アプリのデータを MCP (Model Context Protocol) のクライアントに出すための道具の束。
    /// 設計の参照 (list_modules / describe_module)、レコードの参照 (find_records / get_record / aggregate_records / cross_tab)、
    /// 意味検索 (search_records。<see cref="SemanticSearchService"/> を渡し、設計に SemanticSearchField があるとき)、
    /// 書くスコープのある接続ではレコードの追加・更新・削除 (create_record / update_record / delete_record) を、接続したユーザーの権限で動かす。
    /// 行の読み出しと集計は本体の ModuleDataIO を通るので、モジュールの閲覧権限・行の条件・項目の読み取り権限・論理削除が画面と同じに効く
    /// (道具の中身は <see cref="ModuleDataAccessAgent"/> が AI チャットで使うものと同じ)。
    /// <para>
    /// このクラスは MCP の通信も認証も持たない。ホストが MCP のエンドポイントで認証したリクエストを渡して道具を作り、MCP のサーバーに載せる:
    /// </para>
    /// <code>
    /// var tools = new ModuleDataMcpTools(
    ///     userId => { var ds = new DataService(userId); return Task.FromResult(new ModuleDataAccessScope(ds.ModuleDataIO, ds, ds.DbAccess)); },
    ///     () => AppDesign.Store.GetDesignData(),
    ///     new ModuleDataAccessOptions(),
    ///     documents: () => AIChatDocument.ReadResources(designFileDirectory, "Guide"));   //業務の説明 (デザインの Resources のフォルダ)
    /// //リクエストごと: tools.CreateTools(httpContext) の各道具を McpServerTool.Create に渡し、Title・IsReadOnly・IsDestructive を McpServerToolCreateOptions に写す
    /// </code>
    /// </summary>
    public sealed class ModuleDataMcpTools
    {
        //文書は 1 組だけなので、文書のフォルダの名前は使わない (空にすると文書なしになる)
        const string DocumentFolder = "mcp";

        readonly IAIChatToolSet[] _toolSets;
        readonly RecordWriteTools _writeTools;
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
        /// <param name="isUniqueViolation">例外が一意制約の違反かを見分ける関数 (<see cref="RestApiOptions.IsUniqueViolation"/> と同じもの)</param>
        /// <param name="documents">
        /// 業務の説明の取り方 (設計から分からない決まり。用語の意味・状態の進め方・計算して入れる項目など)。都度呼ぶ。短ければ全文が使い方の説明 (<see cref="GetInstructions"/>) に入り、道具 read_document でも読める。
        /// 接続した人の全員に同じものを渡す。null なら文書なし
        /// </param>
        public ModuleDataMcpTools(Func<string, Task<ModuleDataAccessScope>> openScope, Func<DesignData?> design, ModuleDataAccessOptions options,
            ILoggerFactory? loggerFactory = null, SemanticSearchService? semanticSearch = null, Func<ModuleData?, DesignData?>? designForFront = null,
            Func<Exception, bool>? isUniqueViolation = null, Func<IReadOnlyList<AIChatDocument>>? documents = null)
        {
            _logger = loggerFactory?.CreateLogger<ModuleDataMcpTools>();
            var readTools = new ModuleDataAccessToolSet(openScope, design, options, semanticSearch == null ? null : semanticSearch.GetProvider);
            _writeTools = new RecordWriteTools(openScope, design, readTools, options.MaxRows, isUniqueViolation, _logger);
            //一覧と詳細は、接続したユーザーが使えるモジュールと項目だけにする
            Func<AIChatToolContext, Func<IMetadataAccess, Task<string?>>, Task<string?>> withAccess = async (context, describe) =>
            {
                await using var scope = await openScope(context.Request.UserName);
                return await describe(new MetadataAccess(scope.ModuleDataIO.AuthorizationChecker));
            };
            Func<string, IReadOnlyList<AIChatDocument>>? readDocuments = documents == null ? null : _ => documents();
            _toolSets =
            [
                designForFront == null
                    ? new DesignKnowledgeToolSet(design, readDocuments, showDbNames: false, withAccess: withAccess, includesScreens: false)
                    : new DesignKnowledgeToolSet(async context =>
                    {
                        await using var scope = await openScope(context.Request.UserName);
                        return designForFront(await scope.ModuleDataIO.AuthorizationChecker.GetCurrentUserAsync());
                    }, readDocuments, showDbNames: false, withAccess: withAccess, includesScreens: false),
                readTools,
            ];
        }

        /// <summary>道具の使い方と業務の説明 (MCP のサーバーの instructions に入れる)。業務の説明は変わるので、接続ごとに取る。</summary>
        public string GetInstructions()
        {
            var context = CreateContext(string.Empty, CancellationToken.None);
            return string.Join(Environment.NewLine, _toolSets.Select(e => e.GetInstructions(context).Trim()).Where(e => e.Length > 0).Append(RecordWriteTools.Instructions));
        }

        /// <summary>
        /// 接続したユーザーの権限で動く道具を作る。リクエストごとに作る (道具は作ったときのリクエストのユーザー・スコープ・中断の合図を使う)。
        /// 書く道具 (create_record / update_record / delete_record) は、アクセストークンに <c>data.write</c> のスコープがあるときだけ入る。
        /// <see cref="AuditLogger"/> が登録されていれば、呼び出しごとに監査ログ (操作名は <c>Mcp.道具の名前</c>) を二段で書く。
        /// </summary>
        public IReadOnlyList<ModuleDataMcpTool> CreateTools(HttpContext http)
        {
            var context = CreateContext(LoginPrincipal.GetUserId(http.User), http.RequestAborted);
            var tools = _toolSets.SelectMany(e => e.CreateTools(context)).OfType<AIFunction>().Select(e => Create(e, isReadOnly: true, isDestructive: false)).ToList();
            if (OAuthServer.HasScope(http.User, OAuthScopes.DataWrite)) tools.AddRange(_writeTools.Create(http).Select(e => Create(e.Function, isReadOnly: false, e.IsDestructive)));
            return tools;

            ModuleDataMcpTool Create(AIFunction function, bool isReadOnly, bool isDestructive)
                => new(function, Resources.ResourceManager.GetString("Mcp_Title_" + function.Name) ?? function.Name, isReadOnly, isDestructive, (tool, arguments, invoke) => RunAsync(http, tool, arguments, invoke));
        }

        //監査: 道具の呼び出しは Controller のアクションではないので、ミドルウェアの代わりにここで記録する
        static async Task<object?> RunAsync(HttpContext http, ModuleDataMcpTool tool, AIFunctionArguments arguments, Func<Task<object?>> invoke)
        {
            var logger = http.RequestServices?.GetService<AuditLogger>();
            if (logger is not { IsEnabled: true }) return await invoke();

            var audit = new AuditContext();
            AuditContext.Current = audit;
            audit.Event.Category = tool.IsReadOnly ? AuditCategory.DataRead : AuditCategory.DataWrite;
            audit.Event.Action = "Mcp." + tool.Name;
            if (OAuthServer.GetClient(http.User) is { Length: > 0 } client) audit.AddNote("Client", client);
            //書く道具の対象は、保存の側が書いたレコードごとに入れる
            if (tool.IsReadOnly && Text(arguments, "moduleName") is { Length: > 0 } module) audit.AddTarget(module, Text(arguments, "id"), "Read");

            var operation = await AuditOperation.BeginAsync(logger, audit, http, () => Task.FromResult(LoginPrincipal.GetUserId(http.User)));
            object? result;
            try
            {
                result = await invoke();
            }
            catch (Exception e)
            {
                try { await operation.CompleteAsync(e); } catch (AuditLogException) { }
                throw;
            }
            SetFailure(audit, result as string);
            await operation.CompleteAsync(null);
            return result;
        }

        static string? Text(AIFunctionArguments arguments, string name) => arguments.TryGetValue(name, out var value) ? value?.ToString()?.Trim() : null;

        //道具は失敗を { error, code, accessDenied } の JSON で返す
        static void SetFailure(AuditContext audit, string? result)
        {
            if (result == null || !result.StartsWith("{\"error\"", StringComparison.Ordinal)) return;
            using var json = JsonDocument.Parse(result);
            var reason = (json.RootElement.TryGetProperty("code", out var code) ? code.GetString() + ": " : string.Empty) + json.RootElement.GetProperty("error").GetString();
            if (json.RootElement.TryGetProperty("accessDenied", out var denied) && denied.ValueKind == JsonValueKind.True) audit.Deny(reason);
            else audit.Fail(reason);
        }

        AIChatToolContext CreateContext(string userId, CancellationToken cancellationToken)
            => new(new AIChatAgentRequest { UserName = userId, ConversationId = "mcp", DocumentFolder = DocumentFolder }, NoProgress.Instance, cancellationToken, _logger);

        sealed class NoProgress : IAIChatProgress
        {
            public static readonly NoProgress Instance = new();
            public void Report(string progressText) { }
            public void ReportPartial(AIChatReply partialReply) { }
        }
    }
}
