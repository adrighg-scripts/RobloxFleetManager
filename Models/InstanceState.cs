using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace RobloxFleetManager.Models;

public enum InstanceRunStatus
{
    Stopped,
    Queued,
    Starting,
    Joining,
    InGame,
    Disconnected,
    HomeStuck,
    WaitingForInternet,
    Restarting,
    Error
}

public sealed class InstanceState : INotifyPropertyChanged
{
    private int _pid;
    private nint _hwnd;
    private InstanceRunStatus _status = InstanceRunStatus.Stopped;
    private string _statusDetail = "Idle";
    private DateTime? _startedAtUtc;
    private string _uptimeText = "--:--:--";
    private double _ramMb;
    private double _cpuPercent;
    private string _robloxVersion = "-";
    private long _placeId;
    private string _jobId = string.Empty;
    private bool _executorConnected;
    private bool _isFocused;
    private bool _desiredRunning;
    private DateTime? _lastHeartbeatUtc;
    private DateTime? _joinStartedUtc;
    private DateTime? _outageDetectedUtc;
    private DateTime? _homeWarningSinceUtc;
    private int _restartCount;
    private bool _isInGameReported;
    private string _lastErrorCode = string.Empty;
    private int _fps;

    private string _accountName = "Unknown";
    private string _alias = string.Empty;
    private string _description = string.Empty;
    private bool _hideUsernames;
    private bool _isNameRevealed;
    private ExecutorAccessMode _executorMode = ExecutorAccessMode.AllowExecutor;
    private string _groupName = "Default";
    private bool _alwaysNormalMode;
    private bool _groupNormalMode;
    private bool _isNormalWindow;
    private bool _autoRestart = true;

    public required string AccountId { get; init; }
    public string AccountName
    {
        get => _accountName;
        set
        {
            if (SetField(ref _accountName, value))
                OnPropertyChanged(nameof(VisibleAccountName));
        }
    }
    public string Alias { get => _alias; set => SetField(ref _alias, value); }
    public string Description { get => _description; set => SetField(ref _description, value); }
    public bool HideUsernames
    {
        get => _hideUsernames;
        set
        {
            if (SetField(ref _hideUsernames, value))
                OnPropertyChanged(nameof(VisibleAccountName));
        }
    }
    public bool IsNameRevealed
    {
        get => _isNameRevealed;
        set
        {
            if (SetField(ref _isNameRevealed, value))
                OnPropertyChanged(nameof(VisibleAccountName));
        }
    }
    public string CensoredAccountName => new('•', Math.Clamp(string.IsNullOrEmpty(AccountName) ? 8 : AccountName.Length, 6, 12));
    public string VisibleAccountName => (HideUsernames && !IsNameRevealed)
        ? CensoredAccountName
        : AccountName;
    public long UserId { get; set; }
    public ExecutorAccessMode ExecutorMode
    {
        get => _executorMode;
        set
        {
            if (SetField(ref _executorMode, value))
                RefreshModeBadges();
        }
    }
    public string GroupName { get => _groupName; set => SetField(ref _groupName, value); }
    public bool AlwaysNormalMode
    {
        get => _alwaysNormalMode;
        set
        {
            if (SetField(ref _alwaysNormalMode, value))
                RefreshNormalModeBadges();
        }
    }
    public bool GroupNormalMode
    {
        get => _groupNormalMode;
        set
        {
            if (SetField(ref _groupNormalMode, value))
                RefreshNormalModeBadges();
        }
    }
    public bool IsNormalWindow
    {
        get => _isNormalWindow;
        set
        {
            if (SetField(ref _isNormalWindow, value))
                RefreshNormalModeBadges();
        }
    }
    public bool AutoRestart
    {
        get => _autoRestart;
        set
        {
            if (SetField(ref _autoRestart, value))
                OnPropertyChanged(nameof(AutoRestartBadge));
        }
    }
    public string AutoRestartBadge => AutoRestart ? "Auto: ON" : "No Restart";
    public bool EffectiveAlwaysNormal => AlwaysNormalMode || GroupNormalMode;
    public string WindowModeBadge => IsNormalWindow
        ? "Normal Win"
        : (AlwaysNormalMode ? "Start: Norm" : (GroupNormalMode ? "Grp: Norm" : "Embedded"));
    public string NormalButtonText => IsNormalWindow ? "Embed" : "Normal";

    public int Pid { get => _pid; set { if (SetField(ref _pid, value)) { OnPropertyChanged(nameof(PidDisplay)); OnPropertyChanged(nameof(IsRunning)); RefreshStateCategories(); } } }
    public nint Hwnd { get => _hwnd; set => SetField(ref _hwnd, value); }
    public InstanceRunStatus Status
    {
        get => _status;
        set
        {
            if (SetField(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusDisplay));
                RefreshStateCategories();
            }
        }
    }
    public string StatusDetail { get => _statusDetail; set => SetField(ref _statusDetail, value); }
    public DateTime? StartedAtUtc { get => _startedAtUtc; set => SetField(ref _startedAtUtc, value); }
    public string UptimeText { get => _uptimeText; set => SetField(ref _uptimeText, value); }
    public double RamMb { get => _ramMb; set { if (SetField(ref _ramMb, value)) OnPropertyChanged(nameof(RamDisplay)); } }
    public double CpuPercent { get => _cpuPercent; set { if (SetField(ref _cpuPercent, value)) OnPropertyChanged(nameof(CpuDisplay)); } }
    public string RobloxVersion { get => _robloxVersion; set => SetField(ref _robloxVersion, value); }
    public long PlaceId { get => _placeId; set { if (SetField(ref _placeId, value)) OnPropertyChanged(nameof(PlaceDisplay)); } }
    public string JobId { get => _jobId; set => SetField(ref _jobId, value); }
    public bool ExecutorConnected
    {
        get => _executorConnected;
        set
        {
            if (SetField(ref _executorConnected, value))
            {
                OnPropertyChanged(nameof(ExecutorBadge));
                OnPropertyChanged(nameof(ExecutorCategory));
            }
        }
    }
    public bool IsFocused { get => _isFocused; set => SetField(ref _isFocused, value); }
    public bool DesiredRunning { get => _desiredRunning; set => SetField(ref _desiredRunning, value); }
    public DateTime? LastHeartbeatUtc { get => _lastHeartbeatUtc; set => SetField(ref _lastHeartbeatUtc, value); }
    public DateTime? JoinStartedUtc { get => _joinStartedUtc; set => SetField(ref _joinStartedUtc, value); }
    public DateTime? OutageDetectedUtc { get => _outageDetectedUtc; set => SetField(ref _outageDetectedUtc, value); }
    public DateTime? HomeWarningSinceUtc { get => _homeWarningSinceUtc; set => SetField(ref _homeWarningSinceUtc, value); }
    public int RestartCount { get => _restartCount; set => SetField(ref _restartCount, value); }
    public bool IsInGameReported { get => _isInGameReported; set => SetField(ref _isInGameReported, value); }
    public string LastErrorCode { get => _lastErrorCode; set => SetField(ref _lastErrorCode, value); }
    public int Fps { get => _fps; set => SetField(ref _fps, value); }

    // Internal CPU delta tracking
    public TimeSpan LastTotalProcessorTime { get; set; }
    public DateTime LastCpuSampleUtc { get; set; }
    public string LogFilePath { get; set; } = string.Empty;
    public long LogReadOffset { get; set; }
    public bool SoftReconnectAttempted { get; set; }
    public int ConsecutiveLaunchFailures { get; set; }
    public DateTime? RapidFailureWindowStartUtc { get; set; }
    public int RapidFailureCount { get; set; }

    public bool IsCleanIsolated => ExecutorMode == ExecutorAccessMode.CleanNeverTouch;
    public bool IsRunning => Pid > 0;
    public string StatusCategory => Status switch
    {
        InstanceRunStatus.InGame => "Online",
        InstanceRunStatus.Starting or InstanceRunStatus.Joining or InstanceRunStatus.Queued or InstanceRunStatus.Restarting => "Busy",
        InstanceRunStatus.Disconnected or InstanceRunStatus.HomeStuck or InstanceRunStatus.Error => "Error",
        InstanceRunStatus.WaitingForInternet => "Net",
        _ => "Stopped"
    };
    public string ExecutorCategory => IsCleanIsolated
        ? "Clean"
        : (ExecutorConnected ? "Connected" : (Pid > 0 ? "Waiting" : "Allowed"));
    public string WindowModeCategory => IsNormalWindow
        ? "LiveNormal"
        : (EffectiveAlwaysNormal ? "AlwaysNormal" : "Managed");
    public string PidDisplay => Pid > 0 ? Pid.ToString() : "-";
    public string RamDisplay => RamMb > 0 ? $"{RamMb:F0} MB" : "-";
    public string CpuDisplay => Pid > 0 ? $"{CpuPercent:F1}%" : "-";
    public string PlaceDisplay => PlaceId > 0 ? PlaceId.ToString() : "-";
    public string StatusDisplay => Status switch
    {
        InstanceRunStatus.InGame => "In-Game",
        InstanceRunStatus.WaitingForInternet => "Waiting Net",
        InstanceRunStatus.HomeStuck => "Home Stuck",
        _ => Status.ToString()
    };

    public static string ActiveExecutorLabel { get; set; } = "Executor";

    public string ExecutorBadge => IsCleanIsolated
        ? "CLEAN / NO EXEC"
        : (ExecutorConnected ? $"{ActiveExecutorLabel} OK" : (Pid > 0 ? "Waiting Bridge" : "Allowed"));

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    public void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public void RefreshModeBadges()
    {
        OnPropertyChanged(nameof(IsCleanIsolated));
        OnPropertyChanged(nameof(ExecutorBadge));
        OnPropertyChanged(nameof(ExecutorCategory));
        RefreshNormalModeBadges();
    }

    public void RefreshNormalModeBadges()
    {
        OnPropertyChanged(nameof(EffectiveAlwaysNormal));
        OnPropertyChanged(nameof(WindowModeBadge));
        OnPropertyChanged(nameof(NormalButtonText));
        OnPropertyChanged(nameof(WindowModeCategory));
    }

    private void RefreshStateCategories()
    {
        OnPropertyChanged(nameof(StatusCategory));
        OnPropertyChanged(nameof(ExecutorCategory));
        OnPropertyChanged(nameof(ExecutorBadge));
        OnPropertyChanged(nameof(WindowModeCategory));
    }
}
