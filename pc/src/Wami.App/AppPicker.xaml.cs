using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;

namespace Wami.App;

/// <summary>Pick apps/games from a list instead of typing exe names.</summary>
public partial class AppPicker : Window
{
    private readonly IEnumerable<string> _blockedNow;
    private ICollectionView? _view;

    /// <summary>Allow-list entries chosen by the user.</summary>
    public List<string> Picked { get; } = new();

    public AppPicker(string heading, IEnumerable<string> blockedNow)
    {
        InitializeComponent();
        Heading.Text = heading;
        _blockedNow = blockedNow.ToList();
        SourceInitialized += (_, _) => Theme.TitleBar(this);
        Loaded += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        AddButton.IsEnabled = false;
        List<PickItem> items;
        try { items = await Task.Run(() => AppCatalog.Load(_blockedNow)); }
        catch { items = new List<PickItem>(); }
        _view = CollectionViewSource.GetDefaultView(items);
        _view.Filter = Matches;
        AppList.ItemsSource = _view;
        LoadingText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (items.Count == 0) LoadingText.Text = "No apps found - use the Browse buttons below.";
        AddButton.IsEnabled = true;
        SearchBox.Focus();
    }

    private bool Matches(object o)
    {
        var q = SearchBox.Text.Trim();
        if (q.Length == 0 || o is not PickItem p) return true;
        return p.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
            || p.Entry.Contains(q, StringComparison.OrdinalIgnoreCase)
            || p.Source.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _view?.Refresh();
    }

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (AppList.SelectedItem is PickItem) Add_Click(sender, e);
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in AppList.SelectedItems.OfType<PickItem>()) Picked.Add(item.Entry);
        if (Picked.Count == 0)
        {
            MessageBox.Show(this, "Click an app in the list first (Ctrl+click to pick several).", "WAMI");
            return;
        }
        DialogResult = true;
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Pick the app or game (.exe)",
            Filter = "Programs (*.exe)|*.exe",
        };
        if (dlg.ShowDialog(this) != true) return;
        Picked.Add(AllowRules.EntryForExe(dlg.FileName));
        DialogResult = true;
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Pick the game's install folder (everything inside is allowed)" };
        if (dlg.ShowDialog(this) != true) return;

        var entry = AllowRules.EntryForFolder(dlg.FolderName);
        if (entry == null)
        {
            MessageBox.Show(this,
                "That folder is too broad (it holds lots of other apps, or it's part of Windows).\n" +
                "Pick the game's own folder instead, e.g. D:\\Games\\Genshin Impact.", "WAMI");
            return;
        }
        Picked.Add(entry);
        DialogResult = true;
    }
}
