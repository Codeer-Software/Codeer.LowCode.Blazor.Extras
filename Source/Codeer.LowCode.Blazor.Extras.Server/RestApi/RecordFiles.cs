using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>
    /// 添付の受け渡しの札 (fileToken)。アップロードした人・モジュール・項目に結び付け、Data Protection で保護する。
    /// 中身は一時ファイルに置く。DB の列に入れる項目は札を使わず、レコードの本文に中身を書く (<see cref="RecordWriter"/>)。
    /// </summary>
    internal sealed class RecordFiles(HttpContext http, ModuleDataIO io)
    {
        sealed record Token(string Module, string Field, Guid Guid, string FileName, long Size);

        IDataProtector Protector => http.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Codeer.LowCode.Blazor.Extras.RestApi.File", LoginPrincipal.GetUserId(http.User));

        public string CreateToken(string module, string field, Guid guid, string fileName, long size)
            => Protector.Protect(JsonSerializer.Serialize(new Token(module, field, guid, fileName, size)));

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
