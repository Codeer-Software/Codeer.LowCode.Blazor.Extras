using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Microsoft.Extensions.AI;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.Mcp
{
    /// <summary>
    /// <see cref="ModuleDataMcpTools"/> が作る道具 1 つと、クライアントに見せる印 (MCP の tool annotations)。
    /// ホストは印を MCP の SDK の <c>McpServerToolCreateOptions</c> に写す。印は確認の出し方の手がかりで、守りではない (権限は呼び出しのたびに本体が見る)。
    /// </summary>
    public sealed class ModuleDataMcpTool : DelegatingAIFunction
    {
        readonly Func<ModuleDataMcpTool, AIFunctionArguments, Func<Task<object?>>, Task<object?>> _run;

        internal ModuleDataMcpTool(AIFunction inner, string title, bool isReadOnly, bool isDestructive,
            Func<ModuleDataMcpTool, AIFunctionArguments, Func<Task<object?>>, Task<object?>> run) : base(inner)
        {
            Title = title;
            IsReadOnly = isReadOnly;
            IsDestructive = isDestructive;
            _run = run;
        }

        /// <summary>画面に出す名前。</summary>
        public string Title { get; }

        /// <summary>データを変えない道具。</summary>
        public bool IsReadOnly { get; }

        /// <summary>今あるデータを書き換える・消す道具。</summary>
        public bool IsDestructive { get; }

        /// <summary>結果 (文章・JSON の文字列) は、JSON の文字列として包み直さずにそのまま返す (包むと引用符とエスケープが付き、日本語が \uXXXX になる)。</summary>
        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
            => await _run(this, arguments, async () =>
            {
                //知らない名前の引数は誤りにする (黙って捨てると、条件の名前を間違えただけで全部の行が返る)
                if (JsonSchema.TryGetProperty("properties", out var known) && arguments.Keys.FirstOrDefault(e => !known.TryGetProperty(e, out _)) is { } unknown)
                    return JsonSerializer.Serialize(new { error = $"{string.Format(Resources.RestApi_UnknownProperty, unknown)} ({string.Join(", ", known.EnumerateObject().Select(e => e.Name))})", code = RecordErrorCodes.InvalidRequest }, RecordValues.JsonOptions);
                try
                {
                    var result = await base.InvokeCoreAsync(arguments, cancellationToken);
                    return result is JsonElement { ValueKind: JsonValueKind.String } text ? text.GetString() : result;
                }
                //引数の過不足・形の誤り。例外のままだと MCP の SDK が理由を伏せて返し、AI が書き直せない
                catch (Exception e) when (e is ArgumentException { ParamName: "arguments" } or JsonException)
                {
                    return JsonSerializer.Serialize(new { error = e.Message, code = RecordErrorCodes.InvalidRequest }, RecordValues.JsonOptions);
                }
            });
    }
}
