// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Windows;
using System.Windows.Media;
using D10Motion.Protocol.Contracts;
using D10Motion.Protocol.Ipc;

namespace D10MotionControl;

public partial class MainWindow
{
    private CancellationTokenSource? _livePreviewCancellation;
    private Task? _livePreviewPoll;
    private LivePreviewSnapshot? _latestLivePreview;
    private LivePreviewSnapshot? _renderedLivePreview;
    private TimeSpan _nextPreviewFrame;
    private static readonly TimeSpan PreviewFrameInterval = TimeSpan.FromSeconds(1.0 / 60);

    private void UpdateLivePreviewSubscription()
    {
        bool visible = _initializationCompleted && IsVisible && WindowState != WindowState.Minimized &&
            !_applicationLifetime.IsCancellationRequested && !_powerRuntimeSuspended && !_exitInProgress &&
            !IsGlobalGuiTransitionActive && !IsMacroRecordingSessionEngaged && _viewModel.IsServiceConnected &&
            (_viewModel.IsMotionPage || _viewModel.IsVibrationPage || _viewModel.IsDiagnosticsPage || (_viewModel.IsInputMappingPage && _stickEditorRow is not null));
        if (visible == (_livePreviewCancellation is not null)) return;
        if (!visible)
        {
            StopLivePreview();
            return;
        }

        _nextPreviewFrame = TimeSpan.Zero;
        _livePreviewCancellation = CancellationTokenSource.CreateLinkedTokenSource(_applicationLifetime.Token);
        CancellationToken token = _livePreviewCancellation.Token;
        // The asynchronous pipe loop does not depend on Dispatcher/render callbacks.
        _livePreviewPoll = Task.Run(() => PollLivePreviewAsync(token));
        CompositionTarget.Rendering += LivePreviewRendering;
    }

    private async Task PollLivePreviewAsync(CancellationToken token)
    {
        await using var client = new D10PipeClient();
        using var frames = new PeriodicTimer(PreviewFrameInterval);
        try
        {
            do
            {
                try
                {
                    var snapshot = await client.GetLivePreviewAsync(token).ConfigureAwait(false);
                    Volatile.Write(ref _latestLivePreview, snapshot);
                }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    // Ordinary polling owns connection recovery and visible errors.
                    Volatile.Write(ref _latestLivePreview, null);
                    await Task.Delay(100, token).ConfigureAwait(false);
                }
            }
            while (await frames.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void LivePreviewRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs frame) return;
        TimeSpan now = frame.RenderingTime;
        if (_nextPreviewFrame != TimeSpan.Zero && now + TimeSpan.FromMilliseconds(1) < _nextPreviewFrame) return;
        _nextPreviewFrame = _nextPreviewFrame == TimeSpan.Zero || now - _nextPreviewFrame > PreviewFrameInterval
            ? now + PreviewFrameInterval : _nextPreviewFrame + PreviewFrameInterval;
        var latest = Volatile.Read(ref _latestLivePreview);
        if (ReferenceEquals(latest, _renderedLivePreview)) return;
        _renderedLivePreview = latest;
        _viewModel.ApplyLivePreview(latest);
    }

    private void StopLivePreview()
    {
        if (_livePreviewCancellation is not { } cancellation) return;
        CompositionTarget.Rendering -= LivePreviewRendering;
        _livePreviewCancellation = null;
        cancellation.Cancel();
        // The loop has no Dispatcher dependency; release its pipe before another session starts.
        try { _livePreviewPoll?.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        cancellation.Dispose();
        _livePreviewPoll = null;
        Volatile.Write(ref _latestLivePreview, null);
        _renderedLivePreview = null;
        _viewModel.ApplyLivePreview(null);
    }
}
