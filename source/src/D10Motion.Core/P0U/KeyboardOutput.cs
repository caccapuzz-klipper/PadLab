// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Runtime.InteropServices;
using D10Motion.Protocol.Contracts;

namespace D10Motion.Core.P0U;

/// <summary>
/// Emits keyboard transitions with Win32 SendInput using scan codes.
/// The caller supplies the aggregate desired key set, so multiple physical
/// sources mapped to the same key naturally use OR semantics and cannot
/// release each other prematurely.
/// </summary>
internal sealed class KeyboardOutput
{
    private const uint InputKeyboard = 1;
    private const uint KeyEventExtendedKey = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventScanCode = 0x0008;
    private const uint MapVkToVsc = 0;
    private static readonly UIntPtr D10ExtraInfo = new(0x4431304B); // "D10K"

    private readonly HashSet<VirtualKeyboardKey> _pressed = new();

    internal int PressedCount => _pressed.Count;

    internal void Apply(ReadOnlySpan<VirtualKeyboardKey> desiredKeys)
    {
        List<KeyTransition>? transitions = null;

        // Release primary keys before modifiers so shifted targets never fall through
        // to their unshifted character during release.
        foreach (VirtualKeyboardKey pressed in _pressed)
        {
            if (IsModifier(pressed)) continue;
            if (!Contains(desiredKeys, pressed))
            {
                (transitions ??= new List<KeyTransition>(8)).Add(
                    new KeyTransition(pressed, IsKeyDown: false, BuildInput(pressed, keyUp: true)));
            }
        }
        foreach (VirtualKeyboardKey pressed in _pressed)
        {
            if (!IsModifier(pressed)) continue;
            if (!Contains(desiredKeys, pressed))
            {
                (transitions ??= new List<KeyTransition>(8)).Add(
                    new KeyTransition(pressed, IsKeyDown: false, BuildInput(pressed, keyUp: true)));
            }
        }

        // Press modifiers first, then primary keys.
        for (int pass = 0; pass < 2; pass++)
        {
            bool wantModifier = pass == 0;
            for (int i = 0; i < desiredKeys.Length; i++)
            {
                VirtualKeyboardKey desired = desiredKeys[i];
                if (desired == VirtualKeyboardKey.None ||
                    IsModifier(desired) != wantModifier ||
                    _pressed.Contains(desired))
                {
                    continue;
                }

                (transitions ??= new List<KeyTransition>(8)).Add(
                    new KeyTransition(desired, IsKeyDown: true, BuildInput(desired, keyUp: false)));
            }
        }

        if (transitions is null || transitions.Count == 0)
        {
            return;
        }

        SubmitTransitions(transitions);
    }

    internal void ReleaseAll()
    {
        if (_pressed.Count == 0)
        {
            return;
        }

        List<KeyTransition> transitions = _pressed
            .OrderBy(key => IsModifier(key) ? 1 : 0)
            .Select(key => new KeyTransition(key, IsKeyDown: false, BuildInput(key, keyUp: true)))
            .ToList();

        SubmitTransitions(transitions);
    }


    private void SubmitTransitions(IReadOnlyList<KeyTransition> transitions)
    {
        Input[] inputs = new Input[transitions.Count];
        for (int i = 0; i < transitions.Count; i++)
        {
            inputs[i] = transitions[i].Input;
        }

        uint submitted = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        int applied = (int)Math.Min(submitted, (uint)transitions.Count);

        // SendInput inserts a prefix of the supplied array. Mirror exactly that
        // successful prefix in our software state. If injection is partial, the
        // remaining transitions stay pending and are retried on the next report/reset.
        for (int i = 0; i < applied; i++)
        {
            KeyTransition transition = transitions[i];
            if (transition.IsKeyDown)
            {
                _pressed.Add(transition.Key);
            }
            else
            {
                _pressed.Remove(transition.Key);
            }
        }
    }

    private static bool Contains(ReadOnlySpan<VirtualKeyboardKey> keys, VirtualKeyboardKey value)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            if (keys[i] == value)
            {
                return true;
            }
        }

        return false;
    }

    private static Input BuildInput(VirtualKeyboardKey key, bool keyUp)
    {
        ushort virtualKey = GetVirtualKey(key);
        ushort scanCode = checked((ushort)MapVirtualKey(virtualKey, MapVkToVsc));
        uint flags = KeyEventScanCode;
        if (IsExtended(key))
        {
            flags |= KeyEventExtendedKey;
        }
        if (keyUp)
        {
            flags |= KeyEventKeyUp;
        }

        return new Input
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = 0,
                    ScanCode = scanCode,
                    Flags = flags,
                    Time = 0,
                    ExtraInfo = D10ExtraInfo
                }
            }
        };
    }

    private static ushort GetVirtualKey(VirtualKeyboardKey key) => key switch
    {
        VirtualKeyboardKey.NumpadEnter => 0x0D,
        _ => checked((ushort)(int)key)
    };

    private static bool IsModifier(VirtualKeyboardKey key) => key is
        VirtualKeyboardKey.LeftShift or
        VirtualKeyboardKey.RightShift or
        VirtualKeyboardKey.LeftControl or
        VirtualKeyboardKey.RightControl or
        VirtualKeyboardKey.LeftAlt or
        VirtualKeyboardKey.RightAlt or
        VirtualKeyboardKey.LeftWindows or
        VirtualKeyboardKey.RightWindows;

    private static bool IsExtended(VirtualKeyboardKey key) => key is
        VirtualKeyboardKey.RightControl or
        VirtualKeyboardKey.RightAlt or
        VirtualKeyboardKey.LeftWindows or
        VirtualKeyboardKey.RightWindows or
        VirtualKeyboardKey.Application or
        VirtualKeyboardKey.Insert or
        VirtualKeyboardKey.Delete or
        VirtualKeyboardKey.Home or
        VirtualKeyboardKey.End or
        VirtualKeyboardKey.PageUp or
        VirtualKeyboardKey.PageDown or
        VirtualKeyboardKey.ArrowLeft or
        VirtualKeyboardKey.ArrowUp or
        VirtualKeyboardKey.ArrowRight or
        VirtualKeyboardKey.ArrowDown or
        VirtualKeyboardKey.NumpadDivide or
        VirtualKeyboardKey.NumpadEnter;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        // INPUT's native union is sized by MOUSEINPUT (32 bytes on x64).
        // Keep the mouse member even though this class emits keyboard events only;
        // otherwise Marshal.SizeOf<Input>() would be too small and SendInput fails.
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;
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

    private readonly record struct KeyTransition(
        VirtualKeyboardKey Key,
        bool IsKeyDown,
        Input Input);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
}
