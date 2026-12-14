// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using System;
using Stride.Core.Mathematics;
using Stride.Graphics;

namespace Stride.Games;

/// <summary>
/// A <see cref="GameWindow"/> that renders into a WinUI 3 <c>SwapChainPanel</c>.
/// </summary>
internal sealed class GameWindowWinUI3 : GameWindow<ISwapChainPanelProvider>
{
    private const int DefaultWidth = 800;
    private const int DefaultHeight = 480;

    private ISwapChainPanelProvider panel;
    private WindowHandle windowHandle;
    private int requestedWidth;
    private int requestedHeight;
    private bool isMouseVisible = true;
    private bool focused;

    public override bool AllowUserResizing
    {
        get => false;
        set { }
    }

    public override Rectangle ClientBounds
    {
        get
        {
            var width = panel?.Width ?? 0;
            var height = panel?.Height ?? 0;
            if (width <= 0 || height <= 0)
            {
                width = requestedWidth > 0 ? requestedWidth : DefaultWidth;
                height = requestedHeight > 0 ? requestedHeight : DefaultHeight;
            }

            return new Rectangle(0, 0, width, height);
        }
    }

    public override DisplayOrientation CurrentOrientation => DisplayOrientation.Default;

    public override bool IsMinimized => panel != null && (panel.Width <= 0 || panel.Height <= 0);

    public override bool Focused => focused;

    public override bool IsMouseVisible
    {
        get => isMouseVisible;
        set => isMouseVisible = value;
    }

    public override WindowHandle NativeWindow => windowHandle;

    public override bool Visible
    {
        get => panel?.IsVisible ?? false;
        set { }
    }

    public override double Opacity
    {
        get => 1.0;
        set { }
    }

    public override bool IsBorderLess
    {
        get => true;
        set { }
    }

    internal override bool UsesExclusiveFullscreen => false;

    public override void BeginScreenDeviceChange(bool willBeFullScreen)
    {
    }

    public override void EndScreenDeviceChange(int clientWidth, int clientHeight)
    {
    }

    protected internal override void SetSupportedOrientations(DisplayOrientation orientations)
    {
    }

    protected override void SetTitle(string title)
    {
    }

    protected override void Initialize(GameContext<ISwapChainPanelProvider> context)
    {
        panel = context.Control ?? throw new ArgumentNullException(nameof(context.Control));
        requestedWidth = context.RequestedWidth;
        requestedHeight = context.RequestedHeight;
        windowHandle = new WindowHandle(AppContextType.WinUI3, panel, IntPtr.Zero);
        focused = panel.IsFocused;
        panel.SizeChanged += OnPanelSizeChanged;
        panel.FocusChanged += OnPanelFocusChanged;
    }

    internal override void Resize(int width, int height)
    {
        requestedWidth = width;
        requestedHeight = height;
    }

    internal override void Run()
    {
        InitCallback?.Invoke();

        while (!Exiting)
        {
            RunCallback?.Invoke();
        }

        ExitCallback?.Invoke();
    }

    protected override void Destroy()
    {
        if (panel != null)
        {
            panel.SizeChanged -= OnPanelSizeChanged;
            panel.FocusChanged -= OnPanelFocusChanged;
            panel = null;
        }

        base.Destroy();
    }

    private void OnPanelSizeChanged(object sender, EventArgs e)
    {
        OnClientSizeChanged(sender, e);
    }

    private void OnPanelFocusChanged(object sender, EventArgs e)
    {
        // An embedded game keeps running while the host control does not have focus,
        // so focus only updates Window.Focused and does not deactivate the game.
        focused = panel?.IsFocused ?? false;
    }
}
