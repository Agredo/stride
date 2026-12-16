// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using System;
using Stride.Engine;
using Stride.Games;

namespace Stride.Maui;

/// <summary>
/// Runs the work of the native views of <see cref="StrideView"/> on the game thread, before the input system reads its sources.
/// </summary>
internal sealed class HostUpdateSystem : GameSystemBase
{
    private readonly Game game;
    private readonly Action<Game> update;

    public HostUpdateSystem(Game game, Action<Game> update)
        : base(game.Services)
    {
        this.game = game;
        this.update = update;
        Enabled = true;
        UpdateOrder = InputSystem.DefaultUpdateOrder - 1;
    }

    public override void Update(GameTime gameTime) => update(game);
}
