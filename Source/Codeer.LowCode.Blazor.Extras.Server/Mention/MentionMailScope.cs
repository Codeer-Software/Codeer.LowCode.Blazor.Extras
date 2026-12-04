using Codeer.LowCode.Blazor.DataIO;

namespace Codeer.LowCode.Blazor.Extras.Server.Mention
{
    /// <summary>
    /// メンションの通知メールを裏で送る間に使う ModuleDataIO (メールの送信履歴を書く先)。
    /// 通知メールは通知の要求の応答を返した後に送るので、要求の ModuleDataIO はもう使えない。ホストが、要求を出した人の ModuleDataIO を新しく開いて渡す
    /// (意味検索の再索引の SemanticSearchReindexScope と同じ考え)。
    /// <c>owner</c> はこの ModuleDataIO を持つホスト側のオブジェクト (テンプレートの DataService など) で、送り終えたら Dispose される。
    /// </summary>
    public sealed class MentionMailScope(ModuleDataIO moduleDataIO, IAsyncDisposable? owner = null) : IAsyncDisposable
    {
        public ModuleDataIO ModuleDataIO { get; } = moduleDataIO;

        public async ValueTask DisposeAsync()
        {
            if (owner != null) await owner.DisposeAsync();
        }
    }
}
