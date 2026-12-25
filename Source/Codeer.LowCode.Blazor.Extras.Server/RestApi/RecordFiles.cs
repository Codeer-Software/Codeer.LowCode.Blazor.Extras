using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>
    /// 添付の受け渡しの札 (fileToken)。アップロードした人・モジュール・項目に結び付け、Data Protection で保護する。
    /// 中身は、置き場所に保存する項目なら一時ファイル、DB の列に入れる項目なら <see cref="IDistributedCache"/> に置く (<see cref="ContentLifetime"/> だけ)。
    /// </summary>
    internal sealed class RecordFiles(HttpContext http, ModuleDataIO io)
    {
        static readonly TimeSpan ContentLifetime = TimeSpan.FromHours(1);

        sealed record Token(string Module, string Field, Guid Guid, string FileName, long Size);

        IDataProtector Protector => http.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Codeer.LowCode.Blazor.Extras.RestApi.File", LoginPrincipal.GetUserId(http.User));

        static string CacheKey(Guid guid) => "restapi.file." + guid.ToString("N");

        public string CreateToken(string module, string field, Guid guid, string fileName, long size)
            => Protector.Protect(JsonSerializer.Serialize(new Token(module, field, guid, fileName, size)));

        /// <summary>DB の列に入れる項目の中身を預かる。</summary>
        public async Task<string> KeepContentAsync(string module, string field, string fileName, byte[] content)
        {
            var guid = Guid.NewGuid();
            await http.RequestServices.GetRequiredService<IDistributedCache>()
                .SetAsync(CacheKey(guid), content, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ContentLifetime }, http.RequestAborted);
            return CreateToken(module, field, guid, fileName, content.Length);
        }

        /// <summary>札が指すファイルを、項目に入れる値に。使えない札 (ほかの人・ほかの項目のもの、期限切れ、保存済み) は null。</summary>
        public async Task<FileFieldData?> FindAsync(string module, FileFieldDesign field, string token)
        {
            Token? file;
            try
            {
                file = JsonSerializer.Deserialize<Token>(Protector.Unprotect(token));
            }
            catch (Exception e) when (e is CryptographicException or FormatException or JsonException)
            {
                return null;
            }
            if (file == null || file.Module != module || file.Field != field.Name) return null;

            var data = new FileFieldData { FileName = file.FileName, FileSize = file.Size, FileGuid = file.Guid };
            if (!string.IsNullOrEmpty(field.DbColumnFileContent))
            {
                data.Content = await http.RequestServices.GetRequiredService<IDistributedCache>().GetAsync(CacheKey(file.Guid), http.RequestAborted);
                return data.Content == null ? null : data;
            }
            try
            {
                await io.FileFieldDataIO.GetTemporaryFileLocation(module, field.Name, file.Guid, file.FileName);
                return data;
            }
            catch (LowCodeAccessDeniedException)
            {
                return null;
            }
        }
    }
}
