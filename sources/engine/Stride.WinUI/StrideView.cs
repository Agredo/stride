// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using System;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Stride.Engine;
using Stride.Games;

namespace Stride.WinUI;

/// <summary>
/// A WinUI 3 control that hosts a Stride <see cref="Game"/> in a <see cref="SwapChainPanel"/>.
/// </summary>
/// <remarks>
/// The game runs on a dedicated thread. Unloading the control stops the running game; call <see cref="Start"/> again
/// after the control is loaded again.
/// </remarks>
public sealed class StrideView : UserControl, IDisposable
{
    private readonly SwapChainPanel panel;
    private readonly SwapChainPanelProvider provider;
    private readonly WinUIInputBridge inputBridge;
    private readonly object stateLock = new();
    private Game game;
    private Thread gameThread;
    private bool isLoaded;
    private bool startPending;
    private volatile bool stopRequested;
    private bool gameEnding;
    private volatile bool disposed;
    private volatile Exception lastError;

    /// <summary>
    /// Initializes a new instance of the <see cref="StrideView"/> class.
    /// </summary>
    public StrideView()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        panel = new SwapChainPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Content = panel;

        provider = new SwapChainPanelProvider(this, panel);
        inputBridge = new WinUIInputBridge(this, panel);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Occurs on the UI thread when the game thread starts.
    /// </summary>
    public event EventHandler GameStarted;

    /// <summary>
    /// Occurs on the UI thread when the game has stopped.
    /// </summary>
    public event EventHandler GameStopped;

    /// <summary>
    /// Occurs on the UI thread when the game ended with an exception.
    /// </summary>
    public event EventHandler<Exception> GameFaulted;

    /// <summary>
    /// Gets a value indicating whether a game is currently running.
    /// </summary>
    public bool IsRunning => Volatile.Read(ref gameThread) is { IsAlive: true };

    /// <summary>
    /// Gets the game currently hosted by the view, or <see langword="null"/>.
    /// </summary>
    public Game CurrentGame => Volatile.Read(ref game);

    /// <summary>
    /// Gets the last exception that stopped the game, or <see langword="null"/>.
    /// </summary>
    public Exception LastError => lastError;

    /// <summary>
    /// Gets or sets whether the game initializes the asset database.
    /// </summary>
    public bool InitializeDatabase { get; set; } = true;

    /// <summary>
    /// Starts the given game in the control.
    /// </summary>
    /// <param name="game">The game to run. The view owns and disposes it when it stops.</param>
    public void Start(Game game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (disposed)
            throw new ObjectDisposedException(nameof(StrideView));
        if (!DispatcherQueue.HasThreadAccess)
        {
            if (!DispatcherQueue.TryEnqueue(() => Start(game)))
                throw new InvalidOperationException("The WinUI dispatcher is not available.");
            return;
        }
        if (disposed)
            throw new ObjectDisposedException(nameof(StrideView));
        if (this.game != null)
            throw new InvalidOperationException("A game is already running in this view.");

        this.game = game;
        startPending = true;
        stopRequested = false;
        lastError = null;
        provider.SizeChanged += OnProviderSizeChangedForStart;
        TryStartPending();
    }

    /// <summary>
    /// Stops the running game.
    /// </summary>
    public void Stop()
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            if (!disposed)
                DispatcherQueue.TryEnqueue(Stop);
            return;
        }

        startPending = false;
        provider.SizeChanged -= OnProviderSizeChangedForStart;

        if (game == null)
            return;

        if (gameThread == null)
        {
            var pendingGame = game;
            game = null;
            try
            {
                pendingGame.Dispose();
            }
            finally
            {
                if (!disposed)
                    GameStopped?.Invoke(this, EventArgs.Empty);
            }
            return;
        }

        // The game thread calls Exit itself: before its loop starts GamePlatform has no window yet.
        lock (stateLock)
        {
            if (gameEnding)
                return;

            stopRequested = true;
        }
    }

    /// <summary>
    /// Stops the game and releases the control's subscriptions.
    /// </summary>
    public void Dispose()
    {
        if (disposed)
            return;

        if (!DispatcherQueue.HasThreadAccess)
        {
            using var completed = new ManualResetEventSlim();
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                try
                {
                    Dispose();
                }
                finally
                {
                    completed.Set();
                }
            }))
            {
                return;
            }

            completed.Wait();
            return;
        }

        if (disposed)
            return;

        disposed = true;
        Stop();

        // A running game stops asynchronously on its own thread. OnGameEnded releases the UI objects after
        // the game thread has detached the swap chain from the panel.
        if (game == null)
        {
            provider.Dispose();
            inputBridge.Dispose();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        isLoaded = true;
        if (disposed)
            return;

        TryStartPending();
        Focus(FocusState.Programmatic);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        isLoaded = false;
        Stop();
    }

    private void OnProviderSizeChangedForStart(object sender, EventArgs e) => TryStartPending();

    private void TryStartPending()
    {
        if (disposed || !startPending || game == null || !isLoaded || provider.Width <= 0 || provider.Height <= 0)
            return;

        startPending = false;
        provider.SizeChanged -= OnProviderSizeChangedForStart;
        StartGameThread(game);
    }

    private void StartGameThread(Game game)
    {
        game.TreatNotFocusedLikeMinimized = false;
        game.WindowMinimumUpdateRate.SetMaxFrequency(60);
        game.GraphicsDeviceManager.PreferredBackBufferWidth = provider.Width;
        game.GraphicsDeviceManager.PreferredBackBufferHeight = provider.Height;

        game.GameInitialized += OnGameInitialized;
        game.FrameStarting += OnFrameStarting;

        var context = new GameContextWinUI3(provider, provider.Width, provider.Height)
        {
            InitializeDatabase = InitializeDatabase,
        };
        var thread = new Thread(() => RunGame(game, context))
        {
            IsBackground = true,
            Name = "Stride WinUI 3 game",
        };
        lock (stateLock)
        {
            gameEnding = false;
            gameThread = thread;
        }
        thread.Start();
        GameStarted?.Invoke(this, EventArgs.Empty);
    }

    private void OnGameInitialized(object sender, EventArgs e)
    {
        if (sender is not Game runningGame)
            return;

        if (stopRequested)
        {
            runningGame.Exit();
            return;
        }

        if (runningGame.Input != null)
            inputBridge.Attach(runningGame.Input);
    }

    private void OnFrameStarting(object sender, EventArgs e)
    {
        if (stopRequested)
        {
            if (sender is Game runningGame)
                runningGame.Exit();
            return;
        }

        inputBridge.Apply();
    }

    private void RunGame(Game game, GameContext context)
    {
        Exception error = null;
        try
        {
            game.Run(context);
        }
        catch (Exception e)
        {
            error = e;
        }
        finally
        {
            game.GameInitialized -= OnGameInitialized;
            game.FrameStarting -= OnFrameStarting;

            lock (stateLock)
            {
                gameEnding = true;
            }

            try
            {
                game.Dispose();
            }
            catch (Exception e)
            {
                error ??= e;
            }

            if (error != null)
                lastError = error;

            DispatcherQueue.TryEnqueue(() => OnGameEnded(game, error));
        }
    }

    private void OnGameEnded(Game game, Exception error)
    {
        if (!ReferenceEquals(this.game, game))
            return;

        this.game = null;
        Volatile.Write(ref gameThread, null);
        gameEnding = false;
        stopRequested = false;
        inputBridge.Detach();

        if (disposed)
        {
            provider.Dispose();
            inputBridge.Dispose();
            return;
        }

        if (error != null)
            GameFaulted?.Invoke(this, error);
        if (!disposed && this.game == null)
            GameStopped?.Invoke(this, EventArgs.Empty);
    }
}
