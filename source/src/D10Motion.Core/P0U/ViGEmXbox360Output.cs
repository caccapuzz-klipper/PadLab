// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Exceptions;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;
using System.Diagnostics;

namespace D10Motion.Core.P0U;

internal sealed class ViGEmBusMissingException : InvalidOperationException
{
    internal ViGEmBusMissingException(VigemBusNotFoundException inner)
        : base(inner.Message, inner)
    {
    }
}

internal sealed class ViGEmXbox360Output : IDisposable
{
    private readonly ViGEmClient _client;
    private readonly IXbox360Controller _controller;
    private bool _connected;
    private bool _disposed;

    internal ViGEmXbox360Output()
    {
        try
        {
            _client = new ViGEmClient();
        }
        catch (VigemBusNotFoundException ex)
        {
            throw new ViGEmBusMissingException(ex);
        }

        _controller = _client.CreateXbox360Controller();
        _controller.AutoSubmitReport = false;
        _controller.FeedbackReceived += ControllerOnFeedbackReceived;
        _controller.Connect();
        _connected = true;
        Submit(D10GamepadState.Neutral);
    }

    internal event Action<RumbleFeedbackState>? RumbleFeedbackReceived;

    private void ControllerOnFeedbackReceived(object sender, Xbox360FeedbackReceivedEventArgs e)
    {
        RumbleFeedbackReceived?.Invoke(new RumbleFeedbackState(
            e.LargeMotor,
            e.SmallMotor,
            e.LedNumber,
            Stopwatch.GetTimestamp()));
    }

    internal void Submit(D10GamepadState state)
    {
        if (!_connected)
        {
            throw new InvalidOperationException("Virtual Xbox 360 controller is not connected.");
        }

        _controller.SetButtonsFull(state.Buttons);
        _controller.SetSliderValue(Xbox360Slider.LeftTrigger, state.LeftTrigger);
        _controller.SetSliderValue(Xbox360Slider.RightTrigger, state.RightTrigger);
        _controller.SetAxisValue(Xbox360Axis.LeftThumbX, state.LeftThumbX);
        _controller.SetAxisValue(Xbox360Axis.LeftThumbY, state.LeftThumbY);
        _controller.SetAxisValue(Xbox360Axis.RightThumbX, state.RightThumbX);
        _controller.SetAxisValue(Xbox360Axis.RightThumbY, state.RightThumbY);
        _controller.SubmitReport();
    }

    internal void Neutralize()
    {
        if (_connected)
        {
            Submit(D10GamepadState.Neutral);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_connected)
        {
            try
            {
                Neutralize();
            }
            catch
            {
                // Best-effort release during shutdown.
            }

            try
            {
                _controller.FeedbackReceived -= ControllerOnFeedbackReceived;
                _controller.Disconnect();
            }
            finally
            {
                _connected = false;
            }
        }

        _client.Dispose();
    }
}
