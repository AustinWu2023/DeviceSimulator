using Microsoft.AspNetCore.Components;

namespace SimulatorWeb.Components.Shared;

/// <summary>每秒自動更新的頁面（Template Method）：頁面只需實作 <see cref="Refresh"/> 讀取最新資料</summary>
public abstract class LivePageBase : ComponentBase, IDisposable
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan HighlightDuration = TimeSpan.FromSeconds(2);

    private Timer? _refreshTimer;

    /// <summary>剛新增或儲存的項目，短暫標示讓使用者知道改了哪一個</summary>
    protected Guid? HighlightId { get; private set; }

    /// <summary>重新讀取要顯示的資料，也會看到其他使用者或 API 的操作</summary>
    protected abstract void Refresh();

    /// <summary>每次自動更新後、重繪前要額外做的事</summary>
    protected virtual Task OnRefreshedAsync() => Task.CompletedTask;

    protected override void OnInitialized()
    {
        Refresh();
        _refreshTimer = new Timer(_ => InvokeAsync(async () =>
        {
            Refresh();
            await OnRefreshedAsync();
            StateHasChanged();
        }), null, RefreshInterval, RefreshInterval);
    }

    protected void Highlight(Guid id)
    {
        HighlightId = id;
        _ = Task.Delay(HighlightDuration).ContinueWith(_ => InvokeAsync(() =>
        {
            if (HighlightId == id) HighlightId = null;
            StateHasChanged();
        }));
    }

    public void Dispose()
    {
        _refreshTimer?.Dispose();
        GC.SuppressFinalize(this);
    }
}
