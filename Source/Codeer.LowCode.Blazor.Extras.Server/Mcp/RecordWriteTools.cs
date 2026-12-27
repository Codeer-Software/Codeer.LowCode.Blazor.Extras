using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Server.AI.Chat.ModuleDataAccess;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Codeer.LowCode.Blazor.Extras.Server.RestApi;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.Mcp
{
    /// <summary>レコードを書く道具 (create_record / update_record / delete_record)。値の形・検査・楽観ロックはレコード API と同じ <see cref="RecordWriter"/>。</summary>
    internal sealed class RecordWriteTools(Func<string, Task<ModuleDataAccessScope>> openScope, Func<DesignData?> design, ModuleDataAccessToolSet readTools, int maxChildRecords, Func<Exception, bool>? isUniqueViolation, ILogger? logger)
    {
        const string FieldsDescription = "書く項目。{ 項目名: 値 }。項目名は describe_module のフィールド名。候補値・リンクは表示名ではなく値 (コード・Id) だけを書く。"
            + "日付は \"yyyy-MM-dd\"、日時は \"yyyy-MM-ddTHH:mm:ss\" (UTC で保存する項目は末尾に Z)、数値は数値、空にするなら null。"
            + "値を複数持つ項目は { 中の値の名前: 値 } (書いた値だけが変わる。項目ごと null なら全部が空になる)。"
            + "子の一覧は変える行だけの配列: 足す行は { \"fields\": {...} }、変える行は { \"id\": \"...\", \"version\": \"...\", \"fields\": {...} }、消す行は { \"id\": \"...\", \"version\": \"...\", \"delete\": true }。書かない行はそのまま残る (「完全洗い替え」の一覧と、列に JSON で持つ一覧だけは、書いた配列が行の全部になり、書かない行は消える。get_record が行の全部を返さない (truncated が true か、行を含めていない) ときは、この 2 種の一覧への書き込みは断られ、何も保存されない。ユーザーにアプリの画面で直すよう伝える)。"
            + "埋め込んだレコードは { \"fields\": {...} }。"
            + "添付は、ファイルの中身を DB の列に入れる項目だけ { \"fileName\": \"a.pdf\", \"content\": \"<base64>\" } で書ける (外すなら null)。保存先に置く項目の添付は、この道具では入れられない。";

        public const string Instructions =
            "書く権限を許可された接続では、create_record / update_record / delete_record でレコードを追加・更新・削除できます (書けるのは、今のユーザーがアプリの画面で書けるものだけです)。\n"
            + "- 書くのはユーザーに頼まれたときだけ。頼まれた内容と違うレコード・項目には触らないこと。\n"
            + "- 書く前に describe_module で項目名・必須・候補値を確かめ、update_record / delete_record の前には get_record で今の内容と version を読みます。\n"
            + "- 画面での自動計算や連動は、ここでは動きません。describe_module のスクリプトや補足文書に決まり (合計の計算など) があれば、その結果の値も一緒に書きます。\n"
            + "- code が version_conflict なら、ほかの人が先に変えています。読み直し、変わった内容をユーザーに伝えてから続けてください。\n"
            + "- error が返ったら何も保存されていません (unreverted があれば、そのレコードだけは保存されています)。errors の path が誤りの場所です。\n";

        public IEnumerable<(AIFunction Function, bool IsDestructive)> Create(HttpContext http)
        {
            yield return (AIFunctionFactory.Create(
                ([Description("モジュール名 (list_modules の名前)。")] string moduleName,
                 [Description(FieldsDescription)] Dictionary<string, JsonElement> fields)
                    => WriteAsync(http, new RecordOperation { Method = RecordMethod.Create, Module = Name(moduleName), Fields = JsonSerializer.SerializeToElement(fields) }),
                "create_record", "レコードを 1 件追加する。戻り値は追加したレコードの id と version。"), false);

            yield return (AIFunctionFactory.Create(
                ([Description("モジュール名 (list_modules の名前)。")] string moduleName,
                 [Description("レコードの Id。")] string id,
                 [Description(FieldsDescription + "変える項目だけを書く。")] Dictionary<string, JsonElement> fields,
                 [Description("get_record で読んだ version。version が返らないモジュールでは省く。")] string? version = null)
                    => WriteAsync(http, new RecordOperation { Method = RecordMethod.Update, Module = Name(moduleName), Id = Name(id), Version = version, Fields = JsonSerializer.SerializeToElement(fields) }),
                "update_record", "レコードを 1 件更新する。書いた項目だけが変わる。読んだ後にほかの人が変えていたら保存しない。"), true);

            yield return (AIFunctionFactory.Create(
                ([Description("モジュール名 (list_modules の名前)。")] string moduleName,
                 [Description("レコードの Id。")] string id,
                 [Description("get_record で読んだ version。version が返らないモジュールでは省く。")] string? version = null)
                    => WriteAsync(http, new RecordOperation { Method = RecordMethod.Delete, Module = Name(moduleName), Id = Name(id), Version = version }),
                "delete_record", "レコードを 1 件削除する。"), true);
        }

        static string Name(string? text) => (text ?? string.Empty).Trim();

        async Task<string> WriteAsync(HttpContext http, RecordOperation operation)
        {
            try
            {
                var current = design() ?? throw RecordException.ModuleNotFound(operation.Module);
                await using var scope = await openScope(LoginPrincipal.GetUserId(http.User));
                await scope.ModuleDataIO.AuthorizationChecker.CheckAppAccessAsync();
                var writer = new RecordWriter(scope.ModuleDataIO, current, new RecordFiles(http, scope.ModuleDataIO), maxChildRecords, isUniqueViolation, logger,
                    (module, id) => readTools.FindWholeListsAsync(scope.ModuleDataIO, current, module, id));
                var result = (await writer.ExecuteAsync([operation], isBatch: false))[0];
                var body = new Dictionary<string, object?> { ["id"] = result.Id, ["status"] = result.Status };
                if (result.Version != null) body["version"] = result.Version;
                return JsonSerializer.Serialize(body, RecordValues.JsonOptions);
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { throw; }
            catch (AuditLogException) { throw; }
            catch (Exception e)
            {
                var known = RecordWriter.FromException(e, isUniqueViolation);
                if (known == null)
                {
                    logger?.LogError(e, "The record could not be written by the MCP tool (requestId {RequestId})", http.TraceIdentifier);
                    known = new RecordException(StatusCodes.Status500InternalServerError, RecordErrorCodes.ServerError, Resources.RestApi_ServerError) { Unreverted = (e as RecordSubmitException)?.Unreverted ?? [] };
                }
                var body = new Dictionary<string, object?> { ["error"] = known.Message, ["code"] = known.Unreverted.Count > 0 ? RecordErrorCodes.Unreverted : known.Code };
                if (known.IsDenied) body["accessDenied"] = true;
                if (known.Errors.Count > 0) body["errors"] = known.Errors;
                if (known.Unreverted.Count > 0) body["unreverted"] = known.Unreverted.Select(x => new { module = x.ModuleName, id = x.Id, kind = x.Kind.ToString() });
                return JsonSerializer.Serialize(body, RecordValues.JsonOptions);
            }
        }
    }
}
