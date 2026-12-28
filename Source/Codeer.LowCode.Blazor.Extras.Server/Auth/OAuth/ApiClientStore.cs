using Codeer.LowCode.Blazor.DataIO.Db;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Design;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth
{
    /// <summary>
    /// 画面で登録した、API・MCP につなぐプログラム (<see cref="ApiClientFieldDesign"/> を置いたモジュールの行) の読み出し。
    /// トークンを出すときはまだ利用者がいないので、モジュールの読み書き (権限) は通せず、表と列をデザインから引いて直接読む (<see cref="LoginAccountStore"/> と同じ)。
    /// 停止・削除・秘密の作り直しをすぐ効かせるため、要求のたびに読む。
    /// <code>
    /// .AddOAuthServer(settings, resources, http => LoginAccountStore.Create(designData, db), serviceAccounts, http => ApiClientStore.Create(designData, db))
    /// </code>
    /// </summary>
    public sealed class ApiClientStore
    {
        readonly ModuleDesign _module;
        readonly ApiClientFieldDesign _field;
        readonly bool _isDuplicated;
        readonly IDbAccessor _db;

        ApiClientStore(ModuleDesign module, ApiClientFieldDesign field, bool isDuplicated, IDbAccessor db)
        {
            _module = module;
            _field = field;
            _isDuplicated = isDuplicated;
            _db = db;
        }

        /// <summary>デザインに <see cref="ApiClientFieldDesign"/> を置いたモジュールがあれば作る。無ければ null。</summary>
        public static ApiClientStore? Create(DesignData designData, IDbAccessor db)
        {
            var found = designData.Modules.ToList().SelectMany(m => m.Fields.OfType<ApiClientFieldDesign>(), (Module, Field) => (Module, Field)).ToList();
            return found.Count == 0 ? null : new ApiClientStore(found[0].Module, found[0].Field, found.Count > 1, db);
        }

        /// <summary>画面で発行した形のクライアント ID ("cli_" と 16 進の小文字 32 桁) か。ほかの種類の ID では DB を読まない。</summary>
        internal static bool IsClientId(string clientId)
            => clientId.Length == 36 && clientId.StartsWith("cli_", StringComparison.Ordinal) && clientId.AsSpan(4).IndexOfAnyExcept("0123456789abcdef") < 0;

        /// <summary>今つないでよいプログラム。無い・削除済み・無効・動くユーザーが空・秘密が無い・同じ ID の行が 2 つある、はどれも null。</summary>
        internal async Task<OAuthRegisteredClient?> FindAsync(string clientId)
        {
            //デザインの誤りは、画面で登録したプログラムだけを止める (作るときに例外にすると、ほかのつなぎ方も止まる)
            if (_isDuplicated) throw new InvalidOperationException("ApiClientStore: only one ApiClientField can be placed in the application.");
            if (_db.GetDataSource(_module.DataSourceName)?.DataSourceType is not { } type)
                throw new InvalidOperationException($"ApiClientStore: data source '{_module.DataSourceName}' of module '{_module.Name}' is not an SQL data source.");
            if (string.IsNullOrWhiteSpace(_module.DbTable)) throw new InvalidOperationException($"ApiClientStore: DbTable of module '{_module.Name}' is not set.");
            var idColumn = RoleColumn(nameof(_field.ClientIdField), _field.ClientIdField);
            var secretColumn = !string.IsNullOrWhiteSpace(_field.DbColumnSecretHash) ? _field.DbColumnSecretHash
                : throw new InvalidOperationException($"ApiClientStore: DbColumnSecretHash of {_field.Name} in module '{_module.Name}' is not set.");
            var nameColumn = RoleColumn(nameof(_field.NameField), _field.NameField);
            var userColumn = RoleColumn(nameof(_field.UserField), _field.UserField);
            var allowWriteColumn = RoleColumn(nameof(_field.AllowWriteField), _field.AllowWriteField);
            var isEnabledColumn = RoleColumn(nameof(_field.IsEnabledField), _field.IsEnabledField);
            var logicalDelete = LoginAccountStore.DbColumnOf(_module, SystemFieldNames.LogicalDelete);
            var deletedMarker = LoginAccountStore.DbColumnOf(_module, SystemFieldNames.DeletedAt) ?? LoginAccountStore.DbColumnOf(_module, SystemFieldNames.Deleter);

            var (q, p) = LoginAccountStore.Sql(type);
            var columns = new[] { idColumn, secretColumn, nameColumn, userColumn, allowWriteColumn, isEnabledColumn }.Distinct().Select(q);
            var sql = $"select {string.Join(", ", columns)} from {q(_module.DbTable)} where {q(idColumn)} = {p}1{LoginAccountStore.NotDeleted(type, logicalDelete, deletedMarker)}";
            var rows = await _db.QueryAsync(_module.DataSourceName, sql, new() { { p + "1", new ParamAndRawDbTypeName { Value = clientId } } });
            if (rows.Count != 1) return null;

            string Text(string column) => Convert.ToString(LoginAccountStore.Value(rows[0], column), CultureInfo.InvariantCulture) ?? string.Empty;
            bool Flag(string column) => LoginAccountStore.IsActiveValue(LoginAccountStore.Value(rows[0], column));

            //照合順序によっては、大文字・小文字の違う ID の行も合う
            var userId = Text(userColumn);
            if (Text(idColumn) != clientId || !Flag(isEnabledColumn) || userId.Length == 0) return null;
            var secretHash = Text(secretColumn);
            if (secretHash.Length != SHA256.HashSizeInBytes * 2 || !secretHash.All(char.IsAsciiHexDigit)) return null;

            return new OAuthRegisteredClient(clientId, Text(nameColumn), userId, Convert.FromHexString(secretHash),
                Flag(allowWriteColumn) ? [OAuthScopes.DataRead, OAuthScopes.DataWrite] : [OAuthScopes.DataRead],
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secretHash + "\n" + userId))));
        }

        string RoleColumn(string role, string fieldName)
            => LoginAccountStore.DbColumnOf(_module, fieldName) ?? throw new InvalidOperationException($"ApiClientStore: '{fieldName}' ({role} of {_field.Name}) is not a DB field of module '{_module.Name}'.");
    }
}
