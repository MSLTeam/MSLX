using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using MSLX.Desktop.Models;
using MSLX.Desktop.Services;
using MSLX.Desktop.Utils;
using SukiUI.Dialogs;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace MSLX.Desktop.Views.InstanceInfo;

public partial class InstancePage : UserControl
{
    private readonly InstanceSignalRService _signalR = new(); // SignalR 服务实例
    private int _instanceId; // 实例ID
    private bool _isRunning; // 状态
    private bool _isUnloaded; // 页面已关闭，SignalR 已释放
    public InstancePage() // 无参构造函数，供 XAML 设计器使用
    {
        InitializeComponent();
    }

    public InstancePage(int instanceID)
    {
        InitializeComponent();
        _instanceId = instanceID;
        this.Initialized += InstancePage_Initialized;
    }

    private async void InstancePage_Initialized(object? sender, System.EventArgs e)
    {
        await LoadAsync();
    }

    /// <summary>
    /// 加载实例页面，由外部（如导航）调用，传入实例ID
    /// </summary>
    public async Task LoadAsync()
    {
        ConsoleTab.AppendLog(T("[实例] ID: {0}", _instanceId));
        await Task.Delay(500);
        if (_isUnloaded) return;
        // 1. 将发送指令的能力注入控制台 Tab
        ConsoleTab.SendCommandHandler = async cmd =>
            await _signalR.SendCommandAsync(_instanceId, cmd);
        ConsoleTab.InitPty(_signalR, _instanceId);

        // 2. 将设置保存结果回调注入设置 Tab
        SettingsTab.OnSaveResult = async (msg, ok) =>
        {
            ConsoleTab.AppendLog(T("[设置] {0}", msg), ok ? LogLevel.Info : LogLevel.Error);
            if (ok) await RefreshInfoAsync();
        };

        // 3. 加载实例基本信息
        await RefreshInfoAsync();

        // 4. 加载设置 Tab 数据
        await SettingsTab.LoadAsync(_instanceId);

        // 5. 连接 SignalR，开始接收日志（加载期间页面可能已被关闭）
        if (_isUnloaded) return;
        await ConnectSignalRAsync();
        if (_isUnloaded) await _signalR.DisposeAsync();
    }

    // 信息刷新
    private async Task RefreshInfoAsync()
    {
        var (success, info, msg) = await InstanceService.GetInstanceInfoAsync(_instanceId);
        if (!success || info == null)
        {
            InstanceNameText.Text = T("加载失败: {0}", msg);
            return;
        }

        var target = InstanceModel.Current.ServerList.FirstOrDefault(x => x.ID == _instanceId);
        if (target != null)
        {
            target.Status = info.Status;
            target.StatusText = info.StatusText;
        }

        InstanceNameText.Text = info.Name;
        StatusText.Text = info.StatusText;

        _isRunning = info.Status != 0;
        UpdateControlState();
        ConsoleTab.SetInstanceName(info.Name, _instanceId);
        ConsoleTab.SetPtyConfigured(info.EnablePty);
    }

    #region SignalR 连接
    private async Task ConnectSignalRAsync()
    {
        _signalR.LogReceived += OnLogReceived;
        _signalR.ConnectionStateChanged += OnConnectionStateChanged;
        _signalR.EulaRequired += OnEulaRequired;

        try
        {
            await _signalR.ConnectAsync(_instanceId);
        }
        catch (Exception ex) when (!_isUnloaded)
        {
            ConsoleTab.AppendLog(T("[连接失败] {0}", ex.Message), LogLevel.Error);
        }
        catch
        {
            // 连接过程中页面已关闭、连接被释放，属于正常收尾
        }
    }

    private void OnLogReceived(string log)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (log.StartsWith("[MSLX]"))
            {
                // 接收到MSLX日志时，查询一下当前实例状态，更新UI
                _ = RefreshInfoAsync();
            }

            var level = log.Contains("ERROR") ? LogLevel.Error
                      : log.Contains("WARN")  ? LogLevel.Warn
                      : log.Contains("INFO")  ? LogLevel.Info
                                               : LogLevel.Default;
            ConsoleTab.AppendLog(log, level);
        });
    }

    private void OnConnectionStateChanged(bool connected)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!connected)
                ConsoleTab.AppendLog(T("[SignalR 断开连接，尝试重连...]"), LogLevel.Warn);
        });
    }
    #endregion

    #region EULA 处理
    private void OnEulaRequired()
    {
        // SignalR 回调在后台线程，必须切换到 UI 线程弹窗
        Dispatcher.UIThread.Post(() =>
        {
            ConsoleTab.AppendLog(T("[MSLX] 检测到 EULA 未签署，请在弹窗中确认是否同意。"), LogLevel.Warn);

            DialogService.DialogManager.CreateDialog()
                .OfType(Avalonia.Controls.Notifications.NotificationType.Warning)
                .WithTitle(T("Minecraft EULA 协议"))
                .WithContent(
                    T("服务器启动需要你同意 Minecraft 最终用户许可协议（EULA）。\n\n") +
                    T("你可以在 https://aka.ms/MinecraftEULA 查看完整协议内容。\n\n") +
                    T("是否同意并继续启动？"))
                .WithActionButton(T("同意并启动"), _ => AgreeEula(), true)
                .WithActionButton(T("拒绝"), _ => { }, true)
                .TryShow();
        });
    }

    private async void AgreeEula()
    {
        var (ok, msg) = await InstanceService.SendInstanceActionAsync(
            _instanceId, "agreeEula", "true");

        if (ok)
        {
            ConsoleTab.AppendLog(T("[MSLX] 已同意 EULA，服务器将继续启动..."), LogLevel.Info);
            await RefreshInfoAsync();
        }
        else
        {
            ConsoleTab.AppendLog(T("[MSLX] EULA 操作失败: {0}", msg), LogLevel.Error);
        }
    }
    #endregion
    
    #region 按钮事件
    private async void OnControlClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ControlBtn.IsEnabled = false;
        try
        {
            if (_isRunning)
            {
                var (ok, msg) = await InstanceService.StopInstanceAsync(_instanceId);
                if (!ok)
                    ConsoleTab.AppendLog(T("[停止失败] {0}", msg), LogLevel.Error);
            }
            else
            {
                var (ok, msg) = await InstanceService.StartInstanceAsync(_instanceId);
                if (!ok)
                    ConsoleTab.AppendLog(T("[启动失败] {0}", msg), LogLevel.Error);
            }

            await Task.Delay(800);
            await RefreshInfoAsync();
        }
        finally
        {
            ControlBtn.IsEnabled = true;
        }
    }

    private async void OnBackupClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        BackupBtn.IsEnabled = false;
        try
        {
            var (ok, msg) = await InstanceService.BackupInstanceAsync(_instanceId);
            ConsoleTab.AppendLog(ok ? T("[备份已触发] {0}", msg) : T("[备份失败] {0}", msg),
                                 ok ? LogLevel.Info : LogLevel.Error);
        }
        finally
        {
            BackupBtn.IsEnabled = true;
        }
    }

    private async void CloseBtn_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        SideMenuHelper.Current.NavigateTo<InstanceListPage>();
        SideMenuHelper.Current.NavigateRemove(this);
        await UnloadAsync();
    }
    #endregion

    #region UI&其他

    // UI 同步
    private void UpdateControlState()
    {
        if (_isRunning)
        {
            StatusDot.Fill = new SolidColorBrush(Colors.LimeGreen);
            ControlBtn.Content = T("停止");
            BackupBtn.IsEnabled = true;
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(Colors.Gray);
            ControlBtn.Content = T("启动");
            BackupBtn.IsEnabled = false;
        }
    }

    // 生命周期
    /// <summary>
    /// 页面关闭时释放 SignalR 连接与远程终端。释放后页面不可再用，重新打开实例需创建新页面。
    /// </summary>
    public async Task UnloadAsync()
    {
        if (_isUnloaded) return;
        _isUnloaded = true;

        _signalR.LogReceived -= OnLogReceived;
        _signalR.ConnectionStateChanged -= OnConnectionStateChanged;
        _signalR.EulaRequired -= OnEulaRequired;
        ConsoleTab.ReleasePty();
        try
        {
            await _signalR.LeaveGroupAsync(_instanceId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[InstancePage] 离开实例组失败: {ex.Message}");
        }
        await _signalR.DisposeAsync();
    }
    #endregion
}
