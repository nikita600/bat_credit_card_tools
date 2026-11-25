using System.Numerics;
using System.Runtime.CompilerServices;
using Silk.NET.OpenGL;

namespace BatTools.Rendering.OpenGL;

/// <summary>
/// Draws a <see cref="ModelScene"/> with OpenGL 3.3 core or OpenGL ES 3.0 (Avalonia on Windows runs on ANGLE, i.e. ES), so the
/// shaders use only the syntax both share. The look is the software renderer's: flat grey light from one direction, sprites fetched
/// texel by texel from the atlas (no filtering), vertex colours for skin weights, cyan outlines, orange bones and yellow joints.
/// </summary>
/// <remarks>
/// Turning, panning and zooming change uniforms only; vertex buffers are uploaded when <see cref="ModelScene.Version"/> changes and the
/// atlas when its object changes. All calls must come from the thread that owns the GL context.
/// </remarks>
public sealed unsafe class ModelGlRenderer : IDisposable
{
    private const string FillVertexShader = """
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec2 aUv;
        layout(location = 2) in vec4 aRect;
        layout(location = 3) in vec4 aColour;
        layout(location = 4) in float aMode;
        uniform mat4 uClip;
        uniform vec3 uOffset;
        uniform vec3 uMapTint;
        out vec3 vModel;
        out vec2 vUv;
        out vec4 vColour;
        flat out vec4 vRect;
        flat out float vMode;
        void main() {
            vec3 world = aPos + uOffset;
            vModel = world;
            vUv = aUv;
            vColour = aColour;
            if (aMode > 2.5 && aColour.a > 0.5)
                vColour.rgb = floor((round(aColour.rgb * 255.0) + uMapTint) * 0.5) / 255.0;
            vRect = aRect;
            vMode = aMode;
            gl_Position = uClip * vec4(world, 1.0);
        }
        """;

    // The light level is computed per pixel from the face normal (the cross product of the screen derivatives of the model position,
    // so it is flat per triangle), turned away from the viewer and into screen space: the software renderer's Shade().
    private const string FillFragmentShader = """
        uniform sampler2D uAtlas;
        uniform vec2 uFogRange;
        uniform mat3 uRot;
        uniform vec3 uViewDir;
        uniform vec3 uEye;
        uniform float uPersp;
        in vec3 vModel;
        in vec2 vUv;
        in vec4 vColour;
        flat in vec4 vRect;
        flat in float vMode;
        layout(location = 0) out vec4 fragColour;

        float lightLevel() {
            vec3 n = cross(dFdx(vModel), dFdy(vModel));
            float len = length(n);
            if (len == 0.0) return 0.6;
            n /= len;
            // Turn the normal away from the viewer (the software renderer flips its screen space normal to z >= 0, which is this).
            vec3 d = uPersp > 0.5 ? vModel - uEye : uViewDir;
            if (dot(n, d) < 0.0) n = -n;
            vec3 s = uRot * n;
            return 0.3 + 0.7 * clamp(dot(s, normalize(vec3(-0.4, -0.5, 0.75))), 0.0, 1.0);
        }

        void main() {
            float level = lightLevel();
            vec3 colour;
            if (vMode < 0.5) {
                colour = vec3(floor(level * 230.0) / 255.0);
            } else if (vMode < 1.5 || vMode > 3.5) {
                ivec2 size = ivec2(vRect.zw);
                ivec2 texel = clamp(ivec2(vUv * vRect.zw), ivec2(0), size - 1);
                vec4 texelColour = texelFetch(uAtlas, ivec2(vRect.xy) + texel, 0);
                if (texelColour.a == 0.0) discard;
                vec3 modulation = vMode > 3.5 ? vColour.rgb * (255.0 / 128.0) : vec3(0.6 + 0.4 * level);
                colour = min(texelColour.rgb * modulation, vec3(1.0));
            } else if (vMode > 2.5) {
                colour = vColour.rgb;
            } else {
                colour = min(vColour.rgb * (0.45 + 0.55 * level), vec3(1.0));
            }
            if (uFogRange.y > uFogRange.x) {
                float depth = dot(vModel - uEye, uViewDir);
                // GTE depth cue interpolates in reciprocal camera depth.
                float fog = (1.0 - uFogRange.x / max(depth, uFogRange.x))
                    / (1.0 - uFogRange.x / uFogRange.y);
                colour *= 1.0 - clamp(fog, 0.0, 1.0);
            }
            fragColour = vec4(colour, 1.0);
        }
        """;

    // Outline segments. A polygon facing away is moved out of the clip volume here (a GPU cannot cull lines); the normal is
    // the one the software renderer tests, (v1 - v0) x (v2 - v0), and it faces away when its screen z is positive.
    private const string EdgeVertexShader = """
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        uniform mat4 uClip;
        uniform vec3 uViewDir;
        uniform vec3 uEye;
        uniform float uPersp;
        uniform float uBias;
        uniform float uCull;
        uniform vec3 uOffset;
        void main() {
            vec3 world = aPos + uOffset;
            vec4 p = uClip * vec4(world, 1.0);
            p.z -= uBias;
            vec3 d = uPersp > 0.5 ? world - uEye : uViewDir;
            if (uCull > 0.5 && dot(aNormal, d) > 0.0) p = vec4(2.0, 2.0, 2.0, 1.0);
            gl_Position = p;
        }
        """;

    private const string EdgeFragmentShader = """
        layout(location = 0) out vec4 fragColour;
        void main() { fragColour = vec4(0.0, 224.0 / 255.0, 1.0, 1.0); }
        """;

    private const string ColourVertexShader = """
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec4 aColour;
        uniform mat4 uClip;
        uniform float uPointSize;
        uniform vec3 uOffset;
        out vec4 vColour;
        void main() {
            vColour = aColour;
            gl_PointSize = uPointSize;
            gl_Position = uClip * vec4(aPos + uOffset, 1.0);
        }
        """;

    private const string ColourFragmentShader = """
        in vec4 vColour;
        layout(location = 0) out vec4 fragColour;
        void main() { fragColour = vec4(vColour.rgb, 1.0); }
        """;

    private const string SkyVertexShader = """
        uniform vec4 uScreenRect;
        out vec2 vUv;
        void main() {
            vUv = vec2(float(gl_VertexID & 1), float(gl_VertexID >> 1));
            vec2 pixel = uScreenRect.xy + vUv * uScreenRect.zw;
            gl_Position = vec4(pixel.x / 160.0 - 1.0, 1.0 - pixel.y / 120.0, 0.0, 1.0);
        }
        """;

    private const string SkyFragmentShader = """
        uniform sampler2D uAtlas;
        uniform vec4 uSprite;
        in vec2 vUv;
        layout(location = 0) out vec4 fragColour;
        void main() {
            ivec2 size = ivec2(uSprite.zw);
            ivec2 pixel = clamp(ivec2(vUv * uSprite.zw), ivec2(0), size - 1);
            vec4 texel = texelFetch(uAtlas, ivec2(uSprite.xy) + pixel, 0);
            if (texel.a == 0.0) discard;
            fragColour = vec4(texel.rgb * (70.0 / 128.0), 1.0);
        }
        """;

    private readonly GL _gl;
    private readonly bool _es;
    private readonly Program _fill, _edge, _colour, _sky;
    private readonly uint _skyVao;
    private uint[] _visibilityQueries = [];
    private readonly Mesh _fillMesh, _edgeMesh, _boneMesh, _jointMesh;
    private readonly uint _dummyTexture;
    private uint _atlasTexture;
    private SpriteAtlas? _atlas;
    private ModelScene? _uploaded;
    private int _uploadedVersion = -1;
    private bool _disposed;

    private ModelGlRenderer(GL gl, bool es)
    {
        _gl = gl;
        _es = es;
        Info = $"{gl.GetStringS(StringName.Renderer)} · {gl.GetStringS(StringName.Version)}";

        _fill = new Program(gl, es, FillVertexShader, FillFragmentShader, "uMapTint", "uClip", "uRot", "uAtlas", "uFogRange", "uViewDir", "uEye", "uPersp", "uOffset");
        _edge = new Program(gl, es, EdgeVertexShader, EdgeFragmentShader, "uClip", "uViewDir", "uEye", "uPersp", "uBias", "uCull", "uOffset");
        _colour = new Program(gl, es, ColourVertexShader, ColourFragmentShader, "uClip", "uPointSize", "uOffset");

        _sky = new Program(gl, es, SkyVertexShader, SkyFragmentShader, "uScreenRect", "uSprite", "uAtlas");
        _skyVao = gl.GenVertexArray();

        _fillMesh = NewFillMesh(gl);
        _edgeMesh = NewEdgeMesh(gl);
        _boneMesh = NewColourMesh(gl);
        _jointMesh = NewColourMesh(gl);

        _dummyTexture = CreateTexture(1, 1, [255, 255, 255, 255]);
    }

    private static Mesh NewFillMesh(GL gl) => new(gl, (uint)Unsafe.SizeOf<FillVertex>(),
        new Attribute(0, 3, VertexAttribPointerType.Float, false, 0),
        new Attribute(1, 2, VertexAttribPointerType.Float, false, 12),
        new Attribute(2, 4, VertexAttribPointerType.Float, false, 20),
        new Attribute(3, 4, VertexAttribPointerType.UnsignedByte, true, 36),
        new Attribute(4, 1, VertexAttribPointerType.Float, false, 40));

    private static Mesh NewColourMesh(GL gl) => new(gl, (uint)Unsafe.SizeOf<ColourVertex>(),
        new Attribute(0, 3, VertexAttribPointerType.Float, false, 0),
        new Attribute(1, 4, VertexAttribPointerType.UnsignedByte, true, 12));

    private static Mesh NewEdgeMesh(GL gl) => new(gl, (uint)Unsafe.SizeOf<EdgeVertex>(),
        new Attribute(0, 3, VertexAttribPointerType.Float, false, 0),
        new Attribute(1, 3, VertexAttribPointerType.Float, false, 12));

    /// <summary>GL renderer and version strings, for the status line.</summary>
    public string Info { get; }

    /// <summary>The first GL error seen while drawing, or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Compiles the shaders and creates the buffers; throws <see cref="InvalidOperationException"/> with the compiler log when that fails.</summary>
    public static ModelGlRenderer Create(GL gl, bool openGlEs) => new(gl, openGlEs);

    /// <summary>Draws with the orbit camera of <paramref name="view"/> (the software renderer's placement), the viewport in logical units.</summary>
    public void Render(ModelScene scene, ModelViewSettings view, int framebuffer, int pixelWidth, int pixelHeight, float logicalWidth, float logicalHeight) =>
        Render(scene, new ModelCamera(view, scene.FitMin, scene.FitMax, scene.DepthRadius, logicalWidth, logicalHeight).ToMatrices(), framebuffer, pixelWidth, pixelHeight);

    public void Render(ModelScene scene, in CameraMatrices camera, int framebuffer, int pixelWidth, int pixelHeight)
    {
        if (_disposed || pixelWidth <= 0 || pixelHeight <= 0)
            return;
        var gl = _gl;
        BeginFrame(framebuffer, pixelWidth, pixelHeight);
        Upload(scene);
        if (scene.IsEmpty)
        {
            CheckError();
            return;
        }

        var clip = camera.Clip;
        var rotation = camera.Rotation;
        var persp = camera.Perspective ? 1f : 0f;
        var settings = scene.Settings;

        if (scene.FillCount > 0)
        {
            gl.UseProgram(_fill.Id);
            gl.Uniform2(_fill.Uniform("uFogRange"), 0f, 0f);
            gl.UniformMatrix4(_fill.Uniform("uClip"), false, clip);
            gl.UniformMatrix3(_fill.Uniform("uRot"), false, rotation);
            gl.Uniform3(_fill.Uniform("uViewDir"), camera.ViewDirection.X, camera.ViewDirection.Y, camera.ViewDirection.Z);
            gl.Uniform3(_fill.Uniform("uEye"), camera.Eye.X, camera.Eye.Y, camera.Eye.Z);
            gl.Uniform1(_fill.Uniform("uPersp"), persp);
            gl.Uniform3(_fill.Uniform("uOffset"), 0f, 0f, 0f);
            gl.ActiveTexture(TextureUnit.Texture0);
            gl.BindTexture(TextureTarget.Texture2D, _atlasTexture != 0 ? _atlasTexture : _dummyTexture);
            gl.Uniform1(_fill.Uniform("uAtlas"), 0);
            // The software renderer drops polygons whose screen winding is clockwise on the y-down screen, which is counter clockwise
            // after the y flip of clip space: with the default front face (counter clockwise) these are the back faces.
            if (settings.CullBackfaces)
            {
                gl.Enable(EnableCap.CullFace);
                gl.CullFace(TriangleFace.Back);
                gl.FrontFace(FrontFaceDirection.Ccw);
            }
            else
            {
                gl.Disable(EnableCap.CullFace);
            }
            // In perspective the depth is not linear, so a fixed push of the outlines does not work at every distance: the faces go
            // back a little instead, by the slope of each polygon.
            var offset = camera.Perspective && settings.Edges && settings.Solid;
            if (offset)
            {
                gl.Enable(EnableCap.PolygonOffsetFill);
                gl.PolygonOffset(1f, 1f);
            }
            gl.BindVertexArray(_fillMesh.Vao);
            gl.DrawArrays(PrimitiveType.Triangles, 0, (uint)scene.FillCount);
            if (offset)
                gl.Disable(EnableCap.PolygonOffsetFill);
            gl.Disable(EnableCap.CullFace);
        }

        if (scene.EdgeCount > 0)
        {
            gl.UseProgram(_edge.Id);
            gl.UniformMatrix4(_edge.Uniform("uClip"), false, clip);
            gl.Uniform3(_edge.Uniform("uViewDir"), camera.ViewDirection.X, camera.ViewDirection.Y, camera.ViewDirection.Z);
            gl.Uniform3(_edge.Uniform("uEye"), camera.Eye.X, camera.Eye.Y, camera.Eye.Z);
            gl.Uniform1(_edge.Uniform("uPersp"), persp);
            gl.Uniform1(_edge.Uniform("uCull"), settings.CullBackfaces ? 1f : 0f);
            gl.Uniform3(_edge.Uniform("uOffset"), 0f, 0f, 0f);
            if (settings.Solid)
            {
                // Over the faces they outline: pass at equal depth, with a small push towards the viewer (the software bias).
                gl.Uniform1(_edge.Uniform("uBias"), camera.EdgeDepthBias); // 0 in perspective: the faces are pushed back instead
                gl.DepthFunc(DepthFunction.Lequal);
            }
            else
            {
                // Pure wireframe hides nothing.
                gl.Uniform1(_edge.Uniform("uBias"), 0f);
                gl.Disable(EnableCap.DepthTest);
            }
            gl.BindVertexArray(_edgeMesh.Vao);
            gl.DrawArrays(PrimitiveType.Lines, 0, (uint)scene.EdgeCount);
            gl.Enable(EnableCap.DepthTest);
            gl.DepthFunc(DepthFunction.Less);
        }

        if (scene.BoneCount > 0 || scene.MarkerCount > 0)
        {
            // Bones, joints and map markers are always on top.
            gl.Disable(EnableCap.DepthTest);
            gl.UseProgram(_colour.Id);
            gl.UniformMatrix4(_colour.Uniform("uClip"), false, clip);
            gl.Uniform3(_colour.Uniform("uOffset"), 0f, 0f, 0f);
            if (scene.BoneCount > 0)
            {
                gl.Uniform1(_colour.Uniform("uPointSize"), 1f);
                gl.BindVertexArray(_boneMesh.Vao);
                gl.DrawArrays(PrimitiveType.Lines, 0, (uint)scene.BoneCount);
                gl.Uniform1(_colour.Uniform("uPointSize"), 5f);
                gl.BindVertexArray(_jointMesh.Vao);
                gl.DrawArrays(PrimitiveType.Points, 0, (uint)scene.JointCount);
            }
            if (scene.MarkerCount > 0)
            {
                gl.Uniform1(_colour.Uniform("uPointSize"), 9f);
                gl.BindVertexArray(_jointMesh.Vao);
                gl.DrawArrays(PrimitiveType.Points, scene.JointCount, (uint)scene.MarkerCount);
            }
            gl.Enable(EnableCap.DepthTest);
        }

        gl.BindVertexArray(0);
        gl.UseProgram(0);
        CheckError();
    }

    /// <summary>Pieces uploaded to the GPU in one frame at most, so that opening a big city does not stall one frame for seconds.</summary>
    private const int MaxUploadsPerFrame = 6;

    private readonly Dictionary<ModelScene, GpuPiece> _pieces = new(ReferenceEqualityComparer.Instance);
    private int _cityGeneration = -1;

    /// <summary>True when the last <see cref="RenderCity"/> left meshes un-uploaded (the view should ask for another frame).</summary>
    public bool CityUploadsPending { get; private set; }

    /// <summary>Number of piece meshes currently on the GPU.</summary>
    public int ResidentPieces => _pieces.Count;

    /// <summary>
    /// Draws a city: every instance of <paramref name="city"/> whose mesh is built, from one shared atlas, each piece's vertex buffer
    /// once per instance with the instance offset as a uniform. Meshes are uploaded on first use (a few per frame) and dropped when
    /// they are no longer among the instances and many others are resident.
    /// </summary>
    public void RenderCity(CityScene city, in CameraMatrices camera, int framebuffer, int pixelWidth, int pixelHeight,
        ReadOnlySpan<Vector3> visibilityPoints = default, Span<bool> visibility = default)
    {
        if (visibilityPoints.Length != visibility.Length)
            throw new ArgumentException("Each visibility point needs a result slot.", nameof(visibility));
        visibility.Clear();
        if (_disposed || pixelWidth <= 0 || pixelHeight <= 0)
            return;
        var gl = _gl;
        BeginFrame(framebuffer, pixelWidth, pixelHeight);
        UploadAtlas(city.Atlas);
        if (city.ShowSkySprites && camera.Perspective && city.Sky.Count >= 16 && city.Atlas is { } atlas)
            RenderSky(city.Sky, atlas, camera.ViewDirection);
        if (city.Generation != _cityGeneration)
        {
            ClearPieces();
            _cityGeneration = city.Generation;
        }

        var instances = city.Instances;
        var ready = new List<(GpuPiece Gpu, Vector3 Offset, Vector3 Tint)>(instances.Count);
        var budget = MaxUploadsPerFrame;
        CityUploadsPending = false;
        foreach (var instance in instances)
        {
            if (instance.Piece.Mesh is not { } mesh)
                continue;
            if (!_pieces.TryGetValue(mesh, out var gpu))
            {
                if (budget-- <= 0)
                {
                    CityUploadsPending = true;
                    continue;
                }
                gpu = _pieces[mesh] = GpuPiece.Create(gl, mesh);
            }
            ready.Add((gpu, instance.Offset - camera.Origin, instance.Tint));
        }
        if (_pieces.Count > instances.Count + 256)
            DropUnused(instances);

        var clip = camera.Clip;
        var persp = camera.Perspective ? 1f : 0f;
        var settings = city.Settings;
        var fog = camera.Perspective ? city.FogRange : Vector2.Zero;

        gl.UseProgram(_fill.Id);
        gl.UniformMatrix4(_fill.Uniform("uClip"), false, clip);
        gl.UniformMatrix3(_fill.Uniform("uRot"), false, camera.Rotation);
        gl.Uniform2(_fill.Uniform("uFogRange"), fog.X, fog.Y);
        gl.Uniform3(_fill.Uniform("uViewDir"), camera.ViewDirection.X, camera.ViewDirection.Y, camera.ViewDirection.Z);
        gl.Uniform3(_fill.Uniform("uEye"), camera.Eye.X, camera.Eye.Y, camera.Eye.Z);
        gl.Uniform1(_fill.Uniform("uPersp"), persp);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _atlasTexture != 0 ? _atlasTexture : _dummyTexture);
        gl.Uniform1(_fill.Uniform("uAtlas"), 0);
        if (settings.CullBackfaces)
        {
            gl.Enable(EnableCap.CullFace);
            gl.CullFace(TriangleFace.Back);
            gl.FrontFace(FrontFaceDirection.Ccw);
        }
        else
        {
            gl.Disable(EnableCap.CullFace);
        }
        var offset = camera.Perspective && settings.Edges && settings.Solid;
        if (offset)
        {
            gl.Enable(EnableCap.PolygonOffsetFill);
            gl.PolygonOffset(1f, 1f);
        }
        var offsetLocation = _fill.Uniform("uOffset");
        var tintLocation = _fill.Uniform("uMapTint");
        var testVisibility = !CityUploadsPending && visibilityPoints.Length > 0;
        DrawFills(includeSpawns: !testVisibility);
        if (testVisibility)
        {
            TestCityDepth(camera, visibilityPoints, visibility);
            gl.UseProgram(_fill.Id);
            DrawFills(includeSpawns: true, spawnsOnly: true);
        }

        void DrawFills(bool includeSpawns, bool spawnsOnly = false)
        {
            foreach (var (gpu, at, tint) in ready)
            {
                var first = spawnsOnly ? gpu.MainFillCount : 0;
                var end = includeSpawns ? gpu.FillCount : gpu.MainFillCount;
                if (end == first)
                    continue;
                gl.Uniform3(offsetLocation, at.X, at.Y, at.Z);
                gl.Uniform3(tintLocation, tint.X, tint.Y, tint.Z);
                gl.BindVertexArray(gpu.Fill.Vao);
                gl.DrawArrays(PrimitiveType.Triangles, first, (uint)(end - first));
            }
        }
        if (offset)
            gl.Disable(EnableCap.PolygonOffsetFill);
        gl.Disable(EnableCap.CullFace);

        if (ready.Any(r => r.Gpu.EdgeCount > 0))
        {
            gl.UseProgram(_edge.Id);
            gl.UniformMatrix4(_edge.Uniform("uClip"), false, clip);
            gl.Uniform3(_edge.Uniform("uViewDir"), camera.ViewDirection.X, camera.ViewDirection.Y, camera.ViewDirection.Z);
            gl.Uniform3(_edge.Uniform("uEye"), camera.Eye.X, camera.Eye.Y, camera.Eye.Z);
            gl.Uniform1(_edge.Uniform("uPersp"), persp);
            gl.Uniform1(_edge.Uniform("uCull"), settings.CullBackfaces ? 1f : 0f);
            gl.Uniform1(_edge.Uniform("uBias"), settings.Solid ? camera.EdgeDepthBias : 0f);
            if (settings.Solid)
                gl.DepthFunc(DepthFunction.Lequal);
            else
                gl.Disable(EnableCap.DepthTest);
            var edgeOffset = _edge.Uniform("uOffset");
            foreach (var (gpu, at, _) in ready)
            {
                if (gpu.EdgeCount == 0)
                    continue;
                gl.Uniform3(edgeOffset, at.X, at.Y, at.Z);
                gl.BindVertexArray(gpu.Edge.Vao);
                gl.DrawArrays(PrimitiveType.Lines, 0, (uint)gpu.EdgeCount);
            }
            gl.Enable(EnableCap.DepthTest);
            gl.DepthFunc(DepthFunction.Less);
        }

        if (ready.Any(r => r.Gpu.Markers is not null))
        {
            gl.Disable(EnableCap.DepthTest);
            gl.UseProgram(_colour.Id);
            gl.UniformMatrix4(_colour.Uniform("uClip"), false, clip);
            gl.Uniform1(_colour.Uniform("uPointSize"), 9f);
            var markerOffset = _colour.Uniform("uOffset");
            foreach (var (gpu, at, _) in ready)
            {
                if (gpu.Markers is not { } markers)
                    continue;
                gl.Uniform3(markerOffset, at.X, at.Y, at.Z);
                gl.BindVertexArray(markers.Vao);
                gl.DrawArrays(PrimitiveType.Points, 0, (uint)gpu.MarkerCount);
            }
            gl.Enable(EnableCap.DepthTest);
        }

        gl.BindVertexArray(0);
        gl.UseProgram(0);
        CheckError();
    }

    private void TestCityDepth(in CameraMatrices camera, ReadOnlySpan<Vector3> points, Span<bool> visibility)
    {
        var gl = _gl;
        var previous = _visibilityQueries.Length;
        if (previous < points.Length)
        {
            Array.Resize(ref _visibilityQueries, points.Length);
            for (var i = previous; i < points.Length; i++)
                _visibilityQueries[i] = gl.GenQuery();
        }

        // Only terrain has written depth so far. The spawn's own mesh cannot hide its label.
        gl.DepthFunc(DepthFunction.Lequal);
        gl.DepthMask(false);
        gl.ColorMask(false, false, false, false);
        gl.UseProgram(_colour.Id);
        gl.UniformMatrix4(_colour.Uniform("uClip"), false, camera.Clip);
        gl.Uniform1(_colour.Uniform("uPointSize"), 1f);
        gl.BindVertexArray(_skyVao); // No enabled attributes: aPos defaults to zero.
        var offsetLocation = _colour.Uniform("uOffset");
        for (var i = 0; i < points.Length; i++)
        {
            var at = points[i] - camera.Origin;
            gl.Uniform3(offsetLocation, at.X, at.Y, at.Z);
            gl.BeginQuery(QueryTarget.AnySamplesPassed, _visibilityQueries[i]);
            gl.DrawArrays(PrimitiveType.Points, 0, 1);
            gl.EndQuery(QueryTarget.AnySamplesPassed);
        }

        gl.ColorMask(true, true, true, true);
        gl.DepthMask(true);
        gl.DepthFunc(DepthFunction.Less);
        for (var i = 0; i < points.Length; i++)
        {
            gl.GetQueryObject(_visibilityQueries[i], QueryObjectParameterName.Result, out uint passed);
            visibility[i] = passed != 0;
        }
    }

    private void DropUnused(IReadOnlyList<CityInstance> instances)
    {
        var used = new HashSet<ModelScene>(ReferenceEqualityComparer.Instance);
        foreach (var instance in instances)
            if (instance.Piece.Mesh is { } mesh)
                used.Add(mesh);
        foreach (var key in _pieces.Keys.Where(k => !used.Contains(k)).ToList())
        {
            _pieces[key].Dispose(_gl);
            _pieces.Remove(key);
        }
    }

    private void RenderSky(IReadOnlyList<SpriteTexture?> sky, SpriteAtlas atlas, Vector3 forward)
    {
        // DrawScrollingBackground projects onto the game's 320 x 240 screen.
        var yaw = (int)(MathF.Atan2(forward.X, forward.Z) * (2048 / MathF.PI));
        var pitch = (int)(MathF.Asin(Math.Clamp(forward.Y, -1, 1)) * (2048 / MathF.PI));
        var scroll = (-yaw) & 0xFFF;
        var firstColumn = scroll / 256;
        var left = -(scroll % 256) / 2;
        var top = -40 - pitch * 4 / 10;

        var gl = _gl;
        gl.Disable(EnableCap.DepthTest);
        gl.Disable(EnableCap.CullFace);
        gl.UseProgram(_sky.Id);
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, _atlasTexture);
        gl.Uniform1(_sky.Uniform("uAtlas"), 0);
        gl.BindVertexArray(_skyVao);
        // The PS1 ordering table draws the most recently queued quad first.
        for (var column = 3; column >= 0; column--)
        for (var row = 2; row >= 0; row--)
        {
            // OVL2 BackdropTileNumbers stores three consecutive sprites per column, starting at index 4.
            var index = 4 + ((firstColumn + column) & 3) * 3 + row;
            if (sky[index] is not { } sprite || !atlas.TryGet(sprite, out var rect))
                continue;

            gl.Uniform4(_sky.Uniform("uScreenRect"), left + column * 128f, top + row * 55f,
                rect.Width * 2f + 2f, rect.Height);
            gl.Uniform4(_sky.Uniform("uSprite"), (float)rect.X, rect.Y, rect.Width, rect.Height);
            gl.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        }
        gl.BindVertexArray(0);
        gl.Enable(EnableCap.DepthTest);
    }

    private void ClearPieces()
    {
        foreach (var gpu in _pieces.Values)
            gpu.Dispose(_gl);
        _pieces.Clear();
    }

    /// <summary>The vertex buffers of one city piece.</summary>
    private sealed class GpuPiece
    {
        public required Mesh Fill { get; init; }
        public required Mesh Edge { get; init; }
        public int FillCount { get; init; }
        public int MainFillCount { get; init; }
        public int EdgeCount { get; init; }
        public Mesh? Markers { get; init; }
        public int MarkerCount { get; init; }

        public static GpuPiece Create(GL gl, ModelScene mesh)
        {
            var fill = NewFillMesh(gl);
            var edge = NewEdgeMesh(gl);
            fill.Upload(gl, mesh.Fill);
            edge.Upload(gl, mesh.Edges);
            Mesh? markers = null;
            if (mesh.MarkerCount > 0)
            {
                markers = NewColourMesh(gl);
                markers.Upload(gl, mesh.Points[mesh.JointCount..]);
            }
            return new GpuPiece
            {
                Fill = fill, Edge = edge, FillCount = mesh.FillCount, MainFillCount = mesh.MainFillCount, EdgeCount = mesh.EdgeCount,
                Markers = markers, MarkerCount = mesh.MarkerCount,
            };
        }

        public void Dispose(GL gl)
        {
            Fill.Dispose(gl);
            Edge.Dispose(gl);
            Markers?.Dispose(gl);
        }
    }

    private void BeginFrame(int framebuffer, int pixelWidth, int pixelHeight)
    {
        var gl = _gl;
        for (var i = 0; i < 8 && gl.GetError() != GLEnum.NoError; i++)
        {
            // errors left by earlier GL users of this context are not ours
        }
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)framebuffer);
        gl.Viewport(0, 0, (uint)pixelWidth, (uint)pixelHeight);
        gl.Disable(EnableCap.ScissorTest);
        gl.Disable(EnableCap.Blend);
        gl.Enable(EnableCap.DepthTest);
        gl.DepthMask(true);
        gl.DepthFunc(DepthFunction.Less);
        gl.ClearColor(0x20 / 255f, 0x24 / 255f, 0x2A / 255f, 1f);
        if (!_es)
            gl.ClearDepth(1.0); // glClearDepth does not exist in ES, where the default (1.0) is used
        gl.Clear((uint)(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit));
        if (!_es)
            gl.Enable(EnableCap.ProgramPointSize); // ES always honours gl_PointSize
    }

    private void UploadAtlas(SpriteAtlas? atlas)
    {
        if (ReferenceEquals(atlas, _atlas))
            return;
        if (_atlasTexture != 0)
            _gl.DeleteTexture(_atlasTexture);
        _atlasTexture = atlas is not null ? CreateTexture(atlas.Width, atlas.Height, atlas.Rgba) : 0;
        _atlas = atlas;
    }

    private void Upload(ModelScene scene)
    {
        UploadAtlas(scene.Atlas);
        if (ReferenceEquals(scene, _uploaded) && scene.Version == _uploadedVersion)
            return;
        _fillMesh.Upload(_gl, scene.Fill);
        _edgeMesh.Upload(_gl, scene.Edges);
        _boneMesh.Upload(_gl, scene.Bones);
        _jointMesh.Upload(_gl, scene.Points);
        _uploaded = scene;
        _uploadedVersion = scene.Version;
    }

    private uint CreateTexture(int width, int height, ReadOnlySpan<byte> rgba)
    {
        var id = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, id);
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, rgba);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        return id;
    }

    private void CheckError()
    {
        var error = _gl.GetError();
        if (error != GLEnum.NoError && LastError is null)
            LastError = error.ToString();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ClearPieces();
        _fill.Dispose(_gl);
        _edge.Dispose(_gl);
        _colour.Dispose(_gl);
        _sky.Dispose(_gl);
        _gl.DeleteVertexArray(_skyVao);
        foreach (var query in _visibilityQueries)
            _gl.DeleteQuery(query);
        _fillMesh.Dispose(_gl);
        _edgeMesh.Dispose(_gl);
        _boneMesh.Dispose(_gl);
        _jointMesh.Dispose(_gl);
        if (_atlasTexture != 0)
            _gl.DeleteTexture(_atlasTexture);
        _gl.DeleteTexture(_dummyTexture);
    }

    private readonly record struct Attribute(uint Index, int Size, VertexAttribPointerType Type, bool Normalized, int Offset);

    /// <summary>A vertex array object with its buffer; the attribute layout is fixed at creation.</summary>
    private sealed class Mesh
    {
        private readonly uint _vbo;

        public Mesh(GL gl, uint stride, params Attribute[] attributes)
        {
            Vao = gl.GenVertexArray();
            _vbo = gl.GenBuffer();
            gl.BindVertexArray(Vao);
            gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
            foreach (var a in attributes)
            {
                gl.EnableVertexAttribArray(a.Index);
                gl.VertexAttribPointer(a.Index, a.Size, a.Type, a.Normalized, stride, (void*)a.Offset);
            }
            gl.BindVertexArray(0);
        }

        public uint Vao { get; }

        public void Upload<T>(GL gl, ReadOnlySpan<T> data) where T : unmanaged
        {
            gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
            // A new store each time: the old one may still be in use by the previous frame (this "orphans" it).
            gl.BufferData(BufferTargetARB.ArrayBuffer, data, BufferUsageARB.DynamicDraw);
        }

        public void Dispose(GL gl)
        {
            gl.DeleteBuffer(_vbo);
            gl.DeleteVertexArray(Vao);
        }
    }

    /// <summary>A linked shader program with its uniform locations.</summary>
    private sealed class Program
    {
        private readonly Dictionary<string, int> _uniforms = [];

        public Program(GL gl, bool es, string vertex, string fragment, params string[] uniforms)
        {
            // GLSL ES wants an explicit precision in fragment shaders; desktop core takes neither.
            var header = es ? "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\n" : "#version 330 core\n";
            var v = Compile(gl, ShaderType.VertexShader, header + vertex);
            uint f;
            try
            {
                f = Compile(gl, ShaderType.FragmentShader, header + fragment);
            }
            catch
            {
                gl.DeleteShader(v);
                throw;
            }
            Id = gl.CreateProgram();
            gl.AttachShader(Id, v);
            gl.AttachShader(Id, f);
            gl.LinkProgram(Id);
            gl.DeleteShader(v);
            gl.DeleteShader(f);
            gl.GetProgram(Id, ProgramPropertyARB.LinkStatus, out var linked);
            if (linked == 0)
            {
                var log = gl.GetProgramInfoLog(Id);
                gl.DeleteProgram(Id);
                throw new InvalidOperationException($"GL program link failed: {log}");
            }
            foreach (var name in uniforms)
                _uniforms[name] = gl.GetUniformLocation(Id, name);
        }

        public uint Id { get; }

        public int Uniform(string name) => _uniforms[name];

        public void Dispose(GL gl) => gl.DeleteProgram(Id);

        private static uint Compile(GL gl, ShaderType type, string source)
        {
            var shader = gl.CreateShader(type);
            gl.ShaderSource(shader, source);
            gl.CompileShader(shader);
            gl.GetShader(shader, ShaderParameterName.CompileStatus, out var ok);
            if (ok == 0)
            {
                var log = gl.GetShaderInfoLog(shader);
                gl.DeleteShader(shader);
                throw new InvalidOperationException($"GL {type} compile failed: {log}");
            }
            return shader;
        }
    }
}
