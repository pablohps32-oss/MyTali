using System.Reflection;

namespace Thalita.UI;

/// <summary>
/// Pins GPU-window cleanup to the single Window.Closed path in Vortice.Wpf 3.8.3.
/// That package version registers its non-idempotent EndD3D cleanup for both
/// DrawingSurface.Unloaded and Window.Closed. The GPU test window is one-shot,
/// so Window.Closed remains the owner after this guard removes only the redundant
/// DrawingSurface.Unloaded callback.
/// </summary>
internal static class VorticeWpfLifecycleGuard
{
    internal static bool DetachUnloadedCleanup(object surface)
    {
        ArgumentNullException.ThrowIfNull(surface);

        Type surfaceType = surface.GetType();
        EventInfo? unloadedEvent = surfaceType.GetEvent("Unloaded", BindingFlags.Instance | BindingFlags.Public);
        Type? handlerType = unloadedEvent?.EventHandlerType;
        MethodInfo? onUnloaded = FindInstanceMethod(surfaceType, "OnUnloaded", handlerType);
        if (unloadedEvent is null || handlerType is null || onUnloaded is null)
            return false;

        Delegate? callback = Delegate.CreateDelegate(handlerType, surface, onUnloaded, throwOnBindFailure: false);
        if (callback is null)
            return false;

        unloadedEvent.RemoveEventHandler(surface, callback);
        return true;
    }

    private static MethodInfo? FindInstanceMethod(Type type, string name, Type? delegateType)
    {
        if (delegateType is null) return null;
        MethodInfo? invoke = delegateType.GetMethod("Invoke");
        Type[]? parameters = invoke?.GetParameters().Select(parameter => parameter.ParameterType).ToArray();
        if (parameters is null) return null;

        for (Type? current = type; current is not null; current = current.BaseType)
        {
            MethodInfo? method = current.GetMethod(name,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                binder: null, types: parameters, modifiers: null);
            if (method is not null && method.ReturnType == invoke!.ReturnType)
                return method;
        }
        return null;
    }
}
