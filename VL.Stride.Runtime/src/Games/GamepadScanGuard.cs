using System;
using System.Collections.Specialized;
using System.Reflection;
using Stride.Core.Collections;
using Stride.Input;

namespace VL.Stride.Games
{
    /// <summary>
    /// On Windows the InputManager of Stride 4.3 always adds a DirectInput source, whose scan asks WMI for the XInput devices. Where WMI is
    /// refused (an AppContainer sandbox) that throws a CimException, which Stride does not catch: the input system, and with it the game,
    /// fails to initialize. This forwards the InputManager's own handler of its sources and, only when adding the DirectInput source fails
    /// so, drops that source: the game runs without DirectInput gamepads. Remove it once the Stride vvvv uses catches the failure in
    /// InputSourceWindowsDirectInput.Scan itself (Stride 4.4 does).
    /// </summary>
    static class GamepadScanGuard
    {
        const string DirectInputSource = "Stride.Input.InputSourceWindowsDirectInput";
        const string WmiRefused = "Microsoft.Management.Infrastructure.CimException";

        public static void Install(InputManager input)
        {
            var method = typeof(InputManager).GetMethod("SourcesOnCollectionChanged", BindingFlags.NonPublic | BindingFlags.Instance);
            if (method is null)
                return; // Stride changed: nothing to guard
            var forward = (EventHandler<TrackingCollectionChangedEventArgs>)Delegate.CreateDelegate(
                typeof(EventHandler<TrackingCollectionChangedEventArgs>), input, method, throwOnBindFailure: false);
            if (forward is null)
                return;

            IInputSource failed = null;
            input.Sources.CollectionChanged -= forward;
            input.Sources.CollectionChanged += (sender, e) =>
            {
                if (e.Item is IInputSource source && source.GetType().FullName == DirectInputSource)
                {
                    if (e.Action == NotifyCollectionChangedAction.Add)
                    {
                        try
                        {
                            forward(sender, e);
                        }
                        catch (Exception exception) when (exception.GetType().FullName == WmiRefused)
                        {
                            failed = source;
                            input.Sources.Remove(source);
                        }
                        return;
                    }
                    if (e.Action == NotifyCollectionChangedAction.Remove && ReferenceEquals(source, failed))
                    {
                        // The InputManager never finished adding it, so it has nothing to undo
                        failed = null;
                        try { source.Dispose(); } catch { }
                        return;
                    }
                }
                forward(sender, e);
            };
        }
    }
}
