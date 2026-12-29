using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Globalization;
using System.Security.Cryptography;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// 外からのアクセスの、人ごとの許可 (<see cref="ApiAccessFieldDesign"/> を置いたログインユーザーのモジュールの行) の読み出し。
    /// トークンを出すときはまだ利用者がいないので、モジュールの読み書き (権限) は通せず、表と列をデザインから引いて直接読む (<see cref="LoginAccountStore"/> と同じ)。
    /// 許可の変更・秘密の作り直しをすぐ効かせるため、要求のたびに読む。
    /// <code>
    /// .AddOAuthServer(settings, resources, http => LoginAccountStore.Create(designData, db), serviceAccounts, http => ApiAccessStore.Create(designData, db))
    /// </code>
    /// </summary>
    public sealed class ApiAccessStore
    {
        readonly ModuleDesign _module;
        readonly ApiAccessFieldDesign _field;
        readonly string? _designError;
        readonly IDbAccessor _db;

        ApiAccessStore(ModuleDesign module, ApiAccessFieldDesign field, string? designError, IDbAccessor db)
        {
            _module = module;
            _field = field;
            _designError = designError;
            _db = db;
        }

        /// <summary>デザインに <see cref="ApiAccessFieldDesign"/> を置いたモジュールがあれば作る。無ければ null。</summary>
        public static ApiAccessStore? Create(DesignData designData, IDbAccessor db)
        {
            var found = designData.Modules.ToList().SelectMany(m => m.Fields.OfType<ApiAccessFieldDesign>(), (Module, Field) => (Module, Field)).ToList();
            if (found.Count == 0) return null;
            var error = found.Count > 1 ? "only one ApiAccessField can be placed in the application."
                : found[0].Module.Name != designData.AppSettings.CurrentUserModuleDesignName ? $"the ApiAccessField must be placed in the login user module (it is in '{found[0].Module.Name}')."
                : null;
            return new ApiAccessStore(found[0].Module, found[0].Field, error, db);
        }

        /// <summary>画面で発行した形のクライアント ID ("cli_" と 16 進の小文字 32 桁) か。ほかの種類の ID では DB を読まない。</summary>
        internal static bool IsClientId(string clientId)
            => clientId.Length == 36 && clientId.StartsWith("cli_", StringComparison.Ordinal) && clientId.AsSpan(4).IndexOfAnyExcept("0123456789abcdef") < 0;

        /// <summary>そのクライアント ID のキーを持つ人の許可。無い・削除済み・同じ ID の行が 2 つある・秘密が無い・キーを使わない設定、はどれも null。</summary>
        internal async Task<ApiAccess?> FindByClientIdAsync(string clientId)
        {
            if (!UsesKey) return null;
            var idColumn = RoleColumn(nameof(_field.ClientIdField), _field.ClientIdField);
            //照合順序によっては、大文字・小文字の違う ID の行も合う
            return await FindAsync(idColumn, clientId) is { SecretHash: not null } access && access.ClientId == clientId ? access : null;
        }

        /// <summary>その人の許可。無い・削除済みなら null。</summary>
        internal async Task<ApiAccess?> FindByUserIdAsync(string userId)
        {
            var idColumn = UserIdColumn();
            var id = await LoginAccountStore.IdParameterAsync(_db, _module.DataSourceName, _module.DbTable, idColumn, userId);
            return id == null ? null : await FindAsync(idColumn, id);
        }

        string UserIdColumn()
            => _module.Fields.OfType<IdFieldDesign>().FirstOrDefault()?.DbColumn is { Length: > 0 } column ? column
                : throw new InvalidOperationException($"ApiAccessStore: module '{_module.Name}' has no IdField with a DbColumn.");

        async Task<ApiAccess?> FindAsync(string keyColumn, object key)
        {
            //デザインの誤りは、作るときではなく読むときに知らせる (作るときに例外にすると、人ごとの許可を見ないつなぎ方も止まる)
            if (_designError != null) throw new InvalidOperationException("ApiAccessStore: " + _designError);
            if (_db.GetDataSource(_module.DataSourceName)?.DataSourceType is not { } type)
                throw new InvalidOperationException($"ApiAccessStore: data source '{_module.DataSourceName}' of module '{_module.Name}' is not an SQL data source.");
            if (string.IsNullOrWhiteSpace(_module.DbTable)) throw new InvalidOperationException($"ApiAccessStore: DbTable of module '{_module.Name}' is not set.");
            var userIdColumn = UserIdColumn();
            //キーを使わない設定では、クライアント ID と秘密の列は無くてよい
            var clientIdColumn = UsesKey ? RoleColumn(nameof(_field.ClientIdField), _field.ClientIdField) : null;
            var secretColumn = !UsesKey ? null : !string.IsNullOrWhiteSpace(_field.DbColumnSecretHash) ? _field.DbColumnSecretHash
                : throw new InvalidOperationException($"ApiAccessStore: DbColumnSecretHash of {_field.Name} in module '{_module.Name}' is not set.");
            var allowKeyColumn = FlagColumn(nameof(_field.AllowKeyField), _field.AllowKeyField);
            var allowLoginColumn = FlagColumn(nameof(_field.AllowLoginField), _field.AllowLoginField);
            var allowRestColumn = FlagColumn(nameof(_field.AllowRestField), _field.AllowRestField);
            var allowMcpColumn = FlagColumn(nameof(_field.AllowMcpField), _field.AllowMcpField);
            var allowWriteColumn = FlagColumn(nameof(_field.AllowWriteField), _field.AllowWriteField);
            var logicalDelete = LoginAccountStore.DbColumnOf(_module, SystemFieldNames.LogicalDelete);
            var deletedMarker = logicalDelete != null ? null : LoginAccountStore.DbColumnOf(_module, SystemFieldNames.DeletedAt) ?? LoginAccountStore.DbColumnOf(_module, SystemFieldNames.Deleter);

            var (q, p) = LoginAccountStore.Sql(type);
            var columns = new[] { userIdColumn, clientIdColumn, secretColumn, allowKeyColumn, allowLoginColumn, allowRestColumn, allowMcpColumn, allowWriteColumn }.OfType<string>().Distinct().Select(q);
            var sql = $"select {string.Join(", ", columns)} from {q(_module.DbTable)} where {q(keyColumn)} = {p}1{LoginAccountStore.NotDeleted(type, logicalDelete, deletedMarker)}";
            var rows = await _db.QueryAsync(_module.DataSourceName, sql, new() { { p + "1", new ParamAndRawDbTypeName { Value = key } } });
            if (rows.Count != 1) return null;

            string Text(string? column) => column == null ? string.Empty : Convert.ToString(LoginAccountStore.Value(rows[0], column), CultureInfo.InvariantCulture) ?? string.Empty;
            //チェックの入っていない行 (NULL) と、役割を指定していない許可は、許していない
            bool Flag(string? column) => column != null && LoginAccountStore.IsActiveValue(LoginAccountStore.Value(rows[0], column));

            var userId = Text(userIdColumn);
            if (userId.Length == 0) return null;
            var secretHash = Text(secretColumn);
            var hasSecret = secretHash.Length == SHA256.HashSizeInBytes * 2 && secretHash.All(char.IsAsciiHexDigit);
            return new ApiAccess(userId, Flag(allowKeyColumn), Flag(allowLoginColumn), Flag(allowRestColumn), Flag(allowMcpColumn), Flag(allowWriteColumn),
                Text(clientIdColumn), hasSecret ? Convert.FromHexString(secretHash) : null);
        }

        /// <summary>キー (クライアント ID と秘密) を使う設定か。</summary>
        internal bool UsesKey => !string.IsNullOrWhiteSpace(_field.AllowKeyField);

        //指定していない役割 (空) は、誰にも許さない
        string? FlagColumn(string role, string fieldName) => string.IsNullOrWhiteSpace(fieldName) ? null : RoleColumn(role, fieldName);

        string RoleColumn(string role, string fieldName)
            => LoginAccountStore.DbColumnOf(_module, fieldName) ?? throw new InvalidOperationException($"ApiAccessStore: '{fieldName}' ({role} of {_field.Name}) is not a DB field of module '{_module.Name}'.");
    }

    /// <summary>1 人の、外からのアクセスの許可 (ユーザーの行から読んだもの)。</summary>
    /// <param name="UserId">その人のユーザー Id。</param>
    /// <param name="AllowKey">キー (クライアント ID と秘密) でつなげるか。</param>
    /// <param name="AllowLogin">ログインして許可する流れでつなげるか。</param>
    /// <param name="AllowRest">REST API を使えるか。</param>
    /// <param name="AllowMcp">MCP を使えるか。</param>
    /// <param name="AllowWrite">書き込めるか (オフなら読むだけ)。</param>
    /// <param name="ClientId">発行済みのクライアント ID (未発行なら空)。</param>
    /// <param name="SecretHash">秘密のハッシュ (未発行なら null)。</param>
    internal sealed record ApiAccess(string UserId, bool AllowKey, bool AllowLogin, bool AllowRest, bool AllowMcp, bool AllowWrite, string ClientId, byte[]? SecretHash);
}
