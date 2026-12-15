using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designer.Controls;
using Codeer.LowCode.Blazor.Extras.Designer.ViewModels;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository;
using Codeer.LowCode.Blazor.Repository.Design;
using Codeer.LowCode.Blazor.Repository.Match;

namespace Codeer.LowCode.Blazor.Extras.Test.DesignerControls
{
    /// <summary>
    /// デザイナの、RichTextField のメンションの届け方 (メール以外) を編集する画面。
    /// 画面そのもの (XAML) は読み込めることだけを確かめ、動きは ViewModel で確かめる。
    /// </summary>
    public class MentionNotifiersPropertyControlTest
    {
        static (DesignData DesignData, ModuleDesign Module, RichTextFieldDesign Field) CreateDesign()
        {
            var designData = new DesignData();
            var user = new ModuleDesign { Name = "AppUser" };
            user.Fields.Add(new IdFieldDesign { Name = "Id" });
            user.Fields.Add(new TextFieldDesign { Name = "Name" });
            user.Fields.Add(new TextFieldDesign { Name = "TeamsUpn" });
            user.Fields.Add(new ListFieldDesign { Name = "Children" });
            designData.AddModule(user);

            var module = new ModuleDesign { Name = "Memo" };
            module.Fields.Add(new ListFieldDesign { Name = "Users", SearchCondition = new SearchCondition { ModuleName = "AppUser" } });
            var field = new RichTextFieldDesign { Name = "Body", MentionListField = "Users" };
            module.Fields.Add(field);
            designData.AddModule(module);
            return (designData, module, field);
        }

        [Test]
        public void 宛先の項目の候補は_一覧が読むモジュールの値を持つフィールド()
        {
            var (designData, module, field) = CreateDesign();
            Assert.That(MentionNotifiersViewModel.BuildAddressFieldCandidates(designData, module, field), Is.EqualTo(new[] { "Id", "Name", "TeamsUpn" }));

            //一覧が決まっていなければ候補は無い (手入力はできる)
            field.MentionListField = string.Empty;
            Assert.That(MentionNotifiersViewModel.BuildAddressFieldCandidates(designData, module, field), Is.Empty);
            field.MentionListField = "Body";
            Assert.That(MentionNotifiersViewModel.BuildAddressFieldCandidates(designData, module, field), Is.Empty);
        }

        [Test]
        public void 足した届け方と消した届け方は_設定の値に入る()
        {
            var (designData, module, field) = CreateDesign();
            var value = new MentionNotifiers { Items = { new MentionNotifierSetting { Name = "Teams", AddressField = "TeamsUpn" } } };
            var viewModel = new MentionNotifiersViewModel(value, new CustomPropertyItemInfo(designData, module, field));
            Assert.That(viewModel.Items.Select(e => (e.Name, e.AddressField)), Is.EqualTo(new[] { ("Teams", "TeamsUpn") }));
            Assert.That(viewModel.AddressFieldCandidates, Does.Contain("TeamsUpn"));

            viewModel.Add();
            viewModel.Items[1].Name = "Slack";
            viewModel.Items[1].AddressField = "Name";
            Assert.That(value.Items.Select(e => (e.Name, e.AddressField)), Is.EqualTo(new[] { ("Teams", "TeamsUpn"), ("Slack", "Name") }));

            viewModel.Remove(viewModel.Items[0]);
            Assert.That(value.Items.Select(e => e.Name), Is.EqualTo(new[] { "Slack" }));
            Assert.That(value.GetCurrentSettings(), Is.EqualTo("Slack"));
        }

        [Test]
        public void 名前の前後の空白は_OKのときに除く()
        {
            var (designData, module, field) = CreateDesign();
            var value = new MentionNotifiers { Items = { new MentionNotifierSetting { Name = "Teams", AddressField = "TeamsUpn" } } };
            var viewModel = new MentionNotifiersViewModel(value, new CustomPropertyItemInfo(designData, module, field));

            //入力の途中では除かない (途中に空白のある名前を打てる)
            viewModel.Items[0].Name = "My ";
            Assert.That(value.Items[0].Name, Is.EqualTo("My "));
            viewModel.Items[0].Name = " My Teams  ";
            viewModel.Add();
            viewModel.Items[1].Name = "  ";

            var changed = new List<string?>();
            viewModel.Items[0].PropertyChanged += (_, e) => changed.Add(e.PropertyName);
            viewModel.TrimNames();
            Assert.That(value.Items.Select(e => e.Name), Is.EqualTo(new[] { "My Teams", "" }));
            Assert.That(changed, Is.EqualTo(new[] { nameof(MentionNotifierViewModel.Name) }));
        }

        [Test, Apartment(ApartmentState.STA)]
        public void 画面を読み込めて_OKとCancelで結果を返す()
        {
            var (designData, module, field) = CreateDesign();
            var value = new MentionNotifiers { Items = { new MentionNotifierSetting { Name = "Teams", AddressField = "TeamsUpn" } } };
            var control = new MentionNotifiersPropertyControl();
            bool? result = null;
            control.Initialize(new CustomPropertyItemInfo(designData, module, field), value, e => result = e);

            Assert.That(control.Value, Is.SameAs(value));
            Assert.That(((MentionNotifiersViewModel)control.DataContext).Items.Single().Name, Is.EqualTo("Teams"));
            //画面を並べて、項目のテンプレートまで作らせる (XAML の束縛の書き間違いは、ここで例外になるものがある)
            control.Measure(new System.Windows.Size(600, 400));
            control.Arrange(new System.Windows.Rect(0, 0, 600, 400));
            control.UpdateLayout();

            //値が無いときは、空の設定で開く
            var empty = new MentionNotifiersPropertyControl();
            empty.Initialize(new CustomPropertyItemInfo(designData, module, field), null, _ => { });
            Assert.That(((MentionNotifiers)empty.Value!).Items, Is.Empty);
            Assert.That(result, Is.Null);
        }
    }
}
