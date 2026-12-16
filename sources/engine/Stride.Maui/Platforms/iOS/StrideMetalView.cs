// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

#if STRIDE_PLATFORM_IOS
using System;
using System.Collections.Generic;
using System.Threading;
using CoreAnimation;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.ApplicationModel;
using ObjCRuntime;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using UIKit;

namespace Stride.Maui.Platforms.iOS;

/// <summary>
/// An iOS <see cref="UIView"/> backed by a <see cref="CAMetalLayer"/> that hosts a Stride <see cref="Game"/>.
/// </summary>
[Register(nameof(StrideMetalView))]
public sealed class StrideMetalView : UIView, INativeSurfaceProvider
{
    private readonly TouchInputBridge inputBridge = new();
    private readonly Dictionary<IntPtr, int> touchIds = new();
    private readonly CAMetalLayer metalLayer;
    private int nextTouchId = 1;
    private readonly IntPtr layerHandle;
    private int surfaceWidth;
    private int surfaceHeight;
    private NSObject? willResignActiveObserver;
    private NSObject? didBecomeActiveObserver;
    private volatile bool isVisible;
    private volatile bool isFocused;
    private bool isAppActive = true;
    private Game? game;
    private Thread? gameThread;
    private bool startPending;
    private volatile bool stopRequested;
    private bool disposed;
    private bool disposePending;
    private bool disposeManaged;
    private Exception? lastError;
    private EventHandler? sizeChanged;
    private EventHandler? focusChanged;

    /// <summary>
    /// Initializes a new instance of the <see cref="StrideMetalView"/> class.
    /// </summary>
    public StrideMetalView()
    {
        Opaque = true;
        MultipleTouchEnabled = true;
        UserInteractionEnabled = true;
        isFocused = true;

        metalLayer = (CAMetalLayer)Layer;
        metalLayer.ContentsScale = UIScreen.MainScreen.Scale;
        metalLayer.FramebufferOnly = true;
        layerHandle = (IntPtr)metalLayer.Handle;
    }

    /// <summary>
    /// Occurs on the UI thread when the game thread starts.
    /// </summary>
    public event EventHandler? GameStarted;

    /// <summary>
    /// Occurs on the UI thread when the game has stopped.
    /// </summary>
    public event EventHandler? GameStopped;

    /// <summary>
    /// Occurs on the UI thread when the game ended with an exception.
    /// </summary>
    public event EventHandler<Exception>? GameFaulted;

    /// <summary>
    /// Gets a value indicating whether a game is currently running.
    /// </summary>
    public bool IsRunning => gameThread is { IsAlive: true };

    /// <summary>
    /// Gets the game currently hosted by the view, or <see langword="null"/>.
    /// </summary>
    public Game? CurrentGame => game;

    /// <summary>
    /// Gets the last exception that stopped the game, or <see langword="null"/>.
    /// </summary>
    public Exception? LastError => lastError;

    /// <summary>
    /// Gets or sets whether the game initializes the asset database.
    /// </summary>
    public bool InitializeDatabase { get; set; } = true;

    int INativeSurfaceProvider.Width => Volatile.Read(ref surfaceWidth);

    int INativeSurfaceProvider.Height => Volatile.Read(ref surfaceHeight);

    IntPtr INativeSurfaceProvider.NativeSurface => layerHandle;

    bool INativeSurfaceProvider.IsVisible => isVisible;

    bool INativeSurfaceProvider.IsFocused => isFocused;

    event EventHandler INativeSurfaceProvider.SizeChanged
    {
        add => sizeChanged += value;
        remove => sizeChanged -= value;
    }

    event EventHandler INativeSurfaceProvider.FocusChanged
    {
        add => focusChanged += value;
        remove => focusChanged -= value;
    }

    /// <summary>
    /// Creates the <see cref="CAMetalLayer"/> that backs the view.
    /// </summary>
    [Export("layerClass")]
    public static Class LayerClass() => new Class(typeof(CAMetalLayer));

    /// <inheritdoc/>
    public override bool Hidden
    {
        get => base.Hidden;
        set
        {
            base.Hidden = value;
            UpdateVisibility();
            TryStartPending();
        }
    }

    /// <inheritdoc/>
    public override nfloat Alpha
    {
        get => base.Alpha;
        set
        {
            base.Alpha = value;
            UpdateVisibility();
            TryStartPending();
        }
    }

    /// <summary>
    /// Starts the given game in the view.
    /// </summary>
    /// <param name="game">The game to run. The view owns and disposes it when it stops.</param>
    public void Start(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (disposed)
            throw new ObjectDisposedException(nameof(StrideMetalView));
        if (this.game != null)
            throw new InvalidOperationException("A game is already running in this view.");

        lastError = null;
        this.game = game;
        startPending = true;
        stopRequested = false;
        TryStartPending();
    }

    /// <summary>
    /// Stops the running game.
    /// </summary>
    public void Stop()
    {
        startPending = false;

        if (game == null)
            return;

        if (gameThread == null)
        {
            var pendingGame = game;
            game = null;
            pendingGame.Dispose();
            GameStopped?.Invoke(this, EventArgs.Empty);
            return;
        }

        // The game thread calls Exit itself: before its loop starts the game has no window, and Exit needs one.
        stopRequested = true;
    }

    /// <inheritdoc/>
    public override void LayoutSubviews()
    {
        base.LayoutSubviews();

        var scale = (double)ContentScaleFactor;
        var width = (int)Math.Round((double)Bounds.Width * scale);
        var height = (int)Math.Round((double)Bounds.Height * scale);
        if (width > 0 && height > 0)
        {
            metalLayer.ContentsScale = ContentScaleFactor;
            metalLayer.DrawableSize = new CGSize(width, height);
            UpdateSurfaceSize(width, height);
        }

        UpdateVisibility();
        TryStartPending();
    }

    /// <inheritdoc/>
    public override void MovedToWindow()
    {
        base.MovedToWindow();
        if (Window != null)
            ObserveAppState();
        else
            StopObservingAppState();

        UpdateVisibility();
        TryStartPending();
    }

    /// <inheritdoc/>
    public override void WillMoveToWindow(UIWindow? window)
    {
        base.WillMoveToWindow(window);
        if (window == null)
        {
            touchIds.Clear();
            inputBridge.CancelAll();
            isVisible = false;
        }
        else
        {
            UpdateVisibility();
        }
    }

    /// <inheritdoc/>
    public override void TouchesBegan(NSSet touches, UIEvent? evt)
    {
        base.TouchesBegan(touches, evt);
        HandleTouches(touches, TouchPhase.Began);
    }

    /// <inheritdoc/>
    public override void TouchesMoved(NSSet touches, UIEvent? evt)
    {
        base.TouchesMoved(touches, evt);
        HandleTouches(touches, TouchPhase.Moved);
    }

    /// <inheritdoc/>
    public override void TouchesEnded(NSSet touches, UIEvent? evt)
    {
        base.TouchesEnded(touches, evt);
        HandleTouches(touches, TouchPhase.Ended);
    }

    /// <inheritdoc/>
    public override void TouchesCancelled(NSSet touches, UIEvent? evt)
    {
        base.TouchesCancelled(touches, evt);
        touchIds.Clear();
        inputBridge.CancelAll();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposed)
            return;

        disposed = true;
        StopObservingAppState();
        touchIds.Clear();
        Stop();

        if (gameThread == null)
        {
            inputBridge.Dispose();
            base.Dispose(disposing);
        }
        else
        {
            disposePending = true;
            disposeManaged = disposing;
        }
    }

    private void HandleTouches(NSSet touches, TouchPhase phase)
    {
        var width = (double)Bounds.Width;
        var height = (double)Bounds.Height;
        if (width <= 0 || height <= 0)
            return;

        foreach (var obj in touches)
        {
            if (obj is not UITouch touch)
                continue;

            var location = touch.LocationInView(this);
            var position = new Vector2((float)((double)location.X / width), (float)((double)location.Y / height));
            var handle = (IntPtr)touch.Handle;

            switch (phase)
            {
                case TouchPhase.Began:
                    if (!touchIds.TryGetValue(handle, out var newPointerId))
                    {
                        newPointerId = nextTouchId++;
                        touchIds[handle] = newPointerId;
                    }
                    inputBridge.Down(newPointerId, position);
                    break;
                case TouchPhase.Moved:
                    if (touchIds.TryGetValue(handle, out var movedPointerId))
                        inputBridge.Move(movedPointerId, position);
                    break;
                case TouchPhase.Ended:
                    if (touchIds.Remove(handle, out var endedPointerId))
                        inputBridge.Up(endedPointerId, position);
                    break;
            }
        }
    }

    private void UpdateSurfaceSize(int width, int height)
    {
        var changed = width != Volatile.Read(ref surfaceWidth) || height != Volatile.Read(ref surfaceHeight);
        Volatile.Write(ref surfaceWidth, width);
        Volatile.Write(ref surfaceHeight, height);
        if (changed)
        {
            sizeChanged?.Invoke(this, EventArgs.Empty);
            TryStartPending();
        }
    }

    // iOS ends an app that submits GPU work in the background: the game doesn't draw while the app is inactive.
    // Observed only while the view is in a window, so the notification center doesn't keep it alive.
    private void ObserveAppState()
    {
        if (willResignActiveObserver != null)
            return;

        isAppActive = UIApplication.SharedApplication.ApplicationState == UIApplicationState.Active;
        willResignActiveObserver = UIApplication.Notifications.ObserveWillResignActive((_, _) => SetAppActive(false));
        didBecomeActiveObserver = UIApplication.Notifications.ObserveDidBecomeActive((_, _) => SetAppActive(true));
    }

    private void StopObservingAppState()
    {
        willResignActiveObserver?.Dispose();
        willResignActiveObserver = null;
        didBecomeActiveObserver?.Dispose();
        didBecomeActiveObserver = null;
    }

    private void SetAppActive(bool active)
    {
        isAppActive = active;
        UpdateVisibility();
        TryStartPending();
    }

    private void UpdateVisibility()
    {
        isVisible = isAppActive
            && Window != null
            && !Hidden
            && Alpha > 0
            && Bounds.Width > 0
            && Bounds.Height > 0
            && Volatile.Read(ref surfaceWidth) > 0
            && Volatile.Read(ref surfaceHeight) > 0;
    }

    private void TryStartPending()
    {
        if (!startPending || game == null || !isVisible || Volatile.Read(ref surfaceWidth) <= 0 || Volatile.Read(ref surfaceHeight) <= 0)
            return;

        startPending = false;
        StartGameThread(game);
    }

    private void StartGameThread(Game runningGame)
    {
        runningGame.TreatNotFocusedLikeMinimized = false;
        runningGame.WindowMinimumUpdateRate.SetMaxFrequency(60);
        runningGame.GraphicsDeviceManager.PreferredBackBufferWidth = Volatile.Read(ref surfaceWidth);
        runningGame.GraphicsDeviceManager.PreferredBackBufferHeight = Volatile.Read(ref surfaceHeight);

        runningGame.GameSystems.Add(new HostUpdateSystem(runningGame, OnGameUpdate));

        var context = new GameContextNativeSurface(this, Volatile.Read(ref surfaceWidth), Volatile.Read(ref surfaceHeight))
        {
            InitializeDatabase = InitializeDatabase,
        };
        var thread = new Thread(() => RunGame(runningGame, context))
        {
            IsBackground = true,
            Name = "Stride MAUI iOS game",
        };
        gameThread = thread;
        thread.Start();
        GameStarted?.Invoke(this, EventArgs.Empty);
    }

    // Game thread, before the input system updates. The first call runs before the first frame.
    private void OnGameUpdate(Game runningGame)
    {
        if (stopRequested)
        {
            runningGame.Exit();
            return;
        }

        inputBridge.Attach(runningGame.Input);
        inputBridge.Apply();
    }

    private void RunGame(Game runningGame, GameContext context)
    {
        Exception? error = null;
        try
        {
            runningGame.Run(context);
        }
        catch (Exception e)
        {
            error = e;
        }
        finally
        {
            try
            {
                runningGame.Dispose();
            }
            catch (Exception e)
            {
                error ??= e;
            }

            var reportedError = error;
            MainThread.BeginInvokeOnMainThread(() => OnGameEnded(runningGame, reportedError));
        }
    }

    private void OnGameEnded(Game runningGame, Exception? error)
    {
        if (!ReferenceEquals(game, runningGame))
            return;

        game = null;
        gameThread = null;
        stopRequested = false;
        lastError = error;
        inputBridge.Detach();

        if (disposePending)
        {
            var disposing = disposeManaged;
            disposePending = false;
            inputBridge.Dispose();
            base.Dispose(disposing);
            return;
        }

        if (error != null)
            GameFaulted?.Invoke(this, error);
        if (!disposed)
            GameStopped?.Invoke(this, EventArgs.Empty);
    }

    private enum TouchPhase
    {
        Began,
        Moved,
        Ended,
    }
}
#endif
