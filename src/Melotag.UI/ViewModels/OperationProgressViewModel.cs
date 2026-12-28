namespace Melotag.UI.ViewModels;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Melotag.UI.Localization;

/// <summary>
/// 批量操作进度快照。任务本身只更新这里；进度弹窗和状态栏里的后台胶囊都绑定同一份状态，
/// 因此切换前台/后台不会影响任务继续执行。
/// </summary>
public sealed class OperationProgressViewModel : ObservableObject
{
    private string _title = "";
    private string _detail = "";
    private string _secondary = "";
    private int _completed;
    private int _total;
    private bool _isActive;
    private bool _isDialogOpen;

    public bool IsActive
    {
        get => _isActive;
        private set
        {
            if (_isActive == value) return;
            _isActive = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowPill));
            OnPropertyChanged(nameof(PillText));
        }
    }

    public bool IsDialogOpen
    {
        get => _isDialogOpen;
        set
        {
            if (_isDialogOpen == value) return;
            _isDialogOpen = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowPill));
            OnPropertyChanged(nameof(PillText));
        }
    }

    public bool ShowPill => IsActive && !IsDialogOpen;

    public string Title
    {
        get => _title;
        private set
        {
            if (_title == value) return;
            _title = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PillText));
        }
    }

    public string Detail
    {
        get => _detail;
        private set
        {
            if (_detail == value) return;
            _detail = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasDetail));
        }
    }

    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);

    public string Secondary
    {
        get => _secondary;
        private set
        {
            if (_secondary == value) return;
            _secondary = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSecondary));
        }
    }

    public bool HasSecondary => !string.IsNullOrWhiteSpace(Secondary);

    public int Completed
    {
        get => _completed;
        private set
        {
            if (_completed == value) return;
            _completed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Percent));
            OnPropertyChanged(nameof(PercentText));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(PillText));
        }
    }

    public int Total
    {
        get => _total;
        private set
        {
            if (_total == value) return;
            _total = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Percent));
            OnPropertyChanged(nameof(PercentText));
            OnPropertyChanged(nameof(IsIndeterminate));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(PillText));
        }
    }

    public bool IsIndeterminate => Total <= 0;

    public double Percent => Total <= 0 ? 0 : Math.Clamp(Completed * 100.0 / Total, 0, 100);

    public string PercentText => Total <= 0 ? "…" : $"{Math.Round(Percent)}%";

    public string CountText => Total <= 0
        ? ""
        : Localizer.F("Progress.Count", Completed, Total);

    public string PillText => IsActive
        ? Localizer.F("Progress.BackgroundPill", Title, Completed, Total)
        : "";

    public IRelayCommand? CancelCommand { get; private set; }

    public bool CanCancel => CancelCommand is not null;

    public void Start(string title, int total, Action cancel)
    {
        _title = title;
        _detail = "";
        _secondary = "";
        _completed = 0;
        _total = Math.Max(total, 0);
        _isDialogOpen = false;
        CancelCommand = new RelayCommand(cancel);
        IsActive = true;

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(Secondary));
        OnPropertyChanged(nameof(HasSecondary));
        OnPropertyChanged(nameof(Completed));
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(Percent));
        OnPropertyChanged(nameof(PercentText));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsDialogOpen));
        OnPropertyChanged(nameof(ShowPill));
        OnPropertyChanged(nameof(CancelCommand));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(PillText));
    }

    public void Report(int completed, string detail, string? secondary = null)
    {
        Completed = Math.Max(0, completed);
        Detail = detail;
        if (secondary is not null) Secondary = secondary;
    }

    public void Finish()
    {
        IsDialogOpen = false;
        IsActive = false;
        CancelCommand = null;
        Detail = "";
        Secondary = "";
        OnPropertyChanged(nameof(CancelCommand));
        OnPropertyChanged(nameof(CanCancel));
    }
}
