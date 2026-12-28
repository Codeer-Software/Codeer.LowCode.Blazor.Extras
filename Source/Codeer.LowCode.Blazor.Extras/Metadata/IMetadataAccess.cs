using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Metadata
{
    /// <summary>
    /// 現在のユーザーの、行によらない権限の判定 (行の条件で決まるものは「できる」と答える)。
    /// 判定そのものは本体がする。サーバーとブラウザで本体の口が違うので、作る側が渡す。
    /// </summary>
    internal interface IMetadataAccess
    {
        /// <summary>モジュールを読めるか。</summary>
        Task<bool> CanReadAsync(ModuleDesign module);

        /// <summary>モジュールに書けるか。</summary>
        Task<bool> CanWriteAsync(ModuleDesign module);

        /// <summary>項目を読めるか (モジュールを読めないときは呼ばれない)。</summary>
        Task<bool> CanReadAsync(ModuleDesign module, FieldDesignBase field);

        /// <summary>項目に書けるか (モジュールに書けないときは呼ばれない)。</summary>
        Task<bool> CanWriteAsync(ModuleDesign module, FieldDesignBase field);
    }
}
