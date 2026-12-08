using System.Collections.ObjectModel;
using AiLocalApi.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiLocalApi.Desktop;
public sealed record ModelRow(string Id, string Summary, string State, bool Installed = false, bool Downloading = false, bool IsDefault = false)
{
    public string ListState => IsDefault ? "默认" : Installed ? "已安装" : Downloading ? "下载中" : "";
}
public sealed record JobRow(string Id, string Title, string State, string Stage, string Metadata)
{
    public string StateLabel => MainViewModel.Localize(State);
    public bool NeedsAttention => State == "failed";
    public bool Completed => State == "succeeded";
    public bool Retryable => State is "failed" or "cancelled";
}
public sealed record ExportChoice(string Format, string Label);
public sealed record LanguageChoice(string Label, string? Code);
public partial class MainViewModel : ObservableObject
{
    private readonly ApplicationService service;
    private readonly ApiHost api;
    public AppUpdates? Updates { get; init; }
    public bool CanUpdate => Distribution.Packaged && Updates?.IsBusy != true;
    public bool IsPackaged => Distribution.Packaged;
    public string VersionLabel => $"{Distribution.Version}  ·  {Distribution.Mode}";
    public string ProgramDirectory => Distribution.Root;
    public string DataDirectory => service.Paths.Data;
    public string UpdateStatus => IsPackaged ? Updates?.Status ?? "等待检查更新" : "开发版本随项目构建更新。";
    public string UpdateNotes => Updates?.Notes ?? "";
    public string UpdateSource => string.IsNullOrEmpty(Updates?.Source) ? "首次检查后显示" : Updates.Source;
    [RelayCommand] private Task CheckUpdate() => Updates?.CheckAndApplyAsync() ?? Task.CompletedTask;
    private readonly SemaphoreSlim refreshGate = new(1);
    private string? lastSnapshot;
    public ObservableCollection<ModelRow> Models { get; } = [];
    public ObservableCollection<JobRow> Jobs { get; } = [];
    public string[] Backends { get; } = ["cpu", "auto", "vulkan", "cuda"];
    public string[] DownloadHosts { get; } = ["huggingface.co", "hf-mirror.com"];
    [ObservableProperty] private string downloadHost = "huggingface.co";
    public ExportChoice[] Formats { get; } =
        [new("text", "纯文本 TXT"), new("srt", "字幕 SRT"), new("vtt", "字幕 VTT"), new("json", "JSON"), new("verbose_json", "详细 JSON")];
    [ObservableProperty] private string status = "正在启动";
    [ObservableProperty] private string message = "";
    [ObservableProperty] private bool messageIsError;
    partial void OnMessageChanged(string value) => MessageIsError = false;
    private void ReportError(string text) { Message = text; MessageIsError = true; }
    [ObservableProperty] private int currentPage;
    partial void OnCurrentPageChanged(int value) => Message = "";
    [RelayCommand] private void OpenModels() => CurrentPage = 1;
    [RelayCommand] private void DismissMessage() => Message = "";
    [RelayCommand] private void OpenJobs() => CurrentPage = 0;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyJobsTitle), nameof(EmptyJobsHint), nameof(TranscriptionHint), nameof(ShowModelShortcut))]
    private bool hasDefaultModel;
    public string EmptyJobsTitle => HasDefaultModel ? "添加第一段音频" : "准备第一个转写模型";
    public string EmptyJobsHint => !HasDefaultModel ? "在模型库中下载或导入模型，回来就可以开始转写。"
        : Paused ? "点击右上角的「恢复接单」后，即可添加音频。" : "点击「选择音频」，或将音频文件拖到窗口中。";
    public string TranscriptionHint => Paused ? "已暂停接收新任务。恢复接单后可继续添加音频。" : "音频在本机处理，关闭窗口后任务继续运行。";
    public bool ShowModelShortcut => HasJobs && !HasDefaultModel;
    public bool ShowPagination => CanPrevious || CanNext;
    public bool HasDirectory => ModelDirectory.Length > 0;
    public string DirectoryLabel => HasDirectory ? $"存储位置 · {ModelDirectory}" : "先选择模型的存储目录，再下载或导入。";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DirectoryLabel), nameof(HasDirectory), nameof(CanDownload))]
    private string modelDirectory = "";
    [ObservableProperty] private string backend = "cpu";
    [ObservableProperty] private decimal port = 17840;
    [ObservableProperty] private decimal idleSeconds = 300;
    [ObservableProperty] private decimal retentionDays = 7;
    [ObservableProperty] private bool keepLoaded;
    [ObservableProperty] private bool autoStart;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TranscriptionHint), nameof(EmptyJobsHint), nameof(CanRetryJob))] private bool paused;
    [ObservableProperty] private ModelRow? selectedModel;
    [ObservableProperty] private JobRow? selectedJob;
    [ObservableProperty] private string resultText = "选择任务查看结果。";
    [ObservableProperty] private string exportFormat = "text";
    [ObservableProperty] private string pageLabel = "第 1 页 · 每页 50 项";
    [ObservableProperty] private string backendDetails = "模型加载后显示运行库诊断。";
    private int page;
    private string? pendingJobId;
    public Func<string, Task<string?>>? PickDirectory { get; set; }
    public Func<bool, Task<string?>>? PickFile { get; set; }
    public Func<string, Task<string?>>? PickExport { get; set; }
    public Func<string, Task>? Clipboard { get; set; }
    public string ApiExample => $"curl.exe http://localhost:{api.Port}/v1/audio/transcriptions{(AllowAnonymous ? "" : " -H \"Authorization: Bearer YOUR_KEY\"")} -F \"file=@audio.wav\" -F \"model=whisper-1\"";
    public Func<string, string, Task<bool>>? Confirm { get; set; }
    public LanguageChoice[] Languages { get; } = [new("自动检测", null), new("中文", "zh"), new("日本語", "ja"), new("English", "en"), new("한국어", "ko")];
    [ObservableProperty] private LanguageChoice selectedLanguage = new("自动检测", null);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowModelShortcut))] private bool hasJobs;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPagination))] private bool canPrevious;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowPagination))] private bool canNext;
    public bool CanCancelJob => SelectedJob?.State is "queued" or "running";
    public bool CanRetryJob => SelectedJob is { Retryable: true } job && !Paused && !service.IsExecutingJob(job.Id);
    public string RetryLabel => SelectedJob is { } job && service.IsExecutingJob(job.Id) ? "正在结束任务…" : "重新转写";
    public bool CanExport => SelectedJob?.State is "succeeded";
    public string PauseLabel => Paused ? "恢复接单" : "暂停接单";
    public bool CanUseModel => SelectedModel?.Installed == true;
    public bool CanDownload => SelectedModel is { } model && !CanUseModel && !model.Downloading && ModelDirectory.Length > 0;
    public bool CanCancelDownload => SelectedModel is { } model && model.Downloading;
    public bool CanDeleteModel => CanUseModel && service.LoadedModel != SelectedModel?.Id;
    public bool CanSetDefault => SelectedModel is { Installed: true, IsDefault: false };
    public bool CanUnload => SelectedModel is { } selected && selected.Id == service.LoadedModel && workerIdle;
    private bool workerIdle;
    partial void OnPausedChanged(bool value) => OnPropertyChanged(nameof(PauseLabel));
    partial void OnSelectedModelChanged(ModelRow? value) { NotifyActions(); OnPropertyChanged(nameof(SelectedModelDetails)); }
    private void NotifyActions()
    {
        foreach (var name in new[] { nameof(CanCancelJob), nameof(CanRetryJob), nameof(RetryLabel), nameof(CanExport), nameof(CanUseModel), nameof(CanSetDefault), nameof(CanDownload), nameof(CanCancelDownload), nameof(CanDeleteModel), nameof(CanUnload), nameof(ApiExample), nameof(PauseLabel) }) OnPropertyChanged(name);
    }
    public static string Localize(string value) => value switch
    {
        "queued" => "排队中", "running" => "处理中", "succeeded" => "已完成", "failed" => "失败", "cancelled" => "已取消", "expired" => "已过期",
        "loading" => "加载模型", "decoding" => "解码音频", "transcribing" => "转写中", "completed" => "完成", "interrupted" => "执行中断",
        "unloaded" or "not loaded" => "未加载", "loaded" or "ready" => "已加载", "unloading" => "卸载中", "connecting" => "连接中", "downloading" => "下载中", "verifying" => "校验中", "available" => "可用", _ => value
    };

    public MainViewModel(ApplicationService service, ApiHost api)
    {
        this.service = service; this.api = api;
        var settings = service.Store.Settings;
        CTranslateBackend = settings.CTranslateBackend; CTranslateComputeType = settings.CTranslateComputeType; DownloadHost = settings.DownloadHost; HasDefaultModel = settings.DefaultModel is not null; ModelDirectory = settings.ModelDirectory ?? ""; Backend = settings.Backend; Port = settings.Port; IdleSeconds = settings.IdleSeconds; KeepLoaded = settings.KeepLoaded; RetentionDays = settings.RetentionDays; AutoStart = LoginStartup.Enabled; Paused = service.Paused;
    }
    public async Task RefreshAsync()
    {
        await refreshGate.WaitAsync();
        try
        {
            OnPropertyChanged(nameof(UpdateStatus));
            OnPropertyChanged(nameof(UpdateNotes));
            OnPropertyChanged(nameof(UpdateSource));
            OnPropertyChanged(nameof(CanUpdate));
            Status = api.Status;
            BackendDetails = $"{service.Worker.Engine} · {Localize(service.ModelState)}\n{service.Worker.BackendDetails}\n{service.LastError}".Trim();
            Paused = service.Paused;
            var requestedPage = page;
            var snapshot = $"{ModelEngine}/{ModelTier}/{ModelLanguage}/{ModelQuantization}/{service.Store.Revision}/{service.LoadedModel}/{service.Worker.ProcessId}/{requestedPage}/{string.Join(';', service.Models.Progress.Values)}";
            NotifyActions();
            OnPropertyChanged(nameof(LiveEndpoint));
            if (lastSnapshot == snapshot && pendingJobId is null) return;
            var data = await Task.Run(() =>
            {
                var installed = service.Models.Installed.Select(model => model.Id).ToHashSet();
                var defaultModel = service.Store.Settings.DefaultModel;
                var models = ModelManager.Catalog.Where(MatchesFilter)
                    .OrderBy(model => model.IsBundle)
                    .ThenBy(model => Array.IndexOf(ModelTiers, model.Tier.Replace(".en", "")))
                    .ThenBy(model => model.Quantization != "F16").ThenBy(model => !model.Multilingual)
                    .Select(model => DescribeModel(model, installed.Contains(model.Id), defaultModel)).ToArray();
                var total = service.Store.TotalJobs();
                var current = Math.Min(requestedPage, Math.Max(0, (total - 1) / 50));
                var jobs = service.Store.Jobs(current).Select(job => new JobRow(job.Id,
                    string.IsNullOrWhiteSpace(job.FileName) ? $"转写 · {job.Model}" : job.FileName,
                    job.State, job.Stage, $"{job.Created.LocalDateTime:MM-dd HH:mm} · {job.Model}")).ToArray();
                return (HasDefault: defaultModel is not null && installed.Contains(defaultModel),
                    CanUnload: service.Worker.ProcessId is not null && service.Store.Count("running") == 0,
                    AllowAnonymous: service.Store.AllowAnonymous, Total: total, Page: current,
                    Keys: service.Store.ApiKeys(), Models: models, Jobs: jobs);
            });
            if (page != requestedPage) return;
            if (!Models.SequenceEqual(data.Models))
            {
                var id = SelectedModel?.Id;
                Models.Clear();
                foreach (var model in data.Models) Models.Add(model);
                SelectedModel = Models.FirstOrDefault(model => model.Id == id) ?? Models.FirstOrDefault();
            }
            if (!Jobs.SequenceEqual(data.Jobs))
            {
                var id = SelectedJob?.Id;
                Jobs.Clear();
                foreach (var job in data.Jobs) Jobs.Add(job);
                SelectedJob = Jobs.FirstOrDefault(job => job.Id == id) ?? Jobs.FirstOrDefault();
            }
            if (pendingJobId is not null && Jobs.FirstOrDefault(job => job.Id == pendingJobId) is { } submitted)
            {
                SelectedJob = submitted;
                pendingJobId = null;
            }
            page = data.Page;
            HasModels = data.Models.Length > 0; HasJobs = data.Jobs.Length > 0; CanPrevious = page > 0; CanNext = (page + 1) * 50 < data.Total;
            PageLabel = data.Total <= 50 ? $"共 {data.Total} 项" : $"第 {page + 1} 页 · 共 {data.Total} 项";
            workerIdle = data.CanUnload;
            HasDefaultModel = data.HasDefault;
            UpdateKeys(data.Keys, data.AllowAnonymous);
            lastSnapshot = snapshot;
            NotifyActions();
        }
        catch (Exception error) { ReportError(error.Message); }
        finally { refreshGate.Release(); }
    }
    private async Task Run(Func<Task> action, string success)
    {
        try { await action(); Message = success; await RefreshAsync(); }
        catch (OperationCanceledException) { Message = "操作已取消，可稍后重试。"; }
        catch (Exception error) { ReportError(error.Message); }
    }
    [RelayCommand] private async Task ChooseDirectory() { var path = await PickDirectory!("选择模型存储目录"); if (path is not null) await Run(async () => { await Task.Run(() => service.Models.SetDirectory(path)); ModelDirectory = path; }, "目录已更新。已安装模型保留原位置，新下载使用此目录。"); }
    [RelayCommand] private async Task Download() { var id = SelectedModel?.Id; if (id is not null) await Run(() => Task.Run(() => service.Models.DownloadAsync(id)), "模型下载及 SHA-256 校验完成。"); }
    [RelayCommand] private void CancelDownload() { if (SelectedModel is { } model) service.Models.CancelDownload(model.Id); }
    [RelayCommand] private async Task Import() { var file = await PickFile!(true); if (file is not null) await Run(() => Task.Run(() => service.Models.ImportAsync(file)), "模型导入完成。"); }
    [RelayCommand] private async Task SetDefault() { if (SelectedModel is { } model) await Run(() => Task.Run(() => { _ = service.Models.Require(model.Id); service.Store.SaveSettings(service.Store.Settings with { DefaultModel = model.Id }); }), "默认模型已更新，whisper-1 指向此模型。"); }
    [RelayCommand] private async Task DeleteModel()
    {
        if (SelectedModel is { } model && Confirm is not null && await Confirm("删除模型", $"将删除 {model.Id} 对应的本地文件，之后需要重新下载或导入。继续删除？"))
            await Run(() => Task.Run(() => service.Models.Delete(model.Id)), "模型已删除。");
    }
    [RelayCommand] private Task Unload() => Run(() => Task.Run(service.UnloadAsync), "模型已卸载，Worker 已回收。");
    [RelayCommand] private async Task AddAudio() { var path = await PickFile!(false); if (path is not null) await AddFileAsync(path); }
    public Task AddFileAsync(string path) => AddDroppedFilesAsync([path]);

    public async Task AddDroppedFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var language = SelectedLanguage.Code;
        string? lastAddedId = null;
        var errors = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                var job = await Task.Run(() => service.SubmitFileAsync(path, "whisper-1", new(Language: language)));
                lastAddedId = job.Id;
            }
            catch (Exception error) { errors.Add($"{Path.GetFileName(path)} · {error.Message}"); }
        }
        var added = paths.Count - errors.Count;
        if (added > 0) { pendingJobId = lastAddedId; page = 0; CurrentPage = 0; }
        var summary = $"已添加 {added} 个转写任务。";
        if (errors.Count == 0) Message = summary;
        else ReportError($"{summary}以下文件未加入队列：\n{string.Join("\n", errors)}");
        await RefreshAsync();
    }
    [RelayCommand] private Task CancelJob() => SelectedJob is { } job ? Run(() => Task.Run(() => service.Cancel(job.Id)), "已请求取消。") : Task.CompletedTask;
    [RelayCommand] private Task RetryJob() => SelectedJob is { } job ? Run(() => Task.Run(() => service.Retry(job.Id)), "任务已重新排队。") : Task.CompletedTask;
    partial void OnSelectedJobChanged(JobRow? value)
    {
        NotifyActions();
        if (value is null) { ResultText = "选择任务查看结果。"; return; }
        _ = ShowResultAsync(value);
    }
    [RelayCommand] private async Task CopyJobDetails()
    {
        if (SelectedJob is not { } selected || Clipboard is null) return;
        await Run(async () =>
        {
            var job = await Task.Run(() => service.Get(selected.Id));
            await Clipboard($"任务 ID：{job.Id}\n模型：{job.Model}\n状态：{Localize(job.State)} · {Localize(job.Stage)}\n{job.Error}".TrimEnd());
        }, "已复制任务 ID、模型和状态信息。");
    }

    private async Task ShowResultAsync(JobRow selection)
    {
        try
        {
            var job = await Task.Run(() => service.Get(selection.Id));
            if (ReferenceEquals(SelectedJob, selection)) ResultText = job.Result?.Text ?? job.Error ?? (job.Stage == job.State ? Localize(job.State) : $"{Localize(job.State)} · {Localize(job.Stage)}");
        }
        catch (Exception error) { ReportError(error.Message); }
    }
    [RelayCommand] private async Task Export()
    {
        if (SelectedJob is not { State: "succeeded" } selected) { Message = "请先选择已完成任务。"; return; }
        var format = ExportFormat;
        try
        {
            var job = await Task.Run(() => service.Get(selected.Id));
            if (job.Result is null) { ReportError("此任务的转写结果已不可用。"); return; }
            var extension = format switch { "text" => "txt", "verbose_json" => "json", _ => format };
            var stem = Path.GetFileNameWithoutExtension(job.FileName);
            var safeStem = string.IsNullOrWhiteSpace(stem) || stem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "transcript" : stem;
            var path = await PickExport!($"{safeStem}.{extension}");
            if (path is null) return;
            await File.WriteAllTextAsync(path, TranscriptFormats.Format(job.Result, format, job.Options.Words).Content);
            Message = $"已导出 {Path.GetFileName(path)}。";
        }
        catch (Exception error) { ReportError(error.Message); }
    }

    [RelayCommand] private async Task CopyTranscript()
    {
        if (SelectedJob is not { State: "succeeded" } selected || Clipboard is null) return;
        await Run(async () =>
        {
            var job = await Task.Run(() => service.Get(selected.Id));
            if (job.Result is null) throw new AppException("result_missing", "转写结果已过保留期。");
            await Clipboard(job.Result.Text);
        }, "已复制转写文本。");
    }
    [RelayCommand] private async Task PreviousPage() { if (page > 0) page--; PageLabel = $"第 {page + 1} 页 · 每页 50 项"; await RefreshAsync(); }
    [RelayCommand] private async Task NextPage() { if (CanNext) page++; PageLabel = $"第 {page + 1} 页 · 每页 50 项"; await RefreshAsync(); }
    [RelayCommand] private async Task SaveSettings() => await Run(() => Task.Run(() =>
    {
        if (Backend != service.Store.Settings.Backend && (service.Store.Count("queued") + service.Store.Count("running") > 0)) throw new AppException("busy", "请等待在途任务结束后切换后端。");
        service.Store.SaveSettings(service.Store.Settings with { DownloadHost = DownloadHost, IdleSeconds = (int)IdleSeconds, KeepLoaded = KeepLoaded, Backend = Backend, CTranslateBackend = CTranslateBackend, CTranslateComputeType = CTranslateComputeType, RetentionDays = (int)RetentionDays });
        if (AutoStart != LoginStartup.Enabled) LoginStartup.Set(AutoStart);
    }), "设置已保存。推理设置在下次加载模型时生效。");
    [RelayCommand] private void TogglePause() { service.Paused = !service.Paused; Paused = service.Paused; }
    [RelayCommand] private Task CopyExample() => Run(() => Clipboard!(ApiExample), "调用示例已复制，请替换示例中的音频路径。");
}
