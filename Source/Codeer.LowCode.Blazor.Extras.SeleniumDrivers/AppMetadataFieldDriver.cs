using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;

namespace Codeer.LowCode.Blazor.Extras.SeleniumDrivers
{
    public class AppMetadataFieldDriver : ComponentBase
    {
        public ButtonDriver CopyButton => ByCssSelector("button[data-system='app-metadata-copy']").Wait();

        //クリップボードに書けないブラウザでだけ出るダイアログ (ここから写す)
        public TextAreaDriver DialogText => ByCssSelector("textarea[data-system='json-transfer-text']").Wait();
        public ButtonDriver DialogCloseButton => ByCssSelector("[data-system='component-dialog'] .modal-footer button.btn-primary").Wait();
        public AppMetadataFieldDriver(IWebElement element) : base(element) { }
        public static implicit operator AppMetadataFieldDriver(ElementFinder finder) => finder.Find<AppMetadataFieldDriver>();
    }
}
