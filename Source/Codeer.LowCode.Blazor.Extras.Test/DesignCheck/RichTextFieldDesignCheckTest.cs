using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.DesignLogic.Check;
using Codeer.LowCode.Blazor.DesignLogic.Refactor;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.OperatingModel;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Data;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Extras.Test.DesignCheck
{
    /// <summary>
    /// RichTextField のメンションの設計チェック (候補 = 同じモジュールの一覧フィールドの行)。
    /// 形: mod に一覧 Users (AppUser を読む) と RichTextField Body。AppUser はログインユーザーのモジュール (表 users・Id の列 id)。
    /// </summary>
    public class RichTextFieldDesignCheckTest
    {
        const string UserDs = "datasource";

        static string Code(int number) => DesignCheckCode.Create(typeof(RichTextFieldDesign), number);

        static ModuleDesign CreateUserModule(string name = "AppUser")
        {
            var user = new ModuleDesign { Name = name, DataSourceName = UserDs, DbTable = "users" };
            user.Fields.Add(new IdFieldDesign { Name = "Id", DbColumn = "id" });
            user.Fields.Add(new TextFieldDesign { Name = "Name", DbColumn = "name" });
            user.Fields.Add(new TextFieldDesign { Name = "LoginName", DbColumn = "login_name" });
            return user;
        }

        static ListFieldDesign CreateList(string moduleName = "AppUser")
            => new() { Name = "Users", SearchCondition = new SearchCondition { ModuleName = moduleName, LimitCount = null } };

        static RichTextFieldDesign CreateField() => new()
        {
            Name = "Body", DbColumn = "DbColumn",
            MentionListField = "Users", MentionDisplayNameField = "Name", MentionDisplayNameSubField = "LoginName",
        };

        //正しい形を作ってから、テストごとに 1 か所だけ崩す
        static List<DesignCheckInfo> Check(Action<Setup>? customize = null)
        {
            var setup = new Setup();
            customize?.Invoke(setup);
            if (setup.List != null) setup.Module.Fields.Add(setup.List);
            setup.Module.Fields.Add(setup.Field);
            return setup.Field.CheckDesign(new DesignCheckContext("mod", setup.DesignData, Utilities.CreateDataSource()));
        }

        class Setup
        {
            public DesignData DesignData { get; }
            public ModuleDesign Module { get; }
            public ModuleDesign User { get; } = CreateUserModule();
            public ListFieldDesign? List { get; set; } = CreateList();
            public RichTextFieldDesign Field { get; } = CreateField();

            public Setup()
            {
                (DesignData, Module) = Utilities.CreateDesignData();
                DesignData.AddModule(User);
                DesignData.AppSettings.CurrentUserModuleDesignName = User.Name;
            }

            /// <summary>ユーザーの表を見る一般向けのユーザーモジュール (書き込めない)。一覧はこれを読む。</summary>
            public ModuleDesign AddPublicUserModule()
            {
                var module = CreateUserModule("PublicUser");
                module.CanCreate = module.CanUpdate = module.CanDelete = false;
                DesignData.AddModule(module);
                List!.SearchCondition.ModuleName = module.Name;
                return module;
            }
        }

        static void AssertSingle(List<DesignCheckInfo> ret, int number, string member)
        {
            Assert.That(ret.Select(e => e.Code), Is.EqualTo(new[] { Code(number) }));
            ret[0].AssertFieldLocation("mod", "Body", member);
        }

        [Test]
        public void 一覧が空ならメンションを使わないので何も見ない()
        {
            //表示名の項目などが入ったままでも指摘しない (使われないだけ)
            var ret = Check(e =>
            {
                e.List = null;
                e.Field.MentionListField = string.Empty;
                e.Field.MentionDisplayNameField = "Nickname";
                e.Field.MentionDisplayNameSubField = "Account";
            });
            Assert.That(ret, Is.Empty);
        }

        [Test]
        public void ユーザーのモジュールを読む一覧なら指摘なし()
            => Assert.That(Check(), Is.Empty);

        [Test]
        public void サブ表示名の項目は空でもよい()
            => Assert.That(Check(e => e.Field.MentionDisplayNameSubField = string.Empty), Is.Empty);

        #region :1 一覧そのもの

        [Test]
        public void 一覧は同じモジュールにあること()
        {
            var ret = Check(e => e.List = null);
            AssertSingle(ret, 1, nameof(RichTextFieldDesign.MentionListField));
            Assert.That(ret[0].Message, Does.Contain("Users"));
        }

        [Test]
        public void 一覧はListFieldだけ()
        {
            var ret = Check(e =>
            {
                e.List = null;
                e.Module.Fields.Add(new DetailListFieldDesign { Name = "Users", SearchCondition = new SearchCondition { ModuleName = "AppUser" } });
            });
            AssertSingle(ret, 1, nameof(RichTextFieldDesign.MentionListField));
        }

        [Test]
        public void 列モードの一覧は使えない()
        {
            var ret = Check(e => e.List!.DbColumn = "DbColumn");
            AssertSingle(ret, 1, nameof(RichTextFieldDesign.MentionListField));
        }

        [Test]
        public void 検索フィールドと結び付いた一覧は使えない()
        {
            var ret = Check(e => e.Module.Fields.Add(new SearchFieldDesign { Name = "Search", ResultsViewFieldName = "Users" }));
            AssertSingle(ret, 1, nameof(RichTextFieldDesign.MentionListField));
            Assert.That(ret[0].Message, Does.Contain("Search"));
        }

        #endregion

        #region :2 全部の行 / :3 編集しない

        [Test]
        public void 件数の上限のある一覧は使えない()
        {
            var ret = Check(e => e.List!.SearchCondition.LimitCount = 50);
            AssertSingle(ret, 2, nameof(RichTextFieldDesign.MentionListField));
        }

        [Test]
        public void メモリ内ページングなら件数の上限があってよい()
        {
            var ret = Check(e =>
            {
                e.List!.SearchCondition.LimitCount = 50;
                e.List.IsInMemoryPaging = true;
            });
            Assert.That(ret, Is.Empty);
        }

        [TestCase(nameof(ListFieldDesignBase.CanCreate))]
        [TestCase(nameof(ListFieldDesignBase.CanUpdate))]
        [TestCase(nameof(ListFieldDesignBase.CanDelete))]
        [TestCase(nameof(ListFieldDesignBase.DeleteTogether))]
        public void 行を編集できる一覧と親と一緒に消す一覧は使えない(string property)
        {
            var ret = Check(e => typeof(ListFieldDesignBase).GetProperty(property)!.SetValue(e.List, true));
            AssertSingle(ret, 3, nameof(RichTextFieldDesign.MentionListField));
        }

        #endregion

        #region :4 一覧が読むモジュール

        [Test]
        public void ユーザーのモジュールが要る()
        {
            var ret = Check(e => e.DesignData.AppSettings.CurrentUserModuleDesignName = string.Empty);
            AssertSingle(ret, 4, nameof(RichTextFieldDesign.MentionListField));
        }

        [Test]
        public void 一覧が読むのはユーザーの表を見るモジュール()
        {
            //mod はユーザーとは別の表
            var ret = Check(e => e.List!.SearchCondition.ModuleName = "mod");
            AssertSingle(ret, 4, nameof(RichTextFieldDesign.MentionListField));
            Assert.That(ret[0].Message, Does.Contain("AppUser"));
        }

        [Test]
        public void 一般向けのユーザーモジュールを読む一覧なら指摘なし()
            => Assert.That(Check(e => e.AddPublicUserModule()), Is.Empty);

        //データソース / 表 / Id の列 のどれかが違えば、ユーザーの表を見るモジュールではない
        [TestCase("other", "users", "id")]
        [TestCase(UserDs, "members", "id")]
        [TestCase(UserDs, "users", "code")]
        public void 一般向けのユーザーモジュールは同じデータソースと表とIdの列(string dataSource, string table, string idColumn)
        {
            var ret = Check(e =>
            {
                var module = e.AddPublicUserModule();
                module.DataSourceName = dataSource;
                module.DbTable = table;
                module.Fields.OfType<IdFieldDesign>().Single().DbColumn = idColumn;
            });
            AssertSingle(ret, 4, nameof(RichTextFieldDesign.MentionListField));
        }

        #endregion

        #region :5 表示名とサブ表示名の項目

        [Test]
        public void 表示名の項目の指定が要る()
        {
            var ret = Check(e => e.Field.MentionDisplayNameField = string.Empty);
            AssertSingle(ret, 5, nameof(RichTextFieldDesign.MentionDisplayNameField));
        }

        [Test]
        public void 表示名の項目は一覧が読むモジュールにあること()
        {
            var ret = Check(e => e.Field.MentionDisplayNameField = "Nickname");
            AssertSingle(ret, 5, nameof(RichTextFieldDesign.MentionDisplayNameField));
            Assert.That(ret[0].Message, Does.Contain("Nickname").And.Contain("AppUser"));
        }

        [Test]
        public void サブ表示名の項目は一覧が読むモジュールにあること()
        {
            var ret = Check(e => e.Field.MentionDisplayNameSubField = "Account");
            AssertSingle(ret, 5, nameof(RichTextFieldDesign.MentionDisplayNameSubField));
        }

        [Test]
        public void 項目は一般向けのユーザーモジュールの側で確かめる()
        {
            //ユーザーのモジュールにあっても、一覧が読むモジュールに無ければ指摘
            var ret = Check(e => e.AddPublicUserModule().Fields.RemoveAll(f => f.Name == "LoginName"));
            AssertSingle(ret, 5, nameof(RichTextFieldDesign.MentionDisplayNameSubField));
            Assert.That(ret[0].Message, Does.Contain("PublicUser"));
        }

        #endregion

        #region :10 行の項目は値を持つフィールド

        [Test]
        public void 表示名の項目は値を持つフィールドであること()
        {
            //一覧フィールドは値 (Value) を持たない。画面でもサーバーでも名前が空になる
            var ret = Check(e =>
            {
                e.User.Fields.Add(new ListFieldDesign { Name = "Groups" });
                e.Field.MentionDisplayNameField = "Groups";
            });
            AssertSingle(ret, 10, nameof(RichTextFieldDesign.MentionDisplayNameField));
            Assert.That(ret[0].Message, Does.Contain("Groups").And.Contain("AppUser"));
        }

        [Test]
        public void サブ表示名の項目は値を持つフィールドであること()
        {
            var ret = Check(e =>
            {
                e.User.Fields.Add(new LabelFieldDesign { Name = "Caption" });
                e.Field.MentionDisplayNameSubField = "Caption";
            });
            AssertSingle(ret, 10, nameof(RichTextFieldDesign.MentionDisplayNameSubField));
        }

        [Test]
        public void アドレスの項目は値を持つフィールドであること()
        {
            var ret = Check(e =>
            {
                UseMail(e);
                e.User.Fields.Add(new FileFieldDesign { Name = "Photo" });
                e.Field.MentionMailAddressField = "Photo";
            });
            AssertSingle(ret, 10, nameof(RichTextFieldDesign.MentionMailAddressField));
        }

        [Test]
        public void 値を持つフィールドなら文字の項目でなくてもよい()
        {
            //Id・数値なども Value を持つ (読めるので指摘しない)
            Assert.That(Check(e =>
            {
                e.User.Fields.Add(new NumberFieldDesign { Name = "EmployeeNo", DbColumn = "employee_no" });
                e.Field.MentionDisplayNameField = "Id";
                e.Field.MentionDisplayNameSubField = "EmployeeNo";
            }), Is.Empty);
        }

        [Test]
        public void 値を持つかは一般向けのユーザーモジュールの側で確かめる()
        {
            //ユーザーのモジュールでは値を持つ項目でも、一覧が読むモジュールの同じ名前の項目が値を持たなければ指摘
            var ret = Check(e =>
            {
                var module = e.AddPublicUserModule();
                module.Fields.RemoveAll(f => f.Name == "LoginName");
                module.Fields.Add(new LabelFieldDesign { Name = "LoginName" });
            });
            AssertSingle(ret, 10, nameof(RichTextFieldDesign.MentionDisplayNameSubField));
            Assert.That(ret[0].Message, Does.Contain("PublicUser"));
        }

        #endregion

        #region :6 / :7 一般向けのユーザーモジュール

        [TestCase(nameof(ModuleDesign.CanCreate))]
        [TestCase(nameof(ModuleDesign.CanUpdate))]
        [TestCase(nameof(ModuleDesign.CanDelete))]
        public void 一般向けのユーザーモジュールは書き込めないこと(string property)
        {
            var ret = Check(e => typeof(ModuleDesign).GetProperty(property)!.SetValue(e.AddPublicUserModule(), true));
            AssertSingle(ret, 6, nameof(RichTextFieldDesign.MentionListField));
            Assert.That(ret[0].Message, Does.Contain("PublicUser"));
        }

        [Test]
        public void ユーザーのモジュール自身は書き込めてよい()
        {
            var ret = Check(e => e.User.CanCreate = e.User.CanUpdate = e.User.CanDelete = true);
            Assert.That(ret, Is.Empty);
        }

        static BooleanFieldDesign LogicalDelete(string column) => new() { Name = SystemFieldNames.LogicalDelete, DbColumn = column };

        [Test]
        public void ユーザーのモジュールが論理削除なら一般向けにも同じ設定が要る()
        {
            var ret = Check(e =>
            {
                e.User.Fields.Add(LogicalDelete("is_deleted"));
                e.AddPublicUserModule();
            });
            AssertSingle(ret, 7, nameof(RichTextFieldDesign.MentionListField));
            Assert.That(ret[0].Message, Does.Contain("PublicUser"));
        }

        [Test]
        public void 論理削除の列が違えば同じ設定ではない()
        {
            var ret = Check(e =>
            {
                e.User.Fields.Add(LogicalDelete("is_deleted"));
                e.AddPublicUserModule().Fields.Add(LogicalDelete("deleted"));
            });
            AssertSingle(ret, 7, nameof(RichTextFieldDesign.MentionListField));
        }

        [Test]
        public void 同じ論理削除の設定があれば指摘なし()
        {
            var ret = Check(e =>
            {
                e.User.Fields.Add(LogicalDelete("is_deleted"));
                e.AddPublicUserModule().Fields.Add(LogicalDelete("IS_DELETED"));
            });
            Assert.That(ret, Is.Empty);
        }

        #endregion

        #region 名前の変更

        static (DesignData, ModuleDesign, RichTextFieldDesign) CreateForRename()
        {
            var setup = new Setup();
            //このフィールドのモジュールにも同じ名前の項目がある (こちらの名前の変更には追従しない)
            setup.Module.Fields.Add(new TextFieldDesign { Name = "Name" });
            setup.Module.Fields.Add(setup.List!);
            setup.Module.Fields.Add(setup.Field);
            return (setup.DesignData, setup.Module, setup.Field);
        }

        [Test]
        public void 一覧の名前の変更に追従する()
        {
            var (designData, module, field) = CreateForRename();
            var result = field.ChangeName(new RenameContext(designData)
            {
                Type = RenameType.Field, ModuleName = module.Name, OwnerModule = module.Name, Source = "Users", Destination = "Members",
            });
            Assert.That(result.RenameNeeded, Is.True);
            result.RenameAction();
            Assert.That(field.MentionListField, Is.EqualTo("Members"));
        }

        [Test]
        public void 項目の名前の変更は一覧が読むモジュールの項目に追従する()
        {
            var (designData, module, field) = CreateForRename();

            var other = field.ChangeName(new RenameContext(designData)
            {
                Type = RenameType.Field, ModuleName = module.Name, OwnerModule = module.Name, Source = "Name", Destination = "Title",
            });
            Assert.That(other.RenameNeeded, Is.False);

            var result = field.ChangeName(new RenameContext(designData)
            {
                Type = RenameType.Field, ModuleName = "AppUser", OwnerModule = module.Name, Source = "Name", Destination = "FullName",
            });
            Assert.That(result.RenameNeeded, Is.True);
            result.RenameAction();
            Assert.That(field.MentionDisplayNameField, Is.EqualTo("FullName"));
            Assert.That(field.MentionDisplayNameSubField, Is.EqualTo("LoginName"));
        }

        #endregion

        #region 通知メール

        static void UseMail(Setup e)
        {
            e.User.Fields.Add(new TextFieldDesign { Name = "Email", DbColumn = "email" });
            e.Module.Fields.Add(new MailFieldDesign { Name = "Notify", Subject = "件名", Body = "本文" });
            e.Field.MentionMailField = "Notify";
            e.Field.MentionMailAddressField = "Email";
        }

        [Test]
        public void 通知メールの正しい形なら指摘なし()
        {
            Assert.That(Check(UseMail), Is.Empty);
        }

        [Test]
        public void 通知メールが空ならアドレスの項目は見ない()
        {
            Assert.That(Check(e => e.Field.MentionMailAddressField = "Nothing"), Is.Empty);
        }

        [Test]
        public void 通知メールはこのモジュールのMailFieldであること()
        {
            //項目が無い
            AssertSingle(Check(e =>
            {
                UseMail(e);
                e.Field.MentionMailField = "Nothing";
            }), 8, nameof(RichTextFieldDesign.MentionMailField));

            //MailField ではない
            AssertSingle(Check(e =>
            {
                UseMail(e);
                e.Module.Fields.Add(new TextFieldDesign { Name = "Title" });
                e.Field.MentionMailField = "Title";
            }), 8, nameof(RichTextFieldDesign.MentionMailField));
        }

        [Test]
        public void 通知メールを使うならアドレスの項目が要る()
        {
            AssertSingle(Check(e =>
            {
                UseMail(e);
                e.Field.MentionMailAddressField = string.Empty;
            }), 9, nameof(RichTextFieldDesign.MentionMailAddressField));
        }

        [Test]
        public void アドレスの項目は一覧が読むモジュールにあること()
        {
            //このフィールドのモジュールにあっても駄目
            AssertSingle(Check(e =>
            {
                UseMail(e);
                e.Module.Fields.Add(new TextFieldDesign { Name = "Address" });
                e.Field.MentionMailAddressField = "Address";
            }), 9, nameof(RichTextFieldDesign.MentionMailAddressField));
        }

        [Test]
        public void 通知メールの文面に使うMailFieldは宛先が空でよい()
        {
            static List<DesignCheckInfo> CheckMail(bool usedAsMentionMail)
            {
                var setup = new Setup();
                UseMail(setup);
                if (!usedAsMentionMail) setup.Field.MentionMailField = string.Empty;
                setup.Module.Fields.Add(setup.List!);
                setup.Module.Fields.Add(setup.Field);
                var mail = setup.Module.Fields.OfType<MailFieldDesign>().Single();
                return mail.CheckDesign(new DesignCheckContext("mod", setup.DesignData, Utilities.CreateDataSource()));
            }

            Assert.That(CheckMail(true), Is.Empty);
            Assert.That(CheckMail(false).Select(e => e.Code), Is.EqualTo(new[] { DesignCheckCode.Create(typeof(MailFieldDesign), 1) }));
        }

        //Extras の外のフィールドのテストダブル。指定した名前の MailField の宛先を自分で入れると宣言する
        class RecipientSupplierFieldDesign() : FieldDesignBase(typeof(RecipientSupplierFieldDesign).FullName!), IMailRecipientSupplierFieldDesign
        {
            public string MailField { get; set; } = string.Empty;

            public bool SuppliesMailRecipient(string mailFieldName) => MailField == mailFieldName;

            public override string GetWebComponentTypeFullName() => string.Empty;
            public override string GetSearchWebComponentTypeFullName() => string.Empty;
            public override string GetSearchControlTypeFullName() => string.Empty;
            public override FieldDataBase? CreateData() => null;
            public override FieldBase CreateField() => throw new NotSupportedException();
        }

        [Test]
        public void 宛先を自分で入れると宣言したフィールドがあればMailFieldは宛先が空でよい()
        {
            //RichTextField でなくても、宣言 (IMailRecipientSupplierFieldDesign) を実装したフィールドなら同じに扱う
            static List<DesignCheckInfo> CheckMail(string suppliedMailField)
            {
                var (designData, module) = Utilities.CreateDesignData();
                var mail = new MailFieldDesign { Name = "Notify", Subject = "件名", Body = "本文" };
                module.Fields.Add(mail);
                module.Fields.Add(new RecipientSupplierFieldDesign { Name = "Supplier", MailField = suppliedMailField });
                return mail.CheckDesign(new DesignCheckContext("mod", designData, Utilities.CreateDataSource()));
            }

            Assert.That(CheckMail("Notify"), Is.Empty);
            //別の MailField の宛先を入れるフィールドでは、免れない
            Assert.That(CheckMail("Other").Select(e => e.Code), Is.EqualTo(new[] { DesignCheckCode.Create(typeof(MailFieldDesign), 1) }));
        }

        [Test]
        public void 通知メールとアドレスの項目の名前の変更に追従する()
        {
            var setup = new Setup();
            UseMail(setup);
            setup.Module.Fields.Add(setup.List!);
            setup.Module.Fields.Add(setup.Field);
            var field = setup.Field;

            var mail = field.ChangeName(new RenameContext(setup.DesignData)
            {
                Type = RenameType.Field, ModuleName = setup.Module.Name, OwnerModule = setup.Module.Name, Source = "Notify", Destination = "MentionMail",
            });
            Assert.That(mail.RenameNeeded, Is.True);
            mail.RenameAction();
            Assert.That(field.MentionMailField, Is.EqualTo("MentionMail"));

            var address = field.ChangeName(new RenameContext(setup.DesignData)
            {
                Type = RenameType.Field, ModuleName = "AppUser", OwnerModule = setup.Module.Name, Source = "Email", Destination = "MailAddress",
            });
            Assert.That(address.RenameNeeded, Is.True);
            address.RenameAction();
            Assert.That(field.MentionMailAddressField, Is.EqualTo("MailAddress"));
        }

        #endregion

        #region メール以外の届け方

        static void UseNotifier(Setup e)
        {
            e.User.Fields.Add(new TextFieldDesign { Name = "TeamsUpn", DbColumn = "teams_upn" });
            e.Field.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = "Teams", AddressField = "TeamsUpn" });
        }

        [Test]
        public void 届け方の正しい形なら指摘なし()
        {
            //通知メールが無くてもよい
            Assert.That(Check(UseNotifier), Is.Empty);
            //通知メールと両方でもよい。届け方が 2 つでもよい
            Assert.That(Check(e =>
            {
                UseMail(e);
                UseNotifier(e);
                e.Field.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = "Slack", AddressField = "LoginName" });
            }), Is.Empty);
        }

        [Test]
        public void 一覧が空なら届け方は見ない()
        {
            var ret = Check(e =>
            {
                e.List = null;
                e.Field.MentionListField = string.Empty;
                e.Field.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = string.Empty, AddressField = "Nothing" });
            });
            Assert.That(ret, Is.Empty);
        }

        [TestCase("")]
        [TestCase(" ")]
        public void 届け方の名前が要る(string name)
        {
            var ret = Check(e =>
            {
                UseNotifier(e);
                e.Field.MentionNotifiers.Items[0].Name = name;
            });
            AssertSingle(ret, 11, nameof(RichTextFieldDesign.MentionNotifiers));
        }

        [Test]
        public void 同じ名前の届け方は1つだけ()
        {
            var ret = Check(e =>
            {
                UseNotifier(e);
                e.Field.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = "Teams", AddressField = "LoginName" });
            });
            AssertSingle(ret, 11, nameof(RichTextFieldDesign.MentionNotifiers));
            Assert.That(ret[0].Message, Does.Contain("Teams"));
        }

        [Test]
        public void 届け方の名前は_前後の空白を除いて使う()
        {
            //前後に空白があっても指摘しない (除いた名前で、ホストの対応表を引く)
            RichTextFieldDesign field = null!;
            var ret = Check(e =>
            {
                UseNotifier(e);
                e.Field.MentionNotifiers.Items[0].Name = " Teams\t";
                field = e.Field;
            });
            Assert.That(ret, Is.Empty);
            Assert.That(field.ActiveMentionNotifiers.Select(e => (e.Name, e.AddressField)), Is.EqualTo(new[] { ("Teams", "TeamsUpn") }));
            Assert.That(field.MentionNotifiers.GetCurrentSettings(), Is.EqualTo("Teams"));
            //デザインの値は書き換えない
            Assert.That(field.MentionNotifiers.Items[0].Name, Is.EqualTo(" Teams\t"));

            //同じ名前かどうかも、除いた名前で比べる (同じ人に 2 回送られるため)
            ret = Check(e =>
            {
                UseNotifier(e);
                e.Field.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = "Teams ", AddressField = "LoginName" });
            });
            AssertSingle(ret, 11, nameof(RichTextFieldDesign.MentionNotifiers));
            Assert.That(ret[0].Message, Does.Contain("'Teams'"));
        }

        [Test]
        public void 届け方には宛先の項目が要る()
        {
            AssertSingle(Check(e =>
            {
                UseNotifier(e);
                e.Field.MentionNotifiers.Items[0].AddressField = string.Empty;
            }), 12, nameof(RichTextFieldDesign.MentionNotifiers));
        }

        [Test]
        public void 届け方の宛先の項目は一覧が読むモジュールにあること()
        {
            //このフィールドのモジュールにあっても駄目
            var ret = Check(e =>
            {
                UseNotifier(e);
                e.Module.Fields.Add(new TextFieldDesign { Name = "Address" });
                e.Field.MentionNotifiers.Items[0].AddressField = "Address";
            });
            AssertSingle(ret, 12, nameof(RichTextFieldDesign.MentionNotifiers));
            Assert.That(ret[0].Message, Does.Contain("Address"));
        }

        [Test]
        public void 届け方の宛先の項目は値を持つフィールドであること()
        {
            AssertSingle(Check(e =>
            {
                UseNotifier(e);
                e.User.Fields.Add(new ListFieldDesign { Name = "Children" });
                e.Field.MentionNotifiers.Items[0].AddressField = "Children";
            }), 10, nameof(RichTextFieldDesign.MentionNotifiers));
        }

        [Test]
        public void 届け方ごとに指摘する()
        {
            //1 つ目は名前が空で宛先の項目が無い。2 つ目は正しい。3 つ目は宛先の項目が空
            var ret = Check(e =>
            {
                UseNotifier(e);
                e.Field.MentionNotifiers.Items.Insert(0, new MentionNotifierSetting { Name = string.Empty, AddressField = "Nothing" });
                e.Field.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = "Slack", AddressField = string.Empty });
            });
            Assert.That(ret.Select(e => e.Code), Is.EqualTo(new[] { Code(11), Code(12), Code(12) }));
        }

        [Test]
        public void 届け方の宛先の項目の名前の変更に追従する()
        {
            var setup = new Setup();
            UseMail(setup);
            UseNotifier(setup);
            setup.Field.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = "Slack", AddressField = "LoginName" });
            setup.Module.Fields.Add(setup.List!);
            setup.Module.Fields.Add(setup.Field);
            var field = setup.Field;

            //このフィールドのモジュールの同じ名前の項目には追従しない
            var other = field.ChangeName(new RenameContext(setup.DesignData)
            {
                Type = RenameType.Field, ModuleName = setup.Module.Name, OwnerModule = setup.Module.Name, Source = "TeamsUpn", Destination = "Upn",
            });
            Assert.That(other.RenameNeeded, Is.False);

            var result = field.ChangeName(new RenameContext(setup.DesignData)
            {
                Type = RenameType.Field, ModuleName = "AppUser", OwnerModule = setup.Module.Name, Source = "TeamsUpn", Destination = "Upn",
            });
            Assert.That(result.RenameNeeded, Is.True);
            result.RenameAction();
            Assert.That(field.MentionNotifiers.Items.Select(e => (e.Name, e.AddressField)), Is.EqualTo(new[] { ("Teams", "Upn"), ("Slack", "LoginName") }));
            Assert.That(field.MentionMailAddressField, Is.EqualTo("Email"));
        }

        [Test]
        public void 届け方の設定の無い古いデザインも読める()
        {
            //MentionNotifiers の無い JSON (0.38 までのデザイン) は、届け方なしになる
            var old = new RichTextFieldDesign { Name = "Body", MentionListField = "Users", MentionMailField = "Notify", MentionMailAddressField = "Email" };
            var json = Codeer.LowCode.Blazor.Json.JsonConverterEx.SerializeObject(old, indented: false);
            var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
            Assert.That(node.Remove(nameof(RichTextFieldDesign.MentionNotifiers)), Is.True);
            var loaded = Codeer.LowCode.Blazor.Json.JsonConverterEx.DeserializeObject<RichTextFieldDesign>(node.ToJsonString())!;
            Assert.That(loaded.MentionNotifiers.Items, Is.Empty);
            Assert.That(loaded.MentionMailField, Is.EqualTo("Notify"));

            //届け方を入れたデザインは、保存して読み直しても同じ
            old.MentionNotifiers.Items.Add(new MentionNotifierSetting { Name = "Teams", AddressField = "TeamsUpn" });
            var reloaded = Codeer.LowCode.Blazor.Json.JsonConverterEx.JsonClone(old)!;
            Assert.That(reloaded.MentionNotifiers.Items.Select(e => (e.Name, e.AddressField)), Is.EqualTo(new[] { ("Teams", "TeamsUpn") }));
            Assert.That(reloaded.MentionNotifiers.GetCurrentSettings(), Is.EqualTo("Teams"));
        }

        #endregion
    }
}
