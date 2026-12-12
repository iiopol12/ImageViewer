using ImageViewer.Helpers;
using ImageViewer.Models;
using ImageViewer.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace ImageViewer.Controls
{

    public partial class FolderNavigationPopup : UserControl
    {

        public event EventHandler<string>? FolderSelected;

        public event EventHandler? Cancelled;

        private readonly ObservableCollection<FolderItem> _folders = new();
        private string _currentPath = string.Empty;
        private int _selectedIndex = -1;
        private bool _isCtrlPressed;
        private CancellationTokenSource? _iconLoadCts;
        private string _filterText = string.Empty;
        private List<FolderItem> _allFolders = new();
        private int _columns = 4;
        private bool _useCtrlReleaseMode = false;

        private enum NavigationMode
        {
            CurrentLevel,
            ParentLevel,
            ChildLevel
        }
        private NavigationMode _currentMode = NavigationMode.CurrentLevel;

        public FolderNavigationPopup()
        {
            InitializeComponent();
            FolderItemsControl.ItemsSource = _folders;
        }

        public  async Task ShowAsync(string currentFolderPath, bool useCtrlReleaseMode = false)
        {
            if (string.IsNullOrEmpty(currentFolderPath))
            {
                return;
            }

            _currentPath = currentFolderPath;
            _isCtrlPressed = true;
            _filterText = string.Empty;
            _useCtrlReleaseMode = useCtrlReleaseMode;
            _isCtrlPressed = useCtrlReleaseMode;
            CurrentPathText.Text = currentFolderPath;

            await LoadFoldersAsync(currentFolderPath);

            Visibility = Visibility.Visible;
            Focusable = true;
            Focus();
            Keyboard.Focus(this);

            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
            BeginAnimation(OpacityProperty, fadeIn);

            if (_folders.Count > 0)
            {
                SelectIndex(0);
            }
            UpdateHintText();
        }

        public void Hide()
        {
            _iconLoadCts?.Cancel();

            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(100));
            fadeOut.Completed += (s, e) =>
            {
                Visibility = Visibility.Collapsed;
                _folders.Clear();
                _allFolders.Clear();
            };
            BeginAnimation(OpacityProperty, fadeOut);
        }

        private async Task LoadFoldersAsync(string path,bool excludeParentItem = false)
        {
            _iconLoadCts?.Cancel();
            _iconLoadCts = new CancellationTokenSource();
            var ct = _iconLoadCts.Token;

            _folders.Clear();
            _allFolders.Clear();

            try
            {
                var parentPath = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parentPath) && Directory.Exists(parentPath))
                {
                    var parentItem = FolderItem.CreateParentFolder(parentPath);
                    parentItem.Icon = ShellIconHelper.GetParentFolderIcon();
                    _folders.Add(parentItem);
                    _allFolders.Add(parentItem);
                }
                if (!excludeParentItem && !string.IsNullOrEmpty(parentPath))
                {
                    _folders.Add(FolderItem.CreateParentFolder(parentPath));
                }
                var subDirs = await Task.Run(() =>
                {
                    try
                    {
                        return Directory.GetDirectories(path)
                            .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                            .ToList();
                    }
                    catch
                    {
                        return new List<string>();
                    }
                }, ct);

                if (ct.IsCancellationRequested) return;

                foreach (var dir in subDirs)
                {
                    if (ct.IsCancellationRequested) break;

                    var folderName = Path.GetFileName(dir);
                    if (folderName.StartsWith(".") || folderName.StartsWith("$"))
                        continue;

                    var item = FolderItem.CreateFolder(dir, folderName);
                    item.Icon = ShellIconHelper.GetGenericFolderIcon();
                    _folders.Add(item);
                    _allFolders.Add(item);
                }

                UpdateEmptyState();

                _ = LoadIconsAsync(ct);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"載入資料夾失敗: {ex.Message}");
            }
        }

        private async Task LoadIconsAsync(CancellationToken ct)
        {
            foreach (var item in _folders.Where(f => !f.IsParentFolder && f.IsLoadingIcon))
            {
                if (ct.IsCancellationRequested) break;

                try
                {
                    var icon = await ShellIconHelper.GetFolderIconAsync(item.Path);
                    if (!ct.IsCancellationRequested)
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            item.Icon = icon;
                            item.IsLoadingIcon = false;
                        });
                    }
                }
                catch
                {
                }

                await Task.Delay(10, ct).ConfigureAwait(false);
            }
        }

        private void UpdateEmptyState()
        {
            var hasOnlyParent = _folders.Count <= 1 && _folders.All(f => f.IsParentFolder);
            EmptyState.Visibility = hasOnlyParent ? Visibility.Visible : Visibility.Collapsed;
        }
        private void UpdateHintText()
        {
            if (_useCtrlReleaseMode)
            {
                HintText.Text = LanguageManager.GetString("FolderNav_HintCtrlTab");
            }
            else
            {
                HintText.Text = LanguageManager.GetString("FolderNav_HintDefault");
            }
        }

        private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            HandleKeyDown(e);
        }

        private void UserControl_KeyDown(object sender, KeyEventArgs e)
        {
            HandleKeyDown(e);
        }

        private void HandleKeyDown(KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Tab:
                    if (_isCtrlPressed || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    {
                        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                            MovePrevious();
                        else
                            MoveNext();
                    }
                    e.Handled = true;
                    break;

                case Key.Left:
                    MovePrevious();
                    e.Handled = true;
                    break;

                case Key.Right:
                    MoveNext();
                    e.Handled = true;
                    break;

                case Key.Up:
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    {
                         SwitchToParentLevel();
                    }
                    else
                    {
                        MoveUp();
                      
                    }
                    e.Handled = true;
                    break;

                case Key.Down:
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    {
                         SwitchToChildLevel();
                    }
                    else
                    {
                        MoveDown();
                    }
                    e.Handled = true;
                    break;

                case Key.Enter:
                    ConfirmSelection();
                    e.Handled = true;
                    break;

                case Key.Escape:
                    Cancel();
                    e.Handled = true;
                    break;

                case Key.LeftCtrl:
                case Key.RightCtrl:
                    _isCtrlPressed = true;
                    e.Handled = true;
                    break;

                default:
                    if (e.Key >= Key.A && e.Key <= Key.Z)
                    {
                        var ch = (char)('a' + (e.Key - Key.A));
                        FilterByFirstLetter(ch);
                        e.Handled = true;
                    }
                    break;
            }
        }
        private async Task SwitchToParentLevel()
        {
            var parentPath = Path.GetDirectoryName(_currentPath);
            if (string.IsNullOrEmpty(parentPath)) return;

            _currentMode = NavigationMode.ParentLevel;
            UpdateHintText();

            await LoadFoldersAsync(parentPath, excludeParentItem: true);
        }

        private async Task SwitchToChildLevel()
        {
            if (_selectedIndex < 0 || _selectedIndex >= _folders.Count)
                return;

            var selectedFolder = _folders[_selectedIndex];
            if (selectedFolder.IsParentFolder) return;

            _currentMode = NavigationMode.ChildLevel;
            UpdateHintText();

            await LoadFoldersAsync(selectedFolder.Path, excludeParentItem: false);
        }
        private void UserControl_PreviewKeyUp(object sender, KeyEventArgs e)
        {
            HandleKeyUp(e);
        }

        private void UserControl_KeyUp(object sender, KeyEventArgs e)
        {
            HandleKeyUp(e);
        }

        private void HandleKeyUp(KeyEventArgs e)
        {
            if (e.Key == Key.LeftCtrl || e.Key == Key.RightCtrl)
            {
                _isCtrlPressed = false;
                if (_useCtrlReleaseMode)
                {
                    ConfirmSelection();
                }
                ConfirmSelection();
                e.Handled = true;
            }
        }

        private void MoveNext()
        {
            if (_folders.Count == 0) return;
            var newIndex = (_selectedIndex + 1) % _folders.Count;
            SelectIndex(newIndex);
        }

        private void MovePrevious()
        {
            if (_folders.Count == 0) return;
            var newIndex = _selectedIndex - 1;
            if (newIndex < 0) newIndex = _folders.Count - 1;
            SelectIndex(newIndex);
        }

        private void MoveUp()
        {
            if (_folders.Count == 0) return;
            var newIndex = _selectedIndex - _columns;
            if (newIndex < 0)
            {
                var lastRowStart = (_folders.Count - 1) / _columns * _columns;
                newIndex = Math.Min(lastRowStart + (_selectedIndex % _columns), _folders.Count - 1);
            }
            SelectIndex(newIndex);
        }

        private void MoveDown()
        {
            if (_folders.Count == 0) return;
            var newIndex = _selectedIndex + _columns;
            if (newIndex >= _folders.Count)
            {
                newIndex = _selectedIndex % _columns;
                if (newIndex >= _folders.Count) newIndex = 0;
            }
            SelectIndex(newIndex);
        }

        private void SelectIndex(int index)
        {
            if (index < 0 || index >= _folders.Count) return;

            if (_selectedIndex >= 0 && _selectedIndex < _folders.Count)
            {
                _folders[_selectedIndex].IsSelected = false;
            }

            _selectedIndex = index;
            _folders[_selectedIndex].IsSelected = true;

            EnsureItemVisible(index);
        }

        private void EnsureItemVisible(int index)
        {
            if (FolderItemsControl.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
            {
                container.BringIntoView();
            }
        }

        private void FilterByFirstLetter(char letter)
        {
            var matchIndex = _folders
                .Select((item, idx) => new { item, idx })
                .FirstOrDefault(x => !x.item.IsParentFolder &&
                                     x.item.DisplayName.StartsWith(letter.ToString(), StringComparison.OrdinalIgnoreCase))
                ?.idx ?? -1;

            if (matchIndex >= 0)
            {
                SelectIndex(matchIndex);
            }
        }

        private void ConfirmSelection()
        {
            if (_selectedIndex < 0 || _selectedIndex >= _folders.Count)
            {
                Cancel();
                return;
            }

            var selectedFolder = _folders[_selectedIndex];
            var path = selectedFolder.Path;

            Hide();
            FolderSelected?.Invoke(this, path);
        }

        private void Cancel()
        {
            Hide();
            Cancelled?.Invoke(this, EventArgs.Empty);
        }

        private void FolderItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.DataContext is FolderItem item)
            {
                var index = _folders.IndexOf(item);
                if (index >= 0)
                {
                    SelectIndex(index);

                    if (e.ClickCount == 2)
                    {
                        ConfirmSelection();
                    }
                    else if (!_useCtrlReleaseMode || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                    {
                        ConfirmSelection();
                    }
                }
            }
        }

        private void FilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _filterText = FilterTextBox.Text.ToLowerInvariant();
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            _folders.Clear();

            var filtered = string.IsNullOrEmpty(_filterText)
                ? _allFolders
                : _allFolders.Where(f => f.IsParentFolder ||
                                         f.DisplayName.Contains(_filterText, StringComparison.OrdinalIgnoreCase))
                             .ToList();

            foreach (var item in filtered)
            {
                _folders.Add(item);
            }

            UpdateEmptyState();

            if (_folders.Count > 0)
            {
                SelectIndex(0);
            }
            else
            {
                _selectedIndex = -1;
            }
        }

        private void FolderScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var scrollViewer = sender as ScrollViewer;
            if (scrollViewer != null)
            {
                scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - e.Delta / 3.0);
                e.Handled = true;
            }
        }

    }
}
