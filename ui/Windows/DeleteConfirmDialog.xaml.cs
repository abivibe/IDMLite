using System.Windows;
using IDMLite.Services;

namespace IDMLite.Windows;

public partial class DeleteConfirmDialog : Window
{
    public bool DeleteFromDisk => ChkDeleteFromDisk.IsChecked == true;

    public DeleteConfirmDialog(int itemCount, string? singleFileName, bool defaultDeleteFromDisk)
    {
        InitializeComponent();

        var loc = LocalizationManager.Instance;
        bool tr = loc.CurrentLanguage.Equals("tr", StringComparison.OrdinalIgnoreCase);

        TxtTitle.Text = loc.Get("Str_DeleteConfirmTitle", tr ? "İndirmeyi Kaldır" : "Remove Download");
        Title = TxtTitle.Text;

        if (itemCount == 1 && !string.IsNullOrWhiteSpace(singleFileName))
        {
            TxtMessage.Text = tr
                ? $"'{singleFileName}' indirmesini listeden kaldırmak istiyor musunuz?"
                : $"Do you want to remove '{singleFileName}' from the list?";
            TxtDeleteFromDisk.Text = loc.Get("Str_DeleteAlsoFromDiskSingle",
                tr ? "Dosyayı olduğu yerden (diskten) de kalıcı olarak sil" : "Also permanently delete the file from disk");
        }
        else
        {
            TxtMessage.Text = tr
                ? $"Seçili {itemCount} indirmeyi listeden kaldırmak istiyor musunuz?"
                : $"Do you want to remove {itemCount} selected downloads from the list?";
            TxtDeleteFromDisk.Text = loc.Get("Str_DeleteAlsoFromDiskMulti",
                tr ? "Seçili dosyaları olduğu yerden (diskten) de kalıcı olarak sil" : "Also permanently delete selected files from disk");
        }

        ChkDeleteFromDisk.IsChecked = defaultDeleteFromDisk;
        BtnConfirm.Content = loc.Get("Str_Delete", tr ? "Sil" : "Delete");
        BtnCancel.Content = loc.Get("Str_Cancel", tr ? "İptal" : "Cancel");
    }

    private void BtnConfirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
