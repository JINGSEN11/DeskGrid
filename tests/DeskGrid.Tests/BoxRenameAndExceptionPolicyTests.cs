using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Markup;
using DeskGrid.Core.Services;

namespace DeskGrid.Tests;

public sealed class BoxRenameAndExceptionPolicyTests
{
    [TestFact]
    public void RefreshDeferral_AllowsImmediateRefreshWhenIdle()
    {
        var sm = new BoxRefreshDeferralStateMachine();

        AssertEx.False(sm.IsDragging);
        AssertEx.False(sm.IsRenaming);
        AssertEx.False(sm.IsDeferred);
        AssertEx.False(sm.HasPendingRefresh);

        AssertEx.True(sm.TryBeginRefresh(), "Idle state should execute refresh immediately.");
        AssertEx.False(sm.HasPendingRefresh);
    }

    [TestFact]
    public void RefreshDeferral_DefersAndCoalescesWatcherRefreshesDuringRename()
    {
        var sm = new BoxRefreshDeferralStateMachine();

        sm.BeginRename();
        AssertEx.True(sm.IsRenaming);
        AssertEx.True(sm.IsDeferred);

        // Multiple FileSystemWatcher / icon-invalidation refreshes during rename must defer and coalesce.
        AssertEx.False(sm.TryBeginRefresh(), "First refresh during rename must be deferred.");
        AssertEx.False(sm.TryBeginRefresh(), "Second refresh during rename must stay deferred.");
        AssertEx.True(sm.HasPendingRefresh);

        AssertEx.True(sm.EndRename(forceRefresh: false), "Pending watcher refresh must run once after rename ends.");
        AssertEx.False(sm.IsRenaming);
        AssertEx.False(sm.IsDeferred);
        AssertEx.False(sm.HasPendingRefresh);

        // Next refresh executes immediately.
        AssertEx.True(sm.TryBeginRefresh());
    }

    [TestFact]
    public void RefreshDeferral_EndRenameForceRefreshTriggersRebuildEvenWithoutExternalWatcher()
    {
        var sm = new BoxRefreshDeferralStateMachine();

        sm.BeginRename();
        AssertEx.False(sm.HasPendingRefresh);

        // Commit or cancel (Enter / LostFocus / Escape) requests one post-rename rebuild.
        AssertEx.True(sm.EndRename(forceRefresh: true), "Force refresh after rename should trigger one rebuild.");
        AssertEx.False(sm.IsRenaming);
        AssertEx.False(sm.HasPendingRefresh);

        // Without forceRefresh and without deferred watcher events, no extra refresh is required.
        sm.BeginRename();
        AssertEx.False(sm.EndRename(forceRefresh: false));
    }

    [TestFact]
    public void RefreshDeferral_DragAndRenameOverlapWaitsUntilAllGuardsComplete()
    {
        var sm = new BoxRefreshDeferralStateMachine();

        sm.BeginDrag();
        sm.BeginRename();
        AssertEx.False(sm.TryBeginRefresh());
        AssertEx.True(sm.HasPendingRefresh);

        // Ending rename while drag is still active must NOT fire refresh yet.
        AssertEx.False(sm.EndRename(forceRefresh: true), "Refresh must stay deferred while drag is still active.");
        AssertEx.True(sm.IsDragging);
        AssertEx.True(sm.HasPendingRefresh);

        // Ending drag now flushes the coalesced refresh once.
        AssertEx.True(sm.EndDrag(), "Final guard completion must trigger the coalesced refresh.");
        AssertEx.False(sm.IsDeferred);
        AssertEx.False(sm.HasPendingRefresh);
    }

    [TestFact]
    public void RefreshDeferral_DragMarkPendingAndReset()
    {
        var sm = new BoxRefreshDeferralStateMachine();

        sm.BeginDrag();
        sm.MarkRefreshPending();
        AssertEx.True(sm.HasPendingRefresh);
        AssertEx.True(sm.EndDrag());
        AssertEx.False(sm.HasPendingRefresh);

        sm.BeginDrag();
        sm.BeginRename();
        sm.MarkRefreshPending();
        sm.Reset();

        AssertEx.False(sm.IsDragging);
        AssertEx.False(sm.IsRenaming);
        AssertEx.False(sm.IsDeferred);
        AssertEx.False(sm.HasPendingRefresh);
    }

    [TestFact]
    public void WpfStackPanelReplace_RemoveAtInsertSucceedsAndDirectIndexerErrorIsClassifiedRecoverable()
    {
        Exception? directIndexerException = null;
        Exception? removeInsertException = null;
        string? replacedChildTypeName = null;

        RunOnStaThread(() =>
        {
            var stack = new StackPanel();
            stack.Children.Add(new Grid());
            stack.Children.Add(new TextBlock { Text = "old.txt" });

            try
            {
                stack.Children[1] = new TextBox { Text = "new.txt" };
            }
            catch (Exception ex)
            {
                directIndexerException = ex;
            }

            try
            {
                var editor = new TextBox { Text = "new.txt" };
                stack.Children.RemoveAt(1);
                stack.Children.Insert(1, editor);
                replacedChildTypeName = stack.Children[1].GetType().Name;
            }
            catch (Exception ex)
            {
                removeInsertException = ex;
            }
        });

        AssertEx.True(directIndexerException is ArgumentException,
            "WPF UIElementCollection indexer overwrite should throw ArgumentException.");
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi,
            DispatcherExceptionPolicy.Classify(directIndexerException),
            "Real WPF visual-tree ArgumentException must classify as RecoverableUi.");

        AssertEx.True(removeInsertException is null,
            $"RemoveAt + Insert must succeed without throwing, got: {removeInsertException}");
        AssertEx.Equal(nameof(TextBox), replacedChildTypeName);
    }

    [TestFact]
    public void DispatcherExceptionPolicy_ClassifiesAllowlistedWpfAndIoExceptionsAsRecoverable()
    {
        var wpfArg = new ArgumentException("index in use") { Source = "PresentationCore" };
        var wpfRange = new ArgumentOutOfRangeException("index") { Source = "PresentationFramework" };
        var wpfInvalidOp = new InvalidOperationException("visual tree mismatch") { Source = "WindowsBase" };
        var ioEx = new IOException("file locked");
        var fileNotFound = new FileNotFoundException("missing", "test.txt");
        var unauth = new UnauthorizedAccessException("access denied");

        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(wpfArg));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(wpfRange));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(wpfInvalidOp));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(ioEx));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(fileNotFound));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(unauth));
    }

    [TestFact]
    public void DispatcherExceptionPolicy_DefaultsFatalOrUnknownForNonAllowlistedAndCriticalExceptions()
    {
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(null));

        // Non-WPF origin must remain FatalOrUnknown even for ArgumentException / InvalidOperationException
        var appArg = new ArgumentException("bad state") { Source = "DeskGrid.App" };
        var win32InvalidOp = new InvalidOperationException("shell hook broken") { Source = "DeskGrid.Win32" };
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(appArg));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(win32InvalidOp));

        // Excluded exception types even if sourced from WPF assemblies
        var wpfArgNull = new ArgumentNullException("param") { Source = "PresentationFramework" };
        var wpfDisposed = new ObjectDisposedException("window") { Source = "PresentationFramework" };
        var wpfNullRef = new NullReferenceException("null") { Source = "PresentationCore" };
        var wpfXaml = new XamlParseException("bad xaml") { Source = "PresentationFramework" };
        var win32Ex = new Win32Exception(5);
        var comEx = new COMException("COM failure");
        var oom = new OutOfMemoryException();
        var typeInit = new TypeInitializationException("Foo", new InvalidOperationException("boom"));

        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(wpfArgNull));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(wpfDisposed));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(wpfNullRef));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(wpfXaml));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(win32Ex));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(comEx));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(oom));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(typeInit));
    }

    [TestFact]
    public void DispatcherExceptionPolicy_HandlesTargetInvocationAndAggregateExceptions()
    {
        var wpfArg = new ArgumentException("visual child") { Source = "PresentationCore" };
        var wrappedRecoverable = new TargetInvocationException(wpfArg);
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(wrappedRecoverable));

        var wrappedFatal = new TargetInvocationException(new NullReferenceException("boom"));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(wrappedFatal));

        var allRecoverableAgg = new AggregateException(wpfArg, new IOException("locked"));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, DispatcherExceptionPolicy.Classify(allRecoverableAgg));

        var mixedAgg = new AggregateException(wpfArg, new NullReferenceException("boom"));
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(mixedAgg));

        var emptyAgg = new AggregateException();
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, DispatcherExceptionPolicy.Classify(emptyAgg));
    }

    [TestFact]
    public void DispatcherExceptionClassifier_EscalatesBurstWithinWindowAndRecoversAfterWindowExpires()
    {
        var classifier = new DispatcherExceptionClassifier(burstThreshold: 3, burstWindowMs: 10_000);
        var recoverable = new ArgumentException("visual child") { Source = "PresentationCore" };

        // 1st and 2nd within window remain RecoverableUi
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, classifier.Evaluate(recoverable, nowTickMs: 1_000));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, classifier.Evaluate(recoverable, nowTickMs: 5_000));

        // 3rd within 10s window escalates to FatalOrUnknown
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, classifier.Evaluate(recoverable, nowTickMs: 9_000));

        // After the 10s window expires, isolated recoverable errors are accepted again
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, classifier.Evaluate(recoverable, nowTickMs: 25_000));
        AssertEx.Equal(DispatcherExceptionSeverity.RecoverableUi, classifier.Evaluate(recoverable, nowTickMs: 30_000));

        // Fatal exception always returns FatalOrUnknown immediately
        var fatal = new NullReferenceException("unexpected");
        AssertEx.Equal(DispatcherExceptionSeverity.FatalOrUnknown, classifier.Evaluate(fatal, nowTickMs: 50_000));
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
            throw new InvalidOperationException("STA test thread failed.", captured);
    }
}
