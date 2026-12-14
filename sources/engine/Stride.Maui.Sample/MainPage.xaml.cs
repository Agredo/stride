// Copyright (c) .NET Foundation and Contributors (https://dotnetfoundation.org/ & https://stride3d.net)
// Distributed under the MIT license. See the LICENSE.md file in the project root for more information.

using Stride.Embedding.SphereGame;

namespace Stride.Maui.Sample;

public partial class MainPage : ContentPage
{
    private SphereGame? game;

    public MainPage()
    {
        InitializeComponent();

        Stride.GameStarted += (_, _) => StatusText.Text = "Running";
        Stride.GameStopped += (_, _) =>
        {
            if (!StatusText.Text.StartsWith("Error", StringComparison.Ordinal))
                StatusText.Text = "Stopped";
        };
        Stride.GameFaulted += (_, error) => StatusText.Text = "Error: " + error.Message;

        UpdateSphereInfo();
        StartGame();
    }

    private void StartGame()
    {
        var newGame = new SphereGame();
        ApplySliderValues(newGame);
        game = newGame;
        Stride.Game = newGame;
    }

    private void ApplySliderValues(SphereGame target)
    {
        target.SphereX = (float)SliderX.Value;
        target.SphereY = (float)SliderY.Value;
        target.SphereZ = (float)SliderZ.Value;
        target.SphereScale = (float)SliderSize.Value;
    }

    private void OnSphereSliderChanged(object sender, ValueChangedEventArgs e)
    {
        if (game != null)
            ApplySliderValues(game);
        UpdateSphereInfo();
    }

    private void UpdateSphereInfo()
    {
        if (SphereInfoText == null || SliderX == null || SliderY == null || SliderZ == null || SliderSize == null)
            return;

        SphereInfoText.Text = $"Position ({SliderX.Value:0.00}, {SliderY.Value:0.00}, {SliderZ.Value:0.00}) · Size {SliderSize.Value:0.00}";
    }

    private void OnStartClicked(object sender, EventArgs e)
    {
        if (!Stride.IsRunning)
            StartGame();
    }

    private void OnStopClicked(object sender, EventArgs e)
    {
        Stride.Stop();
    }
}
