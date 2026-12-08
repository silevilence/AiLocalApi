using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
namespace AiLocalApi.Desktop;
public partial class MainWindow : Window
{
    private readonly DispatcherTimer refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    public MainWindow() { InitializeComponent(); }
    public MainWindow(MainViewModel model) : this()
    {
        DataContext = model;
        model.PickDirectory = async title => (await StorageProvider.OpenFolderPickerAsync(new() { Title = title, AllowMultiple = false })).FirstOrDefault()?.TryGetLocalPath();
        model.PickFile = async isModel => (await StorageProvider.OpenFilePickerAsync(new() { Title = isModel ? "导入已支持的 whisper.cpp 模型" : "选择转写音频", AllowMultiple = false, FileTypeFilter = [new(isModel ? "Whisper 模型" : "音频") { Patterns = isModel ? ["*.bin"] : ["*.wav", "*.mp3", "*.m4a", "*.flac", "*.ogg", "*.webm", "*.mp4"] }] })).FirstOrDefault()?.TryGetLocalPath();
        model.PickExport = async suggestedName => (await StorageProvider.SaveFilePickerAsync(new() { Title = "导出转写结果", SuggestedFileName = suggestedName, ShowOverwritePrompt = true }))?.TryGetLocalPath();
        model.Clipboard = text => Clipboard!.SetTextAsync(text);
        model.Confirm = async (title, message) =>
        {
            var dialog = new Window { Title = title, Width = 450, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var cancel = new Button { Content = "取消", IsCancel = true };
            var confirm = new Button { Content = title, Classes = { "danger" } };
            cancel.Click += (_, _) => dialog.Close(false); confirm.Click += (_, _) => dialog.Close(true);
            dialog.Content = new StackPanel { Margin = new Thickness(24), Spacing = 20, Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, confirm } }
            } };
            dialog.Opened += (_, _) => cancel.Focus();
            return await dialog.ShowDialog<bool>(this);
        };
        refresh.Tick += async (_, _) => await model.RefreshAsync();
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) { if (IsVisible) { refresh.Start(); _ = model.RefreshAsync(); } else refresh.Stop(); } };
        Closed += (_, _) => refresh.Stop();
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var canDrop = e.DataTransfer.Contains(DataFormat.File) && model.HasDefaultModel && !model.Paused;
            e.DragEffects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
            DropOverlay.IsVisible = canDrop;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => DropOverlay.IsVisible = false);
        AddHandler(DragDrop.DropEvent, async (_, e) =>
        {
            DropOverlay.IsVisible = false;
            var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray() ?? [];
            await model.AddDroppedFilesAsync(paths);
        });
    }
}
