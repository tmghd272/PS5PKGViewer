using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PS5PKGReader
{

#pragma warning disable CS0618 // Type or member is obsolete

    public partial class MainWindow : Window
    {
        private readonly Dictionary<TabStripItem, PkgView> Views = [];
        private PkgView? Current;

        public MainWindow() : this([]) { }

        public MainWindow(string[] files)
        {
            InitializeComponent();
            Tabs.SelectionChanged += Tabs_SelectionChanged;

            // Drop .pkg files onto the window to open them
            DragDrop.SetAllowDrop(this, true);
            AddHandler(DragDrop.DragOverEvent, OnPKGDragOver);
            AddHandler(DragDrop.DropEvent, OnPKGDrop);
            AddHandler(KeyDownEvent, OnShortcut, RoutingStrategies.Tunnel);

            NewTab();
            OpenFiles(files.Where(File.Exists).Select(Path.GetFullPath));
        }

        public void NewTab()
        {
            var View = new PkgView();
            // the menu belongs to the view but is shown above the tab strip
            ((DockPanel)View.Content!).Children.Remove(View.MainMenu);

            var Header = new TextBlock { MaxWidth = 220, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var Close = new Button { Content = "\u2715", FontSize = 11, Padding = new Avalonia.Thickness(5, 1), Background = Avalonia.Media.Brushes.Transparent };
            var Panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { Header, Close } };
            var Tab = new TabStripItem { Content = Panel, FontSize = 14 };

            Close.Click += (s, e) => CloseTab(View);
            Tab.PointerPressed += (s, e) =>
            {
                if (e.GetCurrentPoint(Tab).Properties.IsMiddleButtonPressed)
                {
                    CloseTab(View);
                    e.Handled = true;
                }
            };
            var CloseItem = new MenuItem { Header = "Close tab", InputGesture = new KeyGesture(Key.W, KeyModifiers.Control) };
            var CloseOthersItem = new MenuItem { Header = "Close other tabs" };
            var CloseRightItem = new MenuItem { Header = "Close tabs to the right" };
            CloseItem.Click += (s, e) => CloseTab(View);
            CloseOthersItem.Click += (s, e) => CloseTabs(Tab, Tabs.Items.Cast<TabStripItem>().Where(t => t != Tab));
            CloseRightItem.Click += (s, e) => CloseTabs(Tab, Tabs.Items.Cast<TabStripItem>().Skip(Tabs.Items.IndexOf(Tab) + 1));

            var TabMenu = new ContextMenu();
            TabMenu.Items.Add(CloseItem);
            TabMenu.Items.Add(CloseOthersItem);
            TabMenu.Items.Add(CloseRightItem);
            TabMenu.Opening += (s, e) =>
            {
                CloseOthersItem.IsEnabled = Tabs.Items.Count > 1;
                CloseRightItem.IsEnabled = Tabs.Items.IndexOf(Tab) < Tabs.Items.Count - 1;
            };
            Tab.ContextMenu = TabMenu;

            View.HeaderChanged += v =>
            {
                Header.Text = v.TabTitle;
                ToolTip.SetTip(Tab, v.FilePath.Length > 0 ? v.FilePath : null);
                UpdateTabBar();
            };
            Header.Text = View.TabTitle;

            Views[Tab] = View;
            Tabs.Items.Add(Tab);
            Tabs.SelectedItem = Tab;
            UpdateTabBar();
        }

        public void CloseTab(PkgView view)
        {
            var Tab = Views.First(p => p.Value == view).Key;
            int Index = Tabs.Items.IndexOf(Tab);
            bool WasSelected = Tabs.SelectedItem == Tab;

            view.Shutdown();
            Views.Remove(Tab);

            if (Views.Count == 0)
            {
                Tabs.Items.Remove(Tab);
                Current = null;
                NewTab();
                return;
            }

            if (WasSelected)
                Tabs.SelectedIndex = Index + 1 < Tabs.Items.Count ? Index + 1 : Index - 1;
            Tabs.Items.Remove(Tab);
            UpdateTabBar();
        }

        private void CloseTabs(TabStripItem keep, IEnumerable<TabStripItem> tabs)
        {
            var Closing = tabs.Select(t => Views[t]).ToList();

            // stay on the right-clicked tab if the open one is about to close
            if (Current != null && Closing.Contains(Current))
                Tabs.SelectedItem = keep;

            foreach (var View in Closing)
                CloseTab(View);
        }

        // a single blank tab needs no tab row
        private void UpdateTabBar() => TabBar.IsVisible = Views.Count > 1 || Views.Values.Any(v => v.FilePath.Length > 0);

        /// <summary>Opens each file in its own tab. A file that is already open is just selected.</summary>
        public void OpenFiles(IEnumerable<string> paths)
        {
            foreach (var FilePath in paths)
            {
                var Open = Views.FirstOrDefault(p => string.Equals(p.Value.FilePath, FilePath, PathComparison));
                if (Open.Key != null)
                {
                    Tabs.SelectedItem = Open.Key;
                    continue;
                }

                if (Current == null || Current.FilePath.Length > 0)
                    NewTab();
                Current!.LoadPKGFile(FilePath);
            }
        }

        private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private void Tabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (Tabs.SelectedItem is not TabStripItem Tab || !Views.TryGetValue(Tab, out var View) || View == Current)
                return;

            Current?.Deactivate();
            Current = View;
            MenuHost.Content = View.MainMenu;
            ViewHost.Content = View;
            View.RefreshRecentFiles();
            Tab.BringIntoView();
        }

        private void NewTabButton_Click(object? sender, RoutedEventArgs e) => NewTab();

        private void OnShortcut(object? sender, KeyEventArgs e)
        {
            var Command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

            if (e.KeyModifiers == Command && e.Key == Key.T)
                NewTab();
            else if (e.KeyModifiers == Command && e.Key == Key.W && Current != null)
                CloseTab(Current);
            else if (e.KeyModifiers == Command && e.Key == Key.O)
                BrowseFiles();
            else if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                int Step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                Tabs.SelectedIndex = (Tabs.SelectedIndex + Step + Tabs.Items.Count) % Tabs.Items.Count;
            }
            else
                return;

            e.Handled = true;
        }

        private async void BrowseFiles()
        {
            var Dialog = new OpenFileDialog() { Title = "Select a PS5 PKG file :", AllowMultiple = true, Filters = [new FileDialogFilter() { Name = "PKG files", Extensions = { "pkg" } }] };
            var Selected = await Dialog.ShowAsync(this);
            if (Selected != null)
                OpenFiles(Selected);
        }

        private void OnPKGDragOver(object? sender, DragEventArgs e)
        {
            e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void OnPKGDrop(object? sender, DragEventArgs e)
        {
            var Dropped = e.Data.GetFiles()?.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
            if (Dropped != null)
                OpenFiles(Dropped);
            e.Handled = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            foreach (var View in Views.Values)
                View.Shutdown();
            base.OnClosed(e);
        }
    }
}
