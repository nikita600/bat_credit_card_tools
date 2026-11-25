using System.Numerics;

namespace BatTools.Rendering;

/// <summary>
/// One distinct mesh of a city (a map piece). Many cells of the world grid may show the same piece, so the mesh exists once and is
/// drawn at several <see cref="CityInstance"/> offsets. <see cref="Mesh"/> is null until a worker has built it; the GL renderer
/// uploads it when it first needs it.
/// </summary>
public sealed class CityPiece(int tileId)
{
    private volatile ModelScene? _mesh;

    public int TileId { get; } = tileId;

    /// <summary>The geometry in piece coordinates (x and z relative to the middle of the piece), or null while it is not built.</summary>
    public ModelScene? Mesh { get => _mesh; set => _mesh = value; }
}

/// <summary>A piece drawn at <paramref name="Offset"/> (world position of its middle).</summary>
public readonly record struct CityInstance(CityPiece Piece, Vector3 Offset)
{
    /// <summary>The cell's RGB colour from TINT, in the original byte range.</summary>
    public Vector3 Tint { get; init; } = new(128);
}

/// <summary>
/// What the GPU draws for a city: the instances in range, the one atlas all pieces share and the framing extents. The instance list is
/// replaced as a whole (never edited), so the GL thread can read it while the view model prepares the next one.
/// </summary>
public sealed class CityScene
{
    private volatile CityInstance[] _instances = [];

    /// <summary>The pieces to draw now.</summary>
    public IReadOnlyList<CityInstance> Instances { get => _instances; set => _instances = value as CityInstance[] ?? [.. value]; }

    public IReadOnlyList<SpriteTexture?> Sky { get; init; } = [];

    public bool ShowSkySprites { get; set; }

    public Vector2 FogRange { get; set; }

    public SpriteAtlas? Atlas { get; init; }

    /// <summary>Settings the piece meshes were built for (solid / edges / culling are drawn from these).</summary>
    public ModelViewSettings Settings { get; init; }

    /// <summary>Changes when the meshes were built with other settings: the GPU copies are then dropped.</summary>
    public int Generation { get; init; }

    /// <summary>Box the orbit view frames (the instances' extent), world units.</summary>
    public Vector3 FitMin { get; set; }

    public Vector3 FitMax { get; set; }

    public float DepthRadius { get; set; }

    /// <summary>True when every instance in range has its mesh built.</summary>
    public bool IsComplete => _instances.All(i => i.Piece.Mesh is not null);
}
