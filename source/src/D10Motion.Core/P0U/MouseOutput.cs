// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Runtime.InteropServices;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

/// <summary>
/// Emits mouse-button state and one-shot mouse/media actions through Win32 SendInput.
/// Stateful mouse buttons use aggregate desired-state semantics so multiple mapped
/// sources cannot release each other prematurely.
/// </summary>
internal sealed class MouseOutput
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private const uint MouseMove = 0x0001;
    private const uint MouseMoveNoCoalesce = 0x2000;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseMiddleDown = 0x0020;
    private const uint MouseMiddleUp = 0x0040;
    private const uint MouseXDown = 0x0080;
    private const uint MouseXUp = 0x0100;
    private const uint MouseWheel = 0x0800;
    private const uint MouseHWheel = 0x1000;
    private const uint XButton1 = 0x0001;
    private const uint XButton2 = 0x0002;
    internal const int WheelDelta = 120;

    private const uint KeyEventKeyUp = 0x0002;
    private static readonly UIntPtr D10ExtraInfo = new(0x4431304D); // "D10M"

    private readonly HashSet<VirtualMouseAction> _pressed = new();
    private readonly HashSet<VirtualMouseAction> _pressedMacroFunctions = new();

    internal int PressedCount => _pressed.Count + _pressedMacroFunctions.Count;

    internal void Apply(ReadOnlySpan<VirtualMouseAction> desiredButtons)
    {
        List<MouseTransition>? transitions = null;

        foreach (VirtualMouseAction pressed in _pressed)
        {
            if (!Contains(desiredButtons, pressed))
            {
                (transitions ??= new List<MouseTransition>(5)).Add(
                    new MouseTransition(pressed, IsDown: false, BuildMouseButtonInput(pressed, down: false)));
            }
        }

        for (int i = 0; i < desiredButtons.Length; i++)
        {
            VirtualMouseAction desired = desiredButtons[i];
            if (!InputMappingProfile.IsStatefulMouseButton(desired) || _pressed.Contains(desired))
            {
                continue;
            }

            (transitions ??= new List<MouseTransition>(5)).Add(
                new MouseTransition(desired, IsDown: true, BuildMouseButtonInput(desired, down: true)));
        }

        if (transitions is not null && transitions.Count > 0)
        {
            SubmitTransitions(transitions);
        }
    }


    internal void ApplyMacroFunctions(IReadOnlySet<VirtualMouseAction> desiredFunctions)
    {
        List<MediaTransition>? transitions = null;

        foreach (VirtualMouseAction pressed in _pressedMacroFunctions)
        {
            if (!desiredFunctions.Contains(pressed))
            {
                (transitions ??= new List<MediaTransition>(4)).Add(
                    new MediaTransition(pressed, IsDown: false, BuildMediaKeyInput(pressed, down: false)));
            }
        }

        foreach (VirtualMouseAction desired in desiredFunctions)
        {
            if (!InputMappingProfile.IsMediaKeyMouseAction(desired) || _pressedMacroFunctions.Contains(desired))
            {
                continue;
            }

            (transitions ??= new List<MediaTransition>(4)).Add(
                new MediaTransition(desired, IsDown: true, BuildMediaKeyInput(desired, down: true)));
        }

        if (transitions is null || transitions.Count == 0)
        {
            return;
        }

        Input[] inputs = transitions.Select(item => item.Input).ToArray();
        uint submitted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        int applied = (int)Math.Min(submitted, (uint)transitions.Count);
        for (int i = 0; i < applied; i++)
        {
            MediaTransition transition = transitions[i];
            if (transition.IsDown)
            {
                _pressedMacroFunctions.Add(transition.Action);
            }
            else
            {
                _pressedMacroFunctions.Remove(transition.Action);
            }
        }
    }

    internal bool MoveRelative(int dx, int dy)
    {
        if (dx == 0 && dy == 0)
        {
            return true;
        }

        Input[] inputs =
        [
            new Input
            {
                Type = InputMouse,
                Union = new InputUnion
                {
                    Mouse = new MouseInput
                    {
                        Dx = dx,
                        Dy = dy,
                        Flags = MouseMove | MouseMoveNoCoalesce,
                        ExtraInfo = D10ExtraInfo
                    }
                }
            }
        ];
        return SendInput(1, inputs, Marshal.SizeOf<Input>()) == 1;
    }

    internal void ScrollDelta(int delta, bool horizontal)
    {
        if (delta == 0)
        {
            return;
        }

        Input[] inputs = [BuildWheelInput(delta, horizontal)];
        _ = SendInput(1, inputs, Marshal.SizeOf<Input>());
    }

    internal void Pulse(VirtualMouseAction action, int wheelStepCount = 1)
    {
        if (action == VirtualMouseAction.None || InputMappingProfile.IsStatefulMouseButton(action))
        {
            return;
        }

        int wheelDelta = WheelDelta * Math.Clamp(wheelStepCount, 1, 20);

        // A direct one-shot media mapping must never issue a synthetic key-up while a macro
        // is deliberately holding the same media key down.  Suppress the redundant pulse in
        // that overlap case; the macro-held state remains authoritative until its Release event.
        if (InputMappingProfile.IsMediaKeyMouseAction(action) && _pressedMacroFunctions.Contains(action))
        {
            return;
        }

        Input[] inputs = action switch
        {
            VirtualMouseAction.WheelUp => [BuildWheelInput(+wheelDelta, horizontal: false)],
            VirtualMouseAction.WheelDown => [BuildWheelInput(-wheelDelta, horizontal: false)],
            VirtualMouseAction.WheelLeft => [BuildWheelInput(-wheelDelta, horizontal: true)],
            VirtualMouseAction.WheelRight => [BuildWheelInput(+wheelDelta, horizontal: true)],
            VirtualMouseAction.MediaPlayPause => BuildVirtualKeyPulse(0xB3),
            VirtualMouseAction.MediaPrevious => BuildVirtualKeyPulse(0xB1),
            VirtualMouseAction.MediaNext => BuildVirtualKeyPulse(0xB0),
            VirtualMouseAction.MediaStop => BuildVirtualKeyPulse(0xB2),
            VirtualMouseAction.VolumeUp => BuildVirtualKeyPulse(0xAF),
            VirtualMouseAction.VolumeDown => BuildVirtualKeyPulse(0xAE),
            VirtualMouseAction.VolumeMute => BuildVirtualKeyPulse(0xAD),
            _ => []
        };

        if (inputs.Length > 0)
        {
            uint submitted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());

            // Media/volume pulses are [KeyDown, KeyUp]. If SendInput accepts only the first
            // prefix element, remember that successful Down as owned state so the normal
            // aggregate/release path can reliably submit the missing Up on this or a later poll.
            if (InputMappingProfile.IsMediaKeyMouseAction(action) && inputs.Length == 2 && submitted == 1)
            {
                _pressedMacroFunctions.Add(action);
            }
        }
    }

    internal void ReleaseAll()
    {
        if (_pressed.Count > 0)
        {
            List<MouseTransition> transitions = _pressed
                .Select(action => new MouseTransition(action, IsDown: false, BuildMouseButtonInput(action, down: false)))
                .ToList();
            SubmitTransitions(transitions);
        }

        if (_pressedMacroFunctions.Count > 0)
        {
            VirtualMouseAction[] held = _pressedMacroFunctions.ToArray();
            Input[] inputs = held.Select(action => BuildMediaKeyInput(action, down: false)).ToArray();
            uint submitted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
            int applied = (int)Math.Min(submitted, (uint)held.Length);
            for (int i = 0; i < applied; i++)
            {
                _pressedMacroFunctions.Remove(held[i]);
            }
        }
    }

    private void SubmitTransitions(IReadOnlyList<MouseTransition> transitions)
    {
        Input[] inputs = new Input[transitions.Count];
        for (int i = 0; i < transitions.Count; i++)
        {
            inputs[i] = transitions[i].Input;
        }

        uint submitted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        int applied = (int)Math.Min(submitted, (uint)transitions.Count);
        for (int i = 0; i < applied; i++)
        {
            MouseTransition transition = transitions[i];
            if (transition.IsDown)
            {
                _pressed.Add(transition.Action);
            }
            else
            {
                _pressed.Remove(transition.Action);
            }
        }
    }

    private static Input BuildMouseButtonInput(VirtualMouseAction action, bool down)
    {
        (uint data, uint flags) = action switch
        {
            VirtualMouseAction.LeftButton => (0u, down ? MouseLeftDown : MouseLeftUp),
            VirtualMouseAction.RightButton => (0u, down ? MouseRightDown : MouseRightUp),
            VirtualMouseAction.MiddleButton => (0u, down ? MouseMiddleDown : MouseMiddleUp),
            VirtualMouseAction.Back => (XButton1, down ? MouseXDown : MouseXUp),
            VirtualMouseAction.Forward => (XButton2, down ? MouseXDown : MouseXUp),
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };

        return new Input
        {
            Type = InputMouse,
            Union = new InputUnion
            {
                Mouse = new MouseInput
                {
                    MouseData = data,
                    Flags = flags,
                    ExtraInfo = D10ExtraInfo
                }
            }
        };
    }

    private static Input BuildWheelInput(int delta, bool horizontal) => new()
    {
        Type = InputMouse,
        Union = new InputUnion
        {
            Mouse = new MouseInput
            {
                MouseData = unchecked((uint)delta),
                Flags = horizontal ? MouseHWheel : MouseWheel,
                ExtraInfo = D10ExtraInfo
            }
        }
    };

    private static Input BuildMediaKeyInput(VirtualMouseAction action, bool down)
    {
        ushort virtualKey = action switch
        {
            VirtualMouseAction.MediaPlayPause => 0xB3,
            VirtualMouseAction.MediaPrevious => 0xB1,
            VirtualMouseAction.MediaNext => 0xB0,
            VirtualMouseAction.MediaStop => 0xB2,
            VirtualMouseAction.VolumeUp => 0xAF,
            VirtualMouseAction.VolumeDown => 0xAE,
            VirtualMouseAction.VolumeMute => 0xAD,
            _ => throw new ArgumentOutOfRangeException(nameof(action), action, null)
        };

        return new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    Flags = down ? 0u : KeyEventKeyUp,
                    ExtraInfo = D10ExtraInfo
                }
            }
        };
    }

    private static Input[] BuildVirtualKeyPulse(ushort virtualKey) =>
    [
        new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    ExtraInfo = D10ExtraInfo
                }
            }
        },
        new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    Flags = KeyEventKeyUp,
                    ExtraInfo = D10ExtraInfo
                }
            }
        }
    ];

    private static bool Contains(ReadOnlySpan<VirtualMouseAction> actions, VirtualMouseAction value)
    {
        for (int i = 0; i < actions.Length; i++)
        {
            if (actions[i] == value)
            {
                return true;
            }
        }
        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    private readonly record struct MouseTransition(VirtualMouseAction Action, bool IsDown, Input Input);
    private readonly record struct MediaTransition(VirtualMouseAction Action, bool IsDown, Input Input);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);
}
