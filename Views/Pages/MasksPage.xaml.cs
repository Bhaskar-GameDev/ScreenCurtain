using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScreenCurtain.Services;
using ScreenCurtain.ViewModels.Pages;

namespace ScreenCurtain.Views.Pages;

/// <summary>
/// The "Masks" page of the dashboard. The logic is in MasksPageViewModel; this file only does
/// what needs a window: hiding the dashboard for the screenshot, the file picker and the
/// "are you sure?" question.
/// </summary>
public partial class MasksPage : UserControl
{
    /// <summary>How long the dashboard stays hidden before the screenshot is taken (Windows fades windows out).</summary>
    private const int HideDelayMilliseconds = 350;

    private bool _capturing;

    public MasksPage()
    {
        InitializeComponent();
    }

    private MasksPageViewModel? ViewModel => DataContext as MasksPageViewModel;

    /// <summary>
    /// Takes a new screenshot. The dashboard itself would be in the picture, so it is hidden
    /// for a moment and shown again afterwards (also when something goes wrong).
    /// </summary>
    private async void RetakeScreenshot_Click(object sender, RoutedEventArgs e)
    {
        MasksPageViewModel? viewModel = ViewModel;
        if (_capturing || viewModel is null)
        {
            return;
        }

        _capturing = true;
        Window? window = null;
        bool hidden = false;

        try
        {
            window = Window.GetWindow(this);
            if (window is not null && window.IsVisible)
            {
                window.Hide();
                hidden = true;
            }

            await Task.Delay(HideDelayMilliseconds);
            viewModel.TakeScreenshot();
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: retaking the screenshot failed.", ex);
        }
        finally
        {
            _capturing = false;

            if (hidden && window is not null)
            {
                try
                {
                    window.Show();
                    window.Activate();
                }
                catch (Exception ex)
                {
                    Log.Error("Masks page: could not show the dashboard again after the screenshot.", ex);
                }
            }
        }
    }

    /// <summary>Lets the user pick the picture of the selected mask.</summary>
    private void ChooseMaskImage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            MaskItemViewModel? mask = ViewModel?.SelectedMask;
            if (mask is null)
            {
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = "Choose a picture for this mask",
                Filter = "Pictures (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|All files (*.*)|*.*",
                CheckFileExists = true
            };

            Window? owner = Window.GetWindow(this);
            bool? chosen = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (chosen == true && !string.IsNullOrWhiteSpace(dialog.FileName))
            {
                mask.ImagePath = dialog.FileName;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not choose the mask picture.", ex);
        }
    }

    private void RemoveAllMasks_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            MasksPageViewModel? viewModel = ViewModel;
            if (viewModel is null || !viewModel.HasMasks)
            {
                return;
            }

            const string question = "Remove all masks on this monitor?";
            Window? owner = Window.GetWindow(this);
            MessageBoxResult answer = owner is null
                ? MessageBox.Show(question, "ScreenCurtain", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                : MessageBox.Show(owner, question, "ScreenCurtain", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);

            if (answer == MessageBoxResult.Yes)
            {
                viewModel.RemoveAllOnSelectedMonitor();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Masks page: could not remove the masks.", ex);
        }
    }
}
