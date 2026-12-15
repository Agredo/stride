// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using System;
using Stride.Core.Mathematics;
using Stride.Engine;
using Stride.Embedding.SphereGame;
using Stride.Games;
using Stride.Rendering;
using Stride.Rendering.Materials;
using Stride.Rendering.Materials.ComputeColors;
using Stride.Rendering.ProceduralModels;

namespace Stride.WinUI.Sample;

/// <summary>
/// Defines the sample scene in the WinUI application code.
/// </summary>
public sealed class WinUISphereGame : EmbeddedSceneGame
{
    private volatile float sphereX;
    private volatile float sphereY = 0.5f;
    private volatile float sphereZ;
    private volatile float sphereScale = 1f;

    private Entity sphereEntity = null!;

    /// <summary>
    /// Gets or sets the horizontal position of the sphere.
    /// </summary>
    public float SphereX
    {
        get => sphereX;
        set => sphereX = value;
    }

    /// <summary>
    /// Gets or sets the vertical position of the sphere.
    /// </summary>
    public float SphereY
    {
        get => sphereY;
        set => sphereY = value;
    }

    /// <summary>
    /// Gets or sets the depth position of the sphere.
    /// </summary>
    public float SphereZ
    {
        get => sphereZ;
        set => sphereZ = value;
    }

    /// <summary>
    /// Gets or sets the size multiplier of the sphere.
    /// </summary>
    public float SphereScale
    {
        get => sphereScale;
        set => sphereScale = value;
    }

    /// <inheritdoc/>
    protected override void BuildSceneContent(Scene scene)
    {
        var sphereMaterial = Material.New(GraphicsDevice, new MaterialDescriptor
        {
            Attributes =
            {
                Diffuse = new MaterialDiffuseMapFeature(new ComputeColor(new Color4(0.55f, 0.55f, 0.55f, 1f))),
                DiffuseModel = new MaterialDiffuseLambertModelFeature(),
                MicroSurface = new MaterialGlossinessMapFeature(new ComputeFloat(0.65f)),
                Specular = new MaterialMetalnessMapFeature(new ComputeFloat(1f)),
                SpecularModel = CreateSpecularModel(),
            },
        });
        var sphereModel = new ProceduralModelDescriptor(new SphereProceduralModel
        {
            Radius = 0.5f,
            Tessellation = 30,
            MaterialInstance = { Material = sphereMaterial },
        }).GenerateModel(Services);

        sphereEntity = new Entity("Sphere") { new ModelComponent { Model = sphereModel } };
        sphereEntity.Transform.Position = new Vector3(sphereX, sphereY, sphereZ);
        sphereEntity.Transform.Scale = new Vector3(sphereScale);
        scene.Entities.Add(sphereEntity);

        // Load application assets on the game thread here, for example:
        // var model = Content.Load<Model>("Models/MyModel");
        // scene.Entities.Add(new Entity("MyModel") { new ModelComponent { Model = model } });
    }

    /// <inheritdoc/>
    protected override void UpdateSceneContent(GameTime gameTime)
    {
        sphereEntity.Transform.Position = new Vector3(sphereX, sphereY, sphereZ);
        sphereEntity.Transform.Scale = new Vector3(MathF.Max(0.05f, sphereScale));
    }
}
