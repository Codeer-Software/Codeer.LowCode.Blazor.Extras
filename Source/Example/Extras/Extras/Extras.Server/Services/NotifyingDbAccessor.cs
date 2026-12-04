using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Extras.Server.Services
{
    /// <summary>
    /// DB への保存が確定した・取り消されたことを知らせる DbAccessor。
    /// 「保存が確定してから外へ出す」処理 (メンションの通知メール) が使う。画面の保存・ファイル取込・スクリプト・ジョブのどの保存も、確定はここを通る。
    /// </summary>
    public class NotifyingDbAccessor(DataSource[] dataSources) : DbAccessor(dataSources)
    {
        /// <summary>確定した後。</summary>
        public event Action? Committed;

        /// <summary>確定せずに接続を片付けるとき (取り消し・破棄)。確定の後の片付けでも呼ばれる。</summary>
        public event Action? Cleared;

        public override async Task CommitAsync()
        {
            await base.CommitAsync();
            Committed?.Invoke();
        }

        public override async ValueTask ClearAsync()
        {
            Cleared?.Invoke();
            await base.ClearAsync();
        }
    }
}
