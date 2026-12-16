// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

#if STRIDE_PLATFORM_ANDROID
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Views;
using Java.Interop;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Input;

namespace Stride.Maui.Platforms.Android;

/// <summary>
/// An Android <see cref="SurfaceView"/> that hosts a Stride <see cref="Game"/>.
/// </summary>
public sealed class StrideSurfaceView : SurfaceView, ISurfaceHolderCallback, INativeSurfaceProvider
{
    [DllImport("android")]
    private static extern IntPtr ANativeWindow_fromSurface(IntPtr jniEnv, IntPtr surface);

    [DllImport("android")]
    private static extern void ANativeWindow_release(IntPtr window);

    private readonly object surfaceLock = new();
    private readonly List<IntPtr> windowsToRelease = new();
    private readonly TouchInputBridge inputBridge = new();
    private IntPtr nativeSurface;
    private int surfaceWidth;
    private int surfaceHeight;
    private volatile bool isVisible;
    private volatile bool isFocused;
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
    /// Initializes a new instance of the <see cref="StrideSurfaceView"/> class.
    /// </summary>
    public StrideSurfaceView()
        : base(CreateContext())
    {
        Focusable = true;
        FocusableInTouchMode = true;
        Holder?.AddCallback(this);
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

    bool INativeSurfaceProvider.IsVisible => isVisible;

    bool INativeSurfaceProvider.IsFocused => isFocused;

    IntPtr INativeSurfaceProvider.NativeSurface
    {
        get
        {
            lock (surfaceLock)
                return nativeSurface;
        }
    }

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

    private int SurfaceWidth => Volatile.Read(ref surfaceWidth);

    private int SurfaceHeight => Volatile.Read(ref surfaceHeight);

    private IntPtr NativeSurface
    {
        get
        {
            lock (surfaceLock)
                return nativeSurface;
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
            throw new ObjectDisposedException(nameof(StrideSurfaceView));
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
    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null)
            return false;

        var width = Width;
        var height = Height;
        if (width <= 0 || height <= 0)
            return true;

        var action = e.ActionMasked;
        switch (action)
        {
            case MotionEventActions.Down:
            case MotionEventActions.PointerDown:
            {
                var index = e.ActionIndex;
                inputBridge.Down(e.GetPointerId(index), new Vector2(e.GetX(index) / width, e.GetY(index) / height));
                break;
            }

            case MotionEventActions.Move:
                for (var i = 0; i < e.PointerCount; i++)
                    inputBridge.Move(e.GetPointerId(i), new Vector2(e.GetX(i) / width, e.GetY(i) / height));
                break;

            case MotionEventActions.Up:
            case MotionEventActions.PointerUp:
            {
                var index = e.ActionIndex;
                inputBridge.Up(e.GetPointerId(index), new Vector2(e.GetX(index) / width, e.GetY(index) / height));
                break;
            }

            case MotionEventActions.Cancel:
                inputBridge.CancelAll();
                break;
        }

        return true;
    }

    /// <inheritdoc/>
    protected override void OnSizeChanged(int w, int h, int oldw, int oldh)
    {
        base.OnSizeChanged(w, h, oldw, oldh);
        UpdateSurfaceSize(w, h);
    }

    /// <inheritdoc/>
    protected override void OnFocusChanged(bool gainFocus, FocusSearchDirection direction, global::Android.Graphics.Rect? previouslyFocusedRect)
    {
        base.OnFocusChanged(gainFocus, direction, previouslyFocusedRect);
        if (isFocused == gainFocus)
            return;

        isFocused = gainFocus;
        focusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc/>
    protected override void OnAttachedToWindow()
    {
        base.OnAttachedToWindow();
        UpdateVisibility();
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromWindow()
    {
        inputBridge.CancelAll();
        base.OnDetachedFromWindow();
        UpdateVisibility();
    }

    /// <inheritdoc/>
    protected override void OnVisibilityChanged(global::Android.Views.View changedView, ViewStates visibility)
    {
        base.OnVisibilityChanged(changedView, visibility);
        UpdateVisibility();
    }

    /// <inheritdoc/>
    protected override void OnWindowVisibilityChanged(ViewStates visibility)
    {
        base.OnWindowVisibilityChanged(visibility);
        UpdateVisibility();
    }

    /// <inheritdoc/>
    public void SurfaceCreated(ISurfaceHolder holder)
    {
        var surface = holder.Surface;
        if (surface == null)
            return;

        var window = ANativeWindow_fromSurface(JniEnvironment.EnvironmentPointer, surface.Handle);
        SetNativeSurface(window);
        UpdateVisibility();
    }

    /// <inheritdoc/>
    public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height)
    {
        UpdateSurfaceSize(width, height);
        UpdateVisibility();
        TryStartPending();
    }

    /// <inheritdoc/>
    public void SurfaceDestroyed(ISurfaceHolder holder)
    {
        SetNativeSurface(IntPtr.Zero);
        UpdateVisibility();
        inputBridge.CancelAll();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposed)
            return;

        disposed = true;
        Stop();
        Holder?.RemoveCallback(this);
        SetNativeSurface(IntPtr.Zero);

        if (gameThread == null)
        {
            inputBridge.Dispose();
            ReleasePendingWindows();
            base.Dispose(disposing);
        }
        else
        {
            disposePending = true;
            disposeManaged = disposing;
        }
    }

    private static Context CreateContext()
    {
        var context = (Context?)Microsoft.Maui.ApplicationModel.Platform.CurrentActivity ?? global::Android.App.Application.Context;
        PlatformAndroid.Context ??= context;
        return context;
    }

    private void SetNativeSurface(IntPtr window)
    {
        IntPtr oldWindow;
        lock (surfaceLock)
        {
            oldWindow = nativeSurface;
            nativeSurface = window;
            if (oldWindow != IntPtr.Zero && oldWindow != window)
                windowsToRelease.Add(oldWindow);
        }
    }

    private void UpdateSurfaceSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return;

        var changed = width != SurfaceWidth || height != SurfaceHeight;
        Volatile.Write(ref surfaceWidth, width);
        Volatile.Write(ref surfaceHeight, height);
        if (changed)
        {
            sizeChanged?.Invoke(this, EventArgs.Empty);
            TryStartPending();
        }
    }

    private void UpdateVisibility()
    {
        isVisible = Visibility == ViewStates.Visible
            && IsAttachedToWindow
            && WindowVisibility == ViewStates.Visible
            && NativeSurface != IntPtr.Zero;
    }

    private void TryStartPending()
    {
        if (!startPending || game == null || NativeSurface == IntPtr.Zero || SurfaceWidth <= 0 || SurfaceHeight <= 0)
            return;

        startPending = false;
        StartGameThread(game);
    }

    private void StartGameThread(Game runningGame)
    {
        runningGame.TreatNotFocusedLikeMinimized = false;
        runningGame.WindowMinimumUpdateRate.SetMaxFrequency(60);
        runningGame.GraphicsDeviceManager.PreferredBackBufferWidth = SurfaceWidth;
        runningGame.GraphicsDeviceManager.PreferredBackBufferHeight = SurfaceHeight;

        runningGame.GameSystems.Add(new HostUpdateSystem(runningGame, OnGameUpdate));

        var context = new GameContextNativeSurface(this, SurfaceWidth, SurfaceHeight)
        {
            InitializeDatabase = InitializeDatabase,
        };
        var thread = new Thread(() => RunGame(runningGame, context))
        {
            IsBackground = true,
            Name = "Stride MAUI Android game",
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
            Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() => OnGameEnded(runningGame, reportedError));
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
        ReleasePendingWindows();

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

    private void ReleasePendingWindows()
    {
        List<IntPtr> windows;
        lock (surfaceLock)
        {
            windows = new List<IntPtr>(windowsToRelease);
            windowsToRelease.Clear();
        }

        foreach (var window in windows)
        {
            if (window != IntPtr.Zero && window != NativeSurface)
                ANativeWindow_release(window);
        }
    }
}
#endif
