using System.IO;
// Adapted from UltraExplorer (MIT), Copyright (c) 2026 UltraExplorer contributors.
using static FileFluss.Core.Localization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace FileFluss.WindowsIntegration.Picker.Integration;

public partial class NativeOptionsView : UserControl
{
    internal event Action<bool>? UseWindows;
    public NativeOptionsView() { InitializeComponent(); }

    internal void SetOptions(string application, FileDialogMode mode, ObservableCollection<NativeOptionViewModel> options)
    {
        var name = NativeDialogRules.ApplicationName(application, ReadDescription(application));
        ApplicationLabel.Text = mode switch
        {
            FileDialogMode.Save => L("Saving for {0}",name),
            FileDialogMode.PickFolder => L("Choosing a folder for {0}",name),
            _ => L("Opening for {0}",name)
        };
        OptionsHeading.Text = L("Options from {0}",name);
        ExcludeButton.Content = L("Always use Windows for {0}",name);
        AutomationProperties.SetName(ExcludeButton, L("Always use Windows for {0}",name));
        UseWindowsButton.ToolTip = L("Use the Windows dialog this time");
        ExcludeButton.ToolTip = L("Application exceptions");
        OptionsList.ItemsSource = options;
        options.CollectionChanged += (_, _) => ShowOptions(options.Count);
        ShowOptions(options.Count);
    }

    private void ShowOptions(int count) => OptionsPanel.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private static string? ReadDescription(string application)
    {
        try { return FileVersionInfo.GetVersionInfo(application).FileDescription; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private void UseWindows_Click(object sender, RoutedEventArgs e) => UseWindows?.Invoke(false);
    private void Exclude_Click(object sender, RoutedEventArgs e) => UseWindows?.Invoke(true);
}

public sealed class NativeOptionTemplateSelector : DataTemplateSelector
{
    public override DataTemplate? SelectTemplate(object item, DependencyObject container)
    {
        if (item is not NativeOptionViewModel option || container is not FrameworkElement element) return null;
        var key = option.Kind switch
        {
            NativeOptionKind.CheckBox => "NativeCheck", NativeOptionKind.RadioButton => "NativeRadio",
            NativeOptionKind.ComboBox => "NativeCombo", NativeOptionKind.TextBox => "NativeText",
            NativeOptionKind.Button => "NativeButton", _ => "NativeLabel"
        };
        return element.FindResource(key) as DataTemplate;
    }
}
