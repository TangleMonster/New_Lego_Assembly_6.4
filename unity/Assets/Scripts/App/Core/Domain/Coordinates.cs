using System.Collections.Generic;

namespace Lego.Core.Domain
{
    /// <summary>One representative (rotation-invariant) step-local coordinate for a new piece.
    /// <c>id</c> is the enumeration order of the step's new pieces, identical to coordinates.json
    /// and the floating piece-id labels.</summary>
    public sealed class CoordItem
    {
        public int Id;
        public string Name;
        public float[] Coord;   // [x, y, z]
    }

    /// <summary>All representative coordinates for one step. Serialized to the server's
    /// coordinates.json via <see cref="Ports.IServerGateway.StoreCoordinatesAsync"/>.</summary>
    public sealed class StepCoordinates
    {
        public int Step;
        public List<CoordItem> Pieces;
    }
}
