using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Metadata;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Server.RestApi
{
    /// <summary>現在のユーザーの権限の判定 (サーバー)。レコードを読み書きするときと同じ、本体の <see cref="AuthorizationChecker"/> に聞く。</summary>
    internal sealed class MetadataAccess(AuthorizationChecker checker) : IMetadataAccess
    {
        public Task<bool> CanReadAsync(ModuleDesign module) => TryAsync(() => checker.CheckFieldUserReadAsync(module.Name, ModuleOnly(module)));

        public Task<bool> CanWriteAsync(ModuleDesign module) => TryAsync(() => checker.CheckFieldUserWriteAsync(module.Name, ModuleOnly(module)));

        public Task<bool> CanReadAsync(ModuleDesign module, FieldDesignBase field) => TryAsync(() => checker.CheckFieldUserReadAsync(module.Name, field.Name));

        public Task<bool> CanWriteAsync(ModuleDesign module, FieldDesignBase field) => TryAsync(() => checker.CheckFieldUserWriteAsync(module.Name, field.Name));

        //モジュールの判定だけを行わせる項目の名前。項目の権限が無いモジュールはどの項目でも同じ。
        //あるモジュールは無い名前で聞く (モジュールの判定を通ると「項目が無い」の例外になるので、費用が掛かる)
        static string ModuleOnly(ModuleDesign module) => module.Fields.OfType<PermissionFieldDesign>().Any() ? string.Empty : module.Fields.FirstOrDefault()?.Name ?? string.Empty;

        static async Task<bool> TryAsync(Func<Task> check)
        {
            try
            {
                await check();
                return true;
            }
            catch (LowCodeAccessDeniedException)
            {
                return false;
            }
            catch (LowCodeException)
            {
                return true;
            }
        }
    }
}
