using Codeer.LowCode.Blazor.DataIO;
using Codeer.LowCode.Blazor.DbAccess;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.Extras.Designer.Setup;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Extras.Fields;
using Codeer.LowCode.Blazor.Extras.Server.Auth.OAuth;
using Codeer.LowCode.Blazor.Extras.Server.FileManagement;
using Codeer.LowCode.Blazor.Extras.Services;
using Codeer.LowCode.Blazor.Extras.Test.Harness;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;
using Codeer.LowCode.Blazor.SystemSettings;

namespace Codeer.LowCode.Blazor.Extras.Test.Setup
{
    public class ApiClientSetupServiceTest : SetupTestBase, IAuthenticationContext
    {
        public Task<string> GetCurrentUserIdAsync() => Task.FromResult("1");

        static ApiClientSetupOptions DefaultOptions() => new() { DataSourceName = "Main" };

        //管理者を表す項目を持つユーザーモジュール
        void CreateFixtureWithAdmin()
        {
            CreateFixture("Member", "DisplayName");
            var user = Load().Modules.Find("Member")!;
            user.Fields.Add(new BooleanFieldDesign { Name = "IsAdmin", DbColumn = "is_admin" });
            SaveModule(user);
        }

        static ApiClientSetupOptions AdminOptions() => new() { DataSourceName = "Main", UserModuleName = "Member", UserDisplayNameField = "DisplayName", AdminField = "IsAdmin" };

        List<string> Errors(DesignData design)
            => design.Modules.Find("ApiClient")!.Fields.SelectMany(f => f.CheckDesign(new DesignCheckContext("ApiClient", design, Utilities.CreateDataSource())))
                .Where(e => e.Code.StartsWith(nameof(ApiClientFieldDesign))).Select(e => e.Code + " " + e.Message).ToList();

        [Test]
        public void 管理者の指定が無ければ誰も登録できない()
        {
            CreateFixture();
            var result = ApiClientSetupService.Run(Load(), ProjectDir, DefaultOptions(), DataSourceType.SQLite);
            Assert.That(result.CreatedModules, Is.EqualTo(new[] { "ApiClient" }));

            var design = Load();
            var module = design.Modules.Find("ApiClient")!;
            Assert.That((module.DbTable, module.DataSourceName), Is.EqualTo(("api_clients", "Main")));
            var condition = (FieldValueMatchCondition)module.UserWriteCondition.Condition!;
            Assert.That((module.UserWriteCondition.ModuleName, condition.SearchTargetVariable, ((StringValue)condition.Value).Value), Is.EqualTo(("AppUser", "Id.Value", "__nobody__")));
            Assert.That(Errors(design), Is.Empty);
            Assert.That(string.Join("\n", result.Notes), Does.Contain("今は誰も登録できません"));

            //閲覧は絞らない (絞る条件が決まらない)。絞るように案内する
            Assert.That(module.UserReadCondition.Condition, Is.Null);
            Assert.That(string.Join("\n", result.Notes), Does.Contain("閲覧も管理者に絞ってください"));

            var link = design.PageFrames.Find("Main")!.Left.Links.Single(e => e.Module == "ApiClient");
            Assert.That(link.ListPageDesign.UseNavigateToCreate, Is.True);
            var list = (ListFieldDesign)link.ListPageDesign.ListFieldDesign;
            Assert.That((list.CanNavigateToDetail, list.CanCreate, list.CanUpdate, list.CanDelete), Is.EqualTo((true, false, false, true)));
        }

        [Test]
        public void 管理者を表す項目とユーザーモジュールを差し替えられる()
        {
            CreateFixtureWithAdmin();
            var result = ApiClientSetupService.Run(Load(), ProjectDir, AdminOptions(), DataSourceType.SQLite);

            var design = Load();
            var module = design.Modules.Find("ApiClient")!;
            //登録できる人と読める人の両方を管理者に絞る
            foreach (var allowed in new[] { module.UserWriteCondition, module.UserReadCondition })
            {
                var condition = (FieldValueMatchCondition)allowed.Condition!;
                Assert.That((allowed.ModuleName, condition.SearchTargetVariable, ((BooleanValue)condition.Value).Value), Is.EqualTo(("Member", "IsAdmin.Value", (bool?)true)));
            }
            Assert.That(string.Join("\n", result.Notes), Does.Contain("登録と閲覧"));
            var user = module.Fields.OfType<LinkFieldDesign>().Single();
            Assert.That((user.SearchCondition.ModuleName, user.DisplayTextVariable), Is.EqualTo(("Member", "DisplayName.Value")));
            Assert.That(Errors(design), Is.Empty);
        }

        [Test]
        public void 管理者を表す項目が無ければ何も作らず例外()
        {
            CreateFixtureWithAdmin();
            var options = AdminOptions();
            options.AdminField = "DisplayName";
            Assert.Throws<InvalidOperationException>(() => ApiClientSetupService.Run(Load(), ProjectDir, options, DataSourceType.SQLite));
            Assert.That(Load().Modules.Find("ApiClient"), Is.Null);
        }

        //ログインユーザーのモジュール以外へのリンクは、生成した直後からデザインチェックのエラーになる
        [Test]
        public void ログインユーザーのモジュール以外を指定すると何も作らず例外()
        {
            CreateFixtureWithAdmin();
            var options = AdminOptions();
            options.UserModuleName = "Request";
            var e = Assert.Throws<InvalidOperationException>(() => ApiClientSetupService.Run(Load(), ProjectDir, options, DataSourceType.SQLite))!;
            Assert.That(e.Message, Does.Contain("'Request' is not the login user module").And.Contain("'Member'"));
            Assert.That(Directory.GetFiles(Path.Combine(ProjectDir, "Modules"), "ApiClient.*"), Is.Empty);
        }

        [TestCase("{}", "is not set")]
        [TestCase("""{ "CurrentUserModuleDesignName": "Nothing" }""", "does not exist")]
        public void ログインユーザーのモジュールが決まっていなければ何も作らず例外(string appSettings, string message)
        {
            CreateFixture();
            WriteFile("app.clprj", appSettings);
            var e = Assert.Throws<InvalidOperationException>(() => ApiClientSetupService.Run(Load(), ProjectDir, DefaultOptions(), DataSourceType.SQLite))!;
            Assert.That(e.Message, Does.Contain(message));
            Assert.That(Directory.GetFiles(Path.Combine(ProjectDir, "Modules"), "ApiClient.*"), Is.Empty);
        }

        [Test]
        public void SQLのデータソースでなければ何も作らず例外()
        {
            CreateFixture();
            Assert.Throws<InvalidOperationException>(() => ApiClientSetupService.Run(Load(), ProjectDir, DefaultOptions(), DataSourceType.Connector));
            Assert.That(Directory.GetFiles(Path.Combine(ProjectDir, "Modules"), "ApiClient.*"), Is.Empty);
        }

        [Test]
        public void 登録のモジュールが既にあれば名前が違っても作らない()
        {
            CreateFixture();
            ApiClientSetupService.Run(Load(), ProjectDir, DefaultOptions(), DataSourceType.SQLite);
            var options = DefaultOptions();
            options.ModuleName = "Another";
            var result = ApiClientSetupService.Run(Load(), ProjectDir, options, DataSourceType.SQLite);
            Assert.That((result.CreatedModules.Count, result.Ddl.Count), Is.EqualTo((0, 0)));
            Assert.That(result.SkippedModules, Is.EqualTo(new[] { "ApiClient" }));
        }

        [TestCase(DataSourceType.SQLite, "CREATE UNIQUE INDEX ux_api_clients_client_id ON api_clients (client_id);")]
        [TestCase(DataSourceType.PostgreSQL, "CREATE UNIQUE INDEX ux_api_clients_client_id ON api_clients (client_id);")]
        [TestCase(DataSourceType.Oracle, "CREATE UNIQUE INDEX ux_API_CLIENTS_CLIENT_ID ON API_CLIENTS (CLIENT_ID);")]
        [TestCase(DataSourceType.MySQL, "ALTER TABLE api_clients MODIFY client_id VARCHAR(200);", "CREATE UNIQUE INDEX ux_api_clients_client_id ON api_clients (client_id);")]
        [TestCase(DataSourceType.SQLServer, "ALTER TABLE api_clients ALTER COLUMN client_id NVARCHAR(200);", "CREATE UNIQUE INDEX ux_api_clients_client_id ON api_clients (client_id) WHERE client_id IS NOT NULL;")]
        public void DDLにクライアントIDの一意制約が付く(DataSourceType type, params string[] expected)
        {
            CreateFixture();
            var ddl = ApiClientSetupService.Run(Load(), ProjectDir, DefaultOptions(), type).Ddl;
            TestContext.Out.WriteLine(string.Join("\n", ddl));
            Assert.That(ddl.First(), Does.StartWith("CREATE TABLE"));
            Assert.That(ddl.TakeLast(expected.Length), Is.EqualTo(expected));
            foreach (var column in new[] { "name", "user_id", "allow_write", "is_enabled", "client_id", "secret_hash" }) Assert.That(string.Join("\n", ddl), Does.Contain(column).IgnoreCase);
        }

        //スクリプトの名前がモジュール自身のメンバーと重なると、項目ではなくモジュールのメンバーになる (デザインチェックのエラー)
        [Test]
        public void 雛形のスクリプトが使う項目の名前がモジュールのメンバーと重ならない()
        {
            CreateFixture();
            ApiClientSetupService.Run(Load(), ProjectDir, DefaultOptions(), DataSourceType.SQLite);
            var script = File.ReadAllText(Path.Combine(ProjectDir, "Modules", "ApiClient.mod.cs"));
            var used = Load().Modules.Find("ApiClient")!.Fields.Select(e => e.Name).Where(e => script.Contains(e + ".")).ToList();
            Assert.That(used, Is.Not.Empty);
            Assert.That(used.Where(e => typeof(Module).GetMember(e).Length != 0), Is.Empty);
        }

        //実 DB で確かめる。PostgreSQL などは環境変数に接続文字列があるときだけ
        [TestCase(DataSourceType.SQLite, "")]
        [TestCase(DataSourceType.PostgreSQL, "API_CLIENT_PG_CONNECTION")]
        [TestCase(DataSourceType.SQLServer, "API_CLIENT_MSSQL_CONNECTION")]
        [TestCase(DataSourceType.MySQL, "API_CLIENT_MYSQL_CONNECTION")]
        [TestCase(DataSourceType.Oracle, "API_CLIENT_ORACLE_CONNECTION")]
        public async Task 生成した表とモジュールで発行できる(DataSourceType type, string variable)
        {
            var dbFile = Path.Combine(ProjectDir, "test.db");
            var connection = type == DataSourceType.SQLite ? $"Data Source={dbFile};Pooling=False" : Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(connection)) Assert.Ignore(variable + " が未設定");

            CreateFixtureWithAdmin();
            var options = AdminOptions();
            options.TableName = "api_clients_" + Guid.NewGuid().ToString("N")[..6];
            var setup = ApiClientSetupService.Run(Load(), ProjectDir, options, type);
            var design = Load();
            //ユーザーの表は使わない (リンク先の表示名だけ)
            var users = options.TableName + "_u";
            var member = design.Modules.Find("Member")!;
            member.DbTable = users;
            if (type == DataSourceType.Oracle)
            {
                member.DbTable = users.ToUpperInvariant();
                foreach (var field in member.Fields.OfType<DbValueFieldDesignBase>()) field.DbColumn = field.DbColumn.ToUpperInvariant();
            }

            DbAccessor.ClearTableDefinitionCache();
            await using var db = new DbAccessor([new DataSource { Name = "Main", DataSourceType = type, ConnectionString = connection! }]);
            async Task RunAsync(string sql) => await db.ExecuteAsync("Main", sql.TrimEnd().TrimEnd(';'), new());
            var statements = string.Join("\n", setup.Ddl).Split(";\n").Where(e => e.Trim().Length != 0).ToList();
            try
            {
                foreach (var sql in statements) await RunAsync(sql);
                await RunAsync($"CREATE TABLE {users} (id INT, name VARCHAR(100), email VARCHAR(100), is_admin INT)");
                await RunAsync($"INSERT INTO {users} VALUES (1, 'admin', '', 1)");
                if (type == DataSourceType.PostgreSQL)
                {
                    await RunAsync($"ALTER TABLE {users} ALTER COLUMN is_admin TYPE BOOLEAN USING is_admin = 1");
                }

                var admin = new ModuleData { Name = "Member" };
                admin.Fields["Id"] = new IdFieldData { Value = "1" };
                admin.Fields["IsAdmin"] = new BooleanFieldData { Value = true };
                var client = new DbClientServices(design, () => new ModuleDataIO(design, this, db, new TemporaryFileManager(db, [], new List<IFileStorage>()))) { CurrentUserId = "1", CurrentUserData = admin };
                async Task<Module> NewAsync()
                {
                    var module = await client.CreateNewAsync("ApiClient");
                    await ((TextField)module.GetField("Name")!).SetValueAsync("連携");
                    await ((LinkField)module.GetField("User")!).SetValueAsync("1");
                    await ((BooleanField)module.GetField("Enabled")!).SetValueAsync(true);
                    return module;
                }

                //まだ発行していない行は何行あってもよい
                for (var i = 0; i < 2; i++) Assert.That(await (await NewAsync()).SubmitAsync(), Is.True, string.Join("\n", client.Logger.ErrorList));
                var issuing = await NewAsync();
                Assert.That(((TextField)issuing.GetField("ClientId")!).IsViewOnly, Is.True);
                Assert.That(await ((ApiClientField)issuing.GetField("Issue")!).IssueAsync(), Is.True, string.Join("\n", client.Logger.ErrorList));
                var issued = ((ApiClientField)issuing.GetField("Issue")!).Issued!;
                Assert.That((await ApiClientStore.Create(design, db)!.FindAsync(issued.ClientId))?.UserId, Is.EqualTo("1"));

                //同じ ID の行は作れない
                string Insert(string clientId) => $"INSERT INTO {options.TableName} (name, user_id, client_id) VALUES ('x', '1', '{clientId}')";
                await RunAsync(Insert("cli_other"));
                Assert.That(async () => await RunAsync(Insert(issued.ClientId)), Throws.Exception);
            }
            finally
            {
                foreach (var table in new[] { options.TableName, users })
                {
                    try { await RunAsync($"DROP TABLE {table}"); } catch { }
                }
            }
        }

        [Test]
        public void サンプルの表の定義がモジュールの列と合う()
        {
            var sql = File.ReadAllText(Path.Combine(ExampleDesignDir, "..", "SampleData", "base_tables.sql"));
            var table = sql[sql.IndexOf("api_clients (", StringComparison.Ordinal)..];
            table = table[..table.IndexOf(");", StringComparison.Ordinal)];
            CreateFixture();
            ApiClientSetupService.Run(Load(), ProjectDir, DefaultOptions(), DataSourceType.SQLite);
            foreach (var field in Load().Modules.Find("ApiClient")!.Fields.OfType<DbValueFieldDesignBase>()) Assert.That(table, Does.Contain("  " + field.DbColumn + " "));
            Assert.That(table, Does.Contain("secret_hash"));
        }
    }
}
