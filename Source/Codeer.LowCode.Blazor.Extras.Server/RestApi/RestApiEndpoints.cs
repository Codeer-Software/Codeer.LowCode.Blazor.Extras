using Codeer.LowCode.Blazor.Extras.Server.AuditLog;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.Properties;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>レコード API の口 (docs/RestApi.md)。</summary>
    public static class RestApiEndpoints
    {
        /// <summary>
        /// レコード API の口を <paramref name="path"/> の下に開く。ルート・認可・監査の分類・応答の形はここで決まる。
        /// 口はアクセストークンだけで認証し (<see cref="OAuthServer.AddOAuthServer"/> が要る)、読む口は <see cref="OAuthScopes.DataRead"/>、書く口は <see cref="OAuthScopes.DataWrite"/> のスコープを確かめる。
        /// <paramref name="path"/> の下の無い口には 404 を返す。
        /// </summary>
        /// <param name="path">口を置くパス (例 "/api/v1")。<see cref="OAuthResource"/> のパスと同じにする</param>
        /// <param name="createService">そのリクエストのユーザーの権限で動く <see cref="RestApiService"/> を作る</param>
        /// <returns>開いた口の全部 (無い口の 404 は含まない)。同時に処理する数の上限など、ホストの決まりを足せる</returns>
        public static IEndpointConventionBuilder MapRestApi(this IEndpointRouteBuilder endpoints, string path, Func<HttpContext, RestApiService> createService)
        {
            var root = endpoints.MapGroup(path);
            var group = root.MapGroup(string.Empty);

            void Map(string method, string pattern, string name, string policy, AuditCategory category, Func<RestApiService, HttpContext, Task<IResult>> action)
                => group.MapMethods(pattern, [method], async http => await (await action(createService(http), http)).ExecuteAsync(http))
                    .RequireAuthorization(policy)
                    .WithMetadata(new AuditAttribute(category), new AuditActionName("RestApi." + name));

            void Read(string method, string pattern, string name, Func<RestApiService, HttpContext, Task<IResult>> action)
                => Map(method, pattern, name, OAuthServer.ReadPolicy, AuditCategory.DataRead, action);

            void Write(string method, string pattern, string name, Func<RestApiService, HttpContext, Task<IResult>> action)
                => Map(method, pattern, name, OAuthServer.WritePolicy, AuditCategory.DataWrite, action);

            Read("GET", "me", "Me", (api, http) => api.GetMeAsync(http));
            Read("GET", "modules", "Modules", (api, http) => api.GetModulesAsync(http));
            Read("GET", "modules/{module}", "Module", (api, http) => api.GetModuleAsync(http, Route(http, "module")));
            Read("GET", "openapi.json", "OpenApi", (api, http) => api.GetOpenApiAsync(http));
            Read("GET", "records/{module}", "List", (api, http) => api.GetRecordsAsync(http, Route(http, "module")));
            Read("POST", "records/{module}/query", "Query", (api, http) => api.QueryRecordsAsync(http, Route(http, "module")));
            Read("POST", "records/{module}/aggregate", "Aggregate", (api, http) => api.AggregateAsync(http, Route(http, "module")));
            Read("GET", "records/{module}/{id}", "Get", (api, http) => api.GetRecordAsync(http, Route(http, "module"), Route(http, "id")));
            Map("GET", "records/{module}/{id}/files/{field}", "DownloadFile", OAuthServer.ReadPolicy, AuditCategory.Export,
                (api, http) => api.DownloadFileAsync(http, Route(http, "module"), Route(http, "id"), Route(http, "field")));

            Write("POST", "records/{module}", "Create", (api, http) => api.CreateRecordAsync(http, Route(http, "module")));
            Write("PATCH", "records/{module}/{id}", "Update", (api, http) => api.UpdateRecordAsync(http, Route(http, "module"), Route(http, "id")));
            Write("PUT", "records/{module}/by/{field}/{value}", "Upsert", (api, http) => api.UpsertRecordAsync(http, Route(http, "module"), Route(http, "field"), Route(http, "value")));
            Write("DELETE", "records/{module}/{id}", "Delete", (api, http) => api.DeleteRecordAsync(http, Route(http, "module"), Route(http, "id")));
            Write("POST", "batch", "Batch", (api, http) => api.BatchAsync(http));
            Write("POST", "records/{module}/files/{field}", "UploadFile", (api, http) => api.UploadFileAsync(http, Route(http, "module"), Route(http, "field")));

            //無い口には、ホストの既定の応答 (画面など) ではなく 404 を返す。ホストが戻り値に足す決まり (認可・上限) は当てない
            root.MapFallback("{**path}", http => RestApiResult.Problem(http, new RecordException(StatusCodes.Status404NotFound, RecordErrorCodes.NotFound, Resources.RestApi_NotFound)).ExecuteAsync(http));
            return group;
        }

        static string Route(HttpContext http, string name) => http.Request.RouteValues[name] as string ?? string.Empty;
    }
}
