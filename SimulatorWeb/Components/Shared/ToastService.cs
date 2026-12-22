namespace SimulatorWeb.Components.Shared;

public enum ToastKind { Success, Error, Info }

public sealed record Toast(Guid Id, string Message, ToastKind Kind);

/// <summary>
/// 操作結果的提示訊息（每個瀏覽器連線各自一份），顯示幾秒後自動消失。
/// </summary>
public sealed class ToastService
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(3.5);
    private readonly List<Toast> _items = [];

    public event Action? Changed;

    public IReadOnlyList<Toast> Items
    {
        get { lock (_items) return [.. _items]; }
    }

    public void Success(string message) => Show(message, ToastKind.Success);
    public void Error(string message) => Show(message, ToastKind.Error);
    public void Info(string message) => Show(message, ToastKind.Info);

    public void Dismiss(Guid id)
    {
        lock (_items) _items.RemoveAll(t => t.Id == id);
        Changed?.Invoke();
    }

    private void Show(string message, ToastKind kind)
    {
        var toast = new Toast(Guid.NewGuid(), message, kind);
        lock (_items)
        {
            _items.Add(toast);
            if (_items.Count > 4) _items.RemoveAt(0); // 最多同時顯示 4 則
        }
        Changed?.Invoke();
        _ = Task.Delay(Duration).ContinueWith(_ => Dismiss(toast.Id));
    }
}
