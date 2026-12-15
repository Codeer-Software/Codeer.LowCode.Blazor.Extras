using System.Windows;
using System.Windows.Controls;
using Codeer.LowCode.Blazor.Extras.Designer.ViewModels;
using Codeer.LowCode.Blazor.Extras.Designs;
using Codeer.LowCode.Blazor.Repository.Design;

namespace Codeer.LowCode.Blazor.Extras.Designer.Controls
{
    /// <summary>RichTextField のメンションの届け方 (メール以外) を編集する画面。届け方ごとに、ホストの対応表での名前と、宛先の項目を入れる。</summary>
    public partial class MentionNotifiersPropertyControl : UserControl,
        ICustomPropertyControl
    {
        private MentionNotifiers _value = new();
        private Action<bool> _completion = _ => { };
        private MentionNotifiersViewModel _dataContext = null!;

        public object? Value => _value;

        public MentionNotifiersPropertyControl()
        {
            InitializeComponent();
        }

        public void Initialize(CustomPropertyItemInfo propertyItemInfo, object? value,
            Action<bool> completion)
        {
            _value = (value as MentionNotifiers) ?? new();
            _value.Items ??= [];
            _completion = completion;
            DataContext = _dataContext = new MentionNotifiersViewModel(_value, propertyItemInfo);
        }

        private void OkClick(object sender, RoutedEventArgs e)
        {
            _dataContext.TrimNames();
            _completion!(true);
        }

        private void CancelClick(object sender, RoutedEventArgs e)
            => _completion!(false);

        private void DeleteItem(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: MentionNotifierViewModel item })
            {
                _dataContext.Remove(item);
            }
        }

        private void AddItem(object sender, RoutedEventArgs e)
            => _dataContext.Add();
    }
}
