using ImageViewer.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace ImageViewer.ViewModels
{
    public partial class MainViewModel
    {
        partial void OnImagesChanged(ObservableCollection<ImageInfo>? oldValue, ObservableCollection<ImageInfo> newValue)
        {
            if (oldValue != null)
            {
                oldValue.CollectionChanged -= Images_CollectionChangedForNumbers;
            }

            if (newValue != null)
            {
                newValue.CollectionChanged += Images_CollectionChangedForNumbers;
                RenumberImages(newValue, 0);
            }
        }

        partial void OnSecondImageChanged(ImageInfo? oldValue, ImageInfo? newValue)
        {
            if (oldValue != null)
            {
                oldValue.IsSecondPage = false;
            }

            if (newValue != null)
            {
                newValue.IsSecondPage = true;
            }
        }

        private void Images_CollectionChangedForNumbers(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (sender is not IList<ImageInfo> list)
            {
                return;
            }

            var start = e.Action switch
            {
                NotifyCollectionChangedAction.Add => e.NewStartingIndex,
                NotifyCollectionChangedAction.Remove => e.OldStartingIndex,
                NotifyCollectionChangedAction.Move => Math.Min(e.OldStartingIndex, e.NewStartingIndex),
                NotifyCollectionChangedAction.Replace => e.NewStartingIndex,
                _ => 0
            };
            RenumberImages(list, Math.Max(0, start));
        }

        private static void RenumberImages(IList<ImageInfo> list, int start)
        {
            for (var i = start; i < list.Count; i++)
            {
                list[i].Number = i + 1;
            }
        }
    }
}
