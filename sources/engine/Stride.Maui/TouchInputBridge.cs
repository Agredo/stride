// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Stride.Core.Mathematics;
using Stride.Input;

namespace Stride.Maui;

/// <summary>
/// Translates native touch events into Stride pointer and mouse input.
/// </summary>
internal sealed class TouchInputBridge : IDisposable
{
    private readonly ConcurrentQueue<TouchEvent> pending = new();
    private readonly Dictionary<int, int> nativeToStridePointer = new();
    private readonly Dictionary<int, Vector2> lastPositions = new();
#pragma warning disable CA2213 // Owned by InputManager.Sources, which disposes it with the input manager.
    private InputSourceSimulated? source;
#pragma warning restore CA2213
    private PointerSimulated? pointer;
    private MouseSimulated? mouse;
    private int nextPointerId = 1;
    private int? primaryNativePointerId;
    private bool mouseDown;
    private volatile bool isAttached;
    private bool disposed;

    /// <summary>
    /// Adds the simulated source to the input manager of the game. Called on the game thread.
    /// </summary>
    public void Attach(InputManager input)
    {
        if (source != null)
            return;

        source = new InputSourceSimulated();
        input.Sources.Add(source);
        pointer = source.AddPointer();
        mouse = source.AddMouse();
        isAttached = true;
    }

    /// <summary>
    /// Forgets the source after the game ended. Called on the UI thread.
    /// </summary>
    public void Detach()
    {
        // The input manager disposed the source with the game: don't remove it from this thread.
        isAttached = false;
        pending.Clear();
        nativeToStridePointer.Clear();
        lastPositions.Clear();
        primaryNativePointerId = null;
        mouseDown = false;
        source = null;
        pointer = null;
        mouse = null;
    }

    public void Down(int nativePointerId, Vector2 position) => Enqueue(new TouchEvent(TouchEventType.Down, nativePointerId, position));

    public void Move(int nativePointerId, Vector2 position) => Enqueue(new TouchEvent(TouchEventType.Move, nativePointerId, position));

    public void Up(int nativePointerId, Vector2 position) => Enqueue(new TouchEvent(TouchEventType.Up, nativePointerId, position));

    public void Cancel(int nativePointerId, Vector2 position) => Enqueue(new TouchEvent(TouchEventType.Cancel, nativePointerId, position));

    public void CancelAll() => Enqueue(new TouchEvent(TouchEventType.CancelAll, 0, default));

    public void Apply()
    {
        if (pointer == null || mouse == null)
            return;

        while (pending.TryDequeue(out var touchEvent))
        {
            switch (touchEvent.Type)
            {
                case TouchEventType.Down:
                {
                    if (!nativeToStridePointer.TryGetValue(touchEvent.NativePointerId, out var stridePointerId))
                    {
                        stridePointerId = nextPointerId++;
                        nativeToStridePointer[touchEvent.NativePointerId] = stridePointerId;
                    }

                    pointer.PressPointer(touchEvent.Position, stridePointerId);
                    lastPositions[stridePointerId] = touchEvent.Position;

                    if (primaryNativePointerId == null)
                    {
                        primaryNativePointerId = touchEvent.NativePointerId;
                        mouse.SetPosition(touchEvent.Position);
                        mouse.SimulateMouseDown(MouseButton.Left);
                        mouseDown = true;
                    }

                    break;
                }

                case TouchEventType.Move:
                    if (nativeToStridePointer.TryGetValue(touchEvent.NativePointerId, out var moveStrideId))
                    {
                        pointer.MovePointer(touchEvent.Position, moveStrideId);
                        lastPositions[moveStrideId] = touchEvent.Position;
                    }

                    if (primaryNativePointerId == touchEvent.NativePointerId && mouseDown)
                        mouse.SetPosition(touchEvent.Position);
                    break;

                case TouchEventType.Up:
                case TouchEventType.Cancel:
                    ReleasePointer(touchEvent.NativePointerId, touchEvent.Position, touchEvent.Type == TouchEventType.Cancel);
                    break;

                case TouchEventType.CancelAll:
                    foreach (var pair in nativeToStridePointer)
                    {
                        var position = lastPositions.TryGetValue(pair.Value, out var last) ? last : default;
                        pointer.CancelPointer(position, pair.Value);
                    }

                    nativeToStridePointer.Clear();
                    lastPositions.Clear();
                    if (mouseDown)
                        mouse.SimulateMouseUp(MouseButton.Left);
                    mouseDown = false;
                    primaryNativePointerId = null;
                    break;
            }
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        Detach();
    }

    // No game reads the queue before Attach or after Detach.
    private void Enqueue(TouchEvent touchEvent)
    {
        if (isAttached)
            pending.Enqueue(touchEvent);
    }

    private void ReleasePointer(int nativePointerId, Vector2 position, bool canceled)
    {
        if (nativeToStridePointer.Remove(nativePointerId, out var stridePointerId))
        {
            if (canceled)
                pointer?.CancelPointer(position, stridePointerId);
            else
                pointer?.ReleasePointer(position, stridePointerId);
            lastPositions.Remove(stridePointerId);
        }

        if (primaryNativePointerId == nativePointerId)
        {
            if (mouseDown)
                mouse?.SimulateMouseUp(MouseButton.Left);
            mouseDown = false;
            primaryNativePointerId = null;
        }
    }

    private enum TouchEventType
    {
        Down,
        Move,
        Up,
        Cancel,
        CancelAll,
    }

    private readonly record struct TouchEvent(TouchEventType Type, int NativePointerId, Vector2 Position);
}
