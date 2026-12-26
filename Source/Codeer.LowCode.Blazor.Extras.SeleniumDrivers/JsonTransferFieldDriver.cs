using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;

namespace Codeer.LowCode.Blazor.Extras.SeleniumDrivers
{
    public class JsonTransferFieldDriver : ComponentBase
    {
        public ButtonDriver CopyButton => ByCssSelector("button[data-system='json-transfer-copy']").Wait();
        public ButtonDriver PasteButton => ByCssSelector("button[data-system='json-transfer-paste']").Wait();
        public ButtonDriver SchemaButton => ByCssSelector("button[data-system='json-transfer-schema']").Wait();

        //ダイアログ (貼り付け: いつも出る。今の JSON が全部選ばれた状態で入っている。ここに貼って最初のボタン / コピー: クリップボードに書けないブラウザでだけ出る。ここから写す)
        public TextAreaDriver DialogText => ByCssSelector("textarea[data-system='json-transfer-text']").Wait();
        public ButtonDriver DialogOkButton => ByCssSelector("[data-system='component-dialog'] .modal-footer button.btn-primary").Wait();
        public ButtonDriver DialogCancelButton => ByCssSelector("[data-system='component-dialog'] .modal-footer button.btn-secondary").Wait();
        public JsonTransferFieldDriver(IWebElement element) : base(element) { }
        public static implicit operator JsonTransferFieldDriver(ElementFinder finder) => finder.Find<JsonTransferFieldDriver>();
    }
}
