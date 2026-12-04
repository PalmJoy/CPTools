using System.Reflection;
using CPSystemMonitor.Core.Model;
using CPSystemMonitor.Platform.Input;
using SharpHook;
using SharpHook.Data;

namespace CPSystemMonitor.Desktop.Tests;

public class InputHookRecoveryTests
{
    private static void Key(SharpHookInputService service, KeyCode key, ushort rawCode, bool down, long time) =>
        typeof(SharpHookInputService).GetMethod(down ? "OnKeyPressed" : "OnKeyReleased", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(service, [null, new KeyboardHookEventArgs(new UioHookEvent
            {
                Type = down ? EventType.KeyPressed : EventType.KeyReleased,
                Time = (ulong)(1_700_000_000_000 + time),
                Keyboard = new KeyboardEventData { KeyCode = key, RawCode = rawCode },
            })]);

    private static void Pair(SharpHookInputService service, long time)
    {
        foreach (long down in new[] { time, time + 100 })
        {
            Key(service, KeyCode.VcLeftControl, 0xA2, true, down);
            Key(service, KeyCode.VcLeftControl, 0xA2, false, down + 40);
        }
    }

    [Fact]
    public void MissingReleaseOfKeyWithoutRawCodeDoesNotBlockForever()
    {
        using var service = new SharpHookInputService(isKeyPressed: _ => true);
        int fired = 0;
        service.DoubleTapped += _ => fired++;
        Key(service, KeyCode.VcA, 0, true, 0);
        Pair(service, 1_000);
        Assert.Equal(1, fired);
    }

    [Fact]
    public void ImeToggleKeyWithoutReleaseDoesNotBlockDoubleTap()
    {
        using var service = new SharpHookInputService(isKeyPressed: _ => true);
        int fired = 0;
        service.DoubleTapped += _ => fired++;
        Key(service, KeyCode.VcUndefined, 0xF3, true, 0); // 半角/全角: 押下のみ
        Pair(service, 1_000);
        Assert.Equal(OperatingSystem.IsWindows() ? 1 : 0, fired);
    }

    [Fact]
    public void PressedModifiersFollowOsStateEvenIfHookMissedRelease()
    {
        var os = KeyModifiers.None;
        using var service = new SharpHookInputService(currentModifiers: () => os);
        Key(service, KeyCode.VcLeftControl, 0xA2, true, 0);
        Assert.Equal(KeyModifiers.None, service.PressedModifiers);
        os = KeyModifiers.Ctrl;
        Assert.Equal(KeyModifiers.Ctrl, service.PressedModifiers);
    }
}
