using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using Demo.ViewModels;
using Demo.Views.Workflow;
using Easel;
using Easel.Controls;
using Easel.Visuals.Controls;
using VeloxDev.WorkflowSystem;

namespace Demo.Views.Workbench;

/// <summary>
/// The sidebar's explorer page: the file/undo actions, the minimap switch and the element lists. The host owns
/// the workflow session; this view only raises intent.
/// </summary>
public sealed partial class ExplorerView : WorkbenchViewBase
{
    private NodeToolboxViewModel? _toolbox;

    /// <summary>Creates the page from XAML.</summary>
    public ExplorerView()
    {
        InitializeComponent();
        Elements.SelectedElementChanged += (_, entry) => SelectedElementChanged?.Invoke(this, entry);
    }

    /// <summary>Raised for the save action.</summary>
    public event EventHandler? SaveRequested;

    /// <summary>Raised for the load action.</summary>
    public event EventHandler? LoadRequested;

    /// <summary>Raised for the undo action.</summary>
    public event EventHandler? UndoRequested;

    /// <summary>Raised for the redo action.</summary>
    public event EventHandler? RedoRequested;

    /// <summary>Raised for the reload action.</summary>
    public event EventHandler? ReloadRequested;

    /// <summary>Raised with the requested minimap visibility.</summary>
    public event EventHandler<bool>? MinimapVisibilityRequested;

    /// <summary>Raised when an element row is picked.</summary>
    public event EventHandler<WorkflowElementEntry?>? SelectedElementChanged;

    /// <summary>Binds the element lists and the node tool tree to a tree.</summary>
    public void SetTree(ITreeComponent? tree)
    {
        Elements.SetTree(tree);

        if (_toolbox is not null) _toolbox.PropertyChanged -= OnToolboxPropertyChanged;
        _toolbox = (tree as TreeViewModel)?.Toolbox;
        if (_toolbox is not null)
        {
            _toolbox.PropertyChanged += OnToolboxPropertyChanged;
            ToolboxStatus.Text = _toolbox.StatusText;
        }
        else
        {
            ToolboxStatus.Text = string.Empty;
        }

        BuildToolboxRows();
    }

    private void OnToolboxPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NodeToolboxViewModel.StatusText))
        {
            ToolboxStatus.Text = _toolbox?.StatusText ?? string.Empty;
        }
    }

    private void BuildToolboxRows()
    {
        ToolboxStack.Children.Clear();
        if (_toolbox is null) return;

        foreach (var group in _toolbox.Groups)
        {
            var header = new TextBlock
            {
                Text = $"{group.Title} · {group.CountText}",
                Font = CardTheme.Font(10f, FontStyle.Bold),
                Foreground = WorkbenchPalette.TextSecondary,
                Margin = new Thickness(6, 4, 6, 2),
            };
            ToolboxStack.Add(header);

            foreach (var item in group.Items)
            {
                ToolboxStack.Add(CreateToolRow(item));
            }
        }
    }

    private Border CreateToolRow(NodeToolItem item)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Star });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var accent = new Border
        {
            Background = new SolidColorBrush(CardTheme.FromHex(item.Accent)),
            CornerRadius = 2,
            Margin = new Thickness(0, 8, 0, 8),
        };
        Grid.SetColumn(accent, 0);

        var texts = new StackPanel
        {
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = Easel.Controls.VerticalAlignment.Center,
        };
        texts.Add(new TextBlock
        {
            Text = item.Title,
            Font = CardTheme.Font(11.5f),
            Foreground = WorkbenchPalette.TextPrimary,
        });
        texts.Add(new TextBlock
        {
            Text = item.Description,
            Font = CardTheme.Font(9.5f),
            Foreground = WorkbenchPalette.TextTertiary,
        });
        Grid.SetColumn(texts, 1);

        var size = new TextBlock
        {
            Text = item.SizeText,
            Font = CardTheme.Font(8.5f),
            Foreground = WorkbenchPalette.TextTertiary,
            VerticalAlignment = Easel.Controls.VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        Grid.SetColumn(size, 2);

        grid.Add(accent);
        grid.Add(texts);
        grid.Add(size);

        var row = new Border
        {
            Height = 38,
            Background = new SolidColorBrush(Color.Transparent),
            Padding = new Thickness(6, 0, 4, 0),
            CornerRadius = 4,
            Cursor = Cursors.Hand,
            IsHitTestVisible = true,
            Child = grid,
        };

        row.PointerEntered += (_, _) => row.Background = new SolidColorBrush(WorkbenchPalette.Hover);
        row.PointerExited += (_, _) => row.Background = new SolidColorBrush(Color.Transparent);
        row.PointerPressed += (_, args) =>
        {
            if (args.Button != MouseButtons.Left) return;
            item.IsSelected = true;
            args.Handled = true;
        };

        return row;
    }

    /// <summary>Highlights the tree's selected element.</summary>
    public void SetSelectedElement(WorkflowElementEntry? entry) => Elements.SetSelectedElement(entry);

    /// <summary>Mirrors the surface's minimap state into the switch.</summary>
    public void SetMinimapState(bool visible)
    {
        MinimapToggle.Text = visible ? "开" : "关";
        MinimapToggle.Foreground = visible ? WorkbenchPalette.Success : WorkbenchPalette.TextDisabled;
    }

    private void OnSave(object? sender, EventArgs e) => SaveRequested?.Invoke(this, e);

    private void OnLoad(object? sender, EventArgs e) => LoadRequested?.Invoke(this, e);

    private void OnUndo(object? sender, EventArgs e) => UndoRequested?.Invoke(this, e);

    private void OnRedo(object? sender, EventArgs e) => RedoRequested?.Invoke(this, e);

    private void OnReload(object? sender, EventArgs e) => ReloadRequested?.Invoke(this, e);

    private void OnMinimapToggle(object? sender, EventArgs e)
    {
        var visible = MinimapToggle.Text != "开";
        SetMinimapState(visible);
        MinimapVisibilityRequested?.Invoke(this, visible);
    }
}
