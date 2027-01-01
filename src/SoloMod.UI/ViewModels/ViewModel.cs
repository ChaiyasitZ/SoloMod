using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using SoloMod.Core.Sessions;
using SoloMod.Core.Steam;

namespace SoloMod.UI.ViewModels;

/// <summary>Everything in a view model is only used on the thread of the window.</summary>
public abstract class ViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    protected void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A button. It does nothing while it is disabled, even if something presses it.</summary>
public sealed class Command(Action execute, bool isEnabled = true) : ICommand
{
    private bool _isEnabled = isEnabled;

    public event EventHandler? CanExecuteChanged;

    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled != value)
            {
                _isEnabled = value;
                CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool CanExecute(object? parameter) => IsEnabled;

    public void Execute(object? parameter)
    {
        if (IsEnabled)
        {
            execute();
        }
    }
}

/// <summary>Questions and messages for the user. Called on the thread of the window.</summary>
public interface IUserPrompts
{
    /// <summary>Asks whether the user plays alone and offline.</summary>
    /// <param name="closed">
    /// Cancelled from any thread when the question makes no sense any more. The answer is ignored then.
    /// </param>
    Task<bool> ConfirmSinglePlayerAsync(string gameTitle, CancellationToken closed);

    void ShowProblem(string text);
}

/// <summary>What the program does with Windows. Called on the thread of the window, and must not block it.</summary>
public interface IShell
{
    bool IsElevated { get; }

    void RestartAsAdministrator();

    void OpenProfileFolder();

    void Copy(string text);
}

/// <summary>What all view models need.</summary>
/// <param name="Post">Runs an action on the thread of the window later. Can be called from any thread.</param>
internal sealed record Services(
    TrainerHost Host, GameLauncher Launcher, IUserPrompts Prompts, IShell Shell, Action<Action> Post)
{
    private readonly Lock _lock = new();
    private Task _saved = Task.CompletedTask;

    /// <summary>Complete when everything that the user chose until now is in the settings.</summary>
    public Task Saved
    {
        get
        {
            lock (_lock)
            {
                return _saved;
            }
        }
    }

    /// <summary>Works on another thread, because most of the core can take a while, and comes back with the result.</summary>
    public void Run<T>(Func<Task<T>> work, Action<T?, Exception?> done) => Task.Run(async () =>
    {
        T? result = default;
        Exception? failure = null;
        try
        {
            result = await work().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            failure = error;
        }

        Post(() => done(result, failure));
    });

    /// <summary>Like <see cref="Run{T}"/>, but one after the other, so that the last choice of the user wins.</summary>
    public void Save<T>(Func<T> save, Action<T> done)
    {
        lock (_lock)
        {
            _saved = _saved.ContinueWith(
                _ =>
                {
                    T result = save();
                    Post(() => done(result));
                },
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }
}

/// <summary>
/// Brings the current state of something to the thread of the window after it has changed. Many changes in a short time
/// become one update, and the last one is never lost.
/// </summary>
/// <param name="read">Runs on another thread.</param>
internal sealed class Feed<T>(Func<T> read, Action<T> apply, Action<Action> post)
{
    private readonly Lock _lock = new();
    private bool _running;
    private bool _changed;

    /// <summary>Can be called from any thread.</summary>
    public void Request()
    {
        lock (_lock)
        {
            if (_running)
            {
                _changed = true;
                return;
            }

            _running = true;
        }

        Start();
    }

    private void Start() => Task.Run(() =>
    {
        T value = read();
        post(() =>
        {
            try
            {
                apply(value);
            }
            finally
            {
                Finish();
            }
        });
    });

    private void Finish()
    {
        lock (_lock)
        {
            _running = _changed;
            _changed = false;
            if (!_running)
            {
                return;
            }
        }

        Start();
    }
}
