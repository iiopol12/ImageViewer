using ImageViewer.Models;

namespace ImageViewer.Controls.Sidebar
{
    public sealed class SidebarSpread
    {
        public SidebarSpread(ImageInfo left, ImageInfo? right)
        {
            Left = left;
            Right = right;
        }

        public ImageInfo Left { get; }

        public ImageInfo? Right { get; }
    }
}
