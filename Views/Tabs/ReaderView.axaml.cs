#nullable enable

using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using UA_TTS_Client.ViewModels.Design;
using UA_TTS_Client.ViewModels.Tabs;

namespace UA_TTS_Client.Views.Tabs;

public partial class ReaderView : UserControl
{
    public ReaderView()
    {
        InitializeComponent();

        if (Design.IsDesignMode)
        {
            DataContext = DesignData.Reader;
            return;
        }

        // Drag-and-drop: wired here because the file path comes from the view event,
        // not from a binding. The ViewModel stays UI-free.
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not ReaderViewModel viewModel)
        {
            return;
        }

        string? path = null;
        if (e.DataTransfer is not null)
        {
            var files = e.DataTransfer.TryGetFiles();
            path = files?.OfType<IStorageFile>().FirstOrDefault()?.TryGetLocalPath();
        }

        viewModel.AcceptDroppedFile(path);
    }
}
