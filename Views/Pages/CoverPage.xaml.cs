using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels.Pages;

namespace ScreenCurtain.Views.Pages;

/// <summary>
/// The Cover page of the dashboard. Everything it shows comes from its view model
/// (CoverPageViewModel); this file only opens the "choose pictures" dialog.
/// </summary>
public partial class CoverPage : UserControl
{
    public CoverPage()
    {
        InitializeComponent();
    }

    private void OnAddImagesClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (DataContext is not CoverPageViewModel viewModel)
            {
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = "Choose cover images",
                Filter = "Pictures (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };

            // Showing the dialog on top of the dashboard keeps it from hiding behind other windows.
            Window? owner = Window.GetWindow(this);
            bool? picked = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);

            if (picked == true)
            {
                viewModel.AddImages(dialog.FileNames);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not open the image dialog.", ex);
        }
    }
}
