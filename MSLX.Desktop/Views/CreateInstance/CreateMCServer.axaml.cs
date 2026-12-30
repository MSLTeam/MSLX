using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.AspNetCore.SignalR.Client;
using MSLX.Desktop.Models;
using MSLX.SDK.Models.Instance;
using MSLX.Desktop.Utils;
using MSLX.Desktop.Utils.API;
using Newtonsoft.Json.Linq;
using SukiUI.Dialogs;
using SukiUI.Toasts;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;

namespace MSLX.Desktop.Views.CreateInstance;

public partial class CreateMCServer : UserControl
{
    private int _currentStep = 0;
    private string? _selectedFilePath;
    private string? _uploadId;
    private long _fileSize;
    private const int ChunkSize = 10240 * 1024; // 10MB per chunk

    private HubConnection? _hubConnection; // 创建进度的日志Hub连接
    private string? _createdServerId;
    private ObservableCollection<CreationLog> _logCollection = new();
    private bool _isCancelling = false;


    public class CreationLog // 创建实例进度日志格式
    {
        public string Time { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
    }

    // Java 选择相关数据
    private ObservableCollection<string> _onlineJavaList = new();
    private ObservableCollection<JavaInfo> _localJavaList = new();

    public CreateMCServer()
    {
        InitializeComponent();
        ListLogs.ItemsSource = _logCollection;
        ComboOnlineJava.ItemsSource = _onlineJavaList;
        ComboLocalJava.ItemsSource = _localJavaList;
        UpdateStepVisibility();
        this.Loaded += (s, e) =>
        {
            RbDownloadCore.IsChecked = true;
            if (!_isOnlineJavaLoaded && TabJavaSelection.SelectedIndex == 0)
            {
                _ = LoadOnlineJavaList();
                // 非本机环境隐藏浏览本地选择Java的功能
                if (!PlatformHelper.IsLocalService())
                {
                    BtnBrowseJava.IsVisible = false;
                }
            }
        };
    }

    #region 步骤控制

    /// <summary>
    /// 更新步骤显示
    /// </summary>
    private void UpdateStepVisibility()
    {
        // 隐藏所有步骤
        Step1Panel.IsVisible = false;
        Step2Panel.IsVisible = false;
        Step3Panel.IsVisible = false;
        Step4Panel.IsVisible = false;
        Step5Panel.IsVisible = false;

        BottomActionBorder.IsVisible = true;

        // 显示当前步骤
        switch (_currentStep)
        {
            case 0:
                Step1Panel.IsVisible = true;
                BtnPrevious.IsVisible = false;
                BtnNext.Content = T("下一步");
                break;
            case 1:
                Step2Panel.IsVisible = true;
                BtnPrevious.IsVisible = true;
                BtnNext.Content = T("下一步");
                break;
            case 2:
                Step3Panel.IsVisible = true;
                BtnPrevious.IsVisible = true;
                BtnNext.Content = T("下一步");
                break;
            case 3:
                Step4Panel.IsVisible = true;
                BtnPrevious.IsVisible = true;
                BtnNext.Content = T("立即创建");
                UpdateConfirmationInfo();
                break;

            case 4:
                Step5Panel.IsVisible = true;
                BottomActionBorder.IsVisible = false; // 锁定操作，隐藏底部按钮
                break;
        }
    }

    /// <summary>
    /// 上一步
    /// </summary>
    private void BtnPrevious_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentStep > 0)
        {
            _currentStep--;
            UpdateStepVisibility();
        }
    }

    /// <summary>
    /// 下一步/创建
    /// </summary>
    private async void BtnNext_Click(object? sender, RoutedEventArgs e)
    {
        if (!await ValidateCurrentStep())
            return;

        if (_currentStep < 3)
        {
            _currentStep++;
            UpdateStepVisibility();
        }
        else
        {
            // 进入提交流程
            await SubmitAndStartProgressAsync();
        }
    }

    /// <summary>
    /// 验证当前步骤
    /// </summary>
    private async Task<bool> ValidateCurrentStep()
    {
        switch (_currentStep)
        {
            case 0: // 基础配置 & Java
                if (string.IsNullOrWhiteSpace(TxtServerName.Text))
                {
                    await ShowErrorMessage(T("验证失败"), T("请输入服务器名称"));
                    TxtServerName.Focus();
                    return false;
                }

                // 验证 Java 选择
                switch (TabJavaSelection.SelectedIndex)
                {
                    case 0: // 在线安装
                        if (ComboOnlineJava.SelectedItem == null)
                        {
                            await ShowErrorMessage(T("验证失败"), T("请选择要下载的 Java 版本"));
                            return false;
                        }
                        break;
                    case 1: // 本地版本
                        if (ComboLocalJava.SelectedItem == null)
                        {
                            await ShowErrorMessage(T("验证失败"), T("请选择一个本地 Java 环境"));
                            return false;
                        }
                        break;
                    case 3: // 自定义路径
                        if (string.IsNullOrWhiteSpace(TxtJavaPath.Text))
                        {
                            await ShowErrorMessage(T("验证失败"), T("请输入自定义 Java 路径"));
                            return false;
                        }
                        break;
                }
                break;

            case 1: // 核心文件
                if (RbLocalUpload?.IsChecked == true)
                {
                    if (string.IsNullOrEmpty(_uploadId))
                    {
                        await ShowErrorMessage(T("验证失败"), T("请先上传核心文件"));
                        return false;
                    }
                }
                else if (RbDownloadCore?.IsChecked == true)
                {
                    if (string.IsNullOrWhiteSpace(TxtCoreUrl.Text))
                    {
                        await ShowErrorMessage(T("验证失败"), T("请选择一个核心"));
                        TxtCoreUrl.Focus();
                        return false;
                    }
                    if (!Uri.TryCreate(TxtCoreUrl.Text, UriKind.Absolute, out _))
                    {
                        await ShowErrorMessage(T("验证失败"), T("核心下载URL格式不正确"));
                        TxtCoreUrl.Focus();
                        return false;
                    }
                }
                if (string.IsNullOrEmpty(TxtCoreName.Text) || string.IsNullOrWhiteSpace(TxtCoreName.Text))
                {
                    await ShowErrorMessage(T("验证失败"), T("请输入服务端核心文件名"));
                    TxtCoreName.Focus();
                    return false;
                }
                break;

            case 2: // 内存配置
                if (NumMinMemory.Value >= NumMaxMemory.Value)
                {
                    await ShowErrorMessage(T("验证失败"), T("最大内存必须大于最小内存"));
                    NumMaxMemory.Focus();
                    return false;
                }
                break;
        }

        return true;
    }

    /// <summary>
    /// 更新确认信息
    /// </summary>
    private void UpdateConfirmationInfo()
    {
        TxtConfirmServerName.Text = TxtServerName.Text;
        TxtConfirmCoreName.Text = TxtCoreName.Text;

        // 核心来源
        if (RbLocalUpload?.IsChecked == true)
            TxtConfirmCoreSource.Text = T("本地上传 (ID: {0})", _uploadId);
        else if (RbDownloadCore?.IsChecked == true)
            TxtConfirmCoreSource.Text = T("从URL下载: {0}", TxtCoreUrl.Text);

        // 内存配置
        TxtConfirmMemory.Text = $"{(int)(NumMinMemory.Value ?? 0)} MB - {(int)(NumMaxMemory.Value ?? 0)} MB"; // 修正了原本 MaxMemory 读取 MinMemory 的可能的bug

        // 路径
        TxtConfirmPath.Text = string.IsNullOrWhiteSpace(TxtStoragePath.Text)
            ? T("默认路径：{0}", Path.Combine(ConfigService.GetAppDataPath(), "Server"))
            : TxtStoragePath.Text;

        switch (TabJavaSelection.SelectedIndex)
        {
            case 0:
                TxtConfirmJava.Text = T("在线安装: Java {0}", ComboOnlineJava.SelectedItem);
                break;
            case 1:
                var local = ComboLocalJava.SelectedItem as JavaInfo;
                TxtConfirmJava.Text = T("本地环境: {0} ({1})", local?.Version, local?.Vendor);
                break;
            case 2:
                TxtConfirmJava.Text = T("系统环境变量 (java)");
                break;
            case 3:
                TxtConfirmJava.Text = T("自定义路径: {0}", TxtJavaPath.Text);
                break;
        }
    }

    #endregion

    #region Java 选择逻辑

    private bool _isOnlineJavaLoaded = false;
    private bool _isLocalJavaLoaded = false;

    /// <summary>
    /// Java 选项卡切换事件
    /// </summary>
    private async void TabJavaSelection_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is not TabControl tabControl) return;

        int index = tabControl.SelectedIndex;

        if (index == 0 && !_isOnlineJavaLoaded)
        {
            await LoadOnlineJavaList();
        }
        else if (index == 1 && !_isLocalJavaLoaded)
        {
            await LoadLocalJavaList(false);
        }
    }

    /// <summary>
    /// 加载在线 Java 版本
    /// </summary>
    private async Task LoadOnlineJavaList()
    {
        if (ComboOnlineJava == null) return;
        try
        {
            ComboOnlineJava.PlaceholderText = T("正在获取云端列表...");

            // 获取系统信息
            string os = PlatformHelper.GetOS() switch
            {
                PlatformHelper.TheOSPlatform.Windows => "windows",
                PlatformHelper.TheOSPlatform.Linux => "linux",
                PlatformHelper.TheOSPlatform.OSX => "mac",
                _ => "linux"
            };

            string arch = PlatformHelper.GetOSArch() switch
            {
                PlatformHelper.TheArchitecture.Arm64 => "arm64",
                PlatformHelper.TheArchitecture.X64 => "x64",
                _ => "x64"
            };

            var result = await MSLAPIService.GetJsonDataAsync("/jdk", "data", new Dictionary<string, string>
            {
                { "os", os },
                { "arch", arch }
            });

            if (result.Success && result.Data is JArray jArray)
            {
                _onlineJavaList.Clear();
                foreach (var item in jArray)
                {
                    _onlineJavaList.Add(item.ToString());
                }

                if (_onlineJavaList.Count > 0) ComboOnlineJava.SelectedIndex = 0;
                ComboOnlineJava.PlaceholderText = T("请选择版本");
                _isOnlineJavaLoaded = true;
            }
            else
            {
                ComboOnlineJava.PlaceholderText = T("获取失败: {0}", result.Msg);
            }
        }
        catch (Exception ex)
        {
            ComboOnlineJava.PlaceholderText = T("网络错误");
            await ShowErrorMessage(T("获取Java列表失败"), ex.Message);
        }
    }

    /// <summary>
    /// 加载本地 Java 列表
    /// </summary>
    private async Task LoadLocalJavaList(bool forceRefresh)
    {
        if (ComboOnlineJava == null) return;
        try
        {
            ComboLocalJava.PlaceholderText = T("正在扫描本地环境...");
            string path = "/api/java/list";
            var dict = new Dictionary<string, string>();
            if (forceRefresh) dict.Add("refresh", "true");

            var result = await DaemonAPIService.GetJsonDataAsync(path, "data", dict);

            if (result.Success && result.Data is JArray jArray)
            {
                _localJavaList.Clear();
                var list = jArray.ToObject<List<JavaInfo>>();
                if (list != null)
                {
                    foreach (var item in list) _localJavaList.Add(item);
                }

                if (_localJavaList.Count > 0) ComboLocalJava.SelectedIndex = 0;
                ComboLocalJava.PlaceholderText = T("请选择...");
                _isLocalJavaLoaded = true;
                if (forceRefresh)
                {
                    DialogService.ToastManager.CreateToast()
                        .OfType(Avalonia.Controls.Notifications.NotificationType.Success)
                        .WithTitle(T("刷新成功！"))
                        .WithContent(T("本地Java列表已成功刷新！"))
                        .Dismiss().After(TimeSpan.FromSeconds(5))
                        .Queue();
                }
            }
            else
            {
                ComboLocalJava.PlaceholderText = T("扫描失败: {0}", result.Msg);
            }
        }
        catch (Exception ex)
        {
            ComboLocalJava.PlaceholderText = T("扫描出错");
            await ShowErrorMessage(T("本地扫描失败"), ex.Message);
        }
    }

    private async void BtnRefreshLocalJava_Click(object? sender, RoutedEventArgs e)
    {
        await LoadLocalJavaList(true);
    }

    #endregion

    #region 核心来源选择

    /// <summary>
    /// 核心来源改变
    /// </summary>
    private void CoreSourceChanged(object? sender, RoutedEventArgs? e)
    {
        if (PanelLocalUpload == null || PanelDownloadCore == null) return;

        PanelLocalUpload.IsVisible = RbLocalUpload.IsChecked == true;
        PanelDownloadCore.IsVisible = RbDownloadCore.IsChecked == true;

        // 清理隐藏的老数据
        TxtCoreUrl.Text = string.Empty;
        TxtCoreSha256.Text = string.Empty;
        if (RbCustomCore.IsChecked != true)
        {
            TxtCoreName.Text = string.Empty;
        }

        if (RbDownloadCore.IsChecked == true)
        {
            TxtCoreName.IsEnabled = false; 
            TxtCoreName.PlaceholderText = T("点击'在线选择'以确定文件名");
        }
        else if (RbCustomCore.IsChecked == true)
        {
            TxtCoreName.IsEnabled = true;
            TxtCoreName.PlaceholderText = T("请输入文件名，如 server.jar");
        }
        else // 本地上传
        {
            TxtCoreName.IsEnabled = false;
            TxtCoreName.PlaceholderText = T("上传文件后将自动显示文件名");
        }
    }

    /// <summary>
    /// 打开在线核心选择器（内嵌到Border中）
    /// </summary>
    private void BtnSelectCoreOnline_Click(object? sender, RoutedEventArgs e)
    {
        var selectorView = new ServerCoreSelectorView
        {
            EnableAutoSize = false,
            Height = 550,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top
        };

        selectorView.OnCoreSelected += (url, sha256, filename, coreName) =>
        {
            TxtCoreUrl.Text = url;
            TxtCoreSha256.Text = sha256;

            if (string.IsNullOrWhiteSpace(TxtCoreName.Text) || TxtCoreName.Text.Contains(".jar"))
            {
                TxtCoreName.Text = filename;
            }

            ShowSelectedCoreInBorder(coreName, filename);

            DialogService.ToastManager.CreateToast()
                .OfType(Avalonia.Controls.Notifications.NotificationType.Success)
                .WithTitle(T("已选择核心"))
                .WithContent(T("已加载 {0} 的下载配置", coreName))
                .Dismiss().After(TimeSpan.FromSeconds(3))
                .Queue();
        };

        CoreSelectorBorder.Child = selectorView;
    }

    /// <summary>
    /// 在Border中显示已选择的核心信息
    /// </summary>
    private void ShowSelectedCoreInBorder(string coreName, string filename)
    {
        var sp = new StackPanel
        {
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };

        var icon = new Material.Icons.Avalonia.MaterialIcon
        {
            Kind = Material.Icons.MaterialIconKind.CheckCircle,
            Width = 36,
            Height = 36,
            Foreground = Avalonia.Media.Brushes.Green,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };

        var txt = new TextBlock
        {
            Text = T("已选择: {0}", coreName),
            FontWeight = Avalonia.Media.FontWeight.SemiBold,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };

        var btnChange = new Button
        {
            Content = T("重新选择"),
            Classes = { "Flat" },
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };
        btnChange.Click += (s, e) => BtnSelectCoreOnline_Click(s, e);

        sp.Children.Add(icon);
        sp.Children.Add(txt);
        sp.Children.Add(btnChange);

        CoreSelectorBorder.Child = sp;
    }

    #endregion

    #region 文件上传

    /// <summary>
    /// 选择文件
    /// </summary>
    private async void BtnSelectFile_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("选择服务端核心文件"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(T("服务端文件"))
                {
                    Patterns = ["*.jar"]
                },
                new FilePickerFileType(T("所有文件"))
                {
                    Patterns = ["*"]
                }
            ]
        });

        if (files.Count > 0)
        {
            _selectedFilePath = files[0].Path.LocalPath;
            var fileInfo = new FileInfo(_selectedFilePath);
            _fileSize = fileInfo.Length;

            TxtSelectedFile.Text = fileInfo.Name;
            TxtFileSize.Text = T("文件大小: {0}", FormatFileSize(_fileSize));
            BtnUpload.IsEnabled = true;

            // 重置上传状态
            _uploadId = null;
            PanelUploadSuccess.IsVisible = false;
        }
    }

    /// <summary>
    /// 开始上传
    /// </summary>
    private async void BtnUpload_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_selectedFilePath))
        {
            await ShowErrorMessage(T("错误"), T("请先选择文件"));
            return;
        }

        try
        {
            BtnUpload.IsEnabled = false;
            BtnSelectFile.IsEnabled = false;
            PanelUploadProgress.IsVisible = true;

            // 1. 初始化上传
            TxtUploadStatus.Text = T("初始化上传...");
            ProgressUpload.IsIndeterminate = true;

            var initResult = await DaemonAPIService.InitFileUploadAsync();
            if ((!initResult.Success) || string.IsNullOrEmpty(initResult.UploadId))
            {
                await ShowErrorMessage(T("上传失败"), initResult.Message ?? T("初始化上传失败"));
                return;
            }

            _uploadId = initResult.UploadId;

            // 2. 分片上传
            ProgressUpload.IsIndeterminate = false;
            ProgressUpload.Value = 0;

            var totalChunks = (int)Math.Ceiling((double)_fileSize / ChunkSize);

            using (var fileStream = File.OpenRead(_selectedFilePath))
            {
                for (int i = 0; i < totalChunks; i++)
                {
                    var buffer = new byte[Math.Min(ChunkSize, _fileSize - i * ChunkSize)];
                    await fileStream.ReadExactlyAsync(buffer, 0, buffer.Length);

                    TxtUploadStatus.Text = T("上传分片 {0}/{1}...", i + 1, totalChunks);

                    var chunkResult = await DaemonAPIService.UploadFileChunkAsync(_uploadId, i, buffer);
                    if (!chunkResult.Success)
                    {
                        await ShowErrorMessage(T("上传失败"), T("分片 {0} 上传失败: {1}", i + 1, chunkResult.Message));
                        await DaemonAPIService.DeleteUploadAsync(_uploadId); // 清理
                        return;
                    }

                    // 更新进度
                    var progress = (double)(i + 1) / totalChunks * 100;
                    ProgressUpload.Value = progress;
                    TxtUploadPercent.Text = $"{progress:F1}%";
                }
            }

            // 3. 完成上传
            TxtUploadStatus.Text = T("正在合并文件...");
            ProgressUpload.IsIndeterminate = true;

            var finishResult = await DaemonAPIService.FinishFileUploadAsync(_uploadId, totalChunks);
            if (!finishResult.Success)
            {
                await ShowErrorMessage(T("上传失败"), finishResult.Message ?? T("完成上传失败"));
                await DaemonAPIService.DeleteUploadAsync(_uploadId);
                return;
            }

            // 显示成功信息
            PanelUploadProgress.IsVisible = false;
            PanelUploadSuccess.IsVisible = true;
            TxtUploadId.Text = $"Upload ID: {_uploadId}";
            TxtCoreName.Text = Path.GetFileName(_selectedFilePath);
            await ShowSuccessMessage(T("上传成功"), T("核心文件已成功上传"));
        }
        catch (Exception ex)
        {
            await ShowErrorMessage(T("上传失败"), T("发生异常: {0}", ex.Message));
            if (!string.IsNullOrEmpty(_uploadId))
            {
                await DaemonAPIService.DeleteUploadAsync(_uploadId);
            }
        }
        finally
        {
            BtnUpload.IsEnabled = false;
            BtnSelectFile.IsEnabled = true;
        }
    }

    /// <summary>
    /// 格式化文件大小
    /// </summary>
    private string FormatFileSize(long bytes)
    {
        string[] sizes = { "B", "KB", "MB", "GB" };
        double len = bytes;
        int order = 0;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len = len / 1024;
        }
        return $"{len:0.##} {sizes[order]}";
    }

    #endregion

    #region 路径选择

    /// <summary>
    /// 浏览存储路径
    /// </summary>
    private async void BtnBrowsePath_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var folder = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = T("选择服务器存储路径"),
            AllowMultiple = false
        });

        if (folder.Count > 0)
        {
            TxtStoragePath.Text = folder[0].Path.LocalPath;
        }
    }

    /// <summary>
    /// 浏览Java路径
    /// </summary>
    private async void BtnBrowseJava_Click(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel == null) return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T("选择Java可执行文件"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(T("Java可执行文件"))
                {
                    Patterns = ["java", "java.exe"]
                },
                new FilePickerFileType(T("所有文件"))
                {
                    Patterns = ["*"]
                }
            ]
        });

        if (files.Count > 0)
        {
            TxtJavaPath.Text = files[0].Path.LocalPath;
        }
    }

    #endregion

    #region 创建服务器

    /// <summary>
    /// 构建创建请求
    /// </summary>
    private object BuildCreateRequest()
    {
        string? coreFileKey = null;
        string? coreUrl = null;
        string? coreSha256 = null;

        if (RbLocalUpload?.IsChecked == true)
        {
            coreFileKey = _uploadId;
        }
        else if (RbDownloadCore?.IsChecked == true)
        {
            coreUrl = TxtCoreUrl.Text?.Trim();
            coreSha256 = string.IsNullOrWhiteSpace(TxtCoreSha256.Text)
                ? null
                : TxtCoreSha256.Text.Trim();
        }

        string javaCmd = "java";

        switch (TabJavaSelection.SelectedIndex)
        {
            case 0: // 在线安装
                var version = ComboOnlineJava.SelectedItem?.ToString();
                if (!string.IsNullOrEmpty(version))
                    javaCmd = $"MSLX://Java/{version}";
                break;

            case 1: // 本地版本
                var selected = ComboLocalJava.SelectedItem as JavaInfo;
                if (selected != null)
                    javaCmd = selected.Path;
                break;

            case 2: // 环境变量
                javaCmd = "java";
                break;

            case 3: // 自定义路径
                javaCmd = TxtJavaPath.Text?.Trim() ?? "java";
                break;
        }

        return new
        {
            name = TxtServerName.Text?.Trim(),
            path = string.IsNullOrWhiteSpace(TxtStoragePath.Text)
                ? Path.Combine(ConfigService.GetAppDataPath(), "Server")
                : TxtStoragePath.Text.Trim(),
            java = javaCmd,
            core = TxtCoreName.Text?.Trim(),
            minM = (int)(NumMinMemory.Value ?? 0),
            maxM = (int)(NumMaxMemory.Value ?? 0), 
            args = string.IsNullOrWhiteSpace(TxtExtraArgs.Text)
                ? null
                : TxtExtraArgs.Text.Trim(),
            coreFileKey,
            coreUrl,
            coreSha256
        };
    }

    #region 提交与进度
    private async Task SubmitAndStartProgressAsync()
    {
        try
        {
            // 锁定界面
            StatusBorder.IsVisible = true;
            TxtStatus.Text = T("正在提交创建请求...");
            ProgressBar.IsIndeterminate = true;
            BtnNext.IsEnabled = false;
            BtnPrevious.IsEnabled = false;

            // 创建实例
            var request = BuildCreateRequest();
            var result = await DaemonAPIService.CreateServerInstanceAsync(request);
            _createdServerId = result.Data?["serverId"]?.ToString() ?? result.Data?["id"]?.ToString();
            if ((!result.Success) || _createdServerId == null)
            {
                await ShowErrorMessage(T("创建请求失败"), result.Message ?? T("未知错误"));
                // 恢复界面
                StatusBorder.IsVisible = false;
                BtnNext.IsEnabled = true;
                BtnPrevious.IsEnabled = true;
                return;
            }

            _currentStep = 4; // 切换到进度页
            UpdateStepVisibility();

            // 初始化进度页状态
            PanelCreating.IsVisible = true;
            PanelSuccess.IsVisible = false;
            _logCollection.Clear();
            ProgressCreation.Value = 0;

            // 启动 SignalR 连接
            await StartSignalRConnection(_createdServerId);

        }
        catch (Exception ex)
        {
            await ShowErrorMessage(T("系统错误"), ex.Message);
            // 恢复界面状态
            StatusBorder.IsVisible = false;
            BtnNext.IsEnabled = true;
            BtnPrevious.IsEnabled = true;
        }
    }

    // SignalR 连接与监听
    private async Task StartSignalRConnection(string serverId)
    {
        try
        {
            AddLog(T("正在连接到实时进度服务..."));

            var hubUrl = $"{ConfigStore.DaemonAddress}/api/hubs/creationProgressHub";

            _hubConnection = new HubConnectionBuilder()
                .WithUrl(hubUrl, DaemonAPIService.ConfigureHub)
                .WithAutomaticReconnect()
                .Build();

            // 监听状态更新
            _hubConnection.On<string, string, double?>("StatusUpdate", async (id, message, progress) =>
            {
                if (id != serverId) return;

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    AddLog(message);

                    if (progress.HasValue && progress.Value >= 0)
                    {
                        ProgressCreation.Value = progress.Value;
                    }

                    if (progress == 100)
                    {
                        HandleCreationSuccess();
                    }
                    else if (progress == -1)
                    {
                        HandleCreationError(message);
                    }
                });
            });

            await _hubConnection.StartAsync();
            AddLog(T("连接成功，等待服务器响应..."));

            // 订阅任务
            await _hubConnection.InvokeAsync("TrackServer", serverId);
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                AddLog(T("连接失败: {0}", ex.Message));
                _ = ShowErrorMessage(T("连接失败"), T("无法连接到进度服务器，请稍后在列表查看结果。"));
            });

            // 停止连接
            await DisposeSignalR();
        }
    }

    // 显示日志
    private void AddLog(string message)
    {
        _logCollection.Add(new CreationLog
        {
            Time = DateTime.Now.ToString("HH:mm:ss"),
            Message = message
        });

        // 自动滚动到底部
        if (ListLogs.ItemCount > 0)
        {
            var lastItem = ListLogs.Items[ListLogs.ItemCount - 1];
            if (lastItem != null) //避免传递 null
            {
                ListLogs.ScrollIntoView(lastItem);
            }
        }
    }

    // 处理成功
    private async void HandleCreationSuccess()
    {
        // 停止连接
        await DisposeSignalR();

        TxtCreatedServerId.Text = $"Server ID: {_createdServerId}";
        PanelCreating.IsVisible = false;
        PanelSuccess.IsVisible = true;

    }

    // 处理错误
    private async void HandleCreationError(string message)
    {
        // 停止连接
        await DisposeSignalR();

        bool wasCancelling = _isCancelling || message.Contains("取消") ||
                             message.Contains("canceled", StringComparison.OrdinalIgnoreCase);

        if (wasCancelling)
        {
            AddLog(T("部署任务已取消。"));
            await ShowSuccessMessage(T("已取消"), T("部署任务已成功取消。"));
        }
        else
        {
            await ShowErrorMessage(T("创建失败"), message);
        }

        _isCancelling = false;
        await Task.Delay(2000);
        BtnCancelCreation.IsEnabled = true;
        BtnCancelCreation.Content = T("取消部署");
        StatusBorder.IsVisible = false;
        BtnNext.IsEnabled = true;
        BtnPrevious.IsEnabled = true;
        _currentStep = 0;
        UpdateStepVisibility();
    }

    // 取消部署
    private async void BtnCancelCreation_Click(object? sender, RoutedEventArgs e)
    {
        if (_isCancelling || string.IsNullOrEmpty(_createdServerId)) return;

        // 显示确认对话框
        var tcs = new TaskCompletionSource<bool?>();
        DialogService.DialogManager.CreateDialog()
            .WithTitle(T("取消部署"))
            .WithContent(T("是否确认取消当前部署任务？\n• 清理文件：取消部署并删除实例文件夹及已下载文件\n• 仅取消部署：取消部署并保留已下载的文件\n• 继续部署：放弃本次操作，继续部署"))
            .WithActionButton(T("清理文件"), _ => tcs.TrySetResult(true), true, ["Danger", "Flat"])
            .WithActionButton(T("仅取消部署"), _ => tcs.TrySetResult(false), true)
            .WithActionButton(T("继续部署"), _ => tcs.TrySetResult(null), true)
            .OnDismissed(_ => tcs.TrySetResult(null))
            .TryShow();

        var cleanupFiles = await tcs.Task;
        if (cleanupFiles == null)
        {
            // 用户选择继续部署或关闭了对话框，放弃取消操作
            return;
        }

        _isCancelling = true;
        BtnCancelCreation.IsEnabled = false;
        BtnCancelCreation.Content = T("正在取消...");
        AddLog(T("正在发送取消请求..."));

        var (Success, Message) = await DaemonAPIService.CancelServerCreationAsync(_createdServerId, cleanupFiles.Value);
        if (!Success)
        {
            AddLog(T("取消请求失败: {0}", Message));
            _isCancelling = false;
            BtnCancelCreation.IsEnabled = true;
            BtnCancelCreation.Content = T("取消部署");
        }
        else
        {
            AddLog(cleanupFiles.Value ? T("已发送取消请求（清理文件）") : T("已发送取消请求（保留文件）"));
        }
        // 成功时不重置状态,等待 SignalR 推送取消完成的消息(progress == -1)
    }

    private async Task DisposeSignalR()
    {
        if (_hubConnection != null)
        {
            var conn = _hubConnection;
            _hubConnection = null; 

            try
            {
                await conn.StopAsync();
                await conn.DisposeAsync();
            }
            catch
            {
                // 不重要喵
            }
        }
    }

    // 返回列表
    private void BtnReturnList_Click(object? sender, RoutedEventArgs e)
    {
        StatusBorder.IsVisible = false;
        BtnNext.IsEnabled = true;
        BtnPrevious.IsEnabled = true;
        BottomActionBorder.IsVisible = true;

        SideMenuHelper.Current?.NavigateTo<InstanceListPage>();
        SideMenuHelper.Current?.NavigateRemove(this);

        _ = InstanceListPage.LoadServersList();
    }

    private void BtnGoConsole_Click(object? sender, RoutedEventArgs e)
    {
        // 导航到控制台
        // 控制台在哪里？我不知道喔~

    }
    #endregion

    #endregion

    #region 取消&重置

    /// <summary>
    /// 取消
    /// </summary>
    private async void BtnCancel_Click(object? sender, RoutedEventArgs e)
    {
        // 清理
        if (!string.IsNullOrEmpty(_uploadId))
        {
            await DaemonAPIService.DeleteUploadAsync(_uploadId);
        }

        SideMenuHelper.Current?.NavigateTo<InstanceListPage>();
        SideMenuHelper.Current?.NavigateRemove(this);
    }

    #endregion

    /// <summary>
    /// 显示错误消息
    /// </summary>
    private async Task ShowErrorMessage(string title, string message)
    {
        DialogService.ToastManager.CreateToast()
            .OfType(Avalonia.Controls.Notifications.NotificationType.Error)
            .WithTitle(title)
            .WithContent(message)
            .Dismiss().After(TimeSpan.FromSeconds(3))
            .Queue();
    }

    /// <summary>
    /// 显示成功消息
    /// </summary>
    private async Task ShowSuccessMessage(string title, string? message)
    {
        DialogService.ToastManager.CreateToast()
            .OfType(Avalonia.Controls.Notifications.NotificationType.Success)
            .WithTitle(title)
            .WithContent(message)
            .Dismiss().After(TimeSpan.FromSeconds(3))
            .Queue();
    }
}
