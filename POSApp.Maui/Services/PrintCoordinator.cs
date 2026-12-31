using System.Threading;

namespace POSApp.Maui.Services;

/// <summary>
/// Tracks the currently active printable screen's print action so global Cmd+P / Ctrl+P
/// invokes the context-appropriate print job.
/// </summary>
public sealed class PrintCoordinator
{
    private readonly object _sync = new();
    private readonly List<Registration> _stack = [];

    private sealed class Registration(Func<Task> action, string label) : IDisposable
    {
        public Func<Task> Action { get; } = action;
        public string Label { get; } = label;
        public bool Disposed { get; set; }

        public Action? OnDispose { get; set; }

        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            OnDispose?.Invoke();
        }
    }

    public string? PrintLabel
    {
        get
        {
            lock (_sync)
            {
                return _stack.Count > 0 ? _stack[^1].Label : null;
            }
        }
    }

    public Func<Task>? PrintAction
    {
        get
        {
            lock (_sync)
            {
                return _stack.Count > 0 ? _stack[^1].Action : null;
            }
        }
    }

    public bool HasActivePrintAction
    {
        get
        {
            lock (_sync)
            {
                return _stack.Count > 0;
            }
        }
    }

    public IDisposable Register(Func<Task> action, string label)
    {
        ArgumentNullException.ThrowIfNull(action);
        var reg = new Registration(action, label ?? "Document");
        reg.OnDispose = () =>
        {
            lock (_sync)
            {
                _stack.Remove(reg);
            }
        };

        lock (_sync)
        {
            _stack.Add(reg);
        }

        return reg;
    }

    public async Task<bool> InvokeAsync()
    {
        Func<Task>? action;
        lock (_sync)
        {
            action = _stack.Count > 0 ? _stack[^1].Action : null;
        }

        if (action is null)
        {
            return false;
        }

        await action().ConfigureAwait(false);
        return true;
    }
}
