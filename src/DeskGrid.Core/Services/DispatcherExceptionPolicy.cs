using System.Reflection;

namespace DeskGrid.Core.Services;

/// <summary>
/// Severity tier for an unhandled WPF dispatcher exception.
/// </summary>
public enum DispatcherExceptionSeverity
{
    /// <summary>
    /// Localized, recoverable UI or user-file operation error that does not compromise
    /// process integrity or system shell state. Log and notify the user without stopping
    /// background services or restoring native desktop icons / taskbar.
    /// </summary>
    RecoverableUi,

    /// <summary>
    /// Fatal, unknown, system-integration, or repeated burst exception. Stop background
    /// guards and restore native desktop icons and taskbar to protect system state.
    /// </summary>
    FatalOrUnknown
}

/// <summary>
/// Conservative classifier for unhandled WPF UI-thread exceptions.
/// Defaults to <see cref="DispatcherExceptionSeverity.FatalOrUnknown"/> so crash recovery
/// is never weakened; only a narrow allowlist of localized WPF visual/UI errors and user-file
/// I/O errors are classified as <see cref="DispatcherExceptionSeverity.RecoverableUi"/>.
/// </summary>
public static class DispatcherExceptionPolicy
{
    private static readonly string[] WpfAssemblySources =
    [
        "PresentationCore",
        "PresentationFramework",
        "WindowsBase",
        "UIAutomationProvider",
        "UIAutomationTypes",
        "UIAutomationClient"
    ];

    public static DispatcherExceptionSeverity Classify(Exception? exception)
    {
        if (exception is null)
            return DispatcherExceptionSeverity.FatalOrUnknown;

        var unwrapped = UnwrapTargetInvocation(exception);

        if (unwrapped is AggregateException aggregate)
        {
            var flattened = aggregate.Flatten();
            if (flattened.InnerExceptions.Count == 0)
                return DispatcherExceptionSeverity.FatalOrUnknown;

            foreach (var inner in flattened.InnerExceptions)
            {
                if (Classify(inner) != DispatcherExceptionSeverity.RecoverableUi)
                    return DispatcherExceptionSeverity.FatalOrUnknown;
            }

            return DispatcherExceptionSeverity.RecoverableUi;
        }

        if (IsAlwaysFatal(unwrapped))
            return DispatcherExceptionSeverity.FatalOrUnknown;

        // Localized file-system I/O errors during user interactions do not corrupt shell/taskbar state.
        if (unwrapped is IOException or UnauthorizedAccessException)
            return DispatcherExceptionSeverity.RecoverableUi;

        // Conservative WPF UI allowlist: visual tree / layout / collection index / operation mismatches
        // raised directly by WPF framework assemblies (excluding ArgumentNullException, NullReferenceException,
        // ObjectDisposedException, XamlParseException, Win32Exception, COMException, etc.).
        if (IsWpfUiOrigin(unwrapped) && IsRecoverableWpfExceptionType(unwrapped))
            return DispatcherExceptionSeverity.RecoverableUi;

        return DispatcherExceptionSeverity.FatalOrUnknown;
    }

    private static Exception UnwrapTargetInvocation(Exception exception)
    {
        var current = exception;
        var depth = 0;
        while (current is TargetInvocationException tie && tie.InnerException is not null && depth < 8)
        {
            current = tie.InnerException;
            depth++;
        }

        return current;
    }

    private static bool IsAlwaysFatal(Exception ex) =>
        ex is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or BadImageFormatException
            or AppDomainUnloadedException
            or TypeInitializationException
            or InsufficientExecutionStackException
            or ThreadAbortException
            or System.Runtime.InteropServices.SEHException;

    private static bool IsRecoverableWpfExceptionType(Exception ex)
    {
        var type = ex.GetType();
        return type == typeof(ArgumentException)
            || type == typeof(ArgumentOutOfRangeException)
            || type == typeof(InvalidOperationException);
    }

    private static bool IsWpfUiOrigin(Exception ex)
    {
        var source = ex.Source;
        if (!string.IsNullOrWhiteSpace(source))
        {
            for (var i = 0; i < WpfAssemblySources.Length; i++)
            {
                if (string.Equals(source, WpfAssemblySources[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        var declaringNamespace = ex.TargetSite?.DeclaringType?.Namespace;
        if (!string.IsNullOrWhiteSpace(declaringNamespace) &&
            (string.Equals(declaringNamespace, "System.Windows", StringComparison.Ordinal) ||
             declaringNamespace.StartsWith("System.Windows.", StringComparison.Ordinal)))
        {
            return true;
        }

        return false;
    }
}

/// <summary>
/// Stateful wrapper over <see cref="DispatcherExceptionPolicy"/> that escalates repeated
/// recoverable UI exceptions occurring within a short burst window to
/// <see cref="DispatcherExceptionSeverity.FatalOrUnknown"/> so a wedged UI loop still
/// triggers system-state protection.
/// </summary>
public sealed class DispatcherExceptionClassifier
{
    public const int DefaultBurstThreshold = 3;
    public const long DefaultBurstWindowMs = 10_000;

    private readonly int _burstThreshold;
    private readonly long _burstWindowMs;
    private readonly Queue<long> _recentRecoverableTicks = new();
    private readonly object _sync = new();

    public DispatcherExceptionClassifier(
        int burstThreshold = DefaultBurstThreshold,
        long burstWindowMs = DefaultBurstWindowMs)
    {
        _burstThreshold = Math.Max(1, burstThreshold);
        _burstWindowMs = Math.Max(1, burstWindowMs);
    }

    public DispatcherExceptionSeverity Evaluate(Exception? exception, long nowTickMs)
    {
        var baseSeverity = DispatcherExceptionPolicy.Classify(exception);
        if (baseSeverity != DispatcherExceptionSeverity.RecoverableUi)
            return DispatcherExceptionSeverity.FatalOrUnknown;

        lock (_sync)
        {
            var cutoff = nowTickMs - _burstWindowMs;
            while (_recentRecoverableTicks.Count > 0 && _recentRecoverableTicks.Peek() < cutoff)
                _recentRecoverableTicks.Dequeue();

            _recentRecoverableTicks.Enqueue(nowTickMs);
            if (_recentRecoverableTicks.Count >= _burstThreshold)
                return DispatcherExceptionSeverity.FatalOrUnknown;

            return DispatcherExceptionSeverity.RecoverableUi;
        }
    }
}
