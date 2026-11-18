using System.Runtime.ExceptionServices;
using Avalonia.Threading;
using BatTools.App.ViewModels;
using BatTools.Rendering;

namespace BatTools.App.Services;

/// <summary>
/// Draws frames for a viewer on a worker thread, so dragging with the mouse or playing an animation never waits for the rasteriser.
/// The newest request wins: while a frame is drawn, further requests replace each other and only the last one is drawn next, so a
/// slow frame costs skipped frames, not a growing queue. Scratch memory and the pixel arrays are reused (a 640 x 480 frame is 1.2 MB,
/// which would land on the large object heap every time).
/// </summary>
/// <remarks>
/// A pixel array is never written while it is shown: the array of the displayed image returns to the pool only after the next image
/// has been handed to <c>show</c>, and the view copies the pixels in the same call. <c>show</c> runs on the UI thread.
/// </remarks>
public sealed class FrameRenderer(int width, int height, Action<PixelImage> show)
{
    private const int MaxPooled = 3;

    private readonly RasterBuffers _buffers = new();
    private readonly Lock _gate = new();
    private readonly Stack<uint[]> _free = new();
    private Action<RasterBuffers, uint[]>? _pending;
    private bool _running;
    private bool _stopped;
    private uint[]? _shown;

    /// <summary>
    /// Asks for a frame. <paramref name="draw"/> runs on a worker thread and must fill the given pixel array (<c>width * height</c>)
    /// using only data that does not change meanwhile: copy view settings before the call, do not touch view model properties inside.
    /// </summary>
    public void Request(Action<RasterBuffers, uint[]> draw)
    {
        lock (_gate)
        {
            if (_stopped)
                return;
            _pending = draw;
            if (_running)
                return;
            _running = true;
        }
        _ = Task.Run(RunAsync);
    }

    /// <summary>No further frames are drawn or shown (the viewer was closed).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            _pending = null;
        }
    }

    private async Task RunAsync()
    {
        while (true)
        {
            Action<RasterBuffers, uint[]> draw;
            lock (_gate)
            {
                if (_pending is null)
                {
                    _running = false;
                    return;
                }
                draw = _pending;
                _pending = null;
            }

            var pixels = Rent();
            try
            {
                draw(_buffers, pixels);
            }
            catch (Exception exception)
            {
                lock (_gate)
                {
                    _running = false;
                    _pending = null;
                }
                // A failing draw is a bug in the viewer: raise it where a synchronous render used to, not silently on this thread.
                var captured = ExceptionDispatchInfo.Capture(exception);
                Dispatcher.UIThread.Post(captured.Throw);
                return;
            }
            await Dispatcher.UIThread.InvokeAsync(() => Present(pixels));
        }
    }

    private void Present(uint[] pixels)
    {
        bool stopped;
        lock (_gate)
            stopped = _stopped;
        if (stopped)
        {
            Recycle(pixels);
            return;
        }
        show(new PixelImage(width, height, pixels));
        var previous = _shown;
        _shown = pixels;
        if (previous is not null)
            Recycle(previous);
    }

    private uint[] Rent()
    {
        lock (_gate)
            return _free.Count > 0 ? _free.Pop() : new uint[width * height];
    }

    private void Recycle(uint[] pixels)
    {
        lock (_gate)
            if (_free.Count < MaxPooled)
                _free.Push(pixels);
    }
}
