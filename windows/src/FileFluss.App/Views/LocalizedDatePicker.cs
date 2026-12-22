// FileFluss Windows fork — GPL-3.0-or-later.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using static FileFluss.Core.Localization;

namespace FileFluss.App.Views;

/// <summary>Use the supported WPF DatePicker and its named watermark part. The application
/// language can differ from the Windows language; do not replace date entry with plain text.</summary>
internal sealed class LocalizedDatePicker : DatePicker
{
    public LocalizedDatePicker()
    {
        Language=XmlLanguage.GetLanguage(Culture.IetfLanguageTag);
        SelectedDateFormat=DatePickerFormat.Short;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if(GetTemplateChild("PART_TextBox") is not DatePickerTextBox box)return;
        box.ApplyTemplate();
        if(box.Template?.FindName("PART_Watermark",box) is not ContentControl watermark)return;
        // DatePicker itself resets the watermark Content on clearing a date.
        // Localize its presentation, keeping the stock control's visibility/validation.
        var text=new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextProperty,L("Select a date"));
        text.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
        watermark.ContentTemplate=new DataTemplate{VisualTree=text};
        System.Windows.Automation.AutomationProperties.SetName(watermark,L("Select a date"));
    }
}
