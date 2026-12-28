using OpenQA.Selenium;
using Selenium.StandardControls;
using Selenium.StandardControls.PageObjectUtility;

namespace Codeer.LowCode.Blazor.Extras.SeleniumDrivers
{
    public class AppMetadataFieldDriver : ComponentBase
    {
        public ButtonDriver DownloadButton => ByCssSelector("button[data-system='app-metadata-download']").Wait();
        public AppMetadataFieldDriver(IWebElement element) : base(element) { }
        public static implicit operator AppMetadataFieldDriver(ElementFinder finder) => finder.Find<AppMetadataFieldDriver>();
    }
}
