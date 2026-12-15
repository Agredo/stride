// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using Microsoft.Maui.Handlers;
using Stride.Engine;
#if STRIDE_MAUI_WINDOWS
using NativeStrideView = Stride.WinUI.StrideView;
#elif STRIDE_PLATFORM_ANDROID
using NativeStrideView = Stride.Maui.Platforms.Android.StrideSurfaceView;
#elif STRIDE_PLATFORM_IOS
using NativeStrideView = Stride.Maui.Platforms.iOS.StrideMetalView;
#else
#error A supported MAUI platform (Windows, Android or iOS) is required.
#endif

namespace Stride.Maui;

/// <summary>
/// Connects a <see cref="StrideView"/> to its platform-specific native view.
/// </summary>
public partial class StrideViewHandler : ViewHandler<StrideView, NativeStrideView>
{
    /// <summary>
    /// The property mapper of <see cref="StrideViewHandler"/>.
    /// </summary>
    public static readonly IPropertyMapper<StrideView, StrideViewHandler> StrideMapper = new PropertyMapper<StrideView, StrideViewHandler>(ViewMapper)
    {
        [nameof(StrideView.Game)] = MapGame,
        [nameof(StrideView.InitializeDatabase)] = MapInitializeDatabase,
    };

    private Game? pendingGame;
    private Game? startedGame;
    private Exception? lastError;

    /// <summary>
    /// Initializes a new instance of the <see cref="StrideViewHandler"/> class.
    /// </summary>
    public StrideViewHandler()
        : base(StrideMapper)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="StrideViewHandler"/> class.
    /// </summary>
    public StrideViewHandler(IPropertyMapper? mapper, CommandMapper? commandMapper = null)
        : base(mapper ?? StrideMapper, commandMapper)
    {
    }

    /// <summary>
    /// Gets a value indicating whether a game is currently running.
    /// </summary>
    public bool IsRunning => PlatformView?.IsRunning ?? false;

    /// <summary>
    /// Gets the game currently hosted by the control, or <see langword="null"/>.
    /// </summary>
    public Game? CurrentGame => PlatformView?.CurrentGame ?? pendingGame;

    /// <summary>
    /// Gets the last exception that stopped the game, or <see langword="null"/>.
    /// </summary>
    public Exception? LastError => PlatformView?.LastError ?? lastError;

    /// <summary>
    /// Stops the running game.
    /// </summary>
    public void StopGame()
    {
        pendingGame = null;
        PlatformView?.Stop();
    }

    /// <summary>
    /// Maps the <see cref="StrideView.Game"/> property to the native view.
    /// </summary>
    public static void MapGame(StrideViewHandler handler, StrideView view)
    {
        handler.UpdateGame();
    }

    /// <summary>
    /// Maps the <see cref="StrideView.InitializeDatabase"/> property to the native view.
    /// </summary>
    public static void MapInitializeDatabase(StrideViewHandler handler, StrideView view)
    {
        if (handler.PlatformView is { } platformView)
            platformView.InitializeDatabase = view.InitializeDatabase;
    }

    /// <inheritdoc/>
    protected override NativeStrideView CreatePlatformView() => new();

    /// <inheritdoc/>
    protected override void ConnectHandler(NativeStrideView platformView)
    {
        base.ConnectHandler(platformView);

        platformView.GameStarted += OnPlatformGameStarted;
        platformView.GameStopped += OnPlatformGameStopped;
        platformView.GameFaulted += OnPlatformGameFaulted;
    }

    /// <inheritdoc/>
    protected override void DisconnectHandler(NativeStrideView platformView)
    {
        pendingGame = null;
        platformView.GameStarted -= OnPlatformGameStarted;
        platformView.GameStopped -= OnPlatformGameStopped;
        platformView.GameFaulted -= OnPlatformGameFaulted;
        platformView.Stop();

        base.DisconnectHandler(platformView);
    }

    private void UpdateGame()
    {
        var platformView = PlatformView;
        var game = VirtualView?.Game;
        if (platformView == null)
            return;

        if (game == null)
        {
            pendingGame = null;
            platformView.Stop();
            return;
        }

        // A Game instance cannot run again after it stopped: the native view disposed it.
        if (ReferenceEquals(game, startedGame))
            return;

        if (platformView.IsRunning || platformView.CurrentGame != null)
        {
            pendingGame = game;
            platformView.Stop();
            return;
        }

        startedGame = game;
        StartPlatformGame(platformView, game);
    }

    private void StartPlatformGame(NativeStrideView platformView, Game game)
    {
        try
        {
            platformView.Start(game);
        }
        catch (Exception e)
        {
            lastError = e;
            VirtualView?.RaiseGameFaulted(e);
        }
    }

    private void OnPlatformGameStarted(object? sender, EventArgs e)
    {
        lastError = null;
        VirtualView?.RaiseGameStarted();
    }

    private void OnPlatformGameStopped(object? sender, EventArgs e)
    {
        var platformView = PlatformView;
        var pending = pendingGame;
        pendingGame = null;
        if (pending != null && platformView != null && ReferenceEquals(VirtualView?.Game, pending))
        {
            startedGame = pending;
            StartPlatformGame(platformView, pending);
            return;
        }

        VirtualView?.RaiseGameStopped();
    }

    private void OnPlatformGameFaulted(object? sender, Exception error)
    {
        lastError = error;
        VirtualView?.RaiseGameFaulted(error);
    }
}
