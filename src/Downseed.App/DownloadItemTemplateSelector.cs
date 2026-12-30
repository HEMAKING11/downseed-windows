using Downseed.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Downseed.App;

/// <summary>
/// One list, two kinds of item: a group's header, then that group's rows. The header is an item at its own height, so it
/// scrolls out of view with its rows - there is no sticky layer above the list for a scrolling row to be drawn over, which
/// is what the frames of 2026-12-18 kept showing as a sliver of letters under the header.
/// </summary>
internal sealed class DownloadItemTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Header { get; set; }
    public DataTemplate? Row { get; set; }

    /// <summary>Direction B's row: the table line. Chosen instead of <see cref="Row"/> when <see cref="Table"/> is set.</summary>
    public DataTemplate? RowB { get; set; }

    /// <summary>
    /// Direction B's group header: the same columns as its rows. Chosen instead of <see cref="Header"/> when
    /// <see cref="Table"/> is set, so A keeps the header it was photographed with and B gets the table's own.
    /// </summary>
    public DataTemplate? HeaderB { get; set; }

    /// <summary>True when the queue is drawn as a table with a column header above it (direction B).</summary>
    public bool Table { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item)
        => item is GroupHeaderVm
            ? Table ? HeaderB ?? Header : Header
            : Table ? RowB ?? Row : Row;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
