using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Codeer.LowCode.Blazor.DesignLogic;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Designer.ViewModels
{
    /// <summary>RichTextField のメンションの届け方 (メール以外) の一覧の編集。</summary>
    public class MentionNotifiersViewModel
    {
        private readonly MentionNotifiers _value;

        public MentionNotifiersViewModel(MentionNotifiers value, CustomPropertyItemInfo? propertyItemInfo)
        {
            _value = value;
            AddressFieldCandidates = propertyItemInfo == null
                ? []
                : BuildAddressFieldCandidates(propertyItemInfo.DesignData, propertyItemInfo.ModuleDesign, propertyItemInfo.FieldDesign);
            foreach (var item in value.Items)
            {
                Items.Add(new MentionNotifierViewModel(item));
            }
        }

        public ObservableCollection<MentionNotifierViewModel> Items { get; } = [];

        //宛先の項目の候補 (メンションの候補の一覧が読むモジュールの、値を持つフィールド)。一覧が決まっていなければ空 (手入力はできる)
        public List<string> AddressFieldCandidates { get; }

        public void Add()
        {
            var model = new MentionNotifierSetting();
            _value.Items.Add(model);
            Items.Add(new MentionNotifierViewModel(model));
        }

        public void Remove(MentionNotifierViewModel item)
        {
            if (!Items.Remove(item)) return;
            _value.Items.Remove(item.Model);
        }

        //OK のときに呼ぶ。名前の前後の空白を除く (末尾の空白は画面で見えず、ホストの対応表の名前と合わなく見えるため)。
        //入力の途中では除かない (途中に空白のある名前を打てなくなる)
        public void TrimNames()
        {
            foreach (var item in Items)
            {
                item.Name = item.Name.Trim();
            }
        }

        internal static List<string> BuildAddressFieldCandidates(DesignData designData, ModuleDesign module, FieldDesignBase field)
        {
            if (field is not RichTextFieldDesign richText) return [];
            if (module.Fields.FirstOrDefault(e => e.Name == richText.MentionListField) is not ListFieldDesign list) return [];
            var listModule = designData.Modules.Find(list.SearchCondition.ModuleName);
            if (listModule == null) return [];
            return listModule.Fields.OfType<ValueFieldDesignBase>().Select(e => e.Name).ToList();
        }
    }

    public class MentionNotifierViewModel(MentionNotifierSetting model) : INotifyPropertyChanged
    {
        public MentionNotifierSetting Model { get; } = model;

        public string Name
        {
            get => Model.Name;
            set { if (value == Model.Name) return; Model.Name = value ?? string.Empty; OnPropertyChanged(); }
        }

        public string AddressField
        {
            get => Model.AddressField;
            set { if (value == Model.AddressField) return; Model.AddressField = value ?? string.Empty; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
