# Embedding Stride in a UI application

Stride normally creates and owns its window. An embedding host instead gives Stride a surface inside a UI control. This lets a game run as part of a WinUI 3 or .NET MAUI page while the page keeps its own layout, controls and scene code.

## WinUI 3

The WinUI 3 host is `Stride.WinUI.StrideView`, a `UserControl` that wraps a `SwapChainPanel`.

```xml
<winui:StrideView x:Name="StrideView" />
```

```csharp
var game = new MyGame();
StrideView.Start(game);
```

The application defines its own `Game` subclass. `Game.BuildSceneContent` (or `LoadContent`) is the place to create procedural models, add entities and load assets such as `Content.Load<Model>(...)`. The game object stays owned by the application code until `Start` hands it to the view; the view owns and disposes it when it stops.

`StrideView` keeps the game loop on a background game thread. It starts the game when the control is loaded and has a non-zero drawable size, and it forwards resizes and focus changes through `ISwapChainPanelProvider`. `GameContextWinUI3` and `GameWindowWinUI3` connect that provider to the D3D11/D3D12 swap chain. `WinUIInputBridge` turns pointer and keyboard events into a simulated Stride input source, applied at the start of each frame through `Game.FrameStarting`; the source is attached when `Game.GameInitialized` fires.

The host can observe `GameStarted`, `GameStopped` and `GameFaulted`, and can read `IsRunning`, `CurrentGame`, `LastError`, `Start(Game)` and `Stop()`. Resizing does not recreate the control or the game. Stopping a game disposes it, so starting again requires a new `Game` instance.

### Scene changes from UI code

UI events run on the UI thread, while the scene runs on the game thread. Changing an entity's transform or adding entities directly from a slider handler races with the game update and render loop.

The samples therefore expose thread-safe fields or properties on the application's game class and apply them in `UpdateSceneContent` on the game thread. This keeps full scene control in application code without exposing `SceneSystem` to the UI thread. A future convenience helper on `StrideView` such as `PostToGameThread(Action<Scene>)` would allow arbitrary scene edits with the same guarantee.

### Comparison with the old UWP sample

The earlier UWP sample ran the game directly from the page:

```csharp
Game = new Game();
Game.UnhandledException += Game_UnhandledException;
Game.Run(new GameContextUWPXaml(SwapChainPanel));
```

Its sliders found an entity by name and changed `Transform` properties directly on the UI thread. That is short and easy to read in a demo, but it has several problems for a reusable host:

- The UI thread mutates the scene while the game thread updates and draws it.
- The UI knows scene internals (`SceneSystem`, `RootScene`, entity names and transforms).
- Starting the game in the page constructor does not wait for the panel to be loaded or sized.
- Each page duplicates hosting, resize, focus, input, disposal and restart logic.
- Exceptions are handled by a page-specific `UnhandledException` dialog instead of a reusable control contract.

The WinUI 3 control keeps the useful part of the UWP sample, namely defining and extending the scene in application code, and moves lifecycle, surface and input handling behind a reusable control. It also provides the same abstraction that the .NET MAUI handler uses.

## .NET MAUI

`Stride.Maui.StrideView` is the MAUI equivalent of the WinUI 3 control. Register `StrideViewHandler` in `MauiProgram`, place `StrideView` in XAML and call `Start(Game)` or set `Game`. It exposes the same events and state (`GameStarted`, `GameStopped`, `GameFaulted`, `IsRunning`, `CurrentGame`, `LastError`, `Stop`).

The handler adapts each platform to the same shared engine pieces:

- **Windows** uses `Stride.WinUI.StrideView` and the WinUI 3 swap-chain panel path.
- **Android** uses a `SurfaceView` that exposes its `ANativeWindow` as an `INativeSurfaceProvider`. Stride creates a Vulkan surface with `VK_KHR_android_surface`, and `TouchInputBridge` converts touch events into pointer input and a simulated left mouse button for the primary finger.
- **iOS** uses a `UIView` whose layer is a `CAMetalLayer`. Stride creates the Vulkan surface with `VK_EXT_metal_surface` (MoltenVK), and the same touch bridge maps touches. The sample sets `StrideUISceneManifest=false` so the MAUI UIKit lifecycle stays in control of the manifest.

On Android and iOS the shared `GameContextNativeSurface` and `GameWindowNativeSurface` report the surface size, visibility and focus to the game loop. `GamePlatformAndroid` and `GamePlatformiOS` select the native-surface window and graphics device for that context. Swap-chain recreation uses the current native surface, so a resized mobile view does not restart the game.

The mobile targets are built and checked at compile time; device and simulator behavior still needs validation on real Android and iOS hardware.
