using System;
using System.Windows.Controls;
using System.Windows.Input;
using ScreenCurtain.Services;

namespace ScreenCurtain.Views.Pages;

/// <summary>The "Auto Rules" page of the dashboard. All logic is in AutoRulesPageViewModel.</summary>
public partial class AutoRulesPage : UserControl
{
    public AutoRulesPage()
    {
        InitializeComponent();
    }

    /// <summary>
    /// A changed rule text is applied when the box loses focus; this makes the Enter key
    /// apply it too, so the user does not have to click somewhere else first.
    /// </summary>
    private void PatternBox_KeyDown(object sender, KeyEventArgs e)
    {
        try
        {
            if (e.Key == Key.Enter && sender is TextBox box)
            {
                box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                e.Handled = true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Auto Rules page: could not apply the changed rule text.", ex);
        }
    }
}
