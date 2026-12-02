using System.Text.RegularExpressions;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Curtain.App.Controls;

// Large figures keep their digits prominent and set unit words such as %, 亿 or days in a smaller, quieter run.
internal static partial class FigureText
{
    [GeneratedRegex(@"[\d.,:—]+|[^\d.,:—]+")]
    private static partial Regex Parts();

    internal static void Set(TextBlock block, string text, double unitSize, Brush unitBrush)
    {
        block.Inlines.Clear();
        foreach (Match part in Parts().Matches(text))
        {
            var run = new Run { Text = part.Value };
            if (!char.IsDigit(part.Value[0]) && part.Value[0] != '—')
            {
                run.FontSize = unitSize;
                run.Foreground = unitBrush;
            }
            block.Inlines.Add(run);
        }
        AutomationProperties.SetName(block, text);
    }
}
