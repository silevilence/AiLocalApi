using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AiLocalApi.Desktop;

public partial class DataSetupWindow : Window
{
    private readonly TaskCompletionSource<string?> completion = new();
    public Task<string?> Selection => completion.Task;

    public DataSetupWindow()
    {
        InitializeComponent();
        DirectoryInput.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiLocalApi", Distribution.Identity);
        Closed += (_, _) => completion.TrySetResult(null);
    }

    private async void BrowseDirectory(object? sender, RoutedEventArgs args)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = "选择数据目录", AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) DirectoryInput.Text = path;
    }

    private void StartWorkspace(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(DirectoryInput.Text)) throw new IOException("请输入数据目录或点击「浏览…」选择文件夹。");
            Distribution.SaveData(DirectoryInput.Text);
            completion.TrySetResult(Distribution.ResolveData());
            Close();
        }
        catch (Exception error)
        {
            DirectoryError.Text = error.Message;
            DirectoryError.IsVisible = true;
            DirectoryInput.Focus();
        }
    }
}
