using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DataIO.Db.Definition;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Extras.Designer.Setup;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.Json;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Codeer.LowCode.Blazor.Extras.Test.Setup
{
    public class ApiAccessSetupServiceTest : SetupTestBase, IAuthenticationContext
    {
        static readonly string[] Flags = ["AllowApiKey", "AllowApiLogin", "AllowRestApi", "AllowMcp", "AllowApiWrite"];
        static readonly string[] FlagColumns = ["allow_api_key", "allow_api_login", "allow_rest_api", "allow_mcp", "allow_api_write"];
        static readonly string[] AddedFields = [.. Flags, "ApiClientId", "ApiAccess", "ApiAccessPermission"];

        string _userId = "1";
        public Task<string> GetCurrentUserIdAsync() => Task.FromResult(_userId);

        [SetUp]
        public void SetUpUser() => _userId = "1";

        //許可の項目を守る PermissionField の対象
        static readonly string[] Protected = [.. Flags, "ApiClientId", "ApiAccess"];

        //管理者を表す項目を持つユーザーモジュール (書ける人は絞っていない)
        void CreateFixtureWithAdmin(Action<ModuleDesign>? change = null)
        {
            CreateFixture("Member", "DisplayName");
            var user = Load().Modules.Find("Member")!;
            user.Fields.Add(new BooleanFieldDesign { Name = "IsAdmin", DbColumn = "is_admin" });
            change?.Invoke(user);
            SaveModule(user);
        }

        SetupResult Run(DataSourceType type = DataSourceType.SQLite, List<DbTableDefinition>? existingTables = null, string adminField = "IsAdmin", string? items = null)
        {
            var options = new ApiAccessSetupOptions { AdminField = adminField };
            if (items != null)
            {
                var names = items.Split(',');
                (options.UseKey, options.UseLogin, options.UseRest, options.UseMcp, options.UseWrite)
                    = (names.Contains("key"), names.Contains("login"), names.Contains("rest"), names.Contains("mcp"), names.Contains("write"));
            }
            return ApiAccessSetupService.Run(Load(), ProjectDir, options, type, existingTables);
        }

        static string[] RolesOf(ApiAccessFieldDesign field) => [field.AllowKeyField, field.AllowLoginField, field.AllowRestField, field.AllowMcpField, field.AllowWriteField];

        Dictionary<string, string> ReadFiles()
            => Directory.GetFiles(ProjectDir, "*", SearchOption.AllDirectories).ToDictionary(e => Path.GetRelativePath(ProjectDir, e), e => Convert.ToBase64String(File.ReadAllBytes(e)));

        void AssertFailsWithoutWriting(string message, DataSourceType type = DataSourceType.SQLite, string adminField = "IsAdmin", string? items = null)
        {
            var before = ReadFiles();
            var e = Assert.Throws<InvalidOperationException>(() => Run(type, adminField: adminField, items: items))!;
            Assert.That(e.Message, Does.Contain(message));
            Assert.That(ReadFiles(), Is.EqualTo(before));
        }

        [Test]
        public void ログインユーザーのモジュールに許可の項目とキーのフィールドを足す()
        {
            CreateFixtureWithAdmin();
            var before = Load();
            var files = ReadFiles();
            var result = Run();

            var module = Load().Modules.Find("Member")!;
            Assert.That(module.Fields.Select(e => e.Name), Is.EqualTo(before.Modules.Find("Member")!.Fields.Select(e => e.Name).Concat(AddedFields)));
            Assert.That(Flags.Select(e => ((BooleanFieldDesign)module.Fields.Single(f => f.Name == e)).DbColumn), Is.EqualTo(FlagColumns));
            var clientId = module.Fields.OfType<TextFieldDesign>().Single(e => e.Name == "ApiClientId");
            Assert.That((clientId.DbColumn, clientId.TextEditEmptyType), Is.EqualTo(("api_client_id", TextEditEmptyType.Null)));
            var field = module.Fields.OfType<ApiAccessFieldDesign>().Single();
            Assert.That(new[] { field.AllowKeyField, field.AllowLoginField, field.AllowRestField, field.AllowMcpField, field.AllowWriteField }, Is.EqualTo(Flags));
            Assert.That((field.ClientIdField, field.DbColumnSecretHash), Is.EqualTo(("ApiClientId", "api_secret_hash")));

            //変えるのはユーザーのモジュールのファイルだけ。レイアウトには置かない
            Assert.That(ReadFiles().Where(e => files.GetValueOrDefault(e.Key) != e.Value).Select(e => e.Key), Is.EqualTo(new[] { Path.Combine("Modules", "Member.mod.json") }));
            string Layouts(ModuleDesign m) => JsonConverterEx.SerializeObject(new { m.DetailLayouts, m.ListLayouts, m.SearchLayouts });
            Assert.That(Layouts(module), Is.EqualTo(Layouts(before.Modules.Find("Member")!)));

            Assert.That((result.CreatedModules.Count, result.SkippedModules.Count), Is.EqualTo((0, 0)));
            foreach (var name in AddedFields) Assert.That(string.Join("\n", result.Notes), Does.Contain(name));
        }

        [Test]
        public void 許可の項目とキーは管理者だけが書ける()
        {
            CreateFixtureWithAdmin();
            var result = Run();
            var module = Load().Modules.Find("Member")!;
            var permission = module.Fields.OfType<PermissionFieldDesign>().Single();
            Assert.That((permission.Name, permission.IsExcludeMode), Is.EqualTo(("ApiAccessPermission", false)));
            //管理者を表す項目も守る (本人が自分を管理者にできないように)
            Assert.That(permission.TargetFields, Is.EquivalentTo(Protected.Append("IsAdmin")));
            Assert.That(permission.ReadCondition.Condition, Is.Null);
            var condition = (FieldValueMatchCondition)permission.WriteCondition.Condition!;
            Assert.That((permission.WriteCondition.ModuleName, condition.SearchTargetVariable, condition.Comparison, ((BooleanValue)condition.Value).Value),
                Is.EqualTo(("Member", "CurrentUser.IsAdmin.Value", MatchComparison.Equal, (bool?)true)));
            Assert.That(string.Join("\n", result.Notes), Does.Contain("IsAdmin"));
            //モジュールを書ける人は変えない
            Assert.That(module.UserWriteCondition.Condition, Is.Null);
        }

        [Test]
        public void 管理者の指定が無ければ誰も許可の項目を書けない()
        {
            CreateFixtureWithAdmin();
            var result = Run(adminField: "");
            var permission = Load().Modules.Find("Member")!.Fields.OfType<PermissionFieldDesign>().Single();
            Assert.That(permission.TargetFields, Is.EquivalentTo(Protected));
            var condition = (FieldValueMatchCondition)permission.WriteCondition.Condition!;
            Assert.That((condition.SearchTargetVariable, condition.Comparison, ((StringValue)condition.Value).Value), Is.EqualTo(("CurrentUser.Id.Value", MatchComparison.Equal, "__nobody__")));
            Assert.That(string.Join("\n", result.Notes), Does.Contain("今は誰も"));
        }

        [Test]
        public void 管理者を表す項目がBooleanFieldでなければ何も書かず例外()
        {
            CreateFixtureWithAdmin();
            AssertFailsWithoutWriting("'DisplayName' is not a BooleanField", adminField: "DisplayName");
            AssertFailsWithoutWriting("'Nothing' is not a BooleanField", adminField: "Nothing");
        }

        List<string> CheckAddedFields()
        {
            var design = Load();
            var module = design.Modules.Find("Member")!;
            var columns = new[] { "id", "name", "email", "is_admin", "api_client_id", "api_secret_hash" }.Concat(FlagColumns).Select(e => new DbColumnDefinition { Name = e }).ToList();
            var context = new DesignCheckContext("Member", design, new() { ["Main"] = [new DbTableDefinition { Name = module.DbTable, Columns = columns }] });
            return module.Fields.Where(e => AddedFields.Contains(e.Name)).SelectMany(e => e.CheckDesign(context)).Select(e => e.Code + " " + e.Message).ToList();
        }

        [TestCase("")]
        [TestCase("IsAdmin")]
        public void 生成した設計にApiAccessFieldの指摘が無い(string adminField)
        {
            CreateFixtureWithAdmin();
            Run(adminField: adminField);
            Assert.That(CheckAddedFields().Where(e => e.StartsWith(nameof(ApiAccessFieldDesign))), Is.Empty);
        }

        [TestCase("")]
        [TestCase("IsAdmin")]
        public void 生成した設計が本体のデザインチェックを通る(string adminField)
        {
            CreateFixtureWithAdmin();
            Run(adminField: adminField);
            Assert.That(CheckAddedFields(), Is.Empty);
        }

        //flags = 足すチェック、roles = 役割 (キー,ログイン,REST,MCP,書き込み) に指定する項目
        [TestCase("key,login,rest,mcp,write", "AllowApiKey,AllowApiLogin,AllowRestApi,AllowMcp,AllowApiWrite", "AllowApiKey,AllowApiLogin,AllowRestApi,AllowMcp,AllowApiWrite")]
        [TestCase("key,login,mcp,write", "AllowApiKey,AllowApiLogin,AllowMcp,AllowApiWrite", "AllowApiKey,AllowApiLogin,,AllowMcp,AllowApiWrite")]
        [TestCase("key,login,rest,mcp", "AllowApiKey,AllowApiLogin,AllowRestApi,AllowMcp", "AllowApiKey,AllowApiLogin,AllowRestApi,AllowMcp,")]
        [TestCase("login,rest,mcp,write", "AllowApiLogin,AllowRestApi,AllowMcp,AllowApiWrite", ",AllowApiLogin,AllowRestApi,AllowMcp,AllowApiWrite")]
        [TestCase("key,rest,mcp", "AllowApiKey,AllowRestApi,AllowMcp", "AllowApiKey,,AllowRestApi,AllowMcp,")]
        //つなぎ方も口も 1 つずつなら、チェックは口の 1 つだけ
        [TestCase("login,mcp", "AllowMcp", ",AllowMcp,,AllowMcp,")]
        [TestCase("login,mcp,write", "AllowMcp,AllowApiWrite", ",AllowMcp,,AllowMcp,AllowApiWrite")]
        [TestCase("login,rest", "AllowRestApi", ",AllowRestApi,AllowRestApi,,")]
        [TestCase("key,rest", "AllowRestApi", "AllowRestApi,,AllowRestApi,,")]
        [TestCase("key,mcp,write", "AllowMcp,AllowApiWrite", "AllowMcp,,,AllowMcp,AllowApiWrite")]
        public void 選んだ許可だけを足す(string items, string flags, string roles)
        {
            CreateFixtureWithAdmin();
            var before = Load().Modules.Find("Member")!.Fields.Select(e => e.Name).ToList();
            var result = Run(items: items);
            var module = Load().Modules.Find("Member")!;
            var usesKey = items.Contains("key");
            string[] names = [.. flags.Split(','), .. usesKey ? new[] { "ApiClientId" } : [], "ApiAccess"];
            Assert.That(module.Fields.Select(e => e.Name), Is.EqualTo(before.Concat(names).Append("ApiAccessPermission")));

            var field = module.Fields.OfType<ApiAccessFieldDesign>().Single();
            Assert.That(RolesOf(field), Is.EqualTo(roles.Split(',')));
            Assert.That((field.ClientIdField, field.DbColumnSecretHash), Is.EqualTo(usesKey ? ("ApiClientId", "api_secret_hash") : ("", "")));
            Assert.That(module.Fields.OfType<PermissionFieldDesign>().Single().TargetFields, Is.EquivalentTo(names.Append("IsAdmin")));

            var ddl = flags.Split(',').Select(e => $"ALTER TABLE app_users ADD COLUMN {FlagColumns[Array.IndexOf(Flags, e)]} BOOLEAN;").ToList();
            if (usesKey) ddl.AddRange(["ALTER TABLE app_users ADD COLUMN api_client_id TEXT;", "ALTER TABLE app_users ADD COLUMN api_secret_hash TEXT;", "CREATE UNIQUE INDEX ux_app_users_api_client_id ON app_users (api_client_id);"]);
            Assert.That(result.Ddl, Is.EqualTo(ddl));

            //案内に、足していない項目を出さない
            var notes = string.Join("\n", result.Notes);
            foreach (var name in Flags.Append("ApiClientId")) Assert.That(notes.Contains(name), Is.EqualTo(names.Contains(name)), name);

            Assert.That(CheckAddedFields(), Is.Empty);
        }

        [TestCase("rest,mcp,write", "Select the access with a key")]
        [TestCase("key,login,write", "Select REST API or MCP")]
        [TestCase("", "Select the access with a key")]
        public void つなぎ方か口を1つも選ばなければ何も書かず例外(string items, string message)
        {
            CreateFixtureWithAdmin();
            AssertFailsWithoutWriting(message, items: items);
        }

        //CLI の verb と同じ入口
        static int RunCli(params string[] args)
            => (int)typeof(SetupCli).GetMethod("RunApiAccess", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, [args])!;

        [TestCase(null, "AllowApiKey,AllowApiLogin,AllowRestApi,AllowMcp,AllowApiWrite")]
        [TestCase("login,mcp", ",AllowMcp,,AllowMcp,")]
        [TestCase("key, rest, mcp", "AllowApiKey,,AllowRestApi,AllowMcp,")]
        public void CLIのitemsで足す許可を選べる(string? items, string roles)
        {
            CreateFixtureWithAdmin();
            var ddl = Path.Combine(ProjectDir, "out.sql");
            string[] args = ["api-access-setup", ProjectDir, "--admin-field", "IsAdmin", .. items == null ? Array.Empty<string>() : ["--items", items], "--ddl-out", ddl];
            Assert.That(RunCli(args), Is.EqualTo(0));
            Assert.That(RolesOf(Load().Modules.Find("Member")!.Fields.OfType<ApiAccessFieldDesign>().Single()), Is.EqualTo(roles.Split(',')));
            Assert.That(File.ReadAllText(ddl).Contains("api_client_id"), Is.EqualTo(items?.Contains("key") != false));
        }

        [TestCase("login,mpc")]
        [TestCase("login,MCP")]
        public void CLIのitemsに知らない名前があれば何も書かず終了コード2(string items)
        {
            CreateFixtureWithAdmin();
            var before = ReadFiles();
            Assert.That(RunCli("api-access-setup", ProjectDir, "--items", items), Is.EqualTo(2));
            Assert.That(ReadFiles(), Is.EqualTo(before));
        }

        //絞るつもりの書き忘れで、全部を足さない
        [TestCase("--items", "--admin-field", "IsAdmin")]
        [TestCase("--admin-field", "IsAdmin", "--items")]
        public void CLIのitemsに値が無ければ何も書かず終了コード2(params string[] args)
        {
            CreateFixtureWithAdmin();
            var before = ReadFiles();
            Assert.That(RunCli(["api-access-setup", ProjectDir, .. args]), Is.EqualTo(2));
            Assert.That(ReadFiles(), Is.EqualTo(before));
        }

        [TestCase("{}", "is not set")]
        [TestCase("""{ "CurrentUserModuleDesignName": "Nothing" }""", "does not exist")]
        public void ログインユーザーのモジュールが決まっていなければ何も書かず例外(string appSettings, string message)
        {
            CreateFixtureWithAdmin();
            WriteFile("app.clprj", appSettings);
            AssertFailsWithoutWriting(message);
        }

        [Test]
        public void SQLのデータソースでないか表が無ければ何も書かず例外()
        {
            CreateFixtureWithAdmin();
            AssertFailsWithoutWriting("is not an SQL data source", type: DataSourceType.Connector);
            CreateFixtureWithAdmin(e => e.DbTable = "");
            AssertFailsWithoutWriting("has no table");
            CreateFixtureWithAdmin(e => e.Fields.Add(new QueryFieldDesign { Name = "Query" }));
            AssertFailsWithoutWriting("has no table");
        }

        [Test]
        public void 同じ名前のフィールドが既にあれば何も書かず例外()
        {
            foreach (var name in AddedFields)
            {
                CreateFixtureWithAdmin(e => e.Fields.Add(new LabelFieldDesign { Name = name }));
                AssertFailsWithoutWriting("already has the field(s): " + name + ".");
            }
        }

        [Test]
        public void 二回目は何もしない()
        {
            CreateFixtureWithAdmin();
            Run();
            var files = ReadFiles();
            var result = Run();
            Assert.That((result.CreatedModules.Count, result.Ddl.Count, result.Notes.Count), Is.EqualTo((0, 0, 0)));
            Assert.That(result.SkippedModules, Is.EqualTo(new[] { "Member" }));
            Assert.That(ReadFiles(), Is.EqualTo(files));
        }

        [Test]
        public void サブフォルダのモジュールはその場所のまま保存する()
        {
            CreateFixtureWithAdmin();
            var path = Path.Combine(ProjectDir, "Modules", "Master", "User", "Member.mod.json");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Move(Path.Combine(ProjectDir, "Modules", "Member.mod.json"), path);
            Run();
            Assert.That(Directory.GetFiles(ProjectDir, "Member.mod.json", SearchOption.AllDirectories), Is.EqualTo(new[] { path }));
            Assert.That(Load().Modules.Find("Member")!.Fields.OfType<ApiAccessFieldDesign>().Count(), Is.EqualTo(1));
        }

        [TestCase(DataSourceType.SQLite, "ADD COLUMN {0} BOOLEAN;", "ADD COLUMN {0} TEXT;", "CREATE UNIQUE INDEX ux_app_users_api_client_id ON app_users (api_client_id);")]
        [TestCase(DataSourceType.PostgreSQL, "ADD COLUMN {0} BOOLEAN;", "ADD COLUMN {0} TEXT;", "CREATE UNIQUE INDEX ux_app_users_api_client_id ON app_users (api_client_id);")]
        [TestCase(DataSourceType.MySQL, "ADD COLUMN {0} TINYINT(1);", "ADD COLUMN {0} TEXT;",
            "ALTER TABLE app_users MODIFY api_client_id VARCHAR(200);", "CREATE UNIQUE INDEX ux_app_users_api_client_id ON app_users (api_client_id);")]
        [TestCase(DataSourceType.SQLServer, "ADD {0} BIT;", "ADD {0} NVARCHAR(MAX);",
            "ALTER TABLE app_users ALTER COLUMN api_client_id NVARCHAR(200);", "CREATE UNIQUE INDEX ux_app_users_api_client_id ON app_users (api_client_id) WHERE api_client_id IS NOT NULL;")]
        [TestCase(DataSourceType.Oracle, "ADD ({0} NUMBER(1));", "ADD ({0} VARCHAR2(4000));", "CREATE UNIQUE INDEX ux_app_users_API_CLIENT_ID ON app_users (API_CLIENT_ID);")]
        public void DDLは列を足してクライアントIDに一意制約を付ける(DataSourceType type, string flag, string text, params string[] index)
        {
            CreateFixtureWithAdmin();
            var ddl = Run(type).Ddl;
            string Name(string column) => type == DataSourceType.Oracle ? column.ToUpperInvariant() : column;
            var expected = FlagColumns.Select(e => string.Format(flag, Name(e))).Concat(new[] { "api_client_id", "api_secret_hash" }.Select(e => string.Format(text, Name(e))))
                .Select(e => "ALTER TABLE app_users " + e).Concat(index);
            Assert.That(ddl, Is.EqualTo(expected));

            //設計の列の名前は DDL で作られる名前と同じ
            var module = Load().Modules.Find("Member")!;
            Assert.That(module.Fields.OfType<DbValueFieldDesignBase>().Where(e => AddedFields.Contains(e.Name)).Select(e => e.DbColumn), Is.EqualTo(FlagColumns.Append("api_client_id").Select(Name)));
            Assert.That(module.Fields.OfType<ApiAccessFieldDesign>().Single().DbColumnSecretHash, Is.EqualTo(Name("api_secret_hash")));
        }

        [Test]
        public void Oracleでもキーを使わなければチェックの列だけを足す()
        {
            CreateFixtureWithAdmin();
            Assert.That(Run(DataSourceType.Oracle, items: "login,mcp").Ddl, Is.EqualTo(new[] { "ALTER TABLE app_users ADD (ALLOW_MCP NUMBER(1));" }));
            Assert.That(Load().Modules.Find("Member")!.Fields.OfType<ApiAccessFieldDesign>().Single().DbColumnSecretHash, Is.Empty);
        }

        [TestCase(DataSourceType.PostgreSQL, "")]
        [TestCase(DataSourceType.SQLServer, " WHERE api_client_id IS NOT NULL")]
        public void スキーマ付きの表では索引の名前の点を下線にする(DataSourceType type, string where)
        {
            CreateFixtureWithAdmin(e => e.DbTable = "dbo.app_users");
            var ddl = Run(type).Ddl;
            Assert.That(ddl.Last(), Is.EqualTo($"CREATE UNIQUE INDEX ux_dbo_app_users_api_client_id ON dbo.app_users (api_client_id){where};"));
            Assert.That(ddl.SkipLast(1), Has.All.StartsWith("ALTER TABLE dbo.app_users "));
        }

        [Test]
        public void 既にある列は足さない()
        {
            CreateFixtureWithAdmin();
            var ddl = Run(existingTables: [new DbTableDefinition { Name = "APP_USERS", Columns = [new() { Name = "Allow_Mcp" }, new() { Name = "api_secret_hash" }] }]).Ddl;
            Assert.That(ddl.Count(e => e.StartsWith("ALTER TABLE")), Is.EqualTo(5));
            Assert.That(string.Join("\n", ddl), Does.Not.Contain("allow_mcp").And.Not.Contain("api_secret_hash"));
        }

        //実 DB で確かめる。SQLite 以外は環境変数に接続文字列があるときだけ
        [TestCase(DataSourceType.SQLite, "")]
        [TestCase(DataSourceType.PostgreSQL, "API_ACCESS_PG_CONNECTION")]
        [TestCase(DataSourceType.SQLServer, "API_ACCESS_MSSQL_CONNECTION")]
        [TestCase(DataSourceType.MySQL, "API_ACCESS_MYSQL_CONNECTION")]
        [TestCase(DataSourceType.Oracle, "API_ACCESS_ORACLE_CONNECTION")]
        public async Task 足した列と設計で許可とキーを使える(DataSourceType type, string variable)
        {
            var dbFile = Path.Combine(ProjectDir, "test.db");
            var connection = type == DataSourceType.SQLite ? $"Data Source={dbFile};Pooling=False" : Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(connection)) Assert.Ignore(variable + " が未設定");

            var table = "app_users_" + Guid.NewGuid().ToString("N")[..6];
            string Name(string name) => type == DataSourceType.Oracle ? name.ToUpperInvariant() : name;
            CreateFixtureWithAdmin(module =>
            {
                module.DbTable = Name(table);
                foreach (var field in module.Fields.OfType<DbValueFieldDesignBase>()) field.DbColumn = Name(field.DbColumn);
            });
            var setup = Run(type);
            var design = Load();

            DbAccessor.ClearTableDefinitionCache();
            await using var db = new DbAccessor([new DataSource { Name = "Main", DataSourceType = type, ConnectionString = connection! }]);
            async Task RunAsync(string sql) => await db.ExecuteAsync("Main", sql.TrimEnd().TrimEnd(';'), new());
            try
            {
                var (id, flag, on) = type switch
                {
                    DataSourceType.SQLite => ("INTEGER PRIMARY KEY AUTOINCREMENT", "BOOLEAN", "1"),
                    DataSourceType.PostgreSQL => ("BIGSERIAL PRIMARY KEY", "BOOLEAN", "true"),
                    DataSourceType.SQLServer => ("BIGINT IDENTITY(1,1) PRIMARY KEY", "BIT", "1"),
                    DataSourceType.MySQL => ("BIGINT AUTO_INCREMENT PRIMARY KEY", "TINYINT(1)", "1"),
                    _ => ("NUMBER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY", "NUMBER(1)", "1"),
                };
                //利用者が既にいる表に列を足す
                await RunAsync($"CREATE TABLE {table} (id {id}, name VARCHAR(100), email VARCHAR(100), is_admin {flag})");
                await RunAsync($"INSERT INTO {table} (name, is_admin) VALUES ('admin', {on})");
                await RunAsync($"INSERT INTO {table} (name) VALUES ('batch')");
                foreach (var sql in setup.Ddl) await RunAsync(sql);

                var client = new DbClientServices(design, () => new ModuleDataIO(design, this, db, new TemporaryFileManager(db, [], new List<IFileStorage>())));
                //画面は管理者のつもりのまま、サーバーが見る人だけを変える
                client.CurrentUserId = "1";
                client.CurrentUserData = new ModuleData { Name = "Member" };
                client.CurrentUserData.Fields["Id"] = new IdFieldData { Value = "1" };
                client.CurrentUserData.Fields["IsAdmin"] = new BooleanFieldData { Value = true };

                //まだキーを発行していない人は何人でも足せる
                for (var i = 0; i < 2; i++)
                {
                    var added = await client.CreateNewAsync("Member");
                    await ((TextField)added.GetField("DisplayName")!).SetValueAsync("追加 " + i);
                    Assert.That(await added.SubmitAsync(), Is.True, string.Join("\n", client.Logger.ErrorList));
                }

                async Task<bool?> AllowAsync(params string[] names)
                {
                    var module = await client.OpenAsync("Member", "2");
                    foreach (var name in names) await ((BooleanField)module.GetField(name)!).SetValueAsync(true);
                    return await module.SubmitAsync();
                }
                _userId = "2";
                foreach (var name in Flags.Append("IsAdmin")) Assert.That(await AllowAsync(name), Is.Not.True, "本人は自分に許可を出せず管理者にもなれない: " + name);
                _userId = "1";
                Assert.That(await AllowAsync("AllowApiKey", "AllowRestApi"), Is.True, string.Join("\n", client.Logger.ErrorList));

                var issuing = await client.OpenAsync("Member", "2");
                Assert.That(((TextField)issuing.GetField("ApiClientId")!).IsViewOnly, Is.True);
                var field = (ApiAccessField)issuing.GetField("ApiAccess")!;
                Assert.That(await field.IssueAsync(), Is.True, string.Join("\n", client.Logger.ErrorList));
                var issued = field.Issued!;
                var store = ApiAccessStore.Create(design, db)!;
                foreach (var access in new[] { await store.FindByClientIdAsync(issued.ClientId), await store.FindByUserIdAsync("2") })
                {
                    Assert.That(access, Is.Not.Null);
                    Assert.That((access!.UserId, access.AllowKey, access.AllowLogin, access.AllowRest, access.AllowMcp, access.AllowWrite), Is.EqualTo(("2", true, false, true, false, false)));
                    Assert.That((access.ClientId, Convert.ToHexString(access.SecretHash!).ToLowerInvariant()), Is.EqualTo((issued.ClientId, issued.SecretHash)));
                }
                //何も許していない人 (足した列は NULL)
                var nobody = await store.FindByUserIdAsync("1");
                Assert.That((nobody!.AllowKey, nobody.AllowLogin, nobody.AllowRest, nobody.AllowMcp, nobody.AllowWrite, nobody.SecretHash), Is.EqualTo((false, false, false, false, false, (byte[]?)null)));

                //同じ ID の行は作れない
                await RunAsync($"UPDATE {table} SET api_client_id = 'cli_other' WHERE id = 1");
                Assert.That(async () => await RunAsync($"UPDATE {table} SET api_client_id = '{issued.ClientId}' WHERE id = 1"), Throws.Exception);
            }
            finally
            {
                try { await RunAsync($"DROP TABLE {table}"); } catch { }
            }
        }

        [Test]
        public async Task チェック1つの設計と足した列で許可を読める()
        {
            CreateFixtureWithAdmin();
            var setup = Run(items: "login,mcp");
            var design = Load();
            DbAccessor.ClearTableDefinitionCache();
            await using var db = new DbAccessor([new DataSource { Name = "Main", DataSourceType = DataSourceType.SQLite, ConnectionString = $"Data Source={Path.Combine(ProjectDir, "test.db")};Pooling=False" }]);
            string[] statements =
            [
                "CREATE TABLE app_users (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT, email TEXT, is_admin BOOLEAN)",
                "INSERT INTO app_users (name) VALUES ('taro'), ('jiro')", .. setup.Ddl, "UPDATE app_users SET allow_mcp = 1 WHERE id = 1",
            ];
            foreach (var sql in statements) await db.ExecuteAsync("Main", sql, new());

            var store = ApiAccessStore.Create(design, db)!;
            foreach (var (id, allowed) in new[] { ("1", true), ("2", false) })
            {
                var access = (await store.FindByUserIdAsync(id))!;
                Assert.That((access.AllowKey, access.AllowLogin, access.AllowRest, access.AllowMcp, access.AllowWrite), Is.EqualTo((false, allowed, false, allowed, false)));
            }
            Assert.That(await store.FindByClientIdAsync("cli_" + new string('0', 32)), Is.Null);
        }

        [Test]
        public void サンプルの表の定義がユーザーのモジュールの列と合う()
        {
            var module = JsonConverterEx.DeserializeObject<ModuleDesign>(File.ReadAllText(Path.Combine(ExampleDesignDir, "Modules", "AppUser.mod.json")))!;
            var sql = File.ReadAllText(Path.Combine(ExampleDesignDir, "..", "SampleData", "base_tables.sql"));
            var table = sql[sql.IndexOf(module.DbTable + " (", StringComparison.Ordinal)..];
            table = table[..table.IndexOf(");", StringComparison.Ordinal)];
            foreach (var column in module.Fields.OfType<DbValueFieldDesignBase>().Select(e => e.DbColumn).Append(module.Fields.OfType<ApiAccessFieldDesign>().Single().DbColumnSecretHash))
                Assert.That(table, Does.Contain("  " + column + " "));
        }
    }
}
