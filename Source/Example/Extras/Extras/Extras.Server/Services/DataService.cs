using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Server.Auth;
using Codeer.LowCode.Blazor.DbAccess;

namespace Extras.Server.Services
{
    public class DataService : IAuthenticationContext, IAsyncDisposable
    {
        public DbAccessor DbAccess { get; }
        public TemporaryFileManager TemporaryFileManager { get; }
        public CustomizedModuleDataIO ModuleDataIO { get; }
        //このリクエストが使うデザイン (最初に参照した時点の版に固定)。リクエストの外 (バックグラウンドのジョブ) では作った時点の版
        public RequestDesign Design { get; }

        readonly IHttpContextAccessor? _httpContextAccessor;
        readonly string? _fixedUserId;

        public DataService(IHttpContextAccessor? httpContextAccessor = null, RequestDesign? design = null)
        {
            _httpContextAccessor = httpContextAccessor;
            Design = design ?? new RequestDesign();
            var dbAccess = new NotifyingDbAccessor(SystemConfig.Instance.DataSources);
            DbAccess = dbAccess;
            TemporaryFileManager = new TemporaryFileManager(DbAccess, SystemConfig.Instance.TemporaryFileTableInfo, SystemConfig.Instance.FileStorages, this);
            ModuleDataIO = new CustomizedModuleDataIO(Design.DesignData, this, DbAccess, TemporaryFileManager);
            //メンションの通知メールは、保存が確定した後に送り、取り消されたら捨てる
            dbAccess.Committed += ModuleDataIO.MentionNotifier.OnCommitted;
            dbAccess.Cleared += ModuleDataIO.MentionNotifier.OnRolledBack;
        }

        /// <summary>リクエストの外 (バックグラウンドのジョブ) で、そのユーザーの権限のまま使うための DataService。</summary>
        public DataService(string userId) : this(httpContextAccessor: null)
            => _fixedUserId = userId;

        //デモログイン (AccountController) が設定した Cookie 認証のユーザー Id
        public async Task<string> GetCurrentUserIdAsync()
        {
            await Task.CompletedTask;
            if (_fixedUserId != null) return _fixedUserId;
            return LoginPrincipal.GetUserId(_httpContextAccessor?.HttpContext?.User);
        }

        public async ValueTask DisposeAsync()
            => await DbAccess.DisposeAsync();
    }
}
