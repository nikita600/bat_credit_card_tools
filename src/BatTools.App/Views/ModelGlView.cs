using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using BatTools.Rendering;
using BatTools.Rendering.OpenGL;
using Silk.NET.OpenGL;

namespace BatTools.App.Views;

/// <summary>
/// Draws a <see cref="ModelScene"/> with OpenGL (see <see cref="ModelGlRenderer"/>). The view model builds the scene when the pose or
/// the display settings change and bumps <see cref="SceneStamp"/>; the viewpoint (yaw, pitch, zoom, pan) only redraws. The mouse
/// gestures are taken by an <see cref="OrbitSurface"/> laid over this view, because a GL control is not hit-tested. When the GL context or the shaders cannot be created
/// <see cref="GlFailed"/> is set, so the viewer can fall back to the software picture, and <see cref="GlStatus"/> says why.
/// </summary>
public sealed class ModelGlView : OpenGlControlBase
{
    public static readonly StyledProperty<ModelScene?> SceneProperty =
        AvaloniaProperty.Register<ModelGlView, ModelScene?>(nameof(Scene));

    /// <summary>Changes whenever the scene was rebuilt in place (the scene object stays the same).</summary>
    public static readonly StyledProperty<int> SceneStampProperty =
        AvaloniaProperty.Register<ModelGlView, int>(nameof(SceneStamp));

    /// <summary>A whole city (instanced map pieces) instead of one scene; when set it is drawn and <see cref="Scene"/> is ignored.</summary>
    public static readonly StyledProperty<CityScene?> CityProperty =
        AvaloniaProperty.Register<ModelGlView, CityScene?>(nameof(City));

    /// <summary>Changes whenever the city's instance list or meshes changed (the city object stays the same).</summary>
    public static readonly StyledProperty<int> CityStampProperty =
        AvaloniaProperty.Register<ModelGlView, int>(nameof(CityStamp));

    public static readonly StyledProperty<bool> ShowSpawnLabelsProperty =
        AvaloniaProperty.Register<ModelGlView, bool>(nameof(ShowSpawnLabels));

    public static readonly StyledProperty<double> YawProperty =
        AvaloniaProperty.Register<ModelGlView, double>(nameof(Yaw), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> PitchProperty =
        AvaloniaProperty.Register<ModelGlView, double>(nameof(Pitch), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> ViewZoomProperty =
        AvaloniaProperty.Register<ModelGlView, double>(nameof(ViewZoom), 1, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> PanXProperty =
        AvaloniaProperty.Register<ModelGlView, double>(nameof(PanX), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> PanYProperty =
        AvaloniaProperty.Register<ModelGlView, double>(nameof(PanY), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>Draw from the <see cref="Fly"/> camera (perspective) instead of the orbit values (orthographic, as the software view).</summary>
    public static readonly StyledProperty<bool> FlyModeProperty =
        AvaloniaProperty.Register<ModelGlView, bool>(nameof(FlyMode));

    public static readonly StyledProperty<FlyCamera?> FlyProperty =
        AvaloniaProperty.Register<ModelGlView, FlyCamera?>(nameof(Fly));

    /// <summary>Changes whenever the fly camera was moved (the camera object stays the same).</summary>
    public static readonly StyledProperty<int> CameraStampProperty =
        AvaloniaProperty.Register<ModelGlView, int>(nameof(CameraStamp));

    public static readonly StyledProperty<bool> GlFailedProperty =
        AvaloniaProperty.Register<ModelGlView, bool>(nameof(GlFailed), defaultBindingMode: BindingMode.OneWayToSource);

    public static readonly StyledProperty<string> GlStatusProperty =
        AvaloniaProperty.Register<ModelGlView, string>(nameof(GlStatus), "", defaultBindingMode: BindingMode.OneWayToSource);

    private ModelGlRenderer? _renderer;

    public ModelScene? Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public int SceneStamp { get => GetValue(SceneStampProperty); set => SetValue(SceneStampProperty, value); }
    public CityScene? City { get => GetValue(CityProperty); set => SetValue(CityProperty, value); }
    public int CityStamp { get => GetValue(CityStampProperty); set => SetValue(CityStampProperty, value); }
    public bool ShowSpawnLabels { get => GetValue(ShowSpawnLabelsProperty); set => SetValue(ShowSpawnLabelsProperty, value); }
    internal IReadOnlyList<(Vector3 Projected, string Caption)> VisibleSpawnLabels { get; private set; } = [];
    internal event Action? SpawnLabelsChanged;
    public bool FlyMode { get => GetValue(FlyModeProperty); set => SetValue(FlyModeProperty, value); }
    public FlyCamera? Fly { get => GetValue(FlyProperty); set => SetValue(FlyProperty, value); }
    public int CameraStamp { get => GetValue(CameraStampProperty); set => SetValue(CameraStampProperty, value); }
    public double Yaw { get => GetValue(YawProperty); set => SetValue(YawProperty, value); }
    public double Pitch { get => GetValue(PitchProperty); set => SetValue(PitchProperty, value); }
    public double ViewZoom { get => GetValue(ViewZoomProperty); set => SetValue(ViewZoomProperty, value); }
    public double PanX { get => GetValue(PanXProperty); set => SetValue(PanXProperty, value); }
    public double PanY { get => GetValue(PanYProperty); set => SetValue(PanYProperty, value); }

    /// <summary>True once the GL context or the shaders failed; the view then draws nothing.</summary>
    public bool GlFailed { get => GetValue(GlFailedProperty); set => SetValue(GlFailedProperty, value); }

    /// <summary>The GL renderer and version, or the reason GL could not be used.</summary>
    public string GlStatus { get => GetValue(GlStatusProperty); set => SetValue(GlStatusProperty, value); }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);
        try
        {
            var api = GL.GetApi(name => gl.GetProcAddress(name));
            _renderer = ModelGlRenderer.Create(api, GlVersion.Type == GlProfileType.OpenGLES);
            GlStatus = _renderer.Info;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException)
        {
            Fail(exception.Message);
        }
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        _renderer?.Dispose();
        _renderer = null;
        base.OnOpenGlDeinit(gl);
    }

    protected override void OnOpenGlLost()
    {
        // The context is gone and with it every GL object: just forget them (the next OnOpenGlInit builds new ones).
        _renderer = null;
        base.OnOpenGlLost();
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (_renderer is null)
            return;
        var scene = Scene;
        var city = City;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var width = (int)Math.Round(Bounds.Width * scale);
        var height = (int)Math.Round(Bounds.Height * scale);
        try
        {
            if (city is not null)
            {
                var matrices = CityCamera(city);
                RenderCity(city, matrices, fb, width, height);
                if (_renderer.CityUploadsPending)
                    RequestNextFrameRendering(); // more meshes wait for the GPU: draw again to take the next few
                if (_renderer.LastError is { } cityError)
                    GlStatus = $"{_renderer.Info} · GL error {cityError}";
                return;
            }
            if (scene is null)
            {
                // Nothing to show yet: an empty scene clears to the background.
                scene = EmptyScene;
            }
            if (FlyMode && Fly is { } fly)
            {
                _renderer.Render(scene, fly.ToMatrices((float)Bounds.Width, (float)Bounds.Height), fb, width, height);
            }
            else
            {
                var view = new ModelViewSettings((float)Yaw, (float)Pitch, (float)ViewZoom, PanX: (float)PanX, PanY: (float)PanY);
                _renderer.Render(scene, view, fb, width, height, (float)Bounds.Width, (float)Bounds.Height);
            }
            if (_renderer.LastError is { } error)
                GlStatus = $"{_renderer.Info} · GL error {error}";
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException or EntryPointNotFoundException)
        {
            Fail(exception.Message);
        }
    }

    private void RenderCity(CityScene city, CameraMatrices camera, int framebuffer, int width, int height)
    {
        if (_renderer is not { } renderer)
            return;

        if (!ShowSpawnLabels || DataContext is not ViewModels.CityViewerViewModel model)
        {
            renderer.RenderCity(city, camera, framebuffer, width, height);
            return;
        }

        var candidates = model.SpawnLabels()
            .Select(label => (Label: label, Visible: camera.TryProjectLabel(label.Position, label.Position, out var projected), Projected: projected))
            .Where(label => label.Visible)
            .OrderBy(label => label.Projected.Z)
            .Take(96)
            .ToArray();
        var positions = candidates.Select(candidate => candidate.Label.Position).ToArray();
        Span<bool> visible = stackalloc bool[candidates.Length];
        renderer.RenderCity(city, camera, framebuffer, width, height, positions, visible);
        var labels = new List<(Vector3, string)>();
        for (var i = 0; i < visible.Length; i++)
            if (visible[i])
                labels.Add((candidates[i].Projected, candidates[i].Label.Caption));

        VisibleSpawnLabels = labels;
        SpawnLabelsChanged?.Invoke();
    }

    private CameraMatrices CityCamera(CityScene city) => FlyMode && Fly is { } fly
        ? fly.ToMatrices((float)Bounds.Width, (float)Bounds.Height, cameraRelative: true)
        : new ModelCamera(new ModelViewSettings((float)Yaw, (float)Pitch, (float)ViewZoom, PanX: (float)PanX, PanY: (float)PanY),
            city.FitMin, city.FitMax, city.DepthRadius, (float)Bounds.Width, (float)Bounds.Height).ToMatrices();

    private static readonly ModelScene EmptyScene = new ModelSceneBuilder().Build([], [], new ModelViewSettings());

    private void Fail(string reason)
    {
        _renderer?.Dispose();
        _renderer = null;
        GlStatus = $"OpenGL failed: {reason}";
        GlFailed = true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SceneProperty || change.Property == SceneStampProperty || change.Property == YawProperty ||
            change.Property == PitchProperty || change.Property == ViewZoomProperty || change.Property == PanXProperty ||
            change.Property == PanYProperty || change.Property == BoundsProperty || change.Property == FlyModeProperty ||
            change.Property == FlyProperty || change.Property == CameraStampProperty || change.Property == CityProperty ||
            change.Property == CityStampProperty || change.Property == ShowSpawnLabelsProperty)
        {
            if (VisibleSpawnLabels.Count > 0)
            {
                VisibleSpawnLabels = [];
                SpawnLabelsChanged?.Invoke();
            }
            RequestNextFrameRendering();
        }
    }
}
