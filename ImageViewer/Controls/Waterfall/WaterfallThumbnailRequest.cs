using ImageViewer.Models;

namespace ImageViewer.Controls.Waterfall
{
    public readonly record struct WaterfallThumbnailRequest(ImageInfo Item, int DecodeWidth);
}
