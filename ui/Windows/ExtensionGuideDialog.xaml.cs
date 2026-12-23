using System.IO;
using System.Windows;
using IDMLite.Services;

namespace IDMLite.Windows;

public partial class ExtensionGuideDialog : Window
{
    private readonly bool tr = LocalizationManager.Instance.CurrentLanguage == "tr";
    private static readonly string[] Pages = ["chrome://extensions", "edge://extensions", "brave://extensions", "opera://extensions", "browser://extensions", "about:debugging#/runtime/this-firefox"];

    public ExtensionGuideDialog()
    {
        InitializeComponent();
        Title = Heading.Text = tr ? "Tarayıcı eklentisi nasıl kurulur?" : "How to install the browser extension";
        Intro.Text = tr ? "Tarayıcınızı seçin. Eklenti zaten kuruluysa Tamam’a basarak devam edebilirsiniz."
            : "Choose your browser. If you already installed the extension, select OK to continue.";
        First.Text = tr ? "1. Bu adresi tarayıcınızın adres çubuğunda açın." : "1. Open this address in your browser.";
        Accept.Content = tr ? "Tamam" : "OK";
        Browser.SelectedIndex = 0;
    }

    private void BrowserChanged(object sender, RoutedEventArgs e)
    {
        if (Browser.SelectedIndex < 0) return;
        Address.Text = Pages[Browser.SelectedIndex];
        bool firefox = Browser.SelectedIndex == Pages.Length - 1;
        Folder.Text = Path.Combine(AppContext.BaseDirectory, firefox ? @"extension_firefox\manifest.json" : "extension");
        Second.Text = firefox
            ? (tr ? "2. Geçici Eklenti Yükle’ye basın ve bu dosyayı seçin." : "2. Select Load Temporary Add-on and choose this file.")
            : (tr ? "2. Geliştirici modunu açın. Paketlenmemiş öğe yükle’ye basın ve bu klasörü seçin."
                  : "2. Enable Developer mode, select Load unpacked and choose this folder.");
        Last.Text = firefox
            ? (tr ? "3. Firefox yeniden başlatıldığında geçici eklentiyi tekrar yükleyin." : "3. Reload this temporary add-on after restarting Firefox.")
            : (tr ? "3. IDMLite eklentisini açın ve bağlantı durumunu kontrol edin." : "3. Open the IDMLite extension and check its connection status.");
    }

    private void Confirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
