using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ImageViewer.Models
{
    public partial class FolderItem : ObservableObject
    {
        [ObservableProperty]
        private string _path = string.Empty;

        [ObservableProperty]
        private string _displayName = string.Empty;

        [ObservableProperty]
        private ImageSource? _icon;

        [ObservableProperty]
        private bool _isParentFolder;

        [ObservableProperty]
        private bool _isSelected;

        [ObservableProperty]
        private bool _isLoadingIcon = true;

        public static FolderItem CreateParentFolder(string parentPath)
        {
            return new FolderItem
            {
                Path = parentPath,
                DisplayName = "↑ 返回上級",
                IsParentFolder = true,
                IsLoadingIcon = false
            };
        }

        public static FolderItem CreateFolder(string path, string displayName)
        {
            return new FolderItem
            {
                Path = path,
                DisplayName = displayName,
                IsParentFolder = false,
                IsLoadingIcon = true
            };
        }
    }
}
