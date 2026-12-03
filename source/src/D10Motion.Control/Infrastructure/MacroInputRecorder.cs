// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Diagnostics;
using System.Runtime.InteropServices;
using D10Motion.Protocol.Contracts;

namespace D10MotionControl.Infrastructure;

internal sealed record MacroCapturedInputEvent(
    long QpcTicks,
    MacroStepTargetKind TargetKind,
    VirtualGamepadButton Button,
    VirtualGamepadTrigger Trigger,
    VirtualKeyboardKey Key,
    VirtualMouseAction MouseAction,
    bool IsDown);

internal readonly record struct MacroCaptureExclusionRect(int Left, int Top, int Right, int Bottom)
{
    internal bool Contains(int x, int y) => x >= Left && x <= Right && y >= Top && y <= Bottom;
}

internal sealed class MacroInputRecorder : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmMButtonDown = 0x0207;
    private const int WmMButtonUp = 0x0208;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;
    private const uint LlkhfInjected = 0x00000010;
    private const uint LlkhfExtended = 0x00000001;
    private const uint LlmhfInjected = 0x00000001;
    private const uint WmQuit = 0x0012;
    private const uint PmNoRemove = 0x0000;

    private readonly object _gate = new();
    private readonly List<MacroCapturedInputEvent> _events = new();
    private readonly HashSet<VirtualKeyboardKey> _pressedKeys = new();
    private readonly HashSet<VirtualMouseAction> _pressedMouseButtons = new();
    // Raw virtual-key ownership is separate from schema mapping. It preserves edge ownership
    // across modal UI transitions even for physical keys that are swallowed but not recordable.
    private readonly HashSet<uint> _sessionOwnedVirtualKeys = new();
    private readonly HashSet<uint> _modalPassthroughVirtualKeys = new();
    private readonly HashSet<uint> _modalSuppressedVirtualKeys = new();
    // Keys already physically held before exclusive activation keep their matching Up passthrough.
    private readonly HashSet<uint> _preExistingVirtualKeys = new();
    private readonly HookProc _keyboardProc;
    private readonly HookProc _mouseProc;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private Thread? _hookThread;
    private ManualResetEventSlim? _hookReady;
    private Exception? _hookStartError;
    private volatile uint _hookThreadId;
    private volatile bool _running;
    private volatile bool _suppressPhysicalKeyboardOutput;
    private volatile bool _modalKeyboardUiPassthrough;
    private MacroCaptureExclusionRect? _mouseExclusion;
    private uint _hookTimeOriginMilliseconds;
    private long _hookTimeOriginQpc;
    private uint _exclusiveActivationMilliseconds;
    private long _exclusiveActivationQpc;
    private volatile bool _arming;
    private volatile bool _stopRequested;
    private volatile string? _lastHealthError;

    internal MacroInputRecorder()
    {
        _keyboardProc = KeyboardHookProc;
        _mouseProc = MouseHookProc;
    }

    internal bool IsRunning => _running;
    internal string? LastHealthError => _lastHealthError;
    internal long ExclusiveActivatedQpc => Volatile.Read(ref _exclusiveActivationQpc);

    internal int EventCount
    {
        get
        {
            lock (_gate)
            {
                return _events.Count;
            }
        }
    }

    internal void SetModalKeyboardUiPassthrough(bool enabled)
    {
        // Used only while an owned modal confirmation dialog is open during recording.
        // Keyboard events destined for this process must reach that dialog (not the macro),
        // while keyboard input aimed at other applications remains swallowed.
        _modalKeyboardUiPassthrough = enabled;
    }

    internal void Start(
        MacroCaptureExclusionRect? mouseExclusion = null,
        bool suppressPhysicalKeyboardOutput = false)
    {
        if (_running || _arming || _hookThread is not null)
        {
            return;
        }

        lock (_gate)
        {
            _events.Clear();
            _pressedKeys.Clear();
            _pressedMouseButtons.Clear();
            _sessionOwnedVirtualKeys.Clear();
            _modalPassthroughVirtualKeys.Clear();
            _modalSuppressedVirtualKeys.Clear();
            _preExistingVirtualKeys.Clear();
        }
        _lastHealthError = null;
        _hookStartError = null;
        _stopRequested = false;
        Volatile.Write(ref _exclusiveActivationQpc, 0);
        _mouseExclusion = mouseExclusion;
        _suppressPhysicalKeyboardOutput = suppressPhysicalKeyboardOutput;

        var ready = new ManualResetEventSlim(false);
        _hookReady = ready;
        var hookThread = new Thread(() => HookThreadMain(ready))
        {
            IsBackground = true,
            Name = "D10 Macro Input Hook"
        };
        _hookThread = hookThread;
        hookThread.Start();

        if (!ready.Wait(TimeSpan.FromSeconds(2)))
        {
            AppendHealthError("键盘/鼠标 Hook 专用线程启动超时。");
            Stop();
            throw new InvalidOperationException("无法启动键盘/鼠标录制钩子线程。");
        }
        if (_hookStartError is Exception startError)
        {
            Stop();
            throw new InvalidOperationException("无法安装键盘/鼠标录制钩子。", startError);
        }
    }

    private void HookThreadMain(ManualResetEventSlim ready)
    {
        try
        {
            _hookThreadId = GetCurrentThreadId();
            _ = PeekMessage(out _, IntPtr.Zero, 0, 0, PmNoRemove); // force a thread message queue before Start returns
            if (_stopRequested)
            {
                return;
            }
            _hookTimeOriginMilliseconds = unchecked((uint)Environment.TickCount64);
            _hookTimeOriginQpc = Stopwatch.GetTimestamp();

            // Hooks are installed before the held-key snapshot. Pre-activation callbacks are
            // always passed through and are classified by their native event timestamp.
            _arming = true;
            IntPtr module = GetModuleHandle(null);
            _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, module, 0);
            _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseProc, module, 0);
            if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
            {
                throw new InvalidOperationException($"SetWindowsHookEx 失败，Win32={Marshal.GetLastWin32Error()}");
            }
            if (_stopRequested)
            {
                return;
            }

            lock (_gate)
            {
                for (uint virtualKey = 1; virtualKey < 255; virtualKey++)
                {
                    if ((GetAsyncKeyState((int)virtualKey) & 0x8000) != 0)
                    {
                        _preExistingVirtualKeys.Add(virtualKey);
                    }
                }
                _exclusiveActivationMilliseconds = unchecked((uint)Environment.TickCount64);
                Volatile.Write(ref _exclusiveActivationQpc, HookTimeToQpc(_exclusiveActivationMilliseconds));
                _running = true;
                _arming = false;
            }
            ready.Set();

            int getMessageResult;
            while ((getMessageResult = GetMessage(out NativeMessage message, IntPtr.Zero, 0, 0)) > 0)
            {
                _ = TranslateMessage(ref message);
                _ = DispatchMessage(ref message);
            }
            if (getMessageResult < 0)
            {
                AppendHealthError($"Hook 消息循环异常退出，Win32={Marshal.GetLastWin32Error()}");
            }
        }
        catch (Exception ex)
        {
            _hookStartError = ex;
            AppendHealthError(ex.Message);
            if (!ready.IsSet)
            {
                ready.Set();
            }
        }
        finally
        {
            _running = false;
            _arming = false;
            UnhookOnOwnerThread();
            _hookThreadId = 0;
            if (!ready.IsSet)
            {
                ready.Set();
            }
        }
    }

    internal IReadOnlyList<MacroCapturedInputEvent> Snapshot()
    {
        lock (_gate)
        {
            return _events.ToArray();
        }
    }

    internal IReadOnlyList<MacroCapturedInputEvent> StopAndSnapshot()
    {
        Stop();
        return Snapshot();
    }

    internal void FailOpenForLifecycle()
    {
        // Suspend/fatal lifecycle notifications must never wait for the hook thread before physical
        // keyboard input is released. Disable suppression first, then ask the owner thread to quit.
        // Ordinary Stop()/Dispose still joins and completes resource cleanup.
        _stopRequested = true;
        _suppressPhysicalKeyboardOutput = false;
        _modalKeyboardUiPassthrough = false;
        _running = false;
        _arming = false;

        Thread? hookThread = _hookThread;
        uint hookThreadId = _hookThreadId;
        if (hookThread is not null && hookThread.IsAlive && hookThreadId != 0 &&
            !PostThreadMessage(hookThreadId, WmQuit, UIntPtr.Zero, IntPtr.Zero))
        {
            AppendHealthError($"Hook 线程停止消息发送失败，Win32={Marshal.GetLastWin32Error()}");
        }
    }

    private void Stop()
    {
        FailOpenForLifecycle();

        Thread? hookThread = _hookThread;
        if (hookThread is not null && hookThread.IsAlive &&
            !ReferenceEquals(Thread.CurrentThread, hookThread) &&
            !hookThread.Join(TimeSpan.FromSeconds(2)))
        {
            AppendHealthError("Hook 专用线程停止超时。");
        }

        if (hookThread is null || !hookThread.IsAlive)
        {
            _hookThread = null;
            _hookReady?.Dispose();
            _hookReady = null;
        }
    }

    private void UnhookOnOwnerThread()
    {
        if (_keyboardHook != IntPtr.Zero)
        {
            if (!UnhookWindowsHookEx(_keyboardHook))
            {
                AppendHealthError($"键盘 Hook 卸载失败，Win32={Marshal.GetLastWin32Error()}");
            }
            _keyboardHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            if (!UnhookWindowsHookEx(_mouseHook))
            {
                AppendHealthError($"鼠标 Hook 卸载失败，Win32={Marshal.GetLastWin32Error()}");
            }
            _mouseHook = IntPtr.Zero;
        }
    }

    private void AppendHealthError(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            return;
        }
        string? current = _lastHealthError;
        _lastHealthError = string.IsNullOrWhiteSpace(current) ? error : current + "；" + error;
    }

    private IntPtr KeyboardHookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (_running || _arming))
        {
            int message = unchecked((int)(long)wParam);
            bool? down = message switch
            {
                WmKeyDown or WmSysKeyDown => true,
                WmKeyUp or WmSysKeyUp => false,
                _ => null
            };
            if (down is bool isDown)
            {
                KbdLlHookStruct data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                bool physical = (data.Flags & LlkhfInjected) == 0;
                if (physical)
                {
                    bool armingEvent = _arming || HookEventAtOrBefore(data.Time, _exclusiveActivationMilliseconds);
                    if (armingEvent)
                    {
                        lock (_gate)
                        {
                            if (isDown)
                            {
                                _preExistingVirtualKeys.Add(data.VirtualKey);
                            }
                            else
                            {
                                _preExistingVirtualKeys.Remove(data.VirtualKey);
                            }
                        }
                        // The foreground application may already have observed this edge. Arming
                        // never suppresses or records it; only post-activation edges belong to the session.
                        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    }

                    bool preExisting;
                    bool sessionOwned;
                    bool modalPassthrough;
                    bool modalSuppressed;
                    lock (_gate)
                    {
                        preExisting = _preExistingVirtualKeys.Contains(data.VirtualKey);
                        sessionOwned = _sessionOwnedVirtualKeys.Contains(data.VirtualKey);
                        modalPassthrough = _modalPassthroughVirtualKeys.Contains(data.VirtualKey);
                        modalSuppressed = _modalSuppressedVirtualKeys.Contains(data.VirtualKey);
                        if (preExisting && !isDown)
                        {
                            _preExistingVirtualKeys.Remove(data.VirtualKey);
                        }
                        if (modalPassthrough && !isDown)
                        {
                            _modalPassthroughVirtualKeys.Remove(data.VirtualKey);
                        }
                        if (modalSuppressed && !isDown)
                        {
                            _modalSuppressedVirtualKeys.Remove(data.VirtualKey);
                        }
                    }
                    if (preExisting)
                    {
                        // This key was already physically held before exclusive activation. Ignore
                        // repeat Down events during recording, but always pass its matching physical
                        // Up so the receiver that observed the original Down cannot get stuck.
                        if (!isDown)
                        {
                            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                        }
                        if (_suppressPhysicalKeyboardOutput)
                        {
                            return new IntPtr(1);
                        }
                        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    }

                    if (modalPassthrough)
                    {
                        // A Down already delivered to our modal keeps GUI ownership until Up. While
                        // that modal is still foreground, let auto-repeat Down reach WPF normally;
                        // after the modal closes, suppress further repeats but still pass the final Up.
                        if (!isDown)
                        {
                            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                        }
                        if (_modalKeyboardUiPassthrough && IsForegroundWindowOwnedByCurrentProcess())
                        {
                            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                        }
                        if (_suppressPhysicalKeyboardOutput)
                        {
                            return new IntPtr(1);
                        }
                        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    }

                    if (modalSuppressed)
                    {
                        // Focus escaped while our modal was active. The Down was intentionally swallowed
                        // without becoming macro content; keep every repeat and the matching Up in that
                        // same ownership class even if the modal closes before the physical release.
                        if (_suppressPhysicalKeyboardOutput)
                        {
                            return new IntPtr(1);
                        }
                        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    }

                    if (_modalKeyboardUiPassthrough)
                    {
                        if (sessionOwned)
                        {
                            // A key whose Down already belongs to the recording session must keep that
                            // ownership through the modal. Record its real Up (and swallow repeats) rather
                            // than reclassifying it as a dialog key and synthesizing a late release at Stop.
                            if (!isDown)
                            {
                                lock (_gate)
                                {
                                    _sessionOwnedVirtualKeys.Remove(data.VirtualKey);
                                }
                            }
                            RecordKeyboardEdge(data, isDown);
                            if (_suppressPhysicalKeyboardOutput)
                            {
                                return new IntPtr(1);
                            }
                            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                        }

                        if (IsForegroundWindowOwnedByCurrentProcess())
                        {
                            // New modal-owned keys are not macro content. Keep their own passthrough
                            // ownership so WPF also receives repeat Down while the dialog is active,
                            // and so the matching physical Up still passes if the dialog closes first.
                            lock (_gate)
                            {
                                if (isDown)
                                {
                                    _modalPassthroughVirtualKeys.Add(data.VirtualKey);
                                }
                                else
                                {
                                    _modalPassthroughVirtualKeys.Remove(data.VirtualKey);
                                }
                            }
                            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                        }

                        // If focus escapes to another process while the modal is open, do not leak keys
                        // there and do not pollute the macro. Track the swallowed Down until its matching Up
                        // so closing the modal mid-hold cannot reclassify that Up as a recording edge.
                        lock (_gate)
                        {
                            if (isDown)
                            {
                                _modalSuppressedVirtualKeys.Add(data.VirtualKey);
                            }
                            else
                            {
                                _modalSuppressedVirtualKeys.Remove(data.VirtualKey);
                            }
                        }
                        if (_suppressPhysicalKeyboardOutput)
                        {
                            return new IntPtr(1);
                        }
                        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
                    }

                    lock (_gate)
                    {
                        if (isDown)
                        {
                            _sessionOwnedVirtualKeys.Add(data.VirtualKey);
                        }
                        else
                        {
                            _sessionOwnedVirtualKeys.Remove(data.VirtualKey);
                        }
                    }
                    RecordKeyboardEdge(data, isDown);

                    // Exclusive recording swallows every physical keyboard edge, including keys
                    // that the current macro schema does not map. Injected SendInput edges are
                    // never swallowed, and Windows' secure attention sequence remains OS-owned.
                    if (_suppressPhysicalKeyboardOutput)
                    {
                        return new IntPtr(1);
                    }
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private void RecordKeyboardEdge(KbdLlHookStruct data, bool isDown)
    {
        if (TryMapMediaVirtualKey(data.VirtualKey, out VirtualMouseAction mediaAction))
        {
            lock (_gate)
            {
                bool changed = isDown ? _pressedMouseButtons.Add(mediaAction) : _pressedMouseButtons.Remove(mediaAction);
                if (changed)
                {
                    _events.Add(new MacroCapturedInputEvent(
                        HookTimeToQpc(data.Time),
                        MacroStepTargetKind.MouseAction,
                        default,
                        VirtualGamepadTrigger.None,
                        VirtualKeyboardKey.None,
                        mediaAction,
                        isDown));
                }
            }
        }
        else if (TryMapKeyboard(data, out VirtualKeyboardKey key))
        {
            lock (_gate)
            {
                bool changed = isDown ? _pressedKeys.Add(key) : _pressedKeys.Remove(key);
                if (changed)
                {
                    _events.Add(new MacroCapturedInputEvent(
                        HookTimeToQpc(data.Time),
                        MacroStepTargetKind.KeyboardKey,
                        default,
                        VirtualGamepadTrigger.None,
                        key,
                        VirtualMouseAction.None,
                        isDown));
                }
            }
        }
    }

    private IntPtr MouseHookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && _running)
        {
            MsLlHookStruct data = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
            bool excluded = _mouseExclusion is MacroCaptureExclusionRect exclusion && exclusion.Contains(data.Point.X, data.Point.Y);
            bool ownedUi = IsPointOwnedByCurrentProcess(data.Point);
            if ((data.Flags & LlmhfInjected) == 0)
            {
                int message = unchecked((int)(long)wParam);
                if (TryMapMouse(message, data.MouseData, out VirtualMouseAction action, out bool isDown))
                {
                    lock (_gate)
                    {
                        bool recordingOwnedMouseEdge = _pressedMouseButtons.Contains(action);
                        // UI filtering decides ownership at Down. Once a physical mouse button belongs
                        // to this recording, its matching Up must close that edge even if the pointer
                        // has moved onto this process before release. Conversely, a UI-owned Down never
                        // becomes macro content merely because its Up happens outside the window.
                        bool captureEdge = recordingOwnedMouseEdge || (!excluded && !ownedUi);
                        if (captureEdge)
                        {
                            bool changed = isDown ? _pressedMouseButtons.Add(action) : _pressedMouseButtons.Remove(action);
                            if (changed)
                            {
                                _events.Add(new MacroCapturedInputEvent(
                                    HookTimeToQpc(data.Time),
                                    MacroStepTargetKind.MouseAction,
                                    default,
                                    VirtualGamepadTrigger.None,
                                    VirtualKeyboardKey.None,
                                    action,
                                    isDown));
                            }
                        }
                    }
                }
            }
        }

        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static bool HookEventAtOrBefore(uint eventMilliseconds, uint boundaryMilliseconds) =>
        unchecked((int)(eventMilliseconds - boundaryMilliseconds)) <= 0;

    private long HookTimeToQpc(uint eventMilliseconds)
    {
        int deltaMilliseconds = unchecked((int)(eventMilliseconds - _hookTimeOriginMilliseconds));
        return _hookTimeOriginQpc + (long)Math.Round(
            deltaMilliseconds * (double)Stopwatch.Frequency / 1000.0,
            MidpointRounding.AwayFromZero);
    }

    private static bool IsPointOwnedByCurrentProcess(Point point)
    {
        IntPtr window = WindowFromPoint(point);
        if (window == IntPtr.Zero)
        {
            return false;
        }
        _ = GetWindowThreadProcessId(window, out uint processId);
        return processId == (uint)Environment.ProcessId;
    }

    private static bool TryMapMediaVirtualKey(uint virtualKey, out VirtualMouseAction action)
    {
        action = virtualKey switch
        {
            0xB0 => VirtualMouseAction.MediaNext,
            0xB1 => VirtualMouseAction.MediaPrevious,
            0xB2 => VirtualMouseAction.MediaStop,
            0xB3 => VirtualMouseAction.MediaPlayPause,
            0xAD => VirtualMouseAction.VolumeMute,
            0xAE => VirtualMouseAction.VolumeDown,
            0xAF => VirtualMouseAction.VolumeUp,
            _ => VirtualMouseAction.None
        };
        return action != VirtualMouseAction.None;
    }

    private static bool TryMapKeyboard(KbdLlHookStruct data, out VirtualKeyboardKey key)
    {
        return TryMapKeyboardValue(checked((int)data.VirtualKey), (data.Flags & LlkhfExtended) != 0, out key);
    }

    internal static bool TryMapKeyboardValue(int vk, bool extended, out VirtualKeyboardKey key)
    {
        if (vk == 0x0D && extended)
        {
            key = VirtualKeyboardKey.NumpadEnter;
            return true;
        }

        if (Enum.IsDefined(typeof(VirtualKeyboardKey), vk) && vk != 0)
        {
            key = (VirtualKeyboardKey)vk;
            return true;
        }

        key = VirtualKeyboardKey.None;
        return false;
    }

    internal static bool TryMapMouse(int message, uint mouseData, out VirtualMouseAction action, out bool isDown)
    {
        (action, isDown) = message switch
        {
            WmLButtonDown => (VirtualMouseAction.LeftButton, true),
            WmLButtonUp => (VirtualMouseAction.LeftButton, false),
            WmRButtonDown => (VirtualMouseAction.RightButton, true),
            WmRButtonUp => (VirtualMouseAction.RightButton, false),
            WmMButtonDown => (VirtualMouseAction.MiddleButton, true),
            WmMButtonUp => (VirtualMouseAction.MiddleButton, false),
            WmXButtonDown => ((((mouseData >> 16) & 0xFFFF) == 1) ? VirtualMouseAction.Back : VirtualMouseAction.Forward, true),
            WmXButtonUp => ((((mouseData >> 16) & 0xFFFF) == 1) ? VirtualMouseAction.Back : VirtualMouseAction.Forward, false),
            _ => (VirtualMouseAction.None, false)
        };
        return action != VirtualMouseAction.None;
    }

    public void Dispose()
    {
        Stop();
        GC.SuppressFinalize(this);
    }

    private static bool IsForegroundWindowOwnedByCurrentProcess()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(foreground, out uint processId);
        return processId == (uint)Environment.ProcessId;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMessage
    {
        public IntPtr Hwnd;
        public uint Message;
        public UIntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public Point Point;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VirtualKey;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public Point Point;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int hookId, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetMessage(out NativeMessage message, IntPtr window, uint minFilter, uint maxFilter);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref NativeMessage message);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref NativeMessage message);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint threadId, uint message, UIntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PeekMessage(out NativeMessage message, IntPtr window, uint minFilter, uint maxFilter, uint removeMessage);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

}
